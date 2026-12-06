//! Standard exit codes (spec §18).

use crate::error::XcuErrorCode;

pub const SUCCESS: i32 = 0;
pub const GENERAL_ERROR: i32 = 1;
pub const INVALID_ARGUMENT: i32 = 2;
pub const NOT_FOUND: i32 = 3;
pub const PERMISSION_DENIED: i32 = 4;
pub const ALREADY_EXISTS: i32 = 5;
pub const IO_ERROR: i32 = 6;
pub const NETWORK_ERROR: i32 = 7;
pub const TIMEOUT: i32 = 8;
pub const NOT_SUPPORTED: i32 = 9;
pub const PROCESS_ERROR: i32 = 10;

pub fn for_code(code: XcuErrorCode) -> i32 {
    code.exit_code()
}
