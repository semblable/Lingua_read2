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
independent reviews, stale tabs and cross-profile denial. Unset the variable
to return to the single-owner test.
