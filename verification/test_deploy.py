"""Exercise the hosted deploy validator against real, synthetic Compose output."""
import copy
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[1]
SCRIPT = ROOT / "ops/validate_deploy.py"
TEMPLATE = ROOT / "client/lingua-read-client/nginx.ssl.conf"


def fixture(directory, target):
    env = {k: v for k, v in os.environ.items() if not k.startswith(("LINGUAREAD_", "COMPOSE_"))}
    env.update(BACKUP_ENV=target, REFRESH_FROM_PROD="1", BACKUP_MEDIA_MOUNT="rw",
               BACKUP_RCLONE_FILE="staging-local.conf" if target == "staging" else "rclone.conf",
               EXTERNAL_WRITES_DISABLED="true", EXTERNAL_HEALTH_URL="",
               NEWS_FEEDS_DISABLED="true", DISCORD_REPORTS_ENABLED="false",
               LINGUAREAD_ACCOUNT_MODE="online", LINGUAREAD_PUBLIC_ORIGIN="https://reader.example.test",
               LINGUAREAD_MAIL_HOST="mail", LINGUAREAD_MAIL_FROM="test@example.test",
               LINGUAREAD_MAIL_USERNAME="fixture", LINGUAREAD_MAIL_PASSWORD="never-log-this",
               PERSONAL_BACKUP_MAX_BYTES="12345678", ACCOUNT_MEDIA_QUOTA_GIB="2")
    raw = subprocess.run(["docker", "compose", "--project-directory", directory, "--env-file", ROOT / ".env.example",
                          "-f", ROOT / "docker-compose.yml", "-f", ROOT / "docker-compose.prod.yml",
                          "--profile", "backup", "config", "--format", "json"],
                         cwd=directory, env=env, capture_output=True, check=True)
    data = json.loads(raw.stdout)
    api = data["services"]["api"]["environment"]
    assert api["AccountMedia__QuotaGiB"] == "2" and api["PersonalBackup__MaxBytes"] == "12345678"
    return data


with tempfile.TemporaryDirectory(prefix="lr-guards-") as folder:
    root = Path(folder)
    nginx = root / "nginx.conf"
    template = TEMPLATE.read_bytes()
    control = root / "secrets/maintenance-ip"
    backup = root / "secrets/rclone.conf"
    alias = root / "secrets/staging-local.conf"
    for target in ("staging", "production"):
        base = fixture(folder, target)

        def check(mode, ok, changes=None, data=None, original=template):
            data = copy.deepcopy(data or base)
            data["services"]["api"]["environment"].update(changes or {})
            nginx.write_bytes(original)
            before = alias.read_bytes() if alias.exists() else None
            result = subprocess.run([sys.executable, SCRIPT, mode, target, nginx], cwd=folder,
                                    input=json.dumps(data).encode(), capture_output=True)
            assert b"never-log-this" not in result.stderr + result.stdout
            assert (result.returncode == 0) == ok, (mode, result.stderr)
            if not ok:
                assert (alias.read_bytes() if alias.exists() else None) == before
            if ok and (mode == "online" or control.exists()):
                content = nginx.read_text(encoding="utf-8")
                if mode == "online":
                    assert "server_name www.reader.example.test;" in content
                    assert "return 308 https://reader.example.test$request_uri;" in content
                if control.exists():
                    assert 'if ($maintenance_block) { return 503; }' in content
                    assert "geo $maintenance_owner" in content
                    assert ("8.8.8.8 1;" in content) == (control.read_text() == "8.8.8.8")
            else:
                assert nginx.read_bytes() == original

        if target == "staging":
            check("online", False, {"Mail__StartTls": "false"})
            check("online", False, original=template.replace(b"# ONLINE_CANONICAL_REDIRECT", b""))
            assert not alias.parent.exists()
        else:
            check("online", False)
            backup.write_text("fixture")
            check("unmarked", False, {"Auth__AccountMode": ""})
            for value in ("", "0.0.0.0/0", "127.0.0.1", "8.8.8.8\nreturn 200;", "ff02::1"):
                control.write_text(value)
                check("legacy-owner", False, {"Auth__AccountMode": ""})
            for value in ("closed", "8.8.8.8"):
                control.write_text(value)
                check("unmarked", True, {"Auth__AccountMode": ""})
                check("legacy-owner", True, {"Auth__AccountMode": ""})
                check("online", True)
                check("online", False, {"Mail__StartTls": "false"})
                check("online", False, {"Auth__PublicOrigin": "http://reader.example.test"})
                check("online", False, original=template.replace(b"# ONLINE_CANONICAL_REDIRECT", b""))
            for key, value in (("Discord__Enabled", "true"), ("NewsFeeds__Disabled", "false"),
                               ("ExternalWrites__Disabled", "false")):
                check("online", False, {key: value})
            control.unlink()
        check("online", True)
        for saved in ("unmarked", "", "invalid", "shared-local", "legacy-owner", "online\nonline"):
            check(saved, False)
        for saved in ("unmarked", "legacy-owner"):
            check(saved, target == "staging" or saved != "unmarked", {"Auth__AccountMode": ""})
        for key, value in [("Auth__AccountMode", ""), ("Auth__AccountMode", "legacy-owner"),
                           ("Auth__DeploymentIntent", "initialize"), ("Auth__InitialPassword", "old"),
                           ("Auth__Exposure", "loopback"), ("Auth__PublicOrigin", "http://reader.example.test"),
                           ("Auth__PublicOrigin", "https://host.test;return"), ("Mail__Password", ""),
                           ("Mail__From", ""), ("Mail__StartTls", "false"), ("Mail__Port", "65536"),
                           ("AccountMedia__QuotaGiB", "0"), ("PersonalBackup__MaxBytes", "8589934593")]:
            check("online", False, {key: value})
        check("online", False, data=fixture(folder, "production" if target == "staging" else "staging"))
        unsafe = copy.deepcopy(base)
        unsafe["services"]["backup"]["environment"]["REFRESH_FROM_PROD"] = "1"
        check("online", False, data=unsafe)
        if target == "staging":
            assert b"/backups/staging-local" in alias.read_bytes()
            alias.write_text("unexpected", encoding="ascii")
            check("online", False)
            assert alias.read_text() == "unexpected"
        print("Passed hosted configuration guards for", target)
