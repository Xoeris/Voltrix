"""Offline unit tests for `vlt set cursor ...`, `vlt set cursor theme ...`, and `vlt convert zip-to-xcurs`."""
from contextlib import redirect_stderr, redirect_stdout
import hashlib
from importlib.machinery import SourceFileLoader
import io
import json
import os
from pathlib import Path
import shutil
import socket
import struct
import subprocess
import sys
import tempfile
import threading
from types import ModuleType
import unittest
from unittest import mock
import zipfile

VLT_PATH = Path(__file__).resolve().parents[1] / "vlt"
VLT_CURSOR_PATH = Path(__file__).resolve().parents[1] / "vlt.cursor"


def load_mod(path: Path, name: str) -> ModuleType:
    loader = SourceFileLoader(name, str(path))
    mod = ModuleType(loader.name)
    mod.__file__ = str(path)
    sys.modules[name] = mod
    loader.exec_module(mod)
    return mod


def solid_rgba(w: int, h: int, r: int, g: int, b: int, a: int = 255) -> bytes:
    return bytes((r, g, b, a)) * (w * h)


def make_cur_dib_32(w: int, h: int, xhot: int, yhot: int, rgba: bytes) -> bytes:
    """Build a valid Windows 32-bit BGRA .cur file (bottom-up DIB + AND mask)."""
    xor_rows = bytearray()
    for y in range(h - 1, -1, -1):
        for x in range(w):
            r, g, b, a = rgba[(y * w + x) * 4 : (y * w + x) * 4 + 4]
            xor_rows.extend((b, g, r, a))
    and_row_bytes = ((w + 31) // 32) * 4
    and_mask = bytes(and_row_bytes * h)
    bih = struct.pack("<IiiHHIIiiII", 40, w, h * 2, 1, 32, 0, len(xor_rows) + len(and_mask), 0, 0, 0, 0)
    dib = bih + bytes(xor_rows) + and_mask
    icondir = struct.pack("<HHH", 0, 2, 1)
    entry = struct.pack("<BBBBHHII", w % 256, h % 256, 0, 0, xhot, yhot, len(dib), 6 + 16)
    return icondir + entry + dib


def make_cur_dib_24_masked(w: int, h: int, xhot: int, yhot: int, r: int, g: int, b: int) -> bytes:
    """Build a 24-bit .cur where pixel (0,0) is masked transparent via the 1-bit AND mask."""
    xor_row_bytes = ((w * 24 + 31) // 32) * 4
    and_row_bytes = ((w + 31) // 32) * 4
    xor_rows = bytearray()
    and_rows = bytearray()
    for y in range(h - 1, -1, -1):
        row = bytearray(xor_row_bytes)
        arow = bytearray(and_row_bytes)
        for x in range(w):
            row[x * 3 : x * 3 + 3] = bytes((b, g, r))
            if x == 0 and y == 0:
                arow[0] |= 0x80  # transparent top-left pixel
        xor_rows.extend(row)
        and_rows.extend(arow)
    bih = struct.pack("<IiiHHIIiiII", 40, w, h * 2, 1, 24, 0, len(xor_rows) + len(and_rows), 0, 0, 0, 0)
    dib = bih + bytes(xor_rows) + bytes(and_rows)
    icondir = struct.pack("<HHH", 0, 2, 1)
    entry = struct.pack("<BBBBHHII", w % 256, h % 256, 0, 0, xhot, yhot, len(dib), 6 + 16)
    return icondir + entry + dib


def make_ani_bytes(icon_blobs: list[bytes], *, rates: list[int], seq: list[int]) -> bytes:
    """Build a valid Windows RIFF ACON .ani animated cursor."""
    def riff_chunk(cid: bytes, payload: bytes) -> bytes:
        pad = b"\x00" if len(payload) & 1 else b""
        return cid + struct.pack("<I", len(payload)) + payload + pad

    anih = struct.pack("<9I", 36, len(icon_blobs), len(seq), 0, 0, 0, 1, 6, 3)
    rate_payload = struct.pack(f"<{len(rates)}I", *rates)
    seq_payload = struct.pack(f"<{len(seq)}I", *seq)
    fram_inner = b"fram" + b"".join(riff_chunk(b"icon", blob) for blob in icon_blobs)
    body = b"ACON" + riff_chunk(b"anih", anih) + riff_chunk(b"rate", rate_payload) + riff_chunk(b"seq ", seq_payload) + riff_chunk(b"LIST", fram_inner)
    return b"RIFF" + struct.pack("<I", len(body)) + body


def parse_xcursor_chunks(data: bytes) -> list[dict]:
    """Minimal independent XCursor parser to validate generated `Xcur` binaries."""
    magic, hdr, ver, ntoc = struct.unpack_from("<4sIII", data, 0)
    assert magic == b"Xcur" and hdr == 16 and ver == 0x00010000
    chunks = []
    for i in range(ntoc):
        ctype, subtype, pos = struct.unpack_from("<III", data, hdr + i * 12)
        chdr, ct, csub, cver, w, h, xhot, yhot, delay = struct.unpack_from("<9I", data, pos)
        assert ctype == ct == 0xFFFD0002 and subtype == csub and cver == 1 and chdr == 36
        pix = data[pos + chdr : pos + chdr + w * h * 4]
        assert len(pix) == w * h * 4
        chunks.append({"nominal": subtype, "w": w, "h": h, "xhot": xhot, "yhot": yhot, "delay": delay, "bgra": pix})
    return chunks


class TestVltCursor(unittest.TestCase):
    def setUp(self):
        self.vlt = load_mod(VLT_PATH, "voltrix_vlt_cursor_cli")
        self.vlt_cursor = load_mod(VLT_CURSOR_PATH, "voltrix_vlt_cursor")

    def test_all_15_slots_defined_with_unique_primary_names(self):
        expected = {
            "normal_select",
            "help_select",
            "working_in_background",
            "busy",
            "precision_select",
            "text_select",
            "handwriting",
            "unavailable",
            "vertical_resize",
            "horizontal_resize",
            "diagonal_resize_1",
            "diagonal_resize_2",
            "move",
            "alternate_select",
            "link_select",
        }
        self.assertEqual(set(self.vlt_cursor.CURSOR_SLOTS.keys()), expected)
        primaries = [s.primary for s in self.vlt_cursor.CURSOR_SLOTS.values()]
        self.assertEqual(len(primaries), len(set(primaries)))

    def test_decode_all_6_cursor_formats_and_encode_xcursor(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)

            # 1. .cur (32-bit BGRA with explicit hotspot (7, 5) + 24-bit AND-masked)
            cur32 = root / "normal.cur"
            cur32.write_bytes(make_cur_dib_32(32, 32, 7, 5, solid_rgba(32, 32, 200, 100, 50, 128)))
            f_cur = self.vlt_cursor.decode_cursor_file(cur32, "normal_select")
            self.assertEqual(len(f_cur), 1)
            self.assertEqual((f_cur[0].width, f_cur[0].height, f_cur[0].xhot, f_cur[0].yhot), (32, 32, 7, 5))
            self.assertEqual(f_cur[0].rgba[:4], bytes((200, 100, 50, 128)))

            cur24 = root / "help.cur"
            cur24.write_bytes(make_cur_dib_24_masked(16, 16, 2, 3, 10, 220, 40))
            f_cur24 = self.vlt_cursor.decode_cursor_file(cur24, "help_select")
            self.assertEqual(f_cur24[0].rgba[:4], bytes((10, 220, 40, 0)))      # masked transparent
            self.assertEqual(f_cur24[0].rgba[4:8], bytes((10, 220, 40, 255)))  # opaque

            # 2. .ani (2 icons, 3 steps via seq [0, 1, 0], rates [6, 12, 3] jiffies -> 100, 200, 50 ms)
            icon0 = make_cur_dib_32(32, 32, 16, 16, solid_rgba(32, 32, 255, 0, 0, 255))
            icon1 = make_cur_dib_32(32, 32, 14, 15, solid_rgba(32, 32, 0, 255, 0, 255))
            ani = root / "busy.ani"
            ani.write_bytes(make_ani_bytes([icon0, icon1], rates=[6, 12, 3], seq=[0, 1, 0]))
            f_ani = self.vlt_cursor.decode_cursor_file(ani, "busy")
            self.assertEqual(len(f_ani), 3)
            self.assertEqual([f.delay_ms for f in f_ani], [100, 200, 50])
            self.assertEqual([(f.xhot, f.yhot) for f in f_ani], [(16, 16), (14, 15), (16, 16)])
            self.assertEqual(f_ani[1].rgba[:4], bytes((0, 255, 0, 255)))

            # Verify multi-frame XCursor encoding (3 sizes x 3 frames = 9 chunks) & premultiplied BGRA
            xcur_bin = self.vlt_cursor.encode_xcursor(f_ani)
            chunks = parse_xcursor_chunks(xcur_bin)
            self.assertEqual(len(chunks), 9)
            size32 = [c for c in chunks if c["nominal"] == 32]
            self.assertEqual([c["delay"] for c in size32], [100, 200, 50])
            # Red pixel (255, 0, 0, 255) -> BGRA (0, 0, 255, 255)
            self.assertEqual(size32[0]["bgra"][:4], bytes((0, 0, 255, 255)))

            # 3. .png (pure Python encode + decode)
            png = root / "text.png"
            png.write_bytes(self.vlt_cursor.encode_png_rgba(24, 24, solid_rgba(24, 24, 30, 60, 240, 255)))
            f_png = self.vlt_cursor.decode_cursor_file(png, "text_select")
            self.assertEqual((f_png[0].width, f_png[0].height, f_png[0].xhot, f_png[0].yhot), (24, 24, 12, 12))
            self.assertEqual(f_png[0].rgba[:4], bytes((30, 60, 240, 255)))

            # 4. .xcur (Xoeris PNG frames, zlib-RGBA frames, AND standard X11 Xcur fallback)
            xcur_png = root / "custom_png.xcur"
            xcur_png.write_bytes(self.vlt_cursor.encode_xcur(f_ani, use_png_frames=True, metadata={"author": "Xoeris"}))
            self.assertEqual(xcur_png.read_bytes()[:4], b"XCUR")
            f_xp = self.vlt_cursor.decode_cursor_file(xcur_png, "busy")
            self.assertEqual(len(f_xp), 3)
            self.assertEqual([f.delay_ms for f in f_xp], [100, 200, 50])
            self.assertEqual(f_xp[1].xhot, 14)

            xcur_zlib = root / "custom_raw.xcur"
            xcur_zlib.write_bytes(self.vlt_cursor.encode_xcur(f_cur, use_png_frames=False))
            f_xz = self.vlt_cursor.decode_cursor_file(xcur_zlib, "normal_select")
            self.assertEqual((f_xz[0].xhot, f_xz[0].yhot), (7, 5))
            self.assertEqual(f_xz[0].rgba[:4], bytes((200, 100, 50, 128)))

            xcur_x11 = root / "x11_fallback.xcur"
            xcur_x11.write_bytes(xcur_bin)
            f_x11 = self.vlt_cursor.decode_cursor_file(xcur_x11, "busy")
            self.assertEqual(len(f_x11), 3)

            # 5 & 6. .jpg and animated .gif (when ImageMagick `magick` is present)
            magick = shutil.which("magick")
            if magick:
                jpg = root / "handwriting.jpg"
                subprocess.run([magick, str(png), str(jpg)], check=True, capture_output=True)
                f_jpg = self.vlt_cursor.decode_cursor_file(jpg, "handwriting")
                self.assertEqual((f_jpg[0].width, f_jpg[0].height), (24, 24))
                self.assertEqual((f_jpg[0].xhot, f_jpg[0].yhot), (0, 23))  # bottom-left pen tip

                png2 = root / "frame2.png"
                png2.write_bytes(self.vlt_cursor.encode_png_rgba(24, 24, solid_rgba(24, 24, 240, 200, 10, 255)))
                gif = root / "working.gif"
                subprocess.run(
                    [magick, "-delay", "8", str(png), "-delay", "15", str(png2), "-loop", "0", str(gif)],
                    check=True,
                    capture_output=True,
                )
                f_gif = self.vlt_cursor.decode_cursor_file(gif, "working_in_background")
                self.assertEqual(len(f_gif), 2)
                self.assertEqual([f.delay_ms for f in f_gif], [80, 150])

    def test_convert_zip_to_xcurs_and_apply_theme_with_mixed_formats(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            home = root / "home"
            cfg = home / ".config"
            # Pre-existing GTK settings must be preserved when updating cursor theme.
            gtk3 = cfg / "gtk-3.0/settings.ini"
            gtk3.parent.mkdir(parents=True)
            gtk3.write_text("[Settings]\ngtk-application-prefer-dark-theme=true\ngtk-cursor-theme-name=Adwaita\n")

            png_bytes = self.vlt_cursor.encode_png_rgba(32, 32, solid_rgba(32, 32, 255, 220, 0, 255))
            cur_bytes = make_cur_dib_32(32, 32, 16, 16, solid_rgba(32, 32, 0, 200, 255, 255))
            ani_bytes = make_ani_bytes([cur_bytes, cur_bytes], rates=[6, 12], seq=[0, 1])
            xcur_bytes = self.vlt_cursor.encode_xcur(
                [self.vlt_cursor.CursorFrame(24, 24, 12, 12, 50, solid_rgba(24, 24, 180, 50, 255, 255))]
            )

            # Build a .zip containing all 15 slots across mixed formats (nested inside a pack folder + __MACOSX noise)
            src_zip = root / "MyPack.zip"
            slot_files = {
                "normal_select.png": png_bytes,
                "help_select.png": png_bytes,
                "working_in_background.ani": ani_bytes,
                "busy.ani": ani_bytes,
                "precision_select.cur": cur_bytes,
                "text_select.png": png_bytes,
                "handwriting.png": png_bytes,
                "unavailable.png": png_bytes,
                "vertical_resize.cur": cur_bytes,
                "horizontal_resize.ani": ani_bytes,
                "diagonal_resize_1.cur": cur_bytes,
                "diagonal_resize_2.xcur": xcur_bytes,
                "move.ani": ani_bytes,
                "alternate_select.png": png_bytes,
                "link_select.png": png_bytes,
            }
            with zipfile.ZipFile(src_zip, "w", zipfile.ZIP_DEFLATED) as zf:
                for fname, payload in slot_files.items():
                    zf.writestr(f"MyCursorPack/{fname}", payload)
                zf.writestr("__MACOSX/._normal_select.png", b"junk")

            out_xcurs = root / "Cursor.xcurs"
            out = io.StringIO()
            with redirect_stdout(out):
                rc = self.vlt_cursor.main(["convert", "zip-to-xcurs", str(src_zip), str(out_xcurs)])
            self.assertEqual(rc, 0)
            self.assertIn("(15/15 slots)", out.getvalue())

            # Inspect custom XCURS binary header, SHA-256, metadata, and internal ZIP treelist
            raw = out_xcurs.read_bytes()
            magic, ver, flags, hdr_sz, meta_len, pay_off, pay_sz, sha = struct.unpack_from(
                self.vlt_cursor.XCURS_HEADER_FMT, raw, 0
            )
            self.assertEqual(magic, b"XCURS\x00")
            self.assertEqual(ver, 1)
            self.assertEqual(hdr_sz, 64)
            self.assertEqual(pay_off, 64 + meta_len)
            payload = raw[pay_off : pay_off + pay_sz]
            self.assertEqual(hashlib.sha256(payload).digest(), sha)
            meta = json.loads(raw[hdr_sz : hdr_sz + meta_len].decode("utf-8"))
            self.assertEqual(meta["format"], "xoeris-xcurs-v1")
            self.assertEqual(len(meta["slots"]), 15)
            with zipfile.ZipFile(io.BytesIO(payload), "r") as zf:
                names = set(zf.namelist())
                self.assertIn("Cursor.xcurs/normal_select.png", names)
                self.assertIn("Cursor.xcurs/busy.ani", names)
                self.assertIn("Cursor.xcurs/diagonal_resize_2.xcur", names)
                self.assertEqual(len(names), 15)

            # Set up a fake compositor reload-cursor Unix socket to verify live IPC notification
            sock_path = root / "voltrix-lock.sock"
            received: list[bytes] = []

            def server():
                with socket.socket(socket.AF_UNIX) as srv:
                    srv.bind(str(sock_path))
                    srv.listen(2)
                    srv.settimeout(3)
                    conn, _ = srv.accept()
                    with conn:
                        received.append(conn.recv(64))
                        conn.sendall(b"1")

            t = threading.Thread(target=server, daemon=True)
            t.start()
            # Wait briefly for bind
            for _ in range(50):
                if sock_path.exists():
                    break
                import time
                time.sleep(0.01)

            with mock.patch.dict(os.environ, {"VOLTRIX_LOCK_SOCKET": str(sock_path)}), mock.patch("shutil.which", return_value=None):
                out = io.StringIO()
                with redirect_stdout(out):
                    rc = self.vlt_cursor.main(["theme", str(out_xcurs)], home=home, config_home=cfg, notify_live=True)
            t.join(timeout=2)
            self.assertEqual(rc, 0)
            self.assertEqual(received, [b"reload-cursor"])
            self.assertIn("(15/15 slots) (applied live)", out.getvalue())

            # Verify installed XCursor theme files, symlinks, default index, and preserved GTK3 settings
            cursors_dir = home / ".local/share/icons/voltrix-custom/cursors"
            self.assertTrue((cursors_dir / "default").is_file())
            self.assertTrue((cursors_dir / "left_ptr").is_symlink())
            self.assertEqual(os.readlink(cursors_dir / "left_ptr"), "default")
            self.assertTrue((cursors_dir / "pointer").is_file())
            self.assertEqual(os.readlink(cursors_dir / "hand2"), "pointer")
            self.assertEqual(os.readlink(cursors_dir / "nw-resize"), "nwse-resize")
            self.assertEqual(len(parse_xcursor_chunks((cursors_dir / "wait").read_bytes())), 6)  # 3 sizes x 2 frames
            self.assertIn("Inherits=voltrix-custom", (home / ".icons/default/index.theme").read_text())
            self.assertIn("Inherits=voltrix-custom", (home / ".local/share/icons/default/index.theme").read_text())
            gtk3_text = gtk3.read_text()
            self.assertIn("gtk-application-prefer-dark-theme=true", gtk3_text)
            self.assertIn("gtk-cursor-theme-name=voltrix-custom", gtk3_text)

            # Single-slot override on top of theme preserves other 14 slots
            override_cur = root / "override.cur"
            override_cur.write_bytes(make_cur_dib_32(32, 32, 3, 4, solid_rgba(32, 32, 10, 20, 30, 255)))
            rc = self.vlt_cursor.main(["normal_select", str(override_cur)], home=home, config_home=cfg, notify_live=False)
            self.assertEqual(rc, 0)
            default_chunks = parse_xcursor_chunks((cursors_dir / "default").read_bytes())
            c32 = [c for c in default_chunks if c["nominal"] == 32][0]
            self.assertEqual((c32["xhot"], c32["yhot"]), (3, 4))
            self.assertTrue((cursors_dir / "wait").is_file())

            # Status and reset
            out = io.StringIO()
            with redirect_stdout(out):
                rc = self.vlt_cursor.main(["status"], home=home, config_home=cfg, notify_live=False)
            self.assertEqual(rc, 0)
            self.assertIn("normal_select:", out.getvalue())

            rc = self.vlt_cursor.main(["reset"], home=home, config_home=cfg, notify_live=False)
            self.assertEqual(rc, 0)
            self.assertFalse(cursors_dir.exists())
            self.assertFalse((cfg / "voltrix/cursor-state.json").exists())

    def test_windows_inf_zip_conversion_and_security_validation(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            cur = make_cur_dib_32(32, 32, 1, 1, solid_rgba(32, 32, 255, 255, 255, 255))

            # Windows Install.inf pack with arbitrary filenames
            win_zip = root / "win_pack.zip"
            inf = "[Strings]\npointer = \"01_main.cur\"\nlink = \"15_finger.cur\"\nunavailiable = \"08_nope.cur\"\n"
            with zipfile.ZipFile(win_zip, "w") as zf:
                zf.writestr("Install.inf", inf)
                zf.writestr("01_main.cur", cur)
                zf.writestr("15_finger.cur", cur)
                zf.writestr("08_nope.cur", cur)

            out_xcurs = root / "win.xcurs"
            _, slot_map, _ = self.vlt_cursor.convert_zip_to_xcurs(win_zip, out_xcurs)
            self.assertEqual(set(slot_map.keys()), {"normal_select", "link_select", "unavailable"})

            # Corrupt SHA-256 in .xcurs is rejected cleanly
            tampered = bytearray(out_xcurs.read_bytes())
            tampered[-1] ^= 0xFF
            bad_xcurs = root / "tampered.xcurs"
            bad_xcurs.write_bytes(bytes(tampered))
            with self.assertRaisesRegex(ValueError, "checksum mismatch"):
                self.vlt_cursor.read_xcurs(bad_xcurs)

            # Plain .zip passed directly to `theme` gives helpful zip-to-xcurs hint
            with self.assertRaisesRegex(ValueError, "vlt convert zip-to-xcurs"):
                self.vlt_cursor.read_xcurs(win_zip)

            # Zip-slip path traversal is rejected
            evil_zip = root / "evil.zip"
            with zipfile.ZipFile(evil_zip, "w") as zf:
                zf.writestr("../escape/normal_select.cur", cur)
            with self.assertRaisesRegex(ValueError, "Unsafe archive entry"):
                self.vlt_cursor.convert_zip_to_xcurs(evil_zip, root / "evil.xcurs")

    def test_vlt_cli_dispatch_for_cursor_and_convert(self):
        expected_helper = str(VLT_CURSOR_PATH)
        with (
            mock.patch("sys.argv", ["vlt", "set", "cursor", "normal_select", "/tmp/a.png"]),
            mock.patch("subprocess.call", return_value=0) as call_mock,
        ):
            self.assertEqual(self.vlt.main(), 0)
            call_mock.assert_called_once_with([expected_helper, "normal_select", "/tmp/a.png"])

        with (
            mock.patch("sys.argv", ["vlt", "set", "cursor", "theme", "/tmp/Cursor.xcurs"]),
            mock.patch("subprocess.call", return_value=0) as call_mock,
        ):
            self.assertEqual(self.vlt.main(), 0)
            call_mock.assert_called_once_with([expected_helper, "theme", "/tmp/Cursor.xcurs"])

        with (
            mock.patch("sys.argv", ["vlt", "convert", "zip-to-xcurs", "/tmp/in.zip", "/tmp/out.xcurs"]),
            mock.patch("subprocess.call", return_value=0) as call_mock,
        ):
            self.assertEqual(self.vlt.main(), 0)
            call_mock.assert_called_once_with([expected_helper, "convert", "zip-to-xcurs", "/tmp/in.zip", "/tmp/out.xcurs"])

        err = io.StringIO()
        with mock.patch("sys.argv", ["vlt", "convert", "bad"]), redirect_stderr(err):
            self.assertEqual(self.vlt.main(), 2)
        self.assertIn("zip-to-xcurs", err.getvalue())


if __name__ == "__main__":
    unittest.main()
