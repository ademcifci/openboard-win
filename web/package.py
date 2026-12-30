"""`python package.py OUT-DIR KIND=PROGRAM... [--version V]`

Zips a server package per KIND, each with its SHA-256. KIND is linux, windows, macos (the standalone
server) or shared (shared hosting with PHP; give it the Linux program). PROGRAM is an `openboard`
built for that system with `--features serve`. Build the web app first (app/dist).
"""

import argparse
import hashlib
import sys
import zipfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
NAMES = {"linux": "linux-x86_64", "windows": "windows-x64", "macos": "macos", "shared": "shared-hosting"}


def web_files():
    dist = HERE / "app" / "dist"
    if not all((dist / name).exists() for name in ("index.html", "sw.js", "assets")):
        sys.exit("Build the web app first (in web/app: npm run wasm, then npm run build).")
    if {p.name for p in dist.iterdir()} - {"index.html", "sw.js", "assets"}:
        sys.exit(f"{dist} holds unexpected files. Rebuild it before packaging.")
    if any(p.is_symlink() for p in dist.rglob("*")):
        sys.exit("The web build must not contain links.")
    return {f"public/{p.relative_to(dist).as_posix()}": p.read_bytes() for p in dist.rglob("*") if p.is_file()}


def contents(kind, program):
    if program.name not in ("openboard", "openboard.exe") or program.is_symlink() or not program.is_file():
        sys.exit(f"{program}: give an openboard or openboard.exe program.")
    hosting = HERE / "shared-hosting"
    guide = "shared-hosting.md" if kind == "shared" else "standalone.md"
    files = web_files()
    files[f"private/{program.name}"] = program.read_bytes()
    files["INSTALL.md"] = (HERE / "install" / guide).read_bytes()
    files["LICENSE"] = (HERE.parent / "LICENSE").read_bytes()
    if kind == "shared":
        files["public/sync.php"] = (hosting / "sync.php").read_bytes()
        files["private/host-check.php"] = (hosting / "host-check.php").read_bytes()
        rules = (hosting / "apache.htaccess.example").read_text(encoding="utf-8").rstrip()
        rules += ('\n\n# Change both paths to your private folder.\n'
                  'SetEnv OPENBOARD_BINARY "/home/YOU/openboard-private/openboard"\n'
                  'SetEnv OPENBOARD_STORE "/home/YOU/openboard-private/data/openboard.sqlite"\n')
        files["private/htaccess.example"] = rules.encode()
    return files


def main():
    parser = argparse.ArgumentParser(usage=__doc__)
    parser.add_argument("out", type=Path)
    parser.add_argument("programs", nargs="+", help="KIND=PROGRAM")
    parser.add_argument("--version")
    args = parser.parse_args()
    version = args.version or (HERE.parent / "windows" / "VERSION").read_text(encoding="utf-8").strip()
    args.out.mkdir(parents=True, exist_ok=True)
    for item in args.programs:
        kind, _, path = item.partition("=")
        if kind not in NAMES or not path:
            sys.exit(f"{item}: give KIND=PROGRAM, with KIND one of {', '.join(NAMES)}.")
        files = contents(kind, Path(path))
        archive = args.out / f"openboard-server-{version}-{NAMES[kind]}.zip"
        if archive.exists():
            sys.exit(f"The package already exists: {archive}")
        with zipfile.ZipFile(archive, "w") as zipped:
            for name, data in sorted(files.items()):
                info = zipfile.ZipInfo(name, (2026, 1, 1, 0, 0, 0))
                info.create_system = 3  # Unix, so the mode below is read when unzipping
                info.external_attr = (0o100755 if name.startswith("private/openboard") else 0o100644) << 16
                zipped.writestr(info, data, zipfile.ZIP_DEFLATED)
        digest = hashlib.sha256(archive.read_bytes()).hexdigest()
        Path(f"{archive}.sha256").write_text(f"{digest}  {archive.name}\n", encoding="ascii", newline="\n")
        print(f"{archive}\n{digest}")


if __name__ == "__main__":
    main()
