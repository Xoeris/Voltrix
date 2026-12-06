//! xcu-providers — concrete platform backends behind the traits in
//! `xcu-core::provider` (spec §12). Platform branching lives ONLY here: the
//! factory functions are the single place where implementations are chosen.

mod env_host;
mod env_memory;
mod factory;
mod fs_host;
mod fs_mem_tree;
mod fs_memory;
mod misc;

pub use env_host::HostEnv;
pub use env_memory::MemoryEnv;
pub use factory::{host_provider_set, memory_provider_set};
pub use fs_host::HostFs;
pub use fs_memory::MemoryFs;
pub use misc::{FixedTerm, HostPerm, HostTerm, MemoryPerm};
