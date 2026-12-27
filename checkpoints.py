"""Session-local undo for reviewed text writes only. Never stages or invokes Git."""

import ctypes, difflib, json, os, sys, tempfile, threading
from pathlib import Path
from dataclasses import dataclass
from engine import approved, safe, snapshot


class Conflict(ValueError):
    pass


def identity(path):
    s = path.stat()
    return s.st_dev, s.st_ino


def exchange(a, b):
    """Atomic Linux filename exchange, preserving the displaced entry for inspection."""
    if not sys.platform.startswith("linux"):
        raise OSError("Unsupported filesystem")
    api = getattr(ctypes.CDLL(None, use_errno=True), "renameat2", None)
    if not api:
        raise OSError("Missing atomic exchange")
    if api(-100, os.fsencode(a), -100, os.fsencode(b), 2):
        raise OSError(ctypes.get_errno(), "Atomic exchange failed")


def windows_swap(target, replacement, backup):
    from ctypes import wintypes

    fn = ctypes.WinDLL("kernel32", use_last_error=True).ReplaceFileW
    fn.argtypes = [wintypes.LPCWSTR] * 3 + [
        wintypes.DWORD,
        ctypes.c_void_p,
        ctypes.c_void_p,
    ]
    fn.restype = wintypes.BOOL
    if not fn(str(target), str(replacement), str(backup), 0, None, None):
        raise ctypes.WinError(ctypes.get_last_error())


def matches(path, expected):
    try:
        if (
            path.is_symlink()
            or path.is_junction()
            or path.stat().st_nlink != 1
            or not path.is_file()
        ):
            return False
        return snapshot(path) == expected
    except (ValueError, OSError):
        return False


@dataclass(frozen=True)
class Change:
    path: str
    before: tuple | None
    after: tuple
    folder: tuple
    stamp: int

    def proposal(self):
        old = self.before[-1] if self.before else ""
        diff = "\n".join(
            difflib.unified_diff(
                self.after[-1].splitlines(),
                old.splitlines(),
                "current",
                "before Canterlot Studio",
                lineterm="",
            )
        )
        return (
            ("RESTORE  " if self.before else "REMOVE NEW FILE  ")
            + ascii(self.path)
            + "\n\n"
            + diff
            + "\n\n"
            + (
                "Full restored text (JSON)\n" + json.dumps(old)
                if self.before
                else "This file did not exist before Canterlot Studio."
            )
        )


class Journal:
    def __init__(self, root):
        self.root = root
        self.root_id = identity(root)
        self.entries = []

    def record(self, name, before, written):
        p = safe(self.root, name)
        if identity(self.root) != self.root_id or not matches(p, written):
            raise Conflict()
        self.entries.insert(
            0, Change(name, before, written, identity(p.parent), p.stat().st_ctime_ns)
        )
        del self.entries[32:]

    def verify(self, entry):
        if not any(e is entry for e in self.entries):
            raise Conflict()
        try:
            p = safe(self.root, entry.path)
            if (
                identity(self.root) != self.root_id
                or identity(p.parent) != entry.folder
                or p.stat().st_ctime_ns != entry.stamp
                or not matches(p, entry.after)
            ):
                raise Conflict()
        except (ValueError, OSError) as ex:
            raise Conflict() from ex
        return p

    def undo(self, entry, review, stop=None):
        stop = stop or threading.Event()
        p = self.verify(entry)
        approved(review, entry.proposal(), stop)
        self.verify(entry)
        expected = self.replace(
            p,
            entry.after,
            entry.before[-1] if entry.before else None,
            entry.before[3] if entry.before else 0,
            lambda: self.verify(entry),
            stop,
        )
        self.entries.remove(entry)
        if expected:
            previous = next((x for x in self.entries if x.path == entry.path), None)
            if previous and previous.after == entry.before:
                self.entries[self.entries.index(previous)] = Change(
                    previous.path,
                    previous.before,
                    expected,
                    identity(p.parent),
                    p.stat().st_ctime_ns,
                )

    def verify_root(self):
        if identity(self.root) != self.root_id:
            raise Conflict()

    @staticmethod
    def replace(p, original, replacement, mode, verify, stop):
        # Temporary entries are on the target volume. Uncertain backups are retained.
        folder = Path(tempfile.mkdtemp(prefix=".harmony-undo-", dir=p.parent))
        restored = folder / "restored"
        displaced = folder / "displaced"
        expected = None
        try:
            if replacement is not None:
                with restored.open("xb") as f:
                    f.write(replacement.encode())
                    f.flush()
                    os.fsync(f.fileno())
                os.chmod(restored, mode & 0o777)
                expected = snapshot(restored)
            verify()
            if stop.is_set():
                raise InterruptedError()
            if expected is None:
                os.rename(p, displaced)
            elif os.name == "nt":
                windows_swap(p, restored, displaced)
            else:
                exchange(p, restored)
                displaced = restored
            if not matches(displaced, original):
                # A writer won the last race. Restore its entry, never discard it.
                if expected is None:
                    if not p.exists() and not p.is_symlink():
                        if os.name == "nt":
                            os.rename(displaced, p)
                        else:
                            os.link(displaced, p, follow_symlinks=False)
                            displaced.unlink()
                elif matches(p, expected):
                    if os.name == "nt":
                        windows_swap(p, displaced, folder / "reverted")
                    else:
                        exchange(p, displaced)
                raise Conflict()
            if expected and not matches(p, expected):
                raise Conflict()
            displaced.unlink()
            return expected
        finally:
            for f in (restored, folder / "reverted"):
                if expected and matches(f, expected):
                    f.unlink()
            try:
                folder.rmdir()
            except OSError:
                pass
