"""Client contract/integration tests; the subprocess in these tests is a protocol fixture, not an LLM."""
import json
import os
import sys
import tempfile
import threading
import time
import unittest
from pathlib import Path
from unittest.mock import patch
from PySide6.QtCore import QTimer
from PySide6.QtTest import QTest
from PySide6.QtWidgets import QApplication, QPlainTextEdit

import harmony_conexy_bridge as bridge
from engine import Turn
from harmony import Window

FIXTURE = r"""
import json,sys,time,os
def send(**row):
    print(json.dumps(row),flush=True)
def get():
    return json.loads(sys.stdin.readline())
scenario=sys.argv[1]
send(type="hello",protocol=1,engine="ConexyAgentRunner",upstream="rev" if scenario=="bad_hello" else "ad30a756dcbf4645275d90815432a26a42fbe92b")
s=get()
assert s["protocol"]==1 and s["type"]=="start" and s["model"]=="local-fixture"
assert s["key"] not in str(os.environ) if s["key"] else True
if scenario=="style":
    assert s["personaIndex"]==6 and s["stage"]=="review" and s["styleNote"]=="friendly" and "file_write" not in s["tools"]
if scenario=="hang":
    while True: time.sleep(.1)
if scenario in ("write","refuse","readonly","chat"):
    send(type="tool",id="item1",name="file_write",args={"path":"result.txt","content":"passed\n"})
    o=get()
    if o["type"]=="cancel": sys.exit(0)
    assert o["type"]=="tool_result" and o["id"]=="item1"
    assert o["error"]==(scenario in ("chat","readonly"))
elif scenario=="bash":
    send(type="tool",id="item1",name="bash",args={"command":"echo CONTRACT_CHECK","description":"display test marker"})
    o=get(); assert o["executed"] is True and "CONTRACT_CHECK" in o["output"] and o["error"] is False
elif scenario=="read":
    send(type="tool",id="item1",name="file_read",args={"path":"result.txt","offset":1,"limit":1})
    o=get(); assert "2: second" in o["output"] and not o["error"]
elif scenario=="duplicate":
    for _ in range(2):
        send(type="tool",id="same",name="file_read",args={"path":"result.txt"})
        get()
if scenario=="inline":
    send(type="delta",text="Hello <thi");send(type="delta",text="nk>NOT_VISIBLE</thi");send(type="delta",text="nk> world")
else:
    send(type="delta",text="Hello ");send(type="delta",text="world")
send(type="done",status="completed",text="Hello world")
"""


class ProtocolTest(unittest.TestCase):
    def setUp(self):
        self.temp=tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root=Path(self.temp.name).resolve()
        self.project=self.root/"project"
        self.project.mkdir()
        self.events=[]
        self.stop=threading.Event()
        self.fixture=self.root/"fixture.py"
        self.fixture.write_text(FIXTURE)
        self.messages=[dict(role="system",content="test"),dict(role="user",content="test")]

    def argv(self,scenario):
        return [sys.executable,"-I",str(self.fixture),scenario]

    def run_scenario(self,scenario,**kwargs):
        with patch.object(bridge,"host_command",return_value=self.argv(scenario)):
            bridge.run_conexy(self.project,"http://127.0.0.1:8080/v1","local-fixture","SYNTHETIC_ABCDEF012","",
                self.messages,lambda k,v:self.events.append((k,v)),lambda v: True,self.stop,**kwargs)

    def test_scoped_modes_deny_even_if_host_asks_for_write(self):
        for mode,kwargs in [("readonly",{"readonly":True}),("chat",{"chat_only":True})]:
            with self.subTest(mode=mode):
                self.run_scenario(mode,**kwargs)
                self.assertFalse((self.project/"result.txt").exists())
                self.assertFalse(any(k=="begin" for k,v in self.events))

    def test_no_fallback_on_untrusted_hello(self):
        with self.assertRaisesRegex(bridge.CoreError,"Core protocol"):
            self.run_scenario("bad_hello")
        self.assertEqual(self.events,[])

    def test_protocol_error_for_duplicate_tool_request(self):
        (self.project/"result.txt").write_text("ok")
        with self.assertRaisesRegex(bridge.CoreError,"Core protocol"):
            self.run_scenario("duplicate")
        self.assertEqual(1,len([k for k,v in self.events if k=="begin"]))

    def test_delayed_frame_is_cancellable(self):
        cancel=threading.Timer(.25,self.stop.set)
        cancel.start()
        self.addCleanup(cancel.join)
        started=time.monotonic()
        with self.assertRaises(InterruptedError):
            self.run_scenario("hang")
        self.assertLess(time.monotonic()-started,4)

    def test_hidden_answer_filter_and_final_no_double(self):
        self.run_scenario("inline")
        self.assertEqual("Hello  world","".join(v for k,v in self.events if k=="text"))
        self.events.clear()
        self.run_scenario("inline",streaming=False)
        self.assertEqual([("text","Hello  world")],self.events)

    def test_actual_gui_entry_selection_review_and_persistence(self):
        app=QApplication.instance() or QApplication([])
        state=self.root/"Canterlot-state"
        w=Window(state)
        self.addCleanup(w.close)
        w.cfg["model"]="local-fixture"
        w.cfg["base"]="http://127.0.0.1:18080/v1"
        w.select(0)
        w.show()
        w.openProject(self.project)
        self.assertEqual(w.windowTitle(),"Canterlot Studio")
        self.assertEqual(w.people.count(),11)
        self.assertFalse(w.planMode.isVisible())
        decision=[]
        accept=False
        def respond():
            dialog=app.activeModalWidget()
            if dialog is not None:
                decision.append(dialog.findChild(QPlainTextEdit).toPlainText())
                (dialog.accept if accept else dialog.reject)()
        timer=QTimer()
        timer.timeout.connect(respond)
        timer.start(20)
        self.addCleanup(timer.stop)
        for scenario in ("refuse","write"):
            accept=scenario=="write"
            with patch.object(bridge,"host_command",return_value=self.argv(scenario)), patch("harmony.vault",return_value=""):
                w.input.setPlainText("Create result.txt")
                w.send.click()
                deadline=time.monotonic()+7
                while w.busy and time.monotonic()<deadline: QTest.qWait(20)
                self.assertFalse(w.busy,w.status.text())
                self.assertEqual(accept,(self.project/"result.txt").exists())
        self.assertEqual(len(decision),2)
        self.assertTrue(all("result.txt" in msg for msg in decision))
        self.assertEqual((self.project/"result.txt").read_text(),"passed\n")
        self.assertIn("Hello world",w.log.toPlainText())
        self.assertIn("Conexy",w.usage.text())
        w.close()
        w2=Window(state)
        self.addCleanup(w2.close)
        w2.openProject(self.project)
        self.assertIn("Hello world",w2.log.toPlainText())

    def test_stage_and_persona_are_explicit_and_never_grant_write(self):
        self.run_scenario("style",stage="review",persona_index=6,style_note="friendly",readonly=True)
        for kwargs in ({"persona_index":True},{"stage":"write"},{"style_note":"x"*2001}):
            with self.assertRaises(bridge.CoreError):
                self.run_scenario("style",**kwargs)
        with self.assertRaisesRegex(ValueError,"Credentials in request data"):
            self.run_scenario("style",style_note="SYNTHETIC_ABCDEF012")
 
    def test_verified_shell_acknowledgement(self):
        self.run_scenario("bash")

    def test_started_survives_timeout_but_not_launch_failure(self):
        def run_case(launcher):
            with patch("engine.run",side_effect=launcher):
                return bridge._run_tool({"id":"abc","name":"bash","args":{"command":"echo noop"}},
                    ["bash"],set(),self.project,"",False,Turn(),None,lambda *_:None,lambda _:True,self.stop)
        def timedout(*a, on_started, **kw):
            on_started()
            raise TimeoutError("Command time or output limit")
        self.assertEqual(run_case(timedout)[-2:],(True,True))
        self.assertEqual(run_case(OSError("Did not spawn"))[-2:],(True,False))

    def test_line_offsets_and_untrusted_fields(self):
        (self.project/"result.txt").write_text("first\nsecond\nthird")
        self.run_scenario("read")
        with self.assertRaises(ValueError):
            bridge._adapt(self.project,"workspace_list_files",{"path":"../else"},Turn())
        with self.assertRaises(ValueError):
            bridge._adapt(self.project,"bash",{"command":"echo noop","run_in_background":True},Turn())
