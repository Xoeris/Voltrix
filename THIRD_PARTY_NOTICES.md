# Third-party software and asset notices

Voltrix is a mixed Rust and .NET application. Its direct and transitive dependencies are resolved from `compositor/Cargo.toml`, `compositor/Cargo.lock`, and the .NET project files (`*.csproj`). This file records major components reviewed for this repository; it is not a complete generated software bill of materials. Dependency versions, native runtime packages, and licenses can change, so distributors should produce and review a version-specific dependency inventory for each release.

## Smithay and Anvil-derived compositor code

The compositor contains code adapted from the Smithay project's Anvil example at commit [`f581531d479cf2e3307bafb913c5d2bb12860bb3`](https://github.com/Smithay/smithay/tree/f581531d479cf2e3307bafb913c5d2bb12860bb3/anvil). Smithay is MIT-licensed. The upstream copyright and license text for the adapted code is preserved in [`compositor/SMITHAY-LICENSE.txt`](compositor/SMITHAY-LICENSE.txt), and the adaptation is described in [`compositor/THIRD_PARTY_NOTICES.md`](compositor/THIRD_PARTY_NOTICES.md).

## .NET dependencies

The project references the following NuGet packages directly:

- **Avalonia**, **Avalonia.Desktop**, **Avalonia.Themes.Fluent**, and **Avalonia.Wayland** — MIT. [Upstream license](https://github.com/AvaloniaUI/Avalonia/blob/main/licence.md)
- **Avalonia.Fonts.Inter** — the package is part of Avalonia's NuGet distribution; the Inter font software itself is licensed under the SIL Open Font License 1.1. [Inter font metadata](https://github.com/google/fonts/tree/main/ofl/inter) and [OFL text](https://github.com/google/fonts/blob/main/ofl/inter/OFL.txt)
- **Tmds.DBus.Protocol** — MIT. [Upstream repository](https://github.com/tmds/Tmds.DBus)

The Avalonia dependency graph may also include graphics and text components such as SkiaSharp and HarfBuzzSharp. Check the resolved NuGet dependency metadata and preserve notices for all packages actually redistributed with a build. SkiaSharp's project license is MIT ([upstream license](https://github.com/mono/SkiaSharp/blob/main/LICENSE.md)); native graphics components and their bundled dependencies can have additional notices.

## Rust dependencies

The compositor uses Smithay and smithay-drm-extras, plus crates resolved in `compositor/Cargo.lock`. Smithay is MIT-licensed. Individual crates in the lockfile may use MIT, Apache-2.0, BSD, or other licenses. Review the exact metadata for the resolved release and enabled features; do not assume that the root MIT license replaces dependency licenses.

## System-provided components

Depending on the installation and enabled features, Voltrix interacts with Wayland, libinput, libseat, DRM/GBM, EGL/OpenGL, Pixman, Xwayland, PAM, DBus, PipeWire/PulseAudio, and other system utilities. Most are provided by the operating system rather than vendored by this repository. They remain subject to the licenses and notices supplied by their respective projects and Linux distribution.

## VoltAfx native DSP backend (`FxSound DfxDsp` / `fxsound-linux-macos`)

The native audio daemon in `VoltAfx/native/` (compiled as the standalone PipeWire process `voltrix-ariasphere`, isolated from the BSD-3-Clause-licensed Avalonia UI `VoltAfx` over `$XDG_RUNTIME_DIR/voltrix-afx/control.sock`) incorporates the upstream FxSound `DfxDsp` engine, compatibility layer, and factory `.fac` presets adapted from `fxsound-linux-macos`, which are licensed under the **GNU Affero General Public License v3.0 or later (GNU AGPL-3.0-or-later)**. Upstream FxSound LLC copyright and the full AGPL-3.0 license text are preserved in [`VoltAfx/native/LICENSE`](VoltAfx/native/LICENSE).

## Project artwork and other assets

Artwork, logos, icons, wallpapers, and other media in the repository may have terms separate from the source code license. Check an asset's own metadata, notice, or provenance before copying or redistributing it. The BSD 3-Clause license in the repository root does not automatically grant rights to third-party or separately licensed media.

## Distribution guidance

When redistributing Voltrix, include this notice and all applicable upstream license texts. Keep `compositor/SMITHAY-LICENSE.txt`, and preserve dependency notices and font-license text from packages included in the distributed payload. This summary is informational and does not replace the license text distributed with each component.
