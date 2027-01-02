#!/bin/bash
# Run inside the backup image with a disposable db service on an internal network.
# Docker operations use a stub, and rclone reads a local folder rather than Drive.
set -euo pipefail

export PGHOST=db PGPORT=5432 PGUSER=postgres PGPASSWORD=fixture
export POSTGRES_DB=stage POSTGRES_USER=postgres POSTGRES_PASSWORD=fixture BACKUP_ENV=staging
export REFRESH_FROM_PROD=1 REFRESH_SOURCE=fixture:drive
export PATH="/stubs:$PATH"
mkdir -p /stubs /rclone /drive/db /drive/media/current/epub_assets /srv/media/epub_assets
printf '[fixture]\ntype = local\n' > /rclone/rclone.conf
cd /
for _ in $(seq 1 30); do
  if pg_isready -q; then break; fi
  sleep 1
done
psql_db() { psql -X -At -v ON_ERROR_STOP=1 -d "$@"; }
psql_db postgres -c 'CREATE DATABASE stage' -c 'CREATE DATABASE production_fixture' >/dev/null

OWNER=a1a1a1a1-b2b2-c3c3-d4d4-e5e5e5e5e5e5
STAGE_ID=51875d01-b4cb-4e31-9ca8-5cc63b997e85
STAGE_GENERATION=f9ebeaca-580f-4d6f-8aa2-6af92f04e859
PROD_ID=28bcb221-66d4-4595-b81d-60e49b86e1fa
PROD_GENERATION=c65316bc-b50a-492b-96ce-24e50698b52a
for d in stage production_fixture; do
  psql_db "$d" >/dev/null <<SQL
CREATE TABLE "Users" ("Id" uuid PRIMARY KEY, "PasswordHash" text, "SecurityStamp" text, "LastLogin" timestamptz);
INSERT INTO "Users" VALUES ('$OWNER', '$d-password', '$d-session', now());
CREATE TABLE "Words" ("Fixture" text);
INSERT INTO "Words" VALUES ('$d-word');
CREATE TABLE "UserSettings" ("UserId" uuid PRIMARY KEY, "GoogleTranslateApiKey" text, "HardcoverApiToken" text);
INSERT INTO "UserSettings" VALUES ('$OWNER', '$d-translate', '$d-hardcover');
CREATE TABLE "__EFMigrationsHistory" ("MigrationId" text PRIMARY KEY);
INSERT INTO "__EFMigrationsHistory" VALUES ('20261212095315_AddSrsCardRemoval');
CREATE TABLE "AccountInstallations" ("Slot" integer PRIMARY KEY, "Mode" text, "Id" uuid, "Generation" uuid, "Ready" boolean);
CREATE TABLE "AccountAccess" ("UserId" uuid PRIMARY KEY);
SQL
done
psql_db stage -c "INSERT INTO \"AccountInstallations\" VALUES (1, 'legacy-owner', '$STAGE_ID', '$STAGE_GENERATION', true)" >/dev/null
psql_db production_fixture -c "INSERT INTO \"AccountInstallations\" VALUES (1, 'online', '$PROD_ID', '$PROD_GENERATION', true)" >/dev/null
target=$(printf 'db:5432/stage' | sha256sum | cut -d ' ' -f 1 | tr '[:lower:]' '[:upper:]')
jq -n --arg id "$STAGE_ID" --arg target "$target" \
  '{Id: $id, Mode: "legacy-owner", Target: $target, Ready: true}' > /valid-record.json
echo original > /srv/media/epub_assets/staging.txt
echo production > /drive/media/current/epub_assets/prod.txt
archive="/drive/db/db-$(date -u +%Y%m%d-%H%M%S).backup"
backup_fixture() { pg_dump --no-password -Fc -f "$archive" production_fixture; }

cat > /stubs/docker <<'SH'
#!/bin/bash
set -euo pipefail
case "$1" in
  inspect)
    case "${3:-}" in
      *com.docker.compose.project*) echo fixture ;;
      '')
        starts=$(cat /starts)
        if [ "${CRASH_LOOP_ON_START:-0}" = 1 ] && [ "$starts" = 1 ]; then
          echo '[{"State":{"Status":"running","Health":{"Status":"starting"}},"RestartCount":2}]'
        elif [ "${FAIL_FIRST_START:-0}" = 1 ] && [ "$starts" = 1 ]; then
          echo '[{"State":{"Status":"running","Health":{"Status":"unhealthy"}},"RestartCount":0}]'
        else
          echo '[{"State":{"Status":"running"},"RestartCount":0}]'
        fi
        ;;
      *'{{.RestartCount}}'*)
        echo "${STUB_RESTART_COUNT:-0}"
        ;;
      *State.Running*) echo true ;;
      *State.Health*)
        if [ "${FAIL_FIRST_START:-0}" = 1 ] && [ "$(cat /starts)" = 1 ]; then
          echo unhealthy
        else
          echo healthy
        fi
        ;;
      *) exit 1 ;;
    esac
    ;;
  ps) echo 112233aabbcc ;;
  cp)
    if [[ "$3" == 112233aabbcc:* ]]; then
      cp -a /api-record.json "$4"
    else
      cp -a "$3" /api-record.json
      jq -r '.Ready' /api-record.json >> /record-writes
    fi
    ;;
  stop) echo stop >> /api-events ;;
  start)
    if [ "${FAIL_DOCKER_START:-0}" = 1 ] && [ -f /backups/prod-refresh/cutover ]; then
      echo "simulated docker start failure" >&2
      exit 1
    fi
    echo start >> /api-events
    echo "$(( $(cat /starts) + 1 ))" > /starts
    ;;
  *) exit 1 ;;
esac
SH
chmod 700 /stubs/docker
: > /api-events
: > /record-writes
echo 0 > /starts

assert() {
  local description=$1
  shift
  if ! "$@"; then
    echo "FAIL $description" >&2
    cat /refresh.log >&2
    exit 1
  fi
  echo "ok $description"
}
refuses() {
  if /refresh-from-prod.sh > /refresh.log 2>&1; then return 1; fi
  grep -qF "$1" /refresh.log
}
stage_word() { psql_db stage -c 'SELECT "Fixture" FROM "Words"'; }

mkdir -p /backups
(
  exec 8>/backups/.refresh-from-prod.lock
  flock -n 8
  assert "deployment excludes refresh before any staging changes" refuses 'a deployment or another refresh is already running'
)
assert "missing record is rejected" refuses 'staging installation.json is missing'
jq '.Target = "wrong-target"' /valid-record.json > /api-record.json
assert "wrong record target is rejected" refuses 'staging installation.json does not match'
cp /valid-record.json /api-record.json
psql_db stage -c "UPDATE \"AccountInstallations\" SET \"Mode\" = 'shared-local'" >/dev/null
assert "converted staging is rejected" refuses 'staging must be a ready legacy-owner installation'
psql_db stage -c "UPDATE \"AccountInstallations\" SET \"Mode\" = 'legacy-owner'" >/dev/null
backup_fixture
assert "online source archive is rejected" refuses 'production dump must contain a ready legacy-owner marker'
assert "rejected online archive drops stage_refresh database" test "$(psql_db postgres -c "SELECT count(*) FROM pg_database WHERE datname = 'stage_refresh'")" = 0
assert "refusals never stop staging" test ! -s /api-events
assert "refusals leave staging media in place" test -f /srv/media/epub_assets/staging.txt
assert "refusals leave live staging rows in place" test "$(stage_word)" = stage-word

psql_db production_fixture -c "UPDATE \"AccountInstallations\" SET \"Mode\" = 'legacy-owner'" >/dev/null
backup_fixture
assert "valid marked refresh succeeds" bash -c '/refresh-from-prod.sh > /refresh.log 2>&1'
assert "successful refresh removes /tmp/rclone-refresh.conf" test ! -e /tmp/rclone-refresh.conf
assert "marked refresh preserves staging identity" test "$(psql_db stage -c 'SELECT "Id" FROM "AccountInstallations"')" = "$STAGE_ID"
assert "marked refresh publishes matching media" test -f /srv/media/epub_assets/prod.txt
assert "marked refresh publishes the source library" test "$(stage_word)" = production_fixture-word
assert "marked refresh preserves the staging password" test "$(psql_db stage -c 'SELECT "PasswordHash" FROM "Users"')" = stage-password
assert "marked refresh replaces old session stamp" test "$(psql_db stage -c 'SELECT "SecurityStamp" FROM "Users"')" != stage-session
assert "marked refresh preserves staging lookup secret and clears the production Hardcover token" \
  test "$(psql_db stage -c 'SELECT "GoogleTranslateApiKey", ("HardcoverApiToken" IS NULL)::text FROM "UserSettings"')" = 'stage-translate|true'

# A pre-marker archive forces the pending file path. Simulate a failed API start
# after database and media publication, then confirm the live state is restored.
psql_db production_fixture -c 'DROP TABLE "AccountInstallations", "AccountAccess"' \
  -c "UPDATE \"Words\" SET \"Fixture\" = 'pre-marker-word'" >/dev/null
backup_fixture
rm /drive/media/current/epub_assets/prod.txt
echo older > /drive/media/current/epub_assets/older.txt
echo 0 > /starts
export FAIL_FIRST_START=1
assert "failed startup triggers staging rollback" refuses 'api is not healthy on the refreshed database'
assert "rollback reinstates the marked database" test "$(stage_word)" = production_fixture-word
assert "rollback reinstates the original host record" cmp -s /api-record.json /valid-record.json
assert "rollback exercised pending host record" grep -qx false /record-writes
assert "rollback restores previous media" test -f /srv/media/epub_assets/prod.txt
assert "rollback removes candidate media" test ! -e /srv/media/epub_assets/older.txt
assert "completed rollback clears durable cutover marker" test ! -e /backups/prod-refresh/cutover

# Basename dump sorting: an older dump inside a lexicographically greater path (z-old/) must NOT
# shadow the newer production dump, and an idle DB session on stage is terminated during swap.
unset FAIL_FIRST_START
mkdir -p /drive/db/z-old /drive/db/2026/12
echo older-z-dump > /drive/db/z-old/db-20250101-000000.backup
psql_db production_fixture -c "UPDATE \"Words\" SET \"Fixture\" = 'basename-sort-word'" >/dev/null
archive="/drive/db/2026/12/db-$(date -u +%Y%m%d-%H%M%S).backup"
backup_fixture
psql -d stage -c 'SELECT pg_sleep(30);' >/dev/null 2>&1 &
idle_pid=$!
for _ in $(seq 1 30); do
  if [ "$(psql_db postgres -c "SELECT count(*) FROM pg_stat_activity WHERE datname = 'stage' AND query LIKE '%pg_sleep%'")" -gt 0 ]; then
    break
  fi
  sleep 0.1
done
assert "basename sort picks newest dump over lexicographic folder and swap terminates idle connections" \
  bash -c '/refresh-from-prod.sh > /refresh.log 2>&1'
wait "$idle_pid" 2>/dev/null || true
assert "basename sort imported newest archive" test "$(stage_word)" = basename-sort-word
rm -rf /drive/db/z-old

# Restore marked schema on staging and production_fixture after the pre-marker rollback test,
# then verify crash-looping api fast-abort & failed rollback alert.
for d in stage production_fixture; do
  psql_db "$d" >/dev/null <<SQL
CREATE TABLE IF NOT EXISTS "AccountInstallations" ("Slot" integer PRIMARY KEY, "Mode" text, "Id" uuid, "Generation" uuid, "Ready" boolean);
CREATE TABLE IF NOT EXISTS "AccountAccess" ("UserId" uuid PRIMARY KEY);
SQL
done
cp /valid-record.json /api-record.json
psql_db stage -c "DELETE FROM \"AccountInstallations\"; INSERT INTO \"AccountInstallations\" VALUES (1, 'legacy-owner', '$STAGE_ID', '$STAGE_GENERATION', true)" >/dev/null
psql_db production_fixture -c "DELETE FROM \"AccountInstallations\"; INSERT INTO \"AccountInstallations\" VALUES (1, 'legacy-owner', '$PROD_ID', '$PROD_GENERATION', true)" >/dev/null

# Crash-looping api (status running + health starting + RestartCount > start_restarts) aborts fast
# and triggers rollback.
sleep 1
psql_db production_fixture -c "UPDATE \"Words\" SET \"Fixture\" = 'crashloop-word'" >/dev/null
archive="/drive/db/2026/12/db-$(date -u +%Y%m%d-%H%M%S).backup"
backup_fixture
echo 0 > /starts
export STUB_RESTART_COUNT=3
export CRASH_LOOP_ON_START=1
assert "crash-looping api triggers fast rollback" refuses 'api is not healthy on the refreshed database'
unset CRASH_LOOP_ON_START
assert "failed refresh removes /tmp/rclone-refresh.conf" test ! -e /tmp/rclone-refresh.conf
assert "crash-loop rollback restores previous database" test "$(stage_word)" = basename-sort-word
assert "crash-loop rollback clears cutover marker" test ! -e /backups/prod-refresh/cutover

# Failed rollback sends an urgent webhook alert and keeps durable cutover marker.
cat > /stubs/curl <<'SH'
#!/bin/sh
cat >/dev/null
while [ $# -gt 0 ]; do
  if [ "$1" = -d ]; then printf '%s\n' "$2" >> /tmp/refresh-webhook.log; shift 2; continue; fi
  shift
done
echo 204
SH
chmod 700 /stubs/curl
: > /tmp/refresh-webhook.log
echo 0 > /starts
export FAIL_FIRST_START=1
export FAIL_DOCKER_START=1
export BACKUP_WEBHOOK_URL="https://webhook.test/report"
assert "failed rollback exits non-zero" refuses 'rollback could not finish'
assert "failed rollback sends urgent webhook" grep -qF 'ROLLBACK FAILED' /tmp/refresh-webhook.log
assert "failed rollback preserves cutover marker" test -f /backups/prod-refresh/cutover
