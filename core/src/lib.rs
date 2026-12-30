uniffi::setup_scaffolding!();

pub mod agent;
mod analytics;
mod apply;
mod archive;
mod attachments;
mod canvas;
pub mod cli;
mod clock;
pub mod connector;
mod db;
mod discard;
mod error;
mod external_import;
mod feed;
pub mod ffi;
mod git;
mod handoff;
mod home;
pub mod location;
mod model;
mod new_project;
mod project_settings;
mod prototype;
pub mod provider;
mod restore;
mod search;
mod store;
mod transfer;
pub mod update;

pub use analytics::{
    Analytics, AnalyticsMaker, AnalyticsModule, AnalyticsPeriod, AnalyticsProgressPart, AnalyticsSlice,
};
pub use archive::{ArchivedItem, ArchivedKind, ArchivedRef};
pub use attachments::Attachment;
pub use error::CoreError;
pub use git::{CommitDetails, GitCommit};
pub use home::{Home, HomeKind, HomeProject, HomeReason, HomeRecent, HomeToday, HomeWorking};
pub use model::{
    AgentSession, Cycle, ItemLink, Lane, LinkKind, Module, NewProject, OutsideLink, Pin, PinKind, Priority, Project,
    SwimlaneMove, TaskChange, TaskItem, TaskKind, TaskLabel, TaskStatus, ThemeMode,
};
pub use project_settings::{ProjectAgent, RemovedModule};
pub use prototype::{NewFile, Prototype, PrototypeComment, PrototypeFile, PrototypeVersion, VersionChange};
pub use search::SearchResults;
pub use store::ProjectStore;
pub use transfer::{ImportMode, ImportSummary};

/// The `tavlane` command, for the app's executable when it starts under that name.
#[uniffi::export]
pub fn run_command_line(arguments: Vec<String>) -> i32 {
    cli::run(arguments)
}
