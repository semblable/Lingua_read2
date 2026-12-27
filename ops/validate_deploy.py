"""Read the resolved Compose JSON on stdin. Never log it or its values."""
import ipaddress
import json
from pathlib import Path
import re
import sys


def require(condition, reason):
    if not condition:
        raise SystemExit("::error::Deployment refused. " + reason)


def positive(value, maximum):
    return re.fullmatch(r"[1-9][0-9]{0,9}", value or "") and int(value) <= maximum


def maintenance(api, saved, template):
    control = Path("secrets/maintenance-ip")
    require(not control.is_symlink(), "Invalid maintenance file.")
    try:
        control.stat()
    except FileNotFoundError:
        require(saved != "unmarked", "Set secrets/maintenance-ip before the first production upgrade.")
        return template
    require(control.is_file() and control.stat().st_size <= 64, "Invalid maintenance file.")
    owner = control.read_text(encoding="ascii").strip()
    if owner != "closed":
        # One direct client only. Never trust a forwarded header or a network range.
        address = ipaddress.ip_address(owner)
        require("%" not in owner and address.is_global and not address.is_multicast,
                "Use closed or one public client IP for maintenance.")
        owner = str(address)
    require(api.get("ExternalWrites__Disabled") == api.get("NewsFeeds__Disabled") == "true"
            and api.get("Discord__Enabled") == "false", "Pause scheduled integrations for maintenance.")
    require(all(template.count(key) == 1 for key in ("# MAINTENANCE_MAP", "# MAINTENANCE_GATE")),
            "Missing maintenance template.")
    # Keep the original request URI across the internal redirect to index.html.
    # Only the smoke check needs public access while the installation is paused.
    entry = "" if owner == "closed" else f"{owner} 1;"
    rules = """geo $maintenance_owner {
        default 0;
        %s
    }
    map "$maintenance_owner:$request_method:$request_uri" $maintenance_block {
        default 1;
        ~^1: 0;
        ~^0:(GET|HEAD):(/|/healthz|/api/Health|/api/Health/ready)$ 0;
    }""" % entry
    return template.replace("# MAINTENANCE_MAP", rules).replace(
        "# MAINTENANCE_GATE", "if ($maintenance_block) { return 503; }")


def redirect(api, template):
    origin = api.get("Auth__PublicOrigin", "")
    label = r"[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?"
    match = re.fullmatch(rf"https://({label}(?:\.{label})+)", origin)
    require(match and len(match[1]) <= 249 and match[1].split(".")[-1].isalpha(),
            "Use the canonical HTTPS DNS origin on port 443 without a path or trailing slash.")
    host = match[1]
    alternate = host[4:] if host.startswith("www.") else "www." + host
    require("." in alternate, "Invalid alternate DNS name.")
    marker = "# ONLINE_CANONICAL_REDIRECT"
    require(template.count(marker) == 1, "Missing canonical redirect template.")
    return template.replace(marker, f"""server {{
        listen 8080;
        listen 8443 ssl;
        server_name {alternate};
        ssl_certificate /etc/nginx/certs/fullchain.pem;
        ssl_certificate_key /etc/nginx/certs/privkey.pem;
        return 308 {origin}$request_uri;
    }}""")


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
    create_alias = False
    if staging:
        require(not settings.get("EXTERNAL_HEALTH_URL") and api.get("ExternalWrites__Disabled") == "true",
                "Staging isolation is missing.")
        require(not config.parent.is_symlink() and not config.is_symlink(), "Unexpected staging alias path.")
        alias = b"[gdrive]\ntype = alias\nremote = /backups/staging-local\n"
        create_alias = not config.exists()
        if not create_alias:
            require(config.is_file() and config.read_bytes() == alias, "Unexpected staging alias contents.")
    else:
        require(not config.parent.is_symlink() and not config.is_symlink() and config.is_file()
                and config.stat().st_size > 0, "Missing or unsafe production backup configuration.")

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

    # Render in memory. A rejected deployment must leave the template and
    # staging backup configuration untouched, including on first deployment.
    template = nginx.read_text(encoding="utf-8")
    rendered = template if staging else maintenance(api, saved, template)
    if mode == "online":
        rendered = redirect(api, rendered)
    if create_alias:
        config.parent.mkdir(mode=0o700, exist_ok=True)
        with config.open("xb") as file:
            file.write(alias)
    if rendered != template:
        nginx.write_text(rendered, encoding="utf-8")
    return config


if __name__ == "__main__":
    try:
        print(validate(json.load(sys.stdin)["services"], sys.argv[1], sys.argv[2], Path(sys.argv[3])))
    except (ValueError, KeyError, TypeError, OSError, AttributeError):
        sys.exit("::error::Deployment refused. Cannot validate the proposed Compose and nginx configuration.")
