# VoltAfx — Ariasphere Audio FX

VoltAfx is Voltrix's real-time system-wide audio enhancement application ("Ariasphere Audio FX"), combining:
- **Visual design (`VoltMsc` style):** Avalonia 12.1.2 desktop interface with `WindowDrawnDecorations`, animated ambient radial glow blobs, top-left gold gradient workspace borders, live `AccentTheme` support (`vlt set color accent`), and compact/full views.
- **Audio processing engine (`fxsound-linux-macos` logic):** Out-of-process PipeWire realtime virtual sink (`ariasphere_sink` — *Ariasphere Audio FX*) running the upstream FxSound **DfxDsp** engine (`48 kHz` stereo float32) with:
  - 5 core effects (`Clarity`, `Ambience`, `Surround Sound`, `Dynamic Boost`, `Bass Boost`)
  - 5 / 10 / 15 / 20 / 31-band interactive graphic EQ with draggable curve, Alt+Drag band isolation (highlight mode), and rotary center-frequency sweep dials (in `<= 10`-band modes)
  - Flipped audio control deck (`Master Gain`, `Volume Leveling`, `Filter Q`, `Left/Right Balance`, optional `Peak Guard` limiter)
  - 13 original `.xafx` factory presets + Save as Current + custom `.xafx` save/import/export + 30s preset autosave
  - 10-band mirrored capsule spectrum visualizer
  - Live PipeWire output sink discovery, switching, and `vlt.afx` CLI control.

## Architecture & Licensing
The native PipeWire DSP daemon (`ariasphere/native/voltrix-ariasphere`) incorporates upstream FxSound `DfxDsp` components derived from `fxsound-linux-macos` under **GNU AGPL-3.0-or-later** (`ariasphere/native/LICENSE`), isolated strictly out-of-process over `$XDG_RUNTIME_DIR/voltrix-afx/control.sock`.

## CLI (`vlt.afx`)
```bash
vlt.afx status
vlt.afx presets
vlt.afx preset "Music"
vlt.afx effect clarity 6
vlt.afx eq 3 +4
vlt.afx bands 10
vlt.afx outputs
vlt.afx output <pipewire-node-name>
vlt.afx route on
vlt.afx open
```
