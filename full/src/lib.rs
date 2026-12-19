//! The DLL the Windows app loads. It holds the core's C functions and our plugins' (`openboard_sync::ffi`).
//!
//! A `#[no_mangle]` function in a dependency reaches the DLL only when this crate refers to that dependency, so both
//! are named here. `windows/build.ps1` checks the export table after the build.

pub use ob_core as _core;
pub use openboard_sync as _sync;

/// Registers the plugins when the DLL loads, before the app opens any store. The hooks only fill in a table, which is
/// safe under the loader lock.
#[cfg(windows)]
#[unsafe(no_mangle)]
pub extern "system" fn DllMain(_module: *mut core::ffi::c_void, reason: u32, _reserved: *mut core::ffi::c_void) -> i32 {
    const DLL_PROCESS_ATTACH: u32 = 1;
    if reason == DLL_PROCESS_ATTACH {
        openboard_sync::register();
    }
    1
}
