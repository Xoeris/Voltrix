use std::process::Command;

#[test]
fn clear_command_registered_with_alias() {
    let spec = xcu::commands::lookup("clear").expect("'clear' should be registered");
    assert_eq!(spec.name, "clear");
    let alias = xcu::commands::lookup("cls").expect("'cls' alias should resolve to 'clear'");
    assert_eq!(alias.name, "clear");
}

#[test]
fn clear_json_returns_structured_payload() {
    let argv: Vec<String> = ["clear", "--json"].iter().map(|s| s.to_string()).collect();
    let res = xcu::dispatch_argv(&argv);
    assert!(res.success);
    assert_eq!(res.exit_code, 0);
    assert_eq!(res.command, "clear");
    let data = res.data.expect("clear should return JSON data");
    assert_eq!(data["cleared"], true);
    assert_eq!(data["screen"], true);
    assert_eq!(data["scrollback"], true);
}

#[test]
fn clear_cli_emits_full_screen_and_scrollback_erase_sequence() {
    let bin = env!("CARGO_BIN_EXE_xcu");
    let out = Command::new(bin)
        .arg("clear")
        .output()
        .expect("run xcu clear");
    assert!(out.status.success());
    assert_eq!(out.stdout, b"\x1b[0m\x1b[?6l\x1b[r\x1b[3J\x1b[2J\x1b[H");
    assert!(out.stderr.is_empty());
}
