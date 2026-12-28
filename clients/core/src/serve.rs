//! The engine a GUI drives: one brain session, served over a loopback socket.
//!
//! The headless CLI ([`crate::runner`]) connects, sends one request and exits.
//! A GUI needs a session that stays up: several requests, live state, prompts
//! for the user, voice in and out. This module is that server. It owns the
//! brain session and every safety-critical decision; the GUI is presentation
//! only and cannot post input, answer a confirmation or lift a stop by itself.
//!
//! Wire: newline-delimited UTF-8 JSON objects, one per line, both ways. The
//! engine listens on 127.0.0.1 with an ephemeral port and writes
//! `%LOCALAPPDATA%\VoxClick\engine.json` (or `%TEMP%`) with the port, a token
//! and its pid, which it deletes on exit. The GUI's first line must be
//! `{"type":"hello","token":"…"}`; anything else closes the connection.
//!
//! Brain payloads are forwarded verbatim under `data`: the engine never
//! reshapes a field the brain sent, so `session` and `brain` identifiers inside
//! them survive. What the GUI sends for the brain (tasks, memory, routines,
//! drawing) goes out unchanged too.

use std::cell::Cell;
use std::collections::hash_map::RandomState;
use std::hash::{BuildHasher, Hasher};
use std::io::{BufRead, BufReader, Write};
use std::net::{Shutdown, TcpListener, TcpStream};
use std::path::{Path, PathBuf};
use std::rc::Rc;
use std::sync::mpsc::{Receiver, RecvTimeoutError, Sender, channel};
use std::thread;
use std::time::{Duration, Instant};

use serde_json::{Map, Value, json};

use crate::backend::Backends;
use crate::base64;
use crate::media::{self, MediaKind};
use crate::privacy::TargetBinding;
use crate::protocol::{Mode, Point, ev};
use crate::runner::{self, RunHooks};
use crate::safety::{ConfirmPolicy, Decision};
use crate::session::{Client, ClientConfig, Pumped};
use crate::transport::Transport;

/// The GUI protocol version this engine speaks.
pub const PROTOCOL: u32 = 1;

/// What the engine really implements, as told to the GUI in `hello.ok`.
/// `ax.query` and `ax.elements` are the session's own; `voice.in` is PCM to
/// the brain, `voice.out` is the agent's voice back, `draw` is the ink the
/// brain sends and the drawing feedback the GUI returns (the engine relays
/// both; the overlay is the GUI's), `live` is the live session's state,
/// transcripts and activity.
pub const ENGINE_CAPABILITIES: [&str; 6] = ["ax.query", "ax.elements", "voice.in", "voice.out", "draw", "live"];

/// Capabilities announced to the *brain* beyond the two every client has.
/// Each is in the protocol's own list; a one-shot CLI run announces none.
const EXTRA_CAPABILITIES: [&str; 3] = ["live", "voice.out", "draw"];

/// How long the engine waits for the GUI's hello before closing the socket.
const HELLO_TIMEOUT: Duration = Duration::from_secs(10);
/// How long one turn waits for a GUI line before pumping the brain anyway.
const POLL: Duration = Duration::from_millis(50);
/// How long one turn waits for a brain message. Short, so a GUI command is
/// never more than one turn behind.
const PUMP: Duration = Duration::from_millis(50);
/// The frame cadence while a session is up, as in the CLI's `wait_for_task`.
const FRAME_EVERY: Duration = Duration::from_secs(1);

/// What a session needs from the host: its backends and its user-input
/// monitor. Built per session, because the mode and the Private target come
/// from `session.start`.
pub struct StartRequest {
    pub brain: String,
    pub mode: Mode,
    pub private: Option<String>,
    pub drive_consent: bool,
    /// smart, every or never; absent: the brain's configured default.
    pub approval_mode: Option<String>,
    /// Reply and command language (ISO 639-1); absent: the brain's config.
    pub language: Option<String>,
}

/// The one live session, and what the engine must remember about it.
struct Live<T: Transport> {
    client: Client<T>,
    private: Option<String>,
    target: TargetBinding,
}

pub struct Engine<T: Transport> {
    name: String,
    connect: Box<dyn FnMut(&str) -> Result<T, String>>,
    host: Box<dyn FnMut(&StartRequest) -> Result<(Backends, RunHooks), String>>,
    sink: Box<dyn FnMut(&str)>,
    live: Option<Live<T>>,
    /// `confirm.request` ids the GUI has not answered yet. Nothing is sent to
    /// the brain for a confirmation that is not in here.
    pending: Vec<String>,
    /// The routines the GUI last set; echoed in `session.created`.
    routines: Vec<Value>,
    /// The next voice chunk's sequence number while `audio.start` is on.
    audio_seq: Option<u32>,
    last_frame: Instant,
    shutdown: bool,
}

impl<T: Transport> Engine<T> {
    pub fn new(
        name: &str,
        connect: Box<dyn FnMut(&str) -> Result<T, String>>,
        host: Box<dyn FnMut(&StartRequest) -> Result<(Backends, RunHooks), String>>,
        sink: Box<dyn FnMut(&str)>,
    ) -> Self {
        Engine {
            name: name.to_string(),
            connect,
            host,
            sink,
            live: None,
            pending: Vec::new(),
            routines: Vec::new(),
            audio_seq: None,
            last_frame: Instant::now(),
            shutdown: false,
        }
    }

    /// Where events go (one JSON object per line, newline included by the sink).
    pub fn set_sink(&mut self, sink: Box<dyn FnMut(&str)>) {
        self.sink = sink;
    }

    /// The GUI asked the engine to exit.
    pub fn shutdown(&self) -> bool {
        self.shutdown
    }

    /// Forget everything about the connection that just ended. A session is
    /// already torn down by then; this only clears what the GUI left behind.
    pub fn reset(&mut self) {
        self.pending.clear();
        self.audio_seq = None;
        self.shutdown = false;
    }

    fn emit(&mut self, event: Value) {
        let line = serde_json::to_string(&event).unwrap_or_else(|_| "{}".to_string());
        (self.sink)(&line);
    }

    fn error(&mut self, code: &str, message: &str) {
        self.emit(json!({"type": "error", "code": code, "message": message}));
    }

    fn log(&mut self, level: &str, message: &str) {
        self.emit(json!({"type": "log", "level": level, "message": message}));
    }

    fn buddy(&mut self, state: &str, detail: &str) {
        self.emit(json!({"type": "buddy", "state": state, "detail": detail}));
    }

    /// A fatal error: say what happened, end the session, let go of everything
    /// the agent holds, and stay up for the next `session.start`.
    fn fatal(&mut self, code: &str, message: &str, reason: &str) {
        self.error(code, message);
        self.stop(reason);
    }

    /// End the session. Input is released before the GUI is told, so a `stopped`
    /// never arrives while the agent still holds a key or a button.
    fn stop(&mut self, reason: &str) {
        if let Some(mut live) = self.live.take() {
            live.client.release_input();
        }
        self.pending.clear();
        self.audio_seq = None;
        self.emit(json!({"type": "stopped", "reason": reason}));
    }

    /// One command line from the GUI. Never panics on bad input: the socket
    /// stays up and the GUI is told what was wrong.
    pub fn command(&mut self, line: &str) {
        let msg: Value = match serde_json::from_str(line) {
            Ok(v @ Value::Object(_)) => v,
            Ok(_) => return self.error("bad_request", "a command is a JSON object"),
            Err(e) => return self.error("bad_request", &format!("bad JSON: {e}")),
        };
        let kind = msg.get("type").and_then(Value::as_str).unwrap_or_default().to_string();
        match kind.as_str() {
            // The handshake already happened before any command is read.
            "hello" => {}
            "session.start" => self.start(&msg),
            "session.stop" => self.stop("shutdown"),
            "input.text" => self.input_text(&msg),
            "audio.start" => self.audio_seq = Some(0),
            "audio.chunk" => self.audio_chunk(&msg),
            "audio.end" => self.audio_end(),
            "confirm.reply" => self.confirm_reply(&msg),
            "approval.set" => self.approval_mode(&msg),
            "live.start" | "live.stop" => self.live_command(&kind, &msg),
            "state" => self.state(&msg),
            "task.activate" | "task.dismiss" | "task.finish" | "task.cancel" => self.task(&kind, &msg),
            "draw.event" | "memory.set" | "routines.set" | "readahead.prime" | "webcam.frame"
            | "explain3d.show" | "explain3d.control" => self.passthrough(&kind, &msg),
            "answer.insert" => self.answer_insert(&msg),
            "shutdown" => {
                self.stop("shutdown");
                self.shutdown = true;
            }
            other => self.error("bad_command", &format!("unknown command {other}")),
        }
    }

    /// Run `f` on the live session's client. Without a session the GUI is told
    /// so; a send that fails is fatal, because the brain link is gone.
    fn with_client(&mut self, what: &str, f: impl FnOnce(&mut Client<T>) -> Result<(), String>) {
        let Some(mut live) = self.live.take() else {
            return self.error("no_session", &format!("{what} needs a running session"));
        };
        let outcome = f(&mut live.client);
        self.live = Some(live);
        if let Err(e) = outcome {
            self.fatal("send", &format!("{what}: {e}"), "brain");
        }
    }

    fn start(&mut self, msg: &Value) {
        // One session at a time. A second start is refused, never queued: two
        // sessions would mean two agents on one desktop.
        if self.live.is_some() {
            return self.error("session_live", "a session is already running; stop it first");
        }
        let fail = |e: &mut Self, code: &str, message: &str| {
            e.error(code, message);
            // Every session.start ends in session.created or stopped, so the
            // GUI never waits for an answer that will not come.
            e.emit(json!({"type": "stopped", "reason": "error"}));
        };
        let Some(brain) = msg.get("brain").and_then(Value::as_str) else {
            return fail(self, "bad_request", "session.start needs a brain URL");
        };
        let brain = brain.to_string();
        let mode = match msg.get("mode").and_then(Value::as_str).and_then(Mode::parse) {
            Some(m) => m,
            None => return fail(self, "bad_request", "mode is dry-run, background, guide or drive"),
        };
        let private = msg.get("private").and_then(Value::as_str).map(str::to_string);
        let drive_consent = msg.get("drive_consent").and_then(Value::as_bool).unwrap_or(false);
        let approval_mode = msg.get("approval_mode").and_then(Value::as_str).map(str::to_string);
        if let Some(mode) = approval_mode.as_deref()
            && !matches!(mode, "smart" | "every" | "never")
        {
            return fail(self, "bad_request", "approval_mode is smart, every or never");
        }
        let language = msg.get("language").and_then(Value::as_str).map(str::to_string);
        // The GUI reports the user's consent; it cannot grant it by sending a
        // different session.start later. Drive without it never opens a session.
        if mode == Mode::Drive && !drive_consent {
            return fail(self, "drive_needs_consent", "drive mode needs the user's explicit consent");
        }
        let request = StartRequest {
            brain: brain.clone(),
            mode,
            private: private.clone(),
            drive_consent,
            approval_mode: approval_mode.clone(),
            language: language.clone(),
        };
        let (backends, hooks) = match (self.host)(&request) {
            Ok(v) => v,
            Err(e) => return fail(self, "backends", &e),
        };
        let target = hooks.target;
        let mut cfg = ClientConfig::new(&self.name);
        cfg.drive_consent = drive_consent;
        cfg.approval_mode = approval_mode;
        cfg.language = language;
        // The GUI answers confirmations; the engine never does it for the user.
        cfg.confirm = ConfirmPolicy::Defer;
        cfg.extra_capabilities = EXTRA_CAPABILITIES.iter().map(|c| c.to_string()).collect();
        if let Err(e) = runner::configure(&mut cfg, mode, private.as_deref(), &backends, target) {
            return fail(self, "scope", &e);
        }
        let transport = match (self.connect)(&brain) {
            Ok(t) => t,
            Err(e) => return fail(self, "connect", &e),
        };
        let mut client = Client::new(cfg, transport, backends);
        client.set_user_monitor(hooks.user_events);
        // The brain has already been started by the GUI, but its first session
        // can still wait behind a slow host import or disk; do not turn that
        // startup cost into "no session.created from the brain".
        let (created, data) = match client.start_raw(Duration::from_secs(15)) {
            Ok(v) => v,
            Err(e) => {
                client.release_input();
                return fail(self, "session", &e);
            }
        };
        self.live = Some(Live {
            client,
            private: private.clone(),
            target,
        });
        self.last_frame = Instant::now();
        // What the brain said about itself, as it said it.
        let field = |k: &str| data.get(k).cloned().unwrap_or(Value::Null);
        self.emit(json!({
            "type": "session.created",
            "session": created.session,
            "brain": created.brain,
            "provider": field("provider"),
            "decider": field("decider"),
            "voice_local": data.get("voice_local").cloned().unwrap_or(json!(false)),
            "routines": self.routines.clone(),
        }));
        self.emit(json!({
            "type": "disclosure",
            "scope": if private.is_some() { "private" } else { "full-screen" },
            "target": private.clone().unwrap_or_default(),
            "recipients": [brain],
        }));
        self.buddy("idle", &format!("session {}", created.session));
        // The first frame goes out at once: the brain plans from it.
        if let Some(mut live) = self.live.take() {
            let captured = live.client.capture_once();
            self.live = Some(live);
            if let Err(e) = captured {
                self.error("capture", &e);
            }
        }
    }

    fn input_text(&mut self, msg: &Value) {
        let Some(text) = msg.get("text").and_then(Value::as_str) else {
            return self.error("bad_request", "input.text needs text");
        };
        if text.trim().is_empty() {
            return self.error("bad_request", "input.text needs a non-empty request");
        }
        let text = text.to_string();
        let region = match msg.get("region") {
            None | Some(Value::Null) => None,
            Some(v) => match serde_json::from_value::<[f64; 4]>(v.clone()) {
                Ok(r) if r[0] >= 0.0 && r[1] >= 0.0 && r[2] > 0.0 && r[3] > 0.0 => Some(r),
                _ => return self.error("bad_request", "region must be [x, y, w, h]"),
            },
        };
        let reference_image = match msg.get("reference_image") {
            None | Some(Value::Null) => None,
            Some(Value::String(s)) => Some(s.clone()),
            Some(_) => return self.error("bad_request", "reference_image must be a base64 string"),
        };
        // Take a fresh frame before handing the request over: a question about
        // "right now" must see the screen as it is when the user asks, not a
        // frame up to one cadence interval old. The frame goes first, so the
        // brain's newest frame is the one captured for this request.
        if let Some(mut live) = self.live.take() {
            self.last_frame = Instant::now();
            let captured = live.client.capture_once();
            self.live = Some(live);
            if let Err(e) = captured {
                self.error("capture", &e);
            }
        }
        self.with_client("input.text", |c| {
            c.send_text_with_context(&text, region, reference_image.as_deref())
        });
    }

    fn audio_chunk(&mut self, msg: &Value) {
        let pcm = match msg.get("pcm").and_then(Value::as_str) {
            Some(p) => match base64::decode(p) {
                Ok(b) => b,
                Err(e) => return self.error("bad_audio", &e),
            },
            None => return self.error("bad_request", "audio.chunk needs pcm"),
        };
        // Chunks are counted on their own, whatever happened before: the
        // brain's voice lane never shares a counter with screen frames.
        let seq = self.audio_seq.unwrap_or(0);
        self.audio_seq = Some(seq.wrapping_add(1));
        self.with_client("audio.chunk", |c| c.send_audio(&pcm, seq));
    }

    fn audio_end(&mut self) {
        self.audio_seq = None;
        self.with_client("audio.end", |c| c.send_event(ev::INPUT_AUDIO_END, &json!({})));
    }

    fn confirm_reply(&mut self, msg: &Value) {
        let Some(id) = msg.get("id").and_then(Value::as_str) else {
            return self.error("bad_request", "confirm.reply needs an id");
        };
        // Only a confirmation the brain actually asked for, and only once: a
        // reply the engine cannot match is refused rather than sent.
        let Some(at) = self.pending.iter().position(|p| p == id) else {
            return self.error("unknown_confirm", &format!("no confirm.request with id {id}"));
        };
        self.pending.remove(at);
        // Anything but an explicit true is a denial.
        let accept = msg.get("accept").and_then(Value::as_bool).unwrap_or(false);
        let always_allow = msg.get("always_allow").and_then(Value::as_bool);
        let id = id.to_string();
        self.with_client("confirm.reply", |c| c.reply_confirm_with_scope(&id, accept, always_allow));
    }

    fn approval_mode(&mut self, msg: &Value) {
        let Some(mode) = msg.get("approval_mode").and_then(Value::as_str) else {
            return self.error("bad_request", "approval.set needs approval_mode");
        };
        if !matches!(mode, "smart" | "every" | "never") {
            return self.error("bad_request", "approval_mode is smart, every or never");
        }
        let mode = mode.to_string();
        self.with_client("approval.set", |c| {
            c.send_event(ev::APPROVAL_SET, &json!({"approval_mode": mode}))
        });
    }

    fn live_command(&mut self, kind: &str, msg: &Value) {
        if kind == "live.stop" {
            return self.with_client("live.stop", |c| c.send_event(ev::LIVE_STOP, &json!({})));
        }
        // The brain's live.start takes only these two fields.
        let mut data = Map::new();
        for key in ["provider", "speak"] {
            if let Some(v) = msg.get(key) {
                data.insert(key.to_string(), v.clone());
            }
        }
        self.with_client("live.start", |c| c.send_event(ev::LIVE_START, &Value::Object(data)));
    }

    fn state(&mut self, msg: &Value) {
        // The GUI sends `pointer` as [x, y]; an object with x and y is taken
        // too, since that is how it goes to the brain.
        let point = |p: &Value| -> Option<Point> {
            let number = |v: Option<&Value>| v?.as_f64();
            match p {
                Value::Array(a) => Some(Point {
                    x: number(a.first())?,
                    y: number(a.get(1))?,
                }),
                _ => Some(Point {
                    x: number(p.get("x"))?,
                    y: number(p.get("y"))?,
                }),
            }
        };
        let Some(pointer) = msg.get("pointer").and_then(point) else {
            return self.error("bad_request", "state needs a pointer [x, y]");
        };
        let ax_focus = msg.get("ax_focus").filter(|v| !v.is_null()).cloned();
        // The engine knows what the agent holds; the GUI cannot. Its `held` is
        // therefore ignored, as is its `drive_consent`: consent is the
        // session's, granted once at session.start.
        let frontmost = match (self.live.as_ref(), msg.get("frontmost_app").and_then(Value::as_str)) {
            (Some(live), Some(front)) if live.private.as_deref() == Some(front) => Some(live.target),
            _ => None,
        };
        let window_title = msg.get("frontmost_window_title").and_then(Value::as_str);
        self.with_client("state", |c| {
            let held = c.held();
            c.send_state_window(held, pointer, frontmost, ax_focus, window_title)
        });
    }

    fn task(&mut self, kind: &str, msg: &Value) {
        let Some(task_id) = msg.get("task_id").cloned() else {
            return self.error("bad_request", &format!("{kind} needs a task_id"));
        };
        let event = match kind {
            "task.activate" => ev::TASK_ACTIVATE,
            "task.dismiss" => ev::TASK_DISMISS,
            "task.cancel" => ev::TASK_CANCEL,
            _ => ev::TASK_FINISH,
        };
        self.with_client(kind, |c| c.send_event(event, &json!({"task_id": task_id})));
    }

    /// GUI-owned events whose payload goes to the brain as it came.
    fn passthrough(&mut self, kind: &str, msg: &Value) {
        let Some(data) = msg.get("data").cloned() else {
            return self.error("bad_request", &format!("{kind} needs data"));
        };
        let event = match kind {
            "draw.event" => ev::DRAW_EVENT,
            "memory.set" => ev::MEMORY_SET,
            "routines.set" => ev::ROUTINES_SET,
            "readahead.prime" => ev::READAHEAD_PRIME,
            "webcam.frame" => ev::WEBCAM_FRAME,
            "explain3d.control" => ev::EXPLAIN3D_CONTROL,
            _ => ev::EXPLAIN3D_SHOW,
        };
        if event == ev::ROUTINES_SET
            && let Some(list) = data.get("routines").and_then(Value::as_array)
        {
            self.routines = list.clone();
        }
        self.with_client(kind, |c| c.send_event(event, &data));
    }

    fn answer_insert(&mut self, msg: &Value) {
        let Some(text) = msg.get("text").and_then(Value::as_str) else {
            return self.error("bad_request", "answer.insert needs text");
        };
        let text = text.to_string();
        self.with_client("answer.insert", |c| c.send_event(ev::ANSWER_INSERT, &json!({"text": text})));
    }

    /// One turn of the session loop: the user first, then the brain, then the
    /// frame cadence. Everything safety-critical happens here or in the
    /// session it drives, never in the GUI.
    pub fn tick(&mut self) {
        let Some(mut live) = self.live.take() else {
            return;
        };
        match live.client.poll_user() {
            Ok(Decision::KillAll) => {
                // Esc twice: everything stops, in every mode. The session has
                // already let go and NACKed what was in flight.
                self.live = Some(live);
                self.stop("esc-twice");
                return;
            }
            Ok(Decision::Interrupt) => {
                // A takeover: the agent let go and the brain was told. The
                // session goes on, so the brain can plan around the user.
                self.emit(json!({"type": "stopped", "reason": "takeover"}));
            }
            Ok(Decision::Ignore) => {}
            Err(e) => {
                self.live = Some(live);
                self.fatal("user_monitor", &e, "error");
                return;
            }
        }
        match live.client.pump_raw(PUMP) {
            Ok(Some(Pumped::Text { kind, data })) => self.forward(&kind, data),
            Ok(Some(Pumped::Binary(bytes))) => self.voice(&bytes),
            Ok(None) => {}
            Err(e) => {
                self.live = Some(live);
                self.fatal("brain", &e, "brain");
                return;
            }
        }
        if live.client.stopped() {
            // Esc twice landed while a batch ran: nothing may go on.
            self.live = Some(live);
            self.stop("esc-twice");
            return;
        }
        if self.last_frame.elapsed() >= FRAME_EVERY {
            self.last_frame = Instant::now();
            // A capture that fails is reported and the session goes on: nothing
            // is posted by a failed capture, and losing the user's session
            // because a frame was refused would be the worse failure.
            if let Err(e) = live.client.capture_once() {
                self.error("capture", &e);
            }
        }
        self.drain(&mut live);
        self.live = Some(live);
    }

    /// The session's own notes go to the GUI as `log` events; the copies of
    /// what was already forwarded as events are dropped, so a session that
    /// runs for hours does not grow without bound.
    fn drain(&mut self, live: &mut Live<T>) {
        for line in std::mem::take(&mut live.client.log) {
            self.log("info", &line);
        }
        live.client.said.clear();
        live.client.labels.clear();
        live.client.results.clear();
    }

    /// Forward one brain event. The payload goes out as it came.
    fn forward(&mut self, kind: &str, data: Value) {
        fn text(data: &Value, key: &str) -> String {
            data.get(key).and_then(Value::as_str).unwrap_or_default().to_string()
        }
        match kind {
            ev::LABEL_UPDATED => {
                let label = text(&data, "label");
                self.emit(json!({"type": "label", "text": label}));
                self.buddy(buddy_of_label(&label), &text(&data, "detail"));
            }
            ev::TASK_UPDATED => {
                self.emit(json!({"type": "task", "data": data.clone()}));
                match text(&data, "state").as_str() {
                    "done" => self.buddy("done", &text(&data, "title")),
                    "stopped" => self.buddy("paused", &text(&data, "title")),
                    _ => {}
                }
            }
            ev::INK_DRAW => self.emit(json!({"type": "ink", "data": data})),
            // Labelled steps for the GUI's live activity feed.
            ev::STEP => self.emit(json!({"type": "step", "data": data})),
            // Restart recovery card shown once on boot when a run was unfinished.
            ev::RECOVERY_CARD => self.emit(json!({"type": "recovery", "data": data})),
            ev::SAY => {
                let said = text(&data, "text");
                if !said.is_empty() {
                    self.emit(json!({"type": "say", "text": said}));
                }
            }
            ev::CONFIRM_REQUEST => {
                // Held here until the GUI answers: nothing goes back to the
                // brain, and a session that stops first never answers.
                let id = text(&data, "confirm_id");
                if !id.is_empty() {
                    self.pending.push(id);
                }
                self.buddy("waiting", &text(&data, "summary"));
                self.emit(json!({"type": "confirm", "data": data}));
            }
            ev::ERROR => {
                let message = text(&data, "message");
                self.emit(json!({"type": "error", "code": text(&data, "code"), "message": message.clone()}));
                self.buddy("error", &message);
            }
            ev::CLOCK_REPORT => self.emit(json!({"type": "clock", "data": data})),
            // The brain is about to act on a target: the GUI shows its click
            // ring there so the user can see where the agent is acting.
            ev::SAFETY_STARTED => self.emit(json!({"type": "safety", "data": data})),
            ev::LIVE_STATE => self.live_event("state", data),
            ev::LIVE_TRANSCRIPT => self.live_event("transcript", data),
            ev::LIVE_ACTIVITY => self.live_event("activity", data),
            // The bundled 3D explainer URL comes from the brain's loopback
            // server; forward it verbatim so the GUI can open it in a browser.
            ev::EXPLAIN3D_OPEN => self.emit(json!({"type": "explain3d.open", "data": data})),
            ev::EXPLAIN3D_BEAT => self.emit(json!({"type": "explain3d.beat", "data": data})),
            // The session itself answers these; the GUI has nothing to show.
            ev::SESSION_CREATED | ev::COMMANDS | ev::AX_QUERY | ev::SAFETY_FINISHED | ev::READAHEAD_PRIMED => {}
            other => self.log("warn", &format!("brain event {other} is not forwarded")),
        }
    }

    fn live_event(&mut self, kind: &str, data: Value) {
        self.emit(json!({"type": "live", "kind": kind, "data": data}));
    }

    /// Binary kind 3 from the brain is the agent's voice.
    fn voice(&mut self, bytes: &[u8]) {
        match media::decode(bytes) {
            Ok((MediaKind::VoiceOut, _, _, pcm)) => {
                self.emit(json!({"type": "audio.out", "pcm": base64::encode(pcm)}));
            }
            Ok((kind, _, _, _)) => self.log("warn", &format!("media kind {} from the brain is not forwarded", kind as u8)),
            Err(e) => self.log("warn", &format!("bad media frame from the brain: {e}")),
        }
    }
}

/// The buddy state for a label, as the Swift client maps it: a label this
/// engine does not know means the agent is working.
fn buddy_of_label(label: &str) -> &'static str {
    match label {
        "Listening" => "listening",
        "Thinking" => "thinking",
        "Paused" => "paused",
        "Waiting for you" => "waiting",
        "Idle" => "idle",
        _ => "working",
    }
}

/// `hello.ok`, the engine's answer to a hello that carried the right token.
pub fn hello_ok(engine: &str) -> Value {
    json!({
        "type": "hello.ok",
        "engine": engine,
        "protocol": PROTOCOL,
        "capabilities": ENGINE_CAPABILITIES,
    })
}

/// Check the GUI's first line. Only a hello with this engine's token gets an
/// answer; anything else is refused and the connection is closed.
pub fn handshake(engine: &str, token: &str, first: &str) -> Result<String, String> {
    let msg: Value = serde_json::from_str(first).map_err(|e| format!("bad hello: {e}"))?;
    if msg.get("type").and_then(Value::as_str) != Some("hello") {
        return Err("the first message must be hello".into());
    }
    let given = msg.get("token").and_then(Value::as_str).unwrap_or_default();
    if given != token {
        return Err("wrong token".into());
    }
    serde_json::to_string(&hello_ok(engine)).map_err(|e| e.to_string())
}

/// A 32-character hex token for this run. std seeds `RandomState` from the OS,
/// so two keyed hashes of the clock and the pid give 128 bits nothing on this
/// machine can guess without reading engine.json. It guards a loopback socket,
/// not a network: it is not a credential for anything else.
pub fn new_token() -> String {
    let mut a = RandomState::new().build_hasher();
    a.write_u128(
        std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .map(|d| d.as_nanos())
            .unwrap_or_default(),
    );
    a.write_u32(std::process::id());
    let first = a.finish();
    let mut b = RandomState::new().build_hasher();
    b.write_u64(first);
    format!("{first:016x}{:016x}", b.finish())
}

/// Candidate directories for `engine.json`, in the order the GUI looks for it:
/// `%LOCALAPPDATA%\VoxClick`, then `%TEMP%\VoxClick` and `%TMP%\VoxClick`.
/// Last resort is the directory this executable lives in: a locked-down
/// profile (or a sandbox) can deny both user-data and temp while the app's own
/// folder is still writable. The GUI mirrors this list in `HandshakePaths`.
pub fn engine_dirs() -> Vec<PathBuf> {
    let mut dirs = Vec::new();
    for var in ["LOCALAPPDATA", "TEMP", "TMP"] {
        if let Ok(dir) = std::env::var(var)
            && !dir.is_empty()
        {
            let candidate = PathBuf::from(dir).join("VoxClick");
            if !dirs.contains(&candidate) {
                dirs.push(candidate);
            }
        }
    }
    if let Ok(exe) = std::env::current_exe()
        && let Some(parent) = exe.parent()
        && !dirs.contains(&parent.to_path_buf())
    {
        dirs.push(parent.to_path_buf());
    }
    dirs
}

/// The first candidate directory, for callers that only need a location.
pub fn engine_dir() -> Result<PathBuf, String> {
    engine_dirs()
        .into_iter()
        .next()
        .ok_or_else(|| "no LOCALAPPDATA, TEMP or executable directory to write engine.json in".into())
}

/// Write `engine.json` into the first directory that actually accepts it.
/// A path can be present in the environment and still be unwritable (a
/// locked-down profile, a sandbox, a stale file): the engine must not die
/// there when `%TEMP%` would work. The GUI checks every candidate too.
pub fn write_first_writable(dirs: &[PathBuf], port: u16, token: &str) -> Result<EngineFile, String> {
    let mut reasons = Vec::new();
    for dir in dirs {
        match std::fs::create_dir_all(dir)
            .map_err(|e| format!("cannot create {}: {e}", dir.display()))
            .and_then(|_| EngineFile::write_at(&dir.join("engine.json"), port, token))
        {
            Ok(file) => return Ok(file),
            Err(e) => reasons.push(e),
        }
    }
    if reasons.is_empty() {
        return Err("no LOCALAPPDATA, TEMP or executable directory to write engine.json in".into());
    }
    Err(format!("cannot write engine.json in any candidate directory: {}", reasons.join("; ")))
}

/// `engine.json`: how the GUI finds this engine. Deleted when the engine exits.
pub struct EngineFile {
    path: PathBuf,
}

impl EngineFile {
    pub fn write(port: u16, token: &str) -> Result<EngineFile, String> {
        write_first_writable(&engine_dirs(), port, token)
    }

    /// Write the file where the caller says (the tests use a directory of
    /// their own instead of the user's).
    pub fn write_at(path: &Path, port: u16, token: &str) -> Result<EngineFile, String> {
        let body = json!({"port": port, "token": token, "pid": std::process::id()});
        std::fs::write(path, body.to_string()).map_err(|e| format!("cannot write {}: {e}", path.display()))?;
        Ok(EngineFile {
            path: path.to_path_buf(),
        })
    }

    pub fn path(&self) -> &Path {
        &self.path
    }
}

impl Drop for EngineFile {
    fn drop(&mut self) {
        let _ = std::fs::remove_file(&self.path);
    }
}

/// Where the engine writes `engine.json`.
#[derive(Debug, Default, Clone)]
pub struct ServeOptions {
    pub engine_file: Option<PathBuf>,
}

/// Listen on 127.0.0.1 with an ephemeral port, publish `engine.json` and serve
/// one GUI at a time until it asks the engine to shut down.
pub fn serve<T: Transport>(
    engine: &str,
    options: &ServeOptions,
    connect: Box<dyn FnMut(&str) -> Result<T, String>>,
    host: Box<dyn FnMut(&StartRequest) -> Result<(Backends, RunHooks), String>>,
) -> Result<(), String> {
    let listener = TcpListener::bind(("127.0.0.1", 0)).map_err(|e| format!("cannot listen on 127.0.0.1: {e}"))?;
    let port = listener.local_addr().map_err(|e| e.to_string())?.port();
    let token = new_token();
    let file = match &options.engine_file {
        Some(path) => {
            if let Some(dir) = path.parent() {
                std::fs::create_dir_all(dir).map_err(|e| format!("cannot create {}: {e}", dir.display()))?;
            }
            EngineFile::write_at(path, port, &token)?
        }
        None => EngineFile::write(port, &token)?,
    };
    eprintln!("engine: 127.0.0.1:{port} ({})", file.path().display());
    let mut engine = Engine::new(engine, connect, host, Box::new(|_| {}));
    for stream in listener.incoming() {
        let stream = stream.map_err(|e| format!("cannot accept a GUI: {e}"))?;
        let mut writer = stream.try_clone().map_err(|e| e.to_string())?;
        // A GUI that stopped reading must not wedge the engine: the flag ends
        // the connection instead.
        let alive = Rc::new(Cell::new(true));
        let flag = alive.clone();
        engine.set_sink(Box::new(move |line: &str| {
            if writeln!(writer, "{line}").and_then(|_| writer.flush()).is_err() {
                flag.set(false);
            }
        }));
        let quit = serve_connection(&mut engine, stream, &token, &alive);
        engine.reset();
        if quit {
            break;
        }
    }
    Ok(())
}

/// Serve one GUI connection. Returns true when the engine should exit.
fn serve_connection<T: Transport>(
    engine: &mut Engine<T>,
    stream: TcpStream,
    token: &str,
    alive: &Rc<Cell<bool>>,
) -> bool {
    let (tx, rx): (Sender<Result<String, ()>>, Receiver<Result<String, ()>>) = channel();
    let Ok(reader) = stream.try_clone() else {
        return false;
    };
    // The socket blocks, so a thread reads whole lines; the loop below stays
    // free to pump the brain between them.
    thread::spawn(move || {
        for line in BufReader::new(reader).lines() {
            match line {
                Ok(line) => {
                    if tx.send(Ok(line)).is_err() {
                        return;
                    }
                }
                Err(_) => break,
            }
        }
        let _ = tx.send(Err(()));
    });
    let close = |why: &str| {
        eprintln!("engine: {why}");
        let _ = stream.shutdown(Shutdown::Both);
    };
    let first = match rx.recv_timeout(HELLO_TIMEOUT) {
        Ok(Ok(line)) => line,
        _ => {
            close("no hello from the GUI");
            return false;
        }
    };
    let hello = match handshake(&engine.name, token, &first) {
        Ok(hello) => hello,
        Err(why) => {
            // A wrong token gets nothing: the connection closes, and it is
            // logged here rather than sent to whoever is on the other end.
            close(&why);
            return false;
        }
    };
    (engine.sink)(&hello);
    loop {
        match rx.recv_timeout(POLL) {
            Ok(Ok(line)) => engine.command(&line),
            Ok(Err(())) | Err(RecvTimeoutError::Disconnected) => {
                // The GUI hung up. Let go of everything and keep listening: the
                // next connection gets a fresh session.
                let quit = engine.shutdown();
                engine.stop("shutdown");
                let _ = stream.shutdown(Shutdown::Both);
                return quit;
            }
            Err(RecvTimeoutError::Timeout) => {}
        }
        // A shutdown the GUI asked for wins over a socket that just died. The
        // `stopped` above can fail to write, which clears `alive`, and without
        // this the engine would outlive the request that ends it.
        if engine.shutdown() {
            let _ = stream.shutdown(Shutdown::Both);
            return true;
        }
        if !alive.get() {
            engine.stop("shutdown");
            let _ = stream.shutdown(Shutdown::Both);
            return false;
        }
        engine.tick();
        if engine.shutdown() {
            let _ = stream.shutdown(Shutdown::Both);
            return true;
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_label_becomes_a_buddy_state() {
        assert_eq!(buddy_of_label("Listening"), "listening");
        assert_eq!(buddy_of_label("Thinking"), "thinking");
        assert_eq!(buddy_of_label("Working"), "working");
        assert_eq!(buddy_of_label("Paused"), "paused");
        assert_eq!(buddy_of_label("Waiting for you"), "waiting");
        assert_eq!(buddy_of_label("Idle"), "idle");
        assert_eq!(buddy_of_label("Something new"), "working", "unknown means working");
    }

    #[test]
    fn only_a_hello_with_the_token_is_answered() {
        let ok = handshake("voxclick-windows/0.2.0", "abc", r#"{"type":"hello","token":"abc"}"#).unwrap();
        let v: Value = serde_json::from_str(&ok).unwrap();
        assert_eq!(v["type"], json!("hello.ok"));
        assert_eq!(v["engine"], json!("voxclick-windows/0.2.0"));
        assert_eq!(v["protocol"], json!(1));
        assert_eq!(v["capabilities"], json!(ENGINE_CAPABILITIES));
        assert!(handshake("e", "abc", r#"{"type":"hello","token":"wrong"}"#).is_err());
        assert!(handshake("e", "abc", r#"{"type":"hello"}"#).is_err());
        assert!(handshake("e", "abc", r#"{"type":"session.start"}"#).is_err());
        assert!(handshake("e", "abc", "not json").is_err());
    }

    #[test]
    fn the_token_is_32_hex_characters_and_differs_between_runs() {
        let token = new_token();
        assert_eq!(token.len(), 32);
        assert!(token.chars().all(|c| c.is_ascii_hexdigit()));
        assert_ne!(token, new_token());
    }
}
