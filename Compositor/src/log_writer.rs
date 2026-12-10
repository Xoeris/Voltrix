//! Log output that never blocks the compositor on a slow disk, and keeps session.log from growing without bound.
//!
//! Log lines are handed to a writer thread through a bounded queue. When the disk cannot keep up the queue fills and new
//! lines are dropped (and counted) instead of stalling rendering and input.

use std::fs;
use std::io::{self, Read, Seek, SeekFrom, Write};
use std::path::Path;
use std::sync::OnceLock;
use std::sync::atomic::{AtomicU64, Ordering};
use std::sync::mpsc::{self, RecvTimeoutError, SyncSender};
use std::time::{Duration, Instant};

const QUEUE_LINES: usize = 8192;
/// session.log is rotated once it passes this size. `Manager/start-desktop.sh` uses the same limits.
const MAX_LOG_BYTES: u64 = 200 * 1024 * 1024;
/// How much of the end of a rotated log is kept in session.log.1.
const KEPT_BYTES: u64 = 50 * 1024 * 1024;
const ROTATE_CHECK: Duration = Duration::from_secs(30);

enum Message {
    Line(Vec<u8>),
    Flush(SyncSender<()>),
}

static QUEUE: OnceLock<SyncSender<Message>> = OnceLock::new();
static DROPPED: AtomicU64 = AtomicU64::new(0);

#[derive(Debug, Clone, Copy)]
pub struct QueuedWriter;

impl Write for QueuedWriter {
    fn write(&mut self, bytes: &[u8]) -> io::Result<usize> {
        if queue().try_send(Message::Line(bytes.to_vec())).is_err() {
            DROPPED.fetch_add(1, Ordering::Relaxed);
        }
        Ok(bytes.len())
    }

    fn flush(&mut self) -> io::Result<()> {
        Ok(())
    }
}

/// Waits (briefly) until everything logged so far has been written. Call before the process exits or execs.
pub fn flush() {
    let (done, wait) = mpsc::sync_channel(1);
    if queue().try_send(Message::Flush(done)).is_ok() {
        let _ = wait.recv_timeout(Duration::from_secs(2));
    }
}

fn queue() -> &'static SyncSender<Message> {
    QUEUE.get_or_init(|| {
        let (sender, receiver) = mpsc::sync_channel(QUEUE_LINES);
        let spawned = std::thread::Builder::new().name("voltrix-log".into()).spawn(move || {
            let mut out = io::stdout();
            let mut next_check = Instant::now();
            loop {
                match receiver.recv_timeout(ROTATE_CHECK) {
                    Ok(Message::Line(line)) => {
                        let dropped = DROPPED.swap(0, Ordering::Relaxed);
                        if dropped > 0 {
                            let _ = writeln!(out, "voltrix: dropped {dropped} log lines because the disk was too slow");
                        }
                        let _ = out.write_all(&line);
                    }
                    Ok(Message::Flush(done)) => {
                        let _ = out.flush();
                        let _ = done.send(());
                    }
                    Err(RecvTimeoutError::Timeout) => {}
                    Err(RecvTimeoutError::Disconnected) => break,
                }
                if Instant::now() >= next_check {
                    next_check = Instant::now() + ROTATE_CHECK;
                    if let Ok(path) = fs::read_link("/proc/self/fd/1") {
                        if path.file_name().is_some_and(|name| name == "session.log") {
                            if let Err(error) = rotate(&path, MAX_LOG_BYTES, KEPT_BYTES) {
                                let _ = writeln!(out, "voltrix: could not rotate session.log: {error}");
                            }
                        }
                    }
                }
            }
        });
        if let Err(error) = spawned {
            eprintln!("voltrix: could not start the log thread: {error}");
        }
        sender
    })
}

/// If `path` is larger than `max` bytes, saves its last `keep` bytes to `<path>.1` and empties it in place. Emptying in
/// place matters: the compositor and every app it started share this file through append-mode descriptors.
fn rotate(path: &Path, max: u64, keep: u64) -> io::Result<bool> {
    let length = fs::metadata(path)?.len();
    if length <= max {
        return Ok(false);
    }
    let mut source = fs::File::open(path)?;
    source.seek(SeekFrom::Start(length.saturating_sub(keep)))?;
    let mut old = path.as_os_str().to_owned();
    old.push(".1");
    io::copy(&mut source.take(keep), &mut fs::File::create(old)?)?;
    fs::OpenOptions::new().write(true).open(path)?.set_len(0)?;
    Ok(true)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn rotation_keeps_the_tail_and_empties_the_log() {
        let directory = std::env::temp_dir().join(format!("voltrix-log-test-{}", std::process::id()));
        fs::create_dir_all(&directory).unwrap();
        let log = directory.join("session.log");
        fs::write(&log, b"0123456789").unwrap();

        assert!(!rotate(&log, 10, 4).unwrap());
        let mut appender = fs::OpenOptions::new().append(true).open(&log).unwrap();
        assert!(rotate(&log, 9, 4).unwrap());
        assert_eq!(fs::read(directory.join("session.log.1")).unwrap(), b"6789");
        appender.write_all(b"next").unwrap();
        assert_eq!(fs::read(&log).unwrap(), b"next");

        fs::remove_dir_all(directory).unwrap();
    }
}
