#!/usr/bin/env python3
"""Exercise the actual remote shell guard blocks without contacting a deployment."""
import json
import os
from pathlib import Path
import subprocess
import sys
import textwrap
import uuid

workflow = (Path(__file__).resolve().parents[1] / ".github/workflows/_deploy.yml").read_text(encoding="utf-8")
bash = "C:/Program Files/Git/bin/bash.exe" if os.name == "nt" else "bash"


def block(name):
    source = workflow.split(f"# BEGIN {name}", 1)[1].split(f"# END {name}", 1)[0]
    return textwrap.dedent(source)


def check(name, script, expected, **settings):
    env = dict(os.environ, MSYS_NO_PATHCONV="1", **settings)
    code = "set -euo pipefail\n" + script + "\necho 'guard passed'\n"
    result = subprocess.run([bash, "--noprofile", "--norc", "-c", code], capture_output=True,
                            text=True, timeout=40, env=env)
    if (result.returncode == 0) != expected or ("guard passed" in result.stdout) != expected:
        raise AssertionError(f"{name} returned {result.returncode}\n{result.stdout}\n{result.stderr}")
    print(f"ok {name}")


db = r"""
sleep() { :; }
dc() {
  case "$*" in
    *pg_isready*) [ "$CASE" != timeout ] ;;
    *__EFMigrationsHistory*)
      case "$CASE" in
        history_error) return 2 ;;
        history_empty) return 0 ;;
        old_image|current_image) echo t ;;
        *) echo f ;;
      esac ;;
    *psql*)
      case "$CASE" in
        query_error) return 2 ;;
        empty) return 0 ;;
        unexpected) echo unknown ;;
        multiline) printf 't\nf\n' ;;
        unmarked) echo f ;;
        *) echo t ;;
      esac ;;
    *"run --rm"*)
      case "$*" in
        *UpgradeAccountKeysAndTags*) test "$CASE" = current_image ;;
        *AddAccountModes*) test "$CASE" = compatible || test "$CASE" = old_image ;;
        *) exit 99 ;;
      esac ;;
    *) exit 99 ;;
  esac
}
""" + block("account schema guard")
for case in ("timeout", "query_error", "empty", "unexpected", "multiline", "incompatible", "compatible",
             "unmarked", "history_error", "history_empty", "old_image", "current_image"):
    check(case, db, case in ("compatible", "unmarked", "current_image"), CASE=case)

# Use only a newly allocated volume and isolated containers. No project .env,
# Docker socket mount, database, network, or access to the user's backup data.
image = sys.argv[1]
volume = "lingua-guard-" + uuid.uuid4().hex
fixture = json.dumps({"volumes": {"backup_data": {"name": volume}}, "services": {"backup": {"image": image}}})
guard = r"""
DOCKER=docker
dc() {
  case "$*" in
    *"ps -q backup") if [ "$CASE" = inspect_error ]; then return 2; fi; echo "$RUNNING" ;;
    *"ps -aq backup") echo "$ANY_ID" ;;
    *"config --format json") echo "$CONFIG" ;;
    *) exit 99 ;;
  esac
}
"""
if os.name == "nt":
    guard += 'python3() { python "$@"; }\n'
guard += block("refresh guard") + r"""
require_refresh_guard
if [ -n "${guard_pid:-}" ]; then
  # The refresh process in a different container cannot take the lock.
  if docker run --rm --network none -v "$VOL:/backups" --entrypoint sh "$IMAGE" -ec \
      'exec 9>/backups/.refresh-from-prod.lock; flock -n 9'; then
    echo "second lock acquired unexpectedly" >&2
    exit 1
  fi
  exec {guard_input}>&-
  wait "$guard_pid"
fi
"""


def docker(*args):
    return subprocess.check_output(["docker", *args], text=True, timeout=40).strip()


def test(name, expected, running="", stopped=""):
    check(name, guard, expected, CASE=name, RUNNING=running, ANY_ID=running or stopped,
          CONFIG=fixture, VOL=volume, IMAGE=image)


def helper(command):
    docker("run", "--rm", "--network", "none", "-v", volume + ":/backups", "--entrypoint", "sh", image, "-ec", command)


test("first_install", True)
test("inspect_error", False)
test("missing_volume", False, stopped="old")
docker("volume", "create", volume)
sidecar = None
try:
    args = ("--network", "none", "-v", volume + ":/backups", "--entrypoint", "sh", image)
    sidecar = docker("run", "-d", *args, "-c", "sleep 120")
    test("running_clean", True, running=sidecar)
    helper("mkdir /backups/prod-refresh; touch /backups/prod-refresh/cutover")
    test("running_interrupted", False, running=sidecar)
    docker("stop", "-t", "1", sidecar)
    test("stopped_interrupted", False, stopped=sidecar)
    docker("rm", sidecar)
    sidecar = None
    test("removed_interrupted", False)
    helper("rm /backups/prod-refresh/cutover")
    test("recovered", True)
    sidecar = docker("run", "-d", *args, "-ec",
                     "exec 9>/backups/.refresh-from-prod.lock; flock -n 9; touch /tmp/locked; sleep 120")
    docker("exec", sidecar, "sh", "-ec", "until test -f /tmp/locked; do sleep 0.1; done")
    test("active_refresh", False, running=sidecar)
    docker("rm", "-f", sidecar)
    sidecar = docker("run", "-d", *args, "-ec", "echo old >/refresh-from-prod.sh; sleep 120")
    test("upgrade_old_sidecar", True, running=sidecar)
finally:
    if sidecar:
        docker("rm", "-f", sidecar)
    docker("volume", "rm", volume)
