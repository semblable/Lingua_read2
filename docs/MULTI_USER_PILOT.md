# Multi-user pilot

The [owner migration](DEPLOYMENT_EVIDENCE.md#phase-5-owner-migration) is complete.
Keep registration, invitations and learner access closed. Run multi-account
tests in a disposable project with separate browser profiles. The
[rollout plan](MULTI_USER_IMPLEMENTATION_PLAN.md#release-gates-by-mode)
defines the checks for wider access.

## Release evidence and remaining work

See [current staging](#current-staging) for what to test before promotion.
The following results cover earlier pilot releases.

In the [21 December release matrix](DEPLOYMENT_EVIDENCE.md#phase-4-release-matrix),
[Staging 50888046972](https://github.com/semblable/Lingua_read2/actions/runs/50888046972)
passed 13/13 jobs at `e3c22506`. The [review follow-up](DEPLOYMENT_EVIDENCE.md#review-follow-up-on-21-december)
records the tested image digests and workstation results.
[Staging 50874927220](https://github.com/semblable/Lingua_read2/actions/runs/50874927220)
passed 13/13 jobs at `94ab48bc`, following [50627157206](https://github.com/semblable/Lingua_read2/actions/runs/50627157206)
at `73ac66b4` (including both recovery drills) and [50760611931](https://github.com/semblable/Lingua_read2/actions/runs/50760611931)
at `0fc6b2c3`, both also 13/13. See the [workstation follow-up](DEPLOYMENT_EVIDENCE.md#workstation-follow-up)
for trusted pilot TLS, phone network checks, touch emulation and disk pressure.
Those runs deployed the former legacy site.

[Staging run 49041812114](https://github.com/semblable/Lingua_read2/actions/runs/49041812114)
passed for `7d4ea3ef` on `dev`, including PostgreSQL 18.7, both Chromium shards,
legacy persistence and shared-local isolation in Docker, and Deploy / staging.
This is the baseline. The [evidence log](DEPLOYMENT_EVIDENCE.md#multi-user-pilot)
separates that run from the working tree and the private staging drills.

The [next staging baseline](https://github.com/semblable/Lingua_read2/actions/runs/49145099202)
passed at `77d0e36b`. The external health and compression checks ran with
certificate verification disabled on staging. They cannot establish trusted
HTTPS. The [follow-up fixes](MULTI_USER_IMPLEMENTATION_PLAN.md#review-follow-up-after-77d0e36b)
change the database schema. Subsequent post-`38a64195` review hardening is
tracked in [review follow-up after 38a64195](MULTI_USER_IMPLEMENTATION_PLAN.md#review-follow-up-after-38a64195)
without adding a new EF migration. Read the upgrade notes before reusing a pilot.

1. Repeat the [three isolated Docker fixtures](../client/lingua-read-client/app-smoke/README.md)
   and the [upgrade and rollback drill](../verification/README.md#previous-release-cutover).
   These passed on the candidate, including browser isolation, real queued
   work from the previous release, and recovery after interrupted conversion.
   Rerun on the final commit. Keep production invitations closed.
2. The password-protected owner passed the synthetic upgrade. The local owner
   passed conversion and rollback on a [disconnected staging copy](DEPLOYMENT_EVIDENCE.md#private-staging-rehearsal).
   The [second-device check](DEPLOYMENT_EVIDENCE.md#second-device-check) passed
   on Linux staging and on the workstation LAN. Repeat after any binding
   or network change. Nightly
   refresh and rollback passed with local rclone storage. The separate
   [staging Drive restore](DEPLOYMENT_EVIDENCE.md#staging-drive-recovery)
   also passed. Before a real cutover, record the recovery operator, freeze
   writers and verify the release images and complete checkpoint together.
3. Six readers passed the real next-day visit. The [controlled inbox checks](DEPLOYMENT_EVIDENCE.md#workstation-follow-up)
   covered enrollment, password reset, host recovery, learner invitation,
   address change and session revocation on the restricted `73ac66b4` HTTPS
   installations (separate password-change notification receipt remains
   unconfirmed; old-address alert delivery and invitation replay denial were
   tested internally).
   The operator reported success with the public phone demo. Full-app
   phone study remains open. The short staging EPUB run found high review
   latency. Keep bulk
   imports outside study sessions on that host. Set disk quotas and repeat
   under sustained load on the intended host.
   Follow the [release gates](MULTI_USER_IMPLEMENTATION_PLAN.md#release-gates-by-mode)
   before changing defaults, opening invitations or enabling learner access.

## Choose a mode

For an existing hosted library, use the [two-window owner upgrade](BACKUP_AND_UPGRADE.md#owner-upgrade-and-invite-only-cutover).
Keep the current login through the guarded legacy upgrade, then convert the
same user to the online operator after verifying a second checkpoint.

- **legacy-owner** preserves the original owner login or password-free local
  access. Use [the single-owner instructions](../README.md#installation-docker).
- **shared-local** starts with an empty profile picker. Anyone with access to
  the computer can create profiles, see profile names and open unprotected
  profiles. A password protects a profile inside the app. A machine administrator
  can access the files and database. Use separate OS and browser profiles on
  shared computers where browser storage cannot be trusted.
- **online** requires an exact HTTPS origin, a host-enrolled operator and a
  working SMTP service. Learners need invitations and verified email addresses.
  An operator manages enrollment, learner access and language presets. Each
  account has its own study data.

Sign in online before using offline features. Choose a language in settings,
import a TXT or illustrated EPUB in the library, then open a word in the reader
to save a definition and study the card. In Terms, select the language before
importing a simple CSV. Preview the changes, including card counts. Status 0
rows are skipped. Missing levels on new terms default to Known. Updates to
existing definitions or levels require separate opt-ins. Retry an uncertain
commit from the same preview. Refresh the list before starting a new import.

Use **Lock and sign out** before changing readers. If sign-out cannot be
confirmed, reconnect and retry it. Open local sessions expire after 12 hours.
Protected local sessions also lock after 30 minutes idle. New online sign-ins
last up to 90 days from sign-in, even after closing the browser. Activity does
not extend that deadline. Sign out on shared devices. Existing seven-day
sessions retain their original 24-hour idle limit. Other tabs must reload after a
switch. Both account modes support audio, MPV, decks, account-scoped offline
study, provider settings, integrations and [personal backups](BACKUP_AND_UPGRADE.md#personal-backups-in-account-modes).
After conversion, issue a new MPV token, review account credentials and
opt back into scheduled Hardcover sync, Discord reports and news imports.
Whole-installation backup and restore are host operations. Standalone bookmark
import and global text maintenance are blocked in account modes. See the
[route inventory](../server/LinguaReadApi.Tests/AccountRoutes.txt).

Enable **Settings → Offline study** while connected on a personal device.
This browser stores a non-exportable key. Anyone using the same browser
profile can open the saved study for up to 90 days. A disconnected device
cannot see remote sign-outs or suspension until it reconnects. After five idle
minutes, or when a shared-local tab is hidden, disconnected study pauses.
You can reopen it offline while the 90-day permission is valid. Manual lock
and sign-out revoke access through the app but leave encrypted records and
the usable device key in this browser profile. Use a private browser profile.
Before sharing the profile, sync pending changes and choose **Reset offline
data on this device** to remove this account’s records and key. Reconnect and unlock in
Settings to renew access. For older downloads enter the original passphrase
once while signed in to keep the encrypted records and pending edits.
Reader appearance is saved in this account’s offline storage. Changes made
while disconnected stay on this device until the next connected session,
when your account settings take precedence. Open texts and
start reviews while connected to save them. Download audio lessons again
from the reader after conversion. Account downloads are limited to 128 MiB
per lesson. Preserve the old browser until all pending work is accounted for.

## Fresh shared-local installation

Use a separate checkout with a private `.env` copied from `.env.example`.
Set a new database password and the following values. Leave legacy password,
setup, recovery and administrator fields blank. Keep the HTTP port bound to
host loopback and the API unpublished.

```dotenv
LINGUAREAD_ACCOUNT_MODE=shared-local
LINGUAREAD_DEPLOYMENT_INTENT=initialize
LINGUAREAD_LOCAL_MODE=false
HTTP_PORT=8080
LINGUAREAD_PUBLIC_ORIGIN=http://localhost:8080
```

```sh
docker compose -p linguaread-pilot -f docker-compose.yml up --build -d
docker compose -p linguaread-pilot -f docker-compose.yml ps
```

Open exactly `http://localhost:8080`. Use a browser that accepts Secure
cookies on localhost. After the first successful start, set
`LINGUAREAD_DEPLOYMENT_INTENT=start` and recreate `api` and `nginx` with the same project
and volumes (`docker compose -p linguaread-pilot -f docker-compose.yml up -d --force-recreate api nginx`). Keep the data-protection keys volume, including its private
`installation.json`, with its matching database. A missing record, unexpected
database or mismatched mode can stop startup. Inspect the target and recover
the matching volumes. Never fix a failed upgrade by initializing a new target.

For Docker, narrow `TRUSTED_PROXY_NETWORK` to the actual nginx network. If
Docker translates host loopback to its bridge gateway, verify the host binding
and source address first. Only then supply that single address with a /32
prefix in `LINGUAREAD_LOOPBACK_GATEWAY`. Keep that option empty in online
mode. Verify denial from a second device before sharing a workstation.
Do not enable the development override, publish port 5000 or put a network
proxy in front of shared-local.

## Online evaluation

Use a fresh, isolated HTTPS site. Set `LINGUAREAD_ACCOUNT_MODE=online`,
`LINGUAREAD_DEPLOYMENT_INTENT=initialize` and the complete HTTPS
`LINGUAREAD_PUBLIC_ORIGIN`. Disable legacy auth and supply
`LINGUAREAD_MAIL_HOST`, `LINGUAREAD_MAIL_PORT`, `LINGUAREAD_MAIL_FROM`
and any required `LINGUAREAD_MAIL_USERNAME` and `LINGUAREAD_MAIL_PASSWORD`.
The transport requires STARTTLS. The production overlay publishes ports
80 and 443 on all interfaces. For a restricted test use the additional
overlay below. Switch the deployment intent to `start` after initialization.

Run the host `status` and `bootstrap` commands. Open the private one-time
link in a trusted browser within 30 minutes, enter the operator address and
complete email verification. Keep links out of logs, tickets and shared shell
history. Sign in, then use account settings to control invitation issuance,
redemption and learner access separately. Start with one test address.
Reissue failed invitations. Verify reset delivery, suspension and sign-out.
A recovery mail request can require a retry after a service restart. To
pause the pilot, disable all three controls. Use host recovery if the operator
loses access to the verified mailbox.

### Single-inbox external pilot

Use a **new checkout, project, keys, volumes and private environment file**.
Never add external mail to the staging refresh target or point this overlay
at a copy of a personal library. The external-writes flag for integrations
does not disable account mail. The overlay binds only nginx TLS to loopback
and restricts the SMTP transport to one exact address. It blocks other
recipients without redirecting their links. It is separate from CI.

1. Verify a dedicated sender subdomain using the provider's [DNS records](https://resend.com/docs/dashboard/domains/introduction).
   Keep the root website and inbound MX unchanged. Disable link and open
   tracking. Create a sending-only key scoped to that subdomain. Store it
   as a single line outside the checkout, readable by the API container
   user only and the host administrator. Keep the key out of Git, logs,
   command arguments and environment dumps. The [SMTP endpoint](https://resend.com/docs/send-with-smtp)
   uses port 587 and username `resend`.
2. Obtain a trusted certificate for a separate pilot hostname, for example
   with DNS validation. Put `fullchain.pem` and `privkey.pem` in a dedicated
   directory readable by nginx uid 101. Configure an SSH local forward from
   127.0.0.1:18443 to 127.0.0.1:18443 on the pilot host. Resolve the pilot
   hostname to 127.0.0.1 on that client only. Use its exact HTTPS origin
   including the port, with normal certificate and hostname checks enabled.
3. Start with private copies of the base settings and new credentials.
   Set both image tags to the reviewed staging SHA tag, choose a narrow
   proxy network and size PostgreSQL and the API for the host. Clear legacy
   auth settings, provider keys, report destinations and all backup/refresh
   options. Do not copy the deployment environment. Example placeholders follow.

```dotenv
LINGUAREAD_ACCOUNT_MODE=online
LINGUAREAD_DEPLOYMENT_INTENT=initialize
PILOT_ORIGIN=https://pilot.example.org:18443
PILOT_FROM=accounts@mail.example.org
PILOT_INBOX=controlled@example.org
PILOT_TLS_DIR=/private/pilot/tls
PILOT_SMTP_FILE=/private/pilot/sending-key
```

```bash
dc=(docker compose --env-file /private/pilot/app.env -p linguaread-mail-pilot
    -f docker-compose.yml -f docker-compose.prod.yml -f verification/compose.pilot.yml)
"${dc[@]}" config --quiet
"${dc[@]}" up -d --no-build db api nginx
"${dc[@]}" ps
```

Use this same command prefix for host operations. With the intent set
to `start`, recreate the API and nginx and recheck readiness. Verify
operator enrollment, forgot-password, confirmation and host recovery by
opening the actual messages in the controlled inbox. In a separate fresh
fixture enroll a synthetic operator with an internal sink first, then switch
to the single-inbox transport to invite the controlled address as a learner.
One address cannot hold both roles. Test an email change from a synthetic
address to the controlled address in a separate fixture. Mail to the old
address will be blocked by design. Record delivery time and result only.
SMTP acceptance and a provider dashboard entry alone do not prove receipt.

For a loopback-only pilot on the same PC, open the exact hostname and port
using a browser-specific loopback mapping. No SSH tunnel is needed there.
Paste the direct link into a new tab in that browser, preserving its
fragment. An expired verification link can request another verification
while the original enrollment is still valid. Avoid issuing a second host
grant. Separate installations on the same hostname need independent browser
profiles because cookies can cross ports. Use the [optional renewal procedure](../ops/pilot_tls/README.md)
only after approving the DNS scope. The private HTTPS pilot can operate
with its existing certificate while renewal is disabled.

Stop the pilot on any delivery to the wrong address, unexpected outbound
traffic or account leakage. Pause issuance, redemption and learner access,
stop ingress, revoke grants and sessions with `host revoke-all`, then revoke
the test key. Remove disposable data after recording sanitized outcomes.
Before moving domains, verify the new sender, provision TLS and change the
origin together. Revoke old grants and reissue links on the new origin.
Keep the old domain under operator control until links can no longer be used.

## Upgrading an existing pilot

1. Stop incoming traffic, scheduled tasks and all API writers. Record the
   installed version and preserve a restorable checkpoint of the database,
   media, keys, installation record and configuration. Use the same mode,
   project and volumes with deployment intent `start`. Start one API instance.
2. The `20261213202634_UpgradeAccountKeysAndTags` migration checks book tags
   per owner, including databases that already applied `AddAccountModes`.
   If two names match after whitespace trimming and lowercasing, or a name
   becomes invalid, the migration stops and identifies the owner and tag IDs.
   Resolve the names on the prior compatible installation and retry. Preserve
   the original book links.
3. Online startup checks verified addresses, active invitation reservations
   and pending address changes before migration. Domains use punycode and
   the part before `@` must be ASCII. A collision or unsupported address
   stops the upgrade and identifies the affected holders without printing
   their addresses. On the prior compatible installation, verify a supported
   replacement, cancel and reissue affected invitations, or replace or let a
   pending address change expire. Use host operator recovery if needed.
   Keep distinct accounts separate and take a new checkpoint after repairs.
4. The email change is transactional and restartable. A pending normalization
   version of zero after schema migration means the next startup retries it.
   Never edit the version by hand. Verify sign-in, a pending link, password
   reset and a second restart. Staged restore also reconciles old keys, then
   revokes the restored grants. Reissue links after a restore.
5. To roll back across the schema change, restore the matching checkpoint
   offline. Do not start a previous image against the upgraded database.
   See the [deployment safeguards](#deployment-and-refresh-safeguards).

## Deployment and refresh safeguards

### Current staging

Pushes to `dev` run [Staging](../.github/workflows/staging.yml).
Test reading, vocabulary, reviews, progress, media and provider lookups on
the persistent `legacy-owner` account. [Production promotion](../.github/workflows/promote-prod.yml)
is manual and reuses the selected images. Production runs in `online` mode.

For changes to sign-in, session handling, permissions or account-specific
storage, also exercise the affected flow in a disposable `online` installation.
[CI](../.github/workflows/_ci-build.yml) checks online accounts over HTTPS
with an internal mail sink. The [conversion drill](../verification/online_cutover.py)
covers enrollment, study data, learner isolation and rollback. Real email
delivery requires a separate check.

The [host command](../ops/deploy_staging.py) accepts three CI image digests,
checks the dedicated database and reviewed configuration, and verifies the
HTTPS binding, internal readiness and anonymous library denial. The login
is reachable over public HTTPS. The operator can also use a private tunnel.
Check trusted public TLS and anonymous denial for library and media after
proxy changes. The host pins the installation, generation and test owner
so study data persists across releases. Backups stay local. Keep production
credentials and database dumps off staging. There is no automatic data sync.

The API has a separate outbound network for provider tests. Use test
credentials and sample text. Discord reports, Hardcover writes and scheduled
feeds stay disabled. Use disposable CI fixtures for online accounts and mail.

### Historical staging refresh

The following safeguards apply only to older refresh-enabled installations.
Deployment and refresh share an exclusive file lock on the
Compose project's `backup_data` volume. The first upgrade also acquires the
running older sidecar's private lock. The deploy checks the durable
`/backups/prod-refresh/cutover` marker even if the backup container has
stopped or been removed. The guard requires Bash and Python 3 on the host.
An active refresh, failed inspection or inaccessible volume stops deployment.
Wait for an active refresh to finish and retry the deployment.

If a cutover marker remains, keep staging offline. Preserve the entire
`prod-refresh` directory. Compare the recorded database OIDs, media snapshot
and installation record. Recover a matching set and verify it in isolation
before clearing the marker. Never remove the marker to bypass a failed check.

### Production deployment

Before recreating the API, deployment stages uploaded Compose files and `.env`
updates under `.deploy-staging` (with `BACKUP_ENV` preserved for the backup
sidecar) and promotes them only after database readiness, an unambiguous
dynamic `__EFMigrationsHistory` account schema result and a compatible target
image check pass. Pre-deploy dumps are written under `predeploy` (`0700`
directory, `0600` dump files). Check
database connectivity and migration history if the guard fails. Roll back
across schema boundaries only by restoring an offline checkpoint with
matching media, keys, configuration and images. The automatic database dump
alone is insufficient.

The hosted deploy also checks the ready database mode against the resolved
Compose environment. Use `start` with omitted or explicit `legacy-owner`
for a legacy upgrade. After explicit offline conversion, set the host and
environment `DOTENV` to `online` before resuming automated deploys. Remove
legacy passwords, tokens and loopback settings. Set the exact lowercase HTTPS
DNS origin on port 443 without a trailing slash and supply complete STARTTLS
mail settings. Match the smoke URL and check certificate coverage for both
the canonical and alternate www names. The guard renders a fixed 308 redirect
in the staged nginx file. For a manual switch, pipe the proposed
`docker compose … --profile backup config --format json` directly into
`python3 ops/validate_deploy.py online production <staged-nginx-file>` from
the deployment directory. Use a fresh template, keep the resolved configuration
private, and check both hostnames before allowing ingress.

On legacy hosts with a custom web root, include the old working directory's
`wwwroot/epub_assets/<owner>/news/` in backups until those photos have been
moved to the configured root or deleted.


## Host commands and cutover

For a native installation use the published API directory with the same
database, key path and configuration as the service. In Compose, use
`docker compose -p linguaread-pilot -f docker-compose.yml run --rm --no-deps api host status`
with the same project and all overlays used at startup. The database must be
running. The image entrypoint already supplies `dotnet LinguaReadApi.dll`.
Pass host paths through a dedicated, private mount for backup files.
Replace each bracketed argument below. Run commands only on the correct host.

```text
dotnet LinguaReadApi.dll host status
dotnet LinguaReadApi.dll host backup <installation-id> <new-absolute-path>
dotnet LinguaReadApi.dll host convert <installation-id> <owner-id> <shared-local|online> <checkpoint-reference>
dotnet LinguaReadApi.dll host set-profile-password <installation-id> <profile-id>
dotnet LinguaReadApi.dll host retire-profile <installation-id> <profile-id>
dotnet LinguaReadApi.dll host reinstate-profile <installation-id> <profile-id>
dotnet LinguaReadApi.dll host presets-list <installation-id>
dotnet LinguaReadApi.dll host presets-add <installation-id> <language-json-path>
dotnet LinguaReadApi.dll host bootstrap <installation-id>
dotnet LinguaReadApi.dll host recover-operator <installation-id> <operator-id>
dotnet LinguaReadApi.dll host revoke-all <installation-id>
dotnet LinguaReadApi.dll host restore <installation-id> <trusted-archive> REPLACE
dotnet LinguaReadApi.dll host recover-installation <installation-id> <mode> <empty-database-name> <absolute-archive-path> RESTORE
```

Profile password changes read from the terminal. A blank password opens the
profile to everyone on the machine. Only the host can add a password to an open
profile. Retirement preserves the data. Recovery of an online operator disables
the previous credentials and requires a fresh proof by email.

1. Before upgrading, take a complete offline checkpoint. Preserve database,
   media, keys, environment and exact release together. Start this build in
   legacy mode with the existing volumes and `start`. Record the identifiers
   reported by `host status`. If legacy tags collide after trimming spaces
   and lowercasing, resolve the names on the original installation before
   retrying. The preflight stops before writing the host record or migrating.
2. While still in legacy mode, open Settings and check the data section on
   **each** browser. Sync work and verify the saved changes. Postpone conversion
   for conflicts or missing devices. Close all tabs and installed app windows.
   Check unconfirmed listening positions as well as downloaded lessons.
   An older browser can hold the only copy of a streaming position. Reopen
   the matching book or lesson as its original owner, confirm the track and
   position, save online and run the browser check again.
   Late browsers containing ambiguous unsynced work are blocked. Preserve their
   storage for host-assisted recovery with the original legacy installation.
   The browser verifies a separate IndexedDB copy in
   `lingua-read-legacy-recovery` / `snapshots` and keeps the originals. Never
   clear site data to dismiss this warning. There is no automated transfer
   to new profiles. An old disconnected app may still show downloaded data
   until it reconnects. Close it before allowing another reader to use the device.
3. Stop ingress, API processes and writers. Keep PostgreSQL available.
   Take another matching checkpoint and rehearse a restore in isolation.
   The conversion command records a checkpoint reference supplied by the
   operator. It cannot verify media backups or every browser.
4. Configure the target mode, public origin and exposure and remove legacy
   authentication settings. Run `host convert`. For local conversion supply
   the profile name and explicitly retain protection or choose OPEN. Online
   conversion preserves the owner ID for verified operator enrollment. Resume an
   interrupted conversion with the same target and checkpoint reference.
5. Start with restricted access, verify readiness, identity, existing library,
   media, settings and review history. Test a second account before reopening.
   For rollback, stop writers and restore the complete matching pre-conversion
   checkpoint and release together. A rollback loses later edits. Changing
   the mode variable alone cannot reverse conversion.

Host backup creates a PostgreSQL archive only. Both `host restore` and
legacy in-app restore replace database contents after checking a staged copy.
`host restore` requires exclusive access to the live database (stop the API
and other database connections before running it) and purges pending claims,
enrollments and grants before running the online email-normalization upgrade
preflight. While an online email-normalization upgrade is pending, `host status`
reports it and mutating `host` commands other than `restore` refuse to run
(read-only `host backup` remains permitted).
Online email-change requests return uniform `204` responses without sending mail
when the target address is unavailable, and operator enrollment/invite reissue
can preempt an unverified pending email-change grant. Use only a trusted
archive from the same installation and mode. The PostgreSQL
role needs permission to create a temporary database. Ensure space for both
databases and a second dump. Restore matching keys (including `installation.json`
in `api_dp_keys`) and media separately. Restore revokes credentials and pauses
online accounts. Verify the operator and reissue pending links before allowing
learners back in. Keep archives outside web roots.

For a lost volume with a marked archive, use the [offline recovery procedure](BACKUP_AND_UPGRADE.md)
on an empty destination. Recover the original Data Protection keys separately
to decrypt existing provider credentials. Never copy a host record from a
different installation or point a new initialization at a restored database.
Rotate the legacy JWT key when rolling back or recovering a legacy installation.

## Verification and release limits

- Run `dotnet test Lingua_Read.sln -c Release` with
  `LINGUA_STUDY_TEST_POSTGRES` pointed at the isolated CI studycheck database.
  Review the [route inventory](../server/LinguaReadApi.Tests/AccountRoutes.txt)
  whenever endpoint metadata or access changes.
- In `client/lingua-read-client` run `npm run typecheck`, `npm run lint`,
  `npm run test -- --run` and `npm run build`. With Docker running, run
  `npm run test:app` for legacy, then repeat with
  `LINGUA_VERIFY_MODE=shared-local` and `LINGUA_VERIFY_MODE=online` separately.
  Each run provisions synthetic data. From the repository root, run
  `python verification/cutover.py` with the baseline commit available locally.
- The pilot assumes one API process. Two imports can run at once, one per
  account. The starting limits are 8 MiB TXT, 32 MiB EPUB, 96 MiB expanded
  EPUB, 16 MiB per entry, 4,096 entries, and 2 MiB or 2,000 rows per client
  CSV. Import admission checks current storage before a request. Thresholds
  are 100 million text characters or 512 MiB of EPUB media per account,
  500,000 words for vocabulary imports and 10 GiB for the database. An import
  can exceed a threshold. Monitor actual disk usage and configure host quotas.
  For a 507 upload response free space on the affected database or media
  filesystem before retrying. If the commit outcome cannot be confirmed,
  inspect the library first. See the [capped storage drill](../verification/README.md#concurrent-study-and-storage).
- Before release, complete the [verification matrix](MULTI_USER_IMPLEMENTATION_PLAN.md#phase-4--verify-and-roll-out).
  In particular, test real HTTPS and email, concurrent recovery, Docker network
  isolation, service-worker upgrades, interrupted cutovers, next-day review,
  and rollback on a full copy. Measure capacity on the intended host.
