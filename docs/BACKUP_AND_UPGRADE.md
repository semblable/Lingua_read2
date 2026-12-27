# Backups and upgrades

LinguaRead is experimental. Database migrations run when the API starts; an older
binary is not guaranteed to work against a migrated database. Record the exact
commit and image tags before every upgrade. There is no stable release or
backward-compatibility promise implied by the frontend's package version.

## What to preserve

| Item | Contents | Recovery expectation |
| --- | --- | --- |
| Settings → Data management → Download backup | PostgreSQL custom-format `.backup` from `pg_dump` | Database only; includes settings, vocabulary, review history, and media references |
| `api_audio_lessons` | Uploaded lesson audio; SRT content is stored in the database | Preserve audio files separately |
| `api_audiobooks` | Uploaded audiobook tracks | Preserve files separately |
| `api_epub_assets` | Extracted EPUB assets | Preserve files separately |
| `api_hardcover_covers` | Cached cover images | Preserve when recovering the same library |
| `api_dp_keys` | ASP.NET Data Protection key ring and private `installation.json` in `/app/keys` | Preserve together with the matching database and deployment configuration |
| `.env`, deployment configuration, optional `secrets/rclone.conf` | Credentials and host/remote settings | Store privately; do not commit or attach to issues |

The optional backup sidecar snapshots the database and mirrors media. Arrange a
separate, protected copy of `api_dp_keys` and the deployment configuration.
A marked database requires its matching `installation.json` to start. Recover a
Drive archive into an empty database with the offline procedure if the record is
missing. Provider credentials protected by a lost key ring must be entered again.
See [Restore a marked archive from Drive](#restore-a-marked-archive-from-drive).
Browser-only offline queues are not included in a server backup; reconnect and let
pending activity synchronize before taking a recovery checkpoint.

### Separate encrypted key-ring schedule

The [host script](../ops/backup-keyring.sh) is opt-in. It requires a marked
installation, a local Docker volume, GNU tar, OpenSSL 3 with CMS support and
an independently mounted, access-controlled off-host destination. Keep the
private key offline with the recovery operator. Keep both the destination
and its credentials separate from the database backup store.

1. On the offline recovery machine create a dedicated RSA encryption certificate
   and encrypted private key. Transfer only the public PEM certificate to the
   host. Compare fingerprints privately and schedule certificate renewal.
2. Install the script under `/usr/local/lib/linguaread/` and the
   [service](../ops/linguaread-keyring.service) and
   [timer](../ops/linguaread-keyring.timer) under `/etc/systemd/system/`.
   Keep them root-owned. In root-only `/etc/linguaread/keyring.env`, set
   `KEY_VOLUME` to the verified project volume ending in `_api_dp_keys`,
   `KEY_CERTIFICATE` to the absolute public certificate path and
   `KEY_DESTINATION` to the dedicated mount point. Verify the mounted source
   independently and configure remote retention and failure alerts.
3. After approval, run `systemctl daemon-reload` and
   `systemctl start linguaread-keyring.service`. Recover the new ciphertext
   on the disconnected recovery machine in a private, encrypted workspace.
   Run `umask 077`, then
   `openssl cms -decrypt -binary -inform DER -in snapshot.cms -recip recipient.pem -inkey private.pem -out verified.tar`.
   Only after successful decryption inspect the inventory and extract into an
   empty directory. Compare every key and the installation record and prove
   decryption of a known setting in a matching isolated restore.
4. Enable `systemctl enable --now linguaread-keyring.timer` only after a
   successful rehearsal. Check the first scheduled copy at 00:15 UTC and
   monitor failures, missing snapshots and expiry. Repeat after key changes.
   A daily snapshot can differ from the database dump. Capture a fresh
   matching set with writers stopped at each maintenance window.

## Before an upgrade

1. Read the release/commit notes, including PostgreSQL major-version requirements.
   Record `git rev-parse HEAD`, `docker compose images`, and the Compose project
   name privately. Image tags such as `latest` are mutable; retain immutable
   `sha-<short7>` tags or image digests for a reproducible recovery.
2. Pause imports, reviews, and background writers while taking a consistent
   checkpoint. Download a database backup, then stop the API while making matching
   copies of the media and key volumes. Preserve configuration separately.
   Use `docker compose volumes` or `docker volume ls` to locate the actual named
   volumes; Compose prefixes them with the project name.
3. Restore the checkpoint into an **isolated** Compose project with separate
   volumes and ports. Set `EXTERNAL_WRITES_DISABLED=true`, omit backup/reporting
   services, and block external integrations at the environment/network level
   when testing private production data. The flag alone is not an egress block.
4. Verify a known book, vocabulary/statuses, review history, audio playback/seeking,
   and provider-secret recovery without sending private text to a provider.
   Record the result in [deployment evidence](DEPLOYMENT_EVIDENCE.md).

Do not treat a successful download or a successful container start as proof of
recoverability. Keep the source checkpoint until the restore has been checked.

## Owner upgrade and invite-only cutover

Use two separate maintenance windows. The first preserves the current login.
The second changes it to a verified online operator account. Stop after the
first window if mail, HTTPS or recovery is unproven. Keep invitations,
redemption and learner access closed. The
[promotion workflow](../.github/workflows/promote-prod.yml) also advances
`main`. Obtain explicit approval for both before dispatching it with the
reviewed staging tag. Promotion alone does not convert an account.

### Private checkpoint record

Name the recovery operator and record the freeze time in UTC, source release,
candidate commit, immutable API, nginx, backup and PostgreSQL image digests,
project, database target, mode and a unique checkpoint reference. Store the
record privately with the deployment configuration. Record **pass, fail or
pending** for each item below. A missing item blocks the change.

| Check | Required evidence at each freeze |
| --- | --- |
| Browsers | Inventory every device and app window. Sync pending work, verify edits and listening positions online, close all tabs. Preserve ambiguous queues and postpone for missing devices. |
| Writers | Restrict ingress, drain jobs, stop API replicas, imports, schedules and refresh. Keep PostgreSQL available. Confirm that no other process can write during capture. |
| Database | Record a checksum of the custom dump, PostgreSQL version, migration history, exactly one expected legacy owner, library and SRS totals. Restore into a fresh isolated database with error handling enabled. |
| Media | Capture all four named volumes above at the same freeze, including empty ones. Compare file counts, byte totals and per-file hashes after restore. Check links from the restored database and play and seek both audio types. Open an illustrated EPUB and check covers. |
| Keys and configuration | Restore the separately protected key volume with original permissions and the matching configuration. Compare the key inventory privately. Verify decryption of a known protected setting without printing or sending it. Check the installation record if present. |
| Recovery rehearsal | Use separate storage, ports and a private network with egress blocked. Disable external writes, mail delivery, backup and reporting. Verify the source release first, then the candidate, including repeat startup. Prove a return to the source release on another copy. |

### Window 1 — preserve owner access

For managed production, stop public ingress and the API before the freeze.
Leave PostgreSQL running. In the private deployment directory create
`secrets/maintenance-ip` (0600) containing `closed` before promoting an
unmarked installation. The deployment validator requires this file for
first adoption and checks for a nonempty production backup configuration.
While the file exists the workflow disables scheduled news, Discord and
external integration writes. It renders a restricted TLS server in the
staged nginx configuration. Only GET and HEAD of `/`, `/healthz`,
`/api/Health` and `/api/Health/ready` are public for smoke checks. HTTP
continues to redirect and serve the health probe. Confirm private routes
return 503 from an independent address before opening owner access.

For private sign-in tests use one verified public source IP in place of
`closed` only with direct ingress and a dedicated trusted network. All
clients behind that address still require normal authentication. To
change the restriction, re-render a **fresh** template using the
[host validator](MULTI_USER_PILOT.md#deployment-and-refresh-safeguards)
and current saved mode. Test the configuration, replace the host file
and recreate nginx to refresh the single-file bind mount. Editing the
control file alone has no immediate effect. For approved reopening, retire
the control file, restore the intended schedule settings from the private
configuration, validate again with the marked mode and recreate the API
and nginx. Recheck access, readiness and jobs.

The managed deploy also saves and lists a separate custom database dump
in `predeploy` before rolling an active database. Failure stops deployment.
Older snapshots are retained. Monitor free space and review retention
privately. A successful archive listing does not establish recoverability.

1. Retain the complete pre-upgrade checkpoint. For a database without
   `AccountInstallations`, verify the known legacy migration prefix and sole
   seeded owner. There is no ID to copy from that dump. A ready host record
   paired with a missing marker is a mismatch. Stop and investigate.
2. Use the guarded build with `legacy-owner` and `start`, preserving existing
   authentication. Keep the PostgreSQL downgrade guard. A first adoption
   generates an installation ID. Never reuse an isolated rehearsal's ID.
3. Run [host status](MULTI_USER_PILOT.md#host-commands-and-cutover) on the
   guarded installation. Compare the private host record to the ready database
   marker, including target, mode and ID. Check the sole user row against the
   expected owner separately. Verify legacy sign-in, library totals, reviews,
   media and decryption again after restart. Run the legacy browser preflight
   on every device before scheduling conversion.

### Window 2 — convert and verify the operator

1. Freeze again. Take and restore-test a **new marked legacy checkpoint**.
   Record the verified IDs and checkpoint reference. Confirm a trusted HTTPS
   origin and working mail flow on a separate synthetic installation. Keep
   real library copies disconnected from outbound services.
2. With the API stopped, configure online network exposure, exact origin
   and mail. Remove legacy auth options. Use the matching project and overlays
   for `host convert <installation-id> <owner-id> online <checkpoint-reference>`.
   Retry interrupted conversion only with the same arguments and signing
   configuration. Verify the same IDs, new generation, online mode and
   disabled operator with no pending conversion.
3. Restrict access to the owner. Use `host bootstrap <installation-id>` and
   its private one-time link to verify the mailbox and set a new password.
   The previous password is cleared. Confirm one active operator with the
   original user ID, successful fresh login after restart, denial of prior
   sessions and MPV tokens, and denial of whole-instance web backup and restore.
   Recheck the checkpoint comparisons. Verify account and preset controls.
   Review provider settings and explicitly opt back into desired schedules.
4. Require separate approval to admit one invited learner. Verify independent
   libraries, denied peer reads and writes, sign-out and account switching,
   phone study, reset delivery and next-day review. Check sustained latency
   and disk headroom before expanding. Keep public registration closed.

### Stop and recover

For a failed preflight, resume the unchanged deployment. After writes begin,
pause on any mismatch, failed revocation, lost data, unexpected outbound
activity or cross-account access. Keep host recovery available. Preserve the
failed state and browser storage, quantify later edits and get operator
approval for any loss. Prefer a verified fix while paused. To return to the
previous release, restore the checkpoint from **that window** with its
matching database, media, keys, configuration and images. Restore the original
unmarked state for a pre-marker release. Never run old binaries on the
converted database. Rotate the legacy JWT key for a legacy return. For a
marked recovery, refresh the generation, revoke sessions and grants, discard
stale mail and reconcile credential changes and suspensions. Recheck the
original browser, login, isolation, content, media and decryption before
reopening. See the [rollback gates](MULTI_USER_IMPLEMENTATION_PLAN.md#cutover-and-rollback).

## Upgrade and verify

For a source installation, after the checkpoint:

```powershell
git status --short
git pull --ff-only
docker compose up --build -d
docker compose ps
docker compose logs --tail 100 api
```

Resolve local modifications before pulling. A tracked release can be selected with
`git checkout <reviewed-tag>` instead of pulling the tip of a branch. On managed
staging/production hosts, use the existing promotion workflow rather than mixing
manual source builds with deployment-managed image tags.

Check the health endpoint, open the local workspace or sign in, then open an
existing lesson, change a disposable test word, review a card, and play/seek audio.
Confirm media and secrets still
work. Major PostgreSQL upgrades require their own tested dump/restore procedure;
changing the image version over an old data volume is not a migration.

### Fractional lesson totals

The [fractional Read/Listened controls](FRACTIONAL_STUDY_TOTALS.md) require
`20261105122010_FractionalLessonStudyPasses`, applied when the upgraded API starts.
Deploy the matching client and server together. Existing study events become
1.0× passes; older activity without pass events is not converted into invented
counts. Reading edits affect words-read statistics and goals, while listening
time remains separate.

Verify an existing lesson's totals and use a disposable lesson to save 2.5×,
reduce to 0.3×, and record another whole pass. Check words-read totals and confirm
that listening-count edits do not change tracked seconds. The schema downgrade
refuses to discard fractional corrections. Older binaries do not interpret those
corrections; restoring the compatible checkpoint is required for an old-version
recovery rather than simply switching images.

## Recovery

Stop writers and preserve the failed state for diagnosis. Restore the pre-upgrade
database, media, configuration, and key ring into an isolated environment running
the recorded compatible application/database versions. Verify that environment
before switching traffic. Do not assume `git checkout` or an old image tag undoes
database migrations.

The in-app **Restore from Backup** is available in legacy-owner mode. It replaces
the target database after staging the archive and invalidates the cached
language list. Use the host restore command in shared-local and online modes
with the API and other database connections stopped (exclusive live-DB check),
and recover the matching media and key volumes separately. Never run
`docker compose down -v` on an installation whose data you
want to retain. [Host commands](MULTI_USER_PILOT.md#host-commands-and-cutover)
The [synthetic recovery job](../verification/README.md#previous-release-cutover)
runs an offline marked-archive recovery, in-app restore and previous-release
cutover before image builds. It also checks the preserved browser on rollback.
Repeat with the actual checkpoint, matching configuration and images before
an upgrade. Preserve unsynced browsers until their owner confirms recovery.
Never use a production-derived backup in CI or a mail-enabled pilot.

### Restore a marked archive from Drive

1. Select the trusted dump for the intended environment. Retrieve the expected
   installation ID and mode from your private copy of the `host status` output.
   Record these values with the deployment configuration at every checkpoint.
2. Configure an isolated Compose project with fresh volumes and the backed-up
   mode, origin, and database settings. Set `LINGUAREAD_DEPLOYMENT_INTENT=start`.
   Keep ingress, background jobs, and the API stopped while restoring. Start
   only PostgreSQL. The command needs permission to create a side database and
   enough space for that database and a temporary dump in the API container.
3. Restore the separately protected Data Protection volume if available,
   preserving its ownership and permissions. If it includes an
   `installation.json`, that record must match the database host, port, name,
   installation ID, and mode. For an intentional move to different database
   coordinates, keep the old record privately and restore the key ring alone.
   Leave the replacement volume empty if it is entirely lost. The command
   creates the correctly bound record, and users can re-enter lost provider
   credentials in Settings.
4. Put the dump on a private path readable by the API container. Set
   `INSTALLATION_ID`, `ACCOUNT_MODE`, and `DESTINATION_DB` to the verified
   values and run the offline command. Add the network overlay when the
   installation uses it.

```bash
dc=(docker compose --env-file /private/recovery.env -p lingua-drive-recovery -f docker-compose.yml)
"${dc[@]}" up -d db
"${dc[@]}" run --rm --no-deps -v /private/recovery:/recovery:ro api \
  host recover-installation "$INSTALLATION_ID" "$ACCOUNT_MODE" "$DESTINATION_DB" /recovery/selected.backup RESTORE
```

5. If the command is interrupted, rerun it with the same archive, target,
   mode, and signing-key configuration. Until recovery finishes, startup
   stops at the pending record. If you configure a profile signing key
   explicitly, use a fresh key for recovery and keep it fixed across retries.
   Rotate `JWT_KEY` for legacy password mode before reopening ingress.
6. Restore the four media volumes. Drive uploads the dump and media mirror
   separately, and `media/current` can be newer than the dump. Check
   `media/deleted` for replaced or removed files when using an older dump.
   Start with restricted ingress. Verify `host status`, account access,
   library, media and reviews. Recovery revokes sessions and closes pending
   grants. For online mode, verify operator access and reapply suspensions
   before opening learner access or reissuing links.

The offline command requires a marked archive because the archive's ID and mode
establish which installation can be restored. For a trusted dump predating
installation markers, verify the legacy release history and owner and restore
into an isolated empty database using PostgreSQL tools. Adopt that database
with the guarded API, `start` intent and explicit `legacy-owner` mode.

The PostgreSQL recovery tests use the isolated `studycheck` database and
matching major-version `pg_dump` and `pg_restore` clients. For a local test run
with multiple client versions installed, set `LINGUA_TEST_PGDUMP` and
`LINGUA_TEST_PGRESTORE` to the matching executables.

## Personal backups in account modes

Open **Settings → Study settings and integrations → Data management** to save
a personal ZIP. Sync offline work first. The archive contains the account’s
synced study data and referenced media. Keep it private. The restore screen
previews its contents and checks the destination language presets before
restoring it into an empty signed-in account. Use a new local profile, a new
invited learner, or a fresh installation for the destination.

Configure provider keys and webhooks again after a personal restore. Use the
separate host backup for installation recovery, including configuration, the
key ring, the database and all media volumes. Set `PERSONAL_BACKUP_MAX_BYTES`
to a positive byte limit up to 8589934592 (8 GiB including media) and
`ACCOUNT_MEDIA_QUOTA_GIB` to a positive whole GiB per account (default 16).
Measure current media, database, WAL, snapshots and free space first. Budget
for planned accounts, concurrent exports, uploads, extraction and publication,
plus a complete rollback copy and operating reserve. Test the largest intended
restore and verify disk headroom before opening invitations. A compressed
archive limit alone cannot bound the extracted data.

The personal ZIP limit applies independently to the downloaded file and its
expanded contents, including the study manifest. Leave room above the audio
quota for images and study data. A 4 GiB audio quota with a 5 GiB archive
limit allows 512 MiB of images and up to 192 MiB of study JSON with room
for ZIP overhead. Check the actual library before applying this example.
Version 1 supports up to 300,000 study rows plus 1,000,000 text-word links
and 25,000 attached files. Each link stores the occurrence count of a word
in a text. Larger archives retain the same format but older builds with
lower limits can reject them. Keep a compatible restore build.

With one API process, restores serialize. Pending previews and incoming
uploads share one archive budget. Downloads have a separate aggregate
budget. During restore, also allow for the extracted media and one extra
copy of the largest file while publishing it. The original ZIP stays
available for retry until completion or expiry. Allow additional space for
imports, DB and WAL growth, interrupted jobs and operational reserves. Run
the [large synthetic rehearsal](../verification/README.md#large-personal-archives)
before increasing quotas.

Chrome or Edge can stream a large download to a file
when the browser supports the save picker. The API needs private disk space
for the archive and its staged media. The Compose volume
`api_personal_backup` holds temporary restore data and recovery records.
Keep that volume private and persistent across container restarts.
Personal restore enforces a 512 MiB image limit and the destination audio
quota. A final import can take an account over the image threshold while
export remains available. Keep the source until a destination restore passes.

For an existing owner installation, convert the verified database in place
after taking a host checkpoint. Keep the existing media volumes and key ring.
Conversion preserves the original study account. Re-enable scheduled
Hardcover sync, Discord reports and news imports after verifying sign-in
and checking their settings. Enter any former server-level translation
credentials you intend to use as account credentials.

### Staging isolation and old refresh recovery

Managed staging pins `REFRESH_FROM_PROD=0`, mounts all four media volumes
read-only and uses a credential-free local rclone alias under
`/backups/staging-local`. The nightly refresh entry is inert. Local copies
share the host failure domain. Verify the staging sidecar mounts after deploy.
Before production conversion, retire any historical shared credential and
sanitize historical staging copies under a separate approved retention plan.
The Docker socket grants host-level access, so unmounting a credential alone
cannot protect it from a compromised host. Use independent credentials and a
separate destination if off-host staging backups are needed.

`backup.sh` takes a shared lock with retry
loops compatible with BusyBox `flock`, handles `INT`/`TERM` traps to remove
partial dumps and `/tmp/rclone.conf`, excludes `*.partial` from uploads, and
runs under `stop_grace_period: 60s`. Managed deployments stage files and `.env`
in `.deploy-staging` under `umask 077` (`predeploy` mode `0700`, `*.dump` mode
`0600`) and promote them only after all refresh, cutover and dynamic
`__EFMigrationsHistory` compatibility guards pass.

A handled cutover failure puts the original staging database, media and
installation record back. If the sidecar or host stops abruptly and leaves
`/backups/prod-refresh/cutover`, keep ingress and the API stopped. Preserve the
cutover directory and both databases. The file records the original and
incoming database OIDs. Identify which copy is currently named `POSTGRES_DB`
before restoring the original name. If `media-snapshot-ready` exists, restore
the saved media directories in `before/`. If `installation.pending.json`
exists, put the original `installation.json` back. The next nightly
refresh remains blocked until the operator verifies recovery and removes that
marker. After a successful refresh, `POSTGRES_DB_prev` retains only the previous
database. Use a matching external checkpoint for a later full rollback.

## Passwords and session recovery

In password-free local mode, the owner workspace opens automatically and password
and logout controls are unavailable. Existing credentials are preserved. Local
mode is not a password reset and must not be exposed through a network proxy or
tunnel. To return to password login, set `LINGUAREAD_LOCAL_MODE=false`, configure
a valid `JWT_KEY`, and recreate the API. If no password exists, configure an
initial password (at least 12 characters) or an operator setup token first. See
the complete [switching instructions](../SETTINGS.md#2-security--authentication).

For upgrades from older base Compose configurations, nginx now binds only
`127.0.0.1`, with `HTTP_PORT` defaulting to 80. Use the production overlay for
HTTPS network hosting; it forces password authentication even when a copied
`.env` enables local mode. Its replacement port mapping requires Compose 2.24.4
or later. Password-free Docker use requires Engine 28 or later for localhost port
isolation. Preserve your private `.env` and check the intended mode after any
restore, because configuration is part of the recovery checkpoint.

The following password and session recovery instructions apply to legacy-owner
password mode.

Settings → Account → Change password requires the current password and
revokes other sessions. Logout revokes all sessions for this single account.
The first upgrade to stamp-validated sessions signs existing browsers out once;
no database migration is needed. Revocation requires a successful server request;
closing a tab or clearing local cookies cannot revoke a copied token.

There is no public forgotten-password or email-reset endpoint. An operator who
has lost the password should take a checkpoint, restrict access, stop the API,
and use a private PostgreSQL session against the intended database:

```sql
UPDATE "Users"
SET "PasswordHash" = NULL, "SecurityStamp" = gen_random_uuid()::text
WHERE "Id" = 'a1a1a1a1-b2b2-c3c3-d4d4-e5e5e5e5e5e5';
```

Confirm exactly one row changed. Set a new private `LINGUAREAD_PASSWORD` and
recreate the API with the updated environment. The initializer fills an empty
hash only; changing that variable alone does not override an existing password.
Sign in before restoring network access. Do not reopen anonymous setup on an
exposed server as a recovery mechanism.

A database restore also restores its historical authentication stamps. Rotate
`JWT_KEY` and recreate the API after recovery to ensure previously revoked
cookies cannot become valid again. Preserve the new configuration privately.

## Report destinations

Reports accept HTTPS on the default port with no user information or fragments.
Discord hosts retain their existing support. Custom `/webhook/report/...` relays
require an exact operator-configured `Discord:AllowedReportRelayHosts` entry
(environment example: `Discord__AllowedReportRelayHosts__0=reports.example.org`).
The report HTTP client rejects redirects and connects only to public IP addresses,
including after DNS resolution. Private-network relays are excluded. Existing
relay users need this explicit allowlist on upgrade. No report is sent by the
verification workflow; `ExternalWrites:Disabled` and network isolation remain on.
