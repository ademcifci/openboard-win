//! `openboard`: read and change OpenBoard work items from a shell or an agent. Run `openboard help`.
//! The core's command, with our plugins registered first.

use std::process::ExitCode;

fn main() -> ExitCode {
    openboard_sync::register();
    let status = ob_core::cli::run(std::env::args().skip(1).collect());
    ExitCode::from(u8::try_from(status).unwrap_or(1))
}
