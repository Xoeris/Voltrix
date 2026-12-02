"""Offline tests for `vlt set/get effectcraft` (manager/vlt) in a scratch HOME, with a stand-in pgrep."""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

VLT = Path(__file__).resolve().parents[1] / "vlt"
DESKTOP = Path("/usr/share/applications/ai.storyteller.effectcraft.desktop")


class EffectCraftCommandTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        home = Path(self.tmp.name)
        self.prefs = home / ".config" / "effectcraft" / "prefs.json"
        self.prefs.parent.mkdir(parents=True)
        self.prefs.write_text(json.dumps({"general": {"x": 1}, "memory": {"ramReservedGb": 0, "reduceCacheWhenLow": False, "gpuFramesInFlight": "3"}}))
        self.bin = home / "bin"
        self.bin.mkdir()
        self.override = home / ".local" / "share" / "applications" / "ai.storyteller.effectcraft.desktop"
        self.env = {**os.environ, "HOME": str(home), "XDG_CONFIG_HOME": str(home / ".config"),
                    "XDG_DATA_HOME": str(home / ".local" / "share"), "PATH": f"{self.bin}:{os.environ['PATH']}"}
        self.set_running(False)

    def tearDown(self):
        self.tmp.cleanup()

    def set_running(self, running):
        pgrep = self.bin / "pgrep"
        pgrep.write_text(f"#!/bin/sh\nexit {0 if running else 1}\n")
        pgrep.chmod(0o755)

    def vlt(self, *args):
        return subprocess.run([sys.executable, str(VLT), *args], env=self.env, capture_output=True, text=True)

    def test_gpu_frames_and_ram_reserve_edit_prefs_with_backup(self):
        self.assertEqual(self.vlt("set", "effectcraft", "gpu-frames", "1").returncode, 0)
        self.assertEqual(self.vlt("set", "effectcraft", "ram-reserve", "4").returncode, 0)
        prefs = json.loads(self.prefs.read_text())
        self.assertEqual(prefs["memory"], {"ramReservedGb": 4, "reduceCacheWhenLow": True, "gpuFramesInFlight": "1"})
        self.assertEqual(prefs["general"], {"x": 1})  # untouched
        self.assertTrue(list(self.prefs.parent.glob("prefs.json.vlt-*.bak")))
        self.assertEqual(self.vlt("set", "effectcraft", "gpu-frames", "99").returncode, 2)

    def test_refuses_while_effectcraft_runs(self):
        self.set_running(True)
        result = self.vlt("set", "effectcraft", "gpu-frames", "1")
        self.assertEqual(result.returncode, 1)
        self.assertEqual(json.loads(self.prefs.read_text())["memory"]["gpuFramesInFlight"], "3")

    @unittest.skipUnless(DESKTOP.exists(), "EffectCraft is not installed")
    def test_gpu_memcap_override_and_default(self):
        self.set_running(True)  # the launcher override does not need EffectCraft closed
        self.assertEqual(self.vlt("set", "effectcraft", "gpu-memcap", "6000").returncode, 0)
        text = self.override.read_text()
        self.assertIn("Exec=env EFFECTCRAFT_GPU_MEMCAP_MB=6000 effectcraft", text)
        self.vlt("set", "effectcraft", "gpu-memcap", "6500")
        self.assertEqual(self.override.read_text().count("EFFECTCRAFT_GPU_MEMCAP_MB="), text.count("EFFECTCRAFT_GPU_MEMCAP_MB="))
        self.assertIn("6500", self.vlt("get", "effectcraft").stdout)
        self.vlt("set", "effectcraft", "gpu-memcap", "default")
        self.assertFalse(self.override.exists())


if __name__ == "__main__":
    unittest.main()
