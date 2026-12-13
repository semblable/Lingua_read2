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
    case "$3" in
      *com.docker.compose.project*) echo fixture ;;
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

assert "missing record is rejected" refuses 'staging installation.json is missing'
jq '.Target = "wrong-target"' /valid-record.json > /api-record.json
assert "wrong record target is rejected" refuses 'staging installation.json does not match'
cp /valid-record.json /api-record.json
psql_db stage -c "UPDATE \"AccountInstallations\" SET \"Mode\" = 'shared-local'" >/dev/null
assert "converted staging is rejected" refuses 'staging must be a ready legacy-owner installation'
psql_db stage -c "UPDATE \"AccountInstallations\" SET \"Mode\" = 'legacy-owner'" >/dev/null
backup_fixture
assert "online source archive is rejected" refuses 'production dump must contain a ready legacy-owner marker'
assert "refusals never stop staging" test ! -s /api-events
assert "refusals leave staging media in place" test -f /srv/media/epub_assets/staging.txt
assert "refusals leave live staging rows in place" test "$(stage_word)" = stage-word

psql_db production_fixture -c "UPDATE \"AccountInstallations\" SET \"Mode\" = 'legacy-owner'" >/dev/null
backup_fixture
assert "valid marked refresh succeeds" bash -c '/refresh-from-prod.sh > /refresh.log 2>&1'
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
