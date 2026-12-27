"""Bounded read-only project inspection. No model API or shell."""

import os, re, subprocess, tempfile, time
from pathlib import Path, PureWindowsPath
from engine import safe, read
from limits import clip


def search(root, term, stop):
    results = []
    scanned = 0
    deadline = time.monotonic() + 8
    q = term.strip().casefold()
    for parent, dirs, files in os.walk(root, followlinks=False):
        if stop.is_set():
            raise InterruptedError()
        if time.monotonic() > deadline:
            return results, True
        base = Path(parent).relative_to(root)
        dirs.sort()
        for part in dirs.copy():
            try:
                if part.casefold() in (
                    "node_modules",
                    "build",
                    "dist",
                    "__pycache__",
                    "venv",
                    "wheelhouse",
                ):
                    raise ValueError()
                safe(root, (base / part).as_posix())
            except (OSError, ValueError):
                dirs.remove(part)
        for part in sorted(files):
            if stop.is_set():
                raise InterruptedError()
            scanned += 1
            if len(results) >= 300 or scanned > 5000 or time.monotonic() > deadline:
                return results, True
            name = (base / part).as_posix()
            try:
                p = safe(root, name)
                if not p.is_file():
                    continue
                if not q or q in name.casefold():
                    results.append((name, 0))
                else:
                    for i, line in enumerate(read(p).splitlines(), 1):
                        if q in line.casefold():
                            results.append((name, i))
                            break
            except (OSError, ValueError):
                continue
    return results, False


class GitUnavailable(Exception):
    pass


def metadata(folder, relative, limit=16000000):
    p = folder
    for part in relative.split("/"):
        if (
            not part
            or part.startswith(".")
            or PureWindowsPath(part).is_reserved()
            or part.endswith(".")
            or not re.fullmatch(r"[\w@+-][\w@+.-]*", part)
        ):
            raise GitUnavailable()
        p = p / part
        if p.is_symlink() or p.is_junction() or not p.resolve().is_relative_to(folder):
            raise GitUnavailable()
    if not p.exists():
        return None
    if not p.is_file() or p.stat().st_nlink != 1 or p.stat().st_size > limit:
        raise GitUnavailable()
    return p.read_bytes()


def git_binary(root):
    # Exclude the workspace, relative entries and the current directory on Windows.
    for folder in os.get_exec_path():
        candidate = Path(folder) / ("git.exe" if os.name == "nt" else "git")
        if not candidate.is_absolute() or str(candidate).startswith(
            ("//", chr(92) * 2)
        ):
            continue
        if os.name == "nt":
            import ctypes

            if ctypes.windll.kernel32.GetDriveTypeW(str(candidate.anchor)) not in (
                2,
                3,
            ):
                continue
        if candidate.is_relative_to(root):
            continue
        if (
            candidate.is_file()
            and os.access(candidate, os.X_OK)
            and not candidate.resolve().is_relative_to(root)
        ):
            return candidate.resolve()
    raise GitUnavailable()


class GitView:
    """Use a temporary Git admin area to avoid evaluating repository config, hooks,
    clean filters, external diff programs, worktree redirects or credential helpers.
    Only ordinary full SHA-1 clones with a local .git directory are supported.
    """

    def __init__(self, root):
        self.root = root

    def prepare(self, d):
        root = self.root
        if root.resolve() != root or root.is_junction():
            raise GitUnavailable()
        repo = root / ".git"
        objects = repo / "objects"
        for p in (repo, objects, objects / "info", objects / "pack"):
            if p.is_symlink() or p.is_junction():
                raise GitUnavailable()
        if not objects.is_dir() or (repo / "commondir").exists():
            raise GitUnavailable()
        for item in ("alternates", "http-alternates"):
            ref = objects / "info" / item
            if ref.exists() or ref.is_symlink():
                raise GitUnavailable()
        (d / "refs").mkdir()
        head = metadata(repo, "HEAD", 4096)
        if not head:
            raise GitUnavailable()
        head = head.strip()
        if head.startswith(b"ref: refs/heads/"):
            ref = head[5:].decode()
            pointer = metadata(repo, ref, 256)
            if pointer is None:
                packed = metadata(repo, "packed-refs") or b""
                pointer = next(
                    (
                        line[:40]
                        for line in packed.splitlines()
                        if line[40:] == b" " + head[5:]
                    ),
                    None,
                )
            head = pointer.strip() if pointer else b"ref: refs/heads/unborn"
        if not re.fullmatch(b"[a-f0-9]{40}|ref: refs/heads/unborn", head):
            raise GitUnavailable()
        (d / "HEAD").write_bytes(head + b"\n")
        index = metadata(repo, "index")
        if index is not None:
            (d / "index").write_bytes(index)
        config = metadata(repo, "config", 1000000) or b""
        if re.search(
            rb"(?im)^\s*(partialclone|promisor|objectformat|sparsecheckout|splitindex|refstorage)\s*=",
            config,
        ):
            raise GitUnavailable()
        # Only literal boolean settings that affect line endings, case and mode.
        options = []
        for name, value in re.findall(
            rb"(?im)^\s*(filemode|ignorecase|autocrlf)\s*=\s*(true|false|input)\s*$",
            config,
        ):
            options += ["-c", "core." + name.decode() + "=" + value.decode()]
        env = {
            k: v
            for k, v in os.environ.items()
            if k.upper() in ("SYSTEMROOT", "WINDIR", "TEMP", "TMP", "LANG", "LC_ALL")
        }
        env.update(
            GIT_DIR=str(d),
            GIT_OBJECT_DIRECTORY=str(objects),
            GIT_WORK_TREE=str(root),
            GIT_CONFIG_NOSYSTEM="1",
            GIT_CONFIG_GLOBAL=os.devnull,
            GIT_OPTIONAL_LOCKS="0",
            GIT_NO_LAZY_FETCH="1",
            GIT_NO_REPLACE_OBJECTS="1",
            GIT_ALLOW_PROTOCOL="",
            GIT_TERMINAL_PROMPT="0",
            GIT_ATTR_NOSYSTEM="1",
            HOME=str(d),
            GIT_LITERAL_PATHSPECS="1",
        )
        cmd = [
            str(git_binary(root)),
            "--no-pager",
            "-c",
            "core.fsmonitor=false",
            "-c",
            "core.hooksPath=" + str(d / "disabled"),
            "-c",
            "core.untrackedCache=false",
            "-c",
            "core.quotePath=false",
            "-c",
            "color.ui=false",
            *options,
        ]
        return cmd, env

    def _read(self, args, stop):
        if stop.is_set():
            raise InterruptedError()
        with tempfile.TemporaryDirectory() as temp, tempfile.TemporaryFile() as out:
            cmd, env = self.prepare(Path(temp))
            with subprocess.Popen(
                cmd + args,
                cwd=temp,
                env=env,
                stdin=subprocess.DEVNULL,
                stdout=out,
                stderr=subprocess.DEVNULL,
                creationflags=subprocess.CREATE_NO_WINDOW if os.name == "nt" else 0,
            ) as proc:
                deadline = time.monotonic() + 10
                while proc.poll() is None:
                    if (
                        stop.wait(0.025)
                        or time.monotonic() > deadline
                        or os.fstat(out.fileno()).st_size > 4000000
                    ):
                        proc.kill()
                        if stop.is_set():
                            raise InterruptedError()
                        raise GitUnavailable()
                if proc.returncode or os.fstat(out.fileno()).st_size > 4000000:
                    raise GitUnavailable()
                out.seek(0)
                return out.read(4000000)

    def status(self, stop):
        raw = self._read(
            [
                "status",
                "--porcelain=v1",
                "-z",
                "--no-renames",
                "--ignore-submodules=all",
                "--untracked-files=all",
            ],
            stop,
        )
        entries = []
        hidden = 0
        for line in raw.split(b"\0"):
            if not line:
                continue
            try:
                name = line[3:].decode()
                if "\\" in name:
                    raise ValueError()
                safe(self.root, name)
                if len(entries) >= 500:
                    raise ValueError()
                entries.append((name, line[:2].decode()))
            except (OSError, ValueError):
                hidden += 1
        return entries, hidden

    def diff(self, name, stop, cached=False):
        safe(self.root, name)
        raw = self._read(
            [
                "diff",
                "--no-ext-diff",
                "--no-textconv",
                "--no-color",
                "--no-renames",
                "--ignore-submodules=all",
                *(["--cached"] if cached else []),
                "--",
                name,
            ],
            stop,
        )
        return clip(raw.decode(errors="replace"), 160000)
