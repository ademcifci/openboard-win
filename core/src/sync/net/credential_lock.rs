//! Serialize Windows Credential Manager calls across OpenBoard processes for the same user.

use std::os::windows::io::{AsRawHandle, FromRawHandle, OwnedHandle};
use std::sync::OnceLock;

use windows_sys::Win32::Foundation::{LocalFree, WAIT_ABANDONED, WAIT_FAILED, WAIT_OBJECT_0, WAIT_TIMEOUT};
use windows_sys::Win32::Security::Authorization::{
    ConvertSidToStringSidW, ConvertStringSecurityDescriptorToSecurityDescriptorW, SDDL_REVISION_1,
};
use windows_sys::Win32::Security::{GetTokenInformation, SECURITY_ATTRIBUTES, TOKEN_QUERY, TOKEN_USER, TokenUser};
use windows_sys::Win32::System::Threading::{
    CreateMutexW, GetCurrentProcess, OpenProcessToken, ReleaseMutex, WaitForSingleObject,
};

use crate::CoreError;

fn failure(action: &str) -> CoreError {
    CoreError::Storage { message: format!("{action}: {}", std::io::Error::last_os_error()) }
}

struct MutexConfig {
    name: Vec<u16>,
    descriptor: Vec<u16>,
}

fn mutex_config() -> Result<MutexConfig, CoreError> {
    // SAFETY: Windows returns owned token and SID handles; buffers are sized by the API and
    // kept alive until their contents have been copied. Every acquired handle is released.
    unsafe {
        let mut raw = std::ptr::null_mut();
        if OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &mut raw) == 0 {
            return Err(failure("Could not identify the Windows user"));
        }
        let token = OwnedHandle::from_raw_handle(raw);
        let mut length = 0;
        GetTokenInformation(token.as_raw_handle(), TokenUser, std::ptr::null_mut(), 0, &mut length);
        if length == 0 {
            return Err(failure("Could not read the Windows user identity"));
        }
        let mut buffer = vec![0usize; (length as usize).div_ceil(std::mem::size_of::<usize>())];
        if GetTokenInformation(token.as_raw_handle(), TokenUser, buffer.as_mut_ptr().cast(), length, &mut length) == 0 {
            return Err(failure("Could not read the Windows user identity"));
        }
        let info = &*buffer.as_ptr().cast::<TOKEN_USER>();
        let mut sid = std::ptr::null_mut();
        if ConvertSidToStringSidW(info.User.Sid, &mut sid) == 0 {
            return Err(failure("Could not identify the Windows user"));
        }
        let mut size = 0;
        while *sid.add(size) != 0 {
            size += 1;
        }
        let text = String::from_utf16_lossy(std::slice::from_raw_parts(sid, size));
        LocalFree(sid.cast());
        Ok(MutexConfig {
            name: format!("Global\\OpenBoard-CredentialStore-{text}").encode_utf16().chain(Some(0)).collect(),
            // The same user and SYSTEM may use the mutex; a medium integrity label lets
            // standard and elevated processes cooperate even when the elevated one starts first.
            descriptor: format!("D:P(A;;GA;;;SY)(A;;GA;;;{text})S:(ML;;NW;;;ME)")
                .encode_utf16()
                .chain(Some(0))
                .collect(),
        })
    }
}

pub(super) struct CredentialGuard(OwnedHandle, std::marker::PhantomData<std::rc::Rc<()>>);

impl Drop for CredentialGuard {
    fn drop(&mut self) {
        // SAFETY: this guard owns the mutex and is dropped on the thread that acquired it.
        unsafe { ReleaseMutex(self.0.as_raw_handle()) };
    }
}

pub(super) fn lock() -> Result<CredentialGuard, CoreError> {
    static CONFIG: OnceLock<Result<MutexConfig, String>> = OnceLock::new();
    let config = CONFIG
        .get_or_init(|| mutex_config().map_err(|error| error.to_string()))
        .as_ref()
        .map_err(|message| CoreError::Storage { message: message.clone() })?;
    // SAFETY: the strings are null-terminated; Windows allocates the security descriptor,
    // which is freed after CreateMutexW. The returned handle is owned here, and the guard
    // is only constructed after Windows reports that this thread owns the mutex.
    unsafe {
        let mut descriptor = std::ptr::null_mut();
        if ConvertStringSecurityDescriptorToSecurityDescriptorW(
            config.descriptor.as_ptr(),
            SDDL_REVISION_1,
            &mut descriptor,
            std::ptr::null_mut(),
        ) == 0
        {
            return Err(failure("Could not configure the Windows credential lock"));
        }
        let attributes = SECURITY_ATTRIBUTES {
            nLength: std::mem::size_of::<SECURITY_ATTRIBUTES>() as u32,
            lpSecurityDescriptor: descriptor,
            bInheritHandle: 0,
        };
        let raw = CreateMutexW(&attributes, 0, config.name.as_ptr());
        let error = if raw.is_null() { Some(failure("Could not open the Windows credential lock")) } else { None };
        LocalFree(descriptor.cast());
        if let Some(error) = error {
            return Err(error);
        }
        let handle = OwnedHandle::from_raw_handle(raw);
        match WaitForSingleObject(handle.as_raw_handle(), 30_000) {
            WAIT_OBJECT_0 | WAIT_ABANDONED => Ok(CredentialGuard(handle, std::marker::PhantomData)),
            WAIT_TIMEOUT => {
                Err(CoreError::Storage { message: "The Windows credential store is busy. Try again.".into() })
            }
            WAIT_FAILED => Err(failure("Could not acquire the Windows credential lock")),
            _ => Err(CoreError::Storage { message: "Could not acquire the Windows credential lock.".into() }),
        }
    }
}
