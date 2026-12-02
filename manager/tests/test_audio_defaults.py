"""Offline tests for manager/vlt.hardware Ariasphere global-volume sync & fallback defaults."""
from importlib.machinery import SourceFileLoader
import json
from pathlib import Path
from types import ModuleType, SimpleNamespace
import tempfile
import unittest
from unittest import mock

VLT_HW_PATH = Path(__file__).resolve().parents[1] / "vlt.hardware"


def load_hw() -> ModuleType:
    loader = SourceFileLoader("voltrix_vlt_hw_under_test", str(VLT_HW_PATH))
    mod = ModuleType(loader.name)
    mod.__file__ = str(VLT_HW_PATH)
    loader.exec_module(mod)
    return mod


class TestAudioDefaultVolumes(unittest.TestCase):
    def test_sync_sinks_to_ariasphere_preserves_per_device_volumes_and_syncs_active_only(self):
        hw = load_hw()
        with tempfile.TemporaryDirectory() as tmp:
            tmp_path = Path(tmp)
            calls = []
            sinks_payload = json.dumps([
                {"index": 43, "name": "ariasphere_sink", "mute": False, "volume": {"front-left": {"value_percent": "50%"}}},
                {"index": 70, "name": "alsa_output.pci-0000_01_00.1.hdmi-stereo", "active_port": "hdmi-output-0", "mute": False, "volume": {"front-left": {"value_percent": "80%"}}},
                {"index": 71, "name": "alsa_output.pci-0000_00_1f.3.analog-stereo", "active_port": "analog-output-speaker", "mute": True, "volume": {"front-left": {"value_percent": "50%"}}},
                {"index": 72, "name": "auto_null", "mute": False, "volume": {"front-left": {"value_percent": "100%"}}},
            ])
            (tmp_path / "audio-device-volumes.json").write_text(json.dumps({
                "version": 1,
                "active_device_key": "alsa_output.pci-0000_00_1f.3.analog-stereo::analog-output-speaker",
                "devices": {
                    "alsa_output.pci-0000_00_1f.3.analog-stereo::analog-output-speaker": {"volume": 50, "mute": False},
                    "alsa_output.pci-0000_01_00.1.hdmi-stereo::hdmi-output-0": {"volume": 80, "mute": False},
                },
            }))

            def fake_check_output(cmd, **_kw):
                if cmd == ["pactl", "-f", "json", "list", "sinks"]:
                    return sinks_payload
                if cmd == ["pactl", "get-default-sink"]:
                    return "ariasphere_sink\n"
                return ""

            def fake_run(cmd, **_kw):
                calls.append(cmd)
                return SimpleNamespace(returncode=0)

            with mock.patch.object(hw, "config_file", side_effect=lambda name: tmp_path / name), \
                 mock.patch.object(hw, "_ariasphere_target_output_name", return_value="alsa_output.pci-0000_00_1f.3.analog-stereo"), \
                 mock.patch.object(hw.subprocess, "check_output", side_effect=fake_check_output), \
                 mock.patch.object(hw.subprocess, "run", side_effect=fake_run):
                afx_id = hw.sync_sinks_to_ariasphere("pactl", changed_sink_id=43)

            self.assertEqual(afx_id, 43)
            self.assertFalse(any("set-source-volume" in c for c in calls))
            # Active hardware sink unmutes to match Ariasphere, while inactive HDMI sink is NOT overwritten!
            self.assertIn(["pactl", "set-sink-mute", "alsa_output.pci-0000_00_1f.3.analog-stereo", "0"], calls)
            self.assertFalse(any("hdmi-stereo" in c for c in calls))
            self.assertFalse(any("auto_null" in c for c in calls))

    def test_per_device_volume_shared_preferences_restores_speaker_50_and_headset_35(self):
        hw = load_hw()
        with tempfile.TemporaryDirectory() as tmp:
            tmp_path = Path(tmp)
            calls = []
            state = {
                "active_port": "analog-output-speaker",
                "hw_vol": 50,
                "afx_vol": 50,
            }

            def fake_check_output(cmd, **_kw):
                if cmd == ["pactl", "-f", "json", "list", "sinks"]:
                    return json.dumps([
                        {"index": 43, "name": "ariasphere_sink", "mute": False,
                         "volume": {"front-left": {"value_percent": f"{state['afx_vol']}%"}}},
                        {"index": 71, "name": "alsa_output.pci-0000_00_1f.3.analog-stereo",
                         "active_port": state["active_port"], "mute": False,
                         "volume": {"front-left": {"value_percent": f"{state['hw_vol']}%"}}},
                    ])
                if cmd == ["pactl", "get-default-sink"]:
                    return "ariasphere_sink\n"
                return ""

            def fake_run(cmd, **_kw):
                calls.append(cmd)
                if len(cmd) >= 4 and cmd[1] == "set-sink-volume":
                    pct = int(cmd[3].rstrip("%"))
                    if cmd[2] == "ariasphere_sink":
                        state["afx_vol"] = pct
                    elif cmd[2] == "alsa_output.pci-0000_00_1f.3.analog-stereo":
                        state["hw_vol"] = pct
                return SimpleNamespace(returncode=0)

            with mock.patch.object(hw, "config_file", side_effect=lambda name: tmp_path / name), \
                 mock.patch.object(hw, "_ariasphere_target_output_name", return_value="alsa_output.pci-0000_00_1f.3.analog-stereo"), \
                 mock.patch.object(hw.subprocess, "check_output", side_effect=fake_check_output), \
                 mock.patch.object(hw.subprocess, "run", side_effect=fake_run):
                # 1. Start on Built-In Laptop Speaker at 50%
                hw.sync_sinks_to_ariasphere("pactl")
                # 2. Plug in Headset -> port switches to headphones, set volume to 35%
                state["active_port"] = "analog-output-headphones"
                hw.sync_sinks_to_ariasphere("pactl", changed_sink_id=71)
                state["afx_vol"] = 35
                hw.sync_sinks_to_ariasphere("pactl", changed_sink_id=43)
                self.assertEqual((state["hw_vol"], state["afx_vol"]), (100, 35))

                # 3. Unplug Headset -> port switches back to speaker -> must restore 50%!
                calls.clear()
                state["active_port"] = "analog-output-speaker"
                hw.sync_sinks_to_ariasphere("pactl", changed_sink_id=71)
                self.assertEqual(state["hw_vol"], 100)
                self.assertEqual(state["afx_vol"], 50)

                # 4. Plug Headset back in -> port switches to headphones -> must restore 35%!
                calls.clear()
                state["active_port"] = "analog-output-headphones"
                hw.sync_sinks_to_ariasphere("pactl", changed_sink_id=71)
                self.assertEqual((state["hw_vol"], state["afx_vol"]), (100, 35))
                self.assertEqual(state["afx_vol"], 35)

            prefs = json.loads((tmp_path / "audio-device-volumes.json").read_text())
            self.assertEqual(prefs["devices"]["alsa_output.pci-0000_00_1f.3.analog-stereo::analog-output-speaker"]["volume"], 50)
            self.assertEqual(prefs["devices"]["alsa_output.pci-0000_00_1f.3.analog-stereo::analog-output-headphones"]["volume"], 35)

    def test_bluetooth_headset_device_key_normalizes_instance_suffix(self):
        hw = load_hw()
        self.assertEqual(
            hw.audio_output_device_key("bluez_output.aa_bb_cc_dd_ee_ff.1"),
            "bluez_output.AA_BB_CC_DD_EE_FF",
        )
        self.assertEqual(
            hw.audio_output_device_key("bluez_sink.AA_BB_CC_DD_EE_FF.a2dp_sink"),
            "bluez_output.AA_BB_CC_DD_EE_FF",
        )

    def test_fallback_initializes_unseen_non_ariasphere_sinks_once_when_offline(self):
        hw = load_hw()
        with tempfile.TemporaryDirectory() as tmp:
            state_path = Path(tmp) / "audio-default-volumes.json"
            calls = []

            def fake_check_output(cmd, **_kw):
                if cmd == ["pactl", "list", "short", "sinks"]:
                    return "43\tariasphere_sink\n70\talsa_output.pci-0000_01_00.1.hdmi-stereo\n60\tauto_null\n"
                return ""

            def fake_run(cmd, **_kw):
                calls.append(cmd)
                return SimpleNamespace(returncode=0)

            with mock.patch.object(hw, "config_file", return_value=state_path), \
                 mock.patch.object(hw.subprocess, "check_output", side_effect=fake_check_output), \
                 mock.patch.object(hw.subprocess, "run", side_effect=fake_run):
                hw.ensure_default_audio_volumes("pactl")
                self.assertEqual(calls, [
                    ["pactl", "set-sink-volume", "alsa_output.pci-0000_01_00.1.hdmi-stereo", "100%"],
                ])
                calls.clear()
                hw.ensure_default_audio_volumes("pactl")
                self.assertEqual(calls, [])

    def test_route_streams_to_ariasphere_moves_and_unmutes_apps_but_skips_dsp(self):
        hw = load_hw()
        sinks_payload = json.dumps([
            {"index": 154, "name": "ariasphere_sink", "mute": False, "volume": {"front-left": {"value_percent": "60%"}}},
            {"index": 90, "name": "alsa_output.pci-0000_00_1f.3.analog-stereo", "mute": False, "volume": {"front-left": {"value_percent": "60%"}}},
        ])
        streams_payload = json.dumps([
            {"index": 173, "sink": 90, "mute": False, "volume": {"front-left": {"value_percent": "100%"}},
             "properties": {"node.name": "ariasphere_processed_output", "media.role": "DSP", "node.link-group": "ariasphere-afx"}},
            {"index": 201, "sink": 90, "mute": False, "volume": {"front-left": {"value_percent": "3%"}},
             "properties": {"application.name": "Opera", "media.name": "Playback"}},
            {"index": 202, "sink": 154, "mute": True, "volume": {"front-left": {"value_percent": "100%"}},
             "properties": {"application.name": "Chromium", "media.name": "Playback"}},
            {"index": 203, "sink": 154, "mute": False, "volume": {"front-left": {"value_percent": "20%"}},
             "properties": {"application.name": "VLC", "media.name": "audio stream"}},
        ])
        calls = []

        def fake_check_output(cmd, **_kw):
            if cmd == ["pactl", "-f", "json", "list", "sinks"]:
                return sinks_payload
            if cmd == ["pactl", "get-default-sink"]:
                return "ariasphere_sink\n"
            if cmd == ["pactl", "-f", "json", "list", "sink-inputs"]:
                return streams_payload
            return ""

        def fake_run(cmd, **_kw):
            calls.append(cmd)
            return SimpleNamespace(returncode=0)

        with mock.patch.object(hw.subprocess, "check_output", side_effect=fake_check_output), \
             mock.patch.object(hw.subprocess, "run", side_effect=fake_run):
            hw.route_streams_to_ariasphere("pactl", unmute_stuck=True)

        self.assertIn(["pactl", "move-sink-input", "201", "ariasphere_sink"], calls)
        self.assertIn(["pactl", "set-sink-input-volume", "201", "100%"], calls)
        self.assertIn(["pactl", "set-sink-input-mute", "202", "0"], calls)
        # Never touch Ariasphere DSP output (would self-loop) or a 20% ducked stream
        self.assertFalse(any("173" in c for c in calls))
        self.assertFalse(any("203" in c for c in calls))

    def test_sanitize_wireplumber_stream_properties_clears_stale_mutes_and_dead_targets(self):
        hw = load_hw()
        with tempfile.TemporaryDirectory() as tmp:
            p = Path(tmp) / "stream-properties"
            p.write_text(
                "[stream-properties]\n"
                'Output/Audio:application.name:Chromium={"mute":true, "volume":1.0, "channelVolumes":[1.0, 1.0]}\n'
                'Output/Audio:application.name:Opera={"mute":false, "target":"easyeffects_sink", "channelVolumes":[0.000027, 0.000027]}\n'
                'Output/Audio:media.name:Ariasphere\\sProcessed\\sOutput={"mute":false, "target":"alsa_output.0", "channelVolumes":[1.0, 1.0]}\n'
            )
            self.assertTrue(hw.sanitize_wireplumber_stream_properties(p))
            lines = dict(line.split("=", 1) for line in p.read_text().splitlines() if "=" in line)
            chrom = json.loads(lines["Output/Audio:application.name:Chromium"])
            opera = json.loads(lines["Output/Audio:application.name:Opera"])
            afx = json.loads(lines["Output/Audio:media.name:Ariasphere\\sProcessed\\sOutput"])
            self.assertFalse(chrom["mute"])
            self.assertNotIn("target", opera)
            self.assertEqual(opera["channelVolumes"], [1.0, 1.0])
            self.assertEqual(afx["target"], "alsa_output.0")

    def test_sync_source_volumes_defaults_to_unity_then_keeps_user_level(self):
        hw = load_hw()
        with tempfile.TemporaryDirectory() as tmp:
            tmp_path = Path(tmp)
            calls = []
            (tmp_path / "audio-device-volumes.json").write_text(json.dumps({
                "version": 1,
                "active_input_key": "other_mic",
                "devices": {},
                "inputs": {
                    "alsa_input.pci-0000_00_1f.3.analog-stereo::analog-input-internal-mic": {"volume": 42, "mute": True},
                },
            }))
            sources_payload = json.dumps([
                {"index": 39, "name": "alsa_input.muted-extra", "mute": False,
                 "volume": {"front-left": {"value_percent": "80%"}}},
                {"index": 258, "name": "alsa_output.pci-0000_00_1f.3.analog-stereo.monitor", "mute": False,
                 "volume": {"front-left": {"value_percent": "50%"}}},
                {"index": 259, "name": "alsa_input.pci-0000_00_1f.3.analog-stereo",
                 "active_port": "analog-input-internal-mic", "mute": False, "base_volume": {"value": 6554},
                 "volume": {"front-left": {"value_percent": "42%"}}},
            ])

            def fake_check_output(cmd, **_kw):
                if cmd == ["pactl", "-f", "json", "list", "sources"]:
                    return sources_payload
                if cmd == ["pactl", "get-default-source"]:
                    return "alsa_input.pci-0000_00_1f.3.analog-stereo\n"
                return ""

            def fake_run(cmd, **_kw):
                calls.append(cmd)
                return SimpleNamespace(returncode=0)

            with mock.patch.object(hw, "config_file", side_effect=lambda name: tmp_path / name), \
                 mock.patch.object(hw.subprocess, "check_output", side_effect=fake_check_output), \
                 mock.patch.object(hw.subprocess, "run", side_effect=fake_run):
                hw.sync_source_volumes("pactl")

            mic = "alsa_input.pci-0000_00_1f.3.analog-stereo"
            self.assertIn(["pactl", "set-source-volume", mic, "6554"], calls)
            self.assertFalse(any("alsa_input.muted-extra" in c for c in calls))
            self.assertIn(["pactl", "set-source-mute", mic, "1"], calls)
            prefs = json.loads((tmp_path / "audio-device-volumes.json").read_text())
            self.assertEqual(prefs["inputs"][mic + "::analog-input-internal-mic"], {"volume": 6554, "mute": True, "v": 2})
            # An external reset to maximum gain is undone, not remembered.
            calls.clear()
            sources_payload = sources_payload.replace('"42%"', '"100%", "value": 65536')
            with mock.patch.object(hw, "config_file", side_effect=lambda name: tmp_path / name), \
                 mock.patch.object(hw.subprocess, "check_output", side_effect=fake_check_output), \
                 mock.patch.object(hw.subprocess, "run", side_effect=fake_run):
                hw.sync_source_volumes("pactl", changed_source_id=259)
            self.assertIn(["pactl", "set-source-volume", mic, "6554"], calls)
            self.assertEqual((hw.slider_to_pa_percent(35), hw.slider_to_pa_percent(50)), (70, 100))
            for level, db in ((100, 12), (200, 24)):
                self.assertAlmostEqual(60 * __import__("math").log10(hw.slider_to_pa_percent(level) / 100), db)
                self.assertAlmostEqual(hw.pa_percent_to_slider(hw.slider_to_pa_percent(level)), level)
            self.assertAlmostEqual(hw.pa_percent_to_slider(hw.slider_to_pa_percent(150)), 150)

    def test_volume_set_changes_only_ariasphere_not_the_speaker(self):
        hw = load_hw()
        calls = []
        sinks = json.dumps([{"name": "ariasphere_sink", "volume": {"m": {"value_percent": "40%"}}},
                            {"name": "alsa_output.hdmi", "state": "RUNNING", "volume": {"m": {"value_percent": "100%"}}}])
        with mock.patch.object(hw.shutil, "which", return_value="pactl"), \
             mock.patch.object(hw, "config_file", side_effect=lambda n: Path(tempfile.gettempdir()) / ("vlt-test-" + n)), \
             mock.patch.object(hw.subprocess, "check_output",
                               side_effect=lambda c, **_k: "Default Sink: ariasphere_sink\n" if c[-1] == "info" else sinks), \
             mock.patch.object(hw.subprocess, "run", side_effect=lambda c, **_k: calls.append(c)):
            hw.default_audio_volume("set", 35)
        self.assertFalse(any("alsa_output.hdmi" in c and "35%" in c for c in calls), calls)

    def test_handle_new_audio_node_auto_switches_hdmi_and_restores_during_restart(self):
        hw = load_hw()
        with tempfile.TemporaryDirectory() as tmp:
            tmp_path = Path(tmp)
            afx_switched = []
            defaults_set = []
            sinks_json = json.dumps([
                {"index": 10, "name": "alsa_output.pci-0000_00_1f.3.analog-stereo"},
                {"index": 20, "name": "ariasphere_sink"},
                {"index": 30, "name": "alsa_output.pci-0000_01_00.1.hdmi-stereo"},
            ])
            short_sinks = "10\talsa_output.pci-0000_00_1f.3.analog-stereo\n20\tariasphere_sink\n30\talsa_output.pci-0000_01_00.1.hdmi-stereo\n"

            def fake_check_output(cmd, **_kw):
                if cmd == ["pactl", "-f", "json", "list", "sinks"]:
                    return sinks_json
                if cmd == ["pactl", "list", "short", "sinks"]:
                    return short_sinks
                return ""

            with mock.patch.object(hw, "config_file", side_effect=lambda name: tmp_path / name), \
                 mock.patch.object(hw.subprocess, "check_output", side_effect=fake_check_output), \
                 mock.patch.object(hw, "_ariasphere_set_output_node", side_effect=lambda n: (afx_switched.append(n), True)[1]), \
                 mock.patch.object(hw, "set_audio_default", side_effect=lambda _p, k, n: (defaults_set.append((k, n)), True)[1]):
                # 1. Newly plugged HDMI Monitor 2 auto-switches Ariasphere and persists sink_hw.
                self.assertTrue(hw.handle_new_audio_node("pactl", "sink", 30, during_startup=False))
                self.assertEqual(afx_switched, ["alsa_output.pci-0000_01_00.1.hdmi-stereo"])
                sel = json.loads((tmp_path / "audio-selection.json").read_text())
                self.assertEqual(sel["sink_hw"], "alsa_output.pci-0000_01_00.1.hdmi-stereo")

                # 2. After `vlt restart`, HDMI Monitor 2 re-enumerates during startup cooldown:
                # must restore HDMI (not Built-In Speaker!) while ignoring Built-In Speaker during cooldown.
                afx_switched.clear()
                self.assertFalse(hw.handle_new_audio_node("pactl", "sink", 10, during_startup=True))
                self.assertTrue(hw.handle_new_audio_node("pactl", "sink", 30, during_startup=True))
                self.assertEqual(afx_switched, ["alsa_output.pci-0000_01_00.1.hdmi-stereo"])

    def test_handle_new_audio_node_auto_switches_usb_mic_input(self):
        hw = load_hw()
        with tempfile.TemporaryDirectory() as tmp:
            tmp_path = Path(tmp)
            defaults_set = []
            sources_json = json.dumps([
                {"index": 11, "name": "alsa_input.pci-0000_00_1f.3.analog-stereo"},
                {"index": 44, "name": "alsa_input.usb-C-Media_EKSA-00.mono-fallback"},
            ])
            short_sources = "11\talsa_input.pci-0000_00_1f.3.analog-stereo\n44\talsa_input.usb-C-Media_EKSA-00.mono-fallback\n"

            def fake_check_output(cmd, **_kw):
                if cmd == ["pactl", "-f", "json", "list", "sources"]:
                    return sources_json
                if cmd == ["pactl", "list", "short", "sources"]:
                    return short_sources
                if cmd == ["pactl", "-f", "json", "list", "source-outputs"]:
                    return "[]"
                return ""

            with mock.patch.object(hw, "config_file", side_effect=lambda name: tmp_path / name), \
                 mock.patch.object(hw.subprocess, "check_output", side_effect=fake_check_output), \
                 mock.patch.object(hw, "set_audio_default", side_effect=lambda _p, k, n: (defaults_set.append((k, n)), True)[1]):
                self.assertTrue(hw.handle_new_audio_node("pactl", "source", 44, during_startup=False))
                self.assertEqual(defaults_set, [("source", "alsa_input.usb-C-Media_EKSA-00.mono-fallback")])
                sel = json.loads((tmp_path / "audio-selection.json").read_text())
                self.assertEqual(sel["source_hw"], "alsa_input.usb-C-Media_EKSA-00.mono-fallback")


if __name__ == "__main__":
    unittest.main()
