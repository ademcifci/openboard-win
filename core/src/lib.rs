#[cfg(feature = "uniffi")]
uniffi::setup_scaffolding!();

pub mod agent;
// openboard-win: dead code in the browser build
// Only the connectors and `openboard apply` take changes in; the browser build keeps the module for the store.
#[cfg_attr(all(target_family = "wasm", target_os = "unknown"), allow(dead_code))]
mod apply;
mod attachments;
// openboard-win: the browser build has no command line
#[cfg(not(all(target_family = "wasm", target_os = "unknown")))]
pub mod cli;
mod clock;
// openboard-win: the browser build has no connectors
#[cfg(not(all(target_family = "wasm", target_os = "unknown")))]
pub mod connector;
mod db;
mod discard;
mod error;
mod external_import;
mod feed;
// openboard-win: our C ABI replaces upstream's `pub mod ffi;` (see ffi_windows.rs)
mod ffi_windows;
mod git;
// openboard-win: extension points for our sync (docs/SYNC-PLUGIN-PLAN.md)
pub mod hooks;
// openboard-win: what plugins/sync needs from this crate
mod model;
pub mod plugin_api;
// openboard-win: our modules: platform paths, data from the previous app name
pub mod paths;
pub mod previous;
mod restore;
// openboard-win: restore refused from a stale History view
mod restore_checked;
mod search;
mod store;
mod transfer;

pub use attachments::AttachmentCopies;
pub use error::CoreError;
pub use git::{CommitDetails, GitCommit};
// openboard-win: also export LinkDirection and LinkView
pub use model::{
    AgentSession, Attachment, Cycle, ItemLink, Lane, LinkDirection, LinkKind, LinkView, Module, NewProject,
    OutsideLink, Pin, PinKind, Priority, Project, SwimlaneMove, TaskChange, TaskItem, TaskKind, TaskLabel, TaskStatus,
    ThemeMode, TimeEntry,
};
pub use search::SearchResults;
pub use store::ProjectStore;
pub use transfer::{BundleSummary, ImportMode, ImportSummary};

// openboard-win: the browser build has no command line
/// The `openboard` command, for the app's executable when it starts under that name.
#[cfg(not(all(target_family = "wasm", target_os = "unknown")))]
#[cfg_attr(feature = "uniffi", uniffi::export)]
pub fn run_command_line(arguments: Vec<String>) -> i32 {
    cli::run(arguments)
}

// openboard-win: path comes from our paths.rs
/// Default SQLite store path on this platform (same file the GUI app uses).
#[uniffi::export]
pub fn default_store_path() -> String {
    paths::default_store_path().to_string_lossy().into_owned()
}
