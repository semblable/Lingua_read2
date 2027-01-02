#!/bin/bash
# Runs /backup.sh inside the backup image (backup/test/run.sh pipes this in) against a local folder
# standing in for Google Drive, with pg_dump and docker stubbed, and checks the retention rules:
# what gets uploaded, what Drive retention removes, and what the local /backups volume keeps.
set -euo pipefail

# An rclone "local" remote resolves its path against the working directory, so from /drive,
# backup.sh's gdrive:lingua-read-backups/test is this folder.
DRIVE=/drive/lingua-read-backups/test
B=/backups
now=$(date +%s)

# --- stubs --------------------------------------------------------------------
mkdir -p /stubs /rclone /drive
cat > /stubs/pg_dump <<'EOF'
#!/bin/sh
# Writes a placeholder dump to the -f argument.
while [ $# -gt 0 ]; do
  if [ "$1" = -f ]; then echo dump > "$2"; exit 0; fi
  shift
done
exit 1
EOF
cat > /stubs/docker <<'EOF'
#!/bin/sh
# `docker ps`: one compose container (scoped to lingua-read); `docker logs`: a line for logs/ and one for errors/.
case "$1" in
  ps)
    case "$*" in
      *label=com.docker.compose.project=lingua-read*) echo lingua-read-api-1 ;;
      *) echo "unscoped docker ps: $*" >&2; exit 1 ;;
    esac
    ;;
  inspect)
    case "$*" in
      *com.docker.compose.project*) echo "${STUB_PROJECT_LABEL:-}" ;;
      *) echo "${STUB_INSPECT:-/lingua-read-api-1|running|healthy|false}" ;;
    esac
    ;;
  logs) echo "info: started"; echo "fail: something broke" ;;
esac
EOF
cat > /stubs/curl <<'EOF'
#!/bin/sh
# Notifications pass the secret URL on stdin. The external probe uses -w directly.
if [ "$1" = -q ]; then
  read -r config || exit 1
  case "$config" in
    'url = "https://hc.test/'*) echo "$config" >> /tmp/heartbeat.log ;;
    'url = "https://webhook.test/report"') ;;
    *) echo unexpected >> /tmp/webhook.log; exit 1 ;;
  esac
  echo "${STUB_HTTP_STATUS:-204}"
  if [ "${STUB_FAIL_RECOVERY:-}" = 1 ]; then
    case "$*" in *recovered*|*cleared:*) exit 28 ;; esac
  fi
  [ -z "${STUB_CURL_ERROR:-}" ] || exit 28
  case "${STUB_HTTP_STATUS:-204}" in 2??) ;; *) exit 0 ;; esac
fi
while [ $# -gt 0 ]; do
  if [ "$1" = -d ]; then printf '%s\n' "$2" >> /tmp/webhook.log; shift 2; continue; fi
  if [ "$1" = -w ] && [ -z "$config" ]; then printf '%b\n' "${STUB_PROBE_OUT:-200}"; exit "${STUB_PROBE_RC:-0}"; fi
  shift
done
exit 0
EOF
chmod +x /stubs/*
export PATH="/stubs:$PATH"
printf '[gdrive]\ntype = local\n' > /rclone/rclone.conf
for d in audio_lessons audiobooks epub_assets hardcover-covers; do mkdir -p "/srv/media/$d"; done
echo cover > /srv/media/hardcover-covers/1.jpg

# --- fixtures: files of known age (days) --------------------------------------
seed() {
  mkdir -p "$(dirname "$1")"
  echo "$1" > "$1"
  touch -d "@$(( now - $2 * 86400 ))" "$1"
}
# .sql.gz dumps of the April 2026 script, left behind when the local prune began matching only *.backup.
seed "$B/db/db-175d.sql.gz"                175
seed "$B/db/old-year/04/db-174d.sql.gz"    174
seed "$B/db/fixture/db-10d.backup"         10
seed "$B/db/fixture/db-3d.backup"          3
seed "$B/db/fixture/db-inprogress.backup.partial" 0
seed "$B/logs/fixture/api-40d.log"         40
seed "$B/logs/fixture/api-20d.log"         20
seed "$B/errors/fixture/api-40d.err"       40
seed "$B/prod-refresh/prod.backup"         0
# Uploaded by earlier runs.
seed "$DRIVE/db/fixture/db-100d.backup"    100
seed "$DRIVE/db/fixture/db-60d.backup"     60
seed "$DRIVE/logs/fixture/api-35d.log"     35

# --- run ----------------------------------------------------------------------
cd /drive
: > /tmp/webhook.log
set +e
BACKUP_ENV=test BACKUP_WEBHOOK_URL=https://webhook.test/report POSTGRES_USER=u POSTGRES_PASSWORD=p POSTGRES_DB=d HEALTHCHECK_URL=https://hc.test/id/ /backup.sh > /tmp/backup.log 2>&1
status=$?
set -e

# --- checks -------------------------------------------------------------------
failures=0
check() {
  local what=$1; shift
  if "$@"; then echo "ok   $what"; else echo "FAIL $what"; failures=$((failures + 1)); fi
}
exists() { [ -e "$1" ]; }
absent() { [ ! -e "$1" ]; }
found() { [ -n "$(find "$@")" ]; }
none_found() { [ -z "$(find "$@")" ]; }
# rclone logs "<path relative to the copied folder>: Copied (new)" per uploaded file.
not_uploaded() { ! grep -qF "${1#*/}: Copied" /tmp/backup.log; }
month="$(date +%Y)/$(date +%m)"
check "heartbeat starts and reports success in order" \
  test "$(cat /tmp/heartbeat.log)" = "$(printf 'url = "https://hc.test/id/start"\nurl = "https://hc.test/id"')"
: > /tmp/heartbeat.log

check "backup.sh exits 0"                              [ "$status" -eq 0 ]

check "today's dump is uploaded"                       found "$DRIVE/db/$month" -name 'db-*.backup'
check "today's logs are uploaded"                      found "$DRIVE/logs/$month" -name 'lingua-read-api-1-*.log'
check "today's error extract is uploaded"              found "$DRIVE/errors/$month" -name 'lingua-read-api-1-*.err'
check "a 3-day-old dump is uploaded"                   exists "$DRIVE/db/fixture/db-3d.backup"
check "a 10-day-old dump is uploaded"                  exists "$DRIVE/db/fixture/db-10d.backup"
check "a 20-day-old log is uploaded"                   exists "$DRIVE/logs/fixture/api-20d.log"
check "media is mirrored"                              exists "$DRIVE/media/current/hardcover-covers/1.jpg"

# From rclone's log, not from what is on Drive afterwards: retention later in the same run deletes
# these again, so they would be missing from Drive either way.
check "a 175-day-old .sql.gz is not uploaded"          not_uploaded db/db-175d.sql.gz
check "a 174-day-old .sql.gz is not uploaded"          not_uploaded db/old-year/04/db-174d.sql.gz
check "a 40-day-old log is not uploaded"               not_uploaded logs/fixture/api-40d.log
check "a 40-day-old error extract is not uploaded"     not_uploaded errors/fixture/api-40d.err
check "prod-refresh/ is not uploaded"                  not_uploaded prod-refresh/prod.backup
check "a .partial dump is not uploaded"                not_uploaded db/fixture/db-inprogress.backup.partial

check "Drive keeps a 60-day-old dump"                  exists "$DRIVE/db/fixture/db-60d.backup"
check "Drive drops a 100-day-old dump"                 absent "$DRIVE/db/fixture/db-100d.backup"
check "Drive drops a 35-day-old log"                   absent "$DRIVE/logs/fixture/api-35d.log"

check "the volume keeps today's dump"                  found "$B/db/$month" -name 'db-*.backup'
check "the volume keeps a 3-day-old dump"              exists "$B/db/fixture/db-3d.backup"
check "the volume keeps prod-refresh/"                 exists "$B/prod-refresh/prod.backup"
check "the volume holds nothing over 7 days old"       none_found "$B/db" "$B/logs" "$B/errors" -type f -mtime +7
check "the volume has no empty folders left"           none_found "$B/db" "$B/logs" "$B/errors" -mindepth 1 -type d -empty
check "a clean run sends no failure webhook"           [ ! -s /tmp/webhook.log ]
check "/tmp/rclone.conf is removed after backup"       [ ! -e /tmp/rclone.conf ]
dump_file=$(find "$B/db/$month" -name 'db-*.backup' | head -n 1)
check "db dump has strict 0600 permissions"            [ -n "$dump_file" ] && [ "$(stat -c '%a' "$dump_file")" = "600" ]

# Dynamic Compose project label discovery overrides the default lingua-read filter when set.
cat > /stubs/docker <<'EOF'
#!/bin/sh
case "$1" in
  inspect) echo "${STUB_PROJECT_LABEL:-}" ;;
  ps)
    case "$*" in
      *label=com.docker.compose.project=custom-stack*) echo custom-stack-api-1 ;;
      *) echo "unexpected project filter: $*" >&2; exit 1 ;;
    esac
    ;;
  logs) echo "info: ok" ;;
esac
EOF
chmod +x /stubs/docker
set +e
STUB_PROJECT_LABEL=custom-stack BACKUP_ENV=test BACKUP_WEBHOOK_URL=https://webhook.test/report POSTGRES_USER=u POSTGRES_PASSWORD=p POSTGRES_DB=d /backup.sh > /tmp/backup-custom-proj.log 2>&1
custom_proj_status=$?
set -e
check "backup.sh uses dynamic Compose project label when available" [ "$custom_proj_status" -eq 0 ]
check "custom project logs were collected"                          found "$B/logs/$month" -name 'custom-stack-api-1-*.log'

# A broken Docker socket (e.g. dockerd restarted under live-restore) must not prevent
# the database dump and media from reaching Drive, and should notify the webhook.
cat > /stubs/docker <<'EOF'
#!/bin/sh
echo "Cannot connect to the Docker daemon at unix:///var/run/docker.sock. Is the docker daemon running?" >&2
exit 1
EOF
rm -rf "$DRIVE/db/$month"
: > /tmp/webhook.log
set +e
BACKUP_ENV=test BACKUP_WEBHOOK_URL=https://webhook.test/report POSTGRES_USER=u POSTGRES_PASSWORD=p POSTGRES_DB=d /backup.sh > /tmp/backup-no-docker.log 2>&1
no_docker_status=$?
set -e
check "backup.sh still exits 0 when docker ps fails"   [ "$no_docker_status" -eq 0 ]
check "dump still uploads when docker ps fails"        found "$DRIVE/db/$month" -name 'db-*.backup'
check "webhook warns when docker ps fails"             grep -qF 'docker ps failed' /tmp/webhook.log

# A fatal error (e.g. pg_dump failure) must exit non-zero, remove partial dump + rclone creds, and ping the failure webhook.
rm -f "$B/db/fixture/db-inprogress.backup.partial"
cat > /stubs/pg_dump <<'EOF'
#!/bin/sh
while [ $# -gt 0 ]; do
  if [ "$1" = -f ]; then echo partial > "$2"; exit 1; fi
  shift
done
exit 1
EOF
: > /tmp/webhook.log
set +e
BACKUP_ENV=test BACKUP_WEBHOOK_URL=https://webhook.test/report POSTGRES_USER=u POSTGRES_PASSWORD=p POSTGRES_DB=d HEALTHCHECK_URL=https://hc.test/id /backup.sh > /tmp/backup-fail.log 2>&1
fail_status=$?
set -e
check "backup.sh exits non-zero when pg_dump fails"    [ "$fail_status" -ne 0 ]
check "partial dump file is cleaned up on failure"     none_found "$B/db" -name '*.partial'
check "/tmp/rclone.conf is absent after failure"       [ ! -e /tmp/rclone.conf ]
check "webhook alerts when backup.sh fails"            grep -qF 'FAILED (exit' /tmp/webhook.log

check "failed dump pings start and fail only" \
  test "$(cat /tmp/heartbeat.log)" = "$(printf 'url = "https://hc.test/id/start"\nurl = "https://hc.test/id/fail"')"
check "delivered failure has no pending retry" none_found "$B" -name '.notification-draft.*.pending'

# Notification errors must not mask a failed dump or leak the ping URL.
rc=0
STUB_CURL_ERROR=1 BACKUP_ENV=test BACKUP_WEBHOOK_URL=https://webhook.test/report \
  HEALTHCHECK_URL=https://hc.test/private POSTGRES_USER=u POSTGRES_PASSWORD=p POSTGRES_DB=d \
  /backup.sh > /tmp/delivery.log 2>&1 || rc=$?
check "failure preserved when destinations are down" test "$rc" = "$fail_status"
check "undelivered backup alert queued" grep -qF "FAILED (exit $fail_status)" "$B"/.notification-draft.*.pending
check "heartbeat failure visible" grep -qF 'Heartbeat /fail delivery failed' /tmp/delivery.log
check "delivery diagnostics omit secrets" test "$(grep -cE 'private|https://' /tmp/delivery.log || true)" = 0

# Exclusive refresh/deploy lock blocks backup.sh cleanly without creating dumps.
rm -f "$B/db/$month"/db-*.backup
lock_rc=0
(
  exec 8>"$B/.refresh-from-prod.lock"
  flock -n 8
  set +e
  BACKUP_ENV=test BACKUP_WEBHOOK_URL=https://webhook.test/report POSTGRES_USER=u POSTGRES_PASSWORD=p POSTGRES_DB=d /backup.sh > /tmp/backup-locked.log 2>&1
  exit $?
) || lock_rc=$?
check "backup.sh refuses while exclusive refresh lock is held"  [ "$lock_rc" -ne 0 ]
check "backup.sh reports active lock reason"                      grep -qF 'refresh or deploy lock is active' /tmp/backup-locked.log

# SIGTERM during pg_dump triggers the EXIT failure webhook and cleans partial dumps and /tmp/rclone.conf.
cat > /stubs/pg_dump <<'EOF'
#!/bin/sh
while [ $# -gt 0 ]; do
  if [ "$1" = -f ]; then
    echo partial > "$2"
    echo $$ > /tmp/pg_dump.pid
    trap 'kill "$spid" 2>/dev/null || true; exit 143' TERM
    sleep 30 &
    spid=$!
    wait "$spid" || exit 143
    exit 0
  fi
  shift
done
exit 1
EOF
chmod +x /stubs/pg_dump
: > /tmp/webhook.log
rm -f /tmp/pg_dump.pid
BACKUP_ENV=test BACKUP_WEBHOOK_URL=https://webhook.test/report POSTGRES_USER=u POSTGRES_PASSWORD=p POSTGRES_DB=d /backup.sh > /tmp/backup-term.log 2>&1 &
backup_pid=$!
for _ in $(seq 1 30); do
  if [ -s /tmp/pg_dump.pid ]; then break; fi
  sleep 0.1
done
kill -TERM "$backup_pid" "$(cat /tmp/pg_dump.pid)" 2>/dev/null || true
term_status=0
wait "$backup_pid" || term_status=$?
check "backup.sh exits non-zero on SIGTERM"              [ "$term_status" -ne 0 ]
check "SIGTERM removes partial dump file"              none_found "$B/db" -name '*.partial'
check "SIGTERM cleans /tmp/rclone.conf"                [ ! -e /tmp/rclone.conf ]
check "SIGTERM triggers failure webhook"               grep -qF 'FAILED (exit' /tmp/webhook.log
check "SIGTERM releases refresh lock immediately"      bash -c 'exec 9>"$1"; flock -n 9' _ "$B/.refresh-from-prod.lock"

# --- notify.sh ------------------------------------------------------------------
: > /tmp/webhook.log
( export BACKUP_WEBHOOK_URL=https://webhook.test/report; . /notify.sh; notify 'a "quoted" back\slash' )
check "notify JSON-escapes quotes and backslashes"     grep -qF '{"content":"a \"quoted\" back\\slash"}' /tmp/webhook.log
: > /tmp/webhook.log
( export BACKUP_WEBHOOK_URL=https://webhook.test/report; . /notify.sh; notify "$(printf '%3000s' '' | tr ' ' x)" )
check "notify keeps a long message under Discord's 2000-char cap" [ "$(wc -c < /tmp/webhook.log)" -lt 2000 ]
: > /tmp/webhook.log
( unset BACKUP_WEBHOOK_URL; . /notify.sh; notify "nobody listening" )
check "notify is a no-op without BACKUP_WEBHOOK_URL"   [ ! -s /tmp/webhook.log ]

( export BACKUP_WEBHOOK_URL=http://webhook.test/report; . /notify.sh; notify "insecure" )
check "HTTP webhook never sent" [ ! -s /tmp/webhook.log ]
( export STUB_HTTP_STATUS=302 BACKUP_WEBHOOK_URL=https://webhook.test/report; . /notify.sh; notify "redirect" ) 2>/tmp/redirect.log
check "redirect is a delivery failure" grep -qF 'Webhook delivery failed' /tmp/redirect.log

# --- health-watch.sh checks ---------------------------------------------------
# docker: one compose container whose inspect line (id|name|status|health|oomkilled|restarts|exit code)
# comes from STUB_INSPECT and whose OOM events come from STUB_EVENTS; STUB_DOCKER_DOWN=1 fails every call.
cat > /stubs/docker <<'EOF'
#!/bin/sh
[ -z "$STUB_DOCKER_DOWN" ] || { echo "Cannot connect to the Docker daemon" >&2; exit 1; }
case "$1" in
  ps)      echo abc123 ;;
  inspect)
    case "$*" in
      *com.docker.compose.project*) echo "${STUB_PROJECT_LABEL:-}" ;;
      *)
        [ -z "$STUB_INSPECT_FAILED" ] || exit 1
        echo "${STUB_INSPECT:-abc123|/lingua-read-api-1|running|healthy|false|0|0}" | jq -Rsc '
          split("\n") | map(select(length > 0) | split("|") |
            {Id: .[0], Name: .[1], RestartCount: (.[5]|tonumber),
             State: ({Status: .[2], OOMKilled: (.[4]=="true"), ExitCode: (.[6]|tonumber)}
               + (if .[3]=="none" then {} else {Health:{Status:.[3]}} end))})'
        ;;
    esac
    ;;
  events)  [ -z "$STUB_EVENTS" ] || printf '%s\n' "$STUB_EVENTS" ;;
esac
EOF
chmod +x /stubs/docker
HW=/backups/.health-watch
mem() { printf 'MemTotal:       4000000 kB\nMemAvailable:   %s kB\n' "$1" > /tmp/meminfo; }
hw_reset() { rm -rf "$HW"; : > /tmp/webhook.log; mem 2000000; }
# watch [VAR=value...]: one health-watch.sh run (a healthy host unless overridden).
watch() {
  if ! env BACKUP_ENV=test BACKUP_WEBHOOK_URL=https://webhook.test/report MEMINFO_PATH=/tmp/meminfo \
       DISK_WARN_PCT=100 "$@" /health-watch.sh; then
    echo "FAIL health-watch.sh exited non-zero ($*)"; failures=$((failures + 1))
  fi
}
sent() { grep -qF "$1" /tmp/webhook.log; }
not_sent() { ! grep -qF "$1" /tmp/webhook.log; }
silent() { [ ! -s /tmp/webhook.log ]; }
quiet() { : > /tmp/webhook.log; }
API_OK="abc123|/lingua-read-api-1|running|healthy|false|0|0"
API_EXITED="abc123|/lingua-read-api-1|exited|none|false|0|137"

hw_reset
watch STUB_CURL_ERROR=1
check "failed retry keeps pending backup alert" grep -qF "FAILED (exit $fail_status)" "$B"/.notification-draft.*.pending
watch
check "watch retries failed backup notification" sent "backup (test) FAILED (exit $fail_status)"
check "successful retry acknowledges pending alert" none_found "$B" -name '.notification-draft.*.pending'
quiet
watch
check "health-watch is silent when healthy"            silent
check "health-watch keeps its state on the /backups volume" exists "$HW/pending"

# A container condition alerts on the 2nd consecutive check, once, then recovers.
hw_reset
watch STUB_INSPECT="$API_EXITED"
check "health-watch 1st sighting only stages pending"  silent
watch STUB_INSPECT="$API_EXITED"
check "health-watch 2nd consecutive failure alerts"    sent 'lingua-read-api-1 is exited (code 137)'
quiet; watch STUB_INSPECT="$API_EXITED"
check "health-watch deduplicates repeated failure"     silent
watch
check "health-watch alerts on recovery"                sent 'recovered, all checks passing. Cleared: lingua-read-api-1 is exited'
quiet; watch
check "health-watch is silent after recovery"          silent

# A rejected webhook must not mark an alert or a recovery delivered.
hw_reset
watch STUB_INSPECT="$API_EXITED"
if STUB_INSPECT="$API_EXITED" STUB_HTTP_STATUS=503 BACKUP_WEBHOOK_URL=https://webhook.test/report \
    MEMINFO_PATH=/tmp/meminfo DISK_WARN_PCT=100 /health-watch.sh; then
  echo "FAIL watcher acknowledged rejected alert"; failures=$((failures + 1))
fi
watch STUB_INSPECT="$API_EXITED"
check "watch retries rejected condition" sent 'lingua-read-api-1 is exited'
quiet
if STUB_HTTP_STATUS=503 BACKUP_WEBHOOK_URL=https://webhook.test/report \
    MEMINFO_PATH=/tmp/meminfo DISK_WARN_PCT=100 /health-watch.sh; then
  echo "FAIL watcher acknowledged rejected recovery"; failures=$((failures + 1))
fi
watch
check "watch retries rejected recovery" sent 'recovered, all checks passing'

hw_reset
watch STUB_INSPECT="$API_EXITED"; watch STUB_INSPECT="$API_EXITED"
quiet; watch STUB_INSPECT_FAILED=1
check "failed inspect preserves open container incident" silent
if STUB_FAIL_RECOVERY=1 STUB_INSPECT="abc123|/lingua-read-api-1|running|none|false|1|0" \
    BACKUP_WEBHOOK_URL=https://webhook.test/report MEMINFO_PATH=/tmp/meminfo DISK_WARN_PCT=100 /health-watch.sh; then
  echo "FAIL watcher acknowledged rejected recovery"; failures=$((failures + 1))
fi
check "restart sent before recovery failure" sent 'restarted 1x'
quiet; watch STUB_INSPECT="abc123|/lingua-read-api-1|running|none|false|1|0"
check "successful restart notification is not replayed" not_sent 'restarted'
check "only the failed recovery is retried" sent 'recovered, all checks passing'

# Isolated blips (e.g. a deploy recreating a container) never alert.
hw_reset
watch STUB_INSPECT="$API_EXITED"; watch; watch STUB_INSPECT="abc123|/lingua-read-api-1|running|unhealthy|false|0|0"; watch
check "health-watch ignores isolated one-check blips"  silent

# RAM pressure alerts once while its numbers drift, and clears only past the hysteresis band.
hw_reset
mem 320000; watch; mem 300000; watch
check "health-watch alerts on low RAM"                 sent 'available RAM at 7% (292 MiB free, alert below 10%)'
quiet; mem 360000; watch
check "health-watch doesn't re-alert as RAM numbers drift" silent
mem 480000; watch
check "health-watch holds a RAM alert inside the hysteresis band" silent
mem 800000; watch
check "health-watch clears RAM past the hysteresis band" sent 'Cleared: available RAM at 12%'

# Restarts: alert on the first check that sees one, once per crash loop; a recreated container
# (new id) starting at a higher count is not a restart.
hw_reset
watch STUB_INSPECT="$API_OK"
watch STUB_INSPECT="abc123|/lingua-read-api-1|running|healthy|false|2|0"
check "health-watch alerts immediately on a restart"   sent 'lingua-read-api-1 restarted 2x since the last check (restart count 2)'
quiet; watch STUB_INSPECT="abc123|/lingua-read-api-1|running|healthy|false|3|0"
check "health-watch alerts once per ongoing crash loop" silent
watch STUB_INSPECT="abc123|/lingua-read-api-1|running|healthy|false|3|0"
check "health-watch sends no recovery for a restart event" silent
watch STUB_INSPECT="abc123|/lingua-read-api-1|running|healthy|false|4|0"
check "health-watch alerts on a new restart after a quiet check" sent 'restarted 1x since the last check'
quiet; watch STUB_INSPECT="def456|/lingua-read-api-1|running|healthy|false|5|0"
check "health-watch ignores a recreated container's count" silent

# OOM kills come from docker events: the sticky .State.OOMKilled flag alone never alerts.
hw_reset
watch STUB_INSPECT="abc123|/lingua-read-api-1|running|healthy|true|0|0"
check "health-watch ignores a stale OOMKilled flag"    silent
watch STUB_INSPECT="abc123|/lingua-read-api-1|running|healthy|true|0|0" STUB_EVENTS="lingua-read-api-1"
check "health-watch alerts immediately on an OOM event" sent 'lingua-read-api-1 had a process OOM-killed (1x since the last check)'
quiet; watch STUB_INSPECT="abc123|/lingua-read-api-1|exited|none|true|0|137"; watch STUB_INSPECT="abc123|/lingua-read-api-1|exited|none|true|0|137"
check "health-watch notes OOM on a stopped container"  sent 'lingua-read-api-1 is exited (code 137), OOM-killed'

# Losing the Docker socket keeps open container alerts open (no recovery nobody observed).
hw_reset
watch STUB_INSPECT="$API_EXITED"; watch STUB_INSPECT="$API_EXITED"
quiet; watch STUB_DOCKER_DOWN=1
check "health-watch stages a docker socket failure"    silent
watch STUB_DOCKER_DOWN=1
check "health-watch alerts when the docker socket is unreachable" sent 'Docker socket unreachable'
check "health-watch keeps container alerts open without docker" sent 'still open: lingua-read-api-1 is exited'
check "health-watch announces no recovery without docker" not_sent 'Cleared'

# External HTTPS + TLS expiry check (staging probing production).
EXT=https://prod.test/api/Health/ready
hw_reset
watch EXTERNAL_HEALTH_URL=$EXT STUB_PROBE_OUT=503; watch EXTERNAL_HEALTH_URL=$EXT STUB_PROBE_OUT=503
check "health-watch alerts when external URL fails"    sent "external check $EXT failed (HTTP 503)"
quiet; watch EXTERNAL_HEALTH_URL=$EXT STUB_PROBE_OUT=000 STUB_PROBE_RC=28
check "health-watch treats a different failure as the same issue" silent
watch EXTERNAL_HEALTH_URL=$EXT STUB_PROBE_OUT="200\nExpire date:Jan  1 00:00:00 2099 GMT"
check "health-watch clears the external check"         sent "Cleared: external check $EXT failed (HTTP 000, curl exit 28)"
check "health-watch accepts a far-off certificate"     not_sent 'TLS certificate'

hw_reset
watch EXTERNAL_HEALTH_URL=$EXT STUB_PROBE_OUT="200\nExpire date:Jan  1 00:00:00 2020 GMT"
watch EXTERNAL_HEALTH_URL=$EXT STUB_PROBE_OUT="200\nExpire date:Jan  1 00:00:00 2020 GMT"
check "health-watch alerts when TLS cert is expiring"  sent "TLS certificate for $EXT expires in"

# Staging's refresh stops the api on purpose; health-watch stays out of its way.
hw_reset
( exec 9>/backups/.refresh-from-prod.lock; flock -n 9; watch STUB_INSPECT="$API_EXITED"; watch STUB_INSPECT="$API_EXITED" )
check "health-watch is silent during a staging refresh" silent

if [ "$failures" -gt 0 ]; then
  echo "--- backup.sh output"
  cat /tmp/backup.log
  echo "$failures check(s) failed"
  exit 1
fi
echo "all checks passed"
