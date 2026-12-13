#!/bin/sh
set -eu
# Trust the per-run CA only inside this browser's temporary NSS database.
mkdir -p "$HOME/.pki/nssdb"
certutil -N --empty-password -d "sql:$HOME/.pki/nssdb"
certutil -A -d "sql:$HOME/.pki/nssdb" -t 'C,,' -n pilot -i /authority/ca.pem
IFS= read -r LINGUA_BOOTSTRAP
export LINGUA_BOOTSTRAP
exec node node_modules/@playwright/test/cli.js test --config=playwright.app.config.ts "$@"
