//! Unified error system (spec §18–19): structured `XCU_*` codes mapped from
//! platform errors, carrying message, technical details, platform info and a
//! suggested resolution. Providers return `XcuResult<T>` and never `panic!`.

use std::fmt;
use std::io;

/// Stable, scriptable error codes.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
#[non_exhaustive]
pub enum XcuErrorCode {
    GeneralError,
    InvalidArgument,
    NotFound,
    PermissionDenied,
    AlreadyExists,
    IoError,
    NetworkError,
    Timeout,
    NotSupported,
    ProcessError,
}

impl XcuErrorCode {
    pub const fn as_str(self) -> &'static str {
        match self {
            Self::GeneralError => "XCU_GENERAL_ERROR",
            Self::InvalidArgument => "XCU_INVALID_ARGUMENT",
            Self::NotFound => "XCU_NOT_FOUND",
            Self::PermissionDenied => "XCU_PERMISSION_DENIED",
            Self::AlreadyExists => "XCU_ALREADY_EXISTS",
            Self::IoError => "XCU_IO_ERROR",
            Self::NetworkError => "XCU_NETWORK_ERROR",
            Self::Timeout => "XCU_TIMEOUT",
            Self::NotSupported => "XCU_NOT_SUPPORTED",
            Self::ProcessError => "XCU_PROCESS_ERROR",
        }
    }

    /// Standard exit code (spec §18).
    pub const fn exit_code(self) -> i32 {
        match self {
            Self::GeneralError => 1,
            Self::InvalidArgument => 2,
            Self::NotFound => 3,
            Self::PermissionDenied => 4,
            Self::AlreadyExists => 5,
            Self::IoError => 6,
            Self::NetworkError => 7,
            Self::Timeout => 8,
            Self::NotSupported => 9,
            Self::ProcessError => 10,
        }
    }

    /// Platform error → XCU error mapping (spec §19.1 starting table).
    pub fn from_io(kind: io::ErrorKind) -> Self {
        match kind {
            io::ErrorKind::NotFound => Self::NotFound,
            io::ErrorKind::PermissionDenied => Self::PermissionDenied,
            io::ErrorKind::AlreadyExists => Self::AlreadyExists,
            _ => Self::IoError,
        }
    }
}

impl fmt::Display for XcuErrorCode {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str(self.as_str())
    }
}

/// Structured XCU error.
#[derive(Debug, Clone)]
pub struct XcuError {
    pub code: XcuErrorCode,
    pub message: String,
    pub details: Option<String>,
    pub platform_info: Option<String>,
    pub suggestion: Option<String>,
    pub path: Option<String>,
}

impl XcuError {
    pub const EXIT_SUCCESS: i32 = 0;

    pub fn new(code: XcuErrorCode, message: impl Into<String>) -> Self {
        Self {
            code,
            message: message.into(),
            details: None,
            platform_info: None,
            suggestion: None,
            path: None,
        }
    }

    pub fn invalid(message: impl Into<String>) -> Self {
        Self::new(XcuErrorCode::InvalidArgument, message)
    }

    pub fn not_found(path: impl Into<String>) -> Self {
        let p = path.into();
        Self::new(XcuErrorCode::NotFound, format!("no such file or directory: {}", p)).with_path(p)
    }

    pub fn already_exists(path: impl Into<String>) -> Self {
        let p = path.into();
        Self::new(
            XcuErrorCode::AlreadyExists,
            format!("file or directory already exists: {}", p),
        )
        .with_path(p)
    }

    pub fn permission_denied(path: impl Into<String>, reason: impl Into<String>) -> Self {
        let p = path.into();
        Self::new(XcuErrorCode::PermissionDenied, reason).with_path(p)
    }

    pub fn not_supported(message: impl Into<String>) -> Self {
        Self::new(XcuErrorCode::NotSupported, message)
    }

    pub fn io(message: impl Into<String>) -> Self {
        Self::new(XcuErrorCode::IoError, message)
    }

    pub fn network(message: impl Into<String>) -> Self {
        Self::new(XcuErrorCode::NetworkError, message)
    }

    pub fn with_details(mut self, d: impl Into<String>) -> Self {
        self.details = Some(d.into());
        self
    }

    pub fn with_platform(mut self, p: impl Into<String>) -> Self {
        self.platform_info = Some(p.into());
        self
    }

    pub fn with_suggestion(mut self, s: impl Into<String>) -> Self {
        self.suggestion = Some(s.into());
        self
    }

    pub fn with_path(mut self, p: impl Into<String>) -> Self {
        self.path = Some(p.into());
        self
    }
}

impl From<io::Error> for XcuError {
    fn from(e: io::Error) -> Self {
        let mut err = Self::new(XcuErrorCode::from_io(e.kind()), friendly_io_message(&e));
        if let Some(raw) = e.raw_os_error() {
            err.platform_info = Some(format!("raw_os_error={}", raw));
        }
        err.details = Some(e.to_string());
        err
    }
}

fn friendly_io_message(e: &io::Error) -> String {
    match e.kind() {
        io::ErrorKind::NotFound => "no such file or directory".to_string(),
        io::ErrorKind::PermissionDenied => "permission denied".to_string(),
        io::ErrorKind::AlreadyExists => "file or directory already exists".to_string(),
        _ => e.to_string(),
    }
}

impl fmt::Display for XcuError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        write!(f, "{}: {}", self.code, self.message)?;
        if let Some(s) = &self.suggestion {
            write!(f, " (hint: {})", s)?;
        }
        Ok(())
    }
}

impl std::error::Error for XcuError {}

pub type XcuResult<T> = Result<T, XcuError>;
