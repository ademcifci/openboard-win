#!/usr/bin/env bash
# The bridge suites, as CI runs them. Run it before pushing, from the repo root:
#   connectors/upstream-sync/ci-suites.sh rust
# UPSTREAM and LOGS override where the upstream command is and where the logs go.
set -o pipefail
export PYTHONDONTWRITEBYTECODE=1
suites="spike deletes labels planning links order fields loss restore paging peers https kill parents host"
logs=${LOGS:-logs}
[ "$1" = rust ] || { echo "usage: $0 rust" >&2; exit 2; }
# No .exe on purpose: it is the path CI passes on every system.
export BRIDGE_BIN="$PWD/connectors/upstream-sync/connector/target/release/openboard-http-sync"
mkdir -p "$logs"
failed=""
for suite in $suites; do
  echo "== $suite"
  python -u "connectors/upstream-sync/spike/test_$suite.py" full/target/release/openboard \
    "${UPSTREAM:-upstream/core/target/release/openboard}" 2>&1 | tee "$logs/$1-$suite.log" || failed="$failed $suite"
done
echo "failed suites:${failed:- none}"
test -z "$failed"
