"""Private, reproducible projection of a pinned owner-authorized Conexy checkout.

No server configuration, Git history, content, web entry point or generated file
is copied. Files come from the pinned Git object, never a modified working tree.
"""
import argparse, subprocess, hashlib, tempfile, shutil
from pathlib import Path
ROOT=Path(__file__).resolve().parent
PIN="ad30a756dcbf4645275d90815432a26a42fbe92b"
def main():
    p=argparse.ArgumentParser()
    p.add_argument("checkout",type=Path)
    p.add_argument("--out",type=Path,default=ROOT/".upstream")
    a=p.parse_args()
    def git(*args): return subprocess.check_output(["git","-C",str(a.checkout),*args])
    if git("rev-parse","HEAD").decode().strip()!=PIN: raise SystemExit("Incorrect Conexy revision")
    out=a.out.resolve()
    if out.exists(): raise SystemExit("Output already exists; choose a fresh build directory")
    out.parent.mkdir(parents=True,exist_ok=True)
    with tempfile.TemporaryDirectory(dir=out.parent) as temp:
        dest=Path(temp)/"stage"; dest.mkdir()
        entries=git("ls-tree","-r","-z",PIN,"ConexyAI","ConexyAI.Shared").split(b"\0")
        for entry in entries:
            if not entry: continue
            meta,path=entry.split(b"\t",1); rel=path.decode()
            if not rel.endswith((".cs",".csproj")) or rel=="ConexyAI/Program.cs": continue
            if meta.split()[0]!=b"100644": raise SystemExit("Unexpected entry")
            target=dest/rel; target.parent.mkdir(parents=True,exist_ok=True)
            target.write_bytes(git("cat-file","blob",meta.split()[2].decode()))
        def insert(rel,anchor,change):
            path=dest/rel; s=path.read_bytes()
            if s.count(anchor.encode())!=1: raise SystemExit(f"Anchor mismatch: {rel}")
            path.write_bytes(s.replace(anchor.encode(),change.encode()))
        cs="ConexyAI/ConexyAI.csproj"
        insert(cs,"<TargetFramework>", "<OutputType>Library</OutputType>\n        <IsPublishable>false</IsPublishable>\n        <TargetFramework>")
        runner="ConexyAI/Service/ConexyAgentRunner.cs"
        insert(runner,"    internal bool IsToolAllowed(string tool) =>", """    // The local host is a further restriction, never a grant outside the upstream profile.
    public Func<string, bool>? LocalCapability { get; init; }
    public Func<LlmToolCall, CancellationToken, Task<ConexyToolResult>>? LocalDispatch { get; init; }
    internal bool IsToolAllowed(string tool) =>
        LocalCapability != null && tool != Expand && !LocalCapability(tool) ? false :""")
        dispatch="ConexyAI/Service/ConexyAgentRunner.Dispatch.cs"
        insert(dispatch,"            var root = doc.RootElement;", """            var root = doc.RootElement;
            if (LocalDispatch is not null && toolCall.Function.Name != "todo_write")
            {
                if (!IsToolAllowed(toolCall.Function.Name) || LocalCapability?.Invoke(toolCall.Function.Name) != true)
                    return new(toolCall.Id, "Tool not enabled in the local client.", true);
                return await LocalDispatch(toolCall, ct);
            }""")
        (dest/".source-revision").write_text(PIN+"\n")
        dest.rename(out)
if __name__=="__main__": main()
