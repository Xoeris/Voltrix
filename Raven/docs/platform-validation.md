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

## Real app attempt: Musify (2026-12-06)

Musify 1.02.325 release x86_64 (66 MB) via `vlt raven run-headless`. Progress, in order of failure:

1. `packed-switch` (0x2B): unsupported. Fixed (tableswitch/lookupswitch with 32-bit fixups).
2. `filled-new-array` / `/range` / `fill-array-data` (0x24-0x26): added (fill-array-data via `ArrayFill` shim).
3. `not-int` / `not-long` (0x7C, 0x7E): added. The whole APK now translates.
4. Interface default/static methods: need class version 52, which needs stack-map frames; for now app classes run with
   `-XX:-BytecodeVerificationRemote`, i.e. **no bytecode verification**. Revisit before running untrusted apps.
5. Current wall: `NoClassDefFoundError: android/view/ViewTreeObserver$OnDrawListener` while constructing
   `SplashActivity` (AppCompat/ComponentActivity). The framework shims cover about 44 classes; AppCompat, Lifecycle,
   Fragment and Kotlin coroutines need a far larger Android framework surface (ADR 002).

Musify does not run on RAVEN yet.

### Musify, continued (framework surface)

- Classpath now falls back to the local SDK `android.jar` stubs (`$ANDROID_HOME/platforms/android-34`, default
  `/opt/android-sdk`, never bundled) after the shims. Unimplemented classes load; their methods are `native` stubs and fail
  with `UnsatisfiedLinkError`, which names the missing behaviour.
- Added `android.os.SystemClock`. `SplashActivity`'s constructor chain (AppCompat, Fragment, ComponentActivity) now completes.
- Current wall: `attachBaseContext` -> `NoSuchMethodError: Context.getPackageManager()`. A shim class replaces the stub
  of the same name, so every shimmed framework class must be complete (the shim `Context` has 27 lines; the real one has
  hundreds of methods). Next: a full `Context`/`ContextWrapper`/`Activity`, `PackageManager`, `Window`/`DecorView`,
  theme + attribute resolution (`TypedArray`) before AppCompat can run `onCreate`.
- Still does not run Musify. This is a large, incremental framework implementation, not a quick fix.

### Musify, framework grind (2026-12-06, session 2)

Owner decision: grow RAVEN's own shims; no AOSP, no emulators (see memory `raven-own-shims-no-aosp`).

Infrastructure added:
- `tools/shimgen/Lenient.java` (run by `runtime-shims/build.sh`): rewrites the local SDK stub `android.jar` into
  `build/raven/android-lenient.jar` where every method returns a default and constructors call a default super constructor.
  Unimplemented framework classes now load and degrade quietly instead of throwing `Stub!`. Never bundled.
- `tools/shimgen/shimgen.py`: generates complete default/delegating bases (`com.xoeris.raven.gen.*Base`) from stub signatures
  so a hand-written shim that shadows an SDK class still has every SDK method (mirrors constructors, fields, constants; forwards
  to the parent shim's implementation when one exists; skips methods the stub marks final in ancestors).
- `Application` shim, created from the manifest's `android:name` by `RavenBootstrap` before the first component.
- Real `Configuration`, `LocaleList`, `Resources.getConfiguration/getDisplayMetrics`, `PackageManager` (single package),
  `SystemClock`.

Musify now gets through: translation, class loading, `Application.onCreate()` (MusifyApplication logs), `attachBaseContext`,
`AppCompatDelegate` locale/config handling, and into `Activity.onCreate`. Current wall: `Activity.getWindow()` is null
(AppCompat calls `Window.getCallback()`). Next: a `Window`/`DecorView`, then the real view system (measure/layout/draw),
`LayoutInflater` with Factory2, theme/attribute resolution (`TypedArray`), and the AppCompat widgets. Musify does not run yet.
