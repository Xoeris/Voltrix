# Voltrix Launcher

A compact Avalonia desktop launcher for Arch Linux, with a Caelestia-inspired centered search surface and a short keyboard-friendly app list.

## Run

```sh
dotnet run --project Voltrix.Launcher.csproj
```

The launcher reads `.desktop` entries from `/usr/share/applications` and `~/.local/share/applications`. Search to filter installed apps, press Enter to open the first result, or select a result directly. Escape closes the launcher.

The launcher is an independent Avalonia application. It does not replace a window manager shell or provide compositor-level features.
