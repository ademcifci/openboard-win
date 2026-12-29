"""`python package.py OUT-DIR macos=PROGRAM linux=PROGRAM windows=PROGRAM`

Writes the connector's zip and its SHA-256. All three programs are needed for a release; give fewer
only to try it out.
"""

import hashlib
import json
import sys
import zipfile
from pathlib import Path

HERE = Path(__file__).resolve().parent


def main(out, programs):
    manifest = json.loads((HERE / "connector" / "connector.json").read_text(encoding="utf-8"))
    unknown = set(programs) - set(manifest["run"])
    if unknown or not programs:
        sys.exit(f"Give programs as {', '.join(manifest['run'])}: {', '.join(sorted(unknown)) or 'none given'}")
    name, files = manifest["id"], {
        "connector.json": HERE / "connector" / "connector.json",
        "README.md": HERE / "connector" / "README.md",
        "LICENSE": HERE / "LICENSE",
    }
    files.update({manifest["run"][system]: Path(path) for system, path in programs.items()})
    out.mkdir(parents=True, exist_ok=True)
    archive = out / f"{name}-{manifest['version']}.zip"
    with zipfile.ZipFile(archive, "w", zipfile.ZIP_DEFLATED) as zipped:
        for inside, source in files.items():
            info = zipfile.ZipInfo(f"{name}/{inside}", (2026, 1, 1, 0, 0, 0))
            info.create_system = 3  # Unix, so the mode below is read when unzipping
            info.external_attr = (0o100755 if inside.startswith("bin/") else 0o100644) << 16
            zipped.writestr(info, source.read_bytes(), zipfile.ZIP_DEFLATED)
    digest = hashlib.sha256(archive.read_bytes()).hexdigest()
    Path(f"{archive}.sha256").write_text(f"{digest}  {archive.name}\n", encoding="ascii", newline="\n")
    print(f"{archive}\n{digest}")


if __name__ == "__main__":
    if len(sys.argv) < 2:
        sys.exit(__doc__)
    main(Path(sys.argv[1]), dict(arg.split("=", 1) for arg in sys.argv[2:]))
