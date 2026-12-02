"""Offline unit tests for stale Voltrix compositor session reaping in manager/voltrix-supervisor."""
from importlib.machinery import SourceFileLoader
import os
from pathlib import Path
import sys
import tempfile
from types import ModuleType
import unittest

SUPERVISOR_PATH = Path(__file__).resolve().parents[1] / "voltrix-supervisor"


def load_supervisor() -> ModuleType:
    loader = SourceFileLoader("voltrix_supervisor_mod", str(SUPERVISOR_PATH))
    mod = ModuleType(loader.name)
    mod.__file__ = str(SUPERVISOR_PATH)
    sys.modules[loader.name] = mod
    loader.exec_module(mod)
    return mod


def make_fake_proc(
    proc_root: Path,
    pid: int,
    ppid: int,
    comm: str,
    *,
    exe: str | None = None,
    frame_dir: str | None = None,
    cgroup: str = "0::/user.slice/user-1000.slice/session-22.scope\n",
    state: str = "S",
) -> None:
    pdir = proc_root / str(pid)
    pdir.mkdir(parents=True, exist_ok=True)
    (pdir / "stat").write_text(f"{pid} ({comm}) {state} {ppid} 1 1 0 -1 0\n", encoding="utf-8")
    (pdir / "comm").write_text(f"{comm}\n", encoding="utf-8")
    (pdir / "cgroup").write_text(cgroup, encoding="utf-8")
    env = f"VOLTRIX_FRAME_ASSET_DIR={frame_dir}\0".encode("utf-8") if frame_dir else b"PATH=/usr/bin\0"
    (pdir / "environ").write_bytes(env)
    if exe:
        os.symlink(exe, pdir / "exe")


class TestStaleSessionReap(unittest.TestCase):
    def setUp(self):
        self.sup = load_supervisor()

    def test_collects_only_dead_compositor_session_processes(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            proc_root = root / "proc"
            runtime = root / "run"
            proc_root.mkdir()
            runtime.mkdir()

            my_uid = os.getuid()
            # Live supervisor (500) -> Live active compositor (700) -> Live VoltDsk (710) -> Live app (720)
            make_fake_proc(proc_root, 500, 1, "python3", exe="/usr/bin/python3")
            make_fake_proc(proc_root, 700, 500, "voltrix-composi", exe="/usr/local/bin/voltrix-compositor")
            make_fake_proc(proc_root, 710, 700, "VoltDsk", exe="/usr/lib/voltrix/VoltDsk", frame_dir=str(runtime / "voltrix-frame-700"))
            make_fake_proc(proc_root, 720, 710, "Voltrix.Termina", exe="/usr/lib/voltrix/terminal/Voltrix.Terminal", frame_dir=str(runtime / "voltrix-frame-700"))

            # Dead compositor 300's orphaned apps (reparented to 1):
            make_fake_proc(proc_root, 310, 1, "VoltMsc", exe="/usr/lib/voltrix/msc/VoltMsc", frame_dir=str(runtime / "voltrix-frame-300"))
            make_fake_proc(proc_root, 320, 1, "Voltrix.Termina", exe="/usr/lib/voltrix/terminal/Voltrix.Terminal", frame_dir=str(runtime / "voltrix-frame-300"))
            # Child of orphaned terminal that cleared VOLTRIX_FRAME_ASSET_DIR must still be reaped:
            make_fake_proc(proc_root, 321, 320, "node", exe="/usr/bin/node", frame_dir=None)
            # Orphaned GradleDaemon from another dead compositor 100:
            make_fake_proc(proc_root, 150, 1, "java", exe="/usr/lib/jvm/java-21/bin/java", frame_dir=str(runtime / "voltrix-frame-100"))

            # Protected systemd user service (must NEVER be reaped even if stale env leaked):
            make_fake_proc(
                proc_root, 800, 1, "python", exe="/usr/bin/python",
                frame_dir=str(runtime / "voltrix-frame-300"),
                cgroup="0::/user.slice/user-1000.slice/user@1000.service/app.slice/pipewire.service\n",
            )
            # Unrelated process with no VOLTRIX_FRAME_ASSET_DIR (must NEVER be reaped):
            make_fake_proc(proc_root, 900, 1, "sshd", exe="/usr/bin/sshd", frame_dir=None)
            # Reaper itself (950):
            make_fake_proc(proc_root, 950, 1, "python3", exe="/usr/bin/python3", frame_dir=None)

            targets, live = self.sup.collect_stale_session_pids(
                runtime,
                proc_root=proc_root,
                uid=my_uid,
                self_pid=950,
            )

            self.assertEqual(live, {700})
            self.assertEqual(targets, {310, 320, 321, 150})
            for protected_pid in (500, 700, 710, 720, 800, 900, 950):
                self.assertNotIn(protected_pid, targets)

    def test_cleanup_stale_frame_dirs_keeps_live_removes_dead(self):
        with tempfile.TemporaryDirectory() as tmp:
            runtime = Path(tmp)
            live_dir = runtime / "voltrix-frame-700"
            dead_dir1 = runtime / "voltrix-frame-300"
            dead_dir2 = runtime / "voltrix-frame-100"
            unrelated = runtime / "voltrix-other"
            for d in (live_dir, dead_dir1, dead_dir2, unrelated):
                d.mkdir()
                (d / "file.txt").write_text("x", encoding="utf-8")

            removed = self.sup.cleanup_stale_frame_dirs(runtime, {700})
            self.assertEqual(removed, 2)
            self.assertTrue(live_dir.exists())
            self.assertTrue(unrelated.exists())
            self.assertFalse(dead_dir1.exists())
            self.assertFalse(dead_dir2.exists())


if __name__ == "__main__":
    unittest.main()
