# Build a static Linux x86_64 openboard binary (musl, so it needs no particular glibc on the host) in Docker.
# Output: web\dist-linux\openboard. Needs Docker Desktop running. The first run downloads the Rust image and crates.
param([string]$OutDir = (Join-Path $PSScriptRoot '..\dist-linux'))
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
New-Item -ItemType Directory -Force $OutDir | Out-Null
$out = (Resolve-Path $OutDir).Path
$build = 'apk add --no-cache build-base >/dev/null && mkdir /work && cd /src && tar --exclude=core/target --exclude=plugins/sync/target --exclude=full/target -cf - core plugins full samples AGENTS.md | tar -C /work -xf - && cd /work/full && cargo build --release --features sync-http --bin openboard && cp target/release/openboard /out/openboard'
$ErrorActionPreference = 'Continue' # cargo writes progress to stderr, which Stop would treat as a failure
docker run --rm --platform linux/amd64 -v "${repo}:/src:ro" -v "${out}:/out" -v openboard-cargo:/usr/local/cargo/registry rust:alpine sh -c $build
if ($LASTEXITCODE -ne 0) { throw "docker build failed with exit code $LASTEXITCODE" }
"Built $out\openboard"
