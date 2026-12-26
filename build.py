"""Build against a GeoPreviewer checkout that supports marketplace.dialog."""
from pathlib import Path
import argparse
import json
import hashlib
import tempfile
import subprocess
import shutil

root = Path(__file__).resolve().parent
parser = argparse.ArgumentParser()
parser.add_argument("--source", type=Path, default=root.parent / "GeoPreviewer")
parser.add_argument("--host", required=True, type=Path)
args = parser.parse_args()
cli = [args.host.resolve(), "--plugin"]
version = json.loads((root / "plugin.json").read_bytes())["version"]
dest = root / "dist" / version
dest.mkdir(parents=True, exist_ok=True)
subprocess.run(["dotnet", "build", root / "GeoMarket.csproj", "-c", "Release",
                f"-p:GeoPreviewerRoot={args.source.resolve()}", "-p:Version=5.0.3",
                f"-p:MarketVersion={version}"], check=True)
with tempfile.TemporaryDirectory(dir=dest) as tmp:
    src = Path(tmp) / "src"
    src.mkdir()
    shutil.copy(root / "plugin.json", src)
    shutil.copy(root / "bin/Release/net10.0/GeoMarket.dll", src)
    package = Path(tmp) / f"GeoMarket-{version}.gpplugin"
    subprocess.run([*cli, "pack", src, package], check=True)
    result = json.loads(subprocess.check_output([*cli,"validate",package]))
    manifest = result["manifest"]
    if manifest["id"] != "geo.market" or manifest["version"] != version:
        raise ValueError("Identity mismatch")
    digest = hashlib.sha256(package.read_bytes()).hexdigest()
    name = package.name
    package.replace(dest / name)
release = dict(id="geo.market", version=version, package=name, sha256=digest,
               host=dict(minVersion="5.0.3",maxVersionExclusive="6.0.0"), channel="stable")
(dest / "release.json").write_text(json.dumps(release, indent=2)+"\n",encoding="utf-8")
(dest / "SHA256SUMS").write_text(f"{digest}  {name}\n", encoding="utf-8")
