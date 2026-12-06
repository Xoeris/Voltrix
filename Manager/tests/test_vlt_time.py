"""Offline unit tests for `vlt set time` in Manager/vlt."""
from importlib.machinery import SourceFileLoader
from pathlib import Path
from types import ModuleType
import os
import tempfile
import unittest
from unittest import mock

VLT_PATH = Path(__file__).resolve().parents[1] / "vlt"


def load_vlt() -> ModuleType:
    loader = SourceFileLoader("voltrix_vlt_under_test", str(VLT_PATH))
    mod = ModuleType(loader.name)
    mod.__file__ = str(VLT_PATH)
    loader.exec_module(mod)
    return mod


class TestVltSetTime(unittest.TestCase):
    def setUp(self):
        self.vlt = load_vlt()

    def test_resolve_timezone_spec_valid_and_posix_inverted(self):
        cases = [
            ("gmt+7", ("Etc/GMT-7", "GMT+7")),
            ("gmt + 7", ("Etc/GMT-7", "GMT+7")),
            ("GMT+7", ("Etc/GMT-7", "GMT+7")),
            ("utc+7", ("Etc/GMT-7", "GMT+7")),
            ("gmt 7", ("Etc/GMT-7", "GMT+7")),
            ("gmt+7:00", ("Etc/GMT-7", "GMT+7")),
            ("gmt-5", ("Etc/GMT+5", "GMT-5")),
            ("gmt - 5", ("Etc/GMT+5", "GMT-5")),
            ("utc-12", ("Etc/GMT+12", "GMT-12")),
            ("gmt+14", ("Etc/GMT-14", "GMT+14")),
            ("gmt+0", ("Etc/UTC", "GMT+0")),
            ("gmt-0", ("Etc/UTC", "GMT+0")),
            ("gmt0", ("Etc/UTC", "GMT+0")),
            ("gmt", ("Etc/UTC", "GMT+0")),
            ("utc", ("Etc/UTC", "GMT+0")),
            ("gmt+5:30", ("Asia/Kolkata", "GMT+5:30")),
            ("gmt+5.5", ("Asia/Kolkata", "GMT+5:30")),
        ]
        for spec, expected in cases:
            self.assertEqual(self.vlt.resolve_timezone_spec(spec), expected, spec)

    def test_resolve_timezone_spec_rejects_invalid(self):
        for bad in ("", "   ", "gmt+15", "gmt-13", "gmt+7:99", "gmt +", "asia/jakarta", "bogus", "../etc/passwd"):
            self.assertIsNone(self.vlt.resolve_timezone_spec(bad), bad)

    def test_set_time_gmt_offset_and_unquoted_args(self):
        calls = []
        with tempfile.TemporaryDirectory() as tmp:
            old_state = os.environ.get("XDG_STATE_HOME")
            os.environ["XDG_STATE_HOME"] = tmp
            try:
                with (
                    mock.patch.object(self.vlt, "current_system_timezone", return_value="Asia/Jakarta"),
                    mock.patch.object(self.vlt, "run_timedatectl", side_effect=lambda *a: calls.append(a) or 0),
                ):
                    self.assertEqual(self.vlt.set_time(["gmt + 7"]), 0)
                    self.assertEqual(self.vlt.set_time(["gmt", "+", "7"]), 0)
                    self.assertEqual(self.vlt.set_time(["gmt-5"]), 0)
                self.assertEqual(calls, [
                    ("set-timezone", "Etc/GMT-7"),
                    ("set-timezone", "Etc/GMT-7"),
                    ("set-timezone", "Etc/GMT+5"),
                ])
                self.assertEqual(self.vlt.load_remembered_auto_timezone(), "Asia/Jakarta")
            finally:
                if old_state is None:
                    os.environ.pop("XDG_STATE_HOME", None)
                else:
                    os.environ["XDG_STATE_HOME"] = old_state

    def test_set_time_invalid_returns_exit_2_without_calling_timedatectl(self):
        with mock.patch.object(self.vlt, "run_timedatectl") as mock_ctl:
            self.assertEqual(self.vlt.set_time(["gmt+99"]), 2)
            self.assertEqual(self.vlt.set_time([]), 2)
            mock_ctl.assert_not_called()

    def test_set_time_auto_enables_ntp_and_falls_back_when_offline(self):
        calls = []
        with tempfile.TemporaryDirectory() as tmp:
            old_state = os.environ.get("XDG_STATE_HOME")
            os.environ["XDG_STATE_HOME"] = tmp
            try:
                self.vlt.remember_auto_timezone("Asia/Jakarta")

                def fake_urlopen(*_a, **_kw):
                    raise OSError("offline")

                with (
                    mock.patch("urllib.request.urlopen", side_effect=fake_urlopen),
                    mock.patch.object(self.vlt, "current_system_timezone", return_value="Etc/GMT-7"),
                    mock.patch.object(self.vlt, "run_timedatectl", side_effect=lambda *a: calls.append(a) or 0),
                ):
                    self.assertEqual(self.vlt.set_time(["auto"]), 0)
                self.assertEqual(calls, [
                    ("set-ntp", "true"),
                    ("set-timezone", "Asia/Jakarta"),
                ])
            finally:
                if old_state is None:
                    os.environ.pop("XDG_STATE_HOME", None)
                else:
                    os.environ["XDG_STATE_HOME"] = old_state

    def test_detect_auto_timezone_ignores_traversal_and_picks_valid_geoip(self):
        class FakeResp:
            def __init__(self, payload: bytes):
                self._payload = payload
            def __enter__(self): return self
            def __exit__(self, *_a): return False
            def read(self, _n=8192): return self._payload

        responses = iter([
            FakeResp(b"../../etc/passwd\n"),
            FakeResp(b'{"success": true, "timezone": {"id": "Asia/Jakarta"}}'),
        ])
        with mock.patch("urllib.request.urlopen", side_effect=lambda *_a, **_kw: next(responses)):
            self.assertEqual(self.vlt.detect_auto_timezone(), "Asia/Jakarta")


if __name__ == "__main__":
    unittest.main()
