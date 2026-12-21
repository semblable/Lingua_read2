"""Certbot DNS-01 hook for a dedicated deSEC TXT record. Runs inside Certbot."""
import os
from pathlib import Path
import re
import sys
import time

import requests


class Challenge:
    def __init__(self, host, zone, secret):
        if not re.fullmatch(r"[a-z0-9][a-z0-9-]{0,61}[a-z0-9]\.dedyn\.io", zone):
            raise ValueError("Invalid delegation zone")
        if not re.fullmatch(r"[A-Za-z0-9_-]+", secret):
            raise ValueError("Invalid token format")
        self.source = "_acme-challenge." + host
        self.target = "_acme-challenge." + zone
        self.api = "https://desec.io/api/v1/domains/" + zone + "/rrsets/"
        self.record = self.api + "_acme-challenge/TXT/"
        self.http = requests.Session()
        self.http.trust_env = False
        self.auth = {"Authorization": "Token " + secret}

    def dns(self, resolver, kind):
        response = self.http.get(resolver, params={"name": self.source, "type": kind},
                                 headers={"Accept": "application/dns-json"}, timeout=12, allow_redirects=False)
        if response.status_code != 200:
            return set()
        answer = response.json()
        if answer.get("Status") != 0:
            return set()
        return {(r["name"].lower().rstrip("."), r["type"], r["data"].rstrip("."))
                for r in answer.get("Answer", [])}

    def visible(self, proof=None):
        for resolver in ("https://dns.google/resolve", "https://cloudflare-dns.com/dns-query"):
            records = self.dns(resolver, "TXT" if proof else "CNAME")
            if (self.source, 5, self.target) not in records:
                return False
            if proof and (self.target, 16, '"' + proof + '"') not in records:
                return False
        return True

    def records(self):
        response = self.http.get(self.record, headers=self.auth, timeout=15, allow_redirects=False)
        if response.status_code == 404:
            return None
        if response.status_code != 200:
            raise RuntimeError("Cannot check existing DNS data")
        return response.json()["records"]

    def cleanup(self, proof):
        current = self.records()
        if current is None:
            return
        if current != ['"' + proof + '"']:
            raise RuntimeError("Unknown DNS contents. Refusing deletion")
        response = self.http.delete(self.record, headers=self.auth, timeout=15, allow_redirects=False)
        if response.status_code != 204:
            raise RuntimeError("Challenge cleanup failed")

    def publish(self, proof):
        if not self.visible():
            raise RuntimeError("Delegation not confirmed")
        # POST is create-only. Never patch, replace or append to an occupied name.
        body = {"subname": "_acme-challenge", "type": "TXT", "ttl": 900, "records": ['"' + proof + '"']}
        response = self.http.post(self.api, json=body, headers=self.auth, timeout=15, allow_redirects=False)
        if response.status_code != 201:
            raise RuntimeError("Challenge creation failed")
        deadline = time.monotonic() + 1200
        while time.monotonic() < deadline:
            if self.visible(proof):
                return
            time.sleep(20)
        raise RuntimeError("Challenge propagation timed out")


def main(action):
    host = os.environ["PILOT_HOST"]
    api = Challenge(host, os.environ["PILOT_ZONE"], Path("/run/secrets/desec").read_text().strip())
    if action == "preflight":
        if not api.visible() or api.records() is not None:
            raise RuntimeError("Expected an unused, dedicated delegation")
        return
    proof = os.environ["CERTBOT_VALIDATION"]
    if (os.environ["CERTBOT_IDENTIFIER"] != host or os.environ["CERTBOT_ALL_IDENTIFIERS"] != host
            or os.environ["CERTBOT_REMAINING_CHALLENGES"] != "0"
            or not re.fullmatch(r"[a-zA-Z0-9_-]{43}", proof)):
        raise ValueError("Unexpected challenge scope")
    # Certbot can succeed even when a cleanup hook fails. Persist the pending
    # state in its own volume and fail closed until the exact TXT is gone.
    pending = Path("/etc/letsencrypt/.pilot-dns-pending")
    if action == "auth":
        if api.records() is not None:
            raise RuntimeError("Expected an empty challenge record")
        with pending.open("x") as f:
            f.write(proof)
        try:
            api.publish(proof)
        except Exception:
            api.cleanup(proof)
            pending.unlink()
            raise
    elif action == "cleanup" and pending.is_file() and pending.read_text() == proof:
        api.cleanup(proof)
        pending.unlink()
    else:
        raise RuntimeError("No matching challenge")


if __name__ == "__main__":
    try:
        main(sys.argv[1])
    except Exception:
        sys.exit("DNS validation or cleanup failed. Check the dedicated challenge record.")
