#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."

restart=false
if [[ ${1:-} == --restart ]]; then
    shift
    restart=true
fi
key=$(openssl rand -hex 32)
password=$(openssl rand -hex 24)
player_password=$(openssl rand -hex 20)
export ROH_KEY_TOKEN="$key" POSTGRES_PASSWORD="$password" ROH_SMOKE_PASSWORD="$player_password"
mongo=$(podman run --rm -d -p 127.0.0.1::27017 docker.io/library/mongo:7.0 --replSet rohSmoke --bind_ip_all)
export ROH_SMOKE_REPLICA_SET=rohSmoke
pg=
cleanup() {
    podman stop "$mongo" ${pg:+"$pg"} >/dev/null
}
trap cleanup EXIT
pg=$(podman run --rm -d -p 127.0.0.1::5432 -e POSTGRES_PASSWORD -e POSTGRES_DB=roh_smoke docker.io/library/postgres:16)

prepare_databases() {
    local binding attempt
    binding=$(podman port "$mongo" 27017/tcp)
    export ROH_SMOKE_MONGO_PORT=${binding##*:}
    # Initiate only a new disposable node. After restart, wait for re-election.
    for attempt in {1..30}; do
        if podman exec "$mongo" mongosh --quiet --eval '
            const hello = db.hello();
            if (!hello.setName && hello.isreplicaset)
                rs.initiate({_id: "rohSmoke", members: [{_id: 0, host: "localhost:27017"}]});
            quit(hello.setName === "rohSmoke" && hello.isWritablePrimary ? 0 : 1);
        ' >/dev/null 2>&1; then
            break
        fi
        if [[ $attempt == 30 ]]; then
            echo "MongoDB did not elect the disposable primary" >&2
            exit 1
        fi
        sleep 1
    done
    binding=$(podman port "$pg" 5432/tcp)
    export ROH_SMOKE_PG_PORT=${binding##*:}
    for attempt in {1..30}; do
        if podman exec "$pg" pg_isready -q -h 127.0.0.1 -U postgres -d roh_smoke; then
            return 0
        fi
        sleep 1
    done
    echo "PostgreSQL did not become ready" >&2
    return 1
}

prepare_databases
podman exec "$pg" createdb -U postgres roh_accounts
ROH_VERIFY_RESTART=0 dotnet test src/Test/ROH.Test "$@"
if [[ $restart == true ]]; then
    podman restart "$mongo" "$pg" >/dev/null
    prepare_databases
    ROH_VERIFY_RESTART=1 dotnet test src/Test/ROH.Test "$@" --no-build
fi
