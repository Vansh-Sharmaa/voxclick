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
_SCALES = {"hundred": 100, "thousand": 1000}
_ALL_WORDS = tuple(_UNITS) + tuple(_TENS) + tuple(_SCALES)
_WORD_ALT = "|".join(sorted(_ALL_WORDS, key=len, reverse=True)) + "|point"
_NUMBER_RUN = re.compile(rf"\b(?:{_WORD_ALT})(?:\s+(?:{_WORD_ALT}))*\b")

_OPERATORS: tuple[tuple[str, str], ...] = (
    (r"\bmultiplied\s+by\b", "*"),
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
    total = 0
    current = 0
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
        elif token == "hundred":
            current = (current or 1) * 100
        elif token == "thousand":
            total += (current or 1) * 1000
            current = 0
        else:
            return None
        i += 1
    return total + current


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
        if isinstance(value, float):
            return f"{value:g}"
        return str(value)

    return _NUMBER_RUN.sub(repl, cleaned)


def normalize_schedule_phrase(when: str) -> str:
    """Spoken time phrase -> the digit form schedules.parse_schedule expects."""
    phrase = numbers_to_digits(" ".join(str(when or "").strip().lower().split()))
    phrase = re.sub(r"\bat\s+(\d{1,2})\s+(\d{2})(?=\s|$)", r"at \1:\2", phrase)
    return phrase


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
