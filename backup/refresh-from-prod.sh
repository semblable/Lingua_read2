#!/bin/bash
# Nightly refresh of ready legacy STAGING from production's latest legacy backup on Google Drive.
# Verify the staged database and download media before changing live state.
#
# Runs in the staging backup container (see crontab). Does nothing unless REFRESH_FROM_PROD=1,
# which _deploy.yml only ever writes for the staging environment, and refuses to run anywhere
# BACKUP_ENV isn't "staging". It only reads from production's Drive folder.
#
# What staging keeps across a refresh:
#   - its own translation-provider and AI-provider keys (KEEP_SECRET_COLUMNS, UserAiProviders).
#     Production's secrets are encrypted with production's Data Protection keys, which never leave
#     production, so staging can't use them anyway; they are all cleared and only staging's
#     translation and AI keys are put back. The Hardcover token and Discord webhook stay empty:
#     staging must not write to those accounts (the api also refuses to there, via
#     ExternalWrites__Disabled).
#   - its own legacy owner password, with a new security stamp to revoke its old sessions.
#   - the previous database, as ${POSTGRES_DB}_prev, until the next refresh. A failed
#     cutover also restores the pre-cutover media and installation record.
# The library and media become production's.
set -euo pipefail

# notify MESSAGE: posts to BACKUP_WEBHOOK_URL (no-op while unset).
# shellcheck source=backup/notify.sh
. /notify.sh
NOTIFIED=0
log() { echo "[refresh $(date -u +%H:%M:%S)] $*"; }
die() {
  log "FAILED: $*"
  NOTIFIED=1
  notify "❌ LinguaRead staging refresh-from-prod FAILED: $*"
  exit 1
}

[ "${REFRESH_FROM_PROD:-0}" = "1" ] || exit 0
[ "${BACKUP_ENV:-}" = "staging" ] \
  || die "BACKUP_ENV is '${BACKUP_ENV:-}', not 'staging'; refusing to overwrite this environment"

SOURCE="${REFRESH_SOURCE:-gdrive:lingua-read-backups/production}"
DB="${POSTGRES_DB:?POSTGRES_DB must be set}"
[[ "$DB" =~ ^[a-zA-Z_][a-zA-Z0-9_]{0,54}$ && "$DB" != postgres && "$DB" != template* ]] \
  || die "POSTGRES_DB is not a supported staging database name"
NEW_DB="${DB}_refresh"
PREV_DB="${DB}_prev"
FAILED_DB="${DB}_failed"
WORK=/backups/prod-refresh
MEDIA_DIRS="audio_lessons audiobooks epub_assets hardcover-covers"
LEGACY_BASELINE="20261212095315_AddSrsCardRemoval"
LEGACY_OWNER="a1a1a1a1-b2b2-c3c3-d4d4-e5e5e5e5e5e5"
# The UserSettings columns AppDbContext encrypts with Data Protection. RefreshFromProdScriptTests
# fails when this list and the model drift apart. The only other encrypted column,
# "UserAiProviders"."ApiKey" (AI provider keys), is handled in step 4 by name.
SECRET_COLUMNS="AzureTranslatorKey GoogleTranslateApiKey WiktionaryAccessToken HardcoverApiToken DiscordWebhookUrl"
# The subset staging keeps its own values for: lookup-only providers, no writes to user accounts.
# Staging keeps its own AI provider keys too.
KEEP_SECRET_COLUMNS="AzureTranslatorKey GoogleTranslateApiKey WiktionaryAccessToken"
# Encrypted UserSettings columns of older schemas, cleared when production still has them.
LEGACY_SECRET_COLUMNS="OpenRouterApiKey"
# Match the PostgreSQL endpoint configured for the Compose API.
unset PGHOSTADDR PGSERVICE PGSERVICEFILE
export PGHOST=db PGPORT=5432 PGUSER="${POSTGRES_USER:?}" PGPASSWORD="${POSTGRES_PASSWORD:?}"
export PGOPTIONS="-c client_min_messages=warning"   # no NOTICEs for DROP ... IF EXISTS

mkdir -p /backups
exec 9>/backups/.refresh-from-prod.lock
flock -n 9 || die "a deployment or another refresh is already running"

API=""
STAGING_MARKER_PENDING=0
NEW_DB_CREATED=0
selected_media=()
on_exit() {
  local code=$?
  if [ "$code" -ne 0 ] && [ -f "$WORK/cutover" ]; then
    log "refresh cutover failed; restoring the previous staging database, media and host record"
    if rollback; then
      rm -f "$WORK/cutover"
    else
      log "rollback could not finish; preserve $WORK/cutover and its recovery files and keep staging offline"
      notify "🚨 LinguaRead staging refresh ROLLBACK FAILED — staging is OFFLINE; preserve $WORK/cutover and recover manually."
    fi
  fi
  # prod.backup too, also after a failure: a leftover copy of production's database that ever
  # reached staging's Drive folder would stay there, since no retention rule covers it (backup.sh
  # uploads only db/, logs/ and errors/ from /backups).
  rm -f "$WORK/staging-secrets.tsv" "$WORK/staging-ai-keys.tsv" "$WORK/staging-password.tsv" "$WORK/prod.backup"
  if [ ! -f "$WORK/cutover" ]; then
    if [ "$NEW_DB_CREATED" = 1 ]; then
      psql_admin -c "DROP DATABASE IF EXISTS \"$NEW_DB\" WITH (FORCE)" >/dev/null 2>&1 || true
    fi
    rm -rf "$WORK/incoming" "$WORK/before"
    rm -f "$WORK/media-snapshot-ready" "$WORK/cutover.pending" \
      "$WORK/installation.json" "$WORK/installation.pending.json" "$WORK/installation.stopped.json"
  fi
  if [ "$code" -ne 0 ] && [ "$NOTIFIED" = 0 ]; then
    notify "❌ LinguaRead staging refresh-from-prod FAILED (exit $code) at $(date -u '+%Y-%m-%d %H:%M:%S UTC')."
  fi
}
umask 077
mkdir -p "$WORK"
chmod 700 "$WORK"
[ ! -f "$WORK/cutover" ] || die "a previous cutover is unresolved; recover staging before refreshing again"
trap on_exit EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

rm -rf "$WORK/incoming" "$WORK/before"
rm -f "$WORK/media-snapshot-ready" "$WORK/cutover.pending" \
  "$WORK/installation.json" "$WORK/installation.pending.json" "$WORK/installation.stopped.json"
RCLONE_CONF=/tmp/rclone-refresh.conf
if [ -f /rclone/rclone.conf ]; then cp /rclone/rclone.conf "$RCLONE_CONF"; else : > "$RCLONE_CONF"; fi
rc() { rclone "$@" --config "$RCLONE_CONF"; }
psql_admin() { psql -X -q -v ON_ERROR_STOP=1 -d postgres "$@"; }

started=$(date +%s)
log "=== refresh from $SOURCE started ==="

# --- 0. verify the destination before any writes -------------------------------
project=$(docker inspect --format '{{index .Config.Labels "com.docker.compose.project"}}' "$HOSTNAME")
[[ "$project" =~ ^[a-z0-9][a-z0-9_-]*$ ]] || die "backup container has no valid Compose project"
API=$(docker ps -aq --filter "label=com.docker.compose.project=$project" --filter "label=com.docker.compose.service=api")
[[ "$API" =~ ^[a-f0-9]+$ ]] || die "expected one api container in Compose project '$project'"
[ "$(docker inspect --format '{{.State.Running}}' "$API")" = true ] || die "staging api is not running"
has_table() {
  [ "$(psql -X -At -v ON_ERROR_STOP=1 -d "$1" -c "SELECT to_regclass('public.\"$2\"') IS NOT NULL")" = t ]
}
legacy_owner() {
  [ "$(psql -X -At -v ON_ERROR_STOP=1 -d "$1" -c 'SELECT "Id" FROM "Users" ORDER BY "Id"')" = "$LEGACY_OWNER" ]
}
read_marker() {
  psql -X -At -v ON_ERROR_STOP=1 -F '|' -d "$1" \
    -c 'SELECT "Mode", "Id", "Generation", "Ready" FROM "AccountInstallations" WHERE "Slot" = 1'
}
db_oid() {
  psql_admin -At -v name="$1" <<'SQL'
SELECT oid FROM pg_database WHERE datname = :'name';
SQL
}
has_table "$DB" AccountInstallations || die "staging has no installation marker"
staging_marker=$(read_marker "$DB")
IFS='|' read -r staging_mode staging_id staging_gen staging_ready <<< "$staging_marker"
zero_guid="00000000-0000-0000-0000-000000000000"
[[ "$staging_mode" == legacy-owner && "$staging_ready" == t && -n "$staging_id" && -n "$staging_gen" &&
   "$staging_id" != "$zero_guid" && "$staging_gen" != "$zero_guid" ]] \
  || die "staging must be a ready legacy-owner installation"
legacy_owner "$DB" || die "staging does not contain exactly the expected legacy owner"
docker cp -a "$API:/app/keys/installation.json" "$WORK/installation.json" \
  || die "staging installation.json is missing"
target=$(printf 'db:5432/%s' "$DB" | sha256sum | cut -d ' ' -f 1 | tr '[:lower:]' '[:upper:]')
jq -e --arg id "$staging_id" --arg target "$target" '
  .Id == $id and .Target == $target and .Mode == "legacy-owner" and .Ready == true
  and .PendingMode == null and .Recovery == null
' "$WORK/installation.json" >/dev/null \
  || die "staging installation.json does not match the ready staging database and configured target"
original_oid=$(db_oid "$DB")
[[ "$original_oid" =~ ^[0-9]+$ ]] || die "could not identify the original staging database"

# --- 1. latest production dump ---------------------------------------------
listing=$(rc lsf -R --files-only --include 'db-*.backup' "$SOURCE/db")   || die "can't list production dumps under $SOURCE/db"
latest=$(printf '%s\n' "$listing" |
  sed -nE '/(^|\/)db-[0-9]{8}-[0-9]{6}\.backup$/p' |
  awk -F/ '{print $NF "\t" $0}' | LC_ALL=C sort | tail -n 1 | cut -f2-)
[ -n "$latest" ] || die "no production dump found under $SOURCE/db"
stamp=$(basename "$latest" .backup)
stamp=${stamp#db-}
dump_epoch=$(date -u -d "${stamp:0:4}-${stamp:4:2}-${stamp:6:2} ${stamp:9:2}:${stamp:11:2}:${stamp:13:2}" +%s 2>/dev/null || echo 0)
age_h=$(( ($(date +%s) - dump_epoch) / 3600 ))
log "latest production dump: $latest (${age_h} h old)"
if [ "$age_h" -gt 36 ]; then
  log "WARNING: the newest production dump is over 36 h old; is production's backup failing?"
  notify "⚠️ LinguaRead production backup is stale: newest dump on Drive is $latest (${age_h} h old)."
fi
rc copyto "$SOURCE/db/$latest" "$WORK/prod.backup"
pg_restore --list "$WORK/prod.backup" >/dev/null || die "downloaded dump is not a readable pg_dump archive"

# --- 2. restore into a side database and check the archive -------------------
NEW_DB_CREATED=1
psql_admin -c "DROP DATABASE IF EXISTS \"$NEW_DB\" WITH (FORCE)" -c "CREATE DATABASE \"$NEW_DB\""
pg_restore --no-owner --no-acl --single-transaction --exit-on-error -d "$NEW_DB" "$WORK/prod.backup"
legacy_owner "$NEW_DB" || die "production dump does not contain exactly the expected legacy owner"
if has_table "$NEW_DB" AccountInstallations; then
  prod_marker=$(read_marker "$NEW_DB")
  IFS='|' read -r prod_mode prod_id prod_gen prod_ready <<< "$prod_marker"
  [[ "$prod_mode" == legacy-owner && "$prod_ready" == t && -n "$prod_id" && -n "$prod_gen" &&
     "$prod_id" != "$zero_guid" && "$prod_gen" != "$zero_guid" ]] \
    || die "production dump must contain a ready legacy-owner marker"
  [ "$(psql -X -At -v ON_ERROR_STOP=1 -d "$NEW_DB" -c 'SELECT count(*) FROM "AccountAccess"')" = 0 ] \
    || die "legacy production dump contains account access records"
  psql -X -q -v ON_ERROR_STOP=1 -v staging_id="$staging_id" -v staging_gen="$staging_gen" -d "$NEW_DB" <<'SQL'
UPDATE "AccountInstallations"
SET "Id" = :'staging_id'::uuid, "Generation" = :'staging_gen'::uuid
WHERE "Slot" = 1;
SQL
else
  prod_migration=$(psql -X -At -v ON_ERROR_STOP=1 -d "$NEW_DB" -c 'SELECT MAX("MigrationId") FROM "__EFMigrationsHistory"')
  [[ -n "$prod_migration" && ! "$prod_migration" > "$LEGACY_BASELINE" ]] \
    || die "unmarked production dump has unexpected migration history"
  STAGING_MARKER_PENDING=1
fi
incoming_oid=$(db_oid "$NEW_DB")
[[ "$incoming_oid" =~ ^[0-9]+$ ]] || die "could not identify the newly restored database"
log "restored into $NEW_DB: $(psql -X -At -d "$NEW_DB" -c 'SELECT count(*) FROM "Words"') words"

# --- 3. download media into scratch space before changing the live volumes ---
for d in $MEDIA_DIRS; do
  dest="/srv/media/$d"
  if rc lsf --max-depth 1 "$SOURCE/media/current/$d" >/dev/null 2>&1; then
    [ -d "$dest" ] && [ -w "$dest" ] || die "$dest is not a writable mount"
    mkdir -p "$WORK/incoming/$d"
    rc sync "$SOURCE/media/current/$d" "$WORK/incoming/$d" --transfers 2 --checkers 4
    selected_media+=("$d")
  else
    status=$?
    [ "$status" -eq 3 ] || die "could not list production media/$d"
    log "media/$d: absent from production's backup, left as is"
  fi
done

# --- 4. keep staging's own integration secrets --------------------------------
# Production can be a release behind staging, so the restored database may have an older schema
# than staging's own: only columns and tables a database actually has are touched.
has_column() {
  [ "$(psql -X -At -v ON_ERROR_STOP=1 -d "$1" -c "SELECT count(*) FROM information_schema.columns WHERE table_schema = 'public' AND table_name = '$2' AND column_name = '$3'")" = 1 ]
}

preserve_staging_credentials() {
  : > "$WORK/staging-password.tsv"
  psql -X -q -v ON_ERROR_STOP=1 -d "$DB" \
    -c "\\copy (SELECT \"PasswordHash\" FROM \"Users\") TO '$WORK/staging-password.tsv'"
  set_null=""
  for c in $SECRET_COLUMNS $LEGACY_SECRET_COLUMNS; do
    if has_column "$NEW_DB" UserSettings "$c"; then set_null+="${set_null:+, }\"$c\" = NULL"; fi
  done
  col_list=""; set_from=""; col_defs=""
  for c in $KEEP_SECRET_COLUMNS; do
    if has_column "$DB" UserSettings "$c" && has_column "$NEW_DB" UserSettings "$c"; then
      col_list+="${col_list:+, }\"$c\""
      set_from+="${set_from:+, }\"$c\" = staging_secrets.\"$c\""
      col_defs+=", \"$c\" text"
    fi
  done
  : > "$WORK/staging-secrets.tsv"
  : > "$WORK/staging-ai-keys.tsv"
  chmod 600 "$WORK/staging-secrets.tsv" "$WORK/staging-ai-keys.tsv"
  if [ -n "$col_list" ]; then
    psql -X -q -v ON_ERROR_STOP=1 -d "$DB" \
      -c "\\copy (SELECT \"UserId\", $col_list FROM \"UserSettings\") TO '$WORK/staging-secrets.tsv'"
  fi

  # AI provider keys, one (user, provider, key) row each. Before the AddAiProviders migration the only
  # one was OpenRouter's, in a UserSettings column.
  if has_table "$DB" UserAiProviders; then
    psql -X -q -v ON_ERROR_STOP=1 -d "$DB" \
      -c "\\copy (SELECT \"UserId\", \"Provider\", \"ApiKey\" FROM \"UserAiProviders\" WHERE \"ApiKey\" IS NOT NULL) TO '$WORK/staging-ai-keys.tsv'"
  elif has_column "$DB" UserSettings OpenRouterApiKey; then
    psql -X -q -v ON_ERROR_STOP=1 -d "$DB" \
      -c "\\copy (SELECT \"UserId\", 'openrouter', \"OpenRouterApiKey\" FROM \"UserSettings\" WHERE \"OpenRouterApiKey\" IS NOT NULL) TO '$WORK/staging-ai-keys.tsv'"
  fi
  if has_table "$NEW_DB" UserAiProviders; then
    ai_keys_sql="UPDATE \"UserAiProviders\" SET \"ApiKey\" = NULL;
  INSERT INTO \"UserAiProviders\" (\"UserId\", \"Provider\", \"ApiKey\")
  SELECT k.\"UserId\", k.\"Provider\", k.\"ApiKey\" FROM staging_ai_keys k JOIN \"Users\" u ON u.\"Id\" = k.\"UserId\"
  ON CONFLICT (\"UserId\", \"Provider\") DO UPDATE SET \"ApiKey\" = EXCLUDED.\"ApiKey\";"
  elif has_column "$NEW_DB" UserSettings OpenRouterApiKey; then
    # Production predates AddAiProviders; that migration moves this column into UserAiProviders
    # when staging's api starts on the refreshed database. Other providers' keys can't be kept.
    ai_keys_sql="UPDATE \"UserSettings\" u SET \"OpenRouterApiKey\" = k.\"ApiKey\"
  FROM staging_ai_keys k WHERE u.\"UserId\" = k.\"UserId\" AND k.\"Provider\" = 'openrouter';"
  else
    ai_keys_sql=""
  fi

  clear_sql=""; keep_sql=""
  if [ -n "$set_null" ]; then clear_sql="UPDATE \"UserSettings\" SET $set_null;"; fi
  if [ -n "$set_from" ]; then
    keep_sql="UPDATE \"UserSettings\" u SET $set_from FROM staging_secrets WHERE u.\"UserId\" = staging_secrets.\"UserId\";"
  fi
  psql -X -q -v ON_ERROR_STOP=1 -d "$NEW_DB" <<SQL
BEGIN;
CREATE TEMP TABLE staging_password ("PasswordHash" text);
\copy staging_password FROM '$WORK/staging-password.tsv'
UPDATE "Users" SET "PasswordHash" = staging_password."PasswordHash",
    "SecurityStamp" = gen_random_uuid()::text, "LastLogin" = NULL
FROM staging_password;
$clear_sql
CREATE TEMP TABLE staging_secrets ("UserId" uuid$col_defs);
\copy staging_secrets FROM '$WORK/staging-secrets.tsv'
$keep_sql
CREATE TEMP TABLE staging_ai_keys ("UserId" uuid, "Provider" text, "ApiKey" text);
\copy staging_ai_keys FROM '$WORK/staging-ai-keys.tsv'
$ai_keys_sql
COMMIT;
SQL
  log "preserved staging's legacy password and lookup credentials and revoked legacy sessions"
}

# --- 5. swap the databases while the api is stopped ---------------------------
# swap <database to make live> <name to give the current live database>
# The two renames share a transaction, so a failure leaves the old names in place.
swap() {
  psql_admin -c "DROP DATABASE IF EXISTS \"$2\" WITH (FORCE)" || return 1
  psql_admin <<SQL
SELECT count(pg_terminate_backend(pid, 5000)) FROM pg_stat_activity WHERE datname IN ('$DB', '$1') AND pid <> pg_backend_pid();
BEGIN;
ALTER DATABASE "$DB" RENAME TO "$2";
ALTER DATABASE "$1" RENAME TO "$DB";
COMMIT;
SQL
}

restart_count() {
  local count
  count=$(docker inspect --format '{{.RestartCount}}' "$API" 2>/dev/null || echo 0)
  case "$count" in ''|*[!0-9]*) count=0 ;; esac
  echo "$count"
}

wait_healthy() {
  local start_restarts=${1:-0}
  local info state health restarts
  for _ in $(seq 1 120); do
    info=$(docker inspect --format '{{.State.Status}}|{{if .State.Health}}{{.State.Health.Status}}{{else}}none{{end}}|{{.RestartCount}}' "$API") \
      || return 1
    IFS='|' read -r state health restarts <<< "$info"
    case "$restarts" in ''|*[!0-9]*) restarts="$start_restarts" ;; esac
    if [ "$restarts" -gt "$start_restarts" ]; then
      return 1
    fi
    case "$state" in
      restarting|exited|dead) return 1 ;;
    esac
    case "$health" in
      healthy) return 0 ;;
      unhealthy) return 1 ;;
      none) [ "$state" = "running" ] && return 0 ;;
    esac
    sleep 5
  done
  return 1
}

rollback() {
  local current_oid start_restarts
  docker stop "$API" >/dev/null || return 1
  current_oid=$(db_oid "$DB") || return 1
  if [ "$current_oid" = "$incoming_oid" ]; then
    [ "$(db_oid "$PREV_DB")" = "$original_oid" ] || return 1
    swap "$PREV_DB" "$FAILED_DB" >/dev/null || return 1
  elif [ "$current_oid" != "$original_oid" ]; then
    return 1
  fi
  if [ -f "$WORK/media-snapshot-ready" ]; then
    for d in "${selected_media[@]}"; do
      rsync -a --delete -- "$WORK/before/$d/" "/srv/media/$d/" || return 1
    done
  fi
  if [ -e "$WORK/installation.pending.json" ]; then
    docker cp -a "$WORK/installation.json" "$API:/app/keys/installation.json" || return 1
  fi
  start_restarts=$(restart_count)
  docker start "$API" >/dev/null || return 1
  wait_healthy "$start_restarts"
}

# Leave a durable stop marker for an abrupt container or host interruption.
# It identifies both database copies for an operator and prevents the next cron
# job from removing the media snapshots or installation record.
printf 'original_oid=%s\nincoming_oid=%s\n' "$original_oid" "$incoming_oid" > "$WORK/cutover.pending"
mv "$WORK/cutover.pending" "$WORK/cutover"
sync -f "$WORK"
log "stopping api for the swap"
docker stop "$API" >/dev/null
[ "$(read_marker "$DB")" = "$staging_marker" ] && [ "$(db_oid "$DB")" = "$original_oid" ] && legacy_owner "$DB" \
  || die "staging database identity changed during refresh preparation"
docker cp -a "$API:/app/keys/installation.json" "$WORK/installation.stopped.json"
cmp -s "$WORK/installation.json" "$WORK/installation.stopped.json" \
  || die "staging installation.json changed during refresh preparation"
rm -f "$WORK/installation.stopped.json"
preserve_staging_credentials
for d in "${selected_media[@]}"; do
  mkdir -p "$WORK/before/$d"
  rsync -a -- "/srv/media/$d/" "$WORK/before/$d/"
done
touch "$WORK/media-snapshot-ready"
sync -f "$WORK"
for d in "${selected_media[@]}"; do
  dest="/srv/media/$d"
  owner=$(stat -c '%u:%g' "$dest")
  rsync -rlt --delete --chown="$owner" -- "$WORK/incoming/$d/" "$dest/"
  log "media/$d: $(find "$dest" -type f | wc -l) files"
done
if [ "$STAGING_MARKER_PENDING" = 1 ]; then
  rec_owner=$(stat -c '%u:%g' "$WORK/installation.json")
  jq '.Ready = false' "$WORK/installation.json" > "$WORK/installation.pending.json"
  chown "$rec_owner" "$WORK/installation.pending.json"
  docker cp -a "$WORK/installation.pending.json" "$API:/app/keys/installation.json"
  log "marked staging installation.json pending so api can migrate the pre-account-modes production dump"
fi
swap "$NEW_DB" "$PREV_DB" >/dev/null
NEW_DB_CREATED=0
start_restarts=$(restart_count)
docker start "$API" >/dev/null
log "api started on the refreshed database (it applies staging's pending migrations now)"
wait_healthy "$start_restarts" || die "api is not healthy on the refreshed database"
rm -f "$WORK/cutover"

log "=== refresh done in $(( $(date +%s) - started )) s (previous database kept as $PREV_DB) ==="
