"""Exercise a marked legacy backup with fresh, isolated Compose projects."""
import re

import smoke
from cutover import VOLUMES, check_legacy, legacy_snapshot, rehearse


def restore(source, target, _private):
    source.configure(candidate=True, initialize=True)
    source.compose("build", "api", "web")
    assert source.start()["needsSetup"]
    smoke.main()
    smoke.request("/api/usersettings", {"googleTranslateApiKey": "synthetic-preserved-secret"}, method="PUT")
    _, words, stats, hashes = legacy_snapshot()
    archive = smoke.request("/api/admin/backup", method="POST")[0]
    assert archive.startswith(b"PGDMP")
    source.stop()
    status = source.host("status").decode()
    installation = re.search(r"Installation ([a-f0-9-]{36}) \(legacy-owner\)", status)[1]
    files = source.tool("tar", "-c", "-C", "/app", *VOLUMES)

    # Booting a fresh target before copying the keys would create an unrelated
    # marker. Recover into an empty database, then test same-installation restore.
    target.configure(candidate=True, rotate=True)
    target.compose("up", "--detach", "--wait", "--no-build", "db")
    target.tool("tar", "-x", "-C", "/app", data=files)
    path = "/app/keys/synthetic.backup"
    target.tool("sh", "-ec", "umask 077; cat > /app/keys/synthetic.backup", data=archive)
    target.host("recover-installation", installation, "legacy-owner", "fixture", path, "RESTORE")
    assert not target.start()["authenticated"]
    check_legacy(words, stats, hashes)
    smoke.multipart("/api/admin/restore", {}, [("backupFile", "fixture.backup", "application/octet-stream", archive)])
    target.stop()
    assert not target.start()["authenticated"]
    check_legacy(words, stats, hashes)
    print("Offline recovery and in-app restore preserved vocabulary, audio, encrypted settings and SRS history.")


if __name__ == "__main__":
    rehearse(restore)
