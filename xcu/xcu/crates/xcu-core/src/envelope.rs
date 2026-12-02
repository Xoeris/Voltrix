//! Stable JSON envelope, schema v1 (spec §17.1). This shape is the public
//! contract for scripts; breaking changes bump `SCHEMA_VERSION` (spec §33).

use serde::Serialize;

use crate::error::{XcuError, XcuErrorCode};

pub const SCHEMA_VERSION: u32 = 1;

#[derive(Debug, Clone, Serialize)]
pub struct ErrorDto {
    pub code: &'static str,
    pub message: String,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub details: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub platform_info: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub suggestion: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub path: Option<String>,
}

impl From<&XcuError> for ErrorDto {
    fn from(e: &XcuError) -> Self {
        Self {
            code: e.code.as_str(),
            message: e.message.clone(),
            details: e.details.clone(),
            platform_info: e.platform_info.clone(),
            suggestion: e.suggestion.clone(),
            path: e.path.clone(),
        }
    }
}

/// Envelope field order matches spec §17.1 exactly.
#[derive(Debug, Clone, Serialize)]
pub struct Envelope {
    pub xcu_version: String,
    pub schema_version: u32,
    pub success: bool,
    pub command: String,
    pub exit_code: i32,
    pub data: Option<serde_json::Value>,
    pub warnings: Vec<String>,
    pub error: Option<ErrorDto>,
}

impl Envelope {
    pub fn success(
        command: &str,
        data: Option<serde_json::Value>,
        warnings: Vec<String>,
        version: &str,
    ) -> Self {
        Self {
            xcu_version: version.to_string(),
            schema_version: SCHEMA_VERSION,
            success: true,
            command: command.to_string(),
            exit_code: 0,
            data,
            warnings,
            error: None,
        }
    }

    pub fn failure(
        command: &str,
        err: &XcuError,
        warnings: Vec<String>,
        version: &str,
    ) -> Self {
        let code: XcuErrorCode = err.code;
        Self {
            xcu_version: version.to_string(),
            schema_version: SCHEMA_VERSION,
            success: false,
            command: command.to_string(),
            exit_code: code.exit_code(),
            data: None,
            warnings,
            error: Some(ErrorDto::from(err)),
        }
    }

    pub fn to_json_string(&self) -> String {
        serde_json::to_string(self).unwrap_or_else(|_| {
            format!("{{\"success\":false,\"schema_version\":{}}}", SCHEMA_VERSION)
        })
    }

    pub fn to_json_pretty(&self) -> String {
        serde_json::to_string_pretty(self).unwrap_or_else(|_| self.to_json_string())
    }
}
