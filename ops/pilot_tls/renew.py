"""Opt-in renewal for the loopback-only mail pilot. Never run from an app container."""
import argparse
from datetime import datetime, timezone
import http.client
import json
import os
from pathlib import Path
import re
import socket
import ssl
import subprocess
import sys
import tempfile
import time

import certifi

CERTBOT = "certbot/certbot@sha256:413b8d8eecba42541b89c2e0fa9bcc858ac110447371a7f4fd79b789283344dc"
PROJECT = "linguaread-mail-pilot"
FILES = ("fullchain.pem", "privkey.pem")
STAGING = "https://acme-staging-v02.api.letsencrypt.org/directory"
LIVE = "https://acme-v02.api.letsencrypt.org/directory"


def require(condition, reason):
    if not condition:
        raise RuntimeError(reason)


class LockRetainedError(RuntimeError):
    pass


def docker(*args, timeout=60):
    # Output can include private details. Never relay it on failure.
    result = subprocess.run(["docker", *args], timeout=timeout, capture_output=True, check=False)
    require(result.returncode == 0, "Docker step failed: " + args[0])
    return result.stdout.decode().strip()


def docker_run_named(name, *args, timeout=60):
    try:
        return docker("run", "--rm", "--pull", "never", "--name", name, *args, timeout=timeout)
    except (RuntimeError, OSError, subprocess.SubprocessError, KeyboardInterrupt) as error:
        interrupted = isinstance(error, (subprocess.TimeoutExpired, KeyboardInterrupt))
        try:
            # A nonzero run can also mean a name conflict. Never stop that container.
            stop_ok = True
            if interrupted:
                stop = subprocess.run(["docker", "stop", "--time", "10", name], timeout=30,
                                      capture_output=True, check=False)
                stop_ok = stop.returncode == 0 or b"no such container" in (stop.stderr or b"").lower()
            ps = subprocess.run(["docker", "ps", "-aq", "--filter", f"name=^{name}$"],
                                timeout=15, capture_output=True, check=False)
            confirmed = stop_ok and ps.returncode == 0 and not ps.stdout.strip()
        except (OSError, subprocess.SubprocessError, KeyboardInterrupt):
            confirmed = False
        if confirmed:
            if not interrupted:
                raise
            raise RuntimeError(f"Docker step timed out or interrupted after stopping {name}") from None
        raise LockRetainedError(
            f"Docker step failed; confirm {name} stopped before removing tls-operation.lock"
        ) from None


def local_engine():
    require(not any(os.environ.get(k) for k in ("DOCKER_HOST", "DOCKER_CONTEXT", "DOCKER_CONFIG")),
            "Use the default local Docker Desktop context")
    endpoint = docker("context", "inspect", "--format", "{{.Endpoints.docker.Host}}")
    require(endpoint in ("npipe:////./pipe/dockerDesktopLinuxEngine", "npipe:////./pipe/docker_engine"),
            "A local Docker Desktop engine is required")


def leaf(folder):
    pem = (folder / FILES[0]).read_text(encoding="ascii")
    end = "-----END CERTIFICATE-----"
    return ssl.PEM_cert_to_DER_cert(pem.split(end, 1)[0] + end)


def validate(folder, host, trust):
    """Prove key match, exact SAN, validity, server use and chain before any file is swapped."""
    server = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    server.load_cert_chain(*(folder / name for name in FILES))
    incoming, outgoing = ssl.MemoryBIO(), ssl.MemoryBIO()
    client = trust.wrap_bio(incoming, outgoing, server_hostname=host)
    server_in, server_out = ssl.MemoryBIO(), ssl.MemoryBIO()
    peer = server.wrap_bio(server_in, server_out, server_side=True)
    for _ in range(10):
        try:
            client.do_handshake()
            info = client.getpeercert()
            require(info["subjectAltName"] == (("DNS", host),), "Expected only the pilot hostname")
            return ssl.cert_time_to_seconds(info["notAfter"])
        except ssl.SSLWantReadError:
            server_in.write(outgoing.read())
        try:
            peer.do_handshake()
        except ssl.SSLWantReadError:
            pass
        incoming.write(server_out.read())
    raise RuntimeError("Certificate validation failed")


def probe(host, port, expected, trust):
    for path in ("/api/Health/ready", "/api/auth/status"):
        with socket.create_connection(("127.0.0.1", port), timeout=6) as connection:
            with trust.wrap_socket(connection, server_hostname=host) as tls:
                require(tls.getpeercert(binary_form=True) == expected, "Unexpected served certificate")
                tls.sendall((f"GET {path} HTTP/1.1\r\nHost: {host}:{port}\r\n"
                             "X-LinguaRead-Protocol: 1\r\nConnection: close\r\n\r\n").encode("ascii"))
                response = http.client.HTTPResponse(tls)
                response.begin()
                require(response.status == 200, "Pilot endpoint not healthy")
                data = json.loads(response.read(65536))
                if path.endswith("ready"):
                    require(data.get("status") == "ready" and data.get("database") is True, "Pilot not ready")
                else:
                    require(data.get("accountMode") == "online" and data.get("isAuthenticated") is False,
                            "Unexpected account status")


def replace(target, data):
    require(target.resolve() == target, "Unexpected redirected file")
    temp_path = None
    try:
        with tempfile.NamedTemporaryFile(dir=target.parent, delete=False) as f:
            temp_path = Path(f.name)
            f.write(data)
            f.flush()
            os.fsync(f.fileno())
        os.replace(temp_path, target)
    finally:
        if temp_path is not None:
            temp_path.unlink(missing_ok=True)


class Deployment:
    def __init__(self, root, host, port, container, trust):
        self.host, self.port, self.container, self.trust = host, port, container, trust
        self.tls = root / "tls"
        self.backup = root / "previous-tls"
        self.pending = root / "tls-deploy-pending"
        for path in (self.tls, self.backup, self.pending):
            require(path.resolve() == path, "Unexpected redirected path")

    def verify(self):
        probe(self.host, self.port, leaf(self.tls), self.trust)

    def reload(self):
        docker("exec", self.container, "nginx", "-t")
        docker("exec", self.container, "nginx", "-s", "reload")
        for attempt in range(15):
            try:
                self.verify()
                return
            except (OSError, RuntimeError, http.client.HTTPException):
                if attempt == 14:
                    raise
                time.sleep(1)

    def restore(self):
        validate(self.backup, self.host, self.trust)
        for name in FILES:
            replace(self.tls / name, (self.backup / name).read_bytes())
        self.reload()
        self.pending.unlink()

    def install(self, candidate):
        expires = validate(candidate, self.host, self.trust)
        current = validate(self.tls, self.host, self.trust)
        self.verify()
        if leaf(candidate) == leaf(self.tls):
            return False
        require(expires > current, "Refusing an older or equally short-lived replacement")
        self.backup.mkdir(exist_ok=True, mode=0o700)
        for name in FILES:
            replace(self.backup / name, (self.tls / name).read_bytes())
        validate(self.backup, self.host, self.trust)
        replace(self.pending, b"Restore previous-tls before continuing\n")
        try:
            for name in FILES:
                replace(self.tls / name, (candidate / name).read_bytes())
            self.reload()
        except BaseException:
            self.restore()
            raise
        self.pending.unlink()
        return True


def target(root, host, image):
    local_engine()
    container = docker("ps", "-q", "--no-trunc", "--filter", "label=com.docker.compose.project=" + PROJECT,
                       "--filter", "label=com.docker.compose.service=nginx")
    require(re.fullmatch("[0-9a-f]{64}", container), "Start the dedicated pilot nginx first")
    def field(name):
        return json.loads(docker("inspect", "-f", "{{json ." + name + "}}", container))
    require(re.fullmatch(r"ghcr\.io/semblable/lingua-read-nginx@sha256:[0-9a-f]{64}", image)
            and field("Config.Image") == image, "Unexpected nginx image")
    mounts = [m for m in field("Mounts") if m["Destination"] == "/etc/nginx/certs"]
    require(len(mounts) == 1 and not mounts[0]["RW"] and mounts[0]["Type"] == "bind"
            and Path(mounts[0]["Source"]).resolve() == root / "tls", "Unexpected TLS mount")
    ports = {p: m for p, m in field("NetworkSettings.Ports").items() if m}
    require(ports == {"8443/tcp": [{"HostIp": "127.0.0.1", "HostPort": "18443"}]}, "Unsafe ingress")
    return Deployment(root, host, 18443, container, ssl.create_default_context(cafile=certifi.where()))


def acme(root, host, volume, zone, candidate=None):
    staging = candidate is None
    secret = root / "desec-token"
    require(secret.resolve() == secret and secret.is_file(), "Missing dedicated token")
    require(re.fullmatch(r"[a-z0-9][a-z0-9-]{0,61}[a-z0-9]\.dedyn\.io", zone), "Invalid deSEC zone")
    hook = Path(__file__).with_name("dns_hook.py").resolve()
    if staging:
        volume += "-staging"
        docker("volume", "create", volume)
    require(docker("volume", "inspect", "--format", "{{.Name}}", volume) == volume, "ACME volume missing")
    mount = f"type=volume,src={volume},dst=/etc/letsencrypt"
    def check_volume(issued):
        # Don't issue against an incomplete lineage or overlook failed DNS cleanup.
        check = "test ! -e /etc/letsencrypt/.pilot-dns-pending"
        if issued:
            check += ' && test -s "/etc/letsencrypt/live/$1/fullchain.pem" && test -s "/etc/letsencrypt/live/$1/privkey.pem"'
        docker("run", "--rm", "--pull", "never", "--network", "none", "--mount", mount + ",readonly",
               "--entrypoint", "sh", CERTBOT, "-c", check, "check", host)
    check_volume(not staging)
    hooks = ["--mount", f"type=bind,src={hook},dst=/hook.py,readonly",
             "--mount", f"type=bind,src={secret},dst=/run/secrets/desec,readonly",
             "-e", "PILOT_HOST=" + host, "-e", "PILOT_ZONE=" + zone]
    docker_run_named(PROJECT + "-preflight", *hooks, "--entrypoint", "python", CERTBOT, "/hook.py", "preflight",
                     timeout=60)
    command = (["certonly", "--server", STAGING, "--agree-tos", "--register-unsafely-without-email", "-d", host]
               if staging else ["renew", "--server", LIVE])
    docker_run_named(PROJECT + "-renew", "--mount", mount, *hooks, CERTBOT, *command,
                     "--cert-name", host, "--non-interactive", "--no-directory-hooks", "--manual",
                     "--preferred-challenges", "dns", "--manual-auth-hook", "python /hook.py auth",
                     "--manual-cleanup-hook", "python /hook.py cleanup", timeout=2400)
    check_volume(True)
    if staging:
        return
    docker_run_named(PROJECT + "-copy", "--network", "none", "--mount", mount + ",readonly",
                     "--mount", f"type=bind,src={candidate},dst=/out", "--entrypoint", "sh", CERTBOT,
                     "-c", 'set -eu; umask 077; cd "/etc/letsencrypt/live/$1"; cp -L fullchain.pem privkey.pem /out/',
                     "copy", host, timeout=60)


def run(root, action):
    config = json.loads((root / "pilot-tls.json").read_text(encoding="utf-8-sig"))
    host, volume = config["host"], config["volume"]
    require(re.fullmatch(r"pilot\.[a-z0-9-]+(?:\.[a-z0-9-]+)+", host), "Invalid pilot hostname")
    require(re.fullmatch(PROJECT + r"-acme-[a-z0-9]+", volume), "Invalid ACME volume")
    site = target(root, host, config["nginx"])
    if action == "renew":
        require(config.get("enable_live") is True, "Live renewal disabled")
        if site.pending.exists():
            site.restore()
    require(not site.pending.exists(), "Incomplete deployment. Restore the previous pair")
    expires = validate(site.tls, host, site.trust)
    site.verify()
    print("Verified loopback HTTPS. Installed certificate expires", datetime.fromtimestamp(expires, timezone.utc))
    if action == "check":
        return
    if action == "rehearse":
        acme(root, host, volume, config["zone"])
        print("Staging lineage checked. No deployment.")
        return
    require(action == "renew", "Unrecognized action")
    # Reconcile the lineage after every successful check, even when Certbot
    # skipped issuance. A previous order may have succeeded before a crash.
    with tempfile.TemporaryDirectory(dir=root) as candidate:
        acme(root, host, volume, config["zone"], candidate)
        print("Renewal installed and verified" if site.install(Path(candidate)) else "Certificate unchanged")


def execute_cli(action, root):
    if action == "check":
        run(root, action)
        return
    # Excludes a second launch during both issuance and deployment.
    # Investigate an interrupted job before clearing its stale lock.
    lock = root / "tls-operation.lock"
    lock.touch(exist_ok=False)
    retain_lock = False
    try:
        run(root, action)
    except BaseException as error:
        # A Windows file sharing error while cleaning the candidate directory
        # can mask the original failure of a still-running copy container.
        while error is not None:
            if isinstance(error, LockRetainedError):
                retain_lock = True
                raise error
            error = error.__context__
        raise
    finally:
        if not retain_lock:
            lock.unlink(missing_ok=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=("check", "rehearse", "renew"))
    parser.add_argument("private_directory", type=Path)
    args = parser.parse_args()
    root = args.private_directory.resolve(strict=True)
    try:
        execute_cli(args.action, root)
    except KeyboardInterrupt:
        print("Pilot TLS check interrupted.", file=sys.stderr)
        sys.exit(1)
    except Exception as error:
        print("Pilot TLS check failed.", str(error) if isinstance(error, RuntimeError) else type(error).__name__,
              file=sys.stderr)
        sys.exit(1)
