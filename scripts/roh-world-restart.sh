#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
mongo=$(podman run --rm -d -p 127.0.0.1::27017 docker.io/library/mongo:7.0)
trap 'podman stop "$mongo" >/dev/null' EXIT
run_chunk_test() {
    local binding
    binding=$(podman port "$mongo" 27017/tcp)
    ROH_SMOKE_MONGO_PORT=${binding##*:} dotnet test src/Test/ROH.Test \
        --filter FullyQualifiedName~ROH.Test.World. "$@"
}
export ROH_VERIFY_RESTART=0
run_chunk_test "$@"
podman restart "$mongo" >/dev/null
export ROH_VERIFY_RESTART=1
run_chunk_test "$@" --no-build
