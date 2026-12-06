# ADR-002: Pinned AOSP Framework Baseline

- **Status:** Proposed
- **Date:** 2026-12-06
- **Decision Makers:** Xoeris / RAVEN maintainers

## Context

Rewriting the entire Android Java framework (`android.view`, `android.widget`, `android.text`, `android.content`, `android.os`, etc.) from scratch is impractical. Most of the pure-Java AOSP framework is Apache-2.0 licensed and compatible with Voltrix's BSD 3-Clause license when attribution notices are preserved.

## Decision

1. **Pin to Android 14 (API 34)** (`android-14.0.0_r*` exact tag to be recorded in `third_party/` when first imported in Phase 1). Never float on `main`.
2. **Keep patches as a small, documented patch series** in `Raven/framework/` rather than an untracked fork dump.
3. **Layer replacement boundaries:**
   - Pure-Java framework (`Handler`, `Looper`, `Bundle`, `Intent`, `View`, widgets): reuse AOSP sources with minimal patches.
   - `ActivityThread`, `Instrumentation`, `ContextImpl`, `LoadedApk`, `ServiceManager`: thin RAVEN implementations talking to `raven-sysd`.
   - Native-backed classes (`Canvas`, `Paint`, `Bitmap`, `Typeface`, `SQLite`, media): JNI backends in `raven-native` (Rust) backed by XIME, FreeType/HarfBuzz, system SQLite, and PipeWire.
4. **API coverage discipline:** Unimplemented framework methods must log once (`class#method`) and never fail silently. An automated coverage report (`raven-apicov`) tracks Implemented / Stubbed / Throws / Missing status.

## Consequences

- Apps targeting API 21–34 work against a consistent, well-documented baseline.
- Upgrading the pinned AOSP tag later is deliberate and auditable.
