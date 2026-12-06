# Voltrix Recovery

Independent terminal recovery for Voltrix. It is a standard-library Python
program with a plain-text interface: no compositor, Avalonia, Voltrix theme, or
display manager is needed. It runs through an authenticated Linux login on TTY8.

## Install and start

The normal Voltrix build/install includes recovery. It can also be built and
installed from this directory with `./Build.sh` and `./Install.sh`. Requirements
are systemd, Python 3.11+, util-linux `login` with `--shell`, `chvt`, sudo, and
nano for settings.

```sh
voltrix.recovery start
sudo systemctl start voltrix.recovery.service
```

The unit is static: it has no `[Install]` section and is not enabled at boot.
For automatic failure recovery, the direct `voltrix.service` unit has
`OnFailure=voltrix.recovery.service`. After Voltrix exhausts its bounded restart
limit, systemd marks it failed and starts recovery on TTY8. Recovery requests a
VT switch with `chvt 8`; the failed session service has stopped its compositor
process, so it no longer owns the active display. Whether the hardware/seat
switch succeeds should be confirmed in the VM test below. The user still has to
enter their normal Linux credentials at the recovery login.

The recovery service does not restart Voltrix. It stays failed until the user
chooses **Start Voltrix login** or runs `voltrix.recovery start voltrix`; that
manual command clears the failed-start state first. A clean `systemctl stop
voltrix` does not trigger `OnFailure`. Ctrl+Alt+F2 remains a separate text-login
fallback.

Recovery stays active when you switch away from TTY8. Its service does not hang
up or disallocate the VT on a switch; return with Ctrl+Alt+F8 to use the same
recovery login session. The systemd unit remains on-demand and static.

For emergency access when the compositor is frozen, Voltrix installs a small
root-owned keyboard watcher outside the compositor. Press **Ctrl+Alt+F8** to
open or switch to the dedicated TTY8 recovery console. Alternatively, on any
active Linux VT, tap **Super seven times within four seconds** while Voltrix is
at the Session Selector or lock screen, has failed, or its compositor
heartbeat indicates a freeze. Recovery opens on that same VT, replacing the
unresponsive Voltrix surface or that VT's getty as needed. The gesture is
ignored in a healthy Desktop. Both paths still require the normal Linux login.
The keyboard watcher is enabled at boot; recovery consoles remain on-demand.

When recovery opens after repeated failures, its menu prints a clear failure
message and the latest journal lines for `voltrix.service`. If the recovery
program itself is broken, log in on TTY2 and run `voltrix.recovery start`.

## Commands

| Command | Action |
| --- | --- |
| `voltrix.recovery start` | Open recovery on TTY8. |
| `voltrix.recovery restart` | Restart recovery and require a fresh login. |
| `voltrix.recovery debug` | Follow recovery and Voltrix journals; Ctrl+C ends the stream. |
| `voltrix.recovery shutdown` | Power off the machine. |
| `voltrix.recovery reboot` | Reboot the machine. |
| `voltrix.recovery start voltrix` | Clear the failed state and start the direct PAM session. |
| `voltrix.recovery stop voltrix` | Cleanly stop the direct session; no failure recovery is triggered. |
| `voltrix.recovery restart voltrix` | Clear the failed state and restart Voltrix. |
| `voltrix.recovery enable voltrix` | Enable Voltrix at boot; does not start it now. |
| `voltrix.recovery disable voltrix` | Disable Voltrix at boot. |
| `voltrix.recovery install voltrix` | Build/install from the configured checkout without restarting the current session. |
| `voltrix.recovery uninstall voltrix` | Remove Voltrix after exact `UNINSTALL Voltrix` confirmation. |
| `voltrix.recovery kill voltrix` | Stop the service and terminate Voltrix processes after exact `CONTINUE` confirmation. |
| `voltrix.recovery logs save` | Export logs to `~/voltrix_recovery_DATE_TIME.xtf`. |
| `voltrix.recovery logs save "/path/to/log.xtf"` | Export to the supplied `.xtf` file. |
| `voltrix.recovery settings` | Edit recovery settings in nano. |
| `voltrix.recovery test voltrix` | Report installed mode, prerequisites, unit state, and journal diagnostics. |

The recovery menu lists every supported recovery and Voltrix command under a
single-line tab bar (`Voltrix`, `Maintenance`, `System`), with the active tab
bracketed. Use **Ctrl+Left** and **Ctrl+Right** to switch tabs; navigation wraps
from the first tab to the last and back. You can also select `98` for the
previous page, `99` for the next page, or `97` to type any supported command
manually (for example, `logs save "/tmp/voltrix.xtf"` or `codex resume`).
Voltrix commands use the recovery command handler; any other executable is
launched directly, without a shell, as the authenticated login user. It inherits
that user's `HOME`, `PATH`, PAM environment, TTY, and home-directory working
directory, so tools such as Codex can access that user's configuration and
saved sessions. The command does not gain root privileges; use `sudo` explicitly
when needed. Select a numbered command on the current page, or press `0` to
leave recovery.

`voltrix.recovery test voltrix` inspects only; it does not launch a GUI or change
service state. Recovery actions that stop or kill Voltrix can lose unsaved work.
Uninstall retains recovery, the source checkout, user profiles/settings, and
application data.

## Settings and logs

The installer records the Voltrix checkout in
`/usr/share/voltrix/recovery/source.json`. User overrides live in
`~/.config/voltrix/recovery.json`:

```json
{"source": "/path/to/Voltrix"}
```

Source installs run as the checkout owner. Log exports include systemd status,
current-boot journals, and readable user Voltrix logs. Files use mode 0600. Use
`sudo voltrix.recovery logs save` for protected system logs. No password or
process environment dump is collected.

## VM verification

Before using as the primary login, test in a VM with a second TTY or SSH session
available. The project tests mock administrative commands; do not run them
against a live desktop session.
