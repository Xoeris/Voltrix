# Platform integration validation (2026-12-06)

What was actually run, and what was not. Nothing here claims compatibility beyond these results.

| Area | Check | Result |
|---|---|---|
| System service | `raven-sysd` cargo test: IPC install, launch, list, shutdown over a 0600 Unix socket | Pass (1/1) |
| Native host | `raven-native` cargo test: evdev to Android KEYCODE mapping | Pass (1/1) |
| Parser/runtime | `Xoeris.Raven.Pkg.Tests` (incl. hello-ui layout inflation, click, resize, rendered offscreen) | Pass (9/9) |
| Headless lifecycle | `vlt raven run-headless` on `hello-headless`: onCreate, SharedPreferences, file I/O, Handler timer, onDestroy | Pass, clean exit |
| Environment | `vlt raven doctor`: sysd, native lib, shims jar, raven-run, java | All present |
| Test APK | `tests/apks/hello-ui/build.sh` builds `build/hello-ui.apk` (aapt2, javac, d8) | Pass |

## Not validated

- Live Wayland window (`vlt raven run hello-ui.apk`) on a real Voltrix session: not launched here.
- Vendor and hardware abstraction: Raven has none yet (no sensors, GPU, camera or audio shims).
- Real third-party APKs (F-Droid): none run; the ADR 001 decision gate still stands.
- Native-ABI apps (`.so`): planned for a later phase.
- `raven-inspect` was not run (paused by the owner).

## Note

`tests/apks/hello-ui/build/` is generated; rebuild it with `build.sh` before `vlt raven run`.
