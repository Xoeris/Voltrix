"""Offline unit tests for `vlt set open-lid autostart|none|status` and `Manager/vlt.power`."""
from contextlib import redirect_stderr, redirect_stdout
from importlib.machinery import SourceFileLoader
import io
from pathlib import Path
import tempfile
from types import ModuleType
import unittest
from unittest import mock

VLT_PATH = Path(__file__).resolve().parents[1] / "vlt"
VLT_POWER_PATH = Path(__file__).resolve().parents[1] / "vlt.power"
FBSWIF_REL = Path("firmware/efi/efivars/FBSWIF-d743491e-f484-4952-a87d-8d5dd189b70c")


def load_mod(path: Path, name: str) -> ModuleType:
    loader = SourceFileLoader(name, str(path))
    mod = ModuleType(loader.name)
    mod.__file__ = str(path)
    loader.exec_module(mod)
    return mod


def write_text(path: Path, content: str) -> Path:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(content, encoding="utf-8")
    return path


def write_bytes(path: Path, content: bytes) -> Path:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(content)
    return path


def make_laptop_roots(base: Path) -> tuple[Path, Path]:
    sys_root = base / "sys"
    proc_root = base / "proc"
    write_text(sys_root / "class/power_supply/BAT0/type", "Battery\n")
    (proc_root / "acpi/button/lid/LID0").mkdir(parents=True, exist_ok=True)
    write_text(sys_root / "bus/platform/devices/PNP0C0D:00/power/wakeup", "disabled\n")
    return sys_root, proc_root


class TestVltOpenLid(unittest.TestCase):
    def setUp(self):
        self.vlt = load_mod(VLT_PATH, "voltrix_vlt_power_cli")
        self.vlt_power = load_mod(VLT_POWER_PATH, "voltrix_vlt_power")

    def test_lenovo_fbswif_roundtrip_preserves_bytes_and_immutable_flag(self):
        with tempfile.TemporaryDirectory() as tmp:
            sys_root, proc_root = make_laptop_roots(Path(tmp))
            # Unrelated Lenovo firmware-attributes (exact Legion Slim 5 layout) should be skipped.
            write_text(sys_root / "class/firmware-attributes/lenovo-wmi-other-0/attributes/cpu_temp/current_value", "85\n")
            fbswif = write_bytes(sys_root / FBSWIF_REL, bytes.fromhex("07 00 00 00 00 aa ec 38"))

            calls: list[list[str]] = []

            def fake_run(cmd, **kwargs):
                calls.append(list(cmd))
                if cmd[0].endswith("lsattr"):
                    return mock.Mock(returncode=0, stdout=f"----i----------------- {fbswif}\n", stderr="")
                return mock.Mock(returncode=0, stdout="", stderr="")

            with (
                mock.patch("os.geteuid", return_value=0),
                mock.patch("shutil.which", side_effect=lambda name: f"/usr/bin/{name}" if name in {"lsattr", "chattr"} else None),
                mock.patch("subprocess.run", side_effect=fake_run),
            ):
                # Initial read
                self.assertEqual(self.vlt_power.read_open_lid(sys_root=sys_root)[0], "none")

                # Enable autostart
                out = io.StringIO()
                with redirect_stdout(out):
                    rc = self.vlt_power.main(["open-lid", "autostart"], sys_root=sys_root, proc_root=proc_root)
                self.assertEqual(rc, 0)
                self.assertIn("open-lid set to autostart (Lenovo UEFI Flip-to-Boot).", out.getvalue())
                self.assertEqual(fbswif.read_bytes(), bytes.fromhex("07 00 00 00 01 aa ec 38"))
                self.assertEqual((sys_root / "bus/platform/devices/PNP0C0D:00/power/wakeup").read_text().strip(), "enabled")
                self.assertEqual(
                    calls,
                    [
                        ["/usr/bin/lsattr", "-d", str(fbswif)],
                        ["/usr/bin/chattr", "-i", str(fbswif)],
                        ["/usr/bin/chattr", "+i", str(fbswif)],
                    ],
                )

                # Idempotent re-enable must not touch chattr or rewrite NVRAM
                calls.clear()
                rc = self.vlt_power.main(["open-lid", "autostart"], sys_root=sys_root, proc_root=proc_root)
                self.assertEqual(rc, 0)
                self.assertEqual(calls, [])

                # Disable via alias "off" -> normalized to "none"; ACPI lid wakeup remains enabled
                out = io.StringIO()
                with redirect_stdout(out):
                    rc = self.vlt_power.main(["open-lid", "off"], sys_root=sys_root, proc_root=proc_root)
                self.assertEqual(rc, 0)
                self.assertIn("open-lid set to none (Lenovo UEFI Flip-to-Boot).", out.getvalue())
                self.assertEqual(fbswif.read_bytes(), bytes.fromhex("07 00 00 00 00 aa ec 38"))
                self.assertEqual((sys_root / "bus/platform/devices/PNP0C0D:00/power/wakeup").read_text().strip(), "enabled")
                self.assertEqual(
                    calls,
                    [
                        ["/usr/bin/lsattr", "-d", str(fbswif)],
                        ["/usr/bin/chattr", "-i", str(fbswif)],
                        ["/usr/bin/chattr", "+i", str(fbswif)],
                    ],
                )

    def test_lenovo_fbswif_restores_immutable_flag_on_write_failure(self):
        with tempfile.TemporaryDirectory() as tmp:
            sys_root, _ = make_laptop_roots(Path(tmp))
            fbswif = write_bytes(sys_root / FBSWIF_REL, bytes.fromhex("07 00 00 00 00 aa ec 38"))
            calls: list[list[str]] = []

            def fake_run(cmd, **kwargs):
                calls.append(list(cmd))
                if cmd[0].endswith("lsattr"):
                    return mock.Mock(returncode=0, stdout=f"----i----------------- {fbswif}\n", stderr="")
                return mock.Mock(returncode=0, stdout="", stderr="")

            with (
                mock.patch("shutil.which", side_effect=lambda name: f"/usr/bin/{name}" if name in {"lsattr", "chattr"} else None),
                mock.patch("subprocess.run", side_effect=fake_run),
                mock.patch("os.write", side_effect=OSError("simulated NVRAM write failure")),
            ):
                with self.assertRaises(OSError):
                    self.vlt_power.set_open_lid("autostart", sys_root=sys_root)

            self.assertEqual(
                calls,
                [
                    ["/usr/bin/lsattr", "-d", str(fbswif)],
                    ["/usr/bin/chattr", "-i", str(fbswif)],
                    ["/usr/bin/chattr", "+i", str(fbswif)],
                ],
            )

    def test_firmware_attributes_backend_thinkpad_and_dell(self):
        with tempfile.TemporaryDirectory() as tmp:
            sys_root, proc_root = make_laptop_roots(Path(tmp))
            attr = sys_root / "class/firmware-attributes/think-lmi/attributes/FlipToBoot"
            write_text(attr / "current_value", "Disable\n")
            write_text(attr / "possible_values", "Enable;Disable\n")

            with mock.patch("os.geteuid", return_value=0):
                self.assertEqual(self.vlt_power.read_open_lid(sys_root=sys_root)[0], "none")
                out = io.StringIO()
                with redirect_stdout(out):
                    rc = self.vlt_power.main(["open-lid", "autostart"], sys_root=sys_root, proc_root=proc_root)
                self.assertEqual(rc, 0)
                self.assertEqual((attr / "current_value").read_text().strip(), "Enable")
                self.assertEqual(self.vlt_power.read_open_lid(sys_root=sys_root)[0], "autostart")
                self.assertIn("firmware-attributes:think-lmi/FlipToBoot", out.getvalue())

                rc = self.vlt_power.main(["open-lid", "none"], sys_root=sys_root, proc_root=proc_root)
                self.assertEqual(rc, 0)
                self.assertEqual((attr / "current_value").read_text().strip(), "Disable")

    def test_platform_sysfs_backend(self):
        with tempfile.TemporaryDirectory() as tmp:
            sys_root, proc_root = make_laptop_roots(Path(tmp))
            attr = write_text(sys_root / "bus/platform/devices/VPC2004:00/flip_to_boot", "0\n")

            with mock.patch("os.geteuid", return_value=0):
                rc = self.vlt_power.main(["open-lid", "autostart"], sys_root=sys_root, proc_root=proc_root)
                self.assertEqual(rc, 0)
                self.assertEqual(attr.read_text().strip(), "1")
                self.assertEqual(self.vlt_power.read_open_lid(sys_root=sys_root)[0], "autostart")

    def test_unsupported_laptop_and_non_laptop_errors(self):
        with tempfile.TemporaryDirectory() as tmp:
            sys_root, proc_root = make_laptop_roots(Path(tmp))
            # No firmware backend created
            err = io.StringIO()
            with mock.patch("os.geteuid", return_value=0), redirect_stderr(err):
                rc = self.vlt_power.main(["open-lid", "autostart"], sys_root=sys_root, proc_root=proc_root)
            self.assertEqual(rc, 1)
            self.assertIn("Flip to Boot", err.getvalue())

            out = io.StringIO()
            with mock.patch.object(self.vlt_power, "effective", return_value={}), redirect_stdout(out):
                rc = self.vlt_power.main(["status"], sys_root=sys_root, proc_root=proc_root)
            self.assertEqual(rc, 0)
            self.assertIn("laptop yes\n", out.getvalue())
            self.assertIn("open-lid unsupported\n", out.getvalue())

            # Non-laptop desktop
            empty_sys = Path(tmp) / "desktop_sys"
            empty_proc = Path(tmp) / "desktop_proc"
            empty_sys.mkdir()
            empty_proc.mkdir()
            err = io.StringIO()
            with mock.patch("os.geteuid", return_value=0), redirect_stderr(err):
                rc = self.vlt_power.main(["open-lid", "autostart"], sys_root=empty_sys, proc_root=empty_proc)
            self.assertEqual(rc, 1)
            self.assertIn("only available on a laptop", err.getvalue())

    def test_status_works_non_root_while_write_requires_root(self):
        with tempfile.TemporaryDirectory() as tmp:
            sys_root, proc_root = make_laptop_roots(Path(tmp))
            write_bytes(sys_root / FBSWIF_REL, bytes.fromhex("07 00 00 00 01 aa ec 38"))

            out = io.StringIO()
            with mock.patch("os.geteuid", return_value=1000), redirect_stdout(out):
                rc = self.vlt_power.main(["open-lid", "status"], sys_root=sys_root, proc_root=proc_root)
            self.assertEqual(rc, 0)
            self.assertIn("open-lid autostart (Lenovo UEFI Flip-to-Boot)", out.getvalue())

            err = io.StringIO()
            with mock.patch("os.geteuid", return_value=1000), redirect_stderr(err):
                rc = self.vlt_power.main(["open-lid", "autostart"], sys_root=sys_root, proc_root=proc_root)
            self.assertEqual(rc, 1)
            self.assertIn("root is required", err.getvalue())

    def test_vlt_cli_dispatch_and_validation(self):
        with mock.patch("sys.argv", ["vlt", "set", "open-lid"]):
            self.assertEqual(self.vlt.main(), 2)
        with mock.patch("sys.argv", ["vlt", "set", "open-lid", "invalid"]):
            self.assertEqual(self.vlt.main(), 2)
        with (
            mock.patch("sys.argv", ["vlt", "set", "open-lid", "autostart"]),
            mock.patch("os.geteuid", return_value=1000),
            mock.patch("subprocess.call", return_value=0) as call_mock,
        ):
            self.assertEqual(self.vlt.main(), 0)
            call_mock.assert_called_once_with(["sudo", "/usr/local/bin/vlt.power", "open-lid", "autostart"])
        with (
            mock.patch("sys.argv", ["vlt", "set", "open-lid", "status"]),
            mock.patch("os.geteuid", return_value=1000),
            mock.patch("subprocess.call", return_value=0) as call_mock,
        ):
            self.assertEqual(self.vlt.main(), 0)
            call_mock.assert_called_once_with(["/usr/local/bin/vlt.power", "open-lid", "status"])


if __name__ == "__main__":
    unittest.main()
