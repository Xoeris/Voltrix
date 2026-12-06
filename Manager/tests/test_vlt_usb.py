"""Offline unit tests for `vlt set usb max|balance|status` and `Manager/vlt.usb`."""
from importlib.machinery import SourceFileLoader
from pathlib import Path
from types import ModuleType
import os
import tempfile
import unittest
from unittest import mock

VLT_PATH = Path(__file__).resolve().parents[1] / "vlt"
VLT_USB_PATH = Path(__file__).resolve().parents[1] / "vlt.usb"


def load_mod(path: Path, name: str) -> ModuleType:
    loader = SourceFileLoader(name, str(path))
    mod = ModuleType(loader.name)
    mod.__file__ = str(path)
    loader.exec_module(mod)
    return mod


def write(path: Path, content: str) -> Path:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(content, encoding="utf-8")
    return path


class TestVltSetUsb(unittest.TestCase):
    def setUp(self):
        self.vlt = load_mod(VLT_PATH, "voltrix_vlt_usb_cli")
        self.vlt_usb = load_mod(VLT_USB_PATH, "voltrix_vlt_usb")

    def _build_fake_sys(self, root: Path) -> Path:
        # usbcore
        write(root / "module/usbcore/parameters/autosuspend", "2\n")
        write(root / "module/usbcore/parameters/authorized_default", "0\n")
        write(root / "module/usbcore/parameters/usbfs_memory_mb", "16\n")
        # USB 3.2 root hub + plugged MTP tablet + internal BT device
        write(root / "bus/usb/devices/usb2/speed", "20000\n")
        write(root / "bus/usb/devices/usb2/authorized_default", "0\n")
        write(root / "bus/usb/devices/usb2/power/control", "auto\n")
        write(root / "bus/usb/devices/3-3/product", "Lenovo Idea Tab Pro Gen 2\n")
        write(root / "bus/usb/devices/3-3/authorized", "0\n")
        write(root / "bus/usb/devices/3-3/power/control", "auto\n")
        write(root / "bus/usb/devices/3-3/power/autosuspend", "2\n")
        write(root / "bus/usb/devices/3-3/power/autosuspend_delay_ms", "2000\n")
        write(root / "bus/usb/devices/3-3/power/usb2_hardware_lpm", "enabled\n")
        write(root / "bus/usb/devices/3-3/3-3:1.0/bInterfaceClass", "06\n")
        write(root / "bus/usb/devices/3-3/3-3:1.0/interface", "MTP\n")
        # PCI USB3/Thunderbolt controllers
        write(root / "bus/pci/devices/0000:00:0d.0/class", "0x0c0330\n")
        write(root / "bus/pci/devices/0000:00:0d.0/power/control", "auto\n")
        # Thunderbolt domain + device
        write(root / "module/thunderbolt/parameters/xdomain", "Y\n")
        write(root / "bus/thunderbolt/devices/0-1/authorized", "0\n")
        # Fast charging + platform usb_charging
        write(root / "class/power_supply/BAT1/charge_types", "Fast [Standard] Long_Life\n")
        write(root / "bus/platform/drivers/ideapad_acpi/VPC2004:00/usb_charging", "0\n")
        return root

    def test_apply_max_and_balance_on_fake_sysfs(self):
        with tempfile.TemporaryDirectory() as tmp:
            sys_root = self._build_fake_sys(Path(tmp) / "sys")
            with (
                mock.patch("os.geteuid", return_value=0),
                mock.patch("shutil.which", side_effect=lambda name: f"/usr/bin/{name}" if name in {"modprobe", "boltctl"} else None),
                mock.patch("subprocess.run", return_value=mock.Mock(returncode=0, stdout="uuid: 1111-2222\n")) as run_mock,
            ):
                res = self.vlt_usb.apply("max", sys_root=sys_root)

            self.assertEqual((sys_root / "module/usbcore/parameters/autosuspend").read_text(), "-1")
            self.assertEqual((sys_root / "module/usbcore/parameters/authorized_default").read_text(), "1")
            self.assertEqual((sys_root / "module/usbcore/parameters/usbfs_memory_mb").read_text(), "128")
            self.assertEqual((sys_root / "bus/usb/devices/usb2/authorized_default").read_text(), "1")
            self.assertEqual((sys_root / "bus/usb/devices/3-3/authorized").read_text(), "1")
            self.assertEqual((sys_root / "bus/usb/devices/3-3/power/control").read_text(), "on")
            self.assertEqual((sys_root / "bus/usb/devices/3-3/power/usb2_hardware_lpm").read_text(), "disabled")
            self.assertEqual((sys_root / "bus/pci/devices/0000:00:0d.0/power/control").read_text(), "on")
            self.assertEqual((sys_root / "bus/thunderbolt/devices/0-1/authorized").read_text(), "1")
            self.assertEqual((sys_root / "class/power_supply/BAT1/charge_types").read_text(), "Fast")
            self.assertEqual((sys_root / "bus/platform/drivers/ideapad_acpi/VPC2004:00/usb_charging").read_text(), "1")
            self.assertEqual(res["usb"]["mtp_devices"], ["Lenovo Idea Tab Pro Gen 2"])
            self.assertEqual(res["usb"]["usb3_controllers"], ["usb2:20000M"])
            self.assertEqual(res["thunderbolt"]["devices_authorized"], 1)
            self.assertTrue(any("thunderbolt-net" in call.args[0] for call in run_mock.call_args_list))
            self.assertTrue(any(call.args[0] == ["/usr/bin/boltctl", "authorize", "1111-2222"] for call in run_mock.call_args_list))

            write(sys_root / "class/power_supply/BAT1/charge_types", "[Fast] Standard Long_Life\n")
            self.vlt_usb.apply("balance", sys_root=sys_root)
            self.assertEqual((sys_root / "module/usbcore/parameters/autosuspend").read_text(), "2")
            self.assertEqual((sys_root / "bus/usb/devices/3-3/power/control").read_text(), "auto")
            self.assertEqual((sys_root / "class/power_supply/BAT1/charge_types").read_text(), "Standard")
            self.assertEqual((sys_root / "bus/platform/drivers/ideapad_acpi/VPC2004:00/usb_charging").read_text(), "0")

    def test_cli_validation_and_dispatch(self):
        with mock.patch("sys.argv", ["vlt", "set", "usb", "invalid"]):
            self.assertEqual(self.vlt.main(), 2)
        with mock.patch("sys.argv", ["vlt", "set", "usb"]):
            self.assertEqual(self.vlt.main(), 2)
        with (
            mock.patch("sys.argv", ["vlt", "set", "usb", "max"]),
            mock.patch("os.geteuid", return_value=1000),
            mock.patch("subprocess.call", return_value=0) as call_mock,
        ):
            self.assertEqual(self.vlt.main(), 0)
            call_mock.assert_called_once_with(["sudo", "/usr/local/bin/vlt.usb", "max"])


if __name__ == "__main__":
    unittest.main()
