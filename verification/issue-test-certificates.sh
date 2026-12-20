#!/bin/sh
set -eu
# The issuer's private key never leaves this disposable, disconnected container.
# Keep the same chain across a real next-day visit and one retry window.
openssl req -x509 -newkey rsa:2048 -nodes -days 3 -subj /CN=LinguaRead-test-CA \
    -addext basicConstraints=critical,CA:TRUE -keyout /tmp/ca.key -out /authority/ca.pem 2>/dev/null
for service in web mail; do
    openssl req -new -newkey rsa:2048 -nodes -subj "/CN=$service" \
        -keyout "/$service/privkey.pem" -out /tmp/leaf.csr 2>/dev/null
    printf 'subjectAltName=DNS:%s\nextendedKeyUsage=serverAuth\n' "$service" >/tmp/leaf.ext
    openssl x509 -req -in /tmp/leaf.csr -days 3 -CA /authority/ca.pem -CAkey /tmp/ca.key \
        -extfile /tmp/leaf.ext -out "/$service/fullchain.pem"
    # Each leaf is mounted only in its unprivileged destination container.
    chmod 644 "/$service/privkey.pem"
done
