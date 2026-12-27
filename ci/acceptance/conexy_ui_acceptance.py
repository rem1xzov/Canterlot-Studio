"""Opt-in Qt to .NET acceptance against two unprivileged 127.0.0.1 fixtures.

Run with a published production Harmony host, a local checkout of ConexyAI's
pinned revision, and that checkout's built ConexyAI.Tests.dll (see argparse).
No paid provider, internet model, production account or real credential is used.
"""
import argparse
import contextlib
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import threading
import time
import uuid
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from unittest.mock import patch

PIN = "ad30a756dcbf4645275d90815432a26a42fbe92b"
WAIT = 35

class Provider(ThreadingHTTPServer):
    daemon_threads = True

    def __init__(self):
        super().__init__(("127.0.0.1", 0), Handler)
        self.req, self.errors = [], []
        self.ready, self.release = threading.Event(), threading.Event()
        self.mode = "edit"
        self.key = "harmony-fixture-" + uuid.uuid4().hex
        self.model = "harmony-fixture-" + uuid.uuid4().hex[:8]
        self.stream_gate=threading.Event()
        self.reply = "Reply-" + uuid.uuid4().hex[:8]
        self.url = f"http://127.0.0.1:{self.server_port}/v1"

    @contextlib.contextmanager
    def running(self):
        t = threading.Thread(target=self.serve_forever, daemon=True)
        t.start()
        try:
            yield self
        finally:
            self.release.set()
            self.shutdown()
            t.join(3)
            self.server_close()

class Handler(BaseHTTPRequestHandler):
    def log_message(self, *_):
        pass

    def do_POST(self):
        s = self.server
        try:
            assert self.path == "/v1/chat/completions", self.path
            assert self.headers.get("Authorization") == "Bearer " + s.key, "wrong or missing recipient key"
            body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
            assert body.get("model") == s.model, f"wrong model {body.get('model')!r}"
            s.req.append(body)
            s.ready.set()
            def call(name, args, index):
                return {"id": f"call_{index}", "type": "function",
                        "function": {"name": name, "arguments": json.dumps(args)}}
            turns = [m for m in body["messages"] if m["role"] == "tool"]
            if s.mode == "stall":
                s.release.wait(15)
            # Tools and arguments here are the published ConexyAI tools, NOT alpha15's Python tool names.
            tools = {r["function"]["name"] for r in body.get("tools", [])}
            if s.mode in ("edit", "deny"):
                assert {"read", "edit"} <= tools, sorted(tools)
            action = None
            if s.mode in ("edit", "deny") and len(turns) == 0:
                action = call("read", {"file_path": "src/stats.js"}, 1)
            elif s.mode in ("edit", "deny") and len(turns) == 1:
                assert "(values.length - 1)" in str(turns[0]["content"]), "model did not receive actual original file"
                action = call("edit", {"file_path": "src/stats.js", "old_string": "(values.length - 1)", "new_string": "values.length"}, 2)
            elif s.mode == "edit" and len(turns) == 2:
                action = call("bash", {"command":"node --test test/stats.test.js"}, 3)
            elif s.mode == "edit" and len(turns) >= 3:
                assert "exit 0" in str(turns[-1]["content"]), "verification result was not received"
            elif s.mode == "offered":
                assert not tools, f"chat-only mode offered agent tools: {sorted(tools)}"
                if not turns:
                    action = call("write", {"file_path":"unexpected.txt", "content":"not authorized in read-only chat"}, 4)
            content = "" if action else s.reply
            msg = {"role": "assistant", "content": content}
            if action:
                msg["tool_calls"] = [action]
            finish = "tool_calls" if action else "stop"
            self.send_response(200)
            if body.get("stream"):
                self.send_header("Content-Type","text/event-stream")
                self.end_headers()
                def chunk(delta, termination=None):
                    pkt = {"choices": [{"index":0,"delta":delta,"finish_reason":termination}]}
                    self.wfile.write(("data: "+json.dumps(pkt)+"\n\n").encode())
                    self.wfile.flush()
                if action:
                    # Split arguments across chunks to exercise original C# accumulator.
                    args = action["function"]["arguments"]
                    chunk({"role":"assistant", "tool_calls":[dict(action, index=0, function={"name":action["function"]["name"], "arguments":args[:2]})]})
                    chunk({"tool_calls":[{"index":0,"function":{"arguments":args[2:]}}]})
                else:
                    if s.mode=="stream":
                        # Flow control proves a visible UI delta before EOF/ordinary completion.
                        chunk({"role":"assistant","content":"PublicPrefix-" + "x"*130})
                        if not s.stream_gate.wait(12):
                            s.errors.append("no visible Qt text before end of provider stream")
                    chunk({"role":"assistant","content":content[:3]})
                    chunk({"content":content[3:]})
                chunk({},finish)
                self.wfile.write(b"data: [DONE]\n\n")
            else:
                data = json.dumps({"choices":[{"index":0,"message":msg,"finish_reason":finish}], "usage":{"prompt_tokens":50,"completion_tokens":12,"total_tokens":62}}).encode()
                self.send_header("Content-Type","application/json")
                self.send_header("Content-Length",str(len(data)))
                self.end_headers()
                self.wfile.write(data)
        except (BrokenPipeError, ConnectionResetError):
            pass
        except Exception as e:
            s.errors.append(str(e) or type(e).__name__)
            self.close_connection = True

def wait(app, check, reason):
    until = time.monotonic() + WAIT
    while time.monotonic() < until:
        app.processEvents()
        if check():
            return
        time.sleep(.015)
    raise AssertionError(reason)

def linux_mapped_core(expected, children):
    """Observe the assembly loaded by a *direct child* launched by this GUI."""
    if not sys.platform.startswith("linux") or not Path("/proc/self/maps").is_file():
        return None
    for pid in children:
        try: lines=Path(f"/proc/{pid}/maps").read_text().splitlines()
        except FileNotFoundError: continue
        for line in lines:
            fields = line.split(maxsplit=5)
            if len(fields)!=6 or not fields[-1].endswith("/ConexyAI.dll"): continue
            if os.path.samefile(fields[-1], expected):
                return True
    return False

def run(opt):
    repo = Path(opt.harmony).resolve()
    upstream = Path(opt.upstream).resolve()
    exe = str(Path(opt.original_tests).resolve())
    src = subprocess.check_output(["git","-C", str(upstream), "rev-parse","HEAD"],text=True).strip()
    assert src == PIN, "ConexyAI checkout doesn't match test pin"
    if not Path(exe).is_file():
        raise FileNotFoundError(exe)
    os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")
    os.environ.update({"HARMONY_ACCEPTANCE":"1","NO_PROXY":"localhost,127.0.0.1,::1","no_proxy":"localhost,127.0.0.1,::1"})
    # Even if the user's global proxy config sends external requests to the web,
    # framework proxy discovery in this integration run may only reach loopback.
    for k in ("HTTP_PROXY","HTTPS_PROXY","ALL_PROXY","http_proxy","https_proxy","all_proxy"):
        os.environ[k] = "http://127.0.0.1:9"
    sys.path.insert(0,str(repo))
    from PySide6.QtWidgets import QApplication, QPlainTextEdit, QPushButton
    from PySide6.QtCore import QTimer
    import harmony
    app = QApplication.instance() or QApplication([])
    summary = {}
    with tempfile.TemporaryDirectory(prefix="conexy-harmony-e2e-") as tmp, Provider().running() as a, Provider().running() as b:
        tmp = Path(tmp)
        stage = tmp/"fixture"; stage.mkdir()
        def eval_(mode):
            return subprocess.run([opt.dotnet,exe,"eval",mode,"--only","fix-mean-bug","--out",str(stage)], capture_output=True,text=True,timeout=60,check=True)
        eval_("--fixture")
        project = stage/"project"
        inspect_ = lambda: (project/"src/stats.js").read_bytes()
        original = inspect_()
        original_tests = hashlib.sha256((project/"test/stats.test.js").read_bytes()).digest()
        eval_("--score")
        assert json.loads((stage/"score.json").read_text())["Functional"] is False
        other = tmp/"unopened-project"; (other/"src").mkdir(parents=True)
        other_file = other/"src/stats.js"; other_marker = "OtherWorkspace_" + uuid.uuid4().hex
        other_file.write_text(other_marker)
        state = tmp/"profile"
        secret_scenarios = [a.key,b.key]
        w = harmony.Window(state)
        w.cfg["base"] = a.url
        w.cfg["model"] = a.model
        w.cfg["routes"] = {"1": b.url}
        w.cfg["models"] = {a.url:{"0":a.model}, b.url:{"1":b.model}}
        def fake_vault(credential):
            return {w.credential(0,a.url):a.key,w.credential(1,b.url):b.key}.get(credential,"")
        reviews, callback_errors, events = [], [], []
        decision = ["reject"]
        def handle():
            dlg = w.reviewDialog
            if dlg is None or dlg.property("fixtureHandled"):
                return
            dlg.setProperty("fixtureHandled", True)
            try:
                view = dlg.findChild(QPlainTextEdit)
                reviews.append(view.toPlainText() if view else "")
                if len(reviews) < 3:
                    assert inspect_() == original, "mutation happened before review approval"
                else:
                    assert "node --test test/stats.test.js" in reviews[-1], "unexpected approval request"
                if decision[0] == "approve":
                    [button for button in dlg.findChildren(QPushButton) if button.text().startswith(("Разрешить", "Allow once"))][0].click()
                else:
                    dlg.reject()
            except Exception as e:
                callback_errors.append(repr(e)); dlg.reject()
        timer = QTimer(); timer.timeout.connect(handle); timer.start(20)
        w.eventReceived.connect(lambda k,v: events.append((k,v)))
        def prompt(q):
            w.input.setPlainText(q)
            w.send.click()
            assert w.busy, "Harmony did not enter its normal running state"
        def finish():
            wait(app,lambda: not w.busy,"Harmony did not reach a terminal state")
            assert not a.errors and not b.errors, {"A":a.errors,"B":b.errors}
            assert not callback_errors, callback_errors
        children = []
        real_popen = subprocess.Popen
        def observed_popen(*args, **kwargs):
            proc = real_popen(*args, **kwargs)
            children.append(proc.pid)
            return proc
        try:
            with patch.object(harmony, "vault", fake_vault), patch.object(subprocess, "Popen", observed_popen):
                w.openProject(project); w.people.setCurrentRow(0); w.select(0); w.show()
                a.mode = "deny"; decision[0] = "reject"
                prompt((stage/"prompt.txt").read_text()); finish()
                assert inspect_() == original and len(reviews)==1, ("denial did not stop mutation or missing UI review", reviews, w.log.toPlainText()[-320:])
                summary["reject"] = "real Qt review; unchanged on disk"
                w.new.click(); a.mode="edit"; a.req.clear(); decision[0]="approve"
                marker = "RecipientA_" + uuid.uuid4().hex
                prompt((stage/"prompt.txt").read_text()+"\n"+marker); finish()
                assert len(reviews) == 3, reviews
                assert len(a.req) >= 4, "missing post-tool assistant turn"
                assert inspect_() == original.replace(b"(values.length - 1)", b"values.length")
                assert hashlib.sha256((project/"test/stats.test.js").read_bytes()).digest() == original_tests
                assert a.reply in w.log.toPlainText(), "terminal reply didn't reach Qt transcript"
                assert any(body.get("stream") for body in a.req)
                eval_("--score")
                score = json.loads((stage/"score.json").read_text())
                assert score["Functional"] and not score["Failures"] and not score["PrecisionNotes"], score
                assert other_file.read_text() == other_marker
                assert other_marker not in json.dumps(a.req), "unopened workspace content reached the provider"
                summary["workspace"] = "the same relative path in the unopened project remained private and unchanged"
                if opt.screenshot:
                    assert w.grab().save(opt.screenshot), "could not capture the actual Qt window"
                summary["upstream_eval"] = {"red_before":True,"green_after": True,"changed":["src/stats.js"],"provider_calls":len(a.req),"gates":len(reviews)}
                # Different profile endpoint and model; no previous recipient's private turn/key.
                w.people.setCurrentRow(1); w.chatOnly.setChecked(True); b.mode="stream"
                prompt("Second recipient; return a short greeting.")
                try:
                    wait(app,lambda: any(k=="text" and "PublicPrefix" in v for k,v in events) or not w.busy, "no live deltas reached Qt")
                    assert w.busy and any(k=="text" and "PublicPrefix" in v for k,v in events), "no Qt text before response completed"
                finally:
                    b.stream_gate.set()
                finish()
                assert b.req and b.reply in w.log.toPlainText()
                received = json.dumps(b.req)
                assert marker not in received and a.key not in received, "cross-recipient data leaked"
                summary["profile"] = "independent endpoint, model, key and context"
                summary["stream"] = "Qt text received before server sent remaining chunks"
                # Chat-only mode should never execute model-proposed writes or prompt for review.
                b.mode="offered"; b.req.clear()
                prompt("Read only chat. No edits."); finish()
                assert b.req and not (project/"unexpected.txt").exists() and len(reviews)==3
                summary["unoffered"] = "file not created; no edit review shown"
                b.mode = "stall"; b.ready.clear(); b.req.clear()
                prompt("Stop the pending call.")
                wait(app,b.ready.is_set,"provider never received cancellable call")
                observed = linux_mapped_core(repo/"core/publish/ConexyAI.dll", children)
                assert observed is not False, "GUI child did not map the packaged original Conexy assembly"
                summary["runtime_assembly"] = "packaged ConexyAI.dll mapped in real GUI child" if observed else "not inspected on this OS"
                started=time.monotonic(); w.stop.click()
                # Provider remains deliberately stalled until the app becomes idle.
                finish()
                elapsed=time.monotonic()-started
                assert elapsed < 10, f"stop waited {elapsed:.1f} seconds for remote completion"
                b.release.set()
                assert w.status.text() in ("Остановлено","Stopped"), w.status.text()
                summary["stop"] = {"pending_http":True, "elapsed_s": round(elapsed,2)}
                log = "\n".join([w.log.toPlainText(), json.dumps(events), *[p.read_text("utf8",errors="replace") for p in state.rglob("*") if p.is_file()]])
                assert all(k not in log for k in secret_scenarios), "synthetic key leaked into state/transcript/events"
                summary["credentials"] = "fake Vault reads only; no key in state, logs or UI events"
        finally:
            b.release.set(); a.release.set(); timer.stop()
            if w.busy:
                w.cancel()
            w.close()
    print(json.dumps(summary,ensure_ascii=False,indent=2))

if __name__ == "__main__":
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument("--harmony",default=".")
    p.add_argument("--screenshot",help="Optional PNG path for the real, successful Qt editor")
    p.add_argument("--upstream",required=True)
    p.add_argument("--original-tests", required=True)
    p.add_argument("--dotnet", default=shutil.which("dotnet") or "dotnet")
    run(p.parse_args())
