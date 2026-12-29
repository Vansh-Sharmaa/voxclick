"""Per-run bridge from the streaming planner to an acknowledging client."""

import base64
import math
import uuid
from contextlib import suppress
from io import BytesIO

from PIL import Image
from .. import draw
from ..act.quartz import DryRunBackend
from ..act.executor import Executor, ExecResult
from ..brain.loop import STOPPED_BEFORE_SEND, Brain
from ..brain.steps import STEP_CONTEXT, StepFeed
from ..clock import ActionTiming
from ..commands import (
    COORD_VERBS,
    ELEMENT_REF_VERBS,
    GUIDE_VERBS,
    MUTATING,
    Command,
    describe_command,
    element_describe,
    parse_line,
)
from ..elements import _clean_text
from ..act.keys import normalize_key
from ..safety.gate import MODIFIER_KEYS, SafetyGate, _unside
from ..tasks.routines import Recording


def target(cmd, frame):
    if cmd.verb in ELEMENT_REF_VERBS:
        el = cmd.args["element"]
        return dict(x=el["x"] + el["w"] // 2, y=el["y"] + el["h"] // 2, display=frame.meta.get("display", 0))
    if cmd.verb not in COORD_VERBS:
        return None
    a = cmd.args
    return dict(
        x=a.get("x", a.get("x1")),
        y=a.get("y", a.get("y1")),
        display=frame.meta.get("display", 0),
    )


def observation_id(frame):
    """Stable identity of one observation, matching the client's obs-<seq>."""
    if frame is None:
        return None
    return getattr(frame, "observation_id", "") or f"obs-{frame.seq}"


def scene_revision(frame):
    if frame is None:
        return 0
    return int(getattr(frame, "scene_revision", 0) or 0)


def target_rect(cmd, frame):
    """The exact rectangle a line acts on, in frame pixels."""
    if cmd.verb in ELEMENT_REF_VERBS:
        el = cmd.args.get("element")
        if isinstance(el, dict) and all(isinstance(el.get(k), (int, float)) for k in ("x", "y", "w", "h")):
            return dict(x=el["x"], y=el["y"], w=el["w"], h=el["h"])
        return None
    if cmd.verb not in COORD_VERBS:
        return None
    a = cmd.args
    try:
        if cmd.verb == "drag":
            x1, y1 = float(a["x1"]), float(a["y1"])
            x2, y2 = float(a.get("x2", x1)), float(a.get("y2", y1))
        else:
            x1, y1 = float(a.get("x", a.get("x1"))), float(a.get("y", a.get("y1")))
            x2, y2 = x1 + 1.0, y1 + 1.0
    except (TypeError, ValueError):
        return None
    return dict(x=min(x1, x2), y=min(y1, y2), w=max(abs(x2 - x1), 1.0), h=max(abs(y2 - y1), 1.0))


def binding_label(cmd, verdict):
    """The exact target label the user is shown and binds their approval to."""
    reason = getattr(verdict, "reason", "") or ""
    if reason.startswith("target is "):
        return reason.removeprefix("target is ")
    if reason.startswith("the focused element"):
        return reason
    el = cmd.args.get("element")
    if isinstance(el, dict):
        return element_describe(el)
    return None


def _same_element(planned, current):
    if planned.get("role") != current.get("role"):
        return False
    for k in ("title", "label", "placeholder", "id"):
        if (planned.get(k) or None) != (current.get(k) or None):
            return False
    for k in ("x", "y", "w", "h"):
        try:
            if abs(float(planned.get(k, 0)) - float(current.get(k, 0))) > 1:
                return False
        except (TypeError, ValueError):
            return False
    return True


def _region_changed(frame, latest, rect):
    """Whether the bound rectangle's pixels differ between two frames."""
    try:
        if (frame.width, frame.height, frame.meta.get("display")) != (
            latest.width,
            latest.height,
            latest.meta.get("display"),
        ):
            return True
        if frame.jpeg == latest.jpeg:
            return False
        if not isinstance(rect, dict):
            return True
        x, y = float(rect.get("x", 0)), float(rect.get("y", 0))
        w, h = float(rect.get("w", 1)), float(rect.get("h", 1))
        box = (
            max(0, int(round(x)) - 8),
            max(0, int(round(y)) - 8),
            max(1, int(round(x + w)) + 8),
            max(1, int(round(y + h)) + 8),
        )
        if box[2] <= box[0] or box[3] <= box[1]:
            return True

        def pixels(f):
            with Image.open(BytesIO(f.jpeg)) as im:
                return im.crop(box).tobytes()

        return pixels(frame) != pixels(latest)
    except Exception:
        return True  # an unreadable frame fails closed


def binding_stale(cmd, frame, latest, binding, elements=None):
    """Re-validate an approved target against the live scene before acting."""
    if frame is None or not isinstance(binding, dict):
        return True
    if binding.get("observation_id") not in (None, observation_id(frame)):
        return True
    if binding.get("scene_revision") is not None and binding.get("scene_revision") != scene_revision(frame):
        return True
    if latest is not None and latest.seq < frame.seq:
        return True
    bound_target = binding.get("target")
    if bound_target is not None:
        current = target(cmd, frame)
        if not current:
            return True
        try:
            if abs(float(current["x"]) - float(bound_target["x"])) > 0.5 or abs(
                float(current["y"]) - float(bound_target["y"])
            ) > 0.5:
                return True
        except (KeyError, TypeError, ValueError):
            return True
        if "display" in bound_target and current.get("display") != bound_target.get("display"):
            return True
    bound_rect = binding.get("target_rect")
    if bound_rect is not None:
        rect = target_rect(cmd, frame)
        if not rect:
            return True
        try:
            if any(abs(float(rect[k]) - float(bound_rect[k])) > 0.5 for k in ("x", "y", "w", "h")):
                return True
        except (KeyError, TypeError, ValueError):
            return True
    if cmd.verb in ELEMENT_REF_VERBS and elements is not None and getattr(elements, "latest", None) is not None:
        planned = cmd.args.get("element")
        current = elements.latest.get(cmd.args.get("el"))
        if not isinstance(planned, dict) or current is None or not _same_element(planned, current):
            return True
    latest = latest or frame
    if latest is not frame:
        if (frame.width, frame.height, frame.meta.get("display")) != (
            latest.width,
            latest.height,
            latest.meta.get("display"),
        ):
            return True
        if latest.jpeg != frame.jpeg:
            rect = bound_rect or (
                {**bound_target, "w": 1, "h": 1} if isinstance(bound_target, dict) else None
            )
            if rect is None or _region_changed(frame, latest, rect):
                return True
    return False


CLIPBOARD_NOTICE = "I copied a picture to your clipboard. It replaced what you had copied before."


def crop_png(frame, a):
    """`copy X Y W H`: that region of `frame` as a base64 PNG with its size,
    clipped to the frame, or None when nothing of it is inside."""
    try:
        img = Image.open(BytesIO(frame.jpeg))
        box = (max(0, a["x"]), max(0, a["y"]), min(img.width, a["x"] + a["w"]), min(img.height, a["y"] + a["h"]))
        if box[2] - box[0] < 2 or box[3] - box[1] < 2:
            return None
        crop = img.crop(box).convert("RGB")
        buf = BytesIO()
        crop.save(buf, "PNG")
    except Exception:
        return None
    return dict(png=base64.b64encode(buf.getvalue()).decode("ascii"), width=crop.width, height=crop.height)


def stale(cmd, frame, latest, now):
    if latest is not None and latest.seq < frame.seq:
        return True  # an older frame cannot validate a newer plan
    if cmd.verb in ELEMENT_REF_VERBS:
        return False  # the client re-reads the element itself before acting
    point = target(cmd, frame)
    if not point or latest is frame or now - frame.t <= 1.5:
        return False
    if (frame.width, frame.height, frame.meta.get("display")) != (
        latest.width,
        latest.height,
        latest.meta.get("display"),
    ):
        return True
    if frame.jpeg == latest.jpeg:
        return False
    x, y = point["x"], point["y"]
    u, v = cmd.args.get("x2", x), cmd.args.get("y2", y)
    box = (min(x, u) - 8, min(y, v) - 8, max(x, u) + 9, max(y, v) + 9)

    def pixels(f):
        with Image.open(BytesIO(f.jpeg)) as im:
            return im.crop(box).tobytes()

    return pixels(frame) != pixels(latest)


def _reported_name(name: str) -> str:
    """A client's held-key name as the gate names it: mouse_left -> mouse,
    ctrl -> control, alt -> option, win -> cmd, rightctrl -> control. A name
    normalize_key does not know stays as sent, lowercased."""
    k = name.strip().lower()
    if k.startswith("mouse"):
        return "mouse"
    return _unside(normalize_key(k) or k)


class WireGate(SafetyGate):
    def __init__(self, session, decider):
        self.s = session
        cfg = session.cfg
        live = session.mode != "dry-run"
        super().__init__(
            decider,
            live=live,
            confirm=self.ask,
            threshold=cfg.risk_threshold,
            timeout_s=cfg.risk_timeout_s,
            # risk_check = "off" only applies to dry runs. In background and
            # drive mode, sends, deletes, purchases, payments and credentials
            # are always risk-checked, whatever the config file says; they ask
            # first unless the user turned confirmations off in the app.
            mode=cfg.risk_check if not live else "mutating",
            confirmations=getattr(session, "confirmations", True),
            approval_mode=getattr(session, "approval_mode", "smart"),
            platform=getattr(session, "platform", None),
            fast_path=cfg.risk_fast_path,
        )

        self.held = session.held

    def reported_held(self) -> set[str]:
        """Keys the client says are down (client.state `held`), named as the
        gate names them (mouse_left is the mouse). The Windows and Linux
        clients send ctrl, alt and win, the gate's rules say control, option
        and cmd, so each name goes through normalize_key and loses its side
        (rightctrl is control). A report the gate cannot read counts as every
        modifier held."""
        names = self.s.state.get("held") or []
        if not isinstance(names, list) or not all(isinstance(k, str) for k in names):
            return set(MODIFIER_KEYS)
        return {_reported_name(k) for k in names}

    # The gate's own held set holds only keys it approved; the client
    # reports what is really down. After a desync (a reconnect with cmd
    # still down, the set cleared on Paused or Listening) either can miss a
    # key, so a key either one holds counts: `press delete` under a reported
    # cmd asks like `press cmd+delete`.
    def held_keys(self, held=()):
        return super().held_keys(set(held) | self.reported_held())

    def mouse_held(self, held=()):
        return super().mouse_held(set(held) | self.reported_held())

    async def ask(self, cmd, verdict):
        s = self.s
        key = uuid.uuid4().hex
        cmd_id = s.cmd_id
        frame = getattr(s, "dispatch_frame", None) or s.ring.newest()
        binding = None
        if frame is not None:
            binding = {
                "cmd_id": cmd_id,
                "observation_id": observation_id(frame),
                "scene_revision": scene_revision(frame),
            }
            if point := target(cmd, frame):
                binding["target"] = point
            if rect := target_rect(cmd, frame):
                binding["target_rect"] = rect
            if label := binding_label(cmd, verdict):
                binding["target_label"] = label
        await s.label("Waiting for you")
        # A floor on the target names what the line lands on: `press space
        # (button "Delete selected")`, `press #2 (button "OK" in dialog ...)`.
        target_text = (
            verdict.reason.removeprefix("target is ")
            if verdict.reason.startswith("target is ")
            else (verdict.reason if verdict.reason.startswith("the focused element") else "")
        )
        what = f"{cmd.raw} ({target_text})" if target_text else describe_command(cmd)
        s.active_confirm = {"id": key, "summary": what, "binding": binding}
        request = dict(
            confirm_id=key,
            cmd_id=cmd_id,
            summary=what + (" (held: " + ", ".join(sorted(self.held)) + ")" if self.held else ""),
            countdown_s=60,
        )
        if binding:
            request.update(
                {
                    k: binding[k]
                    for k in (
                        "observation_id",
                        "scene_revision",
                        "target",
                        "target_rect",
                        "target_label",
                    )
                    if k in binding
                }
            )
        try:
            await s.emit("say", text=f"Approve {what}? Say yes or no.")
            approved = await s.request(key, "confirm.request", 60, **request)
        finally:
            if isinstance(getattr(s, "active_confirm", None), dict) and s.active_confirm.get("id") == key:
                s.active_confirm = None
        if s.telemetry:
            # The one record of an answer: the dashboard's approvals list and
            # the run log both read it, so a "no answer" is visible too.
            with suppress(Exception):
                s.telemetry.event(
                    "approval_decision",
                    summary=what,
                    cmd=cmd.raw,
                    approved=None if approved is None else bool(approved),
                )
        if approved is None:
            await s.emit("say", text="No answer; cancelled.")
        if approved is True and binding is not None and cmd_id:
            bindings = getattr(s, "approval_bindings", None)
            if bindings is not None:
                bindings[cmd_id] = binding
        await s.label("Working")
        return approved is True

    async def finalize(self, cmd, v):
        v = self.ordered_verdict(cmd, v)
        s = self.s
        await s.emit(
            "computer.safety.finished",
            cmd_id=s.cmd_id,
            outcome="block" if v.action == "deny" else v.action,
            risk=v.risk,
            reason=v.reason,
        )
        return await super().finalize(cmd, v)


class DryRunOnly(ValueError):
    """A scripted (fake:) planner asked to act outside dry-run."""

    MESSAGE = (
        "The Demo model is scripted and runs in dry-run only. "
        "Switch to Dry-run, or pick a real model for Background or Drive."
    )

    def __init__(self, message: str = MESSAGE):
        super().__init__(message)


# How the apps name each keyed vendor (Settings > Models).
VENDOR_NAMES = {
    "openrouter": "OpenRouter",
    "openai": "OpenAI",
    "anthropic": "Anthropic",
    "gemini": "Gemini",
    "deepseek": "DeepSeek",
    "vercel": "Vercel AI Gateway",
    "typesafe": "Typesafe",
}


class MissingKey(ValueError):
    """The chosen model needs an API key that is not set (code `missing_key`).

    The message leads with "No key for <provider>." so it survives the Mac
    overlay's 40 characters."""

    def __init__(self, vendor: str, env: str):
        self.vendor, self.env = vendor, env
        name = VENDOR_NAMES.get(vendor, vendor)
        super().__init__(f"No key for {name}. Add it in Settings > Models, or set {env}.")


SCRIPTED_VENDORS = {"fake"}


def scripted(spec: str | None) -> bool:
    """True for providers that replay a fixed script instead of looking at the screen."""
    return (spec or "").partition(":")[0].strip().lower() in SCRIPTED_VENDORS


class WireSink(Executor):
    def __init__(self, session, scripted=False):
        super().__init__(DryRunBackend(), session.clock)
        self.s = session
        # Set when a scripted planner drives this sink: its lines never leave dry-run.
        self.scripted = scripted
        self.clipboard_said = False
        # Labelled steps for the client's live activity feed.
        self.steps = StepFeed()
        # The brain's stop check (SessionBrain sets it): asked again after the
        # last await before a line is posted.
        self.stopping = lambda: False

    async def _emit_step(self, cmd, frame=None):
        """Publish one labelled step; never let a feed failure break a task."""
        try:
            context = STEP_CONTEXT.get()
            if context is not None:
                # A plan worker owns this step's running/done lifecycle.
                context["cmd_id"] = self.s.cmd_id
                return
            task_id = getattr(getattr(self.s, "current", None), "id", None)
            state = getattr(self.s, "state", None)
            front = state.get("frontmost_app") if isinstance(state, dict) else None
            saw_parts = []
            if isinstance(front, str) and front:
                saw_parts.append(front)
            if frame is not None:
                saw_parts.append(f"screen {frame.width}x{frame.height}")
            step = self.steps.add(
                cmd, self.s.cmd_id, task_id=task_id, saw=" · ".join(saw_parts)
            )
            await self.s.emit("step", **step.as_dict())
        except Exception:
            pass

    async def begin_plan_step(self, cmd=None, *, label="", verb="", line="", **meta):
        """Emit a running plan step before its command is posted."""
        try:
            if cmd is not None:
                meta.setdefault("task_id", getattr(getattr(self.s, "current", None), "id", None))
                step = self.steps.start(cmd, 0, **meta)
            else:
                meta.setdefault("task_id", getattr(getattr(self.s, "current", None), "id", None))
                step = self.steps.start_label(label, verb, line, **meta)
            await self.s.emit("step", **step.as_dict())
            return step
        except Exception:
            return None

    async def finish_plan_step(self, step, *, cmd_id=0, status="done", duration_ms=None, error=""):
        """Finish a plan step with its timing, id and outcome."""
        if step is None:
            return
        try:
            self.steps.update(
                step, cmd_id=cmd_id, status=status, duration_ms=duration_ms, error=error or ""
            )
            await self.s.emit("step", **step.as_dict())
        except Exception:
            pass

    async def execute(self, cmd, frame):
        s = self.s
        if self.scripted and not s.scripted_ok(s.mode):
            return ExecResult(cmd, error="dry_run_only")
        if s.mode == "guide" and cmd.verb not in GUIDE_VERBS:
            # The brain refuses these first; this holds even if a caller skips it.
            return ExecResult(cmd, error="guide_mode: Guide never acts")
        if cmd.verb == "say":
            await s.emit_say_with_result(cmd.args["text"])
        if cmd.verb in ("answer", "el_answer"):
            # The answer card is drawn by the GUI's overlay. The line itself is
            # still acknowledged by the client as a no-op, so the brain gets a
            # clean result instead of an unknown-verb error.
            text = cmd.args.get("text") or ""
            if text:
                await s.emit(
                    "ink.draw",
                    shape="answer",
                    params={"text": text},
                    color="#60a5fa",
                    ttl_ms=0,
                )
        if cmd.verb == "task":
            await s.publish_tasks()
        if s.local:
            s.sent_cmd_id = s.cmd_id  # runs here, in the brain: not withdrawn
            res = await super().execute(cmd, frame)
            if res.error is None:
                await self._emit_step(cmd, frame)
            if cmd.verb == "scroll" and res.error is None:
                s.last_scroll = (s.clock.now(), cmd.args["dx"], cmd.args["dy"])
            return res
        s.validate_mode(s.mode)
        binding = getattr(s, "approval_bindings", {}).pop(s.cmd_id, None)
        if binding is not None and binding_stale(cmd, frame, s.ring.newest(), binding, s.elements):
            return ExecResult(cmd, error="stale_target")
        if stale(cmd, frame, s.ring.newest(), s.clock.now()):
            return ExecResult(cmd, error="stale_target")
        if cmd.verb == "inspect":
            await s.emit("ink.draw", shape="rect", params=cmd.args, color="#4285ff", ttl_ms=1200)
        item = dict(
            cmd_id=s.cmd_id,
            line=cmd.raw,
            seq=frame.seq,
            frame_seq=frame.seq,
            mode=s.mode,
            observation_id=observation_id(frame),
            scene_revision=scene_revision(frame),
        )
        if point := target(cmd, frame):
            item["target"] = point
        if cmd.verb == "copy":
            # The picture is cut from the frame the model looked at, so it is
            # exactly what it asked for and nothing the client did not send.
            image = crop_png(frame, cmd.args)
            if image is None:
                return ExecResult(cmd, error="bad_command: nothing to copy in that region")
            item["image"] = image
        if cmd.verb in ELEMENT_REF_VERBS:
            if cmd.args.get("table") is None:
                return ExecResult(cmd, error="no element table")
            # The client resolves #N in this table and re-reads the element.
            item["element"] = dict(table=cmd.args["table"], n=cmd.args["el"])
            if cmd.args.get("ax_only"):
                # The line took the gate's fast path: no click or keys at the
                # element's centre if AX focus fails (ax_focus_failed).
                item["ax_only"] = True
        decided = s.clock.now()
        await s.label("Working")
        if self.stopping():
            # A stop or interrupt landed while the label went out: post nothing.
            return ExecResult(cmd, error=STOPPED_BEFORE_SEND)
        s.sent_cmd_id = s.cmd_id
        reply = await s.request(
            s.cmd_id,
            "computer.commands",
            getattr(getattr(s, "cfg", None), "action_timeout_s", 8.0),
            cmds=[item],
        )
        if not reply or reply.get("ok") is not True:
            return ExecResult(cmd, error=(reply or {}).get("error") or "no acknowledgement")
        await self._emit_step(cmd, frame)
        if cmd.verb in MUTATING:
            acked = s.clock.now()
            s.acted.append((acked, cmd.verb, cmd.raw))
            s.action_times.append(
                dict(
                    line=cmd.raw,
                    frame_t=frame.t,
                    decided_t=decided,
                    posted_t=client_to_session(reply.get("at"), s.ring.newest()),
                    acked_t=acked,
                )
            )
        if cmd.verb == "copy" and s.mode != "dry-run" and not self.clipboard_said:
            # The picture replaced whatever the user had copied: say so, once per task.
            self.clipboard_said = True
            await s.emit("say", text=CLIPBOARD_NOTICE)
        if cmd.verb == "scroll":  # "again" / "a little more" repeat it (instant.py)
            s.last_scroll = (s.clock.now(), cmd.args["dx"], cmd.args["dy"])
        at = reply.get("at")
        client_t = (
            float(at) if isinstance(at, (int, float)) and not isinstance(at, bool) and math.isfinite(at) else None
        )
        return ExecResult(cmd, posted_t=s.clock.now(), posted_client_t=client_t)


# Client refusals the planner can work around. Nothing was posted for any of
# them, so another turn is safe. A safety denial, a failed post or anything
# unknown still stops the task, and so does every refusal in Drive mode, where
# the real pointer and keyboard are in play.
RECOVERY_HINTS = {
    "no_target_app": 'no app is receiving input yet. Write open "App name" for the app you need, or click '
    "inside one of its windows first; system-wide shortcuts such as Spotlight do not work here.",
    "open_not_found": "no app, file, folder or address with that name is installed on this computer. Try the "
    "installed name (or the closest name if one was suggested), or tell the user with say that you could not find it.",
    "off_target_app": "this session is limited to one app, so another app or a folder cannot be opened. Do the "
    "task inside the shared app, or tell the user with say what you need them to share.",
    "element_disabled": "that element is disabled right now. Look at the screenshot for what must happen first.",
    "off_target_element": "that element is not in the app you are working in. Use the elements listed this turn.",
    "background_focus": "focusing that element would bring its app to the front, which Background mode never "
    "does. Click it by its position, or type into it with type #N; if it really needs focus, say so with say "
    "and ask the user to switch to Drive mode.",
}
MAX_RECOVERIES = 2  # refusals in a row before the task stops
FOCUS_REPORT_LAG_S = 1.2  # a client.state this long after a focus move reflects it


def _cmd_serial(cmd_id) -> int:
    """c_000000000012 -> 12; 0 for anything else (no command run yet)."""
    if isinstance(cmd_id, str) and cmd_id.startswith("c_") and cmd_id[2:].isdigit() and len(cmd_id) <= 24:
        return int(cmd_id[2:])
    return 0


def recoverable(error, mode):
    """The planner hint for a client refusal it may recover from, else None."""
    if not isinstance(error, str) or mode not in ("background", "dry-run"):
        return None
    return RECOVERY_HINTS.get(error.split(":")[0].strip())


def client_to_session(at, frame):
    """A client-clock time on the session clock, offset by the newest frame
    (its client timestamp vs when it reached the brain; on loopback the
    upload time, a few ms, is the error). None without both."""
    client_ts = frame.meta.get("client_ts") if frame is not None else None
    if not isinstance(at, (int, float)) or not isinstance(client_ts, (int, float)):
        return None
    return at + (frame.t - client_ts)


class SessionBrain(Brain):
    recording: Recording | None = None
    _recoveries = 0
    stops_on_refused_line = False  # _dispatch below stops or recovers on each line

    def __init__(self, *args, **kwargs):
        super().__init__(*args, **kwargs)
        if isinstance(self.executor, WireSink):
            self.executor.stopping = self._stopping

    def frontmost_app(self):
        """The client's last report (client.state); None in Private mode when
        another app is in front, or before the first report."""
        name = self.executor.s.state.get("frontmost_app")
        return name if isinstance(name, str) else None

    def notes_app(self):
        """The target app when the session has one (input goes only there),
        else the app the client reports in front."""
        return self.executor.s.target_app or self.frontmost_app()

    def _note_focus_moved(self):
        # Kept on the session, not this brain: each task (and each Insert)
        # gets a new brain, and the client's report may predate any of them.
        super()._note_focus_moved()
        s = self.executor.s
        s.focus_moved_t = self._focus_moved_t
        s.focus_moved_serial = s.serial

    def client_focus(self):
        """The focused element of the target app (the frontmost app without
        one) from the client's last client.state `ax_focus`: {role, title,
        context?}, where context is the title and text of the dialog around
        it. Untrusted app text, read only by the safety gate.

        None when the report may predate the last line that moved focus.
        `after_cmd` names the last command the client had run when it started
        reading focus; a focus-moving line with a later id makes the report
        stale however recently it arrived (a slow read reports old focus).
        A report without `after_cmd` counts only before any line moved focus.
        Also, a report counts only once it arrived FOCUS_REPORT_LAG_S after
        that line ran."""
        s = self.executor.s
        if getattr(s, "state_t", 0.0) < getattr(s, "focus_moved_t", 0.0) + FOCUS_REPORT_LAG_S:
            return None
        f = s.state.get("ax_focus")
        if not isinstance(f, dict):
            return None
        after = _cmd_serial(f.get("after_cmd"))
        if after < getattr(s, "focus_moved_serial", 0) or after > s.serial:
            # Older than the last focus move, or naming a command this
            # session never sent (c_999999999999): not a report to trust.
            return None
        role, title, context = (_clean_text(f.get(k)) for k in ("role", "title", "context"))
        if not role:
            return None
        el = {"role": role[:64]}
        if title:
            el["title"] = title
        if context:
            el["dialog"] = context
        return el

    async def _dispatch(self, cmd, timing, frame, assessment=None, plan=None):
        if cmd.verb == "point" or self.refuses(cmd):
            # Not sent to the client: the pointer lane returns lines, and each
            # one comes back through this method (cmd id, gate, client ack).
            # Guide mode refuses acting lines before they get a command id.
            return await Brain._dispatch(self, cmd, timing, frame, assessment, plan)
        s = self.executor.s
        if (self.interrupted.is_set() or self.killswitch.stopped) and not self._releasing:
            self._not_run(cmd)
            if assessment:
                assessment.cancel()
            return
        if self.refuses_draw(cmd, timing, assessment):
            return  # over a limit or not drawable on this client: no command id, the run goes on
        if self.skips_past_stroke_limit(cmd, timing, assessment):
            return  # past this turn's mouse-drawing limit: no command id, the run goes on next turn
        if not s.local:
            self.executor.held.keys = list(s.state.get("held", []))
        s.serial += 1
        s.cmd_id = f"c_{s.serial:012d}"
        s.dispatch_frame = frame
        # Where the line will act, so the overlay can fly there while the gate
        # decides (feedback only: nothing is posted before the gate allows it,
        # and a denied or stopped line never reaches the client).
        preview = target(cmd, frame) if cmd.verb in MUTATING and cmd.verb != "copy" and s.mode != "guide" else None
        cmd_id = s.cmd_id
        if preview:
            await s.emit("computer.safety.started", cmd_id=cmd_id, target=preview, frame_seq=frame.seq)
        else:
            await s.emit("computer.safety.started", cmd_id=cmd_id)
        try:
            await super()._dispatch(cmd, timing, frame, assessment, plan)
        finally:
            if preview and s.sent_cmd_id != cmd_id:
                # It showed where it would act but never went out (blocked,
                # declined, stale target, repeat guard, stopped): the client
                # takes the overlay back instead of leaving it on that target.
                with suppress(Exception):
                    await s.emit("computer.safety.finished", cmd_id=cmd_id, withdrawn=True)
        timing.extra["cmd_id"] = cmd_id
        await self.report(timing)
        if timing.extra.get("repeat_skipped") or timing.extra.get("skipped"):
            # The repeat guard skipped it, or a stop landed while it was gated
            # and it was never sent: the stop or interrupt already in force
            # decides what happens next.
            return
        error = timing.extra.get("error")
        if error and cmd.verb in draw.ALL_DRAW_VERBS:
            # A drawing the client could not show (over a password field, too
            # many on screen, drawing paused): the model gets the feedback
            # line, nothing was acted on, the run goes on.
            return
        if error or timing.extra.get("verdict") == "deny":
            self._done_summary = None
            # A previous click may have succeeded. Its screen cannot verify the refused step.
            self._refused_turn = True
            self.interrupt("command rejected")
            if error == "stale_target":
                if not await s.ring.wait_for(lambda f: f.seq > frame.seq, 5):
                    self.killswitch.trigger("no fresh frame")
            elif (hint := recoverable(error, s.mode)) and self._recoveries < MAX_RECOVERIES:
                # The client refused the line and posted nothing: tell the
                # planner why and let it try another way on the next turn.
                self._recoveries += 1
                self.feedback.append(f"{cmd.raw} did not run ({error.split(':')[0]}): {hint}")
            else:
                self.killswitch.trigger("command failed or denied")
        elif cmd.verb == "note":
            await s.publish_tasks()
        elif cmd.verb in MUTATING:
            self._recoveries = 0
            if self.recording is not None and timing.extra.get("verdict") in ("allow", "confirm"):
                hit = None
                if cmd.verb in COORD_VERBS:
                    x, y = ("x1", "y1") if cmd.verb == "drag" else ("x", "y")
                    hit = self._hit(cmd.args[x], cmd.args[y])
                self.recording.acknowledge(cmd, hit)

    async def report(self, timing):
        c = timing.clocks()
        await self.executor.s.emit(
            "clock.report",
            cmd_id=timing.extra["cmd_id"],
            obs=c["observation"],
            net=c["transport"],
            inf=c["inference"],
            line=c["line"],
            disp=c["dispatch"],
            app=c["app_response"],
            fb=c["feedback"],
        )

    async def report_updates(self):
        """Re-send clocks that gained app response or feedback since."""
        for t in self.timings:
            if t.app_response_t is not None and t.extra.get("reported") != (
                t.app_response_t,
                t.feedback_t,
            ):
                await self.report(t)
                t.extra["reported"] = (t.app_response_t, t.feedback_t)

    async def _turn(self, turn):
        result = await super()._turn(turn)
        await self.report_updates()
        return result

    async def run(self, task):
        result = await super().run(task)
        await self.report_updates()
        return result

    async def raw(self, lines):
        frame = self.ring.newest()
        if not frame or not lines:
            raise ValueError("need a frame and at least one command")
        table = self.elements.for_frame(frame.width, frame.height) if self.elements else None
        commands = [parse_line(line, width=frame.width, height=frame.height, elements=table) for line in lines]
        if any(not isinstance(c, Command) or "\n" in line or "\r" in line for c, line in zip(commands, lines)):
            raise ValueError("invalid command batch")
        self.task = "Direct commands"
        try:
            for i, cmd in enumerate(commands, 1):
                t = self.clock.now()
                await self._dispatch(cmd, ActionTiming(1, i, cmd.raw, frame.t, t, t, t, t), frame)
                last = self.timings[-1].extra
                if self.interrupted.is_set() or last["verdict"] == "deny" and not last.get("soft"):
                    break
        finally:
            # MCP act, Live act and Insert end here, and the caller then goes
            # back to Listening: never leave the mouse button down.
            await self._let_go_bounded("direct commands ended")
        return self.confirmed

    async def _release_after_stalled_move(self):
        """The move back stalled: send `release mouse` without waiting for
        its acknowledgement. The client runs lines in order, so the button
        goes up after the move, where it went down."""
        s = self.executor.s
        frame = self.ring.newest()
        if s.local or frame is None:
            return
        s.serial += 1
        s.cmd_id = f"c_{s.serial:012d}"
        item = dict(cmd_id=s.cmd_id, line="release mouse", seq=frame.seq, frame_seq=frame.seq, mode=s.mode)
        await s.emit("computer.commands", cmds=[item])
