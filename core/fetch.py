"""Opt-in local checkout + verify: no server or model contact; only the owner's GitHub source."""
import argparse, subprocess
from pathlib import Path
import prepare
URL="https://github.com/rem1xzov/ConexyAI.git"
def main():
    p=argparse.ArgumentParser(description=__doc__);p.add_argument("--checkout",type=Path,required=True)
    p.add_argument("--prepare",action="store_true");a=p.parse_args()
    if a.checkout.exists():raise SystemExit("Use a new empty checkout path")
    a.checkout.mkdir(parents=True)
    def git(*args):return subprocess.check_output(["git","-C",str(a.checkout),*args])
    git("init","-q");git("remote","add","origin",URL)
    git("fetch","--depth=1","--no-tags","origin",prepare.PIN)
    git("checkout","-q","--detach","FETCH_HEAD")
    if git("rev-parse","HEAD").decode().strip()!=prepare.PIN:raise SystemExit("Wrong upstream revision")
    if a.prepare:
        import sys
        subprocess.run([sys.executable,str(Path(__file__).with_name("prepare.py")),str(a.checkout)],check=True)
    print("Verified Conexy revision",prepare.PIN)
if __name__=="__main__":main()
