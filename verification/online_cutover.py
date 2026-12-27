"""Convert a populated synthetic owner, enroll through internal mail, then roll back."""
import json
import os
import re
import time

import smoke
from cutover import CLIENT, OWNER, VOLUMES, check_legacy, legacy_snapshot, rehearse


def drill(source, rollback, private):
    package = CLIENT / "node_modules/@playwright/test/package.json"
    os.environ["VERIFY_PLAYWRIGHT_VERSION"] = json.loads(package.read_text(encoding="utf-8"))["version"]
    source.configure(candidate=True, initialize=True)
    print("Building the isolated legacy owner and online candidate", flush=True)
    source.compose("build", "api", "web")
    assert source.start()["needsSetup"]
    smoke.main()
    smoke.request("/api/usersettings", {"googleTranslateApiKey": "synthetic-preserved-secret"}, method="PUT")
    _, words, stats, hashes = legacy_snapshot()
    source.stop()
    status = source.host("status").decode()
    installation = re.search(r"Installation ([a-f0-9-]{36}) \(legacy-owner\)", status)[1]
    assert OWNER in status
    dump = source.compose("exec", "-T", "db", "pg_dump", "-Fc", "-U", "fixture", "fixture")
    files = source.tool("tar", "-c", "-C", "/app", *VOLUMES)
    assert b"keys/key-" in files and b"keys/installation.json" in files
    print("Checking the complete checkpoint on independent volumes", flush=True)
    rollback.configure(candidate=True, rotate=True)
    rollback.compose("up", "--detach", "--wait", "db")
    rollback.compose("exec", "-T", "db", "pg_restore", "--single-transaction", "--no-owner",
                     "-U", "fixture", "-d", "fixture", data=dump)
    rollback.tool("tar", "-x", "-C", "/app", data=files)
    rollback.tool("tar", "--compare", "-C", "/app", "-f", "-", data=files)
    assert installation in rollback.host("status").decode()
    rollback.host("revoke-all", installation)
    assert not rollback.start()["authenticated"]
    check_legacy(words, stats, hashes)
    rollback.stop()

    print("Checking the busy database refusal and online conversion", flush=True)
    # The online overlay drops the legacy ingress network from the Compose
    # model. Remove it while it is still visible, retaining all named volumes.
    source.compose("down")
    source.configure(candidate=True, mode="online")
    source.compose("up", "--detach", "--no-build", "--wait", "db")
    source.compose("--profile", "test", "build", "browser")
    convert = ("convert", installation, OWNER, "online", "synthetic-online-checkpoint")
    source.compose("exec", "-d", "db", "psql", "-U", "fixture", "-c", "SELECT pg_sleep(60)")
    for _ in range(40):
        if source.sql("SELECT count(*) FROM pg_stat_activity WHERE query = 'SELECT pg_sleep(60)'") == "1":
            break
        time.sleep(0.25)
    else:
        raise RuntimeError("Busy database fixture connection did not appear.")
    source.host(*convert, failure="other database connections")
    assert source.sql('SELECT "Mode" FROM "AccountInstallations"') == "legacy-owner"
    source.sql("SELECT pg_terminate_backend(pid, 5000) FROM pg_stat_activity WHERE query = 'SELECT pg_sleep(60)'")
    source.host(*convert)
    assert source.sql('SELECT "UserId" FROM "AccountAccess" WHERE "Role" = \'operator\' AND NOT "Enabled"') == OWNER
    assert source.sql('SELECT "Id" FROM "AccountInstallations" WHERE "Mode" = \'online\'') == installation
    source.compose("up", "--detach", "--no-build", "--wait", "--wait-timeout", "150")
    link = re.search(rb"^https://web:8443/#account=bootstrap&token=[\w-]+$", source.host("bootstrap", installation), re.M)[0]
    print("Enrolling the operator and checking restored study, audio, settings and learner isolation", flush=True)
    source.compose("run", "--rm", "--no-deps", "-T", "-e", "VERIFY_CONVERTED_AUDIO=" + next(iter(hashes.values())).hex(),
                   "browser", data=link + b"\n", timeout=380)
    assert source.sql('SELECT "UserId" FROM "AccountAccess" WHERE "Role" = \'operator\' AND "Enabled"') == OWNER
    source.stop()
    print("Returning to the verified pre-conversion stack", flush=True)
    rollback.start()
    check_legacy(words, stats, hashes)
    print("Online owner conversion and rollback passed.")


if __name__ == "__main__":
    rehearse(drill)
