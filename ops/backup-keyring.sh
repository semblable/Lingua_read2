#!/usr/bin/env bash
# Host only. Keep the decryption key offline and the destination off the dump store.
set -euo pipefail
umask 077
: "${KEY_VOLUME:?Set the exact api_dp_keys volume name}"
: "${KEY_DESTINATION:?Set the independent mounted backup directory}"
: "${KEY_CERTIFICATE:?Set the offline recipient public certificate path}"
[[ "$KEY_VOLUME" =~ ^[a-zA-Z0-9][a-zA-Z0-9_.-]*_api_dp_keys$ ]]
[[ "$KEY_DESTINATION" == /* && "$KEY_DESTINATION" != / ]]
mountpoint -q -- "$KEY_DESTINATION" || { echo 'Missing key backup mount' >&2; exit 1; }
openssl x509 -in "$KEY_CERTIFICATE" -checkend 86400 -noout >/dev/null
source_dir=$(docker volume inspect --format '{{.Mountpoint}}' "$KEY_VOLUME")
[[ "$source_dir" == /* && -d "$source_dir" ]]
cd "$source_dir"
[[ -f installation.json && -s installation.json && ! -L installation.json ]]
shopt -s nullglob
keys=(key-*.xml)
(( ${#keys[@]} > 0 ))
for key in "${keys[@]}"; do [[ -f "$key" && -s "$key" && ! -L "$key" ]]; done
# Archive only the installation record and ASP.NET XML keys. No temporary
# plaintext archive. Publish only after both sides of the pipeline succeed.
tmp=$(mktemp "$KEY_DESTINATION/.keyring.XXXXXXXXXX")
trap 'rm -f -- "$tmp"' EXIT
tar -cf - -- installation.json "${keys[@]}" |
    openssl cms -encrypt -binary -aes-256-gcm -outform DER -out "$tmp" "$KEY_CERTIFICATE"
[[ -s "$tmp" ]]
final="$KEY_DESTINATION/$KEY_VOLUME-$(date -u +%Y%m%dT%H%M%SZ)-${tmp##*.}.cms"
mv -T -- "$tmp" "$final"
trap - EXIT
echo 'Encrypted key-ring snapshot published.'
