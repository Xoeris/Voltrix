
## 2026-11-30 — Aurevia file picker
- Open dialogs now start on "All files" (`--filter-index 1`); Save dialogs unchanged.
- Aurevia upload/save: result no longer waits for Filewave's exit (it never arrived, so chosen files were dropped).
- Aurevia tab switch: hidden tabs now get WasHidden(true); shown tab is woken (freeze report; not reproduced on Xvfb).
- Titlebar right-click menu: added to Musify, Medialux, HIDE, VoltAfx (shared TitlebarMenu.Attach).
- Aurevia: Ctrl+V pasted twice; address bar Enter reloaded the old URL with suggestions open; click now selects the address.

## 2026-11-30 — Pin to Top
- Pinned windows now have their own z_index (150): other focused apps no longer draw over them or take their clicks; pinned X11 windows are re-raised after any X raise. Verified nested (Wayland clients) in the open-source build; X11 pinned windows not tested. `render::backdrop_tests::backdrop_dimensions_follow_logical_output_orientation` fails (render.rs, not edited here).

## 2026-11-30 — Multi-monitor fix restored
- The same-day display fix (First only / Second only / Duplicate) had been made in ~/Projects/.Category/Programmings/pub-apps/Voltrix and was missing here, so later installs from this tree overwrote it. Applied that compositor diff to this tree.

## 2026-11-30 — Titlebar menu in Second only
- `open_window_titlebar_menu` numbered displays in space order (active output first), so in Second only the request went to the hidden laptop screen. Now uses the eDP-first order VoltDsk uses.

## 2026-12-01 — Settings reverted after reboot
- `ModeSystemManager.EnsureInitialized` copied the current mode's profile (saved only on a mode switch) over the live config at every VoltDsk start, reverting or deleting later changes (display mode, scale, dock pins, theme, ...). Startup no longer restores it. Reproduced and verified with the built DLL on a scratch config.

## 2026-12-01 — Display page re-applied unchanged values
- Apply sent every preselected picker, so changing only the display mode also applied the shown scale (150% landed on HDMI; the sidebar overlapped at 1280x720). Apply now sends only pickers that differ from the shown value.

## 2026-12-01 — Ctrl+L locked the screen
- Removed the compositor's Ctrl+L -> Lock binding; Ctrl+L now reaches apps (address bar etc.), Super+L still locks. Test: `lock_shortcut_tests`.
- Also removed Ctrl+M -> Quit (it ended the session from any app). Super+Q and Ctrl+Alt+Backspace still quit.
- 2026-12-05: Lyrics matching rejects remix/live/acoustic/etc. versions whose bracketed tag the track lacks (XIME LyricsSearch.cpp matchScore); fixes wrong Apple lyrics for e.g. Porter Robinson "Get Your Wish".
