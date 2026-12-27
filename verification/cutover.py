"""Rehearse the previous release, interrupted host conversion and rollback.

Run from the checkout with Docker, Node, Chromium and client dependencies.
Only isolated projects, loopback ports and generated fixtures are accepted.
"""
from contextlib import ExitStack
import csv
import hashlib
import json
import os
from pathlib import Path
import re
import secrets
import socket
import subprocess
import tempfile
import time

import smoke

ROOT = Path(__file__).resolve().parents[1]
CLIENT = ROOT / "client/lingua-read-client"
BASELINE = "1f2c416df7d8ae330d44375665c28553eaf036d1"
PROJECT = "linguaread-cutover-" + secrets.token_hex(6)
OWNER = "a1a1a1a1-b2b2-c3c3-d4d4-e5e5e5e5e5e5"
PROTOCOL = {"X-LinguaRead-Protocol": "1"}
RECORD = "/app/keys/installation.json"
VOLUMES = ["keys", "wwwroot/audio_lessons", "wwwroot/audiobooks", "wwwroot/epub_assets", "wwwroot/hardcover-covers"]


def run(*args, data=None, failure=None, env=None, timeout=900):
    result = subprocess.run(args, cwd=ROOT, input=data, capture_output=True, timeout=timeout, env=env)
    if failure:
        if result.returncode == 0 or failure not in (result.stdout + result.stderr).decode(errors="replace"):
            raise AssertionError("Expected refusal: " + failure)
    elif result.returncode:
        if "run" in args and args[-1] == "browser":
            # Report only test source locations and status codes, never URLs or proof links.
            locations = re.findall(rb"(?:online\.spec|study)\.ts:\d+:\d+|HTTP \d{3}|(?:Expected|Received): \d{3}", result.stdout)
            detail = ", ".join(item.decode() for item in locations) or f"exit {result.returncode}"
            raise RuntimeError("Online check failed at " + detail)
        # Never include arguments, full configuration, host stdout or archive bytes.
        raise RuntimeError(result.stderr.decode(errors="replace")[-2000:])
    return result.stdout


class Stack:
    def __init__(self, directory, suffix):
        self.name = PROJECT + suffix
        self.override = directory / (self.name + ".json")
        self.empty_env = directory / "empty.env"
        self.empty_env.touch()
        with socket.socket() as sock:
            sock.bind(("127.0.0.1", 0))
            self.port = str(sock.getsockname()[1])
        self.shared = False
        self.configure()

    def configure(self, candidate=False, mode="legacy-owner", rotate=False, initialize=False):
        self.shared = mode == "shared-local"
        self.online = mode == "online"
        tag = PROJECT if candidate else PROJECT + "-prior"
        environment = {"Auth__DeploymentIntent": "initialize" if initialize else "start", "Auth__AccountMode": mode}
        if rotate:
            environment["Jwt__Key"] = secrets.token_hex(32)
        self.override.write_text(json.dumps({"services": {
            "api": {"image": tag + "-api", "environment": environment},
            "web": {"image": tag + "-web"},
            **({"browser": {"image": PROJECT + "-browser"}} if self.online else {})
        }}), encoding="utf-8")

    def compose(self, *args, **kwargs):
        files = ["-f", "verification/compose.yml"]
        if self.shared:
            files.extend(["-f", "verification/compose.profiles.yml"])
        if self.online:
            files.extend(["-f", "verification/compose.online.yml"])
        return run("docker", "compose", "--env-file", self.empty_env, "-p", self.name,
                   *files, "-f", self.override, *args, env={**os.environ, "VERIFY_PORT": self.port}, **kwargs)

    def sql(self, sql):
        return self.compose("exec", "-T", "db", "psql", "-XAt", "-v", "ON_ERROR_STOP=1",
                            "-U", "fixture", "-d", "fixture", "-c", sql).decode().strip()

    def tool(self, command, *args, **kwargs):
        return self.compose("run", "--rm", "-T", "--no-deps", "--entrypoint", command, "api", *args, **kwargs)

    def host(self, *args, **kwargs):
        return self.compose("run", "--rm", "-T", "--no-deps", "api", "host", *args, **kwargs)

    def start(self):
        self.compose("up", "--detach", "--no-build", "--wait", "--wait-timeout", "90")
        # Chromium keeps the same localhost origin across releases. Use IPv4
        # for the legacy API probe to avoid IPv6 fallback on Windows.
        smoke.BASE = "http://" + ("localhost" if self.shared else "127.0.0.1") + ":" + self.port
        for attempt in range(60):
            try:
                status = smoke.request("/api/auth/status", extra_headers=PROTOCOL)[0]
                if not self.shared or status.get("accountMode") == "shared-local":
                    return status
            except (OSError, AssertionError):
                pass
            time.sleep(0.5)
        raise RuntimeError("The isolated app did not reach the expected mode.")

    def stop(self):
        self.compose("stop", "web", "api")


def login():
    smoke.cookie = ""
    _, headers = smoke.request("/api/auth/login", {"password": smoke.PASSWORD})
    smoke.cookie = headers["Set-Cookie"].split(";")[0]


def check_legacy(words, stats, hashes):
    login()
    assert smoke.request("/api/words/export")[0] == words
    restored = smoke.request("/api/srs/stats")[0]
    for key in ("totalCards", "totalPhrases", "reviewedToday"):
        assert restored[key] == stats[key]
    assert smoke.request("/api/usersettings")[0]["hasGoogleTranslateApiKey"]
    for path, digest in hashes.items():
        assert hashlib.sha256(smoke.request(path)[0]).digest() == digest


def legacy_snapshot():
    words = smoke.request("/api/words/export")[0]
    stats = smoke.request("/api/srs/stats")[0]
    texts = smoke.request("/api/texts")[0]
    text_id = str(next(t["textId"] for t in texts if not t["isAudioLesson"]))
    hashes = {}
    for text in texts:
        if text["isAudioLesson"]:
            path = "/" + smoke.request("/api/texts/" + str(text["textId"]))[0]["audioFilePath"].lstrip("/")
            hashes[path] = hashlib.sha256(smoke.request(path)[0]).digest()
    assert hashes and stats["totalCards"] and stats["totalPhrases"]
    return text_id, words, stats, hashes


def check_recovered_edit(words, edit):
    expected = list(csv.DictReader(words.decode("utf-8-sig").splitlines(keepends=True)))
    word = next(word for word in expected if word["Term"] == "gato" and word["Language"] == "Spanish")
    assert word["Translation"] == "cat"
    word["Translation"] = edit
    actual = smoke.request("/api/words/export")[0]
    assert list(csv.DictReader(actual.decode("utf-8-sig").splitlines(keepends=True))) == expected


def drill(source, rollback, private):
    for service, path in (("api", "server/LinguaReadApi"), ("web", "client/lingua-read-client")):
        print("Building prior", service, flush=True)
        archive = run("git", "archive", "--format=tar", BASELINE + ":" + path)
        run("docker", "build", "-t", PROJECT + "-prior-" + service, "-", data=archive)
    print("Building candidate", flush=True)
    source.configure(candidate=True)
    source.compose("build", "api", "web")
    for tag in (PROJECT + "-prior", PROJECT):
        for service in ("api", "web"):
            digest = run("docker", "image", "inspect", "--format", "{{.Id}}", tag + "-" + service)
            print("Prior" if tag.endswith("-prior") else "Candidate", service, digest.decode().strip())
    source.configure()
    assert source.start()["needsSetup"]
    smoke.main()
    smoke.request("/api/usersettings", {"googleTranslateApiKey": "synthetic-preserved-secret"}, method="PUT")
    text_id, words, stats, hashes = legacy_snapshot()
    browser = CLIENT / "scripts/check-cutover-browser.mjs"
    edit = "pending legacy edit"
    browser_args = (source.port, private, text_id, edit)
    print("Queuing a real offline word edit on the prior release", flush=True)
    run("node", browser, "queue", *browser_args)
    source.stop()
    # Read a consistent offline checkpoint before migration, including all media
    # and the actual key ring. The four volumes and keys are restored together.
    db_dump = source.compose("exec", "-T", "db", "pg_dump", "-Fc", "-U", "fixture", "fixture")
    files = source.tool("tar", "-c", "-C", "/app", *VOLUMES)
    assert db_dump.startswith(b"PGDMP") and b"keys/key-" in files
    assert source.sql('SELECT max("MigrationId") FROM "__EFMigrationsHistory"') == "20261212095315_AddSrsCardRemoval"
    print("Verifying an isolated rollback copy before conversion", flush=True)
    rollback.configure(rotate=True)
    rollback.compose("up", "--no-build", "--detach", "--wait", "db")
    rollback.compose("exec", "-T", "db", "pg_restore", "--single-transaction", "--no-owner",
                     "-U", "fixture", "-d", "fixture", data=db_dump)
    rollback.tool("tar", "-x", "-C", "/app", data=files)
    assert not rollback.start()["authenticated"]
    check_legacy(words, stats, hashes)
    rollback.stop()

    source.configure(candidate=True)
    source.start()
    check_legacy(words, stats, hashes)
    source.stop()
    source.start()
    check_legacy(words, stats, hashes)
    old_cookie = smoke.cookie
    source.stop()
    host = source.host("status").decode()
    installation = re.search(r"Installation ([a-f0-9-]{36}) \(legacy-owner\)", host)[1]
    assert OWNER in host
    backup = "/app/keys/synthetic.backup"
    source.host("backup", installation, backup)
    before = source.sql('SELECT "Generation" FROM "AccountInstallations"')
    source.host("restore", installation, RECORD, "REPLACE", failure="pg_restore exited")
    assert before == source.sql('SELECT "Generation" FROM "AccountInstallations"')
    source.host("restore", installation, backup, "REPLACE")
    assert before != source.sql('SELECT "Generation" FROM "AccountInstallations"')
    assert not source.start()["authenticated"]
    check_legacy(words, stats, hashes)
    source.stop()
    print("Checking interrupted conversion before and after the database commit", flush=True)
    convert = ("convert", installation, OWNER, "shared-local", "synthetic-checkpoint")
    source.host(*convert, failure="Configure the target mode")
    source.configure(candidate=True, mode="shared-local")
    # Abort the DB transaction after the host has recorded conversion intent.
    source.sql("""
        CREATE FUNCTION interrupt_conversion() RETURNS trigger LANGUAGE plpgsql AS $$
          BEGIN RAISE EXCEPTION 'synthetic cutover interruption'; END $$;
        CREATE TRIGGER rehearsal BEFORE UPDATE ON "AccountInstallations"
          FOR EACH ROW EXECUTE FUNCTION interrupt_conversion();
    """)
    source.host(*convert, data=b"Original reader\n\n", failure="synthetic cutover interruption")
    pending = source.tool("cat", RECORD)
    assert json.loads(pending)["PendingMode"] == "shared-local"
    assert source.sql('SELECT "Mode" FROM "AccountInstallations"') == "legacy-owner"
    assert source.sql('SELECT count(*) FROM "AccountAccess"') == "0"
    source.sql('DROP TRIGGER rehearsal ON "AccountInstallations"; DROP FUNCTION interrupt_conversion()')
    source.host(*convert[:-1], "wrong-checkpoint", failure="recorded checkpoint")
    source.host(*convert, data=b"Original reader\n\n")
    # Simulate the missing final atomic rename after a successful DB commit.
    source.tool("sh", "-c", "cat > /app/keys/installation.json", data=pending)
    source.host(*convert)
    assert source.sql('SELECT count(*) FROM "AccountAccess"') == "1"
    smoke.cookie = old_cookie
    assert not source.start()["isAuthenticated"]
    print("Reopening the browser after conversion to verify worker retirement and recovery storage", flush=True)
    run("node", browser, "return", *browser_args)
    profiles = smoke.request("/api/auth/profiles", extra_headers=PROTOCOL)[0]
    assert len(profiles) == 1 and profiles[0]["id"] == OWNER and profiles[0]["isLocked"]
    selected, headers = smoke.request("/api/auth/profiles/select", {"profileId": OWNER, "password": smoke.PASSWORD},
                                      extra_headers=PROTOCOL)
    smoke.cookie = headers["Set-Cookie"].split(";")[0]
    auth = {**PROTOCOL, "X-LinguaRead-Context": selected["sessionContext"]}
    smoke.request("/api/accounts/learners", expected=403, extra_headers=auth)
    assert smoke.request("/api/words/export", extra_headers=auth)[0] == words
    assert smoke.request("/api/srs/stats", extra_headers=auth)[0]["totalCards"] == stats["totalCards"]
    source.stop()
    print("Returning the original browser origin to the prior release and full prior checkpoint", flush=True)
    # A browser's storage and worker are scoped to the origin, including its
    # port. Move the separate rollback stack's publication after stopping the
    # candidate, keeping both databases and sets of volumes isolated.
    rollback.port = source.port
    smoke.cookie = old_cookie
    assert not rollback.start()["authenticated"]
    check_legacy(words, stats, hashes)
    run("node", browser, "rollback", *browser_args)
    check_recovered_edit(words, edit)
    print("Passed migration, staged restore, interrupted conversion, browser isolation and rollback recovery.")


def rehearse(scenario):
    if not __debug__:
        raise RuntimeError("Assertions must be enabled.")
    with tempfile.TemporaryDirectory(prefix="linguaread-cutover-") as directory, ExitStack() as cleanup:
        root = Path(directory)
        cleanup.callback(subprocess.run, ["docker", "image", "rm", PROJECT + "-browser"],
                         capture_output=True, check=False, timeout=60)
        for tag in (PROJECT, PROJECT + "-prior"):
            for service in ("api", "web"):
                cleanup.callback(subprocess.run, ["docker", "image", "rm", tag + "-" + service],
                                 capture_output=True, check=False, timeout=60)
        stacks = [Stack(root, suffix) for suffix in ("", "-rollback")]
        for stack in stacks:
            cleanup.callback(stack.compose, "down", "--volumes", "--remove-orphans", timeout=120)
        scenario(*stacks, root)


if __name__ == "__main__":
    rehearse(drill)
