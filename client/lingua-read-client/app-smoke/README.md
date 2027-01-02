# Production app smoke

Run `npm run test:app` from `client/lingua-read-client` with Docker running and
Chromium installed (`npx playwright install chromium`; on Linux add `--with-deps`).
The runner builds the production images, starts `verification/compose.yml` under
a unique project name on an available loopback port, and removes only that
project's containers, volumes and generated image tags afterward. Data, passwords and operator tokens
are synthetic; provider keys are empty and external writes are disabled.

The vocabulary workflow uses the production app entry, router, nginx, authentication,
XHR upload, PostgreSQL persistence, service worker and IndexedDB queue. It sets
up an account, uploads a tiny original TXT book, saves a definition, reloads,
edits it offline, reloads before reconnecting to check durable replay, grades a
review, then signs out and back in to verify persisted vocabulary and the review
receipt. No API or app module is
mocked. The audio workflow downloads a generated lesson, closes all browser
pages, starts from the service worker offline, seeks in the downloaded file,
reopens offline, and verifies the new position reaches the API on reconnect.
This complements the browser component/layout matrix and unit tests.

CI runs this in its own job so image-building does not extend the existing
browser-test job's timeout. Use `npm run test:app -- --list` to discover the test
without Docker. Other Playwright flags (for example `--headed`) are forwarded;
every executing run starts with a fresh database. Failures retain traces and
screenshots in `test-results/app-smoke/`; the report is `playwright-app-report/`.
The runner prints the isolated stack's last logs before cleanup on failure.

Device-specific background playback and provider integrations require separate checks.

## Shared profiles

Set `LINGUA_VERIFY_MODE=shared-local` before running `npm run test:app` to
apply the isolated profile overlay. This variant uses localhost, two synthetic
readers and the bundled `plaza.epub` fixture (a short Spanish passage and
a solid-color illustration). It checks TXT and EPUB uploads, authenticated
image loads, vocabulary preview and import, saved settings and sentences,
independent reviews, stale tabs, reconnect and cross-profile denial. A second
test warms the production worker and seeds legacy storage, verifies an offline
read, then checks retirement and preserved work in a blocked browser.
The touch-emulated test creates a protected profile, imports TXT, saves a
translation from the lookup sheet, checks the landscape reader, grades a
card and verifies the translation after locking and unlocking. It uses
Chromium at 390×844 and 844×390. Real phone coverage is tracked separately.
The
[cutover rehearsal](../../../verification/README.md#previous-release-cutover)
also creates the edit through a real previous-release UI. Unset the variable
to return to the single-owner test.

To run just the offline font check, use `npm run test:app -- profiles-reader-fonts`
with `LINGUA_VERIFY_MODE=shared-local`. The test uses the real service worker
and encrypted chapter cache. It clears Chromium's HTTP cache before the first
offline read and inspects rendered glyphs through the Chrome DevTools Protocol.
It also checks that a connection change does not automatically end the offline
session or move the passage when the selected font becomes available.

## Online accounts

Set `LINGUA_VERIFY_MODE=online` and run `npm run test:app`. The online overlay
uses the production TLS nginx configuration and PostgreSQL on an internal
Docker network with no published ports. It creates a one-day CA and certificates
for this run only. The API trusts the CA for SMTP, Mailpit requires STARTTLS,
and Chromium uses its own disposable NSS trust database. No certificate bypass,
host trust-store edit, staging credentials or external mailbox is involved.
Use Docker Compose with support for `!override` and `!reset`.

The runner passes the host bootstrap link to the browser container over stdin.
The test enrolls an operator and two invited learners, runs the same study
workflow as the local test and verifies reset, suspension, session isolation
and re-login. Its sign-ins are paced for nginx's shared per-address throttle.
Only the list reporter runs in this container. Traces and screenshots are off
to avoid storing grants. This verifies SMTP delivery to an internal sink.
A restricted public-origin check with a controlled inbox remains a launch gate.
