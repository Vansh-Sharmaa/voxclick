"""Instant commands: a small English grammar matched before any model call.

    open <app or folder>       -> open "<name>"
    scroll up|down [N]         -> scroll X Y 0 DY   (N notches of 3 lines, default 3)
    scroll down a [full] page | page down | scroll up 2 pages | half a page
                               -> scroll X Y 0 DY   (a page is 85% of the frame height)
    next tab | previous tab    -> press control+tab | press control+shift+tab
    zoom in | zoom out         -> press cmd+= | press cmd+-   (ctrl on Windows and Linux)
    find | open the find bar | go back | go forward | reload | new tab | undo
    (and Spanish: buscar en esta página, atrás, adelante, recargar, nueva pestaña, deshacer)
                               -> press cmd+f | cmd+[ | cmd+] | cmd+r | cmd+t | cmd+z
                                  (ctrl+f, alt+left, alt+right, ctrl+r, ctrl+t, ctrl+z off macOS)
                                  all but undo only in a known browser (is_browser)
    press <key chord>          -> press <chord>
    click | double click | right click   -> at the pointer
    type <text>                -> type "<text>"
    again | a little more      -> within 15 s of a scroll: the same scroll
                                  (a little more: half of it)
    another page | one more page -> the same scroll again within 15 s, else one page down

A match becomes ordinary command lines. The session runs them through the
safety gate and its mode (dry-run, background, drive) exactly like lines a
model wrote. Anything else, including a phrase that only looks like one of
these ("open the settings and turn on dark mode", "type a reply to Anna"),
returns None and goes to the model as before. No model, network or key is
needed for a match.
"""

from __future__ import annotations

import math
import re
from dataclasses import dataclass

from .act.keys import parse_combo
from .platforms import resolve_platform
from .commands import MAX_TYPE_CHARS, quote
from .commands import MAX_OPEN_CHARS as MAX_LINK_CHARS
from .open_links import instant_link, link_error

REPEAT_WINDOW_S = 15.0
NOTCH_PX = 120  # one scroll notch: 3 lines of 40 px in screenshot space
DEFAULT_NOTCHES = 3
MAX_NOTCHES = 30
MAX_OPEN_CHARS = 60
PAGE_FRACTION = 0.85  # a page: this much of the frame height, so a little context stays
MAX_PAGES = 10

# Words that make a phrase a task for the model rather than an instant command.
_TASKY = re.compile(
    r"\b(and|then|in|into|on|onto|to|with|for|from|at|about|after|before|until|so|that|which|if)\b|[,;:!?]", re.I
)
_ARTICLE = re.compile(r"^(a|an|the|my|some|this|that|new)\b", re.I)
_OPEN_NAME = re.compile(r"^[\w .'&+~/-]+$")
_POLITE = re.compile(
    r"^(?:please\s+|hey\s+(?:freefall|voxclick)[,\s]+|(?:freefall|voxclick)[,\s]+|can you\s+|could you\s+)+",
    re.I,
)
# For trailing words (also app, folder and key below), match only the last
# separator and strip the rest. On a miss, \s+ retries at every space in a run.
_PLEASE_SUFFIX = re.compile(r"\splease[.!]*$", re.I)
_SCROLL = re.compile(
    r"^scroll\s+(up|down)(?:\s+(?:by\s+)?(\d{1,3})(?:\s+(?:times|notches|steps|lines))?|\s+(a\s+(?:little\s+)?bit|a\s+little|a\s+lot|more))?$",
    re.I,
)
_NUM = {"a": 1, "one": 1, "1": 1, "two": 2, "three": 3, "four": 4, "five": 5}
_PAGE_SCROLL = re.compile(
    r"^(?:scroll|go|move)\s+(up|down)\s+(?:by\s+)?"
    r"(?:(half)\s+(?:a\s+|of\s+a\s+)?|(a|one|two|three|four|five|\d{1,2})\s+(?:full\s+|whole\s+|entire\s+)?)"
    r"(?:page|screen)s?$",
    re.I,
)
_PAGE_KEY = re.compile(r"^page\s+(up|down)$", re.I)
_ANOTHER_PAGE = re.compile(r"^(?:another|one\s+more|next)\s+(?:full\s+)?(?:page|screen)$|^another(?:\s+one)?$", re.I)
_TAB = re.compile(r"^(?:(?:go|switch)\s+to\s+)?(?:the\s+)?(next|previous|prev)\s+tab$", re.I)
_ZOOM = re.compile(r"^zoom\s+(in|out)$", re.I)
_CLICK = re.compile(r"^(?:(double|right)[\s-]+)?click(?:\s+(?:here|there|it|that))?$", re.I)
_LABEL = re.compile(r"^label\s+(.+)$", re.I)
_CLEAR = re.compile(r"^(?:clear|clear\s+(?:the\s+)?(?:screen|overlay|drawings?))$", re.I)
_ELEMENT_CMD = re.compile(r"^(click|press|focus|point)\s+#?(\d{1,4})$", re.I)
# Common app shortcuts, English and Spanish, by exact phrasing only: anything
# longer ("find Jev on this page", "go back to the inbox") goes to the model.
# Each is one key chord, so nothing is typed and no text field is involved.
_SHORTCUT_PHRASES = {
    "find": (
        r"find|find\s+(?:on|in)\s+(?:this\s+|the\s+)?page|(?:open|show)\s+(?:the\s+)?find(?:\s+bar)?"
        r"|search\s+(?:on\s+)?(?:this|the)\s+page"
        r"|abr[ea]\s+(?:la\s+)?barra\s+de\s+b[uú]squeda|buscar\s+en\s+(?:la|esta)\s+p[aá]gina"
    ),
    "back": r"(?:go\s+)?back|go\s+back\s+a\s+page|(?:ir\s+)?atr[aá]s|vuelve\s+atr[aá]s|volver(?:\s+atr[aá]s)?|regresar",
    "forward": r"go\s+forward|(?:ir\s+)?adelante|avanzar",  # a bare "forward" could mean an email
    "reload": (
        r"(?:reload|refresh)(?:\s+(?:the|this)\s+page)?"
        r"|(?:recarga|recargar|actualiza|actualizar)(?:\s+(?:la|esta)\s+p[aá]gina)?"
    ),
    "new_tab": r"(?:open\s+)?(?:a\s+)?new\s+tab|(?:abr[ea]\s+)?(?:una\s+)?nueva\s+pesta[nñ]a",
    "undo": r"undo(?:\s+(?:that|it|this))?|deshac(?:er|e)(?:\s+eso)?",
}
_SHORTCUT = re.compile("^(?:" + "|".join(f"(?P<{name}>{rx})" for name, rx in _SHORTCUT_PHRASES.items()) + ")$", re.I)
# These keys mean something else outside a browser: cmd+r is Run in Xcode and
# Reply in Mail, cmd+[ outdents in code editors, cmd+t opens the Fonts panel
# in Mail, cmd+f finds in the source, not on a page. They run locally only
# when the app input goes to is a known browser; anywhere else (or when the
# brain does not know the app) the phrase goes to the model. Undo is global.
BROWSER_ONLY = frozenset({"find", "back", "forward", "reload", "new_tab"})
# Browser app names as the clients report them (macOS localizedName, the
# Windows and Linux target's name), lowercased, without ".exe".
_BROWSER_NAMES = frozenset(
    {
        "chrome",
        "msedge",
        "edge",
        "arc",
        "orion",
        "zen",
        "zen browser",
        "duckduckgo",
        "librewolf",
        "waterfox",
        "floorp",
        "vivaldi",
        "sigmaos",
        "dia",
        "comet",
        "thorium",
        "yandex",
        "whale",
        "naver whale",
        "epiphany",
        "gnome web",
        "konqueror",
    }
)
# Families with channels and editions: "Google Chrome Canary", "Firefox
# Developer Edition", "Safari Technology Preview", "Microsoft Edge Beta".
_BROWSER_FAMILY = re.compile(
    r"^(?:google\s+chrome|chromium|microsoft\s+edge|mozilla\s+firefox|firefox|safari|brave(?:\s+browser)?|opera)"
    r"(?:\s.*)?$"
)


def is_browser(app: str | None) -> bool:
    """True when `app` (a reported or target app name) is a known web browser."""
    if not isinstance(app, str):
        return False
    name = re.sub(r"\.exe$", "", app.strip().lower()).strip()
    return name in _BROWSER_NAMES or bool(_BROWSER_FAMILY.match(name))


def _shortcut_keys(name: str, platform: str | None) -> tuple[str, ...]:
    mac = resolve_platform(platform) == "macos"
    if name == "back":
        return ("cmd", "[") if mac else ("alt", "left")
    if name == "forward":
        return ("cmd", "]") if mac else ("alt", "right")
    key = {"find": "f", "reload": "r", "new_tab": "t", "undo": "z"}[name]
    return ("cmd" if mac else "control", key)


_REPEAT = re.compile(
    r"^(?:(again|once\s+more|one\s+more\s+time|keep\s+going|keep\s+scrolling|scroll\s+more|more)"
    r"|((?:a\s+)?(?:little|tiny|bit|wee)(?:\s+bit)?\s+more))$",
    re.I,
)

# Localized instant phrases (language phase 1): exact full phrases mapped to
# the English canonical command, and verb prefixes ("escribe hola" -> "type
# hola"). The English matcher then validates and plans the result exactly as
# if the user had typed it in English. Command lines stay English.
_LOCALIZED_PHRASES: dict[str, str] = {}


def _add(english: str, *phrases: str) -> None:
    for phrase in phrases:
        _LOCALIZED_PHRASES[phrase.lower()] = english


_add("scroll down", "desplázate hacia abajo", "desplazate hacia abajo", "desliza hacia abajo", "baja", "scroll hacia abajo")
_add("scroll up", "desplázate hacia arriba", "desplazate hacia arriba", "desliza hacia arriba", "sube", "scroll hacia arriba")
_add("next tab", "siguiente pestaña", "pestaña siguiente")
_add("previous tab", "pestaña anterior")
_add("zoom in", "acercar", "aumenta el zoom", "aumentar zoom")
_add("zoom out", "alejar", "disminuye el zoom", "disminuir zoom")
_add("click", "haz clic", "haz click", "clic")
_add("double click", "doble clic", "haz doble clic", "doble click")
_add("right click", "clic derecho", "haz clic derecho", "click derecho")

_add("scroll down", "défile vers le bas", "defile vers le bas", "fais défiler vers le bas", "descends", "défiler vers le bas")
_add("scroll up", "défile vers le haut", "fais défiler vers le haut", "monte", "défiler vers le haut")
_add("next tab", "onglet suivant")
_add("previous tab", "onglet précédent")
_add("zoom in", "zoomer", "zoom avant")
_add("zoom out", "dézoomer", "zoom arrière")
_add("click", "clique", "cliquez")
_add("double click", "double clic", "double-clique")
_add("right click", "clic droit")

_add("scroll down", "nach unten scrollen", "runter scrollen", "scrolle nach unten")
_add("scroll up", "nach oben scrollen", "hoch scrollen", "scrolle nach oben")
_add("next tab", "nächster tab", "nächsten tab", "nächste registerkarte")
_add("previous tab", "vorheriger tab", "vorherigen tab", "vorherige registerkarte")
_add("zoom in", "hineinzoomen", "vergrößern")
_add("zoom out", "herauszoomen", "verkleinern")
_add("click", "klicke", "klick", "klicken")
_add("double click", "doppelklick", "doppelt klicken")
_add("right click", "rechtsklick", "rechts klicken")

_add("scroll down", "rola para baixo", "role para baixo", "desça", "descer")
_add("scroll up", "rola para cima", "role para cima", "suba", "subir")
_add("next tab", "próxima aba", "aba seguinte")
_add("previous tab", "aba anterior")
_add("zoom in", "aumentar o zoom", "aproximar")
_add("zoom out", "diminuir o zoom", "afastar")
_add("click", "clique")
_add("double click", "clique duplo", "duplo clique")
_add("right click", "clique direito")

_add("scroll down", "नीचे स्क्रॉल करो", "नीचे स्क्रॉल करें", "नीचे जाओ")
_add("scroll up", "ऊपर स्क्रॉल करो", "ऊपर स्क्रॉल करें", "ऊपर जाओ")
_add("next tab", "अगला टैब", "अगले टैब")
_add("previous tab", "पिछला टैब", "पिछले टैब")
_add("zoom in", "ज़ूम इन करो", "ज़ूम इन करें", "ज़ूम बढ़ाओ")
_add("zoom out", "ज़ूम आउट करो", "ज़ूम आउट करें", "ज़ूम घटाओ")
_add("click", "क्लिक करो", "क्लिक करें")
_add("double click", "डबल क्लिक करो", "डबल क्लिक करें")
_add("right click", "राइट क्लिक करो", "राइट क्लिक करें")

_add("scroll down", "向下滚动", "往下滚", "向下滚")
_add("scroll up", "向上滚动", "往上滚", "向上滚")
_add("next tab", "下一个标签页", "下一个标签")
_add("previous tab", "上一个标签页", "上一个标签", "前一个标签页")
_add("zoom in", "放大")
_add("zoom out", "缩小")
_add("click", "点击", "点一下")
_add("double click", "双击")
_add("right click", "右键点击", "右键")

_add("scroll down", "下にスクロール", "スクロールダウン")
_add("scroll up", "上にスクロール", "スクロールアップ")
_add("next tab", "次のタブ")
_add("previous tab", "前のタブ")
_add("zoom in", "ズームイン", "拡大")
_add("zoom out", "ズームアウト", "縮小")
_add("click", "クリック")
_add("double click", "ダブルクリック")
_add("right click", "右クリック")

_add("scroll down", "아래로 스크롤", "아래로 내려")
_add("scroll up", "위로 스크롤", "위로 올려")
_add("next tab", "다음 탭")
_add("previous tab", "이전 탭")
_add("zoom in", "확대", "줌 인")
_add("zoom out", "축소", "줌 아웃")
_add("click", "클릭")
_add("double click", "더블클릭", "두 번 클릭")
_add("right click", "오른쪽 클릭", "우클릭")

_add("scroll down", "прокрути вниз", "прокрутить вниз")
_add("scroll up", "прокрути вверх", "прокрутить вверх")
_add("next tab", "следующая вкладка")
_add("previous tab", "предыдущая вкладка")
_add("zoom in", "приблизь", "увеличь масштаб")
_add("zoom out", "отдали", "уменьши масштаб")
_add("click", "кликни", "нажми")
_add("double click", "двойной клик", "дважды кликни")
_add("right click", "правый клик", "кликни правой")

_add("scroll down", "مرر للأسفل", "انزل للأسفل")
_add("scroll up", "مرر للأعلى", "اصعد للأعلى")
_add("next tab", "التبويب التالي", "علامة التبويب التالية")
_add("previous tab", "التبويب السابق", "علامة التبويب السابقة")
_add("zoom in", "تكبير", "زوّم للداخل")
_add("zoom out", "تصغير", "زوّم للخارج")
_add("click", "انقر", "اضغط")
_add("double click", "انقر مرتين", "نقر مزدوج")
_add("right click", "انقر بزر الماوس الأيمن", "النقر الأيمن")

# Verb prefixes: (lowercase prefix including the trailing space, English verb + space)
_LOCALIZED_PREFIXES: tuple[tuple[str, str], ...] = (
    ("escribe ", "type "),
    ("escribí ", "type "),
    ("abre ", "open "),
    ("abrí ", "open "),
    ("presiona ", "press "),
    ("écris ", "type "),
    ("ecris ", "type "),
    ("tape ", "type "),
    ("ouvre ", "open "),
    ("appuie sur ", "press "),
    ("tippe ", "type "),
    ("schreibe ", "type "),
    ("öffne ", "open "),
    ("offne ", "open "),
    ("starte ", "open "),
    ("drücke ", "press "),
    ("digite ", "type "),
    ("escreva ", "type "),
    ("abra ", "open "),
    ("लिखो ", "type "),
    ("लिखें ", "type "),
    ("टाइप करो ", "type "),
    ("टाइप करें ", "type "),
    ("खोलो ", "open "),
    ("खोलें ", "open "),
    ("输入", "type "),
    ("打开", "open "),
    ("タイプ ", "type "),
    ("입력 ", "type "),
    ("입력해 ", "type "),
    ("열어 ", "open "),
    ("열어줘 ", "open "),
    ("напиши ", "type "),
    ("введи ", "type "),
    ("открой ", "open "),
    ("нажми ", "press "),
    ("اكتب ", "type "),
    ("افتح ", "open "),
)


def _localize(text: str) -> str | None:
    """Canonical English for a localized instant phrase, or None."""
    low = text.lower()
    if low in _LOCALIZED_PHRASES:
        return _LOCALIZED_PHRASES[low]
    for prefix, verb in _LOCALIZED_PREFIXES:
        if low.startswith(prefix) and len(low) > len(prefix):
            return verb + text[len(prefix) :].strip()
    return None


class InstantError(ValueError):
    """A matched command that cannot run here; the message is for the user."""


@dataclass(frozen=True)
class Intent:
    kind: str  # open | scroll | press | click | type | repeat
    text: str = ""  # open: the name; type: the text
    keys: tuple[str, ...] = ()
    dx: int = 0
    dy: int = 0
    button: str = "left"
    count: int = 1
    scale: float = 1.0  # repeat: 1 = again, 0.5 = a little more
    pages: float = 0.0  # scroll: signed pages (down > 0); plan() turns it into pixels of the frame


def _quoted(s: str) -> str | None:
    s = s.strip()
    if len(s) >= 2 and s[0] == s[-1] and s[0] in "\"'“":
        return s[1:-1]
    if len(s) >= 2 and s[0] == "“" and s[-1] == "”":
        return s[1:-1]
    return None


def match(
    text: str,
    *,
    last_scroll: tuple[float, int, int] | None = None,
    now: float | None = None,
    platform: str | None = None,
    app: str | None = None,
) -> Intent | None:
    """The instant command `text` asks for, or None (send it to the model).

    `last_scroll` is (time, dx, dy) of the last scroll that ran in this
    session; "again" and "a little more" match only within 15 s of it.
    `platform` (session.create; None: the brain's own OS): zoom uses ctrl off macOS.
    `app` is the app input goes to (the target app, else the frontmost app
    the client reports; None: unknown). Find, back, forward, reload and new
    tab match only when it is a known browser (BROWSER_ONLY).
    """
    if not isinstance(text, str) or "\n" in text.strip() or len(text) > MAX_TYPE_CHARS + 16:
        return None
    # Do this before stripping sentence punctuation: a final dot or ! may
    # belong to the address. Keep multi-part requests on the planner path.
    request = _POLITE.sub("", text.strip())
    if please := _PLEASE_SUFFIX.search(request):
        request = request[: please.start()].rstrip().removesuffix(",")
    if match_open := re.fullmatch(r"open\s+(.+)", request, re.I):
        rest = match_open[1]
        quoted = _quoted(rest)
        if quoted is not None or not any(c.isspace() for c in rest):
            if link := instant_link(quoted or rest):
                return Intent("open", text=link)
    s = request.replace("’", "'").rstrip(" .!").strip()
    if not s:
        return None
    low = s.lower()
    # Quoted words are text to act on, never a shortcut ("search 'undo'").
    # Shortcut phrases are checked before localization: the shortcut table
    # already carries its own localized phrasings ("abre una nueva pestana"),
    # which a generic verb prefix ("abre " -> "open ") must not shadow.
    if not any(q in s for q in "\"'“”‘«»"):
        m = _SHORTCUT.match(low.lstrip("¡¿").strip())
        if m and m.lastgroup:
            if m.lastgroup in BROWSER_ONLY and not is_browser(app):
                # Not here, and not as anything else either: "open the find
                # bar" must not become `open "find bar"`.
                return None
            return Intent("press", keys=_shortcut_keys(m.lastgroup, platform))
    localized = _localize(s)
    if localized is not None:
        s = localized
        low = s.lower()
    # Split the verb on any whitespace run, not just a literal space: pasted
    # or dictated text may carry a tab or nonbreaking space after the verb
    # ("press\tcmd+t"), which must not send the command to the model (#422).
    verb_match = re.match(r"^(\S+)(?:\s+(.*))?$", s, re.S)
    if verb_match is None:
        return None
    verb = verb_match.group(1).lower()
    rest = (verb_match.group(2) or "").strip()

    if verb == "type" and rest:
        q = _quoted(rest)
        if q is not None:
            body = q
        else:
            # Unquoted: literal text only when it does not read like a task
            # ("type a reply to Anna" goes to the model; quote it to type it).
            body = rest
            if _ARTICLE.match(body) or _TASKY.search(body):
                return None
        if not body or len(body) > MAX_TYPE_CHARS or "\n" in body or not body.isprintable():
            return None
        return Intent("type", text=body)

    if verb == "open" and rest:
        name = re.sub(r"^(the|my)\s+", "", rest, flags=re.I).strip()
        name = re.sub(r"\s(app|application)$", "", name, flags=re.I).strip()
        name = re.sub(r"\sfolder$", "", name, flags=re.I).strip()
        if (
            not name
            or len(name) > MAX_OPEN_CHARS
            or len(name.split()) > 4
            or not _OPEN_NAME.match(name)
            or _ARTICLE.match(name)
            or _TASKY.search(name)
            or name.lower() in {"tab", "window", "it", "this", "that", "up", "a new tab", "new tab"}
        ):
            return None
        return Intent("open", text=name)

    m = _SCROLL.match(low)
    if m:
        sign = 1 if m.group(1) == "down" else -1
        notches = DEFAULT_NOTCHES
        if m.group(2):
            notches = int(m.group(2))
            if not 1 <= notches <= MAX_NOTCHES:
                return None
        elif m.group(3):
            word = m.group(3)
            notches = 8 if "lot" in word else DEFAULT_NOTCHES if word == "more" else 1
        return Intent("scroll", dy=sign * notches * NOTCH_PX)

    m = _PAGE_SCROLL.match(low)
    if m:
        sign = 1 if m.group(1) == "down" else -1
        if m.group(2):
            return Intent("scroll", pages=sign * 0.5)
        n = _NUM.get(m.group(3)) or int(m.group(3))
        if not 1 <= n <= MAX_PAGES:
            return None
        return Intent("scroll", pages=float(sign * n))

    m = _PAGE_KEY.match(low)
    if m:
        return Intent("scroll", pages=1.0 if m.group(1) == "down" else -1.0)

    if _ANOTHER_PAGE.match(low):
        if last_scroll is not None and now is not None:
            t, dx, dy = last_scroll
            if 0 <= now - t <= REPEAT_WINDOW_S and (dx or dy):
                return Intent("repeat", dx=dx, dy=dy)
        if low.startswith("another") and "page" not in low and "screen" not in low:
            return None  # a bare "another" means nothing without a scroll just before
        return Intent("scroll", pages=1.0)

    m = _TAB.match(low)
    if m:
        keys = ("control", "tab") if m.group(1) == "next" else ("control", "shift", "tab")
        return Intent("press", keys=keys)

    m = _ZOOM.match(low)
    if m:
        shortcut = "cmd" if resolve_platform(platform) == "macos" else "control"  # ctrl on Windows and Linux
        return Intent("press", keys=(shortcut, "=") if m.group(1) == "in" else (shortcut, "-"))

    if verb == "press" and rest:
        chord = re.sub(r"^(the\s+)", "", rest, flags=re.I)
        chord = re.sub(r"\s(key|keys)$", "", chord, flags=re.I).strip()
        words = chord.replace("+", " ").split()
        if not words or len(words) > 5:
            return None
        keys = parse_combo("+".join(words))
        if keys is None:
            return None
        return Intent("press", keys=tuple(keys))

    if _CLEAR.match(low):
        return Intent("clear")

    m = _LABEL.match(low)
    if m:
        label_text = m.group(1).strip()
        if label_text and len(label_text) <= MAX_TYPE_CHARS:
            return Intent("label", text=label_text)

    m = _ELEMENT_CMD.match(low)
    if m:
        verb = m.group(1).lower()
        if verb == "click":
            verb = "press"
        return Intent("element", text=verb, count=int(m.group(2)))

    m = _CLICK.match(low)
    if m:
        modifier = m.group(1)
        if modifier == "double":
            return Intent("click", count=2)
        if modifier == "right":
            return Intent("click", button="right")
        return Intent("click")

    m = _REPEAT.match(low)
    if m and last_scroll is not None and now is not None:
        t, dx, dy = last_scroll
        if 0 <= now - t <= REPEAT_WINDOW_S and (dx or dy):
            return Intent("repeat", dx=dx, dy=dy, scale=0.5 if m.group(2) else 1.0)
    return None


def _scaled(v: int, k: float) -> int:
    """`v` times `k`, at least one 40 px line, same direction."""
    if not v:
        return 0
    return int(math.copysign(max(40, round(abs(v) * k)), v))


def plan(intent: Intent, width: int, height: int, pointer: tuple[int, int] | None = None) -> list[str]:
    """Command lines for `intent` on a frame of `width` x `height` pixels.

    `pointer` is the user's pointer in that frame's pixels, or None when it
    is unknown or outside the frame. Scrolls land at the pointer when known
    (the pointer then does not jump), else at the frame centre. A click
    needs the pointer.
    """
    if width <= 0 or height <= 0:
        raise InstantError("no screen frame yet")
    if pointer is not None and not (0 <= pointer[0] < width and 0 <= pointer[1] < height):
        pointer = None
    x, y = pointer if pointer is not None else (width // 2, height // 2)
    k = intent.kind
    if k == "scroll":
        dy = intent.dy
        if intent.pages:
            dy = int(math.copysign(max(NOTCH_PX, round(abs(intent.pages) * height * PAGE_FRACTION)), intent.pages))
        return [f"scroll {x} {y} {intent.dx} {dy}"]
    if k == "repeat":
        return [f"scroll {x} {y} {_scaled(intent.dx, intent.scale)} {_scaled(intent.dy, intent.scale)}"]
    if k == "press":
        return ["press " + "+".join(intent.keys)]
    if k == "type":
        return ["type " + quote(intent.text)]
    if k == "open":
        if error := link_error(intent.text):
            raise InstantError(error)
        if len(intent.text) > MAX_LINK_CHARS:
            raise InstantError(f"open address exceeds {MAX_LINK_CHARS} characters")
        return ["open " + quote(intent.text)]
    if k == "clear":
        return ["clear"]
    if k == "label":
        return [f"label {x} {y} " + quote(intent.text)]
    if k == "element":
        return [f"{intent.text} #{intent.count}"]
    if k == "click":
        if pointer is None:
            raise InstantError(
                "Point at what to click, then hold the talk keys and say “click”: "
                "the pointer is not over the screen Freefall sees."
            )
        if intent.count == 2:
            return [f"double {x} {y}"]
        return [f"click {x} {y}" + (" right" if intent.button == "right" else "")]
    raise InstantError(f"unknown instant command {k!r}")


def pointer_in_frame(gx: float, gy: float, frame, displays: dict) -> tuple[int, int] | None:
    """Global Quartz point -> pixels of `frame`, or None when outside it.

    A cropped frame (target-app capture) carries `region` [x, y, w, h] in
    global points; a whole-display frame maps through its display's origin
    and size from `session.create`.
    """
    if not (isinstance(gx, (int, float)) and isinstance(gy, (int, float)) and math.isfinite(gx) and math.isfinite(gy)):
        return None
    region = frame.meta.get("region")
    if isinstance(region, list) and len(region) == 4 and all(isinstance(v, (int, float)) for v in region):
        ox, oy, w_pt, h_pt = region
    else:
        d = displays.get(frame.meta.get("display"))
        if not d:
            return None
        try:
            ox, oy = float(d["origin"][0]), float(d["origin"][1])
            w_pt, h_pt = float(d["width_pt"]), float(d["height_pt"])
        except (KeyError, IndexError, TypeError, ValueError):
            return None
    if not (w_pt > 0 and h_pt > 0):
        return None
    lx, ly = gx - ox, gy - oy
    if not (0 <= lx < w_pt and 0 <= ly < h_pt):
        return None
    return int(lx * frame.width / w_pt), int(ly * frame.height / h_pt)
