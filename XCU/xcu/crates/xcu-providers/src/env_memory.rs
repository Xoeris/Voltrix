//! In-memory environment provider for tests.

use std::collections::HashMap;
use std::sync::Mutex;

use xcu_core::error::XcuResult;
use xcu_core::locations::LogicalLocation;
use xcu_core::provider::EnvironmentProvider;
use xcu_core::xpath::XPath;

pub struct MemoryEnv {
    vars: Mutex<HashMap<String, String>>,
    pub cwd: String,
}

impl MemoryEnv {
    pub fn new() -> Self {
        let mut vars = HashMap::new();
        vars.insert("HOME".to_string(), "/home/tester".to_string());
        vars.insert("PATH".to_string(), "/usr/bin:/bin".to_string());
        Self { vars: Mutex::new(vars), cwd: "/home/tester/project".to_string() }
    }

    fn lookup(&self, key: &str) -> Option<String> {
        self.vars
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .get(key)
            .cloned()
    }

    fn home(&self) -> XcuResult<XPath> {
        XPath::parse(&self.lookup("HOME").unwrap_or_else(|| "/home/tester".to_string()))
    }
}

impl Default for MemoryEnv {
    fn default() -> Self {
        Self::new()
    }
}

impl EnvironmentProvider for MemoryEnv {
    fn get(&self, key: &str) -> Option<String> {
        self.lookup(key)
    }

    fn set(&self, key: &str, value: &str) {
        self.vars
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .insert(key.to_string(), value.to_string());
    }

    fn unset(&self, key: &str) {
        self.vars.lock().unwrap_or_else(|e| e.into_inner()).remove(key);
    }

    fn vars(&self) -> Vec<(String, String)> {
        self.vars
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .iter()
            .map(|(k, v)| (k.clone(), v.clone()))
            .collect()
    }

    fn logical(&self, location: LogicalLocation) -> XcuResult<XPath> {
        match location {
            LogicalLocation::Home => self.home(),
            LogicalLocation::Config => match self.get("XCU_CONFIG") {
                Some(v) if !v.is_empty() => XPath::parse(&v),
                _ => self.home()?.join_str(".xcu"),
            },
            LogicalLocation::Data => match self.get("XCU_DATA") {
                Some(v) if !v.is_empty() => XPath::parse(&v),
                _ => self.home()?.join_str(".xcu/data"),
            },
            LogicalLocation::Cache => match self.get("XCU_CACHE") {
                Some(v) if !v.is_empty() => XPath::parse(&v),
                _ => self.home()?.join_str(".xcu/cache"),
            },
            LogicalLocation::Temp => match self.get("TEMP").or_else(|| self.get("TMP")) {
                Some(v) if !v.is_empty() => XPath::parse(&v),
                _ => XPath::parse("/tmp"),
            },
            LogicalLocation::Bin => XPath::parse("/usr/bin"),
            LogicalLocation::CurrentDirectory => XPath::parse(&self.cwd),
        }
    }

    fn which(&self, _program: &str) -> Option<XPath> {
        // The in-memory backend has no executables to discover.
        None
    }
}
