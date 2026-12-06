# RAVEN Compatibility Matrix

This document tracks the curated test corpus and real-world open-source APK compatibility results across phases.

## Verdict Legend

| Verdict | Meaning |
|---|---|
| `Compatible` | Pure Java/Kotlin (or supported x86_64 native libs), no hard Play Services/WebView/Compose blockers for current target phase |
| `Partial` | Likely runnable with caveats (e.g. optional GMS, WebView usage, Jetpack Compose, or non-critical missing features) |
| `Unsupported` | Hard blockers for v1 (ARM-only native libraries, required Play Services, unsupported `minSdk > 34`, or malformed APK) |

## Curated Test Corpus

| App / Fixture | Package | minSdk / targetSdk | Native ABIs | Blockers / Notes | Phase 0 (`raven-inspect`) | Runtime Status |
|---|---|---|---|---|---|---|
| Synthetic HelloWorld | `com.xoeris.raven.test.hello` | 21 / 34 | None (pure DEX) | Synthetic test fixture | Pass | Planned (Phase 1/2) |
| Synthetic Native x86_64 | `com.xoeris.raven.test.nativex64` | 24 / 34 | `x86_64`, `arm64-v8a` | Has x86_64 `.so` | Pass | Planned (Phase 6) |
| Synthetic ARM-only | `com.xoeris.raven.test.armonly` | 24 / 34 | `arm64-v8a` | ARM-only native code | Pass (Unsupported) | Out of v1 scope |
| Synthetic GMS App | `com.xoeris.raven.test.gms` | 23 / 34 | None | References `com.google.android.gms.*` | Pass (Partial/Warning) | Non-goal |

*Populate this table with 10–15 curated open-source F-Droid APKs as they are scanned with `raven-inspect`.*
