"""Builds the Thunderstore zip.

Usage: python build_package.py <RoguelikeClassesMod folder> <SignatureFortunes.dll>

The first argument is a folder holding RoguelikeClassesMod.dll and classes.default.json
from Roguelike Classes Mod 0.5.1 by BFiveAlive:
https://github.com/BFiveAlive/stolen-realm-mods/releases/tag/v0.6.6
"""
import json
import sys
import zipfile
from pathlib import Path

here = Path(__file__).resolve().parent
mod, plugin = Path(sys.argv[1]), Path(sys.argv[2])
package = here / "package"

shipped = json.loads((mod / "classes.default.json").read_text(encoding="utf-8-sig"))
ours = json.loads((here / "classes.json").read_text(encoding="utf-8"))
taken = {c["id"] for c in shipped["classes"]}
assert not taken & {c["id"] for c in ours["classes"]}, "class id used twice"
shipped["classes"] += ours["classes"]

files = {f.name: f.read_bytes() for f in package.iterdir() if f.is_file()}
files["classes.default.json"] = (json.dumps(shipped, indent=2, ensure_ascii=False) + "\n").encode("utf-8")
files["RoguelikeClassesMod.dll"] = (mod / "RoguelikeClassesMod.dll").read_bytes()
files["SignatureFortunes.dll"] = plugin.read_bytes()

manifest = json.loads(files["manifest.json"])
out = here / "dist" / f"{manifest['name']}-{manifest['version_number']}.zip"
out.parent.mkdir(exist_ok=True)
with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED) as z:
    for name in sorted(files):
        z.writestr(name, files[name])
print(out)
