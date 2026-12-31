"""Root-owned forced SSH command for the separate staging Compose project."""
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import sys
from uuid import UUID

PROJECT = "linguaread-synthetic-w2"
ROOT = Path("/opt") / PROJECT
ORIGIN = "synthetic.linguaread.invalid"
NGINX = "client/lingua-read-client/nginx.ssl.conf"
CONFIG = ("docker-compose.yml", "docker-compose.prod.yml", NGINX, "ops/validate_deploy.py")
SERVICES = ("api", "nginx", "backup")
BRIDGES = {"api": "outbound", "nginx": "web"}


def require(ok):
    if not ok:
        raise ValueError("Staging guard failed")


def config_bytes(path):
    data = path.read_bytes()
    if path == Path("docker-compose.prod.yml"):
        # The monitoring profile is never enabled here. Leave all other bytes
        # covered, including the image repository, major version and profile.
        data = re.sub(rb"(?m)^(  dozzle:\n    image: amir20/dozzle:v11)\.\d+\.\d+$", rb"\1", data)
    return data


def fingerprint():
    files = [Path(name) for name in CONFIG] + [Path(__file__)]
    return hashlib.sha256(b"".join(hashlib.sha256(config_bytes(p)).digest() for p in files)).hexdigest()


def release(line, expected):
    match = re.fullmatch(r"([0-9a-f]{40}) ([0-9a-f]{64})" + r" (sha256:[0-9a-f]{64})" * 3 + "\n", line)
    require(match and match[2] == expected)
    images = {name: {"image": f"ghcr.io/semblable/lingua-read-{name}@{digest}"}
              for name, digest in zip(SERVICES, match.groups()[2:])}
    return match[1], {"services": images}


def run(*args, data=b"", timeout=240):
    env = {"PATH": "/usr/local/bin:/usr/bin:/bin", "HOME": "/root", "LANG": "C.UTF-8"}
    return subprocess.run(args, input=data, capture_output=True, check=True,
                          timeout=timeout, env=env).stdout


def compose(*args, overlay):
    return run("docker", "compose", "-p", PROJECT, "--env-file", ".env",
               "-f", CONFIG[0], "-f", CONFIG[1], "-f", "staging-isolated.yml", "-f", "-",
               "--profile", "backup", *args, data=json.dumps(overlay).encode())


def check_config(cfg):
    services = cfg["services"]
    require(cfg["name"] == PROJECT and set(services) == {"db", *SERVICES})
    networks = cfg["networks"]
    require(set(networks) == {"default", *BRIDGES.values()} and networks["default"]["internal"])
    require(all(not networks[key].get("internal") for key in BRIDGES.values()))
    for key, network in networks.items():
        require(network["name"] == PROJECT + "_" + key and not network.get("external")
                and network.get("driver", "bridge") == "bridge")
    for name, service in services.items():
        allowed = {"default", BRIDGES[name]} if name in BRIDGES else {"default"}
        require(set(service.get("networks", {})) == allowed and not service.get("network_mode"))
        require(not service.get("privileged") and service["pull_policy"] == "never")
        if name == "nginx":
            ports = service.get("ports", [])
            require(len(ports) == 1 and isinstance(ports[0], dict))
            port = ports[0]
            require(port.get("protocol") == "tcp" and port.get("published") == "443"
                    and port.get("target") == 9443 and port.get("host_ip") == "0.0.0.0")
            require(any(v.get("target") == "/etc/nginx/nginx.conf"
                        and v["source"] == str(ROOT / "staging-public.conf") for v in service["volumes"]))
        else:
            require(not service.get("ports"))
        for mount in service["volumes"]:
            if mount["type"] == "volume":
                volume = cfg["volumes"][mount["source"]]
                require(not volume.get("external") and volume["name"] == PROJECT + "_" + mount["source"])
            else:
                require(mount["type"] == "bind" and mount["read_only"]
                        and Path(mount["source"]).resolve().is_relative_to(ROOT))
    require(services["backup"]["environment"]["DOCKER_HOST"] == "unix:///nonexistent/socket")
    api = services["api"]["environment"]
    require(api["NewsFeeds__Disabled"] == api["ExternalWrites__Disabled"] == "true"
            and api["Discord__Enabled"] == "false" and not api["Mail__Host"])


def check_identity(actual, expected):
    # Pin the original synthetic installation, generation and owner. Testers
    # can add books and reviews without making the next release fail.
    require(len(expected.split("|")) == 3)
    require("|".join(str(UUID(part)) for part in expected.split("|")) == expected)
    require(actual == expected)


def check_db(db):
    info = json.loads(run("docker", "inspect", db))[0]
    require(info["Config"]["Labels"]["com.docker.compose.project"] == PROJECT)
    require(any(m.get("Name") == PROJECT + "_db_data_pg18" and m["Destination"] == "/var/lib/postgresql"
                for m in info["Mounts"]))
    query = '''SELECT i."Id", i."Generation", u."Id"
               FROM "AccountInstallations" i CROSS JOIN "Users" u
               WHERE i."Mode"='legacy-owner' AND i."Ready"
               AND NOT (i."IssuanceEnabled" OR i."RedemptionEnabled" OR i."LearnerAccessEnabled")
               AND (SELECT count(*)=1 FROM "AccountInstallations")
               AND (SELECT count(*)=1 FROM "Users")
               AND NOT EXISTS (SELECT FROM "AccountAccess")
               AND u."PasswordHash" <> '' '''
    row = run("docker", "exec", db, "psql", "-XAtq", "-U", "synthetic", "-d", "synthetic",
              "-v", "ON_ERROR_STOP=1", "-c", query).decode("ascii").strip()
    check_identity(row, (ROOT / "staging-identity").read_text(encoding="ascii").strip())


def verify(cfg, db):
    network = PROJECT + "_default"
    bridges = {name: PROJECT + "_" + key for name, key in BRIDGES.items()}
    net, *other = json.loads(run("docker", "network", "inspect", network, *bridges.values()))
    require(net["Internal"] and len(net["Containers"]) == 4 and db in net["Containers"])
    links = {item["Name"]: item for item in other}
    rows = json.loads(run("docker", "inspect", *net["Containers"]))
    seen = set()
    for row in rows:
        name = row["Config"]["Labels"]["com.docker.compose.service"]
        seen.add(name)
        image = cfg["services"][name]["image"]
        require(row["Image"] == json.loads(run("docker", "image", "inspect", image))[0]["Id"])
        require(row["State"]["Running"] and row["State"].get("Health", {}).get("Status", "healthy") == "healthy")
        require(not row["HostConfig"]["Privileged"])
        ports = row["HostConfig"]["PortBindings"] or {}
        public = {"9443/tcp": [{"HostIp": "0.0.0.0", "HostPort": "443"}]}
        require(ports == (public if name == "nginx" else {}))
        expected = {network}
        if name in bridges:
            expected.add(bridges[name])
            link = links[bridges[name]]
            require(link["Driver"] == "bridge" and not link["Internal"])
            require(set(link["Containers"]) == {row["Id"]})
        require(set(row["NetworkSettings"]["Networks"]) == expected)
        if name == "nginx":
            addr = row["NetworkSettings"]["Networks"][network]["IPAddress"]
    require(seen == set(cfg["services"]))
    check_db(db)
    for path in ("/", "/healthz", "/api/Health/ready", "/api/auth/status", "/api/books"):
        status = run("curl", "-q", "--noproxy", "*", "--max-time", "10", "--silent",
                     "--cacert", "certs/fullchain.pem", "--resolve", f"{ORIGIN}:8443:{addr}",
                     "-o", "/dev/null", "-w", "%{http_code}", f"https://{ORIGIN}:8443{path}")
        require(status == (b"401" if path == "/api/books" else b"200"))


def deploy():
    import fcntl

    os.umask(0o077)
    require(ROOT.resolve() == ROOT and ROOT.stat().st_uid == 0 and ROOT.stat().st_mode & 0o777 == 0o700)
    os.chdir(ROOT)
    revision, overlay = release(sys.stdin.buffer.readline(384).decode("ascii"), fingerprint())
    lock = open(".deploy.lock", "a")
    fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
    approved = json.loads(Path("approved.json").read_bytes())
    require(set(approved) == {*CONFIG, "staging-isolated.yml", "staging-public.conf", "staging-crontab", ".env",
                              "certs/fullchain.pem", "certs/privkey.pem", "secrets/staging-local.conf"})
    for name, digest in approved.items():
        path = ROOT / name
        require(path.resolve() == path and hashlib.sha256(path.read_bytes()).hexdigest() == digest)
    raw = compose("config", "--format", "json", overlay=overlay)
    cfg = json.loads(raw)
    check_config(cfg)
    run("/usr/bin/python3", "-IB", "ops/validate_deploy.py", "legacy-owner", "staging", NGINX, data=raw)
    db = compose("ps", "-q", "db", overlay=overlay).decode().strip()
    require(re.fullmatch("[0-9a-f]{64}", db))
    check_db(db)

    print("Pulling the three CI digests and checking revision labels", flush=True)
    for name, spec in overlay["services"].items():
        image = spec["image"]
        require(cfg["services"][name]["image"] == image)
        run("docker", "pull", image)
        info = json.loads(run("docker", "image", "inspect", image))[0]
        require(info["Config"]["Labels"]["org.opencontainers.image.revision"] == revision)

    # Share the backup script's lock so container replacement cannot interrupt a dump.
    volume = json.loads(run("docker", "volume", "inspect", PROJECT + "_backup_data"))[0]
    require(volume["Driver"] == "local")
    pending = Path(volume["Mountpoint"]) / ".refresh-from-prod.lock"
    backup_lock = os.open(pending, os.O_CREAT | os.O_RDWR | os.O_NOFOLLOW, 0o600)
    fcntl.flock(backup_lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
    print("Saving the pre-deployment synthetic database", flush=True)
    dump = run("docker", "exec", db, "pg_dump", "-U", "synthetic", "-Fc", "synthetic")
    run("docker", "exec", "-i", db, "pg_restore", "-f", "/dev/null", data=dump)
    Path("before-deploy.tmp").write_bytes(dump)
    os.replace("before-deploy.tmp", "before-deploy.dump")

    print("Updating staging without replacing the database", flush=True)
    up = ("up", "-d", "--no-build", "--pull", "never", "--no-deps", "--wait", "--wait-timeout", "160")
    compose(*up, "api", overlay=overlay)
    # nginx resolves its API upstream when it starts.
    compose(*up, "--force-recreate", "nginx", "backup", overlay=overlay)
    print("Checking runtime isolation, TLS, readiness and authentication", flush=True)
    verify(cfg, db)
    Path("release.tmp").write_text(json.dumps(overlay) + "\n")
    os.replace("release.tmp", "staging-release.json")
    print("Verified staging", revision)


if __name__ == "__main__":
    if sys.argv[1:] == ["--fingerprint"]:
        print(fingerprint())
    else:
        try:
            deploy()
        except Exception as error:
            # Never forward Docker output, credentials or tracebacks to public Actions logs.
            sys.exit(f"Private staging failed at line {error.__traceback__.tb_next.tb_lineno}. Check the host.")
