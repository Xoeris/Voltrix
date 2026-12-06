# RAVEN — Reliability Android Vendor ENvironment

RAVEN (Reliability Android Vendor ENvironment) is the Xoeris Android compatibility environment integrated with Voltrix. It aims to install and run a curated subset of unmodified `.apk` files as native Voltrix Wayland windows—without an Android system image, VM, or Waydroid—following a modular, Wine-like compatibility-layer model.

## Status

**Phase 0 — Foundations** (in progress)

- [x] Repository skeleton and initial Architecture Decision Records (`docs/adr/`)
- [x] `pkg/` — C# APK/AXML/ARSC/DEX/Signature parsing & compatibility analysis library (`Xoeris.Raven.Pkg`)
- [x] `tools/raven-inspect/` — APK inspector CLI (`raven-inspect`)
- [ ] Test corpus & API coverage tracking (`tools/raven-apicov/`, `docs/compat.md`)
- [ ] Phase 1 — Headless execution (`IExecutionEngine`, dex-to-JVM pipeline, minimal `Looper`/`Handler`/`Context`)

## Naming Conventions

- **Root namespace:** `Xoeris.Raven` (`Xoeris.Raven.Pkg`, `Xoeris.Raven.Tools.Inspect`, …)
- **Application ID prefix:** `com.xoeris.raven.*`
- **Wayland app ID prefix:** `raven.<package>`
- **Component flag:** `./Build.sh --components raven`

## Layout

```
Raven/
  docs/
    adr/              Architecture Decision Records
    compat.md         Curated APK compatibility matrix
  pkg/                APK, AXML, resources.arsc, DEX & signature parser library (C#, Xoeris.Raven.Pkg)
  tools/
    raven-inspect/    CLI APK inspector & compatibility pre-check tool (C#)
    raven-apicov/     API coverage report generator (planned)
  sysd/               Mini system_server daemon: raven-sysd (planned, Rust)
  host/
    Launcher/         Sandbox launcher: namespaces, seccomp, cgroups (planned, Rust)
    engine/           IExecutionEngine + JVM/ART backends (planned)
    native/           raven-native: JNI, Wayland client, XIME render bridge (planned, Rust)
  framework/          Pinned AOSP subset + patch series (planned)
  runtime-shims/      libcore/JDK shims, bionic-compat (planned)
  tests/
    apks/             Purpose-built test APKs & fixtures
    compat/           Automated smoke & golden tests (planned)
    pkg.tests/        Unit & integration tests for Xoeris.Raven.Pkg
  third_party/        Pinned vendored dependencies, checksums & licenses
```

## Quick Start

```bash
# Build and run unit tests
dotnet test Raven/tests/pkg.tests/Xoeris.Raven.Pkg.Tests.csproj

# Inspect an APK
dotnet run --project Raven/tools/raven-inspect/raven-inspect.csproj -- path/to/app.apk

# Build via Voltrix Build.sh
./Build.sh --components raven
```

## Licensing

RAVEN code written for Xoeris / Voltrix is licensed under Voltrix's license. Any vendored AOSP or third-party components are tracked with exact versions, checksums, and licenses in `third_party/`. Proprietary Google components (Play Services, Play Store, GApps) are explicitly out of scope and never bundled.
