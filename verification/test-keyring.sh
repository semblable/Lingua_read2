#!/usr/bin/env bash
# Temporary recipient and fake Docker volume. No daemon or real volume access.
set -euo pipefail
umask 077
root=$(mktemp -d)
trap 'rm -rf -- "$root"' EXIT
script="$(dirname "$0")/../ops/backup-keyring.sh"
export KEY_VOLUME=synthetic_api_dp_keys KEY_CERTIFICATE="$root/cert.pem" KEY_DESTINATION="$root/store"
export fixture="$root/volume"
mkdir "$fixture" "$KEY_DESTINATION" "$root/restored"
docker() { [[ "$1 $2" == 'volume inspect' && "${!#}" == "$KEY_VOLUME" ]] && echo "$fixture"; }
mountpoint() { [[ "${!#}" == "$KEY_DESTINATION" && "${mounted:-no}" == yes ]]; }
export -f docker mountpoint
openssl req -x509 -newkey rsa:3072 -nodes -days 7 -subj /CN=fixture \
    -keyout "$root/private.pem" -out "$KEY_CERTIFICATE" 2>/dev/null
echo 'synthetic key only' > "$fixture/key-test.xml"
echo 'do not include' > "$fixture/other"
if mounted=yes bash "$script"; then exit 1; fi
echo '{}' > "$fixture/installation.json"
if mounted=no bash "$script"; then exit 1; fi
mkdir "$fixture/key-dir.xml"
if mounted=yes bash "$script"; then exit 1; fi
rmdir "$fixture/key-dir.xml"
mounted=yes bash "$script"
openssl cms -decrypt -binary -inform DER -in "$KEY_DESTINATION"/*.cms \
    -recip "$KEY_CERTIFICATE" -inkey "$root/private.pem" -out "$root/verified.tar"
tar -xf "$root/verified.tar" -C "$root/restored"
cmp "$fixture/key-test.xml" "$root/restored/key-test.xml"
cmp "$fixture/installation.json" "$root/restored/installation.json"
test ! -e "$root/restored/other"
echo 'Key-ring backup and decryption passed.'
