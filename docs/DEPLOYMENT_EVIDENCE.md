# Personal deployment and mobile evidence

**Production capacity measurement remains pending.** Earlier personal use
on a small VM and the owner migration below establish single-owner operation.
Measure concurrent study and imports before widening access.

Copy the record below for each actual test. Publish only sanitized observations;
keep hostnames, IP addresses, credentials, library contents, and raw system logs
private. Use an original/public-domain EPUB and distributable audio if publishing
fixtures. Do not benchmark by importing private production data into this repo.

## Multi-user pilot

### Phase 5 owner migration

On 30 December 2026 the owner moved to online mode. Checks covered the
library, embedded media, vocabulary, translations, reading and listening
positions, review history, HTTPS, email verification and fresh sign-in
after restart. Offline recovery passed before and after conversion.
Registration, invitations and learner access stayed closed. The overnight
restore verified a pre-conversion backup. A scheduled online backup needs
its own restore check.

Staging uses a dedicated legacy owner and local backups. The public HTTPS
login and optional private tunnel use separate certificates. CI tests online
conversion, mail and rollback in disposable environments. Production promotion
remains manual.

| Commit | Staging run | Result |
| --- | --- | --- |
| `ef133939` | [52777249310](https://github.com/semblable/Lingua_read2/actions/runs/52777249310) | 13/13, first automatic private deployment |
| `e8193ad6` | [52779569082](https://github.com/semblable/Lingua_read2/actions/runs/52779569082) | 13/13, combined Actions and Dozzle updates |
| `6de03afe` | [52781921007](https://github.com/semblable/Lingua_read2/actions/runs/52781921007) | 13/13, auto-merge policy and synthetic database guards |
| `31ec0904` | [52948647513](https://github.com/semblable/Lingua_read2/actions/runs/52948647513) | 13/13, public HTTPS login and separate API outbound network |

On 31 December a fresh Edge profile signed into the staging library. The
automatic deployment preserved the test account and study totals. Host
checks confirmed the image revisions and a readable pre-deployment database
dump. External checks verified trusted HTTPS, rejection of anonymous requests
for the library, vocabulary and media, authenticated image and audio byte
ranges, and a live Wiktionary lookup. Paid requests were not tested.

### Phase 5 review

On 26 December 2026 the following `dev` runs each passed 13/13 jobs, including
the synthetic restore and cutover drill, staging deployment and external smoke.

| Commit | Staging | Scope |
| --- | --- | --- |
| `1612f930` | [51997280036](https://github.com/semblable/Lingua_read2/actions/runs/51997280036) | Phase 5 baseline |
| `7ae52181` | [52009792666](https://github.com/semblable/Lingua_read2/actions/runs/52009792666/job/160812557116) | Restore recovery, logger shutdown and offline lease cleanup |
| `eb8d55ec` | [52016236842](https://github.com/semblable/Lingua_read2/actions/runs/52016236842/job/160832990716) | Archive validation, quotas and concurrent transfers |

Those December 26 smoke tests tolerated self-signed certificates. Check trusted HTTPS and
mail separately before enrollment. Keep real checkpoint records and all
identifiers private. Follow the [owner cutover checks](BACKUP_AND_UPGRADE.md#owner-upgrade-and-invite-only-cutover)
before promotion or conversion.

### Phase 4 release matrix

On 21 December 2026 [Staging 50888046972](https://github.com/semblable/Lingua_read2/actions/runs/50888046972)
passed **13/13 jobs** at `e3c22506`. The new offline capacity and TLS checks,
both Chromium shards, Docker account tests, restore and upgrade drills,
[deployment and external smoke](https://github.com/semblable/Lingua_read2/actions/runs/50888046972/job/157082540891)
passed. The earlier [mail evidence run](https://github.com/semblable/Lingua_read2/actions/runs/50880664328)
at `c75ed2ce` also passed 13/13. See the [review follow-up](#review-follow-up-on-21-december)
for the published digests, local measurements and additional corrections.

On 21 December 2026 the [Staging run for `94ab48bc`](https://github.com/semblable/Lingua_read2/actions/runs/50874927220)
passed **13/13 jobs**, including [deployment and the external smoke check](https://github.com/semblable/Lingua_read2/actions/runs/50874927220/job/157036693421).
The [previous run](https://github.com/semblable/Lingua_read2/actions/runs/50815366315)
stopped at client lint before deployment. The follow-up fixed the React
context mutation in the touch lookup. The controlled mail tests below
used the separate restricted `73ac66b4` installation throughout.

On 21 December 2026 the evidence update at `0fc6b2c3` passed
[all 13 Staging jobs](https://github.com/semblable/Lingua_read2/actions/runs/50760611931),
including [deployment and smoke checks](https://github.com/semblable/Lingua_read2/actions/runs/50760611931/job/156642759041).
This deployed the legacy staging site. The private mail pilot uses the
reviewed `73ac66b4` images below. The [follow-up checks](#workstation-follow-up)
cover the additional candidate fixes and hardware evidence.

On 20 December 2026, [Staging 50627157206](https://github.com/semblable/Lingua_read2/actions/runs/50627157206)
passed **13/13 jobs** on `dev` at `73ac66b4d9512287ffe5849717c82c0fe5b2bef0`.
The [recovery job](https://github.com/semblable/Lingua_read2/actions/runs/50627157206/job/156217605217)
passed in 5 minutes 13 seconds. The image builds, staging deployment and
external smoke check succeeded. The staging API returned readiness HTTP 200.
The host reported these registry digests for `sha-73ac66b`.

| Image | SHA-256 digest |
| --- | --- |
| API | `b336cdd077dbe13e819390fb1947f70597eaad15dfb0a17a9dd0ab0128a83ce5` |
| nginx | `f37b966750517447ccb942c2b0e6757ffcf9b832d3d17ee1fd96f9b33991fd45` |
| Backup | `7d406cbb9211dbfef3733af4cf682ff5245aabc2cdb04ea5872b0cb1a7821ad3` |

On 20 December 2026, GitHub reported **12 successful jobs** in
[Staging 50554981512](https://github.com/semblable/Lingua_read2/actions/runs/50554981512)
at `79d673b53666a2547db1f97e72909f5b7850fa13` on `dev`, including Deploy /
staging. This is the last run before adding the recovery job. The staging
host reported these registry digests for `sha-79d673b`.

| Image | SHA-256 digest |
| --- | --- |
| API | `c816f317c52a8c22846a343ca0eb550da53ec4be6fbafa455d8f6012d85475bf` |
| nginx | `425993f1d450b32a1e1b38904c1d079b8158f12e98cd38f33226d37e02b85e5f` |
| Backup | `7d406cbb9211dbfef3733af4cf682ff5245aabc2cdb04ea5872b0cb1a7821ad3` |

The following checks used the Phase 4 candidate committed as `73ac66b4`
unless another tag is given. Production, defaults and invitation policy
were unchanged. Keep both modes in restricted evaluation.

| Gate | State and evidence |
| --- | --- |
| Local automated suites | Passed. Release .NET with isolated PostgreSQL 18.7 and 18.4 CLI tools passed 2,598/2,598 with zero skips. Client Vitest passed 2,657/2,657 in 154 files. Typecheck, production build, notices and ESLint passed with 38 existing warnings. Backup 74/74, deployment guards 26/26, refresh 33/33 and Compose checks passed. |
| Docker Chromium | Passed. Legacy 2/2, shared-local 2/2 and online 1/1. One initial shared-local run saw the server clock step backward on Docker Desktop. A 401 occurred with the response date one second before the cookie's validity start. The unchanged suite passed on rerun. Keep clocks synchronized and strict session checks enabled. |
| Recovery | Passed locally. Offline marked-archive and in-app recovery preserved audio, vocabulary, encrypted settings and SRS. The `1f2c416d` drill restored a full checkpoint, rejected stale authentication, retired the old worker and private cache, compared both copies of a queued edit, then reopened the same profile at the restored origin. Fresh login replayed exactly once. Reload and the full export confirmed the edit. |
| Previous multi-user schema | Passed. Injected failures at EF migration history insert and online claim reinsertion rolled back the affected transaction. Two restarts preserved identities, book links, permissions and outstanding proofs. Fixed a false SQL tag collision between ASCII I and capital dotted İ. Genuine normalized collisions still block upgrade. No new migration ID. |
| Shared-local network | Passed on the tested workstation LAN. The operator reported no response from a separate phone for the home, status, profile and media paths. Local checks before and after the phone attempts returned 200, 200, 200 and 401 respectively. Only nginx published a loopback port. Repeat on any change of host, network or binding. |
| Online lifecycle | Passed internally. Chromium verified private-CA HTTPS, STARTTLS Mailpit, operator setup, invitations, learner isolation, reset, suspension, reinstatement, verified address change, old-address alert and session revocation. PostgreSQL covered concurrent redemption, operator recovery, idle and absolute expiry. |
| External mail | Controlled account links passed on publicly trusted HTTPS. The operator completed enrollment, password reset and host recovery. Separate disposable installations verified learner invitation, enrollment and address change through the same inbox. See [scope and notification limits](#workstation-follow-up). |
| Actual next-day study | Passed 6/6. Two shared-local and two online readers on Docker Desktop plus two isolated online readers on staging (`sha-79d673b`) graded distinct cards on 20 December. After a real UTC date change, the original containers and volumes restarted on 21 December. Fresh logins found the same card IDs and separate definitions. Each pair shared the term and event ID. Peer grading returned 404. All six grades persisted and cleared the due lists. The one-day cap scheduled every card for 22 December at 00:00 UTC. No clock or due-date edits. |
| Capacity and failure recovery | Partial. The [workstation follow-up](#workstation-follow-up) covers a sustained mix and hard PostgreSQL tablespace limit. Deployment-host quotas and acceptable sustained latency on the small host remain open. |
| Physical phone | Partial. The operator tested network denial and reported success with the public demo. Desktop Chromium with touch input covers account study interactions. The [full-app phone workflow](#physical-phone-check) remains open. |

### Review follow-up on 21 December

The following GHCR registry digests correspond to `sha-e3c2250`. The
workstation used the API and nginx images by digest with PostgreSQL 18.7.
The mail pilot stayed on its original images.

| Image | SHA-256 digest |
| --- | --- |
| API | `11f0a604c6224a596799d4a55ee6c261e21894f8afa5d7f5321736abd6acf0e3` |
| nginx | `6edbf45439b28ddba3f732b646290b2b9a54fd1f80035785071282db3ec00900` |
| Backup | `7d406cbb9211dbfef3733af4cf682ff5245aabc2cdb04ea5872b0cb1a7821ad3` |

The 32 MiB Texts tablespace produced **one** matching 53100 error for an
18,906,179-byte upload. The response was an actionable 507. No partial
rows or files remained. Prior artwork and study history stayed readable.
Releasing the reserve allowed one 201 retry with all 24 chapters. The
short shared-local workload passed 84/84 requests. Both logical quota
checks returned 409 and recovered after cleanup. The 4 MiB media tmpfs
returned 507 with no partial import and a successful smaller retry.

On Docker Desktop 29.10.2, two importers and two readers completed all
300 requests in 180.01 seconds with zero errors, missed slots, restarts or
OOM kills. Each of six 30-second windows had five overlapping import pairs
and ten grades during imports. The same per-service limits and EPUB size
as the earlier workstation run applied.

| Operation | Requests | p50 / p95 / max (ms) |
| --- | ---: | ---: |
| EPUB import | 60 | 469 / 1,156 / 1,437 |
| Fetch due card | 120 | 32 / 187 / 1,156 |
| Grade | 120 | 32 / 203 / 531 |

Across 76 cgroup v1 samples per service, mean CPU as a percentage of one
guest core was 22.46 for API, 10.51 for PostgreSQL and 3.53 for nginx.
Sampled peak working sets were 310.79, 97.48 and 12.23 MiB respectively.
Both API and database reached their memory caps. The longest sample gap
was 7.61 seconds. Direct block I/O counters were unavailable. Allocated
media grew 569,434,112 bytes and database storage grew 19,337,216 bytes.
Deployment-host disk quotas and sustained latency remain unverified.

The nginx rehearsal initially failed because the temporary paths required
a missing parent directory. With the corrected test configuration the
published nginx image passed rotation, rejection of older and invalid
certificates, rollback and recovery after an interrupted swap. Live DNS
and ACME were not exercised. Offline tests cover rate-limited cleanup
with changed DNS data and lock retention after uncertain Docker failures.

Follow-up regressions covered a motion preference change during lookup
dismissal, focus on the offline retry button and locked stale artwork at
the start of an import. The local focused suites passed 26 server tests,
29 client tests, 14 capacity tests and 18 offline TLS tests. The
workstation image results above predate the client and server follow-ups.

### Workstation follow-up

On 21 December the restricted online pilot passed hostname and chain
verification in Windows, an independent Mozilla CA check, key matching and
served leaf comparison. Edge InPrivate showed **Set up the operator account**.
Only the dedicated browser mapped the name to loopback. Home, readiness
and online discovery returned 200. Missing protocol and wrong origin returned
409 and 403. The one-time DNS challenge was removed. Five offline tests
and an isolated nginx rehearsal passed replacement, wrong hostname/key,
untrusted chain, expiry ordering, rollback and recovery after interruption.
No live renewal or scheduled task was enabled.

On 20 December the sender subdomain passed DNS verification. A sending-only
credential scoped to that subdomain authenticated via STARTTLS with certificate
checks enabled. The operator confirmed receipt of a link-free test message.
A separate internal rehearsal with the published API and web digests rejected
a bad password and a different recipient, then delivered one verification
message after credential rotation.

The empty pilot requested one controlled operator email. HTTP 204 and one
pending enrollment were observed. The operator reported receiving the
message and reached the expired-link screen in the mapped browser
after the one-hour deadline. Resending within the same pending enrollment
produced one fresh grant. The operator confirmed sign-in. Read-only checks
found one verified operator, one consumed proof, one live session and no
open enrollments or grants. Issuance, redemption and learner access stayed
closed. The operator reset request was accepted with one live grant.
The operator confirmed the password change and rejection of a second
use of the link. Receipt of a separate password-change notification was
not independently confirmed.

Host recovery disabled the operator and revoked the remaining live
session. The operator used the new verification email and signed in again.
Read-only checks confirmed one enabled operator, two activated enrollments
for that operator, one live session, two revoked sessions and no outstanding
enrollments or grants. Invitation issuance, redemption and learner access
remained closed on that installation.

Two disposable installations used separate databases and browser profiles.
Each started with a synthetic operator and an internal mail sink before
switching to the single approved inbox. In the first, the recipient accepted
the invitation, verified the second message and signed in. Checks showed
one consumed invitation, one verified learner and one learner session.
In the second, the recipient confirmed the new address. The old session
was revoked and login and logout with the new address succeeded. Neither
fixture had outstanding grants. Both were removed. Replay denial for
invitations and delivery of the old-address alert were tested internally.
External delivery to the synthetic old address was blocked by design.
Keep public registration and production invitations closed.

The candidate fixes an inert word lookup sheet when the dialog and reader
shared a session boundary. The reader alone becomes inert while the dialog
is open. The guard still blocks both on session recheck. Production-build
shared-local Chromium passed **3/3**, including a touch-emulated protected
profile at 390×844 and 844×390. TXT import, tapping a word, saving its
translation, grading, locking, password unlock and reopening the translation
passed. The focused client regressions passed 15/15 with default timeouts
on the final run. Earlier cold runs exceeded a five-second timeout.

On PostgreSQL 18.7 a dedicated 32 MiB Texts tablespace reached zero free
blocks during an 18,906,179-byte illustrated EPUB import. The published
API returned 500 on SQLSTATE 53100. The rebuilt candidate returned an
actionable 507. Book, chapter, tag and link counts and the media path set
were unchanged. The previous artwork and review remained readable, peer
access was denied, and releasing the reserve allowed one 201 retry with
all 24 chapters. A fresh session saw both books and the original grade.
Seven upload transaction cases passed, including ambiguous commits.
The host disk and WAL were left outside the capped tablespace.

The sustained shared-local run on Docker Desktop 29.6.2 used the published
`73ac66b4` images with the CPU and RAM caps below. Two importers and two
readers completed **300/300 requests in 180 seconds**, with no missed
requests, restarts or OOM kills. All six 30-second windows had overlapping
imports and grades. There were 30 overlapping import pairs and 64 grades
during imports. New sessions recovered the last grades and peer book checks
passed.

| Operation | Requests | p50 / p95 / max (ms) |
| --- | ---: | ---: |
| Illustrated EPUB, 9,453,612 bytes each | 60 | 796 / 2,563 / 4,141 |
| Fetch due card | 120 | 46 / 484 / 1,078 |
| Grade | 120 | 63 / 265 / 672 |

| Container | Mean CPU (% of one guest core) | Sampled peak RAM / working set (MiB) | Memory limit hits |
| --- | ---: | ---: | ---: |
| API | 32.82 | 383.12 / 301.94 | 34,627 |
| PostgreSQL | 14.03 | 156.18 / 96.38 | 118 |
| nginx | 4.19 | 12.39 / 12.34 | 0 |

There were 66 cgroup v1 samples per service. The first run failed a timing
check comparing guest uptime to host time. An idle probe reproduced the
clock difference. The rerun bracketed samples separately on the host
(181.08–181.19 s) and guest (190.14–190.23 s). Request timing uses the
host clock, which agreed with UTC within 0.01 s. CPU uses guest counter
deltas and guest uptime. Direct block I/O counters were unavailable.
Allocated media grew 569,434,112 bytes, logical database size 2,228,224
bytes and allocated database storage 19,419,136 bytes. No sampled swap
was used. The API and database both reached their memory caps. Keep the
two-import maximum and avoid bulk imports during study on small hosts.
This run does not establish a supported user count or small-host latency.

[Staging 50815366315](https://github.com/semblable/Lingua_read2/actions/runs/50815366315)
at `a7193de4` stopped before image builds because React lint rejected
mutating the background through a context ref. Server, both browser shards,
production persistence and recovery passed. The follow-up uses an element
ID scoped to the guard. Local full lint passed with 38 existing warnings
and the rebuilt mobile touch regression passed.

### Concurrent EPUB and study measurements

On 20 December, two importers submitted six books each while two readers
fetched and graded 18 cards each. Every synthetic EPUB was 9,453,612 bytes
with 12 chapters and 12 raster images. API, PostgreSQL and nginx had CPU
caps of 0.85, 0.65 and 0.20 cores and RAM caps of 384, 160 and 64 MiB,
respectively, with combined memory and swap limits twice those values.
Only the measured workload is timed. Setup, validation and fault injection
are separate. The candidate had six overlapping import pairs and 12 grades
during imports.

| Host | Requests / errors / elapsed | Import p50 / p95 | Due p50 / p95 | Grade p50 / p95 | API / DB / web peak sampled RAM |
| --- | --- | --- | --- | --- | --- |
| Linux staging, `sha-79d673b`, 2 vCPUs, 952 MiB, Engine 29.1.3 | 84 / 0 / 48.00 s | 5,299 / 15,805 ms | 895 / 9,008 ms | 863 / 6,606 ms | 264.7 / 56.2 / 12.5 MiB |
| Docker Desktop candidate, 12 vCPUs, 15.6 GiB, Engine 29.6.2 | 84 / 0 / 17.14 s | 484 / 1,234 ms | 47 / 890 ms | 31 / 657 ms | 227.0 / 82.6 / 11.5 MiB |

Both added 113,893,376 allocated media bytes. Logical PostgreSQL growth
was 417,792 bytes on staging and 630,784 locally. Neither showed a container
OOM. Nine local Docker samples peaked at 84.5%, 16.1% and 6.9% of a core.
The 21 staging samples reported implausible peaks of 258%, 235% and 36%
against the caps. Treat staging CPU as inconclusive. During a later
overlapping fixture startup, vmstat showed 74–76% steal and the extra
startup timed out. The online fixture passed alone after making the
public nginx configuration readable by its unprivileged user. Run drills
serially and keep large imports outside study periods on this host.

The 512 MiB owner media check returned 409, a peer succeeded, then the
original owner succeeded after freeing space. On the candidate a sparse
10 GiB database marker blocked import without blocking review history.
A dedicated 4 MiB media filesystem produced real ENOSPC. The baseline
returned 500 and the candidate returned an actionable 507. Both left zero
partial books or files and accepted a smaller retry. These tests did not
fill the host disk or the physical PostgreSQL filesystem.

The [13 December 2026 staging baseline](https://github.com/semblable/Lingua_read2/actions/runs/49041812114)
passed at `7d4ea3ef24f845afd231e54c3216587a66cdad81` on `dev`. GitHub reported
success for the server, both Chromium shards, both existing app persistence
steps, image builds and staging deployment. This run predates the working
tree changes below. No production deployment or invitation change was made.

| 13 December check | Observed result |
| --- | --- |
| Release .NET suite with isolated PostgreSQL 18.7 and PostgreSQL 18 command-line tools | 2,513 passed, 0 failed, 0 skipped. Includes legacy tag preflight, local-to-online owner conversion, host operator recovery, credential races and two-reader next-day rollover in both modes. |
| .NET dependencies | After updating authentication, EF and cryptography packages to 10.0.16, the NuGet audit reported no known vulnerable packages in either project, including transitive dependencies. |
| Client | 2,628 tests passed across 152 files. Typecheck and production build passed. ESLint reported 38 warnings and no errors. |
| Docker Desktop engine 29.6.2, Playwright 1.65.1, Chromium 159.0.8154.6, nginx, API, PostgreSQL 18.7 | Two legacy offline tests, two shared-local tests and one online workflow passed. Only nginx published a loopback port locally. The HTTPS fixture published no ports. |
| Shared-local isolation | Two readers studied independently. Stale writes and upload prechecks were denied. Media HEAD, byte ranges and conditional requests distinguished the owner from a peer. Offline/reconnect and a blocked legacy queue retained the original owner boundary. |
| Internal HTTPS and mail | A disposable CA was trusted in Chromium and by the API. Mailpit required STARTTLS. An operator and two invited learners verified their addresses. A reset revoked its target, preserved a different signed-in reader and delivered confirmation. Suspension, reinstatement and re-login preserved study history. |
| Previous-release cutover | Docker builds from `1f2c416d` and the working tree exercised a real queued Chromium edit, migration, repeat start, rejected and successful CLI restore, interrupted conversion before and after the database commit, wrong checkpoint refusal and rollback with matching media, keys and a rotated JWT key. |
| Disaster recovery and nightly refresh | The marked web archive passed CLI recovery and in-app restore. PostgreSQL tests covered missing and separately recovered host records, matching keys, stale sessions and grants. The backup container passed retention, health monitoring and 21 refresh checks using local rclone storage, including database, media and host-record rollback. |

### Rehearsal images

The local [previous-release drill](../verification/README.md#previous-release-cutover)
reported these Docker image IDs. The builds were disposable. Record the final
commit and immutable registry digests separately before rollout.

| Source | API image ID (SHA-256) | Web image ID (SHA-256) |
| --- | --- | --- |
| `1f2c416d` | `e87196719a68b2e7dca7d3527b02ab34a5ea405bbbf3264400b2e6c920131e8c` | `22eca278bdb0f57c3af468fe0ddde0dd274bff4ad4dd6f49002bae4d34b21c18` |
| Working tree | `d79f1ad85abaeb401896631c2a326a6d0839bd6aedcf9646c969e5e354a4c737` | `59bc3a9faf7d54bd306e429292fa02e8e6e36e9b2eebbbe48dabf5a10b6edf6e` |

### Private staging rehearsal

On 13 December, a disposable PostgreSQL 18.7 copy ran on the staging host
with only a loopback interface. The API shared that namespace. No proxy,
refresh, reporting or backup job ran in the copy. External writes were
disabled. The running staging installation remained on `7d4ea3ef`.
The original API image ID was
`sha256:e9c08fa36d42fd308e54053726830ecf0ff319b5a4f2a88a8aa682dc9d5c8c42`.
The rehearsal mounted the candidate API output over that runtime.
The SHA-256 of `LinguaReadApi.dll` was
`0e1bbce21367c2152fb0ae077647b03eafef026a5ce7beb86858e87b1143a150`.

The staging database already had the account migration. A logical dump,
the installation record, key ring and all four media directories stayed on
the host. PostgreSQL reported no changes to user tables during capture.
The source was online, so production cutover still requires a write freeze
and a separate configuration checkpoint. The isolated restore matched the
database totals and all 279 file checksums. Legacy local access passed and
the settings API reported the expected protected credentials. Shared-local
conversion retained the owner ID, library and study totals and encrypted
settings while rotating the installation generation.

The converted owner could sign in and read languages and settings. Learner
management and both instance backup and restore routes returned 403.
In each of four batches two new profiles imported
102,500-byte TXT files while a third graded a card. Peer reads returned 404
and the review receipt persisted. Times below are seconds measured by curl
inside the API container. Batch time includes starting three Docker clients.

| Batch | First import | Second import | Review | Batch time |
| --- | ---: | ---: | ---: | ---: |
| First | 1.891 | 1.884 | 4.314 | 6.399 |
| Warm 1 | 0.943 | 0.904 | 0.745 | 2.500 |
| Warm 2 | 0.508 | 0.505 | 0.297 | 1.701 |
| Warm 3 | 0.296 | 0.312 | 0.225 | 1.712 |

All 12 measured requests succeeded. The database grew by about 432 KiB
including setup. The Linux x86-64 host had two vCPUs, 952 MiB RAM, 2,047 MiB
swap, swappiness 10, and 28 GiB free on a 48 GiB disk during the drill.
Docker Engine 29.1.3 ran alongside the regular staging services. The clone
had CPU limits of 0.85 for the API and 0.65 for PostgreSQL, memory limits of
256 and 160 MiB and combined memory and swap limits of 512 and 320 MiB.
Lifetime cgroup peaks were approximately 222 and 160 MiB, including database
restore. Neither container reported an OOM kill. Keep the two-import cap.
The first review took over four seconds and the database reached its memory
limit. Test larger EPUBs, sustained activity and disk quotas before estimating
supported concurrency.

For rollback, the API was stopped and the original logical dump restored in
one transaction on the isolated copy. The original host record was restored
and every key and media file checked again. The database returned to the
original totals and zero profiles. The original staging API image ran
`host revoke-all` and restarted with a new legacy JWT key. Its generation
changed, readiness passed and protected settings remained readable.
The private copy and checkpoint were removed. The original staging API and
database stayed healthy in legacy mode with nightly refresh enabled.

### Second-device check

After removing the private copy, a fresh synthetic shared-local installation
ran on the Linux staging host. Only nginx published a host port, bound to
`127.0.0.1`. The app and zero-profile picker returned 200 locally and an
anonymous media request returned 401. From a separate Windows machine the
app, picker, status and media requests all timed out without an HTTP response.
The host firewall may also have contributed. A separate Docker client that
could reach nginx directly received 403 on the picker, status and media
routes. The API trusted only the synthetic proxy network and one bridge
gateway address. The temporary containers, networks and volumes were removed.
Repeat the check on the intended workstation and LAN after any bridge,
firewall or publishing change.

### Staging Drive recovery

The latest staging database archive retrieved from the staging Drive folder
matched the server's copy byte-for-byte. The candidate ran
`host recover-installation` on that archive with an empty database, no host
record and no external network. The replacement record matched the expected
staging installation and owner. Counts of users, books, texts, words, review
logs and settings matched the archived tables. The installation generation
changed, no grant remained open and the temporary validation database was
gone. This test covered a database-only backup. The separate private rehearsal
covered the key ring and all four media volumes. No production backup was
downloaded. After cleanup, Docker reported no remaining containers, volumes
or networks for any of the three drills. The original staging API, nginx and
PostgreSQL containers were healthy and the backup service was running.

### Post-38a64195 independent review verification (2026-12-19 / 2026-12-20)

The following local verification ran against the post-`1e5c5530` follow-up
working tree on `dev` (fixing the Staging run `50550700832` FD-9 lock leak in
`backup/backup.sh` and all 12 findings, 6 weak tests and 6 doc inaccuracies
from the independent post-fix review) using isolated disposable Docker
environments and synthetic fixtures only. The final staging result is
recorded in the [Phase 4 matrix](#phase-4-release-matrix). No production deployment, `main` change or invitation change
was made.

| 19–20 December check | Observed result |
| --- | --- |
| Release `.NET` suite with disposable PostgreSQL 18.7 (`studycheck`) and PG 18 CLI tools | 2,586 passed, 0 failed, 0 skipped in a single clean full run (0 build warnings/errors; 2 m 33 s). |
| .NET dependency audit (`LinguaReadApi` and `LinguaReadApi.Tests`, `--vulnerable --include-transitive`) | No vulnerable packages reported in either project (verified prior to the test-only follow-up; dependencies unchanged). |
| Client (`typecheck`, `lint`, `test -- --run`, `build`, `verify-build`, `verify-notices`) | `tsc` passed, ESLint 0 errors / 38 warnings, Vitest 154/154 files and 2,657/2,657 tests passed, production build and postbuild checks passed (405 static assets, 8,832 KiB, 15 notices). |
| Config, backup, deploy guard, refresh and shell checks | `verification/local_mode_config.py` passed; `shellcheck -S warning` reported 0 warnings on touched scripts; `backup/test/backup.test.sh` 74/74 ok (`all checks passed`, including immediate SIGTERM lock release and `health-watch`); `verification/deploy_guards.py` 26/26 ok; `backup/test/refresh.test.sh` 33/33 ok against isolated PostgreSQL 18.7. |
| Docker Chromium `npm run test:app` (Engine 29.6.2, Playwright 1.65.1, Chromium 159.0.8154.6) | `legacy`: 2/2 passed (14.3s). `shared-local`: 2/2 passed (16.9s). `online`: 1/1 passed (1.8m). |
| Isolated restore & cutover drills | `verification/restore.py` passed (offline recovery and in-app restore). `verification/cutover.py` passed (migration, staged restore, interrupted conversion, browser isolation and rollback). |

Local disposable `verification/cutover.py` image IDs for the follow-up run:

| Source | API image ID (SHA-256) | Web image ID (SHA-256) |
| --- | --- | --- |
| `1f2c416d` | `1aae1efae0b448b2b0b697d25eaa95136e3e17c254d5d1c06c6e3d70c99cbf98` | `1adea272a527ba0f8a1f095185998ea025177984a25bb84a54de4b673533e89d` |
| Follow-up working tree | `8483d31a62d30b9006e1abe35f96fbe133496b7244f7e44a945daad76a09bf4a` | `4272853d7df165aed54f2763738c797850b0a473eec2de89e9995c98b03e6703` |

Open release gates remain unchanged: trusted HTTPS certificate verification and
controlled external SMTP delivery/next-day study for `online`, target
workstation LAN-denial verification for `shared-local`, and the production
environment/workflow records and physical-phone checks below.

### Online release

Staging's existing HTTPS endpoint failed local certificate verification.
There was no configured SMTP sender. Keep the online gate open until a
restricted site passes certificate verification and a controlled external
inbox receives enrollment and password-reset mail. Repeat study the following
day on that site. The production environment record below remains separate.

## Environment record

| Field | Recorded value |
| --- | --- |
| Test date and tester | Pending |
| App commit and immutable image tags | Pending |
| Instance model / CPU architecture / vCPUs | Pending |
| RAM / disk type, size, free space | Pending |
| OS / kernel / Docker / Compose versions | Pending |
| Swap size and configuration / swappiness | Pending |
| PostgreSQL shared_buffers / effective_cache_size | Pending |
| Container memory and memory+swap limits | Pending |
| Build performed on host or prebuilt images | Pending |
| Concurrent users and background jobs | Pending |

The Compose defaults tune PostgreSQL for roughly 4 GB hosts. That is a configuration
default, not a measured minimum requirement. Record any overrides used on a smaller
machine, including `POSTGRES_SHARED_BUFFERS`, `POSTGRES_EFFECTIVE_CACHE_SIZE`, and
`API_MEMSWAP_LIMIT` when the production overlay is used. Do not invent values for
the existing small installation.

On the Linux host, these read-only commands can help collect a private record:

```sh
uname -m
lscpu
free -m
swapon --show --bytes
sysctl vm.swappiness
df -h
docker version --format '{{.Server.Version}}'
docker compose version
git rev-parse HEAD
docker compose stats --no-stream
```

Run `docker compose stats` and `vmstat 1` in separate terminals during an import or
playback session, stopping with Ctrl+C. Record sampling interval and observed
peaks; sampled peaks can miss short spikes. `effective_cache_size` is a planner
hint, not allocated memory. Avoid publishing `docker inspect`, environment dumps,
or full Compose config output because they can include secrets.

## Representative workflow record

| Scenario | Inputs and method | Result |
| --- | --- | --- |
| Idle after startup | Wait duration; container/host memory, swap used, CPU | Pending |
| Import one EPUB | Rights/source, bytes, word/chapter count; elapsed time; sampled peak memory/swap; errors | Pending |
| Open/interact with lesson | Words/characters, warm/cold cache, device/browser, measured timing or clearly labeled subjective observation | Pending |
| Play and seek audio | Rights/source, bytes/duration/codec, network, device/browser, buffering/seeking observations | Pending |
| Restore isolated backup | App/DB versions, database+media+keys restored, volume/port isolation, integrations disabled, verification steps | Pending |

Report failures and stalls as well as successful results. A suitable resulting
claim is: “This setup works for my personal library and these recorded tasks.”
Swap is part of the configuration and may affect responsiveness.

## Browser checks at phone-sized viewports

Completed on 2026-10-28 against the locally built production static demo at the
project base `/Lingua_read2/`, using desktop Chromium in the in-app browser.
The checkout was based on `f01e2745` with local release-preparation changes.
The tool changed viewport dimensions; it did not run a mobile OS/browser engine,
inject real touch events, or measure a physical phone's performance.

| Requested viewport (CSS px) | Showcase | Spanish reader | English audio transcript |
| --- | --- | --- | --- |
| 320 × 568 | No horizontal overflow | No horizontal overflow | No horizontal overflow |
| 360 × 800 | No horizontal overflow | No horizontal overflow | No horizontal overflow |
| 390 × 844 | No horizontal overflow | No horizontal overflow | No horizontal overflow |
| 430 × 932 | No horizontal overflow | No horizontal overflow | No horizontal overflow |
| 844 × 390 (landscape) | No horizontal overflow | No horizontal overflow | No horizontal overflow |

The overflow check compared rendered document `scrollWidth` with `clientWidth`.
Desktop scrollbars consumed 15 pixels in most cases; this is browser layout
evidence, not a named phone certification or a guarantee about every element.

Interactions checked with browser mouse/click input:

- At 390 pixels, the embedded Spanish reader opened the word drawer, changed
  `río` from Learning to Known, and mined a sentence with the saved count changing
  to one. Phrase extension worked; an unsupported phrase returned the expected
  local prepared-response error.
- At 320 pixels, full-screen lookup and **+ Prev word** selected the prepared
  phrase `al río`, showed “to the river,” and saved it as New. Clicking outside
  dismissed the drawer. Lesson controls/menu opened and closed; sentence mode
  displayed the prepared sentence translation. Reset completed.
- At 390 pixels, audio loaded the bundled 36.43-second sample. Play/pause changed
  the actual media state; speed changed from 1.00× to 1.05×. Clicking transcript
  punctuation sought from 26 seconds to the first cue at zero; the +10-second
  control also advanced playback position. Direct hash-link reload loaded the
  reader and bundled audio again. Highlighting and layout were visually inspected.
- Portrait/landscape layouts were inspected, and the temporary viewport override
  was cleared after testing.

Evidence: [embedded reader screenshot](images/mobile-reader-check.jpg),
[audio screenshot](images/mobile-audio-check.jpg), and
[landscape screenshot](images/mobile-landscape-check.jpg).
See [screenshot provenance](images/README.md) for caption licensing.

Remaining: real touch selection/scroll conflicts, iOS Safari and Android browser
behavior, virtual keyboard and browser-chrome effects, background/lock-screen
audio, hardware/network performance, and the installed app's login/import/review/
offline workflow. Browser viewport checks do not complete those items.

## Physical-phone check

Run on an actual phone against the reviewed demo and, separately, the full app.
A narrow desktop viewport does not complete this gate.

- [ ] Record phone model, OS/browser versions, app commit/demo URL, and network.
- [ ] Portrait/landscape: navigation, text, tooltips, and controls remain reachable.
- [ ] Tap a word, change its status, select a phrase using touch, save a sentence.
- [ ] Close tooltips/settings; scroll without accidental selection or blocked controls.
- [ ] Play/pause audio, seek through cues, change playback speed, confirm highlighting.
- [ ] Reload/direct-link to both demo samples and reset temporary data.
- [ ] Full app: sign in, reopen a lesson, verify progress, review a card.
- [ ] Record any unsupported gestures or browser behavior explicitly.

On 21 December 2026 the operator reported that the [public demo](https://semblable.github.io/Lingua_read2/)
worked on a Motorola Edge 50 Fusion. The report did not include per-step
results, OS and browser versions, network or the deployed demo revision.
Keep individual checks open until recorded, especially full-app sign-in,
progress persistence and review. The loopback-only LAN denial test remains
separate.
