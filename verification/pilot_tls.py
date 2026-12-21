"""Offline Certbot hook tests and a real nginx certificate swap/rollback rehearsal."""
import argparse
import json
from pathlib import Path
import ssl
import sys
import tempfile
import time
import unittest
from unittest.mock import Mock, patch
import uuid

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "ops" / "pilot_tls"))
import dns_hook
import renew

HOST = "pilot.example.test"
ZONE = "synthetic.dedyn.io"
PROOF = "a" * 43


class Hooks(unittest.TestCase):
    def setUp(self):
        self.api = dns_hook.Challenge(HOST, ZONE, "synthetic")
        self.api.http = Mock()

    def test_require_exact_alias_on_both_resolvers(self):
        self.api.http.get.side_effect = [
            Mock(status_code=200, json=lambda: {"Status": 0, "Answer": [
                {"name": self.api.source + ".", "type": 5, "data": self.api.target + "."}]}),
            Mock(status_code=200, json=lambda: {"Status": 0, "Answer": []})]
        with self.assertRaises(RuntimeError):
            self.api.publish(PROOF)
        for call in self.api.http.get.call_args_list:
            self.assertNotIn("Authorization", call.kwargs["headers"])
        self.api.http.post.assert_not_called()

    def test_cleanup_refuses_a_second_record(self):
        self.api.http.get.return_value = Mock(status_code=200, json=lambda: {"records": ['"' + PROOF + '"', '"other"']})
        with self.assertRaises(RuntimeError):
            self.api.cleanup(PROOF)
        self.api.http.delete.assert_not_called()

    def test_create_and_remove_only_the_target(self):
        self.api.visible = Mock(return_value=True)
        self.api.http.post.return_value.status_code = 201
        self.api.publish(PROOF)
        post = self.api.http.post.call_args
        self.assertEqual(post.args[0], f"https://desec.io/api/v1/domains/{ZONE}/rrsets/")
        self.assertEqual(post.kwargs["json"], {"type": "TXT", "subname": "_acme-challenge", "ttl": 900,
                                                "records": ['"' + PROOF + '"']})
        self.assertFalse(post.kwargs["allow_redirects"])
        self.api.http.get.return_value = Mock(status_code=200, json=lambda: post.kwargs["json"])
        self.api.http.delete.return_value.status_code = 204
        self.api.cleanup(PROOF)
        self.assertEqual(self.api.http.delete.call_args.args[0], post.args[0] + "_acme-challenge/TXT/")

    def test_staging_never_mounts_live_volume_or_tls(self):
        volume = renew.PROJECT + "-acme-fixture"
        with tempfile.TemporaryDirectory() as tmp, patch.object(renew, "docker") as docker:
            root = Path(tmp).resolve()
            (root / "desec-token").write_text("synthetic")
            docker.return_value = volume + "-staging"
            renew.acme(root, HOST, volume, ZONE)
            commands = [call.args for call in docker.call_args_list]
            self.assertEqual(len([c for c in commands if renew.STAGING in c]), 1)
            for args in commands:
                self.assertNotIn(renew.LIVE, args)
                self.assertNotIn("src=" + volume + ",", str(args))
                self.assertNotIn("dst=/out", str(args))
                self.assertNotIn("renew", args)

    def test_disabled_means_no_order(self):
        with tempfile.TemporaryDirectory() as tmp, patch.object(renew, "target"), patch.object(renew, "acme") as issue:
            root = Path(tmp)
            (root / "pilot-tls.json").write_text(json.dumps({
                "host": HOST, "volume": renew.PROJECT + "-acme-fixture", "nginx": "test", "zone": ZONE,
            }))
            with self.assertRaisesRegex(RuntimeError, "disabled"):
                renew.run(root, "renew")
            issue.assert_not_called()


ISSUE = r"""
set -eu
cd /out
openssl req -x509 -newkey rsa:2048 -nodes -days 10 -subj /CN=fixture \
  -addext basicConstraints=critical,CA:TRUE -keyout /tmp/ca.key -out ca.pem 2>/dev/null
issue() {
  mkdir "$1"
  openssl req -new -newkey rsa:2048 -nodes -subj "/CN=$2" \
    -keyout "$1/privkey.pem" -out /tmp/leaf.csr 2>/dev/null
  printf 'subjectAltName=DNS:%s\nextendedKeyUsage=serverAuth\n' "$2" >/tmp/leaf.ext
  openssl x509 -req -in /tmp/leaf.csr -days "$3" -CA ca.pem -CAkey /tmp/ca.key \
    -extfile /tmp/leaf.ext -out "$1/fullchain.pem"
  chmod 644 "$1/privkey.pem"
}
issue tls pilot.example.test 2
issue next pilot.example.test 4
issue other other.example.test 5
issue failed pilot.example.test 6
"""
NGINX = """
pid /tmp/nginx.pid;
events {}
http {
    server {
        listen 8443 ssl;
        ssl_certificate /etc/nginx/certs/fullchain.pem;
        ssl_certificate_key /etc/nginx/certs/privkey.pem;
        location = /api/Health/ready { return 200 '{"status":"ready","database":true}'; }
        location = /api/auth/status { return 200 '{"accountMode":"online","isAuthenticated":false}'; }
    }
}
"""


def rehearsal(web_image):
    docker = renew.docker
    with tempfile.TemporaryDirectory(prefix="lr-tls-test-") as tmp:
        root = Path(tmp).resolve()
        docker("run", "--rm", "--pull", "never", "--network", "none", "-v", f"{root}:/out",
               "--entrypoint", "sh", "postgres:18.7", "-c", ISSUE)
        conf = root / "nginx.conf"
        conf.write_text(NGINX)
        name = "linguaread-tls-test-" + uuid.uuid4().hex[:12]
        container = docker("run", "--rm", "--pull", "never", "--name", name, "-d", "-p", "127.0.0.1::8443",
                           "-v", f"{root / 'tls'}:/etc/nginx/certs:ro", "-v", f"{conf}:/etc/nginx/nginx.conf:ro",
                           "--entrypoint", "nginx", web_image, "-g", "daemon off;")
        try:
            binding = docker("port", container, "8443/tcp")
            renew.require(binding.startswith("127.0.0.1:"), "Unexpected publication")
            trust = ssl.create_default_context(cafile=str(root / "ca.pem"))
            site = renew.Deployment(root, HOST, int(binding.split(":")[1]), container, trust)
            test = unittest.TestCase()
            for _ in range(30):
                try:
                    site.verify()
                    break
                except OSError:
                    time.sleep(.25)
            site.verify()
            with test.assertRaises(ssl.SSLError):
                site.install(root / "other")
            with test.assertRaises(ssl.SSLError):
                renew.validate(root / "next", HOST, ssl.create_default_context(cafile=renew.certifi.where()))
            invalid = root / "invalid"
            invalid.mkdir()
            (invalid / renew.FILES[0]).write_bytes((root / "next" / renew.FILES[0]).read_bytes())
            (invalid / renew.FILES[1]).write_bytes((site.tls / renew.FILES[1]).read_bytes())
            with test.assertRaises(ssl.SSLError):
                site.install(invalid)
            test.assertTrue(site.install(root / "next"))
            test.assertFalse(site.install(root / "next"))
            with test.assertRaisesRegex(RuntimeError, "older"):
                site.install(site.backup)
            good = renew.leaf(site.tls)
            verify = site.verify

            def fail_after_reload():
                if renew.leaf(site.tls) != good:
                    raise ValueError("synthetic health failure")
                verify()

            with patch.object(site, "verify", fail_after_reload), test.assertRaisesRegex(ValueError, "synthetic"):
                site.install(root / "failed")
            test.assertEqual(renew.leaf(site.tls), good)
            test.assertFalse(site.pending.exists())
            site.verify()
            # Simulate interruption between the two file replacements.
            site.pending.touch()
            renew.replace(site.tls / "privkey.pem", (root / "failed" / "privkey.pem").read_bytes())
            site.restore()
            site.verify()
            print("Passed nginx TLS reload, same/older/wrong host/key/trust, rollback and interrupted swap")
        finally:
            docker("stop", "--time", "5", container)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--web-image", help="Also rehearse nginx reload using a cached web image")
    args = parser.parse_args()
    unittest.main(argv=[sys.argv[0]], exit=False).result.wasSuccessful() or sys.exit(1)
    if args.web_image:
        rehearsal(args.web_image)
