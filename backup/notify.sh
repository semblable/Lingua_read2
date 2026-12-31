#!/bin/bash
# Sourced (not run) by backup.sh, refresh-from-prod.sh and health-watch.sh.

# Accept only 2xx. Never follow redirects, log secret URLs or expose them in curl's argv.
send_https() {
  local url=$1 status
  shift
  case "$url" in
    *[[:space:]]*|*\"*|*\\*) return 1 ;;
    https://?*) ;;
    *) return 1 ;;
  esac
  status=$(printf 'url = "%s"\n' "$url" | curl -q --config - --proto '=https' --globoff \
    -fs -m 10 --retry 3 --retry-connrefused -o /dev/null -w '%{http_code}' "$@" 2>/dev/null) || return 1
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
