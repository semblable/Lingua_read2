#!/bin/bash
set -euo pipefail
umask 077

# Optional healthchecks.io-style heartbeat (set HEALTHCHECK_URL in .env; empty = disabled) and
# optional Discord/report webhook (set BACKUP_WEBHOOK_URL in .env; POSTs {"content": "..."} on failure).
# /start marks the run begun; a bare ping marks success; /fail is sent by the EXIT trap
# on any error. The monitor's grace period also catches this script never running at all.
# notify MESSAGE: posts to BACKUP_WEBHOOK_URL (no-op while unset).
# shellcheck source=backup/notify.sh
. /notify.sh
hc() {
  [ -n "${HEALTHCHECK_URL:-}" ] || return 0
  send_https "${HEALTHCHECK_URL%/}$1" 9>&- ||
    echo "[backup] Heartbeat ${1:-success} delivery failed. Check HTTPS destination and connectivity." >&2
}
DUMP_PARTIAL=""
on_exit() {
  code=$1
  rm -f /tmp/rclone.conf || echo "[backup] Could not remove temporary configuration" >&2
  if [ -n "$DUMP_PARTIAL" ]; then
    rm -f "$DUMP_PARTIAL" || echo "[backup] Could not remove partial dump" >&2
  fi
  if [ "$code" -ne 0 ]; then
    hc /fail
    if ! deliver_webhook "❌ LinguaRead backup (${BACKUP_ENV:-unknown}) FAILED (exit $code) at $(date -u '+%Y-%m-%d %H:%M:%S UTC')." 9>&-; then
      # Keep one pending incident on the persistent volume until the watcher can deliver it.
      touch /backups/.backup-alert-pending || echo "[backup] Could not queue failure alert" >&2
    fi
  fi
}
trap 'on_exit $?' EXIT
trap 'exit 130' INT
trap 'exit 143' TERM
hc /start

TIMESTAMP=$(date +%Y%m%d-%H%M%S)
YEAR=$(date +%Y)
MONTH=$(date +%m)
BACKUP_DIR=/backups
mkdir -p "$BACKUP_DIR"
exec 9>>"$BACKUP_DIR/.refresh-from-prod.lock"
lock_acquired=0
for _ in $(seq 1 10); do
  if flock -sn 9; then
    lock_acquired=1
    break
  fi
  sleep 1
done
[ "$lock_acquired" -eq 1 ] || { echo "[backup] ERROR: refresh or deploy lock is active" >&2; exit 1; }
# One Drive folder per environment, and no default on purpose: `rclone sync` below makes the
# destination match the source, so staging writing into production's folder would move every
# production media file into deleted/. _deploy.yml appends BACKUP_ENV to .env.
REMOTE="gdrive:lingua-read-backups/${BACKUP_ENV:?BACKUP_ENV must be set (production|staging)}"
mkdir -p "$BACKUP_DIR/db/$YEAR/$MONTH" "$BACKUP_DIR/logs/$YEAR/$MONTH" "$BACKUP_DIR/errors/$YEAR/$MONTH"

echo "=== Backup started: $TIMESTAMP ==="

# 1. Database backup
echo "[db] Dumping..."
DUMP_FINAL="$BACKUP_DIR/db/$YEAR/$MONTH/db-$TIMESTAMP.backup"
DUMP_PARTIAL="$DUMP_FINAL.partial"
PGPASSWORD="$POSTGRES_PASSWORD" pg_dump \
  -h db -U "$POSTGRES_USER" "$POSTGRES_DB" \
  -Fc -f "$DUMP_PARTIAL" 9>&-
[ -s "$DUMP_PARTIAL" ] || { echo "[db] ERROR: pg_dump produced an empty archive" >&2; exit 1; }
mv -f "$DUMP_PARTIAL" "$DUMP_FINAL"
DUMP_PARTIAL=""
echo "[db] Saved: db/$YEAR/$MONTH/db-$TIMESTAMP.backup"

# 2. Collect last 24h of logs from this project's compose containers + extract errors.
# Scoped to this compose project so other stacks on the host aren't swept up,
# and non-fatal so a dead Docker socket never aborts the DB and media upload below.
echo "[logs] Collecting..."
PROJECT_LABEL=$(docker inspect --format '{{index .Config.Labels "com.docker.compose.project"}}' "${HOSTNAME:-}" 9>&- 2>/dev/null || true)
case "$PROJECT_LABEL" in
  ''|'<no value>'|*[!a-zA-Z0-9._-]*) PROJECT_LABEL="${COMPOSE_PROJECT_NAME:-lingua-read}" ;;
esac
CONTAINERS=$(docker ps --filter "label=com.docker.compose.project=$PROJECT_LABEL" --format "{{.Names}}" 9>&-) || {
  echo "[logs] WARNING: docker ps failed; skipping container log collection" >&2
  notify "⚠️ LinguaRead backup (${BACKUP_ENV:-unknown}): docker ps failed; container logs were skipped (DB and media backup continuing)." 9>&-
  CONTAINERS=""
}
for container in $CONTAINERS; do
  LOG_FILE="$BACKUP_DIR/logs/$YEAR/$MONTH/${container}-$TIMESTAMP.log"
  docker logs --since 24h --timestamps "$container" 9>&- > "$LOG_FILE" 2>&1 || true
  grep -iE '(fail:|warn|crit|alert|emerg|error|exception|fatal|panic|unhandled|deadlock|timed? out|refused|out of memory|" 5[0-9]{2} ")' "$LOG_FILE" \
    > "$BACKUP_DIR/errors/$YEAR/$MONTH/${container}-$TIMESTAMP.err" 2>/dev/null || true
done
echo "[logs] Done."

# 3. Upload to Google Drive, leaving out files older than Drive keeps them (step 5): those would
# be uploaded only to go to Drive's trash in the same run, and uploaded again the next night.
# prod-refresh/ is staging's download area for production's dump (refresh-from-prod.sh), not a
# backup, so it is not one of the folders uploaded.
DB_KEEP=90d
LOG_KEEP=30d
echo "[rclone] Uploading..."
cp /rclone/rclone.conf /tmp/rclone.conf
upload() {
  rclone copy "$BACKUP_DIR/$1" "$REMOTE/$1" --max-age "$2" --exclude '*.partial' --config /tmp/rclone.conf --log-level INFO 9>&-
}
upload db     "$DB_KEEP"
upload logs   "$LOG_KEEP"
upload errors "$LOG_KEEP"

# 4. Media volumes: mirror to Drive. Files removed or replaced since the last run are
# moved into a dated deleted/ folder rather than dropped, so a bad delete is recoverable.
# api_dp_keys is kept in a separate protected backup. It contains the private installation
# record and keys that decrypt provider credentials inside the database dump.
echo "[media] Syncing..."
for d in audio_lessons audiobooks epub_assets hardcover-covers; do
  rclone sync "/srv/media/$d" "$REMOTE/media/current/$d" \
    --backup-dir "$REMOTE/media/deleted/$TIMESTAMP/$d" \
    --config /tmp/rclone.conf \
    --log-level INFO 9>&-
done
echo "[media] Done."

# 5. Drive retention: DB dumps for 90 days, logs for 30, moved-aside media for 90.
# Exit 3 = directory not found. Deleted files go to Drive's trash (kept 30 more days).
# Empty folders go in a second pass WITHOUT --min-age: `delete --rmdirs` applies the age
# filter to its emptiness check too, so a folder holding only recent files looks empty,
# the rmdir is refused ("directory not empty"), and the whole run fails.
prune() {
  rclone delete "$REMOTE/$1" --min-age "$2" --config /tmp/rclone.conf 9>&- || [ $? -eq 3 ]
  rclone rmdirs "$REMOTE/$1" --leave-root --config /tmp/rclone.conf 9>&- || [ $? -eq 3 ]
}
prune db     "$DB_KEEP"
prune logs   "$LOG_KEEP"
prune errors "$LOG_KEEP"

# Moved-aside media keeps its ORIGINAL modification time, so --min-age would judge a file
# removed today by when it was first uploaded and could delete it in the same run. Age each
# deleted/<yyyymmdd-hhmmss> snapshot by the date in its name (when it was set aside) instead.
CUTOFF=$(date -u -d "@$(( $(date +%s) - 90 * 86400 ))" +%Y%m%d)
SNAPSHOTS=$(rclone lsf --dirs-only "$REMOTE/media/deleted" --config /tmp/rclone.conf 9>&-) || [ $? -eq 3 ]
for snap in $SNAPSHOTS; do
  snap=${snap%/}
  day=${snap%%-*}
  case "$day" in
    [0-9][0-9][0-9][0-9][0-9][0-9][0-9][0-9]) ;;
    *) continue ;;
  esac
  if [ "$day" -lt "$CUTOFF" ]; then
    echo "[prune] media/deleted/$snap (set aside $day, before $CUTOFF)"
    rclone purge "$REMOTE/media/deleted/$snap" --config /tmp/rclone.conf 9>&-
  fi
done

# 6. Prune local copies older than 7 days, whatever their name: a "*.backup" filter here kept the
# .sql.gz dumps of the April 2026 script forever. Reached only after a successful upload (set -e).
find "$BACKUP_DIR/db" "$BACKUP_DIR/logs" "$BACKUP_DIR/errors" -type f -mtime +7 -delete
find "$BACKUP_DIR/db" "$BACKUP_DIR/logs" "$BACKUP_DIR/errors" -mindepth 1 -type d -empty -delete

echo "=== Backup complete: $TIMESTAMP ==="
hc ""
