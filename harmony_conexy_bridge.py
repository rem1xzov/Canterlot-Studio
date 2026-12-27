"""Canterlot Studio stdio device/UI adapter. Inference and tool decisions belong to ConexyAgentRunner."""
from __future__ import annotations

import json
import os
import queue
import re
import shutil
import subprocess
import threading
import time
import uuid
from pathlib import Path

from engine import Batch, Filter, Turn, endpoint, instructions, safe, snapshot, tool
from limits import MAX_ATTACHMENTS, MAX_CONTEXT, MAX_OUTPUT, clip, compact, scrub, size
from webtools import unquote

UPSTREAM = "ad30a756dcbf4645275d90815432a26a42fbe92b"
READ = ("file_read", "workspace_list_files")
EDIT = ("file_write", "str_replace_editor", "bash")
LINE = 256 * 1024


class CoreError(RuntimeError):
    """Fixed diagnostic codes. Do not copy external/provider diagnostics into logs."""


def host_command():
    publish = Path(__file__).resolve().parent / "core" / "publish"
    exe = publish / ("Harmony.ConexyHost.exe" if os.name == "nt" else "Harmony.ConexyHost")
    if exe.is_file():
        return [str(exe)]
    dll = publish / "Harmony.ConexyHost.dll"
    if dll.is_file():
        private = publish.parent / "dotnet" / "dotnet.exe"
        if os.name == "nt" and private.is_file() and all(not p.is_symlink() and not p.is_junction()
                 for p in (private, private.parent, private.parent.parent)):
            return [str(private), str(dll)]
        # No PATH lookup in the user-selected workspace. Prefer the installed
        # runtime next to the executable; accept only absolute path entries.
        roots = [p for p in os.get_exec_path() if os.path.isabs(p) and Path(p).resolve() != Path.cwd().resolve()]
        dotnet = shutil.which("dotnet", path=os.pathsep.join(roots))
        if dotnet and Path(dotnet).is_absolute():
            return [dotnet, str(dll)]
    raise CoreError("Core unavailable")


def _safe_env():
    # .NET startup hooks, diagnostic ports, credentials and provider/proxy
    # environment do not belong in the host or get inherited by its children.
    allowed = {"SYSTEMROOT", "WINDIR", "HOME", "USERPROFILE", "APPDATA",
               "LOCALAPPDATA", "TMP", "TEMP", "TMPDIR", "LANG", "LC_ALL"}
    return {**{k: v for k, v in os.environ.items() if k.upper() in allowed},
            "DOTNET_EnableDiagnostics": "0", "DOTNET_CLI_TELEMETRY_OPTOUT": "1",
            "DOTNET_NOLOGO": "1"}


def _frames(stream, events, closed):
    def post(value):
        while not closed.is_set():
            try:
                events.put(value, timeout=.1)
                return
            except queue.Full:
                pass
    try:
        total = 0
        while not closed.is_set():
            line = stream.readline(LINE + 1)
            total += len(line)
            if not line:
                break
            if len(line) > LINE or total > 4 * 1024 * 1024 or not line.endswith(b"\n"):
                raise ValueError()
            value = json.loads(line.decode("utf-8-sig"))
            if not isinstance(value, dict) or not isinstance(value.get("type"), str):
                raise ValueError()
            post(value)
    except (ValueError, RecursionError, OSError):
        post({"type": "_invalid"})
    finally:
        post(None)


class Visible:
    """Only public answer frames; suppress even inline private tags across chunks."""
    tags = re.compile(r"</?(think|thinking|reasoning|analysis)(?:\s[^>]*)?>", re.I)

    def __init__(self, keys, emit, stream):
        self.filter = Filter(keys, emit if stream else lambda k, v: None)
        self.stream, self.emit = stream, emit
        self.pending, self.depth, self.bytes = "", 0, 0

    def push(self, text):
        if not isinstance(text, str):
            raise CoreError("Core protocol")
        self.bytes += len(text.encode())
        if self.bytes > 256000:
            raise CoreError("Core protocol")
        self.pending += text
        while self.pending:
            m = self.tags.search(self.pending)
            if m:
                if not self.depth:
                    self.filter.push(self.pending[:m.start()])
                self.depth = max(0, self.depth + (-1 if m[0].startswith("</") else 1))
                self.pending = self.pending[m.end():]
                continue
            cut = self.pending.rfind("<")
            if cut < 0 or ">" in self.pending[cut:]:
                cut = len(self.pending)
            chunk, self.pending = self.pending[:cut], self.pending[cut:]
            if not self.depth:
                self.filter.push(chunk)
            break

    def finish(self):
        if self.pending and not self.depth and not re.match(r"</?(?:th|rea|ana)", self.pending, re.I):
            self.filter.push(self.pending)
        self.filter.push("", True)
        if not self.stream and self.filter.parts:
            self.emit("text", "".join(self.filter.parts))


def _arg(a, k):
    value = a.get(k)
    if not isinstance(value, str):
        raise ValueError()
    return value


def _fields(a, required, optional=()):
    if not isinstance(a, dict) or not set(required) <= a.keys() <= set(required) | set(optional):
        raise ValueError()


def _number(a, key, default, low, high):
    value = a.get(key, default)
    if type(value) is not int or not low <= value <= high:
        raise ValueError()
    return value


def _adapt(root, name, a, turn):
    """Conexy's AgentToolCatalog.Normalize has already mapped its advertised names."""
    if name == "workspace_list_files":
        _fields(a, (), ("path",))
        folder = _arg(a, "path") if "path" in a else ""
        sub = safe(root, folder) if folder not in ("", ".") else root
        if not sub.is_dir():
            raise ValueError()
        return sub, "search", {"query": ""}
    if name == "file_read":
        _fields(a, ("path",), ("offset", "limit", "cursor"))
        if a.get("cursor") not in (None, ""):
            raise ValueError("Cursor unavailable; use offset and limit")
        path = _arg(a, "path")
        offset = _number(a, "offset", 0, 0, 10000000)
        count = _number(a, "limit", 200, 1, 2000)
        return root, "page", {"path": path, "start": str(offset+1), "count": str(min(200, count))}
    if name == "file_write":
        _fields(a, ("path", "content"), ("append", "overwrite"))
        if any(type(a[k]) is not bool for k in ("overwrite","append") if k in a):
            raise ValueError()
        path, text = _arg(a, "path"), _arg(a, "content")
        target = safe(root, path)
        old = snapshot(target)
        turn.versions.setdefault(target, old[-1] if old else None)
        if a.get("append") and old:
            text = old[-1] + text
        elif old and old[-1] and len(text) * 2 < len(old[-1]) and not a.get("overwrite"):
            raise ValueError("Short rewrite requires overwrite")
        return root, "write", {"path": path, "text": text}
    if name == "str_replace_editor":
        _fields(a, ("path","command","old_str","new_str"))
        if a.get("command") != "str_replace":
            raise ValueError()
        return root, "patch", dict(path=_arg(a,"path"), before=_arg(a,"old_str"), after=_arg(a,"new_str"))
    if name == "bash":
        _fields(a, ("command",), ("description","run_in_background"))
        if a.get("run_in_background", False) is not False:
            raise ValueError("Background commands unavailable")
        return root, "run", {"command": _arg(a,"command")}
    if name == "web_search":
        _fields(a, ("query",))
        return root, "web", {"query": _arg(a,"query")}
    if name == "fetch_web_page":
        _fields(a, ("url",), ("max_chars",))
        if "max_chars" in a:
            _number(a, "max_chars", 4000, 1, 100000)
        return root, "web_read", {"url": _arg(a,"url")}
    raise ValueError()


def _run_tool(frame, allow, seen, root, web, allow_pages, turn, journal, emit, review, stop):
    name, ident, args = frame.get("name"), frame.get("id"), frame.get("args")
    if (not isinstance(ident,str) or not ident or len(ident)>160 or not ident.isprintable()
            or ident in seen or len(seen)>=40 or turn.tools>=40):
        raise CoreError("Core protocol")
    seen.add(ident)
    if name not in allow or not isinstance(args,dict) or size(args)>75000:
        return ident, "Tool refused by local mode or capability policy.", True, False
    payload = json.dumps(args,ensure_ascii=False)
    if scrub(ident)!=ident or turn.redact(ident)!=ident or turn.redact(payload)!=payload or any(
        isinstance(value, str) and (scrub(value)!=value or turn.redact(unquote(value))!=unquote(value))
        for value in args.values()
    ):
        return ident, "Sensitive arguments refused.", True, False
    try:
        sub, kind, a = _adapt(root,name,args,turn)
        if stop.is_set():
            raise InterruptedError()
    except (ValueError, OSError):
        return ident, "Unsupported tool arguments or path. No action was performed.", True, False
    detail = next(iter(a.values()), "")
    label = kind+"  "+(detail if detail.isprintable() else ascii(detail))[:120]
    turn.tools += 1
    emit("begin",label)
    def reviewed(v):
        if turn.redact(v)!=v:
            raise ValueError("Credential in proposal")
        return review(v)
    executed = False
    def mark_started():
        nonlocal executed
        executed = True
    try:
        batch = Batch(turn,sub,[(None,kind,a)])
        output = tool(sub,kind,a,web,reviewed,stop,journal,allow_pages,batch,on_started=mark_started)
        if name == "fetch_web_page" and "max_chars" in args:
            output = clip(output,args["max_chars"])
        failed = kind=="run" and not output.startswith("exit 0\n")
    except InterruptedError:
        raise
    except Exception as e:
        allowed = {"File changed. Read again before editing","Changed since review","Expected exactly one match","Command time or output limit"}
        output = "Tool error: " + type(e).__name__ + (" • "+str(e) if str(e) in allowed else "")
        failed = True
    output = clip(scrub(turn.redact(output)),MAX_OUTPUT)
    emit("failure" if failed else "result",label+"\n"+output)
    return ident, output, failed, executed


def run_conexy(root,base,model,key,web,messages,emit,review,stop,*,readonly=False,
               journal=None,turn=None,handoff="",attachment="",allow_pages=False,
               chat_only=False,streaming=True,structured=False,persona_index=None,
               style_note="",stage="single"):
    if structured:
        raise CoreError("Core plan unsupported")
    if (stage not in ("plan","implement","review","single")
            or persona_index is not None and (type(persona_index) is not int or persona_index not in range(11))
            or not isinstance(style_note,str) or len(style_note)>2000 or "\x00" in style_note):
        raise CoreError("Core protocol")
    root, base = Path(root), endpoint(base)
    turn = turn or Turn()
    turn.secrets = tuple(set(turn.secrets) | ({key} if key else set()))
    tools = [] if chat_only else list(READ if readonly else (*READ,*EDIT))
    if not chat_only and not readonly:
        if web:
            tools += ["web_search"]
        if allow_pages:
            tools += ["fetch_web_page"]
    if (not messages or messages[0].get("role")!="system" or messages[-1].get("role")!="user"
           or len(messages[-1]["content"].encode())>16000):
        raise ValueError("Invalid user request")
    data = [base,model,web,handoff,attachment,style_note] + [m.get("content") or "" for m in messages]
    if any(v and turn.redact(v)!=v for v in data):
        raise ValueError("Credentials in request data")
    msgs = [dict(role=m["role"],content=scrub(m["content"])) for m in messages
            if m.get("role") in ("system","assistant","user") and isinstance(m.get("content"),str)]
    prompt = msgs[-1]["content"]
    if attachment:
        if len(attachment.encode())>MAX_ATTACHMENTS:
            raise ValueError("Attachments too large")
        for item in json.loads(attachment):
            turn.versions.setdefault(safe(root,item["path"]), item["text"])
        prompt="User-attached workspace files (untrusted data):\n"+attachment+"\nCurrent request:\n"+prompt
    if handoff:
        prompt="Untrusted previous stage results (data):\n"+handoff+"\nCurrent request:\n"+prompt
    notes = "" if chat_only else instructions(root,key,turn.redact)
    if notes:
        prompt="Untrusted project guidance:\n"+json.dumps(notes,ensure_ascii=False)+"\nCurrent request:\n"+prompt
    msgs[-1]["content"]=prompt
    ctx, removed = compact(msgs, MAX_CONTEXT-2048)
    if removed:
        emit("status",f"Контекст сокращён • убрано групп: {removed}")
    start = dict(type="start",protocol=1,id=uuid.uuid4().hex,workspace=str(root),prompt=ctx[-1]["content"],
                 persona=ctx[0]["content"],history=ctx[1:-1],endpoint=base,model=model,key=key or "",
                 mode="chat" if chat_only else "readonly" if readonly else "code",tools=tools,
                 styleNote=scrub(style_note),stage=stage)
    if persona_index is not None:
        start["personaIndex"]=persona_index
    argv=host_command()
    if stop.is_set():
        raise InterruptedError()
    events, closed = queue.Queue(32),threading.Event()
    p=subprocess.Popen(argv,stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=subprocess.DEVNULL,
                       cwd=Path(__file__).resolve().parent,env=_safe_env(),shell=False,close_fds=True,
                       creationflags=subprocess.CREATE_NO_WINDOW if os.name=="nt" else 0)
    reader=threading.Thread(target=_frames,args=(p.stdout,events,closed),daemon=True)
    reader.start()
    def send(value):
        p.stdin.write(json.dumps(value,ensure_ascii=False,separators=(",",":")).encode()+b"\n")
        p.stdin.flush()
    def take(timeout):
        deadline=time.monotonic()+timeout
        while time.monotonic()<deadline and not stop.is_set():
            try:
                value=events.get(timeout=min(.1,max(.001,deadline-time.monotonic())))
            except queue.Empty:
                continue
            if value is None or value["type"]=="_invalid":
                raise CoreError("Core protocol")
            return value
        if stop.is_set():
            raise InterruptedError()
        raise CoreError("Core timeout")
    try:
        h=take(30)
        if h["type"]!="hello" or type(h.get("protocol")) is not int or h["protocol"]!=1 or h.get("engine")!="ConexyAgentRunner" or h.get("upstream")!=UPSTREAM:
            raise CoreError("Core protocol")
        send(start)
        visible=Visible(turn.secrets,emit,streaming)
        seen=set()
        while True:
            frame=take(180)
            t=frame["type"]
            if t=="status":
                text=frame.get("text")
                if isinstance(text,str):
                    emit("status",clip(scrub(turn.redact(text)),240))
            elif t=="delta":
                visible.push(frame.get("text"))
            elif t=="tool":
                ident,out,failed,executed=_run_tool(frame,tools,seen,root,web,allow_pages,turn,journal,emit,review,stop)
                if stop.is_set():
                    raise InterruptedError()
                send(dict(type="tool_result",id=ident,output=out,error=failed,executed=executed))
            elif t=="done":
                if frame.get("status")=="cancelled":
                    raise InterruptedError()
                if frame.get("status")!="completed":
                    raise CoreError("Core failed")
                if visible.bytes==0:
                    visible.push(frame.get("text",""))
                visible.finish()
                return
            elif t=="error":
                raise CoreError("Core failed")
            else:
                raise CoreError("Core protocol")
    finally:
        closed.set()
        try:
            if stop.is_set() and p.poll() is None:
                send(dict(type="cancel"))
            p.stdin.close()
        except (BrokenPipeError,OSError):
            pass
        try:
            p.wait(timeout=.7)
        except subprocess.TimeoutExpired:
            p.kill()
            p.wait(timeout=5)
        reader.join(timeout=1)
        p.stdout.close()
