"""Lesson-driven 3D explanations — the "explain how X works" path.

This is not a fixed-model picker. When somebody asks how something works,
VoxClick opens a small animated 3D stage beside them and teaches the answer
one spoken sentence at a time. Each sentence owns a few silent *stage lines*
that build or change the model at the exact moment that sentence begins.

A reply therefore has two kinds of lines:

    TITLE Electric motor
    ADD magnet north pole=N at=-2.2,0
    A motor starts with two magnets facing each other.
    ADD loop coil at=0,0
    ...

The LLM writes these while the first sentences are already being spoken.
:class:`LessonParser` splits the stream into :class:`LessonBeat` units, and the
loopback stage applies one beat's lines as its matching sentence is spoken.

Also holds:

* :class:`LessonBook` — a small set of hand-checked worked lessons used for
  instant exact-match playback and as style examples for the model.
* :class:`ExplainIntent` — decides whether a request wants an explanation
  rather than a desktop action. "How do I change dark mode?" must never land
  here.
* :class:`LessonControl` / :class:`LessonFollowUp` — voice control of a running
  lesson and follow-up questions that modify the existing model instead of
  starting over.
"""

from __future__ import annotations

import re
from dataclasses import dataclass, field
from pathlib import Path

STAGE_LINE = re.compile(
    r"^[\s\-*•\[]*(ADD|SET|REMOVE|LOOK|SWAP|CLEAR|TITLE|POINT|OUT|APART|TOGETHER|OPEN|GLASS)\b"
)
_POINT_RE = re.compile(r"^POINT\s+(.{1,120})$")
_LOST_VERB = re.compile(r"^[(\[]?\d{1,4}\s*,\s*\d{1,4}[)\]]?[\s:]+[A-Z]")
_FILLER_TAGS = re.compile(r"\[[A-Z]+(?::[^\]]*)?\]")
_MARKDOWN = re.compile(r"^\s*(?:[-*•]|\d+[.)])\s+")
_EMPHASIS = re.compile(r"[*_`#]+")


@dataclass(frozen=True)
class LessonBeat:
    """Silent stage changes plus the one sentence spoken with them."""

    lines: tuple[str, ...] = ()
    say: str = ""


@dataclass
class LessonPiece:
    kind: str  # "stage" | "say"
    text: str


class LessonParser:
    """Incrementally split a streamed lesson into stage lines and sentences."""

    def __init__(self) -> None:
        self._line = ""
        self._stage_run = 0
        self._last_lines: list[str] = []
        self.is_stuck = False

    @staticmethod
    def is_stage(line: str) -> bool:
        return bool(STAGE_LINE.match(line.strip()))

    @staticmethod
    def spoken(line: str) -> str:
        text = _EMPHASIS.sub("", line)
        text = _FILLER_TAGS.sub("", text)
        text = _MARKDOWN.sub("", text)
        return " ".join(text.split())

    def append(self, text: str) -> list[LessonPiece]:
        out: list[LessonPiece] = []
        for ch in text or "":
            if ch in "\r\n":
                out += self._finish_line()
            else:
                self._line += ch
        if self.is_stuck:
            return [p for p in out if p.kind == "say"]
        return out

    def flush(self) -> list[LessonPiece]:
        return self._finish_line()

    def _finish_line(self) -> list[LessonPiece]:
        line = self._line
        self._line = ""
        text = line.strip()
        if _LOST_VERB.match(text):
            text = "POINT " + text
        if not text or text.startswith("```"):
            return []
        if self.is_stage(text):
            self._stage_run += 1
            self._last_lines.append(text)
            if len(self._last_lines) > 12:
                self._last_lines.pop(0)
            if self._stage_run > 24 or (len(self._last_lines) == 12 and len(set(self._last_lines)) <= 6):
                self.is_stuck = True
                return []
            # "POINT 300,220 Look at this" is both a stage action and a sentence.
            m = _POINT_RE.match(text)
            if m:
                self._stage_run, self._last_lines = 0, []
                return [LessonPiece("stage", "POINT " + m.group(1)), LessonPiece("say", self.spoken(m.group(2)))]
            return [LessonPiece("stage", text)]
        said = self.spoken(text)
        if not any(c.isalpha() for c in said):
            return []
        self._stage_run = 0
        self._last_lines = []
        return [LessonPiece("say", said)]

    @classmethod
    def beats(cls, script: str) -> list[LessonBeat]:
        parser = cls()
        lines: list[str] = []
        out: list[LessonBeat] = []
        for piece in parser.append(script) + parser.flush():
            if piece.kind == "stage":
                lines.append(piece.text)
            else:
                out.append(LessonBeat(tuple(lines), piece.text))
                lines = []
        if lines:
            out.append(LessonBeat(tuple(lines), ""))
        return out


@dataclass(frozen=True)
class WorkedLesson:
    keys: frozenset[str]
    vague: frozenset[str]
    question: str
    script: str


class LessonBook:
    """Worked lessons: `### keywords | question` followed by script lines."""

    _FILLER = frozenset(
        "how do does did is are was what whats why where work works working exactly actually really basically "
        "a an the to of in on it its me us my i you explain show tell teach about please hey can could would "
        "want understand know like and so this that there let see model machine 3d s ok okay happen happens "
        "come comes from called thing something simply quickly again for concept idea um uh just".split()
    )

    def __init__(self, text: str = "") -> None:
        self.lessons: list[WorkedLesson] = []
        for part in ("\n" + (text or "")).split("\n### ")[1:]:
            head, sep, body = part.partition("\n")
            if not sep or "|" not in head:
                continue
            raw_keys, question = (x.strip() for x in head.split("|", 1))
            keys: set[str] = set()
            vague: set[str] = set()
            for word in raw_keys.split():
                stem = self.stem(word.lstrip("~").replace("’", "'"))
                if not stem:
                    continue
                keys.add(stem)
                if word.startswith("~"):
                    vague.add(stem)
            self.lessons.append(
                WorkedLesson(frozenset(keys), frozenset(vague), question, body.strip())
            )

    @classmethod
    def stem(cls, word: str) -> str:
        w = word.lower()
        if w.endswith("'s"):
            w = w[:-2]
        if len(w) <= 3:
            return w
        if w.endswith("ies"):
            return w[:-3] + "y"
        if w.endswith(("ss", "us", "is")):
            return w
        if w.endswith("s"):
            return w[:-1]
        return w

    @classmethod
    def topic_words(cls, text: str) -> set[str]:
        words = re.split(r"[^a-z0-9'’]+", (text or "").lower())
        return {
            cls.stem(w.replace("’", "'"))
            for w in words
            if w and w.replace("’", "'") not in cls._FILLER
        }

    def lesson_for(self, question: str) -> WorkedLesson | None:
        about = self.topic_words(question)
        if not about:
            return None
        for lesson in self.lessons:
            if lesson.keys.issuperset(about) and (
                not about.issubset(lesson.vague) or len(about) > 1
            ):
                return lesson
        # Close wording ("how does a camera lens focus light", "how do batteries
        # store energy"): require real topic overlap, never a single vague word.
        best: tuple[int, WorkedLesson] | None = None
        for lesson in self.lessons:
            shared = lesson.keys & about
            if len(shared) >= 2 and len(shared) >= 0.6 * len(about):
                if best is None or len(shared) > best[0]:
                    best = (len(shared), lesson)
        return best[1] if best is not None else None

    def examples_for(self, question: str) -> list[WorkedLesson]:
        about = self.topic_words(question)
        ranked = [
            (len(lesson.keys & about), -i, lesson)
            for i, lesson in enumerate(self.lessons)
        ]
        best = max(ranked, key=lambda x: (x[0], x[1])) if ranked else None
        if best and best[0] > 0:
            return [best[2]]
        return [
            next((l for l in self.lessons if l.keys & {k}), None)
            for k in ("fridge", "cell")
        ][:2]
        # filtered by caller if None


def lesson_book() -> LessonBook:
    """Load the bundled worked lessons once per process."""
    global _BOOK
    if _BOOK is None:
        for path in (
            Path(__file__).resolve().parents[2] / "assets" / "explainer3d" / "lessons.txt",
            Path(__file__).resolve().parent / "assets" / "explainer3d" / "lessons.txt",
            Path.cwd() / "assets" / "explainer3d" / "lessons.txt",
        ):
            try:
                if path.is_file():
                    _BOOK = LessonBook(path.read_text(encoding="utf-8"))
                    break
            except OSError:
                continue
        if _BOOK is None:
            _BOOK = LessonBook()
    return _BOOK


_BOOK: LessonBook | None = None


class ExplainIntent:
    """Whether a request asks for a conceptual explanation on the 3D stage."""

    _LEAD_IN = (
        "hey ", "hi ", "ok ", "okay ", "so ", "voxclick ", "um ", "uh ", "well ", "and ",
        "please ", "now ", "can you ", "could you ", "would you ", "i want you to ",
        "i want to understand ", "i want to know ", "i'd like to know ",
        "i don't understand ", "tell me ", "do you know ", "but ", "just ", "explain to me ",
    )
    _DEVICE_WORDS = frozenset(
        "i my screen window button tab menu setting settings app page here click shortcut "
        "folder file pc windows desktop taskbar start edge chrome safari email mail "
        "video article error weather today time date screenshot".split()
    )
    _SHOW = re.compile(
        r"\b(?:in 3d|3d model|a model of|as a model|live explanation|show me how .{2,60} works?|"
        r"visuali[sz]e|animate|take apart|what'?s inside)\b",
        re.I,
    )

    @classmethod
    def plain(cls, request: str) -> str:
        text = (request or "").lower().replace("’", "'")
        text = re.sub(r"[?!.,;:\"“”]+", " ", text)
        text = " ".join(text.split())
        while True:
            hit = next((p for p in cls._LEAD_IN if text.startswith(p)), None)
            if not hit:
                break
            text = text[len(hit) :]
        if text.endswith(" please"):
            text = text[:-7]
        return text.strip()

    @classmethod
    def asks_to_show(cls, request: str) -> bool:
        return bool(cls._SHOW.search(cls.plain(request)))

    @classmethod
    def matches(cls, request: str) -> bool:
        text = cls.plain(request)
        words = text.split()
        if not 2 <= len(words) <= 40:
            return False
        if cls.asks_to_show(text):
            return True
        if set(words) & cls._DEVICE_WORDS:
            return False
        if re.match(
            r"^(how|why) (does|do|did|is|are|can|could|was|were) "
            r"(?!you\b|we\b|this$|that$|it$|this work|that work|it work)",
            text,
        ):
            return True
        if re.search(
            r"\bhow (?!this |that |it |do |does |did |is |are |can )"
            r"(?:a |an |the )?.{2,60} (works?|flies|fly|happens?|(?:is|are) made)$",
            text,
        ):
            return True
        if re.match(r"^(explain|teach me)( to me| me)? (?!this\b|that\b|it\b|what this|what that|what it)", text):
            return True
        m = re.match(r"^(what is|what's|what are) (a |an |the )?", text)
        if m:
            rest = text[m.end() :].split(" ")
            return (
                1 <= len(rest) <= 3
                and not any(c.isdigit() for c in text)
                and rest != ["inside"]
                and not (
                    set(rest)
                    & {
                        "this", "that", "these", "those", "it", "new", "best", "your",
                        "his", "her", "their", "name", "up", "going", "happening",
                        "wrong", "next", "capital", "price", "of", "for",
                    }
                )
            )
        return False


class LessonControl:
    """Short spoken or typed commands while a lesson is on screen."""

    @staticmethod
    def match(request: str) -> str | None:
        text = ExplainIntent.plain(request)
        words = text.split()
        if not words or len(words) > 7:
            return None

        def says(pattern: str) -> bool:
            tail = r"(?: (?:it|that|this|the|lesson|window|explanation|again|now|a|bit|little|one|step|more|down|up|there|for|second|moment|minute|thanks|thank|you))*"
            return bool(re.match(r"^(?:" + pattern + r")" + tail + r"$", text))

        if says("close|close it|stop|stop it|that's enough|enough|quit|exit|i'm done|we're done|done|go away|thanks|thank you"):
            return "close"
        if says("pause|wait|hold on|hang on|one moment|freeze"):
            return "pause"
        if says("continue|go on|resume|play|keep going|carry on|unpause|next|go ahead"):
            return "resume"
        if says("start over|from the beginning|from the start|restart|replay|begin again|play again|explain it again|once more"):
            return "restart"
        if says("go back|back|repeat|say that again|repeat that|say it again|what did you say|rewind|come again"):
            return "back"
        if says("slower|slow|slow it|go slower|slow down|too fast|a bit slower|a little slower|not so fast|speak slower|more slowly"):
            return "slower"
        if says("faster|speed|go faster|speed up|too slow|a bit faster|a little faster|quicker|speak faster"):
            return "faster"
        return None


class LessonFollowUp:
    """Whether a phrase while a lesson is open refers to that lesson."""

    _TASKS = frozenset(
        "open launch click type find search send write play turn close quit set remind "
        "scroll press go call copy paste save create delete move download buy switch "
        "enable disable start put".split()
    )
    _ASKS = frozenset(
        "what whats why how which where when who is are does do did can could will would "
        "if but make show add remove double again more less really wait then because "
        "explain i increase decrease give look zoom".split()
    )
    _DEVICE = frozenset(
        "screen window button tab menu settings pc windows desktop taskbar browser "
        "email folder file wallpaper bluetooth".split()
    )

    @staticmethod
    def is_about(request: str, vocabulary: str) -> bool:
        text = ExplainIntent.plain(request)
        words = text.split()
        if not words or len(words) > 40:
            return False
        shared = LessonBook.topic_words(request) & LessonBook.topic_words(vocabulary)
        shared = {w for w in shared if any(c.isalpha() for c in w)}
        if set(words) & LessonFollowUp._DEVICE:
            return False
        first = words[0]
        if first in LessonFollowUp._TASKS:
            return bool(shared)
        if ExplainIntent.matches(request) and not text.startswith("what if"):
            return bool(shared)
        if text.startswith(("how do i ", "how can i ", "where do i ")):
            return bool(shared)
        return first in LessonFollowUp._ASKS or bool(shared)


class TutorPrompt:
    """Prompt shared by every lesson; describes our exact stage grammar."""

    SYSTEM = """You are VoxClick, a friendly tutor. You explain how things work by building a small moving 3D model in a window next to the user while you talk. They hear your words through a voice and watch the model grow.

Your reply is a mix of two kinds of lines:
- Stage lines start with a capital verb (TITLE, ADD, SET, REMOVE, LOOK, SWAP, CLEAR). They are silent. They change the model.
- All other lines are what you say out loud, one short sentence per line.
Write the stage lines FIRST, then the one sentence that talks about them: the stage lines appear when that sentence begins to be spoken.

Stage grammar, one per line, always key=value:
TITLE Short title                         the very first line
ADD kind id at=x,y,z label=Words color=name size=1
SET id key=value                          change a part that is already there
REMOVE id
LOOK front | LOOK top | LOOK side | LOOK all | LOOK id
SWAP id 1 3                               swap bars
CLEAR                                     only when starting a new subject

Coordinates: x is right, y is up, z is toward the viewer. Keep everything within -4 to 4 across and -2.5 to 2.5 up. Parts are about 1 wide, so leave 1.5 or more between centers. Every ADD needs a new, unique id. Colors: yellow, red, cyan, blue, green, magenta, orange, purple, white, grey, black. Labels are one to three words, only on parts the user needs by name.

Kinds and their keys (use ONLY these kinds):
- battery, bulb (glow=0 to 2, pulse=yes), resistor, switch (open=yes), speaker, phone, computer, router, house, person, cloud, tree, eye, airplane
- box (width=2 height=1), ball (stretch=1.5), tube (length=2 radius=0.3), cone, ring, plate, line points=0,0;1,2;3,1
- wire from=id to=id       routes around corners by itself
- circuit parts=id,id,id   connects all wires of one electric loop through these parts in order; battery at the bottom, others at sides and top
- flow along=id,id speed=1 label=Words    little moving balls through wires, coils, loops or layers (electrons, water, blood, data). Or flow from=id to=id
- arrow from=id to=id, or arrow at=x,y dir=up|down|left|right length=1, or arrow from=id toward=id
- magnet pole=N | magnet pole=S, field from=id to=id strength=1
- coil turns=7, loop spin=0.3    a turning loop of wire, as in a motor
- gear teeth=12 speed=1, then gear teeth=24 mesh=id side=right    meshes and turns at the matching speed
- sun size=2.2, planet orbit=id radius=3 speed=1 ring=yes
- wave from=x,y to=x,y height=0.5 length=1.4 speed=1 (kind=sound for compressed air)
- lens (kind=concave), rays through=id focal=2.2
- atom protons=6 electrons=6, molecule formula=H2O (CO2, O2, N2, CH4, NaCl, NH3), dna
- layers items=N,P,N colors=cyan,red,cyan (direction=up to stack)
- bars values=5,2,8 highlight=1,2 done=3
- graph points=1,3,2,5 xlabel=Time ylabel=Speed, or graph shape=sine|line|growth|decay|bell|parabola|log
- pendulum, spring, engine speed=1 fire=yes (cylinder, piston and crank), rocket thrust=0 to 2
- text text=V = I x R at=0,2.5       a formula or a few big words
Any part can also have spin=0.2, glow=1, ghost=yes (see-through), pulse=yes, rotate=45.

How to teach:
- Five to eight short sentences in all. Spoken language only: no lists, no symbols, no Markdown, no stage words spoken aloud.
- Add only one or two new things per sentence. Never write a sentence about something that is not on the stage yet.
- Make it move: what flows, turns, swings or pushes should be seen doing it. Use SET to show cause and effect (more voltage, faster flow, brighter bulb).
- Be accurate. If you simplify, say so in a few words.
- Every id used in from, to, along, SET, REMOVE or mesh must already have been ADDed with the exact same spelling.
- When the user asks a follow-up about the model already on stage, DO NOT start over: change it with SET, ADD and REMOVE using its existing ids, and answer in one to four sentences.
"""

    @staticmethod
    def question(question: str, examples: list[WorkedLesson]) -> str:
        parts = [
            f'Worked lesson for "{e.question}":\n{e.script}'
            for e in examples
            if e is not None
        ]
        parts.append(f"The question: {question}")
        return "\n\n".join(parts)

    @staticmethod
    def follow_up(question: str, title: str, stage: str, last_said: str) -> str:
        return (
            f'On the stage now, under the title "{title}":\n{stage}\n\n'
            f'The last thing you said: "{last_said}"\n'
            f"They ask: {question}\n\n"
            "Answer that. Change what is on the stage to show it: SET for what gets more, less, "
            "faster or different. Keep every existing part unless they asked to remove it."
        )


def describe_beats(beats: list[LessonBeat], upto: int | None = None) -> str:
    """Reconstruct the stage script so a follow-up knows what is on screen."""
    end = len(beats) if upto is None else max(0, min(upto, len(beats)))
    return "\n".join(line for beat in beats[:end] for line in beat.lines)


def vocabulary(beats: list[LessonBeat], title: str = "") -> str:
    words = [title]
    for beat in beats:
        for line in beat.lines:
            words.append(re.sub(r"\b[a-z_]+=|^[A-Z]+ ", " ", line))
        words.append(beat.say)
    return " ".join(words)


@dataclass
class LessonState:
    """One live lesson on the loopback stage."""

    token: str = ""
    title: str = ""
    beats: list[LessonBeat] = field(default_factory=list)
    applied: int = 0
    speed: float = 1.0
    paused: bool = False
    revision: int = 0
    ui_events: list[dict] = field(default_factory=list)
    updated: float = 0.0
    threejs_code: str = ""
    threejs_say: str = ""
    manim_status: str = ""
    manim_video: str = ""
    manim_say: str = ""
