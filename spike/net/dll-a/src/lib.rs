#[unsafe(no_mangle)]
pub extern "C" fn sa_run() -> i32 { openboard_core::run_command_line(vec!["openboard".into(), "--help".into()]) }
