uniffi::setup_scaffolding!();

pub mod agent;
mod apply;
pub mod cli;
mod clock;
pub mod connector;
mod db;
mod error;
mod feed;
mod ffi;
mod git;
mod model;
pub mod paths;
pub mod previous;
mod restore;
mod search;
mod store;
mod sync;
mod transfer;

pub use error::CoreError;
pub use git::{CommitDetails, GitCommit};
pub use model::{
    AgentSession, Cycle, ItemLink, Lane, LinkDirection, LinkKind, LinkView, Module, NewProject, OutsideLink, Pin,
    PinKind, Priority, Project, TaskChange, TaskItem, TaskKind, TaskLabel, TaskStatus, ThemeMode,
};
pub use search::SearchResults;
pub use store::ProjectStore;
#[cfg(feature = "sync-http-client")]
pub use sync::client as sync_client;
#[cfg(feature = "sync-http")]
pub use sync::http as sync_http;
#[cfg(feature = "sync-net")]
pub use sync::net::{Options as SyncOptions, SyncService};
pub use transfer::{ImportMode, ImportSummary};

/// The `openboard` command, for the app's executable when it starts under that name.
#[uniffi::export]
pub fn run_command_line(arguments: Vec<String>) -> i32 {
    cli::run(arguments)
}

/// Default SQLite store path on this platform (same file the GUI app uses).
#[uniffi::export]
pub fn default_store_path() -> String {
    paths::default_store_path().to_string_lossy().into_owned()
}
