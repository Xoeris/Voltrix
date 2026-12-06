# Third-Party Dependencies

Every vendored dependency or pinned AOSP source imported into RAVEN must be recorded here with:
- Upstream project & repository URL
- Exact pinned tag or commit hash
- SHA-256 checksum
- License (SPDX identifier) and notice file location

Currently, Phase 0 (`Xoeris.Raven.Pkg` and `raven-inspect`) uses only the .NET 8 BCL (`System.IO.Compression`, `System.Security.Cryptography`, `System.Text.Json`) with zero third-party NuGet dependencies.
