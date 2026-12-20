# Isolated full-app verification

Run from the repository root. These files are for original synthetic fixtures
only. Do not merge this Compose file with production, mount a personal library,
or replace its synthetic credentials with production credentials.

For language, statistics and repeat-credit work, use the separate
[focused checks](language-support/README.md). Release evidence is summarized in
[one record](../docs/RELEASE_VERIFICATION.md); past implementation detail is in Git.

```powershell
docker compose -f verification/compose.yml -p linguaread-verify-20261028 up --build -d
python verification/smoke.py
python verification/restore.py
```

`smoke.py` exercises production authentication/setup, TXT import, vocabulary and
phrase saving, mining, real FSRS grading, duplicate review replay, and missing-key
feedback, then creates a three-second original silent WAV/SRT lesson. It permits
successful 200/201 responses and checks rejection paths explicitly. Re-running
adds tiny synthetic books/lessons; it does not erase them. It is an API smoke
workflow, not a substitute for a browser or touch test.

The source stack exposes only `127.0.0.1:18080`. The API and database use an internal
Docker network; only the web proxy joins the ingress network needed for host port
publication. Provider keys are empty, `ExternalWrites:Disabled` is true, and there
is no backup sidecar or remote report destination. Builds may download public
packages/images. The production Dockerfiles, migrations, scheduler, database,
and frontend build are used. This does not change existing deployments.

`python verification/restore.py` runs independently. It creates two disposable
projects on free loopback ports, seeds synthetic study data and takes an in-app
database dump. It copies the corresponding media and keys with the source
stopped. The destination recovers the marked archive before first boot, then
exercises in-app restore against that same installation. Both paths verify
session rejection, fresh login, vocabulary, reviews, audio SHA-256 and
decryption of a synthetic provider key. The runner removes its own projects
and checkpoints. No host media or key directory is mounted.

For the actual Anki importer check, install its official backend in an isolated
temporary directory (no changes to application dependencies or an Anki profile):

```powershell
python -m pip install --target "$env:TEMP\linguaread-anki-verification" anki==26.9.3
python verification/export.py
```

This uses the live source app, verifies context rows and spreadsheet protection,
creates a new temporary Anki collection, imports all six fields, verifies multiple
contexts/Unicode/literal HTML, and repeats the import after a translation change.
It checks that notes update without duplication and receive new Anki scheduling.
See the [export guide](../docs/VOCABULARY_EXPORT.md) for learner instructions.

The fixed synthetic password is `synthetic-learner-password`; the production-mode
setup token is `synthetic-operator-token`. These are test fixtures, never operator
credentials. Open [the source app](http://localhost:18080) for reader/audio tests.
Use 390×844 and 844×390 viewports, then reset the viewport override. Record real
phone/touch testing separately. A duplicate-review HTTP replay does not establish
that a browser's service worker and IndexedDB survive an actual network loss.

To stop the verification projects while retaining their checkpoints and volumes:

```powershell
docker compose -f verification/compose.yml -p linguaread-verify-20261028 stop
```

No deployment, publishing, external reporting, or release tagging is part of this
workflow. Record the tested revision, versions, results, and limitations for each
run; API checks and desktop browser viewports do not establish physical-phone or
complete offline-browser support.

## Previous-release cutover

Run `python verification/cutover.py` from the repository root with Docker,
Node, the client dependencies, Playwright Chromium and commit `1f2c416d`
available locally. The script builds the previous API and web images from
`git archive` and the candidate from this checkout. Only synthetic data and
randomly named Compose projects are used. It creates a real offline edit
through Chromium, checks a rollback copy of the pre-migration database,
all four media volumes and key ring, and upgrades the original in legacy mode.
It exercises a rejected and successful CLI restore, interrupted conversion
on both sides of the database commit, rejection of a wrong checkpoint and
the migrated owner's permissions. A return visit on the original browser
origin must preserve the exact queue and independent recovery copy without
replay, retire the old worker and remove its private text cache. With the
candidate stopped, the runner moves the restored prior release onto the same
port with a rotated signing key. The same browser profile must load the
prior bundle, regain service-worker control, require sign-in, replay exactly
one edit and retain the translated word after reload. The runner checks the
navigation count and compares the entire vocabulary export.

Record the printed local image IDs with the test result. The script removes
its own containers, volumes, generated tags and temporary browser directory
on exit. Use a separate approved, offline copy for a real installation drill.

The reusable CI workflow runs both scripts serially on a dedicated
GitHub-hosted runner with read-only checkout, full baseline history, and
12- and 17-minute command budgets respectively. An interrupt allows Python
to unwind the fixtures. A final step checks rehearsal project labels and
image tags, removes leftovers and fails on leaks. No archive or browser
profile is uploaded. All three image builds require this job.

## Wall-clock study

Run each mode from its own empty, private directory outside the checkout.
Use Docker locally and the same checkout throughout. Allow three days of
certificate validity for the internal HTTPS fixture. Online traffic stays
inside Docker. The shared-local fixture uses a random loopback port.

```bash
runner=/path/to/checkout/verification/study_day.py
python3 "$runner" begin --mode online --tag local
# On the next UTC date, using the original directory and daemon
python3 "$runner" resume
# After recording the results
python3 "$runner" clean
```

Repeat with `--mode shared-local`. Instead of `local` a cached deployment
tag such as `sha-79d673b` runs the corresponding prebuilt API and web images.
Keep the generated files, stopped containers and volumes between visits.
The first visit creates two readers with distinct translations of the same
term, sets a midnight UTC boundary and a one-day maximum interval, grades
each card and checks peer denial and review receipts. The next visit uses
fresh logins and requires the original cards to be due on the actual next
UTC date. Both visits stop the services. The runner refuses early or late
resumption. If a visit fails, preserve evidence and start a fresh two-day
run after cleaning that fixture. Do not edit the date or the database.
This tests the API through nginx. Browser acceptance and receipt in an
external mailbox are separate checks.

## Concurrent study and storage

Run on a test host with at least 1 GiB free, no other rehearsal active and
reviewed API and web images already built or pulled. Use their exact tags.

```bash
python3 verification/capacity.py --api-image "$API_IMAGE" --web-image "$WEB_IMAGE"
```

The probe uses two new capped projects in succession. It creates 12 original
illustrated EPUBs across two accounts while two other readers fetch and grade
36 cards. Check actual overlap, status counts, latency percentiles, Docker
CPU and working memory samples, storage deltas and OOM flags. The run is
short and Docker CPU percentages may be distorted by virtual CPU steal.
Keep host-level measurements separately. A sparse marker in each disposable
test volume exercises the profile and database admission limits without
filling the host disk. A separate 4 MiB memory filesystem forces an actual
media write failure. HTTP 507, no partial book or files, and a successful
smaller retry are required. The explicit `--expected-disk-full-status 500`
option is only for measuring older images that predate the fix.

## Config, backup and deploy-guard checks

- `python verification/local_mode_config.py` validates Compose boundaries for
  local/shared-local/online modes without starting containers (including
  port-publishing, proxy network and auth-mode constraints).
- `backup/test/run.sh` builds the backup sidecar image and runs
  `backup/test/backup.test.sh` (retention, strict `0600` dump permissions,
  `flock` contention, `INT`/`TERM` partial cleanup, webhook alerts and
  `health-watch.sh` checks), `python3 verification/deploy_guards.py` (database,
  dynamic `__EFMigrationsHistory`, image compatibility, stopped-sidecar cutover
  and active-refresh guards), and `backup/test/refresh.test.sh` against an
  isolated PostgreSQL 18.7 container.
- The Docker Chromium smoke suite (`npm run test:app` in
  `client/lingua-read-client`, across default `legacy`, `shared-local` and
  `online` modes) additionally verifies case-insensitive `/api/internal/`
  rejection, hidden/inert dialog isolation across paused `pageshow` session
  rechecks, and HTTPS/STARTTLS multi-user workflows.
