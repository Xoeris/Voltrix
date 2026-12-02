# Voltrix Lock Screen

Standalone Avalonia lock screen for Voltrix. The compositor starts this executable when the sidebar lock button or `Super+L` is used. It is fullscreen in an Voltrix session and authenticates the current Unix account through PAM's `login` service before requesting unlock.

Build with `dotnet build locker/VoltLck.csproj -c Release`. The compositor finds the development build beside this project automatically when `VOLTRIX_SHELL` points to the desktop development build. For installed sessions, `make install` publishes it to `/usr/lib/voltrix/VoltLck`.
