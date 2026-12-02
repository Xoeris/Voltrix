"""Offline unit tests for `vlt set audio lock|unlock` and `manager/vlt.audio`."""
from contextlib import redirect_stderr, redirect_stdout
from importlib.machinery import SourceFileLoader
import io
import json
from pathlib import Path
import sys
import tempfile
from types import ModuleType
import unittest
from unittest import mock

VLT_PATH = Path(__file__).resolve().parents[1] / "vlt"
VLT_AUDIO_PATH = Path(__file__).resolve().parents[1] / "vlt.audio"


def load_mod(path: Path, name: str) -> ModuleType:
    loader = SourceFileLoader(name, str(path))
    mod = ModuleType(loader.name)
    mod.__file__ = str(path)
    sys.modules[name] = mod
    loader.exec_module(mod)
    return mod


class TestVltAudioEvents(unittest.TestCase):
    def setUp(self):
        self.vlt = load_mod(VLT_PATH, "voltrix_vlt_audio_cli")
        self.vlt_audio = load_mod(VLT_AUDIO_PATH, "voltrix_vlt_audio")

    def test_set_status_and_clear_lock_and_unlock_sounds(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            cfg = root / "config"
            lock_wav = root / "lock.wav"
            unlock_mp3 = root / "unlock.mp3"
            lock_wav.write_bytes(b"RIFF\x24\x00\x00\x00WAVEfmt ")
            unlock_mp3.write_bytes(b"ID3\x03\x00\x00\x00\x00\x00\x00")

            out = io.StringIO()
            with redirect_stdout(out):
                self.assertEqual(self.vlt_audio.main(["lock", str(lock_wav)], config_home=cfg), 0)
                self.assertEqual(self.vlt_audio.main(["unlock", str(unlock_mp3)], config_home=cfg), 0)
                self.assertEqual(self.vlt_audio.main(["charging", str(lock_wav)], config_home=cfg), 0)
            self.assertIn(str(lock_wav.resolve()), out.getvalue())
            self.assertIn(str(unlock_mp3.resolve()), out.getvalue())

            saved = json.loads((cfg / "voltrix/audio-events.json").read_text(encoding="utf-8"))
            self.assertEqual(saved["lock"], str(lock_wav.resolve()))
            self.assertEqual(saved["unlock"], str(unlock_mp3.resolve()))
            self.assertEqual(saved["charging"], str(lock_wav.resolve()))

            out = io.StringIO()
            with redirect_stdout(out):
                self.assertEqual(self.vlt_audio.main(["status"], config_home=cfg), 0)
            self.assertIn(f"audio lock: {lock_wav.resolve()}", out.getvalue())
            self.assertIn(f"audio unlock: {unlock_mp3.resolve()}", out.getvalue())
            self.assertIn(f"audio charging: {lock_wav.resolve()}", out.getvalue())

            self.assertEqual(self.vlt_audio.main(["lock", "none"], config_home=cfg), 0)
            saved = json.loads((cfg / "voltrix/audio-events.json").read_text(encoding="utf-8"))
            self.assertIsNone(saved["lock"])
            self.assertEqual(saved["unlock"], str(unlock_mp3.resolve()))

    def test_rejects_missing_empty_and_non_audio_files(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            cfg = root / "config"
            err = io.StringIO()
            with redirect_stderr(err):
                self.assertEqual(self.vlt_audio.main(["lock", str(root / "missing.wav")], config_home=cfg), 1)
            self.assertIn("not found", err.getvalue().lower())

            empty = root / "empty.wav"
            empty.write_bytes(b"")
            with redirect_stderr(io.StringIO()):
                self.assertEqual(self.vlt_audio.main(["lock", str(empty)], config_home=cfg), 1)

            txt = root / "notes.txt"
            txt.write_text("hello", encoding="utf-8")
            with mock.patch("shutil.which", return_value=None), redirect_stderr(io.StringIO()):
                self.assertEqual(self.vlt_audio.main(["unlock", str(txt)], config_home=cfg), 1)

    def test_play_routes_through_ariasphere_when_available(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            cfg = root / "config"
            lock_wav = root / "lock.wav"
            lock_wav.write_bytes(b"RIFF\x24\x00\x00\x00WAVEfmt ")
            self.vlt_audio.set_event_audio("lock", str(lock_wav), config_home=cfg)

            calls = []

            def fake_run(cmd, **kwargs):
                calls.append((list(cmd), kwargs.get("env", {})))
                if cmd[0].endswith("pactl"):
                    return mock.Mock(returncode=0, stdout="42\tariasphere_sink\tPipeWire\n")
                return mock.Mock(returncode=0, stdout="", stderr="")

            with (
                mock.patch("shutil.which", side_effect=lambda name: f"/usr/bin/{name}" if name in {"pactl", "paplay"} else None),
                mock.patch("subprocess.run", side_effect=fake_run),
            ):
                self.assertTrue(self.vlt_audio.play_event_audio("lock", config_home=cfg))

            pa_call = [c for c in calls if c[0][0].endswith("paplay")][0]
            self.assertIn("--device=ariasphere_sink", pa_call[0])
            self.assertEqual(pa_call[1].get("PULSE_SINK"), "ariasphere_sink")
            self.assertEqual(pa_call[1].get("PIPEWIRE_NODE"), "ariasphere_sink")

    def test_play_routes_directly_to_hardware_sink_when_available(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            cfg = root / "config"
            unlock_wav = root / "unlock.wav"
            unlock_wav.write_bytes(b"RIFF\x24\x00\x00\x00WAVEfmt ")
            self.vlt_audio.set_event_audio("unlock", str(unlock_wav), config_home=cfg)
            self.vlt_audio.set_system_volume(80, config_home=cfg)

            calls = []

            def fake_run(cmd, **kwargs):
                calls.append((list(cmd), kwargs.get("env", {})))
                if cmd[0].endswith("pactl") and "sinks" in cmd:
                    return mock.Mock(returncode=0, stdout="39\tariasphere_sink\tPipeWire\n64\talsa_output.pci-0000_01_00.1.hdmi-stereo\tPipeWire\tRUNNING\n")
                return mock.Mock(returncode=0, stdout="", stderr="")

            with (
                mock.patch("shutil.which", side_effect=lambda name: f"/usr/bin/{name}" if name in {"pactl", "paplay"} else None),
                mock.patch("subprocess.run", side_effect=fake_run),
            ):
                self.assertTrue(self.vlt_audio.play_event_audio("unlock", config_home=cfg))

            pa_call = [c for c in calls if c[0][0].endswith("paplay")][0]
            self.assertIn("--device=alsa_output.pci-0000_01_00.1.hdmi-stereo", pa_call[0])
            self.assertEqual(pa_call[1].get("PULSE_SINK"), "alsa_output.pci-0000_01_00.1.hdmi-stereo")
            # Shared scale: 80 on the slider is 80% PulseAudio, exactly like Media.
            expected_pa_vol = str(int(round(65536 * self.vlt_audio.slider_to_pa_percent(80) / 100)))
            self.assertIn(f"--volume={expected_pa_vol}", pa_call[0])

    def test_vlt_cli_dispatch(self):
        expected = str(VLT_AUDIO_PATH)
        with (
            mock.patch("sys.argv", ["vlt", "set", "audio", "lock", "/tmp/lock.wav"]),
            mock.patch("subprocess.call", return_value=0) as call_mock,
        ):
            self.assertEqual(self.vlt.main(), 0)
            call_mock.assert_called_once_with([expected, "lock", "/tmp/lock.wav"])

        with (
            mock.patch("sys.argv", ["vlt", "set", "audio", "unlock", "/tmp/unlock.ogg"]),
            mock.patch("subprocess.call", return_value=0) as call_mock,
        ):
            self.assertEqual(self.vlt.main(), 0)
            call_mock.assert_called_once_with([expected, "unlock", "/tmp/unlock.ogg"])

        with (
            mock.patch("sys.argv", ["vlt", "set", "audio", "charging", "/tmp/charging.wav"]),
            mock.patch("subprocess.call", return_value=0) as call_mock,
        ):
            self.assertEqual(self.vlt.main(), 0)
            call_mock.assert_called_once_with([expected, "charging", "/tmp/charging.wav"])

        # Existing audio volume / mute commands must remain routed to vlt.hardware
        with (
            mock.patch("sys.argv", ["vlt", "set", "audio", "volume", "80"]),
            mock.patch("subprocess.call", return_value=0) as call_mock,
        ):
            self.assertEqual(self.vlt.main(), 0)
            call_mock.assert_called_once_with(["vlt.hardware", "audio-volume", "80"])

        with (
            mock.patch("sys.argv", ["vlt", "set", "audio", "mute"]),
            mock.patch("subprocess.call", return_value=0) as call_mock,
        ):
            self.assertEqual(self.vlt.main(), 0)
            call_mock.assert_called_once_with(["vlt.hardware", "audio-mute"])


if __name__ == "__main__":
    unittest.main()
