# ADR-001: Execution Engine Strategy

- **Status:** Provisional
- **Date:** 2026-12-06
- **Decision Makers:** Xoeris / RAVEN maintainers

## Context

RAVEN must execute Dalvik bytecode (`classes.dex`, `classes2.dex`, …) from unmodified APKs natively on Linux x86_64 without an Android system image or VM. Two realistic approaches exist:

## Options Considered

1. **Option A — Host ART build (AOSP ART + libcore compiled for Linux x86_64)**
   - *Pros:* Highest Android semantic fidelity, real `libcore`, real verifier/JIT/AOT, native JNI semantics.
   - *Cons:* Very heavy build/storage footprint (~100+ GB AOSP checkout), complex Soong/build maintenance on Arch/Linux hosts.

2. **Option B — DEX-to-JVM bytecode translation running on OpenJDK 21**
   - *Pros:* Fast iteration using stock OpenJDK already present on developer machines, standard JVM tooling (`jdb`, JFR), proven feasible for framework subsets by `layoutlib` and Robolectric.
   - *Cons:* Translation edge cases, subtle `libcore` vs OpenJDK behavioral differences, reflection and hidden-API quirks.

## Decision

1. **Adopt Option B provisionally for Phases 1–3** to maximize iteration speed on framework bring-up, resource inflation, and XIME graphics integration.
2. **Isolate the engine behind `IExecutionEngine`** (`Raven/host/engine/`) so switching runtimes is a backend swap rather than a rewrite.
3. **Run a time-boxed spike (Phase 0/1)** evaluating both:
   - Spike A: DEX-to-JAR conversion and headless `main` execution on OpenJDK 21.
   - Spike B: Feasibility of a cached host ART build on XIMEPad (disk, build time, blockers).
4. **Decision gate at the end of Phase 3:** If DEX-to-JVM translation exhibits frequent correctness bugs on real F-Droid apps, migrate the engine to host ART.

## Consequences

- Phase 1 can begin immediately using OpenJDK 21 without waiting on an AOSP host-ART build pipeline.
- All framework/host integration must avoid leaking JVM-only assumptions across `IExecutionEngine`.
