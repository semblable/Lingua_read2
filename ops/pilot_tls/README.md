# Opt-in TLS renewal for the single-inbox pilot

This helper is for the Windows Docker Desktop pilot on loopback. Keep the
existing certificate and Certbot lineage. It is independent of staging,
the production site and the deployment workflow. Installing these files
does not enable a timer or place an order.

## Permission and DNS scope

Get the operator's approval for persistent delegation, the credential and
a staging order. A separate approval is required for live renewal and
scheduling. Keep the token and the ACME account away from the application.

1. Create a dedicated free [deSEC](https://desec.io/) account with an unused
   `<label>.dedyn.io` zone. Choose a lower-case label of 2 to 63 characters.
   Use [token policies](https://desec.readthedocs.io/en/latest/auth/tokens.html#token-scoping-policies)
   to deny all writes by default and allow only the TXT RRset at subname
   `_acme-challenge` within this one zone. Clear domain creation, deletion
   and token management permissions. Check both policies and permissions
   in the dashboard. Use an account with no unrelated zones because tokens
   can read all zones on their account.
2. Record the original DNS entries. Confirm both the source and target
   challenge names are unused. At the registrar add only the CNAME from
   `_acme-challenge.pilot.example.org.` to
   `_acme-challenge.<label>.dedyn.io.` with the actual domain and label.
   Verify the exact answer at every authoritative server. Leave web, mail
   and public routing unchanged. No registrar API credential is required.
3. [DNS-01 delegation](https://letsencrypt.org/docs/challenge-types/#dns-01-challenge)
   permits the DNS operator or anyone with write access to the target to
   validate both the pilot name and its wildcard. Use one writer. Never
   point other aliases at this target. The helper requests only the exact
   pilot name. It checks the public CNAME and TXT via Google and Cloudflare
   over HTTPS, creates a fresh RRset and refuses to delete unexpected data.
   On an ambiguous operation stop and reconcile the provider's records
   before retrying. Do not remove any unrelated answers.

## Prepare and rehearse

Use a private directory outside the repository, writable and readable only
by the operator and system administrators. Keep the existing `tls` directory
mounted read-only on the pilot nginx. Place the restricted token in
`desec-token` beside `tls` and the following values in `pilot-tls.json`.
Replace the placeholders with the actual operator-reviewed values. The
script requires the existing mail pilot Compose project, named ACME
volume, reviewed nginx digest and sole 127.0.0.1 port 18443.

```json
{
  "host": "pilot.example.org",
  "volume": "linguaread-mail-pilot-acme-<revision>",
  "zone": "<label>.dedyn.io",
  "nginx": "ghcr.io/semblable/lingua-read-nginx@sha256:<digest>",
  "enable_live": false
}
```

Use a reviewed copy of both scripts outside the mutable checkout for
operations. Use Python 3.12 with a current `certifi` bundle and the pinned
Certbot image already available locally. Check from the scripts directory
with `python -I -B renew.py check <private-directory>`. This validates the
mounted certificate, host and key with a local TLS handshake and compares
the served leaf, readiness and unauthenticated account status. It never
orders or reloads. Run the separate [offline rehearsal](../../verification/README.md#pilot-certificate-rehearsal)
before a real DNS operation.

After approval run `python -I -B renew.py rehearse <private-directory>`.
This uses Let's Encrypt staging with its own account and a separate
`-staging` volume. Staging certificates stay there. Verify the TXT is
removed, the CNAME remains correct and the live leaf has not changed.
The staging account uses no email address. Review the current CA terms
before registration. A failed hook or a remaining `.pilot-dns-pending`
marker requires inspection. Never share raw client logs, key material
or verification links.

## Live operation after separate approval

Require a successful staging rehearsal and rollback test first. Set
`enable_live` to true only with approval. Run `python -I -B renew.py renew
<private-directory>` as the operator. [Certbot renew](https://eff-certbot.readthedocs.io/en/stable/using.html#renewing-certificates)
checks the named lineage, overriding the old interactive DNS hooks. There
is no force-renewal option. The helper reconciles a previously issued pair
even when no order is due. It validates the exact SAN, validity, chain and
key, saves the previous pair outside the mount, replaces the two files
under a recovery marker, tests nginx configuration, reloads just that
container and rechecks the exact served certificate and both endpoints.
A failed deployment restores the backup and reloads. If interrupted,
preserve `previous-tls` and `tls-deploy-pending`. A Docker client failure
can leave a job active. Confirm the preflight, renewal and copy containers
and their launching process have stopped before removing a stale
`tls-operation.lock`. Check the pending DNS marker and the exact TXT
contents first. The cleanup hook rechecks the record after rate limits,
but checking and deleting are separate requests. Keep a single writer.
The next approved live invocation repairs an interrupted swap first.
If nginx cannot start, restore both known-good files offline and recheck
the configuration before starting the pilot. Expired or untrusted current
certificates require supervised recovery.

If scheduling is approved, use a current-user task with absolute paths,
no stored password or elevation, two daily triggers and catch-up at logon
or after a missed start. Prevent parallel runs. Retry after Docker starts,
without starting a paused pilot automatically. Report nonzero exits through
a local alert and monitor expiry separately, including when the PC sleeps
or is offline. Investigate missed checks and failures well before expiry.
The script itself returns an exit code and has no built-in alert transport.

To retire or move, disable the task and live flag first. Remove only the
old challenge CNAME and verify removal and cache expiry before relinquishing
the delegated zone. Revoke its dedicated token, retain the private account
volume securely and retire old keys under the operator's retention policy.
Provision the new hostname and sender independently. Revoke pending links
and reissue them with the new origin before retiring the old domain.
