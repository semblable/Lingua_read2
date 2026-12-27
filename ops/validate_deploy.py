"""Read the resolved Compose JSON on stdin. Never log it or its values."""
import json
from pathlib import Path
import re
import sys


def require(condition, reason):
    if not condition:
        raise SystemExit("::error::Deployment refused. " + reason)


def positive(value, maximum):
    return re.fullmatch(r"[1-9][0-9]{0,9}", value or "") and int(value) <= maximum


def redirect(api, nginx):
    origin = api.get("Auth__PublicOrigin", "")
    label = r"[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?"
    match = re.fullmatch(rf"https://({label}(?:\.{label})+)", origin)
    require(match and len(match[1]) <= 249 and match[1].split(".")[-1].isalpha(),
            "Use the canonical HTTPS DNS origin on port 443 without a path or trailing slash.")
    host = match[1]
    alternate = host[4:] if host.startswith("www.") else "www." + host
    require("." in alternate, "Invalid alternate DNS name.")
    marker = "# ONLINE_CANONICAL_REDIRECT"
    template = nginx.read_text(encoding="utf-8")
    require(template.count(marker) == 1, "Missing canonical redirect template.")
    nginx.write_text(template.replace(marker, f"""server {{
        listen 8080;
        listen 8443 ssl;
        server_name {alternate};
        ssl_certificate /etc/nginx/certs/fullchain.pem;
        ssl_certificate_key /etc/nginx/certs/privkey.pem;
        return 308 {origin}$request_uri;
    }}"""), encoding="utf-8")


def validate(services, saved, environment, nginx):
    api = services["api"]["environment"]
    backup = services["backup"]
    settings = backup["environment"]
    require(environment in ("production", "staging") and settings["BACKUP_ENV"] == environment,
            "Unexpected backup environment.")
    staging = environment == "staging"
    config = Path("secrets") / ("staging-local.conf" if staging else "rclone.conf")
    mounts = {v["target"]: v for v in backup["volumes"]}
    source = mounts["/rclone/rclone.conf"]
    require(settings.get("REFRESH_FROM_PROD") == "0" and source.get("read_only") and
            Path(source["source"]) == config.absolute() and
            all(mounts["/srv/media/" + folder].get("read_only")
                for folder in ("audio_lessons", "audiobooks", "epub_assets", "hardcover-covers")),
            "Unsafe backup configuration or writable media.")
    if staging:
        require(not settings.get("EXTERNAL_HEALTH_URL") and api.get("ExternalWrites__Disabled") == "true",
                "Staging isolation is missing.")
        config.parent.mkdir(mode=0o700, exist_ok=True)
        require(not config.parent.is_symlink() and not config.is_symlink(), "Unexpected staging alias path.")
        alias = b"[gdrive]\ntype = alias\nremote = /backups/staging-local\n"
        if not config.exists():
            with config.open("xb") as file:
                file.write(alias)
        require(config.is_file() and config.read_bytes() == alias, "Unexpected staging alias contents.")

    mode = api.get("Auth__AccountMode") or "legacy-owner"
    require(saved in ("legacy-owner", "online", "unmarked") and
            mode == ("legacy-owner" if saved == "unmarked" else saved) and
            api.get("Auth__DeploymentIntent") == "start", "Check the installation mode, readiness and DOTENV intent.")
    require(positive(api.get("AccountMedia__QuotaGiB"), 2147483647) and
            positive(api.get("PersonalBackup__MaxBytes"), 8589934592), "Invalid account media or personal backup limit.")
    if mode == "online":
        require(api.get("Auth__Exposure") == "network" and api.get("Auth__UseTrustedProxy") == "true" and
                api.get("Auth__LocalMode") == api.get("Auth__LocalProxy") == "false" and
                not any(api.get(key) for key in ("Auth__InitialPassword", "Auth__SetupToken", "Auth__RecoveryToken",
                                                "Auth__LoopbackProxyClientNetworks__0", "Admin__AllowedUserIds")),
                "Remove legacy and loopback authentication settings for online mode.")
        require((api.get("Mail__Host") or "").strip() and
                re.fullmatch(r"[^@\s]+@[^@\s]+", api.get("Mail__From") or "") and
                positive(api.get("Mail__Port"), 65535) and api.get("Mail__StartTls") == "true" and
                bool((api.get("Mail__Username") or "").strip()) == bool((api.get("Mail__Password") or "").strip()),
                "Incomplete online SMTP settings.")
        redirect(api, nginx)
    return config


if __name__ == "__main__":
    try:
        print(validate(json.load(sys.stdin)["services"], sys.argv[1], sys.argv[2], Path(sys.argv[3])))
    except (ValueError, KeyError, TypeError, OSError, AttributeError):
        sys.exit("::error::Deployment refused. Cannot validate the proposed Compose and nginx configuration.")
