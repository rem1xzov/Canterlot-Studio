"""Independently compare the core projection with Git objects, not its own manifest."""
import argparse
import difflib
import hashlib
import json
from pathlib import Path
import subprocess
import xml.etree.ElementTree as ET

PIN = "ad30a756dcbf4645275d90815432a26a42fbe92b"
ADAPTED = {"ConexyAI/ConexyAI.csproj", "ConexyAI/Service/ConexyAgentRunner.cs", "ConexyAI/Service/ConexyAgentRunner.Dispatch.cs"}
def main(root, checkout):
    project = root/"core/.upstream"
    def git(*args):
        return subprocess.check_output(["git","-C", str(checkout),*args])
    assert git("rev-parse","HEAD").decode().strip() == PIN
    required = {}
    for entry in git("ls-tree","-r","-z",PIN,"ConexyAI","ConexyAI.Shared").split(b"\0"):
        if not entry: continue
        meta, name = entry.split(b"\t",1)
        p = name.decode()
        if p.endswith((".csproj",".cs")) and p!="ConexyAI/Program.cs":
            required[p]=meta.split()[2].decode()
    def source(p):
        return not any(x in (".git","bin","obj","publish") for x in p.relative_to(project).parts)
    actual = {p.relative_to(project).as_posix() for p in project.rglob("*") if source(p) and p.is_file()}
    assert actual == set(required) | {".source-revision"}, {"extra":actual - set(required)-{".source-revision"},"missing":set(required)-actual}
    changes={}
    for rel, expected in required.items():
        data = (project/rel).read_bytes()
        digest=hashlib.sha1(b"blob "+str(len(data)).encode()+b"\0"+data).hexdigest()
        if digest == expected: continue
        assert rel in ADAPTED, f"unlisted modified source {rel}"
        diff=list(difflib.unified_diff(git("cat-file","blob",expected).decode().splitlines(),data.decode().splitlines(),n=0))
        removed=[s[1:] for s in diff if s.startswith("-") and not s.startswith("---")]
        added=[s[1:] for s in diff if s.startswith("+") and not s.startswith("+++")]
        changes[rel]={"added":len(added),"removed":len(removed)}
        # Do not silently bless swaps of loop/transport/cancellation or replaced class bodies.
        assert not removed, f"original lines removed from {rel}"
        assert len(added) < 70, f"large undocumented divergence in {rel}"
    assert set(changes)==ADAPTED, changes
    refs=[e.get("Include","") for e in ET.parse(root/"core/Host/Harmony.ConexyHost.csproj").getroot().iter("ProjectReference")]
    assert any(r.endswith("/ConexyAI/ConexyAI.csproj") for r in refs), refs
    print(json.dumps({"pin":PIN,"identical":len(required)-len(changes),"total":len(required),"small_local_additions":changes},indent=2))
if __name__ == "__main__":
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument("--harmony",default=".",type=Path);p.add_argument("--upstream",required=True,type=Path)
    a=p.parse_args();main(a.harmony.resolve(),a.upstream.resolve())
