import json
import os
import socket
import subprocess
import sys
import tempfile
import threading
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
NATIVE_DIR = ROOT / "native"


class VoltAfxTests(unittest.TestCase):
    def test_factory_presets_present_and_well_formed(self) -> None:
        expected = [
            "General.xafx",
            "Music.xafx",
            "Voice.xafx",
            "Volume_Boost.xafx",
            "Gaming.xafx",
            "Classic_Processing.xafx",
            "Light_Processing.xafx",
            "Bass_Boost.xafx",
            "Streaming_Video.xafx",
            "Movies.xafx",
            "TV.xafx",
            "Transcription.xafx",
            "Default.xafx",
        ]
        presets_dir = NATIVE_DIR / "presets"
        self.assertEqual(list(presets_dir.glob("*.fac")), [])
        for name in expected:
            p = presets_dir / name
            self.assertTrue(p.is_file(), f"missing factory preset {p}")
            text = p.read_text(encoding="utf-8", errors="replace")
            self.assertIn("Number of EQ Bands", text)
            self.assertIn("Band 1", text)

    def test_native_dsp_smoke_passes(self) -> None:
        smoke = NATIVE_DIR / "build" / "ariasphere-dsp-smoke"
        self.assertTrue(smoke.is_file(), f"missing compiled DSP smoke test binary {smoke}")
        proc = subprocess.run([str(smoke)], capture_output=True, text=True, check=False)
        self.assertEqual(proc.returncode, 0, msg=proc.stdout + proc.stderr)
        self.assertIn("finite=yes", proc.stdout)
        self.assertIn("bass", proc.stdout)

    def test_cli_communicates_over_control_socket(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            sock_dir = Path(tmp) / "voltrix-afx"
            sock_dir.mkdir(parents=True)
            sock_path = sock_dir / "control.sock"
            received: list[str] = []

            srv = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
            srv.bind(str(sock_path))
            srv.listen(4)
            stop = threading.Event()

            def serve() -> None:
                srv.settimeout(0.1)
                while not stop.is_set():
                    try:
                        conn, _ = srv.accept()
                    except TimeoutError:
                        continue
                    with conn:
                        cmd = conn.recv(4096).decode("utf-8").strip()
                        received.append(cmd)
                        if cmd == "STATUS":
                            resp = {"ok": True, "preset": "General", "power": True, "output": "alsa_out", "bands": 10, "effects": {"clarity": 5, "ambience": 2, "surround": 0, "dynamic": 6, "bass": 6}}
                        elif cmd == "PRESETS":
                            resp = {"ok": True, "presets": ["General", "Music"]}
                        else:
                            resp = {"ok": True}
                        conn.sendall((json.dumps(resp) + "\n").encode("utf-8"))

            t = threading.Thread(target=serve, daemon=True)
            t.start()
            try:
                env = os.environ.copy()
                env["XDG_RUNTIME_DIR"] = tmp
                st = subprocess.run([sys.executable, str(ROOT / "vlt.afx"), "status"], env=env, capture_output=True, text=True, check=False)
                self.assertEqual(st.returncode, 0, msg=st.stderr)
                self.assertIn("preset: General", st.stdout)
                self.assertIn("clarity=5", st.stdout)

                fx = subprocess.run([sys.executable, str(ROOT / "vlt.afx"), "effect", "bass", "8"], env=env, capture_output=True, text=True, check=False)
                self.assertEqual(fx.returncode, 0, msg=fx.stderr)

                save_cur = subprocess.run([sys.executable, str(ROOT / "vlt.afx"), "save"], env=env, capture_output=True, text=True, check=False)
                self.assertEqual(save_cur.returncode, 0, msg=save_cur.stderr)

                save_named = subprocess.run([sys.executable, str(ROOT / "vlt.afx"), "save", "Late Night"], env=env, capture_output=True, text=True, check=False)
                self.assertEqual(save_named.returncode, 0, msg=save_named.stderr)

                self.assertEqual(received, ["STATUS", "EFFECT bass 8", "SAVECURRENT", "SAVEPRESET Late Night"])
            finally:
                stop.set()
                t.join(timeout=2)
                srv.close()


if __name__ == "__main__":
    unittest.main()
