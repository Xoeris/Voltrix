"""Offline tests for Manager/vlt.memory: size parsing, fstab editing and the swap-file guard."""
from importlib.machinery import SourceFileLoader
from pathlib import Path
import os
import sys
import tempfile
from types import ModuleType
import unittest

PATH = Path(__file__).resolve().parents[1] / "vlt.memory"


def load():
    loader = SourceFileLoader("vlt_memory_mod", str(PATH))
    mod = ModuleType(loader.name)
    mod.__file__ = str(PATH)
    sys.modules[loader.name] = mod
    loader.exec_module(mod)
    return mod


class VltMemoryTests(unittest.TestCase):
    def setUp(self):
        self.m = load()

    def test_zram_sizes(self):
        self.assertEqual(self.m.parse_zram_size("50%"), "ram * 50 / 100")
        self.assertEqual(self.m.parse_zram_size("100%"), "ram")
        self.assertEqual(self.m.parse_zram_size("8G"), "8192")
        for bad in ("0%", "500%", "lots", "-4G", ""):
            with self.assertRaises(ValueError):
                self.m.parse_zram_size(bad)

    def test_fstab_keeps_other_lines_and_one_swapfile_entry(self):
        fstab = "# comment\nUUID=abc / ext4 rw 0 1\n/swapfile none swap defaults 0 0\n"
        on = self.m.fstab_with_swapfile(fstab, True)
        self.assertEqual(on.count("/swapfile"), 1)
        self.assertIn("UUID=abc / ext4 rw 0 1", on)
        self.assertEqual(self.m.fstab_with_swapfile(on, True), on)  # idempotent
        off = self.m.fstab_with_swapfile(on, False)
        self.assertNotIn("/swapfile", off)
        self.assertEqual(off, "# comment\nUUID=abc / ext4 rw 0 1\n")

    def test_only_real_swap_files_count(self):
        page = os.sysconf("SC_PAGE_SIZE")
        with tempfile.TemporaryDirectory() as tmp:
            swap = Path(tmp) / "swap"
            swap.write_bytes(b"\0" * (page - 10) + b"SWAPSPACE2" + b"\0" * 16)
            data = Path(tmp) / "data"
            data.write_bytes(b"important" * 1000)
            self.assertTrue(self.m.is_swap_file(swap))
            self.assertFalse(self.m.is_swap_file(data))
            self.assertFalse(self.m.is_swap_file(Path(tmp) / "missing"))


if __name__ == "__main__":
    unittest.main()
