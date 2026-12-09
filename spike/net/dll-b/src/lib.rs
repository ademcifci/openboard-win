use iroh::{Endpoint, endpoint::presets};
use std::{ffi::c_char, sync::Mutex, thread::JoinHandle};

static STATE: Mutex<Option<(tokio::sync::oneshot::Sender<()>, JoinHandle<()>)>> = Mutex::new(None);

#[unsafe(no_mangle)]
pub extern "C" fn sb_core() -> i32 { openboard_core::run_command_line(vec!["openboard".into(), "--help".into()]) }

/// Starts an owned thread with its own tokio runtime and an Endpoint. Writes the 64-char id (+NUL) to out. 0 = ok.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn sb_start(out: *mut c_char) -> i32 {
    let mut st = STATE.lock().unwrap();
    if st.is_some() { return 1; }
    let (stop_tx, stop_rx) = tokio::sync::oneshot::channel();
    let (id_tx, id_rx) = std::sync::mpsc::channel::<Result<String, String>>();
    let h = std::thread::spawn(move || {
        let rt = tokio::runtime::Builder::new_multi_thread().worker_threads(2).enable_all().build().unwrap();
        rt.block_on(async {
            match Endpoint::bind(presets::N0).await {
                Ok(ep) => {
                    let _ = id_tx.send(Ok(ep.id().to_string()));
                    let _ = stop_rx.await;
                    ep.close().await; // graceful: flushes close frames
                }
                Err(e) => { let _ = id_tx.send(Err(e.to_string())); }
            }
        });
        rt.shutdown_timeout(std::time::Duration::from_secs(3)); // never hang on stray tasks
    });
    match id_rx.recv_timeout(std::time::Duration::from_secs(20)) {
        Ok(Ok(id)) => {
            unsafe { std::ptr::copy_nonoverlapping(id.as_ptr(), out as *mut u8, id.len()); *out.add(id.len()) = 0; }
            *st = Some((stop_tx, h));
            0
        }
        _ => 2,
    }
}

#[unsafe(no_mangle)]
pub extern "C" fn sb_stop() -> i32 {
    match STATE.lock().unwrap().take() {
        Some((tx, h)) => { let _ = tx.send(()); h.join().map(|_| 0).unwrap_or(3) }
        None => 1,
    }
}
