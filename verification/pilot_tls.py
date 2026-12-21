"""Offline Certbot hook tests and a real nginx certificate swap/rollback rehearsal."""
import argparse
import json
import os
from pathlib import Path
import ssl
import subprocess
import sys
import tempfile
import time
import unittest
from unittest.mock import Mock, patch
import uuid

import requests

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

    def test_dns_recovers_from_timeout_and_bad_json_and_checks_case(self):
        mixed_proof = "AbCdEf" + "g" * 37
        bad_json = Mock(status_code=200)
        bad_json.json.side_effect = ValueError("invalid json")
        self.api.http.get.side_effect = [
            # Initial delegation check (mixed-case CNAME accepted)
            Mock(status_code=200, json=lambda: {"Status": 0, "Answer": [
                {"name": self.api.source.upper() + ".", "type": 5, "data": self.api.target.upper() + "."}]}),
            Mock(status_code=200, json=lambda: {"Status": 0, "Answer": [
                {"name": self.api.source + ".", "type": 5, "data": self.api.target + "."}]}),
            # Poll 1: transient timeout
            requests.Timeout("slow"),
            # Poll 2: malformed JSON
            bad_json,
            # Poll 3: case-mismatched TXT rejected (both resolvers needed, fails on first)
            Mock(status_code=200, json=lambda: {"Status": 0, "Answer": [
                {"name": self.api.source + ".", "type": 5, "data": self.api.target + "."},
                {"name": self.api.target + ".", "type": 16, "data": '"' + mixed_proof.lower() + '"'}]}),
            # Poll 4: malformed entries ignored, valid mixed-case CNAME + exact TXT accepted on both resolvers
            Mock(status_code=200, json=lambda: {"Status": 0, "Answer": [
                "not-a-dict",
                {"name": self.api.source + ".", "type": True, "data": "bad"},
                {"name": self.api.source + ".", "type": 5, "data": self.api.target.upper() + "."},
                {"name": self.api.target + ".", "type": 16, "data": '"' + mixed_proof + '"'}]}),
            Mock(status_code=200, json=lambda: {"Status": 0, "Answer": [
                {"name": self.api.source + ".", "type": 5, "data": self.api.target + "."},
                {"name": self.api.target + ".", "type": 16, "data": '"' + mixed_proof + '"'}]}),
        ]
        self.api.http.post.return_value.status_code = 201
        with patch.object(dns_hook.time, "sleep") as sleep:
            self.api.publish(mixed_proof)
        self.assertEqual(sleep.call_count, 3)
        self.api.http.delete.assert_not_called()

    def test_dns_non_dict_and_non_list_answer_return_empty(self):
        self.api.http.get.side_effect = [
            Mock(status_code=200, json=lambda: ["unexpected"]),
            Mock(status_code=200, json=lambda: {"Status": 0, "Answer": "not-a-list"}),
            Mock(status_code=200, json=lambda: {"Status": 2, "Answer": []}),
            Mock(status_code=503),
        ]
        for _ in range(4):
            self.assertEqual(self.api.dns("https://dns.google/resolve", "CNAME"), set())

    def test_cleanup_rechecks_txt_after_rate_limit(self):
        for replacement in (Mock(status_code=404), Mock(status_code=200, json=lambda: {"records": ['"other"']})):
            self.api.http.reset_mock()
            self.api.http.get.side_effect = [
                Mock(status_code=200, json=lambda: {"records": ['"' + PROOF + '"']}), replacement]
            self.api.http.delete.return_value = Mock(status_code=429, headers={})
            with patch.object(dns_hook.time, "sleep"):
                if replacement.status_code == 404:
                    self.api.cleanup(PROOF)
                else:
                    with self.assertRaisesRegex(RuntimeError, "Refusing deletion"):
                        self.api.cleanup(PROOF)
            self.api.http.delete.assert_called_once()

    def test_records_and_cleanup_retry_429_and_validate_json_shape(self):
        self.api.http.get.side_effect = [
            Mock(status_code=429, headers={"Retry-After": "0"}),
            Mock(status_code=429, headers={"Retry-After": "99"}),
            Mock(status_code=200, json=lambda: {"records": ['"' + PROOF + '"']}),
            Mock(status_code=200, json=lambda: {"records": ['"' + PROOF + '"']}),
        ]
        self.api.http.delete.side_effect = [
            Mock(status_code=429, headers={"Retry-After": "invalid"}),
            Mock(status_code=204),
        ]
        with patch.object(dns_hook.time, "sleep") as sleep:
            self.api.cleanup(PROOF)
        self.assertEqual([c.args[0] for c in sleep.call_args_list], [1, 10, 2])

        # Exhausted 429s fail closed.
        self.api.http.get.side_effect = [
            Mock(status_code=429, headers={"Retry-After": "5"}),
            Mock(status_code=429, headers={"Retry-After": "-3"}),
            Mock(status_code=429, headers={}),
        ]
        with patch.object(dns_hook.time, "sleep") as sleep, self.assertRaisesRegex(RuntimeError, "Cannot check"):
            self.api.records()
        self.assertEqual([c.args[0] for c in sleep.call_args_list], [5, 2])

        bad_json = Mock(status_code=200)
        bad_json.json.side_effect = ValueError("bad json")
        bad_cases = [
            bad_json,
            Mock(status_code=200, json=lambda: ["not-a-dict"]),
            Mock(status_code=200, json=lambda: {"other": []}),
            Mock(status_code=200, json=lambda: {"records": "not-a-list"}),
            Mock(status_code=200, json=lambda: {"records": [123]}),
        ]
        for resp in bad_cases:
            self.api.http.get.side_effect = None
            self.api.http.get.return_value = resp
            with self.assertRaisesRegex(RuntimeError, "Cannot check"):
                self.api.records()

    def test_dns_hook_main_bom_preflight_auth_cleanup_and_scope(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            secret = root / "desec"
            secret.write_bytes(b"\xef\xbb\xbfsynthetic-token\r\n")
            pending = root / ".pilot-dns-pending"

            def fake_path(value):
                if value == "/run/secrets/desec":
                    return secret
                if value == "/etc/letsencrypt/.pilot-dns-pending":
                    return pending
                return Path(value)

            env = {
                "PILOT_HOST": HOST,
                "PILOT_ZONE": ZONE,
                "CERTBOT_VALIDATION": PROOF,
                "CERTBOT_IDENTIFIER": HOST,
                "CERTBOT_ALL_IDENTIFIERS": HOST,
                "CERTBOT_REMAINING_CHALLENGES": "0",
            }
            api = Mock()
            api.visible.return_value = True
            api.records.return_value = None
            with patch.dict(dns_hook.os.environ, env, clear=True), \
                    patch.object(dns_hook, "Path", side_effect=fake_path), \
                    patch.object(dns_hook, "Challenge", return_value=api) as challenge_cls:
                # Preflight reads UTF-8-BOM token cleanly.
                dns_hook.main("preflight")
                self.assertEqual(challenge_cls.call_args.args, (HOST, ZONE, "synthetic-token"))

                # Auth failure cleans up and unlinks pending.
                api.publish.side_effect = RuntimeError("publish boom")
                with self.assertRaisesRegex(RuntimeError, "publish boom"):
                    dns_hook.main("auth")
                api.cleanup.assert_called_once_with(PROOF)
                self.assertFalse(pending.exists())

                # Auth success leaves pending in place; cleanup mismatch refuses and keeps pending.
                api.cleanup.reset_mock()
                api.publish.side_effect = None
                dns_hook.main("auth")
                self.assertEqual(pending.read_text(), PROOF)
                wrong_env = dict(env, CERTBOT_VALIDATION="b" * 43)
                with patch.dict(dns_hook.os.environ, wrong_env, clear=True), \
                        self.assertRaisesRegex(RuntimeError, "No matching challenge"):
                    dns_hook.main("cleanup")
                api.cleanup.assert_not_called()
                self.assertTrue(pending.exists())

                # Matching cleanup deletes record and removes pending.
                dns_hook.main("cleanup")
                api.cleanup.assert_called_once_with(PROOF)
                self.assertFalse(pending.exists())

                # Scope rejections.
                for bad in (
                    {"CERTBOT_IDENTIFIER": "other.example.test"},
                    {"CERTBOT_ALL_IDENTIFIERS": HOST + ",other.example.test"},
                    {"CERTBOT_REMAINING_CHALLENGES": "1"},
                    {"CERTBOT_VALIDATION": "short"},
                ):
                    with patch.dict(dns_hook.os.environ, dict(env, **bad), clear=True), \
                            self.assertRaises(ValueError):
                        dns_hook.main("auth")


class RenewSafety(unittest.TestCase):
    def test_failed_client_checks_state_without_stopping_a_possible_name_conflict(self):
        for status, output, retain in [(0, b"", False), (0, b"abc123", True), (1, b"", True)]:
            with patch.object(renew.subprocess, "run", side_effect=[
                Mock(returncode=125, stderr=b"connection reset"),
                Mock(returncode=status, stdout=output),
            ]) as run, self.assertRaises(RuntimeError) as ctx:
                renew.docker_run_named("fixture", "arg")
            self.assertEqual([call.args[0][1] for call in run.call_args_list], ["run", "ps"])
            self.assertEqual(isinstance(ctx.exception, renew.LockRetainedError), retain)

    def test_lock_survives_candidate_cleanup_failure(self):
        def failed_copy(*_):
            try:
                raise renew.LockRetainedError("uncertain copy")
            finally:
                raise PermissionError("locked file")

        with tempfile.TemporaryDirectory() as tmp, patch.object(renew, "run", side_effect=failed_copy):
            with self.assertRaises(renew.LockRetainedError):
                renew.execute_cli("renew", Path(tmp))
            self.assertTrue((Path(tmp) / "tls-operation.lock").is_file())

    def test_docker_run_named_lock_retention(self):
        # Confirmed stop -> RuntimeError (lock may be released).
        with patch.object(renew, "docker", side_effect=subprocess.TimeoutExpired("docker", 60)), \
                patch.object(renew.subprocess, "run", side_effect=[
                    Mock(returncode=0, stdout=b""),
                    Mock(returncode=0, stdout=b""),
                ]):
            with self.assertRaises(RuntimeError) as ctx:
                renew.docker_run_named(renew.PROJECT + "-preflight", "arg")
            self.assertNotIsInstance(ctx.exception, renew.LockRetainedError)

        # Container exited right before stop ("No such container") + empty ps -> confirmed stopped.
        with patch.object(renew, "docker", side_effect=subprocess.TimeoutExpired("docker", 60)), \
                patch.object(renew.subprocess, "run", side_effect=[
                    Mock(returncode=1, stdout=b"", stderr=b"Error response from daemon: No such container: x"),
                    Mock(returncode=0, stdout=b""),
                ]):
            with self.assertRaisesRegex(RuntimeError, "after stopping") as ctx:
                renew.docker_run_named(renew.PROJECT + "-renew", "arg")
            self.assertNotIsInstance(ctx.exception, renew.LockRetainedError)

        # Failed stop with non-"No such container" error -> LockRetainedError.
        with patch.object(renew, "docker", side_effect=subprocess.TimeoutExpired("docker", 60)), \
                patch.object(renew.subprocess, "run", side_effect=[
                    Mock(returncode=1, stdout=b"", stderr=b"daemon unreachable"),
                    Mock(returncode=0, stdout=b""),
                ]):
            with self.assertRaises(renew.LockRetainedError):
                renew.docker_run_named(renew.PROJECT + "-renew", "arg")

        # Still running after stop -> LockRetainedError.
        with patch.object(renew, "docker", side_effect=KeyboardInterrupt()), \
                patch.object(renew.subprocess, "run", side_effect=[
                    Mock(returncode=0, stdout=b""),
                    Mock(returncode=0, stdout=b"abc123\n"),
                ]):
            with self.assertRaises(renew.LockRetainedError):
                renew.docker_run_named(renew.PROJECT + "-renew", "arg")

        # Stop command itself raises TimeoutExpired -> LockRetainedError.
        with patch.object(renew, "docker", side_effect=subprocess.TimeoutExpired("docker", 60)), \
                patch.object(renew.subprocess, "run", side_effect=subprocess.TimeoutExpired("docker", 30)):
            with self.assertRaises(renew.LockRetainedError):
                renew.docker_run_named(renew.PROJECT + "-renew", "arg")

    def test_execute_cli_retains_or_releases_lock(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            lock = root / "tls-operation.lock"

            with patch.object(renew, "run", side_effect=renew.LockRetainedError("still running")):
                with self.assertRaises(renew.LockRetainedError):
                    renew.execute_cli("rehearse", root)
            self.assertTrue(lock.exists())
            lock.unlink()

            with patch.object(renew, "run", side_effect=RuntimeError("stopped cleanly")):
                with self.assertRaisesRegex(RuntimeError, "stopped cleanly"):
                    renew.execute_cli("renew", root)
            self.assertFalse(lock.exists())

    def test_enable_live_strict_bool_and_pending_rejected_for_check_rehearse(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            for bad_value in ("true", 1):
                (root / "pilot-tls.json").write_text(json.dumps({
                    "host": HOST, "volume": renew.PROJECT + "-acme-fixture", "nginx": "test",
                    "zone": ZONE, "enable_live": bad_value,
                }))
                with patch.object(renew, "target"), patch.object(renew, "acme") as issue:
                    with self.assertRaisesRegex(RuntimeError, "disabled"):
                        renew.run(root, "renew")
                    issue.assert_not_called()

            (root / "pilot-tls.json").write_text(json.dumps({
                "host": HOST, "volume": renew.PROJECT + "-acme-fixture", "nginx": "test", "zone": ZONE,
            }))
            site = Mock()
            site.pending = root / "tls-deploy-pending"
            site.pending.write_text("pending")
            for action in ("check", "rehearse"):
                with patch.object(renew, "target", return_value=site), patch.object(renew, "acme") as issue:
                    with self.assertRaisesRegex(RuntimeError, "Incomplete deployment"):
                        renew.run(root, action)
                    issue.assert_not_called()

    def test_live_acme_command_construction(self):
        volume = renew.PROJECT + "-acme-live"
        with tempfile.TemporaryDirectory() as tmp, patch.object(renew, "docker") as docker:
            root = Path(tmp).resolve()
            (root / "desec-token").write_text("synthetic")
            candidate = root / "candidate"
            candidate.mkdir()
            docker.return_value = volume
            renew.acme(root, HOST, volume, ZONE, candidate)
            commands = [call.args for call in docker.call_args_list]
            self.assertFalse(any(renew.STAGING in c for c in commands))
            self.assertFalse(any("create" in c for c in commands))
            preflight = [c for c in commands if renew.PROJECT + "-preflight" in c]
            self.assertEqual(len(preflight), 1)
            live_cmds = [c for c in commands if renew.PROJECT + "-renew" in c]
            self.assertEqual(len(live_cmds), 1)
            self.assertIn("renew", live_cmds[0])
            self.assertIn(renew.LIVE, live_cmds[0])
            self.assertIn(f"type=volume,src={volume},dst=/etc/letsencrypt", live_cmds[0])
            copy_cmds = [c for c in commands if renew.PROJECT + "-copy" in c]
            self.assertEqual(len(copy_cmds), 1)
            self.assertIn(f"type=bind,src={candidate},dst=/out", copy_cmds[0])

    def test_replace_rejects_symlink_and_cleans_temp_on_fsync_failure(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            target = root / "privkey.pem"
            target.write_bytes(b"original")

            with patch.object(Path, "resolve", return_value=root / "elsewhere"):
                with self.assertRaisesRegex(RuntimeError, "redirected"):
                    renew.replace(target, b"updated")
            self.assertEqual(target.read_bytes(), b"original")

            with patch.object(renew.os, "fsync", side_effect=OSError("disk full")):
                with self.assertRaisesRegex(OSError, "disk full"):
                    renew.replace(target, b"updated")
            self.assertEqual(target.read_bytes(), b"original")
            self.assertEqual(sorted(p.name for p in root.iterdir()), ["privkey.pem"])

    def test_docker_user_args_and_nginx_temp_paths(self):
        fake_os = Mock()
        fake_os.getuid.return_value = 1234
        fake_os.getgid.return_value = 5678
        with patch(f"{__name__}.os", fake_os):
            self.assertEqual(docker_user_args(), ["--user", "1234:5678"])
        no_uid = object()
        with patch(f"{__name__}.os", no_uid):
            self.assertEqual(docker_user_args(), [])
        # nginx creates the leaf only. The image must already contain its parent.
        paths = {line.split()[0]: line.split()[1].rstrip(";") for line in NGINX.splitlines()
                 if "_temp_path " in line}
        self.assertEqual(set(paths), {f"{kind}_temp_path" for kind in
                                      ("client_body", "proxy", "fastcgi", "uwsgi", "scgi")})
        self.assertEqual(len(set(paths.values())), len(paths))
        for path in paths.values():
            self.assertRegex(path, r"^/tmp/[^/]+$")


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
    client_body_temp_path /tmp/lr-tls-client;
    proxy_temp_path /tmp/lr-tls-proxy;
    fastcgi_temp_path /tmp/lr-tls-fastcgi;
    uwsgi_temp_path /tmp/lr-tls-uwsgi;
    scgi_temp_path /tmp/lr-tls-scgi;
    server {
        listen 8443 ssl;
        ssl_certificate /etc/nginx/certs/fullchain.pem;
        ssl_certificate_key /etc/nginx/certs/privkey.pem;
        location = /api/Health/ready { return 200 '{"status":"ready","database":true}'; }
        location = /api/auth/status { return 200 '{"accountMode":"online","isAuthenticated":false}'; }
    }
}
"""


def docker_user_args():
    if hasattr(os, "getuid"):
        return ["--user", f"{os.getuid()}:{os.getgid()}"]
    return []


def rehearsal(web_image):
    docker = renew.docker
    user_args = docker_user_args()
    with tempfile.TemporaryDirectory(prefix="lr-tls-test-") as tmp:
        root = Path(tmp).resolve()
        docker("run", "--rm", "--pull", "never", "--network", "none", *user_args, "-v", f"{root}:/out",
               "--entrypoint", "sh", "postgres:18.7", "-c", ISSUE)
        conf = root / "nginx.conf"
        conf.write_text(NGINX)
        name = "linguaread-tls-test-" + uuid.uuid4().hex[:12]
        container = docker("run", "--rm", "--pull", "never", "--name", name, "-d", *user_args, "-p", "127.0.0.1::8443",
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
