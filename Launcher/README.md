# Voltrix Desktop

An Avalonia desktop dashboard for Arch Linux, designed as the companion to Voltrix Launcher. It runs as a standalone, resizable application window and includes a clock, system memory and uptime cards, workspace selector, places, and quick-launch shortcuts read from installed `.desktop` files.

```sh
dotnet run --project VoltDsk.csproj
```

The workspace selector is currently a dashboard control only; it does not switch compositor workspaces. The application does not replace a window manager or compositor shell, and uses no compositor-specific APIs.
