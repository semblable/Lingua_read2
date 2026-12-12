# Multi-user pilot

This build is for isolated evaluation. Existing single-owner databases keep
their owner. The [rollout plan](MULTI_USER_IMPLEMENTATION_PLAN.md) defines the
release checks still required. Use a disposable project and a separate browser
profile for testing. Keep production invitations closed.

## Continue development

The 12 December 2026 pilot passed 2,490 backend tests with PostgreSQL and
2,624 client tests. A local Chromium run against the built client and native
API covered two profiles, TXT, illustrated EPUB, CSV, sentences, reviews,
settings and stale tabs. A synthetic legacy conversion preserved the owner ID.
A separate backup and staged restore preserved both local profiles after
restart. Online enrollment and concurrent redemption tests used simulated mail.

1. Check the [Staging workflow](https://github.com/semblable/Lingua_read2/actions/workflows/staging.yml)
   for the latest commit on `dev`. The initial staging deploy failure (caused by
   the reverted April migration row `20260428103043_AddLibraryUnknownIndicatorSetting`),
   nightly `backup/refresh-from-prod.sh` marker reconciliation, and the first
   security/bug hardening pass across auth boundaries, imports, tags, sessions,
   and nginx headers have been applied. Verify the PostgreSQL test run and both
   Docker smoke runs (`legacy` and `shared-local`) in Staging CI. Start with the
   [smoke instructions](../client/lingua-read-client/app-smoke/README.md) to
   reproduce any failure.
2. Exercise an upgrade from a legacy browser with pending work. Verify the
   old worker and private caches retire, the work survives, and no new profile
   receives it. Test interrupted conversion and full rollback with matching
   database, media and keys in isolation. Verify Drive disaster recovery when
   `api_dp_keys` (`installation.json`) is absent or recovered separately.
3. Repeat the two-reader flow on a restricted HTTPS site with real email,
   including recovery and next-day review. Before broad rollout, evaluate
   decoupling PBKDF2 password hashing from the global `AccountLock` transaction
   and resolving legacy tag case/whitespace collisions in `AddAccountModes` if
   observed on target databases. Record the results against the
   [release gates](MULTI_USER_IMPLEMENTATION_PLAN.md#release-gates-by-mode)
   before changing defaults or opening invitations.

## Choose a mode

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

Use a live connection in the two new modes. Choose a language in settings,
import a TXT or illustrated EPUB in the library, then open a word in the reader
to save a definition and study the card. In Terms, select the language before
importing a simple CSV. Preview the changes, including card counts. Status 0
rows are skipped. Missing levels on new terms default to Known. Updates to
existing definitions or levels require separate opt-ins. Retry an uncertain
commit from the same preview. Refresh the list before starting a new import.

Use **Lock and sign out** before changing readers. If sign-out cannot be
confirmed, reconnect and retry it. Open local sessions expire after 12 hours.
Protected local sessions also lock after 30 minutes idle. Online sessions last
up to seven days with a 24-hour idle limit. Other tabs must reload after a
switch. Audio, external integrations, background sync, downloads, offline
study and in-app installation management are outside the pilot.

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
`LINGUAREAD_DEPLOYMENT_INTENT=start` and recreate the API with the same project
and volumes. Keep the data-protection keys volume, including its private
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
Compose uses STARTTLS. Use the base and production Compose files together
with your certificates and an isolated project. Restrict ingress while
testing. Switch the deployment intent to `start` after initialization.

Run the host `status` and `bootstrap` commands. Open the private one-time
link in a trusted browser within 30 minutes, enter the operator address and
complete email verification. Keep links out of logs, tickets and shared shell
history. Sign in, then use account settings to control invitation issuance,
redemption and learner access separately. Start with one test address.
Reissue failed invitations. Verify reset delivery, suspension and sign-out.
A recovery mail request can require a retry after a service restart. To
pause the pilot, disable all three controls. Use host recovery if the operator
loses access to the verified mailbox.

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
```

Profile password changes read from the terminal. A blank password opens the
profile to everyone on the machine. Only the host can add a password to an open
profile. Retirement preserves the data. Recovery of an online operator disables
the previous credentials and requires a fresh proof by email.

1. Before upgrading, take a complete offline checkpoint. Preserve database,
   media, keys, environment and exact release together. Start this build in
   legacy mode with the existing volumes and `start`. Record the identifiers
   reported by `host status`.
2. While still in legacy mode, open Settings and check the data section on
   **each** browser. Sync work and verify the saved changes. Postpone conversion
   for conflicts or missing devices. Close all tabs and installed app windows.
   Late browsers containing ambiguous unsynced work are blocked. Preserve their
   storage for host-assisted recovery with the original legacy installation.
   There is no automated transfer of these records to new profiles.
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
Use only a trusted archive from the same installation and mode. The PostgreSQL
role needs permission to create a temporary database. Ensure space for both
databases and a second dump. Restore matching keys (including `installation.json`
in `api_dp_keys`) and media separately. Restore revokes credentials and pauses
online accounts. Verify the operator and reissue pending links before allowing
learners back in. Keep archives outside web roots.

## Verification and release limits

- Run `dotnet test Lingua_Read.sln -c Release` with
  `LINGUA_STUDY_TEST_POSTGRES` pointed at the isolated CI studycheck database.
  Review the [route inventory](../server/LinguaReadApi.Tests/AccountRoutes.txt)
  whenever endpoint metadata or access changes.
- In `client/lingua-read-client` run `npm run typecheck`, `npm run lint`,
  `npm run test -- --run` and `npm run build`. With Docker running, run
  `npm run test:app` for legacy, then repeat with
  `LINGUA_VERIFY_MODE=shared-local`. Each run provisions synthetic data.
- The pilot assumes one API process. Two imports can run at once, one per
  account. The starting limits are 8 MiB TXT, 32 MiB EPUB, 96 MiB expanded
  EPUB, 16 MiB per entry, 4,096 entries, and 2 MiB or 2,000 rows per client
  CSV. Import admission checks current storage before a request. Thresholds
  are 100 million text characters or 512 MiB of EPUB media per account,
  500,000 words for vocabulary imports and 10 GiB for the database. An import
  can exceed a threshold. Monitor actual disk usage and configure host quotas.
- Before release, complete the [verification matrix](MULTI_USER_IMPLEMENTATION_PLAN.md#phase-4--verify-and-roll-out).
  In particular, test real HTTPS and email, concurrent recovery, Docker network
  isolation, service-worker upgrades, interrupted cutovers, next-day review,
  and rollback on a full copy. Measure capacity on the intended host.
