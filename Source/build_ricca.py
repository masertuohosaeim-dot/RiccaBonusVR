"""Compile against the target game's generated IL2CPP assemblies and its BepInEx 6 loader."""
import argparse
import shutil
import subprocess
import struct
from pathlib import Path

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--game", type=Path, required=True)
parser.add_argument("--out", type=Path, default=Path(__file__).resolve().parent / "build")
args = parser.parse_args()
dotnet = Path(shutil.which("dotnet")).resolve()
compiler = max((dotnet.parent / "sdk").glob("*/Roslyn/bincore/csc.dll"), key=lambda p:p.stat().st_mtime)
framework = max((dotnet.parent / "shared/Microsoft.NETCore.App").glob("6.*"), key=lambda p:p.stat().st_mtime)
refs = {}
def has_metadata(path):
    with path.open("rb") as stream:
        stream.seek(0x3c)
        pe_offset, = struct.unpack("<I", stream.read(4))
        stream.seek(pe_offset + 24)
        magic, = struct.unpack("<H", stream.read(2))
        directory_offset = 112 if magic == 0x20b else 96
        stream.seek(pe_offset + 24 + directory_offset + 14 * 8)
        return bool(int.from_bytes(stream.read(4), "little"))

for directory in [framework, args.game / "BepInEx/core", args.game / "BepInEx/interop"]:
    for file in directory.glob("*.dll"):
        if has_metadata(file):
            refs.setdefault(file.name.lower(), file.resolve())
out = args.out.resolve()
out.mkdir(parents=True,exist_ok=True)
lines = ["/nologo","/nostdlib+","/langversion:preview","/unsafe","/optimize+","/deterministic+","/target:library",
         f'/out:"{out / "RiccaBonusVR.dll"}"']
lines.extend(f'/reference:"{p}"' for p in refs.values())
lines.extend(f'"{p}"' for p in sorted(Path(__file__).resolve().parent.glob("src/*.cs")))
rsp = out / "compile.rsp"
rsp.write_text("\n".join(lines), encoding="utf-8-sig")
subprocess.run([dotnet, compiler, "@"+str(rsp)], check=True)
