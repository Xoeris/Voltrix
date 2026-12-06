"""Offline tests for `vlt set/get rendering-mode` (Manager/vlt) in a scratch config dir."""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

VLT = Path(__file__).resolve().parents[1] / "vlt"


class RenderingModeTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.env = {**os.environ, "XDG_CONFIG_HOME": self.tmp.name}
        self.path = Path(self.tmp.name) / "voltrix" / "rendering-mode.json"

    def tearDown(self):
        self.tmp.cleanup()

    def vlt(self, *args):
        return subprocess.run([sys.executable, str(VLT), *args], env=self.env, capture_output=True, text=True)

    def test_system_mode_and_per_app_overrides(self):
        self.assertEqual(self.vlt("set", "rendering-mode", "gpu").returncode, 0)
        self.vlt("set", "rendering-mode", "cpu", "Telegram")
        self.vlt("set", "rendering-mode", "both", "telegram")  # same app, other case: replaced, not added
        self.assertEqual(json.loads(self.path.read_text()), {"mode": "gpu", "apps": {"telegram": "both"}})
        self.assertIn("GPU (NVIDIA)", self.vlt("get", "rendering-mode").stdout)
        self.vlt("set", "rendering-mode", "reset", "Telegram")
        self.vlt("set", "rendering-mode", "both")
        self.assertEqual(json.loads(self.path.read_text()), {"apps": {}})

    def test_auto_mode(self):
        self.assertEqual(self.vlt("set", "rendering-mode", "auto").returncode, 0)
        self.assertEqual(json.loads(self.path.read_text())["mode"], "auto")
        self.assertIn("like Windows 11", self.vlt("get", "rendering-mode").stdout)

    def test_rejects_bad_input(self):
        self.assertEqual(self.vlt("set", "rendering-mode", "turbo").returncode, 2)
        self.assertEqual(self.vlt("set", "rendering-mode", "reset").returncode, 2)


if __name__ == "__main__":
    unittest.main()
