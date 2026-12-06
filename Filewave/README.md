# Filewave

Filewave is the Voltrix file manager (Avalonia). It uses the compositor's window frame, so it draws no title bar of its own.

## Features

- Sidebar with Places (Home, standard folders, Trash) and Devices (root, `/home`, removable media) with free space.
- Icon view and details view (name, modified, size, type); sort by any column, folders first, show hidden files. Choices are remembered in `~/.config/voltrix/explorer.json`.
- Address bar (type or paste a path, `~` and variables expand), back/forward/up, live search in the current folder.
- Multi-select with Ctrl/Shift, context menu, cut/copy/paste (name conflicts become “name (copy)”), rename, new folder/file, move to Trash (freedesktop layout, `gio trash` when available), permanent delete with confirmation, properties with folder size.
- Opens files with `xdg-open` and can open the Voltrix Terminal in the current folder.
- The folder refreshes itself when files change.
- **Drag and drop**, in icon or details view, in any tab, with a search filter or hidden files shown, and with several items selected. Drop on a folder in the list, on the list itself, on a tab (hovering a tab switches to it), in the Trash, or into another Filewave window. Moves are the default on the same file system and copies across file systems; hold `Ctrl` to copy or `Shift` to move. Files dragged in from other apps that offer file URIs are accepted.
- **Places**: one list in the sidebar where every entry, the defaults included, can be pinned and unpinned (right-click → *Unpin from Places*; *Reset Places to default* restores the originals). Drag a folder onto Places to **pin it where you drop it** — folders dropped there are never moved or trashed. Drag a place up or down to reorder. Plain files dropped on a place are transferred into it. Middle-click a place to open it in a new tab. The list is stored in `~/.config/voltrix/explorer.json`.

## File chooser (picker mode)

Filewave is the file chooser for the rest of Voltrix — no GTK, Qt or portal dialogs are used:

```sh
Filewave --pick file|files|folder|save [--title TEXT] [--filter "*.png *.jpg"] [--filters "Images|*.png *.jpg;;All files|*" [--filter-index N]] [--start DIR] [--name FILE]
```

It opens as a normal Filewave window (Places, address bar, search, sort, view modes) with an *Open* / *Cancel* bar instead of tabs and file operations. Double-click or press `Enter` on a file to choose it; in folder mode pick a folder or the current one. Only matching files are listed when `--filter` is given. `--filters` gives named filters in a drop-down (the portal sends these, e.g. *Images* and *All files*); after the paths Filewave prints `#filter N` with the one that was active. In `save`, a name typed without an extension gets the active filter's extension (`report` + *Images (*.png)* = `report.png`). With no `--start`, the chooser opens in the folder of the last choice. The chosen path(s) are printed to standard output, one per line; the exit code is `0` when something was chosen and `1` when cancelled. `save` shows a file-name box and asks before replacing an existing file. Settings uses it for the wallpaper *Browse…* buttons, and the Voltrix portal backend (`voltrix-portal`) uses it as the system-wide file dialog for browsers and other apps.

## Keys

`Enter` open, `Alt+←/→/↑` navigate, `Backspace` up, `Ctrl+L` address, `Ctrl+F` search, `F5` refresh, `F2` rename, `Delete` trash, `Shift+Delete` delete, `Ctrl+X/C/V` clipboard, `Ctrl+A` select all, `Ctrl+Shift+N` new folder, `Ctrl+H` hidden files, `Alt+Enter` properties, `Ctrl+T` new tab, `Ctrl+W` close tab, `Ctrl+Tab` / `Ctrl+Shift+Tab` switch tabs, `Alt+1…9` jump to a tab (middle-click a tab to close it; “Open in new tab” in the folder menu).

## Run

```sh
dotnet run --project Filewave.csproj -- [path]
```

The previous IDE-style implementation is kept under `legacy/` for reference and is excluded from the build.

`resources/svg/` is not used by Filewave itself any more, but VoltDsk embeds several of its icons (battery, Wi-Fi and category icons) from this folder, so keep it in place.

## Devices
The DEVICES section lists every kind of storage that can be shown as a folder (`MainWindow.Devices.cs`):

| Kind | How it is found | Click | Right-click |
|---|---|---|---|
| Mounted drives (system, USB disk, SD card, disc) | `/proc/self/mounts` + `lsblk` | open | Eject (unmount + power off USB disks) |
| Unmounted drives/partitions | `lsblk` (filesystem, no mount point; small internal system partitions hidden) | `udisksctl mount`, then open | — |
| Android phones (MTP) | USB interface named "MTP" in sysfs | `gio mount mtp://…` (needs **gvfs-mtp**) | — |
| iPhone / iPad | Apple USB vendor `05ac` | `gio mount afc://…` (**gvfs-afc**) or `ifuse` | — |
| Cameras (PTP) | USB still-image class `06` | `gio mount gphoto2://…` (**gvfs-gphoto2**) | — |
| Mounted phones/cameras/shares | `$XDG_RUNTIME_DIR/gvfs/*`, FUSE mounts (jmtpfs, simple-mtpfs, ifuse, …) | open | Eject / Disconnect |
| Network shares | mounted `cifs`, `nfs`, `sshfs`, `rclone`, `davfs` | open | Disconnect (FUSE) |

If the support package for a device is missing, the status bar names the package to install. The list refreshes every 5 seconds.
