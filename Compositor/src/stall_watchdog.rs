//! Reports freezes of the compositor's main loop in session.log.
//!
//! The main loop calls [`StallWatchdog::beat`] once per iteration. A second thread notices while a beat is overdue and
//! records what the main thread is doing at that moment; the next beat records how long the freeze lasted.

use std::sync::Arc;
use std::sync::atomic::{AtomicU64, Ordering};
use std::time::{Duration, Instant};
use tracing::warn;

const THRESHOLD: Duration = Duration::from_millis(500);
const POLL: Duration = Duration::from_millis(100);

#[derive(Debug)]
pub struct StallWatchdog {
    started: Instant,
    last_beat: Arc<AtomicU64>,
}

impl StallWatchdog {
    /// Must be called on the thread that will call `beat`.
    pub fn start() -> Self {
        let started = Instant::now();
        let last_beat = Arc::new(AtomicU64::new(0));
        let watched = Arc::downgrade(&last_beat);
        // SAFETY: gettid has no preconditions.
        let thread_id = unsafe { libc::gettid() };
        let spawned = std::thread::Builder::new().name("voltrix-watchdog".into()).spawn(move || {
            let mut reported = None;
            while let Some(last_beat) = watched.upgrade() {
                let beat = last_beat.load(Ordering::Relaxed);
                let overdue = (started.elapsed().as_millis() as u64).saturating_sub(beat);
                if overdue >= THRESHOLD.as_millis() as u64 && reported != Some(beat) {
                    reported = Some(beat);
                    let task = format!("/proc/self/task/{thread_id}");
                    warn!(
                        overdue_ms = overdue,
                        thread_state = %thread_state(&read(&format!("{task}/stat"))),
                        waiting_in = %read(&format!("{task}/wchan")),
                        io_pressure = %full_pressure(&read("/proc/pressure/io")),
                        memory_pressure = %full_pressure(&read("/proc/pressure/memory")),
                        "Compositor main loop is stalled"
                    );
                }
                drop(last_beat);
                std::thread::sleep(POLL);
            }
        });
        if let Err(error) = spawned {
            warn!(%error, "Could not start the stall watchdog");
        }
        Self { started, last_beat }
    }

    pub fn beat(&self) {
        let now = self.started.elapsed().as_millis() as u64;
        let gap = now.saturating_sub(self.last_beat.swap(now, Ordering::Relaxed));
        if gap >= THRESHOLD.as_millis() as u64 {
            warn!(stalled_ms = gap, "Compositor main loop resumed after a stall");
        }
    }
}

fn read(path: &str) -> String {
    std::fs::read_to_string(path).unwrap_or_default().trim().to_owned()
}

/// The state letter from `/proc/<pid>/task/<tid>/stat`: R running, S sleeping, D waiting on disk.
fn thread_state(stat: &str) -> String {
    stat.rsplit_once(')')
        .and_then(|(_, rest)| rest.split_whitespace().next())
        .unwrap_or("?")
        .to_owned()
}

/// The "full" line of a pressure file: the share of time in which every task was stalled.
fn full_pressure(text: &str) -> String {
    text.lines()
        .find_map(|line| line.strip_prefix("full "))
        .and_then(|rest| rest.split_whitespace().next())
        .unwrap_or("?")
        .to_owned()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn parses_proc_files() {
        assert_eq!(thread_state("12 (voltrix (x)) D 1 2 3"), "D");
        assert_eq!(full_pressure("some avg10=1.00 avg60=0.00\nfull avg10=0.50 avg60=0.00"), "avg10=0.50");
    }
}
