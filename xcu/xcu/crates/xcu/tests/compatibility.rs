//! Cross-provider compatibility harness (spec §13): the exact same operation
//! script must produce identical outcome logs on every backend. This is the
//! executable form of the "provider parity" contract.

use std::sync::atomic::{AtomicU32, Ordering};

use xcu_core::meta::EntryKind;
use xcu_core::opts::{CopyOpts, FindQuery, WriteOpts};
use xcu_core::provider::FilesystemProvider;
use xcu_core::{XPath, XcuResult};

static COUNTER: AtomicU32 = AtomicU32::new(0);

fn xp(s: &str) -> XPath {
    XPath::parse(s).expect("test path should parse")
}

struct HostSandbox {
    root: XPath,
    host_path: std::path::PathBuf,
}

impl HostSandbox {
    fn new() -> Self {
        let id = COUNTER.fetch_add(1, Ordering::Relaxed);
        let dir = std::env::temp_dir().join(format!("xcu-compat-{}-{}", std::process::id(), id));
        std::fs::create_dir_all(&dir).expect("create temp sandbox");
        Self { root: xp(&dir.to_string_lossy()), host_path: dir }
    }
}

impl Drop for HostSandbox {
    fn drop(&mut self) {
        let _ = std::fs::remove_dir_all(&self.host_path);
    }
}

/// Run the shared script, returning a deterministic outcome log:
/// `OK <op>` or `ERR <XCU_CODE> <op>` per step.
fn run_script(fs: &dyn FilesystemProvider, base: &XPath) -> Vec<String> {
    let mut log: Vec<String> = Vec::new();

    let record = |log: &mut Vec<String>, op: &str, r: &XcuResult<()>| match r {
        Ok(()) => log.push(format!("OK {}", op)),
        Err(e) => log.push(format!("ERR {} {}", e.code.as_str(), op)),
    };

    let f = base.join_str("compat.txt").unwrap();
    let g = base.join_str("copy.txt").unwrap();
    let i = base.join_str("renamed.txt").unwrap();
    let d = base.join_str("dir").unwrap();
    let dh = d.join_str("inner.txt").unwrap();
    let t = base.join_str("touched.txt").unwrap();
    let orphan = base.join_str("nope/x.txt").unwrap();

    // 1-3 write / stat / read round-trip
    record(&mut log, "write", &fs.write(&f, b"hello", WriteOpts::default()));
    match fs.stat(&f) {
        Ok(m) if m.kind == EntryKind::File && m.size_bytes == 5 => log.push(String::from("OK stat")),
        Ok(_) => log.push(String::from("ERR XCU_IO_ERROR stat")),
        Err(e) => log.push(format!("ERR {} stat", e.code.as_str())),
    }
    match fs.read(&f) {
        Ok(b) if b == b"hello" => log.push(String::from("OK read")),
        Ok(_) => log.push(String::from("ERR XCU_IO_ERROR read-content")),
        Err(e) => log.push(format!("ERR {} read", e.code.as_str())),
    }

    // 4-6 copy semantics
    let co = CopyOpts { overwrite: false, recursive: false };
    record(&mut log, "copy", &fs.copy(&f, &g, co));
    match fs.copy(&f, &g, co) {
        Err(e) if e.code.as_str() == "XCU_ALREADY_EXISTS" => log.push(String::from("OK copy-conflict")),
        Err(e) => log.push(format!("ERR {} copy-conflict", e.code.as_str())),
        Ok(()) => log.push(String::from("ERR XCU_GENERAL_ERROR copy-conflict")),
    }
    record(
        &mut log,
        "copy-overwrite",
        &fs.copy(&f, &g, CopyOpts { overwrite: true, recursive: false }),
    );
    match fs.read(&g) {
        Ok(b) if b == b"hello" => log.push(String::from("OK copy-content")),
        _ => log.push(String::from("ERR XCU_IO_ERROR copy-content")),
    }

    // 7-8 mkdir / list
    record(&mut log, "mkdir", &fs.mkdir(&d, false));
    match fs.mkdir(&d, false) {
        Err(e) if e.code.as_str() == "XCU_ALREADY_EXISTS" => log.push(String::from("OK mkdir-exists")),
        _ => log.push(String::from("ERR XCU_GENERAL_ERROR mkdir-exists")),
    }
    record(&mut log, "mkdir-parents", &fs.mkdir(&d, true));
    match fs.list(&d) {
        Ok(entries) if entries.is_empty() => log.push(String::from("OK list-empty")),
        Ok(_) => log.push(String::from("ERR XCU_IO_ERROR list-empty")),
        Err(e) => log.push(format!("ERR {} list-empty", e.code.as_str())),
    }
    record(&mut log, "write-inner", &fs.write(&dh, b"x", WriteOpts::default()));
    match fs.list(&d) {
        Ok(entries)
            if entries.len() == 1
                && entries[0].name == "inner.txt"
                && entries[0].kind == EntryKind::File =>
        {
            log.push(String::from("OK list"))
        }
        _ => log.push(String::from("ERR XCU_IO_ERROR list")),
    }
    match fs.list(&f) {
        Err(e) if e.code.as_str() == "XCU_INVALID_ARGUMENT" => log.push(String::from("OK list-file")),
        _ => log.push(String::from("ERR XCU_GENERAL_ERROR list-file")),
    }

    // 9-10 delete rules (spec §0): directories ALWAYS need --recursive
    match fs.delete(&d, false) {
        Err(e) if e.code.as_str() == "XCU_INVALID_ARGUMENT" => {
            log.push(String::from("OK delete-needs-flag"))
        }
        _ => log.push(String::from("ERR XCU_GENERAL_ERROR delete-needs-flag")),
    }
    record(&mut log, "delete-recursive", &fs.delete(&d, true));
    match fs.stat(&d) {
        Err(e) if e.code.as_str() == "XCU_PATH_NOT_FOUND" => log.push(String::from("OK stat-deleted")),
        _ => log.push(String::from("ERR XCU_GENERAL_ERROR stat-deleted")),
    }

    // 11 move semantics
    record(&mut log, "move", &fs.r#move(&f, &i));
    match fs.read(&i) {
        Ok(b) if b == b"hello" => log.push(String::from("OK move-content")),
        _ => log.push(String::from("ERR XCU_IO_ERROR move-content")),
    }
    match fs.stat(&f) {
        Err(e) if e.code.as_str() == "XCU_PATH_NOT_FOUND" => {
            log.push(String::from("OK move-source-gone"))
        }
        _ => log.push(String::from("ERR XCU_GENERAL_ERROR move-source-gone")),
    }

    // 12 find by glob (results sorted by posix path on both backends)
    match fs.find(base, FindQuery { name_pattern: Some(String::from("*.txt")), ..FindQuery::default() }) {
        Ok(found)
            if found.len() == 2
                && found.iter().any(|m| m.name == "renamed.txt")
                && found.iter().any(|m| m.name == "copy.txt") =>
        {
            log.push(String::from("OK find"))
        }
        _ => log.push(String::from("ERR XCU_IO_ERROR find")),
    }

    // 13 missing parent directory
    match fs.write(&orphan, b"x", WriteOpts::default()) {
        Err(e) if e.code.as_str() == "XCU_PATH_NOT_FOUND" => log.push(String::from("OK write-orphan")),
        _ => log.push(String::from("ERR XCU_GENERAL_ERROR write-orphan")),
    }

    // 14 plain file delete needs no --recursive
    record(&mut log, "delete-file", &fs.delete(&i, false));

    // 15 touch + empty-directory delete without the flag must fail too
    record(&mut log, "touch", &fs.touch(&t));
    let empty_dir = base.join_str("empty-dir").unwrap();
    record(&mut log, "mkdir-empty", &fs.mkdir(&empty_dir, false));
    match fs.delete(&empty_dir, false) {
        Err(e) if e.code.as_str() == "XCU_INVALID_ARGUMENT" => {
            log.push(String::from("OK delete-empty-needs-flag"))
        }
        _ => log.push(String::from("ERR XCU_GENERAL_ERROR delete-empty-needs-flag")),
    }

    log
}

#[test]
fn host_and_memory_filesystems_behave_identically() {
    let sandbox = HostSandbox::new();

    let host_log = run_script(&xcu_providers::HostFs::new(), &sandbox.root);
    let mem_log = run_script(&xcu_providers::MemoryFs::new(), &xp("/"));

    assert_eq!(
        host_log, mem_log,
        "\nHOST LOG:\n{:#?}\n\nMEMORY LOG:\n{:#?}",
        host_log, mem_log
    );
    assert!(
        host_log.iter().all(|l| l.starts_with("OK")),
        "unexpected failures in shared script:\n{:#?}",
        host_log
    );
}
