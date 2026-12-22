"""Spoken-number normalisation and safe arithmetic for instant commands.

Turns dictated number words ("thirty five", "point five", "two thousand
twenty six") into digits and evaluates simple spoken math ("thirty five
times forty four" -> "35*44" = "1540") with a strict AST walk, no eval().
Used by the reminder parser and the calculator intent before any model call.
"""

from __future__ import annotations

import ast
import math
import re

_UNITS = {
    "zero": 0, "oh": 0, "one": 1, "two": 2, "three": 3, "four": 4, "five": 5,
    "six": 6, "seven": 7, "eight": 8, "nine": 9, "ten": 10, "eleven": 11,
    "twelve": 12, "thirteen": 13, "fourteen": 14, "fifteen": 15, "sixteen": 16,
    "seventeen": 17, "eighteen": 18, "nineteen": 19,
}
_TENS = {
    "twenty": 20, "thirty": 30, "forty": 40, "fifty": 50, "sixty": 60,
    "seventy": 70, "eighty": 80, "ninety": 90,
}
# Hindi and Telugu numerals as Indian users dictate them, mixed with English
# digits in Hinglish. Hindi number words also appear in Telugu speech, so one
# table serves both.
_HINDI_UNITS = {
    "ek": 1, "do": 2, "teen": 3, "char": 4, "chaar": 4, "panch": 5, "paanch": 5,
    "chhah": 6, "chhe": 6, "saat": 7, "aath": 8, "nau": 9, "das": 10,
    "gyarah": 11, "barah": 12, "terah": 13, "chaudah": 14, "pandrah": 15,
    "solah": 16, "satrah": 17, "atharah": 18, "unnis": 19,
}
_HINDI_TENS = {
    "bees": 20, "tees": 30, "chalis": 40, "chalees": 40, "pachas": 50, "pachaas": 50,
    "saath": 60, "sattar": 70, "assi": 80, "nabbe": 90,
}
_TELUGU_UNITS = {
    "oka": 1, "rendu": 2, "moodu": 3, "naalugu": 4, "aaru": 6, "edu": 7,
    "enimidi": 8, "tommidi": 9, "padhi": 10,
}
# lakh is 1,00,000 and crore 1,00,00,000: Indian grouping. "sau"/"hazar" are
# Hindi hundred/thousand, heard inside Hindi phrases ("ek sau pandrah").
_SCALES = {"hundred": 100, "thousand": 1000, "lakh": 100_000, "lakhs": 100_000,
           "crore": 10_000_000, "crores": 10_000_000, "sau": 100, "hazar": 1000,
           "hazaar": 1000}
_INDIAN_UNITS = {**_HINDI_UNITS, **_TELUGU_UNITS}
_FRACTIONS = {"dedh": 1.5, "derh": 1.5, "dhai": 2.5, "dhaai": 2.5, "sava": 1.25,
              "saava": 1.25, "sawa": 1.25, "paune": -0.25, "saadhe": 0.5, "sadhe": 0.5}
_ALL_WORDS = (tuple(_UNITS) + tuple(_TENS) + tuple(_SCALES) + tuple(_INDIAN_UNITS)
              + tuple(_HINDI_TENS) + tuple(_FRACTIONS))
_WORD_ALT = "|".join(sorted(_ALL_WORDS, key=len, reverse=True)) + "|point|and"
_NUMBER_RUN = re.compile(rf"\b(?:{_WORD_ALT})(?:\s+(?:{_WORD_ALT}))*\b")
_INR_CURRENCY = re.compile(r"\b(?:rupees?|rupaye|rs\.?|inr)\b|\u20b9", re.I)

_OPERATORS: tuple[tuple[str, str], ...] = (
    (r"\bmultiplied\s+by\b", "*"),
    (r"\binto\b", "*"),  # "thirty five into forty four", the Indian schoolroom form
    (r"\bdivided\s+by\b", "/"),
    (r"\btimes\b", "*"),
    (r"\bplus\b", "+"),
    (r"\bminus\b", "-"),
    (r"\bover\b", "/"),
    (r"\badd\b", "+"),
    (r"\bsubtract\b", "-"),
)
_OP_RE = [(re.compile(pat, re.I), op) for pat, op in _OPERATORS]
_X_RE = re.compile(r"\bx\b", re.I)
_MAX_ABS = 1e15


def _tokens_value(tokens: list[str]) -> int | float | None:
    """Sum a spoken number run. Fractions and lakh/crore scales apply only
    when the run holds Indian number words, so an English sentence is scored
    exactly as before."""
    indian = any(t in _FRACTIONS or t in _INDIAN_UNITS or t in _HINDI_TENS or _SCALES.get(t, 0) >= 100_000 for t in tokens)
    total = 0
    current = 0
    fraction = 0.0
    i = 0
    while i < len(tokens):
        token = tokens[i]
        if token == "point":
            frac_digits = []
            for rest in tokens[i + 1 :]:
                if rest not in _UNITS:
                    return None
                frac_digits.append(str(_UNITS[rest] % 10))
            if not frac_digits:
                return None
            return float(f"{total + current}.{''.join(frac_digits)}")
        if token in _UNITS:
            current += _UNITS[token]
        elif token in _TENS:
            current += _TENS[token]
        elif token in _HINDI_TENS:
            current += _HINDI_TENS[token]
        elif token in _INDIAN_UNITS:
            current += _INDIAN_UNITS[token]
        elif token == "and" and indian:
            pass  # "ek sau do" and "one hundred and two" both read as one number
        elif token in _FRACTIONS and indian:
            fraction = _FRACTIONS[token]
        elif token in _SCALES:
            scale = _SCALES[token]
            # dedh lakh = 1.5 lakh, saadhe teen crore = 3.5 crore: a fractional
            # count adds to the count and both multiply the scale.
            count = (current + fraction) if (current or fraction) else 1
            fraction = 0.0
            if scale >= 1000:
                total += count * scale
                current = 0
            else:
                current = count * scale
        else:
            return None
        i += 1
    return total + current + fraction


def numbers_to_digits(text: str) -> str:
    """Replace runs of spoken number words with digits: "thirty five" -> "35"."""
    if not isinstance(text, str) or not text:
        return text if isinstance(text, str) else ""
    cleaned = re.sub(r"\b(hundred|thousand)\s+and\b", r"\1", text, flags=re.I)

    def repl(match: re.Match[str]) -> str:
        raw = match.group(0).lower()
        value = _tokens_value(raw.split())
        if value is None:
            return match.group(0)
        if isinstance(value, float) and not value.is_integer():
            return f"{value:g}"
        return str(int(value))

    return _NUMBER_RUN.sub(repl, cleaned)


def normalize_schedule_phrase(when: str) -> str:
    """Spoken time phrase -> the digit form schedules.parse_schedule expects."""
    phrase = numbers_to_digits(" ".join(str(when or "").strip().lower().split()))
    phrase = re.sub(r"\bat\s+(\d{1,2})\s+(\d{2})(?=\s|$)", r"at \1:\2", phrase)
    return phrase


def money_to_digits(text: str) -> str:
    """Spoken rupees -> an Indian-grouped amount: "dedh lakh rupees" -> "₹1,50,000".

    Only a number run that ends in a currency word (rupees/rupaye/rs/inr) is
    rewritten; a bare count is left to numbers_to_digits.
    """
    if not isinstance(text, str) or not text:
        return text if isinstance(text, str) else ""

    def repl(match: re.Match[str]) -> str:
        value = _tokens_value(match.group("run").lower().split())
        if value is None:
            return match.group(0)
        return inr(value)

    return re.sub(rf"\b(?P<run>(?:{_WORD_ALT})(?:\s+(?:{_WORD_ALT}))*)\s+{_INR_CURRENCY.pattern}", repl, text, flags=re.I)


def inr(value: int | float) -> str:
    """Indian digit grouping: 150000 -> "1,50,000"; 1250500.5 -> "12,50,500.5"."""
    whole = f"{abs(float(value)):.0f}" if float(value).is_integer() else f"{abs(float(value)):.2f}".rstrip("0").rstrip(".")
    integer, _, fraction = whole.partition(".")
    if len(integer) > 3:
        head, tail = integer[:-3], integer[-3:]
        groups = []
        while len(head) > 2:
            groups.insert(0, head[-2:])
            head = head[:-2]
        integer = ",".join(([head] if head else []) + groups + [tail])
    return ("-" if value < 0 else "") + "₹" + integer + (f".{fraction}" if fraction else "")


def normalize_days(text: str) -> str:
    """Rewrite Indian day words in place, keeping the rest of the sentence as typed.

    "day after tomorrow" and "parso" -> "in 2 days"; a bare "kal" is resolved
    by verb tense: past -> yesterday, future -> tomorrow.
    """
    if not isinstance(text, str) or not text:
        return text if isinstance(text, str) else ""
    phrase = re.sub(r"\b(?:day\s+after\s+tomorrow|parso|parson)\b", "in 2 days", text, flags=re.I)
    if re.search(r"\bkal\b", phrase, re.I):
        past = re.search(r"\b(?:did|was|were|had|sent|called|completed|finished|bought|paid)\b", phrase, re.I)
        phrase = re.sub(r"\bkal\b", "yesterday" if past else "tomorrow", phrase, flags=re.I)
    return phrase


def normalize_when(when: str) -> str:
    """Spoken day and time words -> the digit form schedules.parse_schedule reads."""
    return " ".join(normalize_schedule_phrase(normalize_days(when)).split())


def _eval_node(node: ast.AST) -> float | int | None:
    if isinstance(node, ast.Expression):
        return _eval_node(node.body)
    if isinstance(node, ast.Constant) and isinstance(node.value, (int, float)) and not isinstance(node.value, bool):
        if abs(node.value) > _MAX_ABS:
            return None
        return node.value
    if isinstance(node, ast.UnaryOp) and isinstance(node.op, (ast.UAdd, ast.USub)):
        value = _eval_node(node.operand)
        if value is None:
            return None
        return -value if isinstance(node.op, ast.USub) else value
    if isinstance(node, ast.BinOp) and isinstance(node.op, (ast.Add, ast.Sub, ast.Mult, ast.Div)):
        left = _eval_node(node.left)
        right = _eval_node(node.right)
        if left is None or right is None:
            return None
        if isinstance(node.op, ast.Add):
            return left + right
        if isinstance(node.op, ast.Sub):
            return left - right
        if isinstance(node.op, ast.Mult):
            return left * right
        if right == 0:
            return None
        return left / right
    return None


def _format_value(value: float | int) -> str:
    if isinstance(value, float) and value.is_integer() and abs(value) <= _MAX_ABS:
        return str(int(value))
    if isinstance(value, float):
        return f"{value:.10g}"
    return str(value)


def parse_arithmetic(text: str) -> tuple[str, str] | None:
    """Parse a spoken sum into (calculator expression, result), or None.

    "thirty five times forty four" -> ("35*44", "1540"). Only numbers,
    + - * / and parentheses are accepted; anything else returns None.
    """
    if not isinstance(text, str):
        return None
    expr = " ".join(text.strip().lower().split())
    if not expr:
        return None
    expr = re.sub(r"^(?:what(?:'s|\s+is)|whats|calculate|compute|work\s+out|do)\s+", "", expr).strip()
    expr = re.sub(r"\s+(?:on\s+(?:the\s+)?calculator|please|equals?)\b.*$", "", expr).strip()
    expr = expr.strip(" ?!=.")
    expr = numbers_to_digits(expr)
    for pattern, op in _OP_RE:
        expr = pattern.sub(f" {op} ", expr)
    expr = _X_RE.sub(" * ", expr)
    expr = expr.replace("×", "*").replace("÷", "/").replace("−", "-")
    if not expr or re.search(r"[^0-9+\-*/().\s]", expr):
        return None
    if re.search(r"\d\s+\d", expr):
        return None
    expr = re.sub(r"\s+", "", expr)
    if not expr or not re.search(r"\d", expr):
        return None
    if len(expr) > 160:
        return None
    try:
        tree = ast.parse(expr, mode="eval")
    except SyntaxError:
        return None
    value = _eval_node(tree)
    if value is None or not isinstance(value, (int, float)) or not math.isfinite(value) or abs(value) > _MAX_ABS:
        return None
    return expr, _format_value(value)
