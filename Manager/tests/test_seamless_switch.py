"""Offline tests for the seamless compositor switch blockers in Manager/voltrix-supervisor."""
from pathlib import Path
import tempfile
import unittest

from test_stale_session_reap import load_supervisor, make_fake_proc

# Compositor 100 listens on wayland-1, its Xwayland 101 on X0; 200 is a standby compositor on wayland-2.
SS = """Netid State  Recv-Q Send-Q Local Address:Port Peer Address:Port Process
u_str LISTEN 0 4096 /run/user/1000/wayland-1 11 * 0 users:(("voltrix-composi",pid=100,fd=5))
u_str LISTEN 0 4096 @/tmp/.X11-unix/X0 12 * 0 users:(("Xwayland",pid=101,fd=4))
u_str LISTEN 0 4096 /run/user/1000/wayland-2 13 * 0 users:(("voltrix-composi",pid=200,fd=5))
u_str ESTAB 0 0 /run/user/1000/wayland-1 21 * 31 users:(("voltrix-composi",pid=100,fd=40))
u_str ESTAB 0 0 * 31 * 21 users:(("Telegram",pid=300,fd=9))
u_str ESTAB 0 0 /run/user/1000/wayland-1 22 * 32 users:(("voltrix-composi",pid=100,fd=41))
u_str ESTAB 0 0 * 32 * 22 users:(("VoltDsk",pid=102,fd=9))
u_str ESTAB 0 0 /run/user/1000/wayland-1 23 * 33 users:(("voltrix-composi",pid=100,fd=42))
u_str ESTAB 0 0 * 33 * 23 users:(("xdg-desktop-por",pid=400,fd=9))
u_str ESTAB 0 0 @/tmp/.X11-unix/X0 24 * 34 users:(("Xwayland",pid=101,fd=7))
u_str ESTAB 0 0 * 34 * 24 users:(("zeed",pid=301,fd=9))
u_str ESTAB 0 0 /run/user/1000/wayland-2 25 * 35 users:(("voltrix-composi",pid=200,fd=40))
u_str ESTAB 0 0 * 35 * 25 users:(("NewApp",pid=500,fd=9))
u_str ESTAB 0 0 /run/user/1000/wayland-1 27 * 37 users:(("voltrix-composi",pid=100,fd=43))
u_str ESTAB 0 0 * 37 * 27 users:(("mpvpaper",pid=700,fd=9))
u_str ESTAB 0 0 /run/user/1000/pipewire-0 26 * 36 users:(("pipewire",pid=600,fd=40))
u_str ESTAB 0 0 * 36 * 26 users:(("Telegram",pid=302,fd=9))
"""


class SeamlessSwitchTests(unittest.TestCase):
    def setUp(self) -> None:
        self.sup = load_supervisor()

    def test_display_clients_only_of_the_owner(self) -> None:
        self.assertEqual(self.sup.display_clients_from_ss(SS, {100, 101, 102}), {300, 301, 400, 700})

    def test_blockers_skip_shell_children_and_services(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            proc = Path(tmp)
            make_fake_proc(proc, 100, 1, "voltrix-composi")
            make_fake_proc(proc, 101, 100, "Xwayland")
            make_fake_proc(proc, 102, 100, "VoltDsk")
            make_fake_proc(proc, 300, 1, "Telegram")
            make_fake_proc(proc, 301, 1, "zeed")
            make_fake_proc(proc, 700, 1, "mpvpaper")
            make_fake_proc(proc, 400, 1, "xdg-desktop-por",
                           cgroup="0::/user.slice/user-1000.slice/user@1000.service/app.slice/xdg-desktop-portal-gtk.service\n")
            self.assertEqual(self.sup.blocking_apps(100, SS, proc_root=proc), ["Telegram", "zeed"])

    def test_no_apps_means_no_blockers(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            proc = Path(tmp)
            make_fake_proc(proc, 100, 1, "voltrix-composi")
            make_fake_proc(proc, 101, 100, "Xwayland")
            make_fake_proc(proc, 102, 100, "VoltDsk")
            make_fake_proc(proc, 700, 1, "mpvpaper")  # the wallpaper player alone does not block a switch
            shell_only = "\n".join(l for l in SS.splitlines() if "pid=300" not in l and "pid=301" not in l and "pid=400" not in l
                                   and not l.endswith("21 users:((\"voltrix-composi\",pid=100,fd=40))"))
            self.assertEqual(self.sup.blocking_apps(100, shell_only, proc_root=proc), [])


if __name__ == "__main__":
    unittest.main()
