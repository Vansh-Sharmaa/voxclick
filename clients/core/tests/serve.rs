//! The serve engine against a scripted brain in memory, with the fake OS
//! backends: nothing on this machine is captured or touched.

use std::cell::RefCell;
use std::io::{BufRead, BufReader, Write};
use std::net::TcpStream;
use std::path::PathBuf;
use std::rc::Rc;
use std::thread;
use std::time::{Duration, Instant};

use voxclick_client_core::fakes::{self, FakeHandles};
use voxclick_client_core::media::{self, MediaKind};
use voxclick_client_core::privacy::TargetBinding;
use voxclick_client_core::runner::RunHooks;
use voxclick_client_core::safety::{UserEvent, UserEventKind};
use voxclick_client_core::serve::{
    ENGINE_CAPABILITIES, Engine, ServeOptions, StartRequest, engine_dirs, serve, write_first_writable,
};
use voxclick_client_core::transport::{Incoming, MemTransport, Transport, mem_pair};
use serde_json::{Value, json};

const APP: TargetBinding = TargetBinding {
    pid: 4242,
    start_time: 1,
};
const T: Duration = Duration::from_millis(200);
const BRAIN: &str = "ws://127.0.0.1:8765/v1/session";

struct Brain(MemTransport);

impl Brain {
    fn say(&mut self, kind: &str, data: Value) {
        let env = json!({"type": kind, "id": "evt_b", "session": "s_1", "ts": 1.0, "data": data});
        self.0.send_text(env.to_string()).unwrap();
    }
    /// The next message from the client (a binary frame comes back as "media").
    fn next(&mut self) -> (String, Value) {
        match self.0.recv(T).unwrap().expect("client sent nothing") {
            Incoming::Text(t) => {
                let v: Value = serde_json::from_str(&t).unwrap();
                (v["type"].as_str().unwrap().to_string(), v["data"].clone())
            }
            Incoming::Binary(b) => {
                let (kind, ts, seq, payload) = media::decode(&b).unwrap();
                (
                    "media".into(),
                    json!({"kind": kind as u8, "ts": ts, "seq": seq, "payload": payload.to_vec()}),
                )
            }
            Incoming::Closed => panic!("closed"),
        }
    }
    fn expect(&mut self, kind: &str) -> Value {
        loop {
            let (k, d) = self.next();
            // Screen frames ride alongside the protocol; unless a test asks
            // for one, skip them so a fresh capture at ask time does not look
            // like a missing message.
            if (k == "media" || k == "media.frame.meta") && kind != "media" && kind != "media.frame.meta" {
                continue;
            }
            assert_eq!(k, kind, "{d}");
            return d;
        }
    }
    fn idle(&mut self) -> bool {
        self.0.recv(Duration::from_millis(20)).unwrap().is_none()
    }
    /// Everything the client already sent, so a test starts from a quiet wire.
    fn drain(&mut self) {
        while !self.idle() {}
    }
}

struct Rig {
    engine: Engine<MemTransport>,
    brain: Brain,
    events: Rc<RefCell<Vec<Value>>>,
    handles: Rc<RefCell<Option<FakeHandles>>>,
    polls: Rc<RefCell<Vec<UserEvent>>>,
}

impl Rig {
    /// The events the engine sent the GUI so far.
    fn events(&self) -> Vec<Value> {
        self.events.borrow().clone()
    }
    fn find(&self, kind: &str) -> Vec<Value> {
        self.events()
            .into_iter()
            .filter(|e| e["type"] == json!(kind))
            .collect()
    }
    fn one(&self, kind: &str) -> Value {
        let all = self.find(kind);
        assert_eq!(all.len(), 1, "{kind}: {all:?}");
        all.into_iter().next().unwrap()
    }
    fn clear(&self) {
        self.events.borrow_mut().clear();
    }
    fn send(&mut self, line: &str) {
        self.engine.command(line);
    }
    /// The brain goes away: dropping its end of the pair closes the client's.
    fn kill_brain(&mut self) {
        let (_, dead) = mem_pair();
        self.brain = Brain(dead);
    }
    fn start(&mut self, mode: &str, private: Option<&str>, consent: bool) {
        self.brain.say(
            "session.created",
            json!({"session": "s_1", "brain": "voxclick/0.2", "provider": "fake:demo", "decider": "local", "voice_local": false}),
        );
        self.send(&json!({
            "type": "session.start", "brain": BRAIN, "mode": mode,
            "private": private, "drive_consent": consent
        })
        .to_string());
    }
    fn handles(&self) -> std::cell::Ref<'_, FakeHandles> {
        std::cell::Ref::map(self.handles.borrow(), |h| h.as_ref().expect("a session ran"))
    }
}

fn rig() -> Rig {
    let (client_end, brain_end) = mem_pair();
    let cell = RefCell::new(Some(client_end));
    let events = Rc::new(RefCell::new(Vec::new()));
    let sink = events.clone();
    let handles = Rc::new(RefCell::new(None));
    let host_handles = handles.clone();
    let polls: Rc<RefCell<Vec<UserEvent>>> = Rc::new(RefCell::new(Vec::new()));
    let host_polls = polls.clone();
    let connect = Box::new(move |_url: &str| cell.borrow_mut().take().ok_or("no transport left".to_string()));
    let host = Box::new(move |start: &StartRequest| {
        let (backends, h) = fakes::backends(start.private.as_ref().map(|_| APP));
        *host_handles.borrow_mut() = Some(h);
        let polls = host_polls.clone();
        let hooks = RunHooks {
            target: APP,
            user_events: Box::new(move || std::mem::take(&mut *polls.borrow_mut())),
        };
        Ok((backends, hooks))
    });
    let engine = Engine::new(
        "voxclick-windows/0.2.0",
        connect,
        host,
        Box::new(move |line: &str| sink.borrow_mut().push(serde_json::from_str(line).unwrap())),
    );
    Rig {
        engine,
        brain: Brain(brain_end),
        events,
        handles,
        polls,
    }
}

fn esc(t: f64) -> UserEvent {
    UserEvent {
        kind: UserEventKind::KeyDown { escape: true },
        tag: 0,
        t,
    }
}

#[test]
fn a_session_starts_reports_itself_and_stops() {
    let mut r = rig();
    r.start("dry-run", None, false);
    let create = r.brain.expect("session.create");
    r.brain.drain();
    assert_eq!(create["mode"], json!("dry-run"));
    assert_eq!(create["client"], json!("voxclick-windows/0.2.0"));
    // What the GUI asked for, plus what the engine really implements.
    let caps: Vec<&str> = create["capabilities"]
        .as_array()
        .unwrap()
        .iter()
        .map(|c| c.as_str().unwrap())
        .collect();
    assert!(caps.contains(&"ax.query") && caps.contains(&"live") && caps.contains(&"voice.out"));

    let created = r.one("session.created");
    assert_eq!(created["session"], json!("s_1"));
    assert_eq!(created["brain"], json!("voxclick/0.2"));
    assert_eq!(created["provider"], json!("fake:demo"));
    assert_eq!(created["decider"], json!("local"));
    assert_eq!(created["voice_local"], json!(false));
    assert_eq!(created["routines"], json!([]));
    let disclosure = r.one("disclosure");
    assert_eq!(disclosure["scope"], json!("full-screen"));
    assert_eq!(disclosure["recipients"], json!([BRAIN]));
    assert_eq!(r.one("buddy")["state"], json!("idle"));

    r.clear();
    r.send(r#"{"type":"session.stop"}"#);
    assert_eq!(r.one("stopped")["reason"], json!("shutdown"));
    // A command for a session that is over is refused, never sent to a brain.
    r.send(r#"{"type":"input.text","text":"hello"}"#);
    assert_eq!(r.find("error")[0]["code"], json!("no_session"));
    // The session took its brain connection with it, and nothing was sent on
    // the way out: the refused command never reached a brain.
    assert!(matches!(r.brain.0.recv(T).unwrap(), None | Some(Incoming::Closed)));
}

#[test]
fn one_session_at_a_time_and_private_mode_binds_a_target() {
    let mut r = rig();
    r.start("background", Some("FixtureApp"), false);
    r.brain.expect("session.create");
    assert_eq!(r.one("disclosure")["scope"], json!("private"));
    assert_eq!(r.one("disclosure")["target"], json!("FixtureApp"));
    r.brain.drain();

    r.clear();
    r.send(&json!({"type": "session.start", "brain": BRAIN, "mode": "dry-run", "drive_consent": false}).to_string());
    let error = r.one("error");
    assert_eq!(error["code"], json!("session_live"));
    assert!(r.find("session.created").is_empty(), "no second session");
    assert!(r.brain.idle(), "nothing reached the brain");
}

#[test]
fn text_from_the_gui_reaches_the_brain() {
    let mut r = rig();
    r.start("dry-run", None, false);
    r.brain.expect("session.create");
    r.brain.drain();
    r.send(r#"{"type":"input.text","text":"open the settings"}"#);
    assert_eq!(
        r.brain.expect("input.text.append"),
        json!({"text": "open the settings"})
    );
    // Empty text never becomes a request.
    r.send(r#"{"type":"input.text","text":"  "}"#);
    assert_eq!(r.find("error")[0]["code"], json!("bad_request"));
    assert!(r.brain.idle());
}

#[test]
fn a_request_captures_a_fresh_frame_before_its_text() {
    let mut r = rig();
    r.start("dry-run", None, false);
    r.brain.expect("session.create");
    r.brain.drain();
    r.send(r#"{"type":"input.text","text":"what is on my screen right now?"}"#);
    // The screen as it is at ask time goes to the brain first, so its newest
    // frame belongs to this request instead of an older cadence frame.
    let (kind, frame) = r.brain.next();
    assert_eq!(kind, "media", "a fresh screen frame precedes the text");
    assert_eq!(frame["kind"], json!(MediaKind::ScreenFrame as u8));
    assert_eq!(
        r.brain.expect("input.text.append")["text"],
        json!("what is on my screen right now?")
    );
}

#[test]
fn session_settings_and_one_shot_context_reach_the_brain() {
    let mut r = rig();
    r.brain.say(
        "session.created",
        json!({"session": "s_1", "brain": "voxclick/0.2", "provider": "fake:demo"}),
    );
    r.send(
        &json!({
            "type": "session.start", "brain": BRAIN, "mode": "dry-run",
            "drive_consent": false, "approval_mode": "every", "language": "es"
        })
        .to_string(),
    );
    let create = r.brain.expect("session.create");
    assert_eq!(create["approval_mode"], json!("every"));
    assert_eq!(create["language"], json!("es"));
    r.brain.drain();

    r.send(
        &json!({
            "type": "input.text", "text": "look here",
            "region": [10.0, 20.0, 30.0, 40.0], "reference_image": "aGVsbG8="
        })
        .to_string(),
    );
    let sent = r.brain.expect("input.text.append");
    assert_eq!(sent["text"], json!("look here"));
    assert_eq!(sent["region"], json!([10.0, 20.0, 30.0, 40.0]));
    assert_eq!(sent["reference_image"], json!("aGVsbG8="));

    // A malformed region is refused before anything reaches the brain.
    r.send(r#"{"type":"input.text","text":"bad","region":[1,2]}"#);
    assert_eq!(r.find("error")[0]["code"], json!("bad_request"));
    assert!(r.brain.idle());
}

#[test]
fn a_confirmation_waits_for_the_gui_and_never_is_accepted_alone() {
    let mut r = rig();
    r.start("dry-run", None, false);
    r.brain.expect("session.create");
    r.brain.drain();
    let request = json!({"confirm_id": "k1", "cmd_id": "c1", "summary": "press return (send)", "countdown_s": 60});
    r.clear();
    r.brain.say("confirm.request", request.clone());
    r.engine.tick();

    // Forwarded as it came, and nothing went back to the brain.
    assert_eq!(r.one("confirm")["data"], request);
    assert_eq!(r.one("buddy")["state"], json!("waiting"));
    assert!(r.brain.idle(), "no confirm.reply before the GUI answers");

    // A reply for a confirmation nobody asked for is refused, not sent.
    r.send(r#"{"type":"confirm.reply","id":"other","accept":true}"#);
    assert_eq!(r.find("error")[0]["code"], json!("unknown_confirm"));
    assert!(r.brain.idle());

    r.send(r#"{"type":"confirm.reply","id":"k1","accept":true}"#);
    assert_eq!(
        r.brain.expect("confirm.reply"),
        json!({"confirm_id": "k1", "approved": true})
    );
    // Once only.
    r.send(r#"{"type":"confirm.reply","id":"k1","accept":true}"#);
    assert_eq!(r.find("error").last().unwrap()["code"], json!("unknown_confirm"));
    assert!(r.brain.idle());
}

#[test]
fn approval_mode_updates_reach_the_brain() {
    let mut r = rig();
    r.start("dry-run", None, false);
    r.brain.expect("session.create");
    r.brain.drain();

    r.send(r#"{"type":"approval.set","approval_mode":"every"}"#);
    assert_eq!(
        r.brain.expect("approval.set"),
        json!({"approval_mode": "every"})
    );
    r.send(r#"{"type":"approval.set","approval_mode":"never"}"#);
    assert_eq!(
        r.brain.expect("approval.set"),
        json!({"approval_mode": "never"})
    );

    r.send(r#"{"type":"approval.set","approval_mode":"sometimes"}"#);
    assert_eq!(r.find("error")[0]["code"], json!("bad_request"));
    assert!(r.brain.idle());
}

#[test]
fn a_denial_is_the_default_when_the_gui_does_not_say_yes() {
    let mut r = rig();
    r.start("dry-run", None, false);
    r.brain.expect("session.create");
    r.brain.drain();
    r.brain
        .say("confirm.request", json!({"confirm_id": "k2", "summary": "send", "countdown_s": 5}));
    r.engine.tick();
    // No `accept` at all, and an explicit false: both are denials.
    for line in [r#"{"type":"confirm.reply","id":"k2"}"#, r#"{"type":"confirm.reply","id":"k2","accept":false}"#] {
        r.send(line);
        if line.contains("\"accept\"") {
            assert_eq!(r.brain.expect("confirm.reply")["approved"], json!(false));
        } else {
            assert_eq!(r.brain.expect("confirm.reply")["approved"], json!(false));
        }
        r.brain
            .say("confirm.request", json!({"confirm_id": "k2", "summary": "send", "countdown_s": 5}));
        r.engine.tick();
    }
}

#[test]
fn voice_in_is_framed_as_media_kind_two_and_ended() {
    let mut r = rig();
    r.start("dry-run", None, false);
    r.brain.expect("session.create");
    r.brain.drain();

    r.send(r#"{"type":"audio.start"}"#);
    let pcm: Vec<u8> = vec![1, 2, 3, 4, 5, 6];
    r.send(&json!({"type": "audio.chunk", "pcm": voxclick_client_core::base64::encode(&pcm)}).to_string());
    let (kind, frame) = r.brain.next();
    assert_eq!(kind, "media");
    assert_eq!(frame["kind"], json!(2), "audio in is media kind 2");
    assert_eq!(frame["seq"], json!(0));
    assert_eq!(frame["payload"], json!(pcm));

    r.send(&json!({"type": "audio.chunk", "pcm": voxclick_client_core::base64::encode(&pcm)}).to_string());
    assert_eq!(r.brain.next().1["seq"], json!(1), "chunks count on their own");

    r.send(r#"{"type":"audio.end"}"#);
    assert_eq!(r.brain.expect("input.audio.end"), json!({}));
    // Rubbish never becomes a frame.
    r.send(r#"{"type":"audio.chunk","pcm":"not base64!"}"#);
    assert_eq!(r.find("error")[0]["code"], json!("bad_audio"));
}

#[test]
fn the_agents_voice_becomes_audio_out() {
    let mut r = rig();
    r.start("dry-run", None, false);
    r.brain.expect("session.create");
    r.brain.drain();
    let pcm = vec![9u8, 8, 7, 6];
    r.brain
        .0
        .send_binary(media::encode(MediaKind::VoiceOut, 1.0, 1, &pcm))
        .unwrap();
    r.engine.tick();
    assert_eq!(
        r.one("audio.out")["pcm"],
        json!(voxclick_client_core::base64::encode(&pcm))
    );
}

#[test]
fn brain_payloads_reach_the_gui_as_they_came() {
    let mut r = rig();
    r.start("dry-run", None, false);
    r.brain.expect("session.create");
    r.brain.drain();
    r.clear();

    let task = json!({"task_id": 7, "state": "active", "title": "Book the room", "origin": "user", "notes": ["a"]});
    r.brain.say("task.updated", task.clone());
    let ink = json!({"shape": "rect", "params": {"x": 10, "y": 10, "w": 40, "h": 20}, "color": "#4285ff", "ttl_ms": 1200});
    r.brain.say("ink.draw", ink.clone());
    let clock = json!({"cmd_id": "0001", "obs": 12.5, "net": 1.0, "inf": 300.0, "line": 20.0, "disp": 3.0, "app": null, "fb": null});
    r.brain.say("clock.report", clock.clone());
    let live = json!({"on": true, "provider": "gemini-live", "fps": 1.0, "audio_rate": 24000});
    r.brain.say("live.state", live.clone());
    let said = json!({"text": "the blue button"});
    r.brain.say("say", said.clone());
    let safety = json!({"cmd_id": "c9", "target": {"x": 120, "y": 340, "display": 0}, "frame_seq": 3});
    r.brain.say("computer.safety.started", safety.clone());
    r.brain.say("computer.label.updated", json!({"label": "Thinking", "detail": "planning"}));
    for _ in 0..7 {
        r.engine.tick();
    }

    assert_eq!(r.one("task")["data"], task);
    assert_eq!(r.one("ink")["data"], ink);
    assert_eq!(r.one("clock")["data"], clock);
    assert_eq!(r.one("live"), json!({"type": "live", "kind": "state", "data": live}));
    assert_eq!(r.one("say"), json!({"type": "say", "text": "the blue button"}));
    // The target of an upcoming action reaches the GUI so it can show the click ring.
    assert_eq!(r.one("safety")["data"], safety);
    assert_eq!(r.one("label"), json!({"type": "label", "text": "Thinking"}));
    assert_eq!(r.one("buddy")["state"], json!("thinking"));
    assert_eq!(r.one("buddy")["detail"], json!("planning"));
}

#[test]
fn escape_twice_stops_everything_and_lets_go() {
    let mut r = rig();
    r.start("drive", None, true);
    r.brain.expect("session.create");
    r.brain.drain();
    // The agent holds a key.
    r.brain.say(
        "computer.commands",
        json!({"cmds": [{"cmd_id": "c1", "line": "hold control", "frame_seq": 1, "mode": "drive"}]}),
    );
    r.engine.tick();
    r.brain.expect("computer.command.results");
    assert_eq!(r.handles().held.borrow().names(), ["control"]);

    r.clear();
    r.polls.borrow_mut().extend([esc(1.0), esc(1.2)]);
    r.engine.tick();
    assert_eq!(r.one("stopped")["reason"], json!("esc-twice"));
    assert!(r.handles().held.borrow().is_empty(), "nothing stays held");
    // Everything after it is refused: the session is over, not paused.
    r.send(r#"{"type":"input.text","text":"more"}"#);
    assert_eq!(r.find("error")[0]["code"], json!("no_session"));
}

#[test]
fn a_takeover_lets_go_and_the_session_goes_on() {
    let mut r = rig();
    r.start("drive", None, true);
    r.brain.expect("session.create");
    r.brain.drain();
    r.brain.say(
        "computer.commands",
        json!({"cmds": [{"cmd_id": "c1", "line": "hold shift", "frame_seq": 1, "mode": "drive"}]}),
    );
    r.engine.tick();
    r.brain.expect("computer.command.results");

    r.clear();
    r.polls.borrow_mut().push(UserEvent {
        kind: UserEventKind::MouseDown,
        tag: 0,
        t: 1.0,
    });
    r.engine.tick();
    assert_eq!(r.brain.expect("computer.input.nack")["released"], json!(["shift"]));
    assert_eq!(r.one("stopped")["reason"], json!("takeover"));
    assert!(r.handles().held.borrow().is_empty());
    // The session is still up: the brain may plan around the user.
    r.send(r#"{"type":"input.text","text":"carry on"}"#);
    assert_eq!(r.brain.expect("input.text.append")["text"], json!("carry on"));
}

#[test]
fn drive_is_refused_without_the_users_consent() {
    let mut r = rig();
    r.send(&json!({"type": "session.start", "brain": BRAIN, "mode": "drive", "drive_consent": false}).to_string());
    assert_eq!(r.one("error")["code"], json!("drive_needs_consent"));
    assert_eq!(r.one("stopped")["reason"], json!("error"));
    assert!(r.find("session.created").is_empty());
    assert!(r.brain.idle(), "no session.create without consent");

    // With consent it opens, and says so to the brain.
    r.start("drive", None, true);
    let create = r.brain.expect("session.create");
    assert_eq!(create["drive_consent"], json!(true));
}

#[test]
fn a_fatal_error_releases_input_and_the_engine_stays_up() {
    let mut r = rig();
    r.start("drive", None, true);
    r.brain.expect("session.create");
    r.brain.drain();
    r.brain.say(
        "computer.commands",
        json!({"cmds": [{"cmd_id": "c1", "line": "hold control", "frame_seq": 1, "mode": "drive"}]}),
    );
    r.engine.tick();
    r.brain.expect("computer.command.results");

    r.clear();
    // The brain goes away mid-session.
    r.kill_brain();
    r.engine.tick();
    assert_eq!(r.one("error")["code"], json!("brain"));
    assert_eq!(r.one("stopped")["reason"], json!("brain"));
    assert!(r.handles().held.borrow().is_empty(), "nothing stays held");
    // Alive for the next session.start, which fails cleanly without a brain.
    r.send(&json!({"type": "session.start", "brain": BRAIN, "mode": "dry-run"}).to_string());
    assert_eq!(r.find("error").last().unwrap()["code"], json!("connect"));
}

#[test]
fn the_gui_drives_tasks_state_and_the_rest_without_the_engine_reshaping_it() {
    let mut r = rig();
    r.start("dry-run", Some("FixtureApp"), false);
    r.brain.expect("session.create");
    r.brain.drain();

    r.send(r#"{"type":"task.activate","task_id":7}"#);
    assert_eq!(r.brain.expect("task.activate"), json!({"task_id": 7}));
    r.send(r#"{"type":"task.finish","task_id":"t_2"}"#);
    assert_eq!(r.brain.expect("task.finish"), json!({"task_id": "t_2"}));
    r.send(r#"{"type":"task.cancel","task_id":9}"#);
    assert_eq!(r.brain.expect("task.cancel"), json!({"task_id": 9}));
    let draw = json!({"kind": "dismissed", "ids": ["d1"], "by": "user"});
    r.send(&json!({"type": "draw.event", "data": draw}).to_string());
    assert_eq!(r.brain.expect("draw.event"), draw);
    let memory = json!({"text": "the user prefers dark mode"});
    r.send(&json!({"type": "memory.set", "data": memory}).to_string());
    assert_eq!(r.brain.expect("memory.set"), memory);
    r.send(r#"{"type":"answer.insert","text":"42"}"#);
    assert_eq!(r.brain.expect("answer.insert"), json!({"text": "42"}));
    r.send(r#"{"type":"live.start","provider":"gemini","speak":true}"#);
    assert_eq!(
        r.brain.expect("live.start"),
        json!({"provider": "gemini", "speak": true})
    );
    r.send(r#"{"type":"live.stop"}"#);
    assert_eq!(r.brain.expect("live.stop"), json!({}));

    // The state the GUI reports: another app's name never reaches the brain,
    // and what the agent holds comes from the engine, not from the GUI.
    r.send(&json!({
        "type": "state", "held": ["control"], "frontmost_app": "SomeOtherApp",
        "frontmost_window_title": "Private - SomeOtherApp",
        "pointer": [12.0, 34.0], "ax_focus": {"role": "field", "title": "Name"}, "drive_consent": true
    })
    .to_string());
    let state = r.brain.expect("client.state");
    assert_eq!(state["held"], json!([]));
    assert_eq!(state["frontmost_app"], Value::Null);
    assert_eq!(state.get("frontmost_window_title"), None, "another app's title never reaches the brain");
    assert_eq!(state["pointer"], json!({"x": 12.0, "y": 34.0}));
    assert_eq!(state["ax_focus"], json!({"role": "field", "title": "Name"}));
    assert_eq!(state.get("drive_consent"), None, "consent is the session's");

    r.send(&json!({
        "type": "state", "held": [], "frontmost_app": "FixtureApp",
        "frontmost_window_title": "  Inbox   -  Fixture ", "pointer": [1.0, 2.0]
    })
    .to_string());
    let state = r.brain.expect("client.state");
    assert_eq!(state["frontmost_app"], json!("FixtureApp"));
    assert_eq!(state["frontmost_window_title"], json!("Inbox - Fixture"));
}

#[test]
fn unknown_and_malformed_commands_are_refused_without_dropping_the_socket() {
    let mut r = rig();
    r.send("not json");
    assert_eq!(r.find("error")[0]["code"], json!("bad_request"));
    r.send(r#"{"type":"nope"}"#);
    assert_eq!(r.find("error").last().unwrap()["code"], json!("bad_command"));
    r.send(r#"[1,2]"#);
    assert_eq!(r.find("error").last().unwrap()["code"], json!("bad_request"));
    // And the engine still takes a session afterwards.
    r.start("dry-run", None, false);
    assert_eq!(r.one("session.created")["session"], json!("s_1"));
}

#[test]
fn the_socket_handshakes_and_closes_on_a_wrong_token() {
    let dir = PathBuf::from(env!("CARGO_TARGET_TMPDIR")).join("engine-file");
    let file = dir.join("engine.json");
    let _ = std::fs::remove_file(&file);
    let path = file.clone();

    // The GUI side runs on its own thread; the engine owns this one.
    let gui = thread::spawn(move || {
        // The file appears before it is filled in: wait for one that parses.
        let deadline = Instant::now() + Duration::from_secs(10);
        let info: Value = loop {
            if let Ok(body) = std::fs::read_to_string(&path)
                && let Ok(info) = serde_json::from_str::<Value>(&body)
            {
                break info;
            }
            assert!(Instant::now() < deadline, "no engine.json");
            thread::sleep(Duration::from_millis(20));
        };
        assert_eq!(info["pid"], json!(std::process::id()));
        let token = info["token"].as_str().unwrap().to_string();
        assert_eq!(token.len(), 32);
        let port = info["port"].as_u64().unwrap() as u16;

        // A wrong token: the engine closes without a word.
        let mut wrong = TcpStream::connect(("127.0.0.1", port)).unwrap();
        writeln!(wrong, r#"{{"type":"hello","token":"nope"}}"#).unwrap();
        let mut answer = String::new();
        BufReader::new(&wrong).read_line(&mut answer).unwrap();
        assert!(answer.is_empty(), "nothing is sent to a wrong token: {answer:?}");

        // The right token: hello.ok, then shutdown ends the engine.
        let mut right = TcpStream::connect(("127.0.0.1", port)).unwrap();
        writeln!(right, r#"{{"type":"hello","token":"{token}"}}"#).unwrap();
        let mut line = String::new();
        BufReader::new(&right).read_line(&mut line).unwrap();
        let hello: Value = serde_json::from_str(&line).unwrap();
        assert_eq!(hello["type"], json!("hello.ok"));
        assert_eq!(hello["engine"], json!("voxclick-windows/0.2.0"));
        assert_eq!(hello["protocol"], json!(1));
        assert_eq!(hello["capabilities"], json!(ENGINE_CAPABILITIES));
        writeln!(right, r#"{{"type":"shutdown"}}"#).unwrap();
        right.flush().unwrap();
    });

    serve(
        "voxclick-windows/0.2.0",
        &ServeOptions {
            engine_file: Some(file.clone()),
        },
        Box::new(|_url: &str| -> Result<MemTransport, String> { Err("no brain in this test".into()) }),
        Box::new(|_: &StartRequest| Err("no backends in this test".to_string())),
    )
    .unwrap();
    gui.join().unwrap();
    assert!(!file.exists(), "engine.json is deleted when the engine exits");
    let _ = std::fs::remove_dir_all(&dir);
}

#[test]
fn engine_dirs_includes_the_executable_directory_as_last_resort() {
    // When both user data and temp are denied, the engine still has somewhere
    // to publish its handshake: beside the binary the GUI launched.
    let exe = std::env::current_exe().expect("test binary has a path");
    let beside = exe.parent().expect("test binary has a parent").to_path_buf();
    let dirs = engine_dirs();
    assert!(
        dirs.last() == Some(&beside),
        "expected {beside:?} as the last candidate, got {dirs:?}"
    );
}

#[test]
fn engine_file_falls_back_when_the_first_directory_is_unwritable() {
    // A profile path that exists but cannot be used (here, a file where a
    // directory is expected) must not stop the engine: %TEMP% is next.
    let root = PathBuf::from(env!("CARGO_TARGET_TMPDIR")).join("engine-file-fallback");
    let _ = std::fs::remove_dir_all(&root);
    std::fs::create_dir_all(&root).unwrap();
    let blocked = root.join("blocked");
    std::fs::write(&blocked, b"not a directory").unwrap();
    let fallback = root.join("fallback");
    std::fs::create_dir_all(&fallback).unwrap();

    let file = write_first_writable(&[blocked, fallback.clone()], 4242, "token").unwrap();
    assert_eq!(file.path(), fallback.join("engine.json"));
    let body: Value = serde_json::from_str(&std::fs::read_to_string(file.path()).unwrap()).unwrap();
    assert_eq!(body["port"], json!(4242));
    assert_eq!(body["token"], json!("token"));
    drop(file);

    let _ = std::fs::remove_dir_all(&root);
}

#[test]
fn engine_file_reports_when_no_directory_is_writable() {
    let root = PathBuf::from(env!("CARGO_TARGET_TMPDIR")).join("engine-file-nowhere");
    let _ = std::fs::remove_dir_all(&root);
    std::fs::create_dir_all(&root).unwrap();
    let blocked = root.join("blocked");
    std::fs::write(&blocked, b"not a directory").unwrap();

    let err = write_first_writable(&[blocked.clone()], 1, "t")
        .err()
        .expect("no candidate should be writable");
    assert!(err.contains("cannot write engine.json"), "{err}");
    assert!(err.contains("candidate"), "{err}");
    let _ = std::fs::remove_dir_all(&root);
}
