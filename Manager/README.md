# Voltrix session manager

Voltrix starts from a systemd service on `tty1` in a normal PAM/logind session.
The compositor starts the existing Session Selector as its fullscreen shell.
The selector authenticates the current user through PAM service `login`, then
asks the compositor to replace the selector with the Voltrix Desktop shell.
This handoff keeps the compositor and Wayland socket alive. No third-party
display manager or separate greeter is involved.

`Super+M` returns to the Session Selector while keeping the current applications
running behind it. A successful PAM check returns to the Desktop. `Super+L`
continues to open the separate Voltrix lock screen.

The systemd service itself uses `User=`, `PAMName=login`, and tty1 session
directives. The account session already exists while the selector is displayed,
so the selector is not a pre-login security boundary. Full disk encryption is
recommended. Passwords are typed directly into the selector and are never saved
in a Voltrix file or environment variable. PAM's `pam_unix` module and the
distribution's `unix_chkpwd` helper must be available for unprivileged password
verification.

## Install and remove

From an Arch Linux TTY, with the source checkout available:

```sh
sudo ./Install.sh --enable-session-service --user <username>
```

The normal `./Install.sh` path also installs and enables `voltrix.service` using
`SUDO_USER` when available. It sets `graphical.target` but does not start the
service. Reboot, or run `sudo systemctl start voltrix` from a TTY. If another
display manager owns `display-manager.service`, the installer prints the exact
command to replace it; `--replace-display-manager` is required to disable it.

To disable the direct session and restore the saved default target:

```sh
sudo ./Install.sh --disable-session-service
```

Ctrl+Alt+F2 opens the secondary text login. If Voltrix repeatedly fails,
`voltrix.recovery.service` is started on TTY8; it remains a static, on-demand
unit and the recovery console requires a normal Linux login. See
[Recovery](../Recovery/README.md).

## PAM details

Arch's `login` PAM stack should include `pam_systemd` so the service receives a
logind session, `XDG_RUNTIME_DIR`, and libseat access. The shell connects to the
user D-Bus at `$XDG_RUNTIME_DIR/bus` when available. Password verification uses
the current session username with PAM service `login`; `unix_chkpwd` must have
the setuid-root permissions required by the system's `pam_unix` configuration.

## Preview and diagnostics

`./Init.sh --session` opens the selector as a non-authenticating preview. The
installed selector is the only path that accepts a password and performs the
compositor handoff. `voltrix-service-prepare direct` checks the configured user
and required installed programs, including Session Selector, without changing
system login configuration.

Useful service commands:

```sh
sudo systemctl status voltrix
sudo journalctl -u voltrix.service -b
sudo systemctl start voltrix
sudo systemctl stop voltrix
```

## Multiple local users

Select an account card or type a local username and enter its password. Voltrix authenticates other accounts through its installed PAM helper and restarts the direct service under that account. Switching ends the previous desktop and applications. Each account uses its own home, runtime directory, audio services, and settings. One desktop account is active at a time. A short-lived handoff avoids asking for the password twice; reboot returns to authentication. No external greeter is required.
