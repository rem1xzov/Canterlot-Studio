"""Refuse accidental binary-release surfaces in source-only CI."""
from pathlib import Path
def check(text):
    if any(s in text.lower() for s in ("actions/upload-artifact@", "contents: write","gh release", "action-gh-release", "gh-pages")):
        raise ValueError("Binary publication not enabled")
    for s in ("contents: read","ci/acceptance/conexy_ui_acceptance.py","conexy_provenance.py","windows-2022"):
        if s not in text: raise ValueError("Missing validation gate: "+s)
    return True
if __name__=="__main__":
    check((Path(__file__).parents[1]/".github/workflows/windows.yml").read_text())
    print("Source-only CI. No publication or artifact retention.")
