# Terminal

Voltrix Terminal is the built-in terminal emulator, written with Avalonia only (no VTE/GTK/Qt). It runs your login shell on a real pseudo-terminal.

## Features

- xterm-compatible emulator: UTF-8, wide characters, 16/256/true colour, bold/italic/underline/strikethrough/inverse, scroll regions, alternate screen (vim, less, htop), application cursor keys, bracketed paste, mouse reporting (X10/SGR), focus reporting, window title (OSC 0/2) and the usual cursor/erase/insert/delete sequences.
- 10 000 lines of scrollback, mouse-wheel and `Shift+PageUp/PageDown` scrolling.
- Tabs, text selection (drag, double click for a word, triple click for a line), copy/paste, context menu.
- Resizes with the window and tells the shell (`SIGWINCH`).

## Dropping files

Drag files or folders from Filewave (or any app that offers file URIs) onto a Terminal tab:

- **Plain drop** inserts the path(s) at the cursor, quoted for the shell and followed by a space.
- **Ctrl + drop** pastes the contents instead: text files (up to 1 MiB) are pasted like normal paste, images are put on the system clipboard — and when a program (not just the shell prompt) is running, Ctrl+V is sent to it so it can take the image — and anything else falls back to its path.

While dragging, the pane is outlined and says what a release will do. A short notice reports the result.

## Keys

`Shift+Enter` new line without running the command (a literal line break at a bash/zsh prompt, Esc+Enter — Alt+Enter — inside programs and fish), `Ctrl+Shift+T` new tab, `Ctrl+Shift+W` close tab, `Ctrl+Shift+K` clear current tab (or run `xcu clear` / `xcu cls`), `Ctrl+Shift+N` new window, `Ctrl+Tab` / `Ctrl+Shift+Tab` or `Ctrl+Shift+PageUp/Down` switch tabs, `Alt+1…9` jump to a tab, `Ctrl+Left/Right` word left/right, `Ctrl+Backspace` delete previous word, `Ctrl+Delete` delete next word, `Ctrl+Up/Down` scroll history one line (full-screen apps get the xterm sequences instead), `Ctrl+Shift+C/V` copy/paste (also `Ctrl+Insert` / `Shift+Insert`), `Ctrl+Shift+A` select all, `Ctrl+Shift++/−/Backspace` or `Ctrl+scroll` text size.

## Command line

```sh
Voltrix.Terminal [--working-directory DIR] [-e COMMAND [ARGS...]]
```

## Build

```sh
dotnet build Voltrix.Terminal.csproj -c Release
```

`Build.sh` publishes it to `build/shell/terminal/` next to Filewave and Settings.

## Copy / paste
- **Ctrl+V** and **Ctrl+Shift+V** / **Shift+Insert** paste the clipboard text (bracketed paste when the program asked for it). If the clipboard holds no text and a program (not the shell prompt) is running, Ctrl+V is passed to that program.
- **Ctrl+C** copies when text is selected (and clears the selection); with no selection it is the interrupt key. **Ctrl+Shift+C** / **Ctrl+Insert** always copy. The clipboard is flushed so other apps can read it.

- Double-click the empty area of the tab bar to open a new tab.
