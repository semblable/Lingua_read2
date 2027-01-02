#!/bin/bash
# Sourced (not run) by backup.sh, refresh-from-prod.sh and health-watch.sh.

# Accept only 2xx. Never follow redirects, log secret URLs or expose them in curl's argv.
send_https() {
  local url=$1 status
  shift
  case "$url" in
    *[[:space:][:cntrl:]]*|*\"*|*\\*) return 1 ;;
    https://?*) ;;
    *) return 1 ;;
  esac
  status=$(printf 'url = "%s"\n' "$url" | curl -q --config - --proto '=https' --globoff \
    -fs -m 10 --retry 3 --retry-max-time 12 --retry-connrefused -o /dev/null -w '%{http_code}' "$@" 2>/dev/null) || return 1
  [[ "$status" == 2[0-9][0-9] ]]
}

# The watcher needs a delivery result before acknowledging a condition.
deliver_webhook() {
  [ -n "${BACKUP_WEBHOOK_URL:-}" ] || return 0
  local payload
  if payload=$(jq -cn --arg content "$1" '{content: ($content | if length > 1900 then .[:1897] + "..." else . end)}') &&
     send_https "$BACKUP_WEBHOOK_URL" -H "Content-Type: application/json" -d "$payload"; then
    return 0
  fi
  echo "[notify] Webhook delivery failed. Check HTTPS destination and connectivity." >&2
  return 1
}

# Optional notifications must never change backup or refresh outcomes.
notify() { deliver_webhook "$1" || true; }

# The backup and refresh jobs may be stopped during delivery. Write each
# incident first, keeping the original diagnostics distinct from later failures.
alert_dir() { printf '%s' "${HEALTH_WATCH_STATE_DIR:-/backups}"; }
send_pending() (
  local file=$1 message
  # A watcher running concurrently with the sender must not send a second copy.
  exec 8<"$file" || return 0
  flock -n 8 || return 0
  [ -f "$file" ] || return 0
  message=$(cat <&8)
  [ -n "$message" ] || return 0
  if deliver_webhook "$message"; then rm -f "$file"; fi
)
notify_urgent() {
  [ -n "${BACKUP_WEBHOOK_URL:-}" ] || return 0
  local dir draft
  dir=$(alert_dir)
  if mkdir -p "$dir" && draft=$(mktemp "$dir/.notification-draft.XXXXXX") &&
     printf '%s\n' "$1" > "$draft" && mv "$draft" "$draft.pending"; then
    send_pending "$draft.pending" || true
  else
    echo "[notify] Could not queue notification" >&2
    notify "$1"
  fi
}
