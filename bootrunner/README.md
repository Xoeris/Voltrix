# VoltBtr (Bootrunner)

Voltrix boot menu theme and boot logo. VoltBtr works on top of the GRUB and Plymouth you already have; it does not
replace the bootloader, so Windows / other entries keep working.

## What it provides
- `theme/grub/` — GRUB theme (Xoeris): near-black, Voltrix mark top-left, "Powered by XIME" over a wide XOERIS title and two pill buttons, **Linux** (filled when selected) and **Windows**. Nothing else is drawn.
- `theme/grub.d/09_voltbtr` — GRUB generator (installed to `/etc/grub.d`) that writes the Linux entry (same kernel, initramfs and parameters as the generated one) and, when `EFI/Microsoft/Boot/bootmgfw.efi` is on the ESP, the Windows entry. GRUB's own entries (Advanced options, firmware settings) follow and stay reachable by scrolling down.
- `theme/plymouth/` — Plymouth boot splash: the Voltrix logo with a slow pulse and a yellow progress bar.
- `vlt.btr` — the root helper (installed to `/usr/local/bin/vlt.btr`; theme files go to `/usr/share/voltbtr`).

## Commands (also available as `vlt boot ...`)
```
vlt boot status                       loader, themes, default entry, timeout, splash
vlt boot list                         boot entries in grub.cfg
vlt boot theme install [--dry-run]    install and apply the GRUB theme + Plymouth logo
vlt boot theme grub    [--dry-run]    apply only the GRUB theme and its Linux/Windows buttons (no initramfs rebuild)
vlt boot theme remove  [--dry-run]    restore the previous GRUB / Plymouth theme
vlt boot logo /path/to/image          your own logo for menu and splash (`logo reset` = Voltrix logo)
vlt boot timeout SECONDS|off          menu countdown (off waits for a key)
vlt boot default "ENTRY"|saved|last   default entry (name, number or part of the name)
vlt boot next "ENTRY"                 boot ENTRY on the next restart only
vlt boot menu show|hide               always show the menu / hide it (Shift or Esc opens it)
vlt boot splash on|off                Plymouth splash on or off
vlt boot backups | restore [BACKUP]   saved copies of /etc/default/grub and grub.cfg
```

## Safety
- `./Install.sh` only installs the helper and theme files. Nothing in `/boot` or `/etc/default/grub` changes until you run a command.
- Every change first copies `/etc/default/grub` and `grub.cfg` to `/var/lib/voltbtr/backups/<time>/`.
- `--dry-run` prints what would change without changing it.
- If a boot ever looks wrong, pick the Windows/other entry or use a live USB; `vlt boot restore` puts the last backup back, then run `grub-mkconfig -o /boot/grub/grub.cfg`.
- Plymouth theme changes rebuild the initramfs (`plymouth-set-default-theme -R`), which takes a moment; the `plymouth` hook must be in `/etc/mkinitcpio.conf`.

Not in Settings yet; commands only.
