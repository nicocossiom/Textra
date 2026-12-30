"""Build self-contained Textra desktop packages with the .NET SDK."""
import argparse
from pathlib import Path
import plistlib
import struct
import subprocess
import tarfile
import tempfile
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
APP = ROOT / "src/Textra.App"
OUTPUT = ROOT / "publish"
HOST = "Textra.Desktop"


def bundle(contents):
    resources = contents / "Resources"
    resources.mkdir()
    # The ic08 icon type embeds a 256px PNG directly.
    png = (APP / "Assets/dove.png").read_bytes()
    icon = struct.pack(">4sI4sI", b"icns", len(png)+16, b"ic08", len(png)+8)
    (resources / "Textra.icns").write_bytes(icon + png)
    version = ET.parse(APP / "Textra.App.csproj").findtext(".//Version")
    (contents / "Info.plist").write_bytes(plistlib.dumps({
        "CFBundleName": "Textra",
        "CFBundleIdentifier": "app.textra.desktop",
        "CFBundleExecutable": HOST,
        "CFBundleIconFile": "Textra.icns",
        "CFBundlePackageType": "APPL",
        "CFBundleShortVersionString": version,
        "CFBundleVersion": version,
        "NSHighResolutionCapable": True,
    }))


def permissions(entry):
    # Windows does not preserve the Unix executable bit on cross-publish.
    entry.mode = 0o755 if entry.isdir() or Path(entry.name).name == HOST else 0o644
    return entry


def publish(rid):
    mac = rid.startswith("osx-")
    with tempfile.TemporaryDirectory(dir=OUTPUT) as temp:
        base = Path(temp) / ("Textra.app" if mac else "Textra")
        dest = base / "Contents/MacOS" if mac else base
        subprocess.run(["dotnet", "publish", str(APP), "-c", "Release", "-r", rid,
                        "--self-contained", "-p:DebugType=None", "-o", str(dest)],
                       cwd=ROOT, check=True)
        if not (dest / HOST).is_file():
            raise FileNotFoundError(dest / HOST)
        if mac:
            bundle(base / "Contents")
        archive = OUTPUT / f"Textra-{rid}.tar.gz"
        with tarfile.open(archive, "w:gz", compresslevel=5) as tar:
            tar.add(base, arcname=base.name, filter=permissions)
        print(archive, flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("rids", nargs="+", choices=["linux-x64", "osx-arm64", "osx-x64"])
    OUTPUT.mkdir(exist_ok=True)
    for target in parser.parse_args().rids:
        publish(target)
