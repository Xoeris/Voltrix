import contextlib
import io
import os
from pathlib import Path
import runpy
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[1]


class RecoveryTests(unittest.TestCase):
    def setUp(self):
        self.code = runpy.run_path(str(ROOT / 'voltrix.recovery'))
        self.main = self.code['main']
        self.state = self.main.__globals__

    def test_all_requested_forms_parse(self):
        forms = ['restart', 'start', 'debug', 'shutdown', 'reboot', 'settings',
                 'start voltrix', 'stop voltrix', 'restart voltrix', 'disable voltrix',
                 'enable voltrix', 'uninstall voltrix', 'install voltrix', 'kill voltrix',
                 'logs save', 'logs save /tmp/log.xtf', 'test voltrix']
        for form in forms:
            with self.subTest(command=form):
                self.code['parser']().parse_args(form.split())
        with contextlib.redirect_stderr(io.StringIO()):
            for args in (['enable'], ['enable', 'recovery'], ['start', 'other'], ['logs', 'delete']):
                with self.assertRaises(SystemExit):
                    self.code['parser']().parse_args(args)

    def test_recovery_menu_pages_cover_each_command_form(self):
        pages = self.code['MENU_PAGES']
        menu_forms = [form for _, entries in pages for _, form in entries if form != ['__logout']]
        expected = [
            ['test', 'voltrix'], ['debug'], ['start', 'voltrix'], ['stop', 'voltrix'],
            ['restart', 'voltrix'], ['enable', 'voltrix'], ['disable', 'voltrix'], ['kill', 'voltrix'],
            ['install', 'voltrix'], ['uninstall', 'voltrix'], ['logs', 'save'], ['settings'],
            ['start'], ['restart'], ['reboot'], ['shutdown'],
        ]
        self.assertEqual(menu_forms, expected)
        self.assertEqual(len(pages), 3)

    def test_services_and_power_are_explicit_and_separate(self):
        calls = []
        def run(args, **kwargs):
            calls.append((args, kwargs))
            return 0
        with patch.dict(self.state, run=run):
            self.assertEqual(self.main(['start']), 0)
            self.assertEqual(calls[-1], (['/usr/local/libexec/voltrix-recovery-force', 'start'], {'admin': True}))
            calls.clear()
            self.assertEqual(self.main(['start', 'voltrix']), 0)
            self.assertEqual(calls, [
                (['systemctl', 'reset-failed', 'voltrix.service'], {'admin': True}),
                (['systemctl', 'start', 'voltrix.service'], {'admin': True}),
            ])
            calls.clear()
            self.assertEqual(self.main(['restart', 'voltrix']), 0)
            self.assertEqual(calls[-1], (['systemctl', 'restart', 'voltrix.service'], {'admin': True}))
            calls.clear()
            self.assertEqual(self.main(['stop', 'voltrix']), 0)
            self.assertEqual(calls, [(['systemctl', 'stop', 'voltrix.service'], {'admin': True})])
            for args, expected in [
                (['enable', 'voltrix'], ['systemctl', 'enable', 'voltrix.service']),
                (['disable', 'voltrix'], ['systemctl', 'disable', 'voltrix.service']),
                (['shutdown'], ['systemctl', 'poweroff']),
                (['reboot'], ['systemctl', 'reboot']),
            ]:
                calls.clear()
                self.assertEqual(self.main(args), 0)
                self.assertEqual(calls[-1], (expected, {'admin': True}))

    def test_failure_triggers_static_recovery_without_restart_loop(self):
        direct = (ROOT.parent / 'manager' / 'voltrix.service').read_text()
        recovery = (ROOT / 'voltrix.recovery.service').read_text()
        self.assertIn('OnFailure=voltrix.recovery.service', direct)
        self.assertIn('Restart=on-failure', direct)
        self.assertIn('StartLimitBurst=3', direct)
        self.assertIn('ExecStartPre=+/usr/bin/chvt 1', direct)
        self.assertIn('ExecCondition=/usr/local/libexec/voltrix-recovery-condition', recovery)
        self.assertNotIn('[Install]', [line for line in recovery.splitlines() if not line.startswith('#')])
        self.assertIn('TTYVHangup=no', recovery)
        self.assertIn('TTYVTDisallocate=no', recovery)
        self.assertIn('KillMode=process', recovery)
        self.assertIn('Restart=no', recovery)
        self.assertNotIn('voltrix.service', recovery)
        hotkey_unit = (ROOT / 'voltrix-recovery-hotkey.service').read_text()
        self.assertIn('ExecStart=/usr/local/libexec/voltrix-recovery-hotkey', hotkey_unit)
        self.assertIn('WantedBy=multi-user.target', hotkey_unit)
        self.assertIn('Ctrl+Alt+F8', (ROOT / 'voltrix-recovery-hotkey').read_text())

    def test_clean_stop_does_not_start_recovery(self):
        calls = []
        with patch.dict(self.state, run=lambda args, **kw: calls.append(args) or 0):
            self.assertEqual(self.main(['stop', 'voltrix']), 0)
        self.assertEqual(calls, [['systemctl', 'stop', 'voltrix.service']])
        self.assertFalse(any('voltrix.recovery.service' in call for call in calls))

    def test_recovery_leaves_failed_session_until_manual_retry(self):
        calls = []
        with patch.dict(self.state, run=lambda args, **kw: calls.append(args) or 0):
            # Merely starting the recovery console has no Voltrix action.
            self.assertEqual(self.main(['start']), 0)
            self.assertEqual(calls, [['/usr/local/libexec/voltrix-recovery-force', 'start']])
            calls.clear()
            # A deliberate retry clears the failed state and starts the session.
            self.assertEqual(self.main(['start', 'voltrix']), 0)
        self.assertEqual(calls, [
            ['systemctl', 'reset-failed', 'voltrix.service'],
            ['systemctl', 'start', 'voltrix.service'],
        ])

    def test_uninstall_and_kill_require_confirmation(self):
        calls = []
        with patch.dict(self.state, elevate=lambda args: None,
                        confirm=lambda *args: False, run=lambda *args, **kw: calls.append(args)):
            self.assertEqual(self.main(['kill', 'voltrix']), 1)
            self.assertEqual(self.main(['uninstall', 'voltrix']), 1)
        self.assertEqual(calls, [])

    def test_uninstall_paths_preserve_recovery_and_user_data(self):
        paths = self.code['VOLTRIX_PATHS']
        self.assertIn('/usr/local/bin/vlt', paths)
        for name in paths:
            self.assertNotIn('recovery', name)
            self.assertNotIn('/home/', name)
            self.assertNotEqual(name, '/usr/share/voltrix')

    def test_kill_includes_orphan_watchers_but_preserves_recovery_and_reused_pids(self):
        original = {
            101: (1, 'old', Path('/usr/local/bin/voltrix-compositor'), ()),
            102: (101, 'child', Path('/usr/bin/Xwayland'), ()),
            103: (1, 'watcher', Path('/usr/bin/python3'), ('python3', '/usr/local/bin/vlt.hardware', 'audio-watch')),
            104: (1, 'recovery', Path('/usr/bin/python3'), ('python3', '/usr/lib/voltrix-recovery/voltrix.recovery')),
        }
        current = dict(original)
        current[101] = (1, 'new', Path('/usr/bin/unrelated'), ())
        snapshots = iter([original, current, current])
        killed = []
        with patch.dict(self.state, elevate=lambda args: None, confirm=lambda *args: True,
                        stop_voltrix=lambda: 0, process_snapshot=lambda: next(snapshots)), \
             patch('os.kill', side_effect=lambda pid, sig: killed.append(pid)), patch('time.sleep'):
            self.assertEqual(self.main(['kill', 'voltrix']), 0)
        self.assertEqual(killed, [102, 103, 102, 103])

    def test_source_install_disables_automatic_restart(self):
        calls = []
        with tempfile.TemporaryDirectory() as directory:
            source = Path(directory)
            (source / 'compositor').mkdir()
            (source / 'Compositor/Cargo.toml').touch()
            (source / 'Install.sh').touch()
            with patch.dict(self.state, settings=lambda: {'source': directory},
                            account=lambda: SimpleNamespace(pw_name='testuser'),
                            run=lambda args, **kw: calls.append((args, kw)) or 0), \
                 patch('os.geteuid', return_value=1000), \
                 patch.dict(os.environ, VOLTRIX_LOCK_SOCKET='/fake/socket'):
                self.assertEqual(self.main(['install', 'voltrix']), 0)
            self.assertEqual(calls[0][0], ['bash', str(source / 'Install.sh'), '--enable-session-service', '--user', 'testuser'])
            self.assertNotIn('VOLTRIX_LOCK_SOCKET', calls[0][1]['env'])

    def test_log_export_path_content_and_permissions(self):
        with tempfile.TemporaryDirectory() as directory:
            target = Path(directory) / 'log with spaces.xtf'
            user = SimpleNamespace(pw_dir=directory, pw_uid=1000, pw_gid=1000)
            with patch.dict(self.state, account=lambda: user, capture=lambda args: (0, 'sample journal\n')), \
                 patch.object(Path, 'glob', return_value=iter(())), \
                 patch.object(Path, 'rglob', return_value=iter(())), \
                 patch('os.geteuid', return_value=1000), \
                 contextlib.redirect_stdout(io.StringIO()):
                self.assertEqual(self.main(['logs', 'save', str(target)]), 0)
                self.assertIn('sample journal', target.read_text())
                self.assertEqual(target.stat().st_mode & 0o777, 0o600)
                self.assertEqual(self.main(['logs', 'save']), 0)
                self.assertTrue(list(Path(directory).iterdir()))
                with self.assertRaises(ValueError):
                    self.main(['logs', 'save', str(target.with_suffix('.txt'))])

    def test_diagnostics_never_launch_graphics_or_change_services(self):
        calls = []
        def capture(args):
            calls.append(args)
            return 0, 'LoadState=loaded\nActiveState=inactive\nResult=success\n'
        with patch.dict(self.state, capture=capture), \
             patch('os.access', return_value=True), \
             patch.dict(self.state, voltrix_mode=lambda: 'direct PAM session'), \
             patch.object(Path, 'read_text', return_value='User=testuser\nPAMName=login\nTTYPath=/dev/tty1\nExecStart=/usr/local/bin/voltrix-session-start\nRestart=on-failure\nOnFailure=voltrix.recovery.service\n'), \
             patch('pwd.getpwnam', return_value=SimpleNamespace(pw_name='testuser')), \
             contextlib.redirect_stdout(io.StringIO()):
            self.assertEqual(self.main(['test', 'voltrix']), 0)
        self.assertTrue(calls)
        for args in calls:
            self.assertIn(args[0], ('systemctl', 'systemd-analyze', 'journalctl'))
            if args[0] == 'systemctl':
                self.assertEqual(args[1], 'show')

    def test_recovery_service_authenticates_and_has_no_boot_target(self):
        unit = (ROOT / 'voltrix.recovery.service').read_text()
        lines = [line for line in unit.splitlines() if not line.startswith('#')]
        self.assertNotIn('[Install]', lines)
        self.assertFalse(any(line.startswith(('WantedBy=', 'RequiredBy=', 'Alias=')) for line in lines))
        self.assertIn('ExecStart=/usr/bin/login --shell /usr/local/libexec/voltrix-recovery-console', lines)
        self.assertIn('TTYPath=/dev/tty8', lines)
        self.assertNotIn('--autologin', unit)

if __name__ == '__main__':
    unittest.main()
