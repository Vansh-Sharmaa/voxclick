//! VoxClick client for Windows.
//!
//! The session, protocol, safety and privacy rules come from
//! `voxclick-client-core`. This crate adds the Windows backends:
//!
//! - capture: Windows.Graphics.Capture. Full screen (the default): one
//!   monitor item. Private mode (opt-in): one item per top-level window of
//!   the bound process (pid plus creation time), composited on black; no
//!   window, no frame ([`frame`], [`winlist`], `win::capture`).
//! - accessibility: UI Automation, one cache request on the target's own
//!   windows; password fields are never read ([`uia`], `win::ax`).
//! - input: UIA patterns (Invoke, Toggle, Select, Value, SetFocus) for
//!   element lines and posted window messages for raw lines in background
//!   mode, never moving the pointer ([`background`]); SendInput tagged with
//!   EVENT_TAG only in drive mode, refused while a modifier is held ([`keys`]).
//! - user monitor: low-level keyboard and mouse hooks; Esc twice stops
//!   everything, user input takes over ([`hooks`], `win::monitor`).
//!
//! Everything that decides something is OS-neutral and tested on any OS.
//! The `win` module only calls the Windows APIs and is compiled on Windows
//! (checked from a Mac with `make check-windows`).

pub mod background;
pub mod frame;
pub mod hooks;
pub mod keys;
pub mod uia;
pub mod winlist;

#[cfg(windows)]
pub mod win;

use voxclick_client_core::fakes;
use voxclick_client_core::protocol::Mode;
use voxclick_client_core::runner::{self, Args, FAKE_TARGET, RunHooks};
use voxclick_client_core::serve::{self, ServeOptions, StartRequest};
use voxclick_client_core::transport::WsTransport;

pub const CLIENT_NAME: &str = "voxclick-windows/0.2.0";

/// Shown before the first frame: what is shared, with whom, and how to stop.
pub fn disclosure(a: &Args) -> String {
    let what = match &a.private {
        Some(name) => format!("only the windows of {name} (Private mode)"),
        None => "your full screen (display 1)".into(),
    };
    format!(
        "VoxClick is sharing {what} with the brain at {} until this run ends. \
         Windows draws a yellow border around what is shared. Press Esc twice to stop everything. \
         Esc twice may not reach VoxClick while a window running as administrator has focus; \
         click another window first, or close this terminal to stop.",
        a.brain
    )
}

/// The binary: `--fake` runs the fake backends on any OS; otherwise the real
/// Windows backends (Windows only). `--serve` runs the engine a GUI drives.
pub fn main() -> i32 {
    let args: Vec<String> = std::env::args().skip(1).collect();
    let a = match runner::parse_args(&args) {
        Ok(a) => a,
        Err(e) => {
            eprintln!("{e}");
            return 2;
        }
    };
    if a.serve {
        return runner::exit_code(serve_engine(&a));
    }
    let print = |line: String| println!("{line}");
    let result = if a.fake {
        let backends = fakes::backends(a.private.as_ref().map(|_| FAKE_TARGET)).0;
        runner::run_with_output(CLIENT_NAME, &a, backends, RunHooks::fake(), print)
    } else {
        eprintln!("{}", disclosure(&a));
        real(&a, print)
    };
    runner::exit_code(result)
}

/// The engine: one session at a time, driven by a GUI over a loopback socket.
/// The mode, the Private target and the user's drive consent all come from the
/// GUI's `session.start`, so nothing here decides them.
fn serve_engine(a: &Args) -> Result<(), String> {
    let fake = a.fake;
    let host = move |start: &StartRequest| -> Result<(voxclick_client_core::backend::Backends, RunHooks), String> {
        if fake {
            return Ok((
                fakes::backends(start.private.as_ref().map(|_| FAKE_TARGET)).0,
                RunHooks::fake(),
            ));
        }
        real_session(start)
    };
    serve::serve(
        CLIENT_NAME,
        &ServeOptions::default(),
        Box::new(|url: &str| WsTransport::connect(url, std::time::Duration::from_secs(5))),
        Box::new(host),
    )
}

#[cfg(windows)]
fn real_session(start: &StartRequest) -> Result<(voxclick_client_core::backend::Backends, RunHooks), String> {
    win::init()?;
    let target = start.private.as_deref().map(win::find_target).transpose()?;
    let backends = win::backends(target, start.mode == Mode::Background)?;
    let monitor = win::monitor::Monitor::start()?;
    Ok((
        backends,
        RunHooks {
            // Unused without a Private target (full screen binds nothing).
            target: target.unwrap_or(FAKE_TARGET),
            // The session owns the monitor; the hooks come off when it ends.
            user_events: Box::new(move || monitor.drain()),
        },
    ))
}

#[cfg(not(windows))]
fn real_session(_: &StartRequest) -> Result<(voxclick_client_core::backend::Backends, RunHooks), String> {
    Err("the real Windows backends run on Windows only; use --fake --serve here".into())
}

#[cfg(windows)]
fn real(a: &Args, output: impl FnMut(String)) -> Result<(), String> {
    win::init()?;
    let target = a.private.as_deref().map(win::find_target).transpose()?;
    let backends = win::backends(target, a.mode == voxclick_client_core::protocol::Mode::Background)?;
    let monitor = win::monitor::Monitor::start()?;
    let hooks = RunHooks {
        // Unused without --private (full screen binds nothing).
        target: target.unwrap_or(FAKE_TARGET),
        // The session owns the monitor; the hooks come off when it ends.
        user_events: Box::new(move || monitor.drain()),
    };
    runner::run_with_output(CLIENT_NAME, a, backends, hooks, output)
}

#[cfg(not(windows))]
fn real(_: &Args, _: impl FnMut(String)) -> Result<(), String> {
    let _ = RunHooks {
        target: FAKE_TARGET,
        user_events: Box::new(Vec::new),
    };
    Err("the real Windows backends run on Windows only; use --fake here".into())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_disclosure_names_what_is_shared() {
        let full = runner::parse_args(&["--fake".to_string()]).unwrap();
        assert!(disclosure(&full).contains("full screen"));
        assert!(disclosure(&full).contains("Esc twice"));
        assert!(
            disclosure(&full).contains("running as administrator has focus"),
            "the hooks' known gap is said"
        );
        let private = runner::parse_args(&["--private".to_string(), "notepad".to_string()]).unwrap();
        assert!(disclosure(&private).contains("only the windows of notepad"));
    }

    #[test]
    fn real_backends_say_where_they_run() {
        #[cfg(not(windows))]
        assert!(
            real(&runner::parse_args(&[]).unwrap(), |_| {})
                .unwrap_err()
                .contains("Windows only")
        );
    }

    #[test]
    fn serve_is_a_flag_and_the_gui_owns_the_consent() {
        let engine = runner::parse_args(&["--serve".to_string()]).unwrap();
        assert!(engine.serve && !engine.fake);
        let fake = runner::parse_args(&["--serve".to_string(), "--fake".to_string()]).unwrap();
        assert!(fake.serve && fake.fake);
        // The one-shot client still refuses drive: consent is asked by the GUI
        // and sent in `session.start`, never inferred from the command line.
        let drive = ["--fake".to_string(), "--mode".to_string(), "drive".to_string()];
        assert!(runner::parse_args(&drive).is_err());
        // The name the GUI sees in `hello.ok`.
        assert_eq!(serve::hello_ok(CLIENT_NAME)["engine"], "voxclick-windows/0.2.0");
    }
}
