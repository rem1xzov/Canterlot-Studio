"""One-turn, opt-in file snapshots. No network, UI or persistence."""
import json
import os
import re
import stat
import unicodedata
from dataclasses import dataclass
from pathlib import Path
from engine import safe
from limits import MAX_ATTACHMENTS as MAX_WIRE, scrub

MAX_FILES = 4
MAX_FILE = 8_192
TEXT_SUFFIXES = frozenset(
    ".py .pyi .js .jsx .ts .tsx .mjs .cjs .cs .cpp .cc .cxx .c .h .hpp .rs .go "
    ".java .kt .swift .rb .php .lua .gd .gdshader .sh .ps1 .sql .html .htm .css "
    ".scss .sass .less .svelte .vue .md .rst .txt .toml .json .yml .yaml .ini "
    ".xml .csproj .fs .fsproj .xaml .bat .cmd .dart .zig .ino .cmake .graphql".split()
)
PRIVATE_NAME = re.compile(r"(?:^|[. _-])(?:secrets?|credentials?|tokens?|passwords?|"
                          r"private[-_]?key|api[-_]?key|service[-_]?account)(?:$|[. _-])", re.I)


class ContextError(ValueError):
    """Public reason codes contain neither file data nor local absolute paths."""


def select_names(root, previous, chosen):
    result = list(previous)
    for path in chosen:
        try:
            name = Path(path).relative_to(root).as_posix()
        except ValueError:
            raise ContextError("path") from None
        if name not in result:
            result.append(name)
    if len(result) > MAX_FILES:
        raise ContextError("count")
    return tuple(result)


def bounded_read(root, name, limit):
    p = safe(root, name)
    before = p.stat()
    if not stat.S_ISREG(before.st_mode) or before.st_nlink != 1:
        raise ContextError("path")
    if before.st_size > limit:
        raise ContextError("size")
    flags = (
        os.O_RDONLY
        | getattr(os, "O_NOFOLLOW", 0)
        | getattr(os, "O_BINARY", 0)
        | getattr(os, "O_NONBLOCK", 0)
    )
    with os.fdopen(os.open(p, flags), "rb") as f:
        st = os.fstat(f.fileno())
        if (
            not os.path.samestat(before, st)
            or not stat.S_ISREG(st.st_mode)
            or st.st_nlink != 1
        ):
            raise ContextError("path")
        raw = f.read(limit + 1)
        if len(raw) > limit:
            raise ContextError("size")
        if not os.path.samestat(st, safe(root, name).stat()):
            raise ContextError("path")
    return raw


def snapshot(root, name):
    try:
        p = safe(root, name)
        if p.suffix.lower() not in TEXT_SUFFIXES and p.name.casefold() not in (
            "makefile",
            "dockerfile",
            "license",
            "readme",
        ):
            raise ContextError("type")
        if any(PRIVATE_NAME.search(part) for part in Path(name).parts):
            raise ContextError("private")
        raw=bounded_read(root,name,MAX_FILE)
    except ContextError:
        raise
    except (OSError, ValueError, RuntimeError):
        raise ContextError("path") from None
    try:
        text = raw.decode("utf8")
    except UnicodeError:
        raise ContextError("type") from None
    if any((unicodedata.category(ch) == "Cc" and ch not in "\r\n\t")
           or unicodedata.bidirectional(ch) in {"LRE","RLE","LRO","RLO","PDF","LRI","RLI","FSI","PDI"} for ch in text):
        raise ContextError("type")
    if scrub(text) != text or scrub(name) != name:
        raise ContextError("private")
    return {"path": name, "text": text}


@dataclass(frozen=True)
class Packet:
    names: tuple
    # Keep one immutable serialization: the approval and transport share these bytes.
    payload: str


def prepare(root, names):
    names = tuple(dict.fromkeys(names))
    if not names or len(names) > MAX_FILES:
        raise ContextError("count")
    data = [snapshot(root, n) for n in names]
    payload = json.dumps(data, ensure_ascii=False, separators=(",", ":"))
    if len(payload.encode()) > MAX_WIRE:
        raise ContextError("budget")
    return Packet(names, payload)


def audience_history(rows, recipients):
    """Only reuse a turn when its whole content was granted to this audience.
    Scope the group as a whole; isolating per stage would leak via the handoff.
    Legacy rows without an explicit audience are visible locally but never replayed.
    """
    required = set(recipients)
    result = []
    eligible = False
    for row in rows[-19:]:
        role = row["role"]
        if role == "user":
            known = row.get("recipients")
            eligible = (not row.get("incomplete") and isinstance(known, list)
                        and bool(required) and required.issubset(known))
        if not eligible or row.get("incomplete") or role not in ("user", "assistant"):
            continue
        if result and result[-1]["role"] == role:
            result[-1]["content"] += "\n\n" + row["name"] + "\n" + row["content"]
        else:
            result.append(dict(role=role, content=row["content"]))
    if result and result[-1]["role"] == "user":
        result.pop()
    return result
