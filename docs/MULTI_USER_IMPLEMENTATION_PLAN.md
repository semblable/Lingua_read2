# Multi-user implementation plan

## First milestone

**30 December 2026 — Phase 5 owner migration complete.** The owner verified
sign-in after restart and the offline recovery checks passed. Registration,
invitations and learner access remain closed. See the
[deployment evidence](DEPLOYMENT_EVIDENCE.md#phase-5-owner-migration)
and the [gates for any wider rollout](#release-gates-by-mode).

The milestones below describe the original rollout sequence. The
[owner upgrade procedure](BACKUP_AND_UPGRADE.md#owner-upgrade-and-invite-only-cutover)
applies to installations that still need conversion. For current capabilities
see the [pilot guide](MULTI_USER_PILOT.md#choose-a-mode).

Give each person a private library, vocabulary, saved sentences, review schedule,
settings, and progress on the existing React, .NET, and PostgreSQL stack. The
first complete workflow in **both** modes is to choose a preset, import TXT,
illustrated EPUB and Terms CSV, save a manual definition and sentence, grade a
card, sign out, then resume. A live connection to the app is required. After
installation a local learner can do all of this without internet access.

### Delivery order

| Increment | Deliverable | Evidence required to proceed |
| --- | --- | --- |
| 1. Compatibility | Phase 0 inventory, mode detection, additive migrations, host recovery and a legacy client that can prepare for upgrade | Existing installations restart unchanged. A restored checkpoint works. An ambiguous database stops before migration. |
| 2. Local study | Phase 1 profiles and sessions, Phase 2 study features, Phase 3 browser isolation | Two local profiles pass the complete workflow and isolation tests in Phase 4. Only then change the fresh local quickstart default. |
| 3. Invited study | Phase 1 online enrollment and recovery, online variants of the same ownership and browser tests | Trusted HTTPS, actual mail delivery, independent learners, operator restrictions and the rollback drill all pass before opening production invitations. |

**First pull request.** Capture the mapped route list and the legacy boot,
login and offline tests before changing behavior. Add a read-only startup
classifier with fixtures for every row of the [startup decision table](#resolve-the-installation-before-writing-to-it).
Prove a rejected start leaves migration history and user rows untouched.
Follow with the installation marker and recovery tooling, then implement
profile selection through one protected settings read before widening access.

Build and test each increment privately. Local release does not depend on mail.
Public signup, shared libraries and third-party migration remain outside this
rollout. Keep legacy functionality available on legacy installations. Explain
the changes to sign-in, scheduled integrations and recovery before conversion.

## Account modes and network access

Configure the authentication mode independently from where the app listens.

| Installation | Account behavior | Access |
| --- | --- | --- |
| Shared local profiles | Start with an empty profile picker. Anyone using the computer can create a named profile with an optional password. Open profiles are selectable by anyone on that computer. Password-protected profiles require their own password. | Loopback only. Local profiles need neither email nor an installation-wide password. |
| Online, invite-only | The operator creates their own account explicitly. Learners create their accounts through invitations, sign in with email and password, and can reset the password through their verified address. | HTTPS for access from another device, including a private LAN. |
| Legacy single owner | Compatibility for existing installations while the owner adopts one of the new modes. | Keep the installation's existing local or password access during migration. |

### Resolve the installation before writing to it

Map `LINGUAREAD_ACCOUNT_MODE` to `Auth:AccountMode`. Track deployment intent
(fresh initialization, ordinary start, upgrade, explicit conversion) separately
from network exposure (loopback or network). The installer supplies the intent
and checks the effective listener and published ports. The API cannot infer
Docker host bindings from its container socket.

| Database observed **before** EF migration | Decision |
| --- | --- |
| Empty, confirmed new installation | The local installer defaults to `shared-local`. A network installer requires explicit `online`. Create one installation ID. Never default an upgrade or ordinary restart to fresh. |
| Known legacy migration history, exactly the seeded owner, no marker | Adopt as `legacy-owner` after confirming the target database. Preserve existing password or local authentication. A new mode request requires a separate conversion. |
| Marked installation | Match the installation ID and mode. An omitted mode reuses the saved choice. A conflicting value stops startup. A pending transition permits only its recovery or completion. |
| Missing expected volume, unknown history, unexpected users, incompatible flags or mode, ambiguous partial schema | Stop before writes. Report the mismatch to the host. Never seed a replacement owner or offer bootstrap as recovery. |

Keep a host record of the expected installation ID and target database outside
the database volume. First-run tooling writes initialization intent once and
records completion there, so repeating the same command with the same environment
cannot silently create another installation after volume loss. Serialize startup
and conversion with a PostgreSQL lock. Under the lock, re-read identity and
history, record the transition durably, apply migrations, seed shared defaults,
verify invariants and mark ready. Resume interrupted steps against the recorded
target only. Block normal traffic and workers until ready. A pending online
enrollment may serve its restricted setup UI once the schema is ready.

Run this check **before** [startup migration and seeding](../server/LinguaReadApi/Program.cs#L472)
and resolve the mode before selecting the authentication scheme, signing key
requirements and listener. Do not rely on the `Testing` startup path, which skips
migration. Test two simultaneous starts and interruption before and after each
durable step. Support legacy → shared-local and legacy → online conversions in
the pilot. Moving accounts between new modes requires a later migration or the
[personal archive](#personal-backups-and-installation-recovery).

### Deployment wiring

- Keep `LINGUAREAD_LOCAL_MODE`, initial password, setup and recovery tokens,
  and the admin ID allowlist for legacy only. Reject enabled legacy options in
  new modes. Treat false and empty defaults as unset. Decouple trusted proxy
  configuration from the current `Auth__LocalProxy` mapping to the old flag.
- Update the [quickstart](../README.md#L93), [environment template](../.env.example),
  [base Compose](../docker-compose.yml), [production override](../docker-compose.prod.yml)
  and [deployment workflow](../.github/workflows/_deploy.yml) together. Reject
  shared-local in the network overlay, including when a copied environment
  selects it. Test all mode pairs with stale sessions and configuration-only
  changes. Preserve existing network password deployments. Exercise fresh and
  existing volumes, repeated startup and the wrong-volume case.

For a local Docker install use `docker compose -f docker-compose.yml` with
a loopback TLS overlay if needed. Avoid the auto-loaded [development override](../docker-compose.override.yml).
Verify that only nginx publishes a port, bound to loopback. Use Docker Engine 28
or later for [localhost port isolation fixes](https://docs.docker.com/engine/network/port-publishing/).
For native installs decouple [loopback binding](../server/LinguaReadApi/Authorization/LocalMode.cs#L15)
from password-free authentication. Verify picker creation, selection and session
reload at the documented `localhost` URL in supported browsers, using local
HTTPS where required for [secure cookies](https://developer.mozilla.org/en-US/docs/Web/HTTP/Reference/Headers/Set-Cookie#secure).
Verify from another device that the picker, API and media are unreachable.

Make profile names and lock indicators visible in the picker on the same
computer. Keep the selected profile visible during study. Use separate browser
profiles or OS sessions for simultaneous use. A local profile password controls
access through the app. A machine administrator can manage its database and files.

## Starting point (historical, before account modes)

| Area | What the repository already provides | What needs work |
| --- | --- | --- |
| Identity | `User` inherits `IdentityUser<Guid>`. JWT validation resolves the subject and checks its persisted security stamp. | The local auth handler, first setup, readiness probe, and admin default still assume a seeded owner. Provision explicit profiles and accounts, and resolve each session's actual identity. [Authentication](../server/LinguaReadApi/Controllers/AuthController.cs) · [Readiness](../server/LinguaReadApi/Controllers/HealthController.cs#L32) · [JWT validation](../server/LinguaReadApi/Program.cs#L344) |
| Study data | Books, texts, words, activity, review data, settings, and provider credentials have owner IDs. Some child objects inherit ownership through a parent. | Verify ownership on every authorized path, including relationships, searches, bulk edits, resets, exports, and jobs. Resolve shared metadata semantics. [Data model](../server/LinguaReadApi/Data/AppDbContext.cs) |
| Media and administration | Protected media checks the caller and the owner or owning book. A separate policy gates instance-wide operations. | Verify media across nginx, HTTP range requests, and browser caches. Surface server-provided capabilities in the UI for administrative operations. [Media gate](../server/LinguaReadApi/Program.cs#L814) · [Admin policy](../server/LinguaReadApi/Authorization/AdminOnlyPolicy.cs) |
| Browser | Account-switch cleanup and owner-keyed audio downloads already exist. The production smoke harness uses the real API, nginx, and PostgreSQL. | Workbox caches, the general mutation queue, and cached settings have shared browser storage. Verify the account boundary in the same browser and across open tabs. [Cache routes](../client/lingua-read-client/vite.config.ts#L100) · [Settings cache](../client/lingua-read-client/src/contexts/SettingsProvider.tsx#L17) · [Production smoke](../client/lingua-read-client/app-smoke/README.md) |

The implementation baseline reviewed here is `1f2c416d`, with
[20261212095315_AddSrsCardRemoval](../server/LinguaReadApi/Data/Migrations/20261212095315_AddSrsCardRemoval.cs).
Record the exact commit, migration history and image digests again for release.
Earlier single-owner test results do not establish isolation.

## Phase 0 — Establish the authorization boundary

### Pilot permission matrix

“Self” means the current authenticated subject, including when the subject is
the online operator. The host administrator controls the machine and recovery
tools. That authority is separate from application permissions.

| Operation | Signed out | Local profile | Online learner | Online operator |
| --- | --- | --- | --- | --- |
| Shell, minimal health, mode and session discovery | Yes | Yes | Yes | Yes |
| List, create or select local profiles | Loopback shared-local only | Switch via picker | No | No |
| Online sign-in, invitation, verification and reset forms | Online only, require the relevant proof | No | Online forms | Online forms |
| Presets, study workflow, simple vocabulary export, study preferences | No | Self, read presets | Self, read presets | Self, read presets |
| Rename local profile, manage own existing password | No | Self | Password only | Password only |
| Verified email change | No | No | Self | Self |
| Invite, cancel, suspend or reinstate learners | No | No | No | Yes, account metadata only |
| Manage shared language and parser configuration | No | Host command only | No | Yes, restrict destructive changes while referenced |
| Read or modify a peer's study data, impersonate a peer | No | No | No | No |
| Whole-instance web backup/restore, content reset, unapproved features | No | No | No | No |

- Map each HTTP method and route to a mode, actor, resource owner rule,
  capability and test. Include anonymous routes, query-selected variants,
  secondary tokens, minimal APIs, file mounts, proxy paths and workers.
  Enforce the matrix in server policies. Reject unclassified operations in
  both new modes, including those with only `[Authorize]`. Compare the live
  endpoint list to the inventory in CI and test static and proxy routes
  separately. Return capabilities for UI navigation.
- Disable legacy setup, owner recovery, MPV mint/revoke and MPV access in new
  modes. [MPV minting](../server/LinguaReadApi/Controllers/AuthController.cs#L308)
  still selects the default user. In both new modes reject bearer
  authentication throughout the API, including when a cookie is present.
  Keep provider actions, audio, News, external sync, portable decks, schedule
  repair and bulk deck edits off until reviewed.
  Include [per-language reset](../server/LinguaReadApi/Controllers/LanguagesController.cs#L214)
  separately from privileged preset editing. Keep [relink and recompute](../server/LinguaReadApi/Controllers/TextsController.cs#L671)
  host-only. A controller name alone cannot determine a route's privilege.
- Keep production invitations and redemption closed initially. Give the
  operator separate controls over issuance, redemption and learner access.
  Pausing access blocks sign-in, existing learner sessions, grant use and
  learner jobs. Revoke sessions and pending grants on suspension. Reinstate
  with fresh sign-in and reissue where needed. Retain host recovery if the
  operator cannot sign in. Audit changes by actor, target, time and result,
  excluding study content, credentials and grant values.

### Persistence and concurrency

Keep [`Users` and `AppDbContext`](../server/LinguaReadApi/Data/AppDbContext.cs#L11).
The model inherits Identity user fields, but the context derives from
`DbContext` and uniquely indexes [raw email](../server/LinguaReadApi/Data/AppDbContext.cs#L187).
Do not assume Identity role tables, normalized uniqueness or automatic email
verification. Reuse the password hasher. Add the following invariants through
reviewed EF migrations.

| Proposed records | Enforced invariant |
| --- | --- |
| Installation | One ID, mode, transition state and revocation generation per installation. |
| Account access | One row per user with eligible mode, active/disabled state and explicit role. Only one online operator in the pilot. Only local profiles have a normalized profile name, unique including retired names. Local email fields are null. |
| Email claims | One primary key per normalized address across pending enrollments, pending changes and active users. Each claim has one holder and purpose. Active online login uses the verified claim. |
| Enrollment and grant | One target, purpose, digest, generation, expiry and consumption/revocation state per grant. Pending users have no study access. |
| Browser session | Unique session ID tied to user, installation generation, security stamp, creation, last activity, absolute expiry and revocation. |

Use one normalization function per identifier for input, lookup and backfill.
Report collisions, missing owners and inconsistent relationships before adding
constraints. Never merge accounts automatically. Claim, transfer or release an
address in the same transaction as the state change, including reclaiming
expired reservations. Serialize competing claims and single-use redemption
with database constraints and conditional writes. Use the existing EF retry
strategy around the whole transaction. Keep mail and file side effects outside
retriable delegates. Test races and process restarts with PostgreSQL.

## Phase 1 — Bootstrap, profiles, and online recovery

### Preserve existing installations and start fresh installs with zero users

- Seed schema, presets, and other shared defaults on fresh installs. Remove
  automatic owner creation and the owner-ID readiness dependency in both new
  modes. Health checks must succeed once the service can serve first-run requests,
  even with zero profiles. Verify that nginx starts and the first-run UI opens.
  [Current seeding](../server/LinguaReadApi/Data/DbInitializer.cs#L100)
  · [Readiness and Compose](../docker-compose.yml#L104)
- Require a host-authorized conversion tied to the existing owner ID and
  checkpoint. Preserve that ID, password hash if present, settings, media and
  study data. For local conversion confirm the name and lock choice, retaining
  password protection by default. For online conversion bind the operator
  enrollment to that row. Clear the synthetic email and legacy confirmation,
  verify a real address and require a password. Never create a second owner.
  Rotate the installation generation and invalidate old credentials at cutover.
  When enrollment expires the host can reissue it against the same target.
- For a fresh online install the host issues a short-lived, single-use bootstrap
  grant. Redeeming it reserves the operator slot and starts mailbox verification.
  Only completed enrollment grants operator access. Concurrent attempts must
  yield exactly one operator. Close bootstrap permanently after activation,
  including when the operator is locked out. Use host recovery for that case.
- Implement host commands for conversion, recovery, local profile management
  and shared configuration without exposing them over HTTP. Target immutable
  IDs, show the selected installation and account, and read secrets privately.
  Local profile creation and migration confer study access only. Test a
  migrated owner against the [old admin policy](../server/LinguaReadApi/Authorization/AdminOnlyPolicy.cs).
- Create settings in the same transaction as the account. Backfill missing
  settings on upgrade. The current [settings GET](../server/LinguaReadApi/Controllers/UserSettingsController.cs#L46)
  creates defaults with automatic translation enabled. Make reads side-effect
  free in new modes and use a single defaults factory for manual study.

### Shared local profile picker

1. Apply the loopback, trusted proxy, Host, origin, and mutation-header checks
   to picker endpoints and the rest of the app in shared local mode. Expose a
   list of profile IDs, display names, and lock indicators only. Permit creating
   a profile with a unique name and optional password. Allocate its own user ID
   and defaults. Show **Create profile** on the first visit.
   [Current local boundary](../server/LinguaReadApi/Authorization/LocalMode.cs)
2. Issue a session for the profile explicitly selected on that computer. Verify
   the password server-side when set. Without a verified session return to the
   picker, even if there is only one profile. A valid session may survive a page
   reload. Support switching, locking, and signing out to the picker. The
   selected profile can rename itself. The host can retire or reinstate a
   profile, preserving its data. Retiring it removes it from the picker and
   revokes its sessions. Changing or removing an existing password requires the
   current password or host recovery. Adding a password later to an open profile
   is a host operation because an open profile has no ownership proof.
   Permanent profile deletion is outside the pilot.
3. Use the actual profile ID in auth status, navigation, settings, and offline
   identity checks. Replace the legacy local auth handler's automatic owner
   principal, logout bypass, and remembered-account fallback in shared local
   mode. Listing and creating profiles are available without a selected profile.
   Private APIs and media require a selected, verified profile session.
   [Current local identity handler](../server/LinguaReadApi/Authorization/LocalOwnerAuthenticationHandler.cs)
   · [Client auth store](../client/lingua-read-client/src/utils/store.ts)

### Session rules in both new modes

- Use a separate host-only, `HttpOnly`, `Secure`, `SameSite=Lax`, path `/`
  cookie for new modes. Reuse JWT validation with a fresh session ID and
  installation generation. Generate and persist signing material on the host.
  Use distinct validation settings per mode. Reject legacy cookies, tokens
  without the new claims and previous generations.
  Check the live session, user, eligibility, stamp, role and expiry on every
  protected request, including files. Derive permissions from current records.
  Never return a bearer credential to browser JavaScript.
- Switching, locking and ordinary logout conditionally revoke only the
  initiating session. A switch issues a new ID after verifying the destination.
  A concurrent loser must not set or clear a cookie. Password changes, recovery,
  email changes, privilege changes and disabling an account revoke all its
  sessions and rotate its stamp. Commit revocation with the change. Serialize
  login against these updates, rechecking credentials and eligibility before
  issuance. A grant submission must never clear another account's cookie.
  Require the current password for online password or email changes outside
  recovery.
- Use a browser-session cookie and a server-enforced twelve-hour session cap in
  shared-local mode. Password-protected profiles also lock after thirty minutes
  of inactivity. New online sessions persist across browser restarts and expire
  90 days from sign-in. Existing seven-day sessions retain their 24-hour idle
  limit. Only user actions extend an idle timer. Background polling, status
  checks and media traffic do not. Test logout and concurrent switches in the same browser and
  in two independent browser profiles signed into the same account.
  [Current sign-out behavior](../server/LinguaReadApi/Controllers/AuthController.cs#L155)
- Hide protected reader content when its session locks. Recheck on tab focus
  or wake before enabling interaction, including when there was no request
  during the idle period. After unlocking the same profile, resume from its
  last acknowledged reading position. Switching profiles clears the old
  reader and its private drafts. Give the user a clear outcome for any edits
  that did not save. [Existing reader reauthentication](../client/lingua-read-client/src/utils/store.ts#L100)
- Compare the browser origin to the configured scheme, host **and port**.
  Require the exact `X-Requested-With: XMLHttpRequest` header for mutations,
  including anonymous login, profile and grant submissions. Apply these checks
  without relying on a cookie being present. Same-origin browser use only.
  Limit failed sign-ins and unlocks per target and per source. Limit profile
  creation, invitation, resend and recovery separately. Use a common password
  validator for creation, change and recovery. Preserve the existing minimum
  of 12 characters as a floor. Test generic online login failures for unknown,
  disabled and unverified users. Keep lockout counters per account.
  Verify throttling at the API and nginx using trusted forwarding information.
  See [OWASP session management](https://cheatsheetseries.owasp.org/cheatsheets/Session_Management_Cheat_Sheet.html).

### Browser and API contract

| Request | Proposed behavior in new modes |
| --- | --- |
| `GET /api/auth/status` | Always fetch from the network. A versioned client gets mode, setup state and authenticated flag. Only a valid session adds the actual subject, display name, capabilities, idle/absolute deadlines and a public session context that changes on every sign-in. Never expose a profile list online. |
| Profile picker, sign-in or enrollment | Available only in the matching mode. When a session exists, changing its identity requires an explicit switch with its current context. A grant form uses its own proof and never silently switches accounts. |
| Private reads, writes, downloads and session changes | Send the captured context in `X-LinguaRead-Context`. Compare it with the authenticated session before dispatch. It is a stale-tab check, conveys no authority and cannot select a user. See Phase 3 for media. |
| Failure | `401` for no valid session, `403` for forbidden capabilities, `404` for missing or foreign private records, `409` with a distinct error code for stale context or obsolete client, `429` for throttling. A network failure or unreadable status shows retry. |

Require an explicit protocol version for new-mode status and authentication
calls so a previous build cannot interpret the response as legacy setup or
resume another profile. Return no private data on incompatibility. Replace
the anonymous status response with a typed DTO. Update the [handwritten auth
client](../client/lingua-read-client/src/utils/api/auth.ts#L12), which uses
bare fetch, as well as the shared API helpers. Regenerate [client types](../client/lingua-read-client/scripts/generate-api-types.mjs)
with `npm run api:types` and test the actual JSON responses. Retain the old
status contract for legacy clients on legacy installations.

### Online invitations and email password recovery

1. **Start enrollment.** Reserve the normalized address for 72 hours on
   invitation or operator enrollment. Require the invitation or host bootstrap
   proof to start independent mailbox verification. Send a one-hour, single-use
   verification link capped at the enrollment deadline. Bind it to that pending
   enrollment, address and generation. On explicit confirmation with a valid
   password, atomically consume the final proof, close the enrollment and its
   remaining grants, activate the account and transfer the address claim.
   Do not accept a password chosen by an unverified initiator. Require a
   separate sign-in.
2. **Handle changes and delivery.** The operator may cancel or reissue a learner
   invitation. The host can reissue pending operator access. Expiry or
   cancellation releases the pending address. Reissue invalidates earlier
   proofs and restarts 72 hours. Resending verification preserves the original
   deadline and invalidates the previous link. A delivery failure leaves a
   recoverable pending enrollment. For an address change, keep the old verified
   address active until the new one is verified. Commit the transfer, session
   and grant revocation together, and notify the old address.
3. **Reset a password.** Add **Forgot password?** Return the same acknowledgement
   and comparable response timing for unknown, disabled and eligible addresses.
   Rate-limit by address and source without changing login lockout. Send a
   thirty-minute reset link to the verified address of an eligible online
   account. Keep raw tokens out of logs, referrers, and caches. Opening a link
   shows the form. On explicit submission, atomically consume the grant, change
   the password, rotate the security stamp, and invalidate outstanding reset
   grants. Recheck account eligibility and email binding in that transaction.
   Send a confirmation email. A signed-out user or browser signed in as the
   affected account returns to sign-in. Preserve an unrelated signed-in
   account in the browser and offer an explicit switch. Document a host
   recovery path if the operator loses access to their mailbox. Require fresh
   verification of the replacement address before online operator login.
   [OWASP password recovery guidance](https://cheatsheetseries.owasp.org/cheatsheets/Forgot_Password_Cheat_Sheet.html)
   · [Current client auth routing](../client/lingua-read-client/src/App.tsx#L218)
   · [Current sign-in redirect](../client/lingua-read-client/src/utils/api/client.ts#L24)
4. **Protect every link.** Generate random purpose-specific tokens and persist
   only digests, bindings and deadlines. Use a configured canonical HTTPS URL.
   Route these forms before login and authenticated-app redirects. Keep tokens
   out of access logs, redirect parameters, referrers, analytics and caches.
   For example, read a URL fragment into memory and remove it from history
   before initializing routing. Opening a link, including in a mail preview,
   never consumes a grant. Show the intended account only after validation.
   Require explicit submission. Expired and superseded links offer resend or
   reissue. After a delivery failure generate a fresh proof for retry.
5. **Verify delivery.** Use a mail sink in CI and a controlled inbox before
   online launch. Test wrong-purpose, expired, used and concurrent submissions,
   address-change and suspension races, resend after failure and delayed
   delivery after cancellation. Verify trusted TLS at the canonical URL without
   skipping certificate checks.

For the local release, verify zero-user readiness, open and protected profiles
and session revocation. For online release, additionally verify independent
operator and learner enrollment and recovery.

## Phase 2 — Enforce ownership across supported features

### Data and endpoint inventory

Resolve the actor from the verified principal. Apply the owner filter before
projection, aggregation, pagination, conditional responses and mutations.
Validate every related ID in the same transaction. Reject a mixed-owner batch
as a unit. Test ordinary EF queries, raw SQL, bulk updates and cascades.
The [model](../server/LinguaReadApi/Data/AppDbContext.cs#L79) has many separate
foreign keys. Two valid IDs alone do not prove that the relationship is valid.

| Area | Invariant to implement and test |
| --- | --- |
| Books, texts, folders | A chapter and its book share owner and language. Last-read text belongs to that book. Parent folders and moves stay within the account. Include recent lists, search, counts, completion and deletion. |
| Book tags | [Tags have globally unique names](../server/LinguaReadApi/Data/AppDbContext.cs#L273) and [book details return tag IDs](../server/LinguaReadApi/Controllers/BooksController.cs#L207). Make labels private. Backfill from owning books, split shared rows per owner, report orphans and resolve collisions before enforcing uniqueness per owner and normalized name. Test concurrent identical labels. |
| Vocabulary and mining | A translation inherits its word's owner. Both ends of a text-word link and every live phrase source match the owner and language. Deleting a source preserves valid saved examples. |
| Progress and statistics | Check the referenced book, lesson or text as well as the user on progress, bookmarks, study events and activity. Scope summaries, goals, streaks and recomputation. |
| Reviews and decks | Check card → word → examples, deck membership, study entries, review logs and undo. Reuse an event ID across learners and retry it within one learner. Expect two independent events and one application each. Inventory named decks, saved searches, portable transfers, bulk undo, removal and repair even where disabled. |
| Settings and credentials | Allowlist readable and writable study fields. Exclude credentials, endpoint URLs, webhooks and provider controls from both directions. Merging a study preference must preserve existing encrypted fields. |

Start with composite owner/parent keys on required relationships such as
review → card. For optional links preserve existing deletion semantics.
For example, clearing a deleted source must never null the phrase owner.
For each remaining invariant document its database constraint or transactional
check and add a PostgreSQL test including concurrent deletion or reassignment.

### Uploads, media and administration

- In both [HTTP](../client/lingua-read-client/nginx.conf) and
  [HTTPS](../client/lingua-read-client/nginx.ssl.conf#L216) nginx configurations,
  pass cookie, origin and context through upload authorization. Distinguish
  book uploads from disabled audio and restore operations **before** buffering
  large bodies. The current `/api/internal/upload/session` is shared. Check
  authorization again on the final API action, including direct API calls.
  [nginx auth_request](https://nginx.org/en/docs/http/ngx_http_auth_request_module.html)
  forwards denials as `401` or `403`. Map stale upload prechecks to
  `403` and have the uploader recheck status before offering a retry. Keep
  `409` for the final API action. Verify both paths and size limits at the edge.
- For illustrated EPUB require a committed book and an asset belonging to that
  book as well as the owner path. Bound input, expanded bytes, entries and
  processing time. Keep extracted files under the assigned root. Limit rendering
  to sanitized content and approved local media, with no external loads. Verify
  upload, read, `HEAD`, range, conditional response, failed import cleanup and
  deletion. Apply ownership before returning bytes or metadata. Deny the other
  [static mounts](../server/LinguaReadApi/Program.cs#L687) in both new modes.
- Verify host recovery before enabling either mode. Block backup **and**
  restore under both [Admin](../server/LinguaReadApi/Controllers/AdminController.cs)
  and [DataManagement](../server/LinguaReadApi/Controllers/DataManagementController.cs),
  even for the operator. Test direct requests separately from UI visibility.

### First study and Terms CSV

From [empty onboarding](../client/lingua-read-client/src/components/home/OnboardingHome.tsx#L65)
let learners choose an existing preset, import a book, select a word, save a
manual definition with a sentence at learning status 1–4 and grade the new
card. Exercise the [card lifecycle](../server/LinguaReadApi/Services/Srs/SrsCardLifecycle.cs)
and prove the whole flow works without translation calls or operator privileges.

1. Parse [simple CSV](VOCABULARY_EXPORT.md#simple-csv-existing-importexport)
   with BOM, quoting and multiline support. Report malformed rows and missing
   terms. Match nonblank `Language` values against the selected preset's
   **name**, which the [exporter writes](../server/LinguaReadApi/Controllers/WordsController.cs#L1082).
   Reject conflicts before writing. Show the selected account and language
   even when the file omits the column.
2. Share a server-side planner between preview and commit. Normalize terms
   with the selected language's `Tokenizer.NormalizeKey`. Count identical
   duplicates once and report conflicting duplicates for correction. Skip
   incoming status `0`, accept `1–6`, reject other values and display the
   current default of Known (`5`) for new terms with blank status.
3. Distinguish an existing untracked word created by linking from an existing
   saved term. Preview tracking the former without overwriting a definition.
   Preserve saved fields by default. Allow explicit per-field updates only
   for nonblank values. Show additions, skips, changes and related card
   effects. The [current importer](../client/lingua-read-client/src/pages/TermsPage.tsx#L259)
   posts immediately, and [`KeepExistingStatus`](../server/LinguaReadApi/Controllers/WordsController.cs#L901)
   alone still permits translation changes.
4. Bind approval to the initiating session, destination, input, choices and
   previewed revisions. Recheck that plan under concurrency control at commit.
   If a reader edit, settings change or word-linking retry alters the result,
   request a new preview without partial writes. Commit terms, translations
   and SRS effects together. A retried submission returns the same receipt.
   Keep the reader's separate batch-save semantics covered by regression tests.

### Background work and resource limits

[Book upload](../server/LinguaReadApi/Controllers/BooksController.cs#L485)
commits before publishing to an [unbounded in-memory channel](../server/LinguaReadApi/Services/WordLinkingChannel.cs).
Persist pending linking with the import. Use a bounded channel for wakeups,
reload content by owner, text and revision, and resume pending work after
restart. Coordinate with [startup relinking](../server/LinguaReadApi/Services/WordLinkingMigrationService.cs).
Guard [completion and failure writes](../server/LinguaReadApi/Services/WordLinkingBackgroundService.cs#L45)
with the same owner and revision. Test a crash after commit, duplicate delivery,
stale work after re-split, suspension and saturation while B reviews.

Enforce per-account and host limits on storage, imports, concurrency and rates.
Record measured thresholds and acceptable response times before release.
Inventory hosted services and scheduled work independently of HTTP routes.
Disable News, Hardcover, Discord, provider fallbacks and external integrations
for pilot accounts, including migrated settings and queued retries.
[`ExternalWrites__Disabled`](../server/LinguaReadApi/Services/ExternalWritesOptions.cs)
covers specific outbound writes. Test for zero unexpected network calls with
providers configured as well as with empty keys.

## Phase 3 — Protect browser state in both new modes

### Prepare existing browsers before conversion

The [IndexedDB queue](../client/lingua-read-client/src/utils/offline/syncQueue.ts#L11)
has no general owner key. [Account-switch cleanup](../client/lingua-read-client/src/utils/offline/cleanup.ts)
can erase it, and [the app](../client/lingua-read-client/src/App.tsx#L64)
automatically migrates bookmarks after authentication. The seeded GUID is the
same on different installations. It cannot prove where queued work belongs.

1. Ship a compatible legacy client first. While still in legacy mode, show
   pending counts, conflicts, browser-only bookmarks and download progress
   on each returning browser. Offer sync and verify acknowledgements. Record
   the installation ID, owner and queue version for attributable work.
   [Host backups](BACKUP_AND_UPGRADE.md#what-to-preserve) cannot certify a
   browser is empty. Report unseen browsers as unknown and allow postponement.
2. On conversion or late return, inspect old storage **before** logout cleanup,
   account selection, queue draining or bookmark migration. Preserve pending
   work in a separate recovery store inaccessible to normal sync and cleanup.
   Verify the copy before retiring the old records. Block use of that browser
   for shared study if isolation or cleanup fails. Offer retry or a clean
   browser profile. Never clear all site data as an upgrade step.
3. Show attributable pending work only after verifying the migrated owner and
   installation. Require host-assisted recovery for ambiguous records or an
   open profile. Let the owner review conflicts, revalidate referenced IDs
   and confirm recovery. Preserve event IDs and keep originals until acknowledged.
   Never auto-assign work to the first person who signs in.
4. Replace or detach the old worker, retire private caches and downloads and
   verify control of the next page load before enabling new sessions. Require
   old tabs to reload or close when necessary. A disconnected old build can
   still display previously downloaded data until it reconnects. Document
   this limitation and use a separate browser or OS profile when local users
   cannot trust one another with browser storage.

### Run private study only with a live session

- Serve protected responses, status and grant forms with `Cache-Control: no-store`
  through API and proxy. Override the [text detail cache policy](../server/LinguaReadApi/Controllers/TextsController.cs#L130)
  in new modes. Keep public assets cacheable. Disable private Workbox routes,
  offline admission, queue writes and replay in both new modes. Choose the
  worker policy before registration. Only an explicit legacy mode record
  can enable legacy offline cold starts. Clear that record on conversion.
  An unknown mode or failed first status check shows retry.
- Capture the public session context **when the action starts**. Carry it
  through [fetch, download and XHR](../client/lingua-read-client/src/utils/api/client.ts),
  direct calls, CSV parsing, [debounced saves](../client/lingua-read-client/src/hooks/useSettingsSaver.ts#L59),
  retries and unmount cleanup. Never substitute the latest context at dispatch.
  Check it server-side alongside authentication, ownership and CSRF. For EPUB
  images fetch with the context header and render a temporary object URL.
  Revoke it on exit or switch. Block direct unscoped media loads in new modes.
- On switch, lock, expiry or stale context, hide content, cancel requests and
  invalidate the UI generation before loading another subject. Broadcast
  invalidation across tabs. Ignore late responses, including old `401`s,
  redirects and save callbacks. Revalidate on focus, wake and history restore.
  Move [early theme and marker reads](../client/lingua-read-client/src/App.tsx#L213)
  behind verified status or use neutral defaults.
  Clear private settings, drafts, bookmarks, reader progress and memory caches
  before mounting the next app. Never adopt another tab's session into an
  existing reader.
- If logout cannot reach the server, hide the reader immediately and persist
  a local lock. Report that revocation is unconfirmed. Reconcile only the
  original session on reconnect. A committed request can affect its initiating
  account only. Distinguish cancellation before dispatch from unknown outcome
  after dispatch. Reconcile the latter before retrying.

Test A → B → A in one browser, two live tabs, two independent browsers for A,
and a previous build with warm caches and a queued edit. No stale request
may update B or display B's newly fetched data in A's reader. Repeat with
blocked storage, delayed replies, history navigation and reconnect. Keep the
existing legacy offline smoke tests passing.

## Phase 4 — Verify and roll out

The [21 December matrix](DEPLOYMENT_EVIDENCE.md#phase-4-release-matrix)
records the Phase 4 results. Staging passed all 13 jobs at `e3c22506`, including
the independent recovery job shared by PR and staging builds.
All three image jobs depend on it. Keep the existing fresh-install defaults
and production invitations closed until the corresponding gates pass.

All six readers passed the real second-day return on 21 December. Controlled
inbox tests passed enrollment, password reset, host recovery, learner
invitation and address change on the restricted `73ac66b4` HTTPS installations
(separate password-change notification receipt remains unconfirmed; old-address
alert delivery and invitation replay denial were tested internally). The public
phone demo worked for the operator. Full-app phone study remains open.
The [workstation follow-up](DEPLOYMENT_EVIDENCE.md#workstation-follow-up)
separates phone network checks from touch emulation and external delivery.
Docker browser tests use private trust and Mailpit. The small staging host
showed slow reviews during simultaneous imports. Recheck a sustained mix
on the intended host before expanding beyond controlled evaluation.

### Automated evidence

Use two peers with identical titles, term keys, tag names and event IDs but
different content markers. Run each authorized case as A, then try B's IDs
in the route, body, nested relationships and mixed batches. Repeat in reverse
and as an online operator. Assert status, absence of peer content and counts,
unchanged rows and files, and no queued or external effects on denial. Also
test anonymous, expired, disabled and wrong-mode sessions.

| Layer | Extend | Required checks |
| --- | --- | --- |
| API integration | [Session](../server/LinguaReadApi.Tests/AuthSessionEndpointTests.cs), [admin](../server/LinguaReadApi.Tests/AdminEndpointPolicyTests.cs), [local](../server/LinguaReadApi.Tests/LocalModeTests.cs) and [static content](../server/LinguaReadApi.Tests/ProtectedStaticContentTests.cs) tests | Real cookies, policy inventory, mode transitions, throttles, revocation and host-only operations. |
| PostgreSQL | [Study fixtures](../server/LinguaReadApi.Tests/PostgresStudyActivityTests.cs#L29) and [deck tests](../server/LinguaReadApi.Tests/PostgresSrsDeckBrowserTests.cs) | Run `dotnet test Lingua_Read.sln -c Release` with CI's isolated `LINGUA_STUDY_TEST_POSTGRES`. Fail the gate if required tests skip. Cover constraints, concurrency, retries and invariants after migration. |
| Production browser | [Verification stack](../verification/compose.yml) and [smoke runner](../client/lingua-read-client/scripts/run-app-smoke.mjs#L62) | Run `npm run test:app` from the client for each applicable fixture. Exercise real nginx, API, database, cookies, service worker, XHR, downloads and browser storage. |
| Upgrade | Prior release → candidate using the same browser origin and isolated persistent volumes | Verify both legacy access variants, each conversion, pending work, interrupted startup, failed restore and rollback. |

The [Docker runner](../client/lingua-read-client/app-smoke/README.md) checks
published ports and runs separate legacy, shared-local and online fixtures.
The online browser uses the production TLS proxy, an isolated trust store
and a STARTTLS mail sink. The [cutover rehearsal](../verification/README.md#previous-release-cutover)
builds the prior release and checks an actual queued edit on the same origin
through conversion and rollback. PostgreSQL tests interrupt the earlier
account schema at the EF history write and the online claim rewrite at
replacement insert. Each test checks the surviving state before two restarts.
The server CI job checks the TRX totals to reject an empty run or skipped
PostgreSQL tests even when the test command exits successfully.
Keep fixtures and retained traces synthetic. Record run IDs, counts, skips,
remaining external checks and release digests in
[deployment evidence](DEPLOYMENT_EVIDENCE.md#multi-user-pilot).

### Release gates by mode

| Gate | Required evidence |
| --- | --- |
| Shared local access | Fresh install is ready with zero profiles. Verify passwordless creation and selection, protected unlock and recovery, switch and sign-out, and denial of private data before selection. Test direct operator API denial for the first-created profile and migrated owner. Confirm the picker and its APIs are unreachable from another device. |
| Online access and email | Fresh bootstrap explicitly enrolls an operator. Verify email enrollment, concurrent invite and reset redemption in PostgreSQL, actual mail delivery, session revocation, expired and reused links, and authenticated endpoints on HTTPS. Confirm the local picker and passwordless selection are unavailable online. |
| Two-account feature flow | In each mode, A and B import the same book and vocabulary CSV, save different definitions, and review independently. Reopen their own progress from fresh sessions. Exercise next-day review with controlled time in automated tests and on the next day during the pilot. Check server persistence, cross-account denial, and browser account switches. Extend the production smoke harness and assert ownership in PostgreSQL tests. |
| Upgrade and recovery | Rehearse the owner upgrade on a private copy with outbound integrations blocked, and exercise the new modes separately with synthetic data. Compare the owner library, media, decryptable settings, and SRS totals before and after. Test legacy owner logins and repeat startup. Take and verify a restorable checkpoint of the DB, media, data-protection keys, and configuration, and record matching image tags. Verify command-line recovery of an existing `.backup` and session revocation. Test that both new modes reject whole-database backup and restore requests even from the operator. |
| Capacity and operation | Measure simultaneous imports and concurrent review activity on the target host. Record RAM, disk, throughput, and error rates, then set limits. Document suspension, account recovery, data handling and retention, and how to pause the pilot. |

### User-facing pilot acceptance tests

| Case | Expected result |
| --- | --- |
| First study from an empty account | With no provider keys and no internet access, a new local profile selects a preset, imports a short book, saves a manual definition and sentence, and grades a card. Stopping the local service shows an unavailable state with retry. Verify the same learning path in the online pilot without provider keys or operator privileges. |
| Terms CSV round trip | Reimport an **Export All for Language** file containing tracked and status `0` rows. The preview identifies untracked rows as skipped and preserves existing definitions and levels by default. Importing the file into a different selected language is blocked before writing. An explicit update changes only the previewed fields in the intended language. |
| Delayed work during a profile switch | Start a CSV parse and a delayed settings save as A, then switch to B before dispatch. Neither operation changes B's data. An operation that was canceled shows an unsaved or canceled outcome. Repeat with a settings flush during unmount. |
| Locked reader and resume | Leave a protected profile open in the reader, sleep and wake the computer after idle expiry, then unlock the same profile. The expired reader is hidden before interaction and resumes at its last acknowledged position. Switching to another profile clears the previous reader. Verify feedback for a pending edit that did not save. |
| Email links in a shared browser | Open invitation and reset links while signed out, signed in to the intended account, and signed in to a different account. Opening the link leaves sessions intact. Submitting a reset revokes the target account's sessions while preserving an unrelated session. Expired and superseded links offer a recovery path, and the login redirect carries no grant. |
| Pending browser work across upgrade | Leave a review or word edit pending in browser A and perform the upgrade from browser B. Preflight distinguishes a confirmed empty queue from an unverified browser. When A returns, its owner can see that work is unsynced. Unattributed work waits for host-assisted recovery. Switching profiles neither replays nor discards it. |

### Cutover and rollback

1. **Rehearse.** Use the [CI workflow](../.github/workflows/_ci-build.yml)
   and [promotion process](../.github/workflows/promote-prod.yml). In isolated
   staging verify `REFRESH_FROM_PROD=0`, read-only media and the local backup
   alias. Wait for any old refresh to finish. Run `python verification/online_cutover.py`
   with Docker and the client dependencies for a synthetic owner conversion,
   internal mail, two invited test learners and an independent rollback. Rehearse a private restore
   separately with outbound traffic blocked and backup/reporting jobs off.
   Keep the [PostgreSQL downgrade check](../.github/workflows/_deploy.yml#L280).
2. **Checkpoint.** Verify the target and browser preflight. Pause traffic,
   imports, scheduled tasks and background writers before changing deployed
   files, images or schema. Capture the database, all four media volumes,
   installation record, configuration and image digests. Preserve the Data
   Protection key ring separately. The [deployment dump](../.github/workflows/_deploy.yml#L260)
   covers the database alone. Require the complete checkpoint and a verified isolated
   restore before conversion. If either fails, resume the unchanged deployment.
3. **Convert.** Record the checkpoint, source installation, target mode and
   completed steps durably. Keep old writers stopped. Run the guarded upgrade
   and verify identity, counts, sample content, decryption, media, sessions
   and policy denials. Verify the public URL with trusted TLS online. Keep
   invitations closed after owner conversion. A wider pilot requires a
   separate decision after the [release gates](#release-gates-by-mode) pass.
4. **Stop on failure.** Any cross-account disclosure or write, unexpected
   outbound action, failed revocation or inconsistent migration stops rollout.
   Pause access and background work, retain redacted evidence and reconcile
   writes. A pause must leave host recovery available. Do not mix API or
   frontend versions that disagree about the session protocol.
5. **Recover.** Only deploy an older build against live data if it has passed
   the same mode, schema, browser and revocation tests. Otherwise fix forward
   while paused. An owner-only image requires a restored legacy checkpoint.
   Preserve the failed state, quantify post-checkpoint writes at risk and get
   operator approval for any loss. Restore matching database, media, keys and
   configuration. Before reopening, issue a fresh installation generation
   independent of the dump, invalidate sessions and grants, discard stale mail
   and reapply suspensions or credential changes since the snapshot. For a
   legacy restore rotate the legacy signing key. Repeat the relevant gates.

## Personal backups and installation recovery

**Phase 5 provides personal archives and host recovery.** The legacy web
`.backup` contains the entire database. Retain the existing workflow only in
legacy mode. Guard legacy restore against importing a multi-user database
into a running owner-only app. Validate a staged restore against the expected
mode and owner before replacing live data. Provide and rehearse a host command
for trusted whole-instance dumps before either new mode ships. Keep credentials
and destinations on the host. Include media, keys and deployment configuration
separately as described in [Backups and upgrades](BACKUP_AND_UPGRADE.md#what-to-preserve).

**Personal archive verification.** Repeat the following round trip when the
format changes. Keep archives distinct from PostgreSQL dumps and portable
[flashcard decks](VOCABULARY_EXPORT.md#linguaread-deck-packages).

- **Download my backup.** Write a versioned archive of the verified account's
  synced library and associated files, vocabulary, mined sentences, review
  history and schedules, bookmarks, progress, and personal preferences. Verify
  that related records and media all belong to that account. Capture a
  consistent version of database rows and files or fail the export if that
  snapshot becomes invalid. Use a defined set of exportable fields that excludes
  passwords, provider secrets, sessions, keys, shared configuration, and other
  users' data. Prompt people to sync pending browser work before taking the
  backup and document the need to reconfigure providers after recovery.
- **Restore my backup.** Start with restoration into an empty signed-in
  account. An empty account can have default settings and shared language
  presets. On a populated installation, use a new local profile or a separate
  invited online account with a different verified email. On a fresh
  installation, the user can reuse their original email. Owners can move an
  archive between local and online installations with matching language
  presets. Resolve presets by language code and compatible parser settings.
  If a required preset is missing or incompatible, report it before writing
  anything. Keep the destination's sign-in and privileges intact. Defer archive
  merge and replacement of a populated profile.
- **Publish restored data together.** Preview the personal archive and validate
  its version, entry count, expanded size, and references. Serialize restore
  against other writes to that account, including imports and background jobs.
  Generate IDs and keep staged files outside the served tree. Rewrite EPUB
  covers and embedded asset references to the new paths. Install files at their
  destination, then publish the database records and media references together.
  Gate restored asset requests on committed restore state so moved files stay
  private until publication. Keep a durable restore record for retry or cleanup
  after an interruption. Recheck destination emptiness and record completion
  at publication. A completed retry returns success without adding duplicate
  data. [Current EPUB asset layout](../server/LinguaReadApi/Controllers/BooksController.cs#L673)
- **Release gate.** Back up a learner alongside independent fixtures owned by
  another learner. Restore into an empty account and verify the library, media,
  review history, and progress. Check that the source and unrelated accounts
  keep their data and that the archive contains no excluded records or
  credentials. Test an illustrated EPUB, each supported cross-mode direction,
  missing presets, and interruptions between moving files and committing, and
  between committing and replying. Check direct media requests through nginx
  before publication and after interrupted restore. Race restore with an
  import and verify that no partial library is exposed.
  [Current vocabulary export](VOCABULARY_EXPORT.md)

## Migration from LWT, Lute, and LingQ

Keep third-party migration outside the multi-user pilot. Verify the existing
TXT, EPUB, and Terms CSV paths under both account modes. If a pilot learner
needs their vocabulary, convert a small export into the existing Terms CSV
format and import it into their intended study language using the pilot
preview and duplicate safeguards. Terms CSV covers terms, translations, and
statuses whose meaning has been mapped explicitly. Sentence context and review
history need a richer format. [Existing Terms CSV](VOCABULARY_EXPORT.md#simple-csv-existing-importexport)

After the pilot, prioritize the source that learners actually need. LWT can
export terms as TSV, and Lute and LingQ can export vocabulary as CSV. Use one
vocabulary import preview with source-specific mapping for term, translation,
language, and familiarity. Require a real sample to verify each mapping.
Show skipped rows and duplicates before committing. Keep existing definitions
and levels by default. Later scope can include context sentences when a source
provides them. Treat full-library migration and scheduling as separate work.
[LWT TSV example](https://luteorg.github.io/lute-faqs/import-from-other-systems.html)
· [Lute CSV](https://luteorg.github.io/lute-manual/usage/terms/link-parent-child-statuses.html)
· [LingQ CSV](https://www.lingq.com/blog/lingq-7/)

## Independent review hardening (post-5f592f03)

An independent multi-area defensive review at commit `5f592f03` hardened the
following paths without altering the mode contracts, permission tables,
ownership boundaries or release gates above:

- **Authentication, email and host lifecycle:** Rejected
  `LINGUAREAD_LOCAL_MODE=true` in new modes; omitted `InstallationId` from
  anonymous `/api/auth/status`; extended idle-activity sliding to study,
  operator and profile-owner endpoints (excluding `/api/internal`); enforced
  ASCII local parts plus punycode canonicalization on email claims; added
  bounded retries in `RecoveryMailQueue`; compensated failed SMTP deliveries for
  email-change and invite creation (`503`); cleared legacy password/lockout
  state across `convert` (`online`) and `recover-operator`; and restricted
  `presets-add` to absolute sanitized JSON files.
- **Browser isolation and offline safety:** Prevented unconfirmed offline
  logout and startup outage `Retry` reloads from clearing recovery grant links;
  preserved queued audio work across `403 capability_unavailable`; scoped
  in-flight vocabulary, reader settings and dictionary requests with account
  context and abort signals; tightened `SessionGuard` input blocking and DOM
  hidden-state syncing; added `BroadcastChannel` fallback when `localStorage`
  quotas throw; and restricted rendered EPUB assets to safe raster image types.
- **Study isolation, migrations, backup and edge hardening:** Guarded
  `/epub_assets/` serving and stripped `.svg` EPUB assets in pilot modes;
  bounded EPUB HTML/CSS stripping to linear time with cancellation/timeout
  handling; enforced caller `DefaultLanguageId` checks, chapter language
  immutability, cross-language SRS mining checks, batch folder ownership checks
  and fair round-robin word linking; rejected pre-baseline stray account tables
  and POSIX whitespace tag collisions before schema mutation; aligned nginx rate
  limiting (`auth_password` vs `auth_account`) and 33 MiB internal upload
  enforcement; hardened `backup.sh` / `refresh-from-prod.sh` / `health-watch.sh`
  (umask `077`, atomic partial dumps, crash-loop checks); and added synthetic
  regression tests for server, Postgres, client and Docker backup paths.
- **Gates outstanding at that review.** Staging/production TLS
  validation, real external SMTP delivery and wall-clock next-day study remain
  open for `online`; target workstation LAN-denial verification remains open for
  `shared-local`; production environment/workflow records and physical phone
  verification in `DEPLOYMENT_EVIDENCE.md` remain pending. The recovery CI
  work identified at this review is included in Phase 4 above.

## Review follow-up after 77d0e36b

The [upgrade procedure](MULTI_USER_PILOT.md#upgrading-an-existing-pilot)
applies to previously initialized pilots. The following regression cases
cover the 13 findings from the independent review.

| Findings | Behavior to retain | Regression coverage |
| --- | --- | --- |
| 1 | Hide and disable the entire reader, including dialogs and overlays, until the same session is verified. Keep Retry accessible and discard private drafts on lock. | Shared-local Chromium folder dialog and session guard tests |
| 2, 12 | Preflight online identity collisions and migrate old keys and active links together. Recheck previously migrated tags per owner without changing book links. | PostgreSQL email upgrade, repeat startup, rejected upgrades and tag key migration |
| 3, 4 | Stop deployment on database or history lookup failures, incompatible images, active refresh or unresolved cutover, including a stopped sidecar. | Workflow shell cases with Docker volumes in `verification/deploy_guards.py` and the refresh suite |
| 5 | Verify the exact streaming position saved online. Preserve uncertain audio snapshots for the original owner before retiring legacy storage. | Browser bootstrap and audiobook progress tests |
| 6, 7 | Recheck unbound grant pages in place on a second tab's mode change. Show failed sign-out and retry with the original context even on the grant screen. | Client account recovery tests |
| 8 | On restore and undo, reapply current word status while retaining independent manual and leech suspensions. | Deck browser lifecycle tests |
| 9 | Give fresh recovery mail priority over delayed retries. Check the grant, recipient, generation and expiry before sending. | Fake-clock recovery backlog, supersession and expiry tests |
| 10, 11 | Skip comments while locating excluded EPUB elements. Ignore quoted or escaped braces and CSS comments when finding chapter breaks. | EPUB import, preview and chapter detection fixtures |
| 13 | Write, serve and delete news photos under the configured web root. Preserve authenticated legacy access to referenced photos in the previous root. | Protected static content tests with separate roots and deletion |

These changes leave the [release gates](#release-gates-by-mode) in place.

## Review follow-up after 38a64195

An independent six-area review after commit `38a64195` (following staging run
`49244170322`) confirmed and remediated additional defects without weakening
existing mode boundaries, ownership rules or release gates:

- **Authentication, throttling, mail and request boundaries:** Replaced
  fail-open `MemoryCache` throttling in `AccountThrottles` with lock-guarded
  bounded per-operation buckets (`DefaultMaxOperationBuckets=4096`,
  `DefaultMaxTotalBuckets=20000`, `TimeProvider`, fail-closed on exhaustion);
  added anti-enumeration (`204`, zero mail, `"unavailable"` audit, prior
  pending email-change claim and `VerifyAddress` grant revocation before
  availability checks, and a 250ms timing floor) on `StartEmailChangeAsync`,
  plus operator preemption of pending email-change grants on enrollment/invite
  reissue (`allowPreemptEmailChange: true`); logged `"delivery_failed"` on
  enrollment mail compensation; kept `StudyImportSlots`, `AccountThrottles`,
  and non-`PUT api/texts/{id}` quotas in `IAsyncResourceFilter` (before model
  binding and `ModelStateInvalidFilter`) while deferring only the 100M
  text-character quota for `PUT api/texts/{id}` to `IAsyncActionFilter`;
  rejected trailing DNS dots in `AccountAddress.TryNormalize`; refactored
  `RecoveryMailQueue` into separate bounded notification, per-user coalesced
  reset and retry queues with fair interleaving (`FreshBurstLimit = 2`);
  enforced `X-LinguaRead-Protocol: 1` on authenticated `/epub_assets`; added
  `X-Content-Type-Options: nosniff`, `no-store` and `no-referrer` on boundary
  rejections (including `AccountProxyBoundary`); added defense-in-depth
  `NotFound()` guards on legacy `AuthController` actions; gated
  `EnableSensitiveDataLogging()` behind configuration; and added
  `UploadedContentTypes.SandboxScriptableFiles` plus `t.ImagePath == relativePath`
  reference checks (alongside existing `StructuredContent` checks) on legacy
  news photo fallbacks.
- **Browser isolation and offline preservation:** Used HTTP `Date` headers for
  `serverNow()` clock-skew compensation; added native bubble-phase keyboard
  stoppers on `SessionGuard`'s retry panel; checked `deadlineExpired()` when
  hidden and on offline fallback (always confirming visible tabs with
  `authStatus()` before locking), cancelled speech on `hide()`/`lock()`, and
  cleared `unconfirmedLogout` when retrying sign-out; dispatched
  `linguaread:unavailable` on non-aborted `TypeError`/`502`/`504` and tracked
  in-flight/unconfirmed logout states across sibling tabs; guarded `Library`
  shortcuts inside `[hidden]`/`[inert]` containers and interactive controls;
  protected startup against mid-flight `legacyOfflineRetired` races while
  allowing genuine rollbacks back to `legacy-owner`, and remounted
  `AccountGate` on mode/error transitions; halted `syncQueue.drain` on
  `request_boundary`/`stale_context`, reconciled attributable `audioPos:*`
  entries in `BrowserPreparation` with `clientUpdatedAt`, and propagated `PUT`
  `404` responses for deleted books/lessons; and enforced an explicit
  `RETAINED_MULTI_USER_KEYS` allowlist plus `QuotaExceededError` and
  grant-preserving SW takeover handling in `accountBootstrap.ts`.
- **Study data, SRS, EPUB and CSS:** Canonicalized tags via
  `Tag.NormalizeName`; validated chapter groupings across all split endpoints
  (with asset cleanup on upload failure); added surrogate- and suffix-safe
  `ClampTextTitle`; replaced nested container rescanning in
  `BooksController.StripCommentsAndElements` with a lazy single-pass O(N)
  element map (and a lazy O(N) 3-state backwards tag-end table for quoted
  attributes on raw-text elements);
  replaced prefix SVG sniffing with strict raster magic-byte allowlisting
  (`IsAllowedRasterImage`); added regex timeouts, CSS `url(...)`/newline fixes
  and O(N) per-frame direct-body accumulation in `ChapterDetectionService`;
  skipped overlong tokens and wrapped `WordLinker.RewriteTermAsync` in
  PostgreSQL savepoints; switched word loading and unknown-word counting to
  `Tokenizer.NeedsNormalizedDatabaseMatch`; enforced `<= 100` normalized term
  length and `<= 2000` batch cap in new modes (guarding null `RequestServices`);
  rejected cross-card `ClientEventId` replays (`409`) while preserving
  established same-card idempotency; blocked mutations on soft-removed cards;
  reapplied status rules on undo; and filtered `GetStats.totalPhrases` by
  `languageId`.
- **Database migrations and recovery:** Reconciled legacy tags in C# via
  `Tag.NormalizeName` and two-pass `__RECONCILE_{tagId}` keys; added PG
  version-aware locale/ICU/`BUILTIN_LOCALE` and PG 16 `daticurules` matching in
  `StagedDatabaseRestore`, rejected unsafe DB names and non-`public` schemas,
  purged pending claims/enrollments/grants before email-upgrade preflight, ran
  tag reconciliation on restore, and required exclusive live-DB connections
  when `requireExclusiveLiveDb: true`; invalidated `LanguageService` cache
  after legacy HTTP restore; refused mutating `host` commands (while allowing
  `restore` and read-only `backup`) when an email upgrade is pending; made
  `ResetLanguageContentAsync` retry-safe; and cleared `PGSSL*`/`PGPASSFILE`/
  `PGCHANNELBINDING` in `HostBackup`.
- **Docker, nginx, backup and CI:** Hardened nginx with case-insensitive
  `/api/internal/` blocks, `16k` auth body limits, `preview` and `profiles`
  throttling, full security headers and `code: "rate_limited"` on
  `@auth_throttled`, CSP/`Permissions-Policy` on static blocks, and `300s`
  book-upload timeouts; scheduled `refresh-from-prod` at `00:47`, added
  BusyBox-compatible `flock` retry loops, closed FD 9 (`9>&-`) on child
  commands in `backup/backup.sh`, added `INT`/`TERM` traps, partial-dump
  exclusion and `stop_grace_period: 60s`; gated CI image builds on all 4 check
  jobs; split `promote-prod.yml` tag promotion after deploy verification; and
  updated `_deploy.yml` to use `umask 077`, `700`/`600` predeploy dumps,
  `.deploy-staging` pre-guard staging, coproc cleanup and dynamic
  `__EFMigrationsHistory` schema checks.
- **Test quality and evidence:** Added targeted regression suites across server
  (`AccountModeEndpointTests.SecurityRegressions.cs`,
  `AccountModeEndpointTests.RecoveryMail.cs`,
  `BooksAndStudyDataRegressionTests.cs`, expanded `DriveDisasterRecoveryTests.cs`,
  `TagKeyUpgradeTests.cs`, `ProtectedStaticContentTests.cs`,
  `NginxUploadRoutesTests.cs`), client
  (`browserIsolationAndOfflineRegressions.test.tsx`), `verification/local_mode_config.py`,
  `verification/deploy_guards.py`, `backup/test/backup.test.sh` and
  `backup/test/refresh.test.sh`. All local suites passed on 2026-12-19;
  external TLS, real SMTP, wall-clock next-day study, target workstation LAN
  isolation and physical-phone gates remain open.

## Estimation and later work

Estimate local release after the inventory, zero-profile boot and upgrade
rehearsal. Estimate online release after the first end-to-end email reset.
Retire the earlier two-week assumption until these results are known.
Record the pilot host's limits, mail provider, supported browsers and recovery
operator before opening the corresponding mode.

Account-scoped offline study needs its own release gate. Bind downloads,
caches, bookmarks and queued operations to a verified installation and user.
Replay only for that same authenticated account. Test expiry, lock, switching,
multiple tabs, reconnect and upgrade from older queue versions. Require
separate reviews for public signup, media and integrations.

References for the ownership and credential design are the [OWASP authorization
guide](https://cheatsheetseries.owasp.org/cheatsheets/Authorization_Cheat_Sheet.html),
[multi-tenant security guide](https://cheatsheetseries.owasp.org/cheatsheets/Multi_Tenant_Security_Cheat_Sheet.html),
and [password recovery guide](https://cheatsheetseries.owasp.org/cheatsheets/Forgot_Password_Cheat_Sheet.html).
