"""Build a framework-dependent private host. Requires Python 3 and the .NET 9 SDK."""
from pathlib import Path
import argparse, os, subprocess, shutil, tempfile
ROOT=Path(__file__).resolve().parent
def main():
    a=argparse.ArgumentParser()
    a.add_argument("--dotnet",default="dotnet")
    a.add_argument("--restore",action="store_true",help="Restore NuGet packages (downloads when not cached).")
    a.add_argument("--output",type=Path,default=ROOT/"publish")
    ns=a.parse_args()
    state=ROOT/".upstream"/".source-revision"
    if not state.is_file() or state.read_text().strip()!="ad30a756dcbf4645275d90815432a26a42fbe92b":
        raise SystemExit("Prepare the pinned upstream separately: python core/prepare.py <checkout>")
    proj=ROOT/"Host"/"Harmony.ConexyHost.csproj"
    env=dict(os.environ,DOTNET_CLI_TELEMETRY_OPTOUT="1",DOTNET_NOLOGO="1")
    if ns.restore:
        subprocess.run([ns.dotnet,"restore",str(proj),"--disable-parallel","-m:1","-p:NuGetAudit=false"],check=True,env=env)
    subprocess.run([ns.dotnet,"build",str(proj),"-c","Release","--no-restore","-m:1","-p:UseSharedCompilation=false","-p:DebugType=none","-p:DebugSymbols=false",f"-p:PathMap={ROOT.parent}=/src"],check=True,env=env)
    # Copy managed root-level dependencies, not upstream server config, debug symbols,
    # settings, .git, apphosts or unused native Playwright/Whisper binaries.
    source=ROOT/"Host"/"bin"/"Release"/"net9.0"
    ns.output.mkdir(parents=True,exist_ok=True)
    for name in ("Harmony.ConexyHost.runtimeconfig.json","Harmony.ConexyHost.deps.json"):
        shutil.copy2(source/name,ns.output/name)
    for path in source.glob("*.dll"):
        shutil.copy2(path,ns.output/path.name)
    print("Private framework-dependent host:",ns.output)
if __name__=="__main__": main()
