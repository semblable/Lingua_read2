#!/bin/bash
# Tests backup.sh and refresh-from-prod.sh in the image they ship in, with
# a local rclone remote, a disposable fixture database, and no Docker socket.
# Usage: backup/test/run.sh [image]   Without an image, builds backup/ as lingua-read-backup:test.
set -euo pipefail

here=$(cd "$(dirname "$0")" && pwd)
image=${1:-}
if [ -z "$image" ]; then
  image=lingua-read-backup:test
  docker build -q -t "$image" "$here/.." > /dev/null
fi
docker run --rm -i --entrypoint bash "$image" -s < "$here/backup.test.sh"
python3 "$here/../../verification/deploy_guards.py" "$image"

fixture="lingua-backup-test-$$-${RANDOM}"
docker network create --internal "$fixture" > /dev/null
cleanup() {
  docker stop "$fixture" > /dev/null 2>&1 || true
  docker network rm "$fixture" > /dev/null 2>&1 || true
}
trap cleanup EXIT
docker run --rm -d --name "$fixture" --network "$fixture" --network-alias db \
  --env POSTGRES_PASSWORD=fixture --mount type=tmpfs,destination=/var/lib/postgresql postgres:18.7 > /dev/null
docker run --rm -i --network "$fixture" --entrypoint bash "$image" -s < "$here/refresh.test.sh"
