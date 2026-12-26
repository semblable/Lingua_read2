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
key ring, the database and all media volumes. The personal archive limit is
8 GiB including media. Chrome or Edge can stream a large download to a file
when the browser supports the save picker. The API needs private disk space
for the archive and its staged media. The Compose volume
`api_personal_backup` holds temporary restore data and recovery records.
Keep that volume private and persistent across container restarts.

For an existing owner installation, convert the verified database in place
after taking a host checkpoint. Keep the existing media volumes and key ring.
Conversion preserves the original study account. Re-enable scheduled
Hardcover sync, Discord reports and news imports after verifying sign-in
and checking their settings. Enter any former server-level translation
credentials you intend to use as account credentials.

### Staging nightly refresh

Nightly refresh is scheduled at `00:47` (`backup/crontab`) and restricted to
staging in ready legacy-owner mode. `backup.sh` takes a shared lock with retry
loops compatible with BusyBox `flock`, handles `INT`/`TERM` traps to remove
partial dumps and `/tmp/rclone.conf`, excludes `*.partial` from uploads, and
runs under `stop_grace_period: 60s`. Managed deployments stage files and `.env`
in `.deploy-staging` under `umask 077` (`predeploy` mode `0700`, `*.dump` mode
`0600`) and promote them only after all refresh, cutover and dynamic
`__EFMigrationsHistory` compatibility guards pass. Refresh checks
the staging host record and source archive before changing live files. It
preserves the staging owner password, revokes legacy sessions, and keeps only
staging's lookup and AI credentials. Configure sufficient disk space for the
staged database, the downloaded media and a temporary copy of staging's media.
Keep `REFRESH_FROM_PROD` disabled during a pilot conversion or restore.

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
