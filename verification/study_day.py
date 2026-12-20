"""Two real UTC study days in a stopped-between-visits synthetic Compose stack.

Run from a private, empty directory with a local Docker daemon. No external
mail, host data or wall-clock override.
"""
import argparse
from datetime import datetime, timedelta, timezone
import http.client
import json
import os
from pathlib import Path
import re
import secrets
import socket
import subprocess
import time

HERE = Path(__file__).resolve().parent
STATE = Path("study-day.json")
ORIGIN = "https://web:8443"
PASSWORD = "synthetic-only-credential"
READERS = ["first@example.test", "second@example.test"]


def require(value, message):
    if not value:
        raise RuntimeError(message)
    return value


class Stack:
    def __init__(self, state):
        self.online = state["mode"] == "online"
        self.port = int(state["port"])
        name = state["project"]
        require(re.fullmatch("linguaread-day-[0-9a-f]{12}", name), "Unknown project")
        overlay = "compose.online.yml" if self.online else "compose.profiles.yml"
        self.command = ["docker", "compose", "--env-file", str(Path("empty.env").resolve()), "-p", name,
                        "-f", str(HERE / "compose.yml"), "-f", str(HERE / overlay),
                        "-f", str(Path("limits.json").resolve())]

    def compose(self, *args, data=None):
        env = dict(os.environ, VERIFY_PORT=str(self.port), VERIFY_PLAYWRIGHT_VERSION="unused")
        return subprocess.run(self.command + list(args), check=True, timeout=360, env=env,
                              input=data, capture_output=True, encoding="utf-8").stdout

    def inside(self, *args, data=None):
        return self.compose("exec", "-T", "api", *args, data=data)

    def start(self, first):
        if first:
            self.compose("up", "-d", "--no-build", "--wait", "--wait-timeout", "300")
        else:
            # Keep the original certificate, keys, images and volumes.
            for service in ["db", *(["mail"] if self.online else []), "api", "web"]:
                container = self.compose("ps", "-aq", service).strip()
                require(re.fullmatch("[0-9a-f]{12,64}", container), "Missing original service")
                subprocess.run(["docker", "start", container], check=True, timeout=90, capture_output=True)
                if service == "db":
                    for _ in range(60):
                        if subprocess.check_output(["docker", "inspect", "-f", "{{.State.Health.Status}}",
                                                    container]).strip() == b"healthy":
                            break
                        time.sleep(1)
                    else:
                        raise RuntimeError("The study database did not recover")
        rows = [json.loads(row) for row in self.compose("ps", "--format", "json").splitlines()]
        bindings = [(row["Service"], p["URL"], p["PublishedPort"], p["TargetPort"])
                    for row in rows for p in row.get("Publishers") or [] if p["PublishedPort"]]
        require(bindings == ([] if self.online else [("web", "127.0.0.1", self.port, 8080)]),
                "Unexpected published ports")
        for _ in range(120):
            try:
                status = Client(self).call("/auth/status")
                break
            except (OSError, RuntimeError, subprocess.CalledProcessError):
                time.sleep(1)
        else:
            raise RuntimeError("Account discovery failed")
        require(status["accountMode"] == ("online" if self.online else "shared-local")
                and not status["isAuthenticated"], "Unexpected account mode or credentials")

    def proof(self, address, purpose):
        def read(path):
            return json.loads(self.inside("curl", "-qfsS", "--max-time", "10",
                                          "http://mail:8025/api/v1/" + path))
        for _ in range(20):
            for entry in read("messages")["messages"]:
                if [r["Address"] for r in entry["To"]] == [address]:
                    body = read("message/" + entry["ID"])["Text"]
                    match = re.search(re.escape(ORIGIN + "/#account=" + purpose + "&token=") + r"([\w-]+)", body)
                    if match:
                        return match[1]
            time.sleep(.5)
        raise RuntimeError("No matching synthetic mail")


class Client:
    def __init__(self, stack):
        self.stack = stack
        self.headers = {"X-LinguaRead-Protocol": "1", "X-Requested-With": "XMLHttpRequest",
                        "Origin": ORIGIN if stack.online else f"http://localhost:{stack.port}"}

    def call(self, path, body=None, method=None, expect=(200, 201, 204)):
        method = method or ("GET" if body is None else "POST")
        headers = {**self.headers, "Content-Type": "application/json"}
        payload = json.dumps(body) if body is not None else None
        if self.stack.online:
            # No published ports. Send proofs, passwords and cookies only on stdin.
            config = [f"header = {json.dumps(key + ': ' + value)}" for key, value in headers.items()]
            if payload:
                config.append("data = " + json.dumps(payload))
            raw = self.stack.inside("curl", "-qsiS", "--cacert", "/authority/ca.pem", "--max-time", "30",
                                    "-X", method, "-K", "-", ORIGIN + "/api" + path, data="\n".join(config) + "\n")
            head, raw = raw.split("\n\n", 1)
            code = int(head.split()[1])
            cookie = next((line.split(": ", 1)[1] for line in head.splitlines()
                           if line.lower().startswith("set-cookie: ")), "")
        else:
            conn = http.client.HTTPConnection("127.0.0.1", self.stack.port, timeout=30)
            try:
                conn.request(method, "/api" + path, payload, {**headers, "Host": f"localhost:{self.stack.port}"})
                response = conn.getresponse()
                code, raw, cookie = response.status, response.read(), response.getheader("Set-Cookie", "")
            finally:
                conn.close()
        require(code in expect, f"{path} returned {code}")
        if code >= 400:
            return
        result = json.loads(raw) if raw else None
        if path in ("/auth/login", "/auth/profiles/select"):
            self.headers.update({"Cookie": require(cookie, "No session cookie").split(";")[0],
                                 "X-LinguaRead-Context": result["sessionContext"]})
        return result


def enroll(stack):
    if not stack.online:
        client = Client(stack)
        require(not client.call("/auth/profiles"), "Expected empty profile picker")
        return [client.call("/auth/profiles", {"displayName": f"Reader {i}", "password": PASSWORD})["id"]
                for i in range(2)]
    host = ("dotnet", "LinguaReadApi.dll", "host")
    installation = re.search(r"Installation ([a-f0-9-]{36}) \(online\)", stack.inside(*host, "status"))[1]
    token = re.search(r"#account=bootstrap&token=([\w-]+)", stack.inside(*host, "bootstrap", installation))[1]
    op = Client(stack)
    operator = "operator@example.test"
    op.call("/auth/online/bootstrap", {"email": operator, "token": token})
    op.call("/auth/online/verify", {"token": stack.proof(operator, "verify"), "password": PASSWORD})
    op.call("/auth/login", {"email": operator, "password": PASSWORD})
    controls = {"issuanceEnabled": True, "redemptionEnabled": True, "learnerAccessEnabled": True}
    op.call("/accounts/controls", controls, "PUT")
    for address in READERS:
        op.call("/accounts/invites", {"email": address})
        reader = Client(stack)
        reader.call("/auth/online/enroll", {"token": stack.proof(address, "enroll")})
        reader.call("/auth/online/verify", {"token": stack.proof(address, "verify"), "password": PASSWORD})
    op.call("/accounts/controls", {**controls, "issuanceEnabled": False, "redemptionEnabled": False}, "PUT")
    op.call("/auth/logout", {})
    return READERS


def visit(stack, state, first):
    if first:
        state["readers"] = enroll(stack)
        state["cards"] = []
    clients, cards = [], []
    for i, reader in enumerate(state["readers"]):
        client = Client(stack)
        if stack.online:
            client.call("/auth/login", {"email": reader, "password": PASSWORD})
        else:
            client.call("/auth/profiles/select", {"profileId": reader, "password": PASSWORD})
        lang = next(row["languageId"] for row in client.call("/languages") if row["name"] == "Spanish")
        definition = f"private definition {i}"
        if first:
            client.call("/usersettings", {"defaultLanguageId": lang, "srsDayStartHour": 0,
                                         "srsMaxIntervalDays": 1}, "PUT")
            client.call(f"/srs/decks/{lang}/cards", {"term": "gato", "translation": definition})
        card, = client.call(f"/srs/due?languageId={lang}")
        require(card["translation"] == definition, "Wrong definition")
        if first:
            state["cards"].append(card["srsCardReviewId"])
        require(card["srsCardReviewId"] == state["cards"][i], "Card changed")
        cards.append((card, lang))
        clients.append(client)
    require(len(set(state["cards"])) == 2, "Expected independent cards")
    for i, (card, lang) in enumerate(cards):
        event = {"srsCardReviewId": card["srsCardReviewId"], "schedulingRevision": card["schedulingRevision"],
                 "grade": 3, "clientEventId": "real-study-day-" + state["date"] + ("-1" if first else "-2")}
        # A reader who already graded their own card with this event ID
        # would hit the cross-card replay guard before the ownership check.
        clients[1-i].call("/srs/review", {**event, "clientEventId": "peer-" + event["clientEventId"]},
                          expect=(404,))
        result = clients[i].call("/srs/review", event)
        require(not clients[i].call(f"/srs/due?languageId={lang}"), "Graded card still due")
        require(result["srsReviewLogId"] == clients[i].call("/srs/last-review")["srsReviewLogId"], "Grade lost")
        tomorrow = datetime.now(timezone.utc).date() + timedelta(days=1)
        require(result["nextReviewAt"][:10] == str(tomorrow), "Unexpected next study day")
        print(f"Reader {i+1} graded. Next due {result['nextReviewAt']}")
    for client in clients:
        client.call("/auth/logout", {})


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=["begin", "resume", "clean"])
    parser.add_argument("--mode", choices=["online", "shared-local"])
    parser.add_argument("--tag", help="Cached GHCR tag (sha-xxxxxxx), or local to build from this checkout")
    args = parser.parse_args()
    first = args.action == "begin"
    today = datetime.now(timezone.utc).date()
    if first:
        require(args.mode and re.fullmatch("local|sha-[0-9a-f]{7}", args.tag or ""), "Specify mode and image tag")
        require(not STATE.exists() and not Path("limits.json").exists(), "Use a fresh private directory")
        with socket.socket() as sock:
            sock.bind(("127.0.0.1", 0))
            port = sock.getsockname()[1]
        state = {"date": str(today), "mode": args.mode, "tag": args.tag, "port": port,
                 "project": "linguaread-day-" + secrets.token_hex(6)}
        services = {key: {"mem_limit": f"{mb}m", "memswap_limit": f"{mb*2}m", "cpus": cpu}
                    for key, mb, cpu in [("db", 160, .65), ("api", 320, .85), ("web", 64, .2)]}
        if args.tag != "local":
            for key, image in [("web", "nginx"), ("api", "api")]:
                services[key]["image"] = f"ghcr.io/semblable/lingua-read-{image}:{args.tag}"
                services[key]["pull_policy"] = "never"
        if args.mode == "online":
            services["mail"] = {"mem_limit": "64m", "cpus": .2}
        Path("empty.env").touch(exist_ok=False)
        Path("limits.json").write_text(json.dumps({"services": services}))
        STATE.write_text(json.dumps(state))
    else:
        state = json.loads(STATE.read_text())
    stack = Stack(state)
    if args.action == "clean":
        stack.compose("down", "--volumes", "--rmi", "local")
        print("Removed", state["project"])
        return
    if not first:
        require(str(today - timedelta(days=1)) == state["date"] and "cards" in state,
                "Resume only on the next UTC date after a completed first visit")
    try:
        if first and args.tag == "local":
            stack.compose("build", "api", "web")
        stack.start(first)
        visit(stack, state, first)
        STATE.write_text(json.dumps(state))
        print(state["mode"], state["tag"], datetime.now(timezone.utc).isoformat(), "visit verified")
    finally:
        stack.compose("stop")


if __name__ == "__main__":
    main()
