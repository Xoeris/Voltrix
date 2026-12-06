//! Provider factories (spec §12): the ONLY place where concrete platform
//! implementations are chosen. Everything downstream depends on traits.

use xcu_core::provider::ProviderSet;

use crate::env_host::HostEnv;
use crate::env_memory::MemoryEnv;
use crate::fs_host::HostFs;
use crate::fs_memory::MemoryFs;
use crate::misc::{FixedTerm, HostPerm, MemoryPerm};

/// Real host backends (Windows/Linux/macOS/BSD via std).
pub fn host_provider_set() -> ProviderSet {
    ProviderSet::new(
        Box::new(HostFs::new()),
        Box::new(HostEnv::new()),
        Box::new(FixedTerm::host()),
        Box::new(HostPerm),
    )
}

/// Fully in-memory backends — used by unit/compatibility tests.
pub fn memory_provider_set() -> ProviderSet {
    ProviderSet::new(
        Box::new(MemoryFs::new()),
        Box::new(MemoryEnv::new()),
        Box::new(FixedTerm::memory()),
        Box::new(MemoryPerm),
    )
}
