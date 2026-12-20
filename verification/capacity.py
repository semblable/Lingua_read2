"""Measure synthetic shared-local study and EPUB imports through the production proxy.

Run with Python 3.10+ and local Docker images. Both stacks are disposable. The
disk-full test mounts a private 4 MiB tmpfs in place of its EPUB media volume.
"""

import argparse
from collections import Counter, defaultdict
from concurrent.futures import ThreadPoolExecutor
from contextlib import contextmanager
from datetime import datetime, timezone
import http.client
import io
import json
import math
import os
from pathlib import Path
import random
import socket
import struct
import subprocess
import tempfile
from threading import Barrier, Event
import time
import uuid
import zipfile
import zlib


HERE = Path(__file__).resolve().parent
MIB = 1024 * 1024
MEDIA = "/app/wwwroot/epub_assets"
CAPS = {"api": (0.85, 384), "db": (0.65, 160), "web": (0.20, 64)}
ROUNDS = 6
REVIEWS = 18
SENTENCE = "El gato mira la luna mientras su amiga camina por la plaza."


def require(condition, detail):
    if not condition:
        raise RuntimeError(detail)


def docker(*args, env=None, timeout=30):
    return subprocess.run(["docker", *args], env=env, timeout=timeout, check=True,
                          capture_output=True, text=True).stdout.strip()


class Stack:
    def __init__(self, path, args, fault):
        name = f"linguaread-capacity-{uuid.uuid4().hex[:12]}"
        with socket.socket() as sock:
            sock.bind(("127.0.0.1", 0))
            self.port = sock.getsockname()[1]
        self.env = {**os.environ, "VERIFY_PORT": str(self.port)}
        services = {}
        for service, (cpus, memory) in CAPS.items():
            services[service] = {
                "cpus": cpus, "mem_limit": f"{memory}m", "memswap_limit": f"{memory * 2}m",
                "logging": {"driver": "local"},
            }
        services["api"]["image"] = args.api_image
        services["web"]["image"] = args.web_image
        if fault:
            services["api"]["volumes"] = [{"type": "tmpfs", "target": MEDIA,
                                           "tmpfs": {"size": 4 * MIB, "mode": 0o1777}}]
        override = path / f"{name}.json"
        override.write_text(json.dumps({"services": services}), encoding="utf-8")
        self.command = ["compose", "--env-file", str(path / "empty.env"), "-p", name,
                        "-f", str(HERE / "compose.yml"), "-f", str(HERE / "compose.profiles.yml"),
                        "-f", str(override)]

    def compose(self, *args, timeout=30):
        return docker(*self.command, *args, env=self.env, timeout=timeout)

    def command_in(self, service, *args):
        return self.compose("exec", "-T", service, *args)

    def start(self):
        self.compose("up", "--detach", "--no-build", "--pull", "never", timeout=120)
        self.ids = {service: self.compose("ps", "-aq", service) for service in CAPS}
        client = Client(self.port)
        deadline = time.monotonic() + 120
        while time.monotonic() < deadline:
            try:
                if client.request("/api/health/ready", timeout=3)[0] == 200:
                    status = client.json("/api/auth/status")
                    require(status["accountMode"] == "shared-local", "Expected a shared-local installation")
                    require(client.json("/api/auth/profiles") == [], "Expected an empty synthetic installation")
                    break
            except OSError:
                pass
            time.sleep(1)
        else:
            raise RuntimeError("The isolated stack did not become ready")

    def disk(self):
        database = self.command_in("db", "psql", "-U", "fixture", "-d", "fixture", "-Atc",
                                   "SELECT pg_database_size(current_database())")
        disk = self.command_in("db", "df", "-Pk", "/var/lib/postgresql").splitlines()[-1].split()
        media = self.command_in("api", "du", "-sk", MEDIA).split()[0]
        return {"database_bytes": int(database), "media_allocated_bytes": int(media) * 1024,
                "docker_filesystem_free_bytes": int(disk[3]) * 1024}

    def state(self):
        return {service: json.loads(docker("inspect", "--format", "{{json .State}}", container))
                for service, container in self.ids.items()}


@contextmanager
def isolated_stack(path, args, fault=False):
    stack = Stack(path, args, fault)
    try:
        stack.start()
        yield stack
    finally:
        stack.compose("down", "--volumes", "--timeout", "10", timeout=75)


class Client:
    def __init__(self, port):
        self.port = port
        self.headers = {"Origin": f"http://localhost:{port}", "Host": f"localhost:{port}",
                        "X-LinguaRead-Protocol": "1", "X-Requested-With": "XMLHttpRequest"}

    def request(self, path, body=None, content_type=None, timeout=90):
        if isinstance(body, dict):
            body, content_type = json.dumps(body).encode(), "application/json"
        headers = self.headers.copy()
        if content_type:
            headers["Content-Type"] = content_type
        connection = http.client.HTTPConnection("127.0.0.1", self.port, timeout=timeout)
        try:
            connection.request("POST" if body is not None else "GET", path, body, headers)
            response = connection.getresponse()
            return response.status, response.read(), response.headers
        finally:
            connection.close()

    def json(self, path, body=None):
        status, data, _ = self.request(path, body)
        require(status in (200, 201), f"{path} returned {status}: {data[:300]!r}")
        return json.loads(data)

    def select(self, owner):
        status, body, headers = self.request("/api/auth/profiles/select", {"profileId": owner})
        require(status == 200, f"Profile selection returned {status}: {body[:300]!r}")
        self.headers["Cookie"] = headers["Set-Cookie"].split(";", 1)[0]
        self.headers["X-LinguaRead-Context"] = json.loads(body)["sessionContext"]

    @classmethod
    def profile(cls, port, name):
        client = cls(port)
        client.owner = client.json("/api/auth/profiles", {"displayName": name})["id"]
        client.select(client.owner)
        client.language = next(item["languageId"] for item in client.json("/api/languages")
                               if item["name"] == "Spanish")
        return client

    def upload(self, fixture, title, filename="fixture.epub"):
        boundary = "linguaread-synthetic-epub"
        fields = {"LanguageId": self.language, "TitleOverride": title, "SplitMethod": "chapter"}
        prefix = "".join(f'--{boundary}\r\nContent-Disposition: form-data; name="{key}"\r\n\r\n{value}\r\n'
                         for key, value in fields.items())
        prefix += f'--{boundary}\r\nContent-Disposition: form-data; name="File"; filename="{filename}"\r\n\r\n'
        body = b"".join((prefix.encode(), fixture, f"\r\n--{boundary}--\r\n".encode()))
        return self.request("/api/books/upload", body, f"multipart/form-data; boundary={boundary}")[:2]


def png(rng):
    def chunk(name, data):
        return struct.pack(">I", len(data)) + name + data + struct.pack(">I", zlib.crc32(name + data))

    size = 512
    rows = b"".join(b"\0" + rng.randbytes(size * 3) for _ in range(size))
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", size, size, 8, 2, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(rows)) + chunk(b"IEND", b""))


def epub(chapters):
    buffer = io.BytesIO()
    rng = random.Random(389)
    manifest, spine, navigation = [], [], []
    with zipfile.ZipFile(buffer, "w", zipfile.ZIP_DEFLATED) as archive:
        archive.writestr("mimetype", "application/epub+zip", zipfile.ZIP_STORED)
        archive.writestr("META-INF/container.xml", """<?xml version="1.0"?>
<container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container"><rootfiles>
<rootfile full-path="book.opf" media-type="application/oebps-package+xml"/></rootfiles></container>""")
        for index in range(chapters):
            manifest.append(f'<item id="chapter{index}" href="chapter{index}.xhtml" media-type="application/xhtml+xml"/>')
            manifest.append(f'<item id="image{index}" href="plate{index}.png" media-type="image/png"/>')
            spine.append(f'<itemref idref="chapter{index}"/>')
            navigation.append(f'<li><a href="chapter{index}.xhtml">Capítulo {index + 1}</a></li>')
            archive.writestr(f"plate{index}.png", png(rng), zipfile.ZIP_STORED)
            paragraphs = "".join(f"<p>{(SENTENCE + ' ') * 10}</p>" for _ in range(10))
            archive.writestr(f"chapter{index}.xhtml", f"""<html xmlns="http://www.w3.org/1999/xhtml"><head>
<title>Capítulo {index + 1}</title></head><body><h1>Capítulo {index + 1}</h1>
<img src="plate{index}.png" alt="Ilustración original"/>{paragraphs}</body></html>""")
        archive.writestr("nav.xhtml", f"""<html xmlns="http://www.w3.org/1999/xhtml"
xmlns:epub="http://www.idpf.org/2007/ops"><head><title>Contents</title></head>
<body><nav epub:type="toc"><ol>{''.join(navigation)}</ol></nav></body></html>""")
        archive.writestr("book.opf", f"""<package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="id">
<metadata xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:title>La plaza de noche</dc:title>
<dc:identifier id="id">linguaread-synthetic-capacity</dc:identifier><dc:language>es</dc:language>
<meta property="dcterms:modified">2026-01-01T00:00:00Z</meta></metadata>
<manifest><item id="nav" href="nav.xhtml" media-type="application/xhtml+xml" properties="nav"/>{''.join(manifest)}</manifest>
<spine>{''.join(spine)}</spine></package>""")
    return buffer.getvalue()


def load_cards(client):
    terms = [f"gato{chr(ord('a') + index)}" for index in range(REVIEWS)]
    status, body = client.upload(" ".join(terms).encode(), "Review seed", "fixture.txt")
    require(status == 201, f"Study fixture import returned {status}: {body[:300]!r}")
    book_id = json.loads(body)["bookId"]
    text_id = client.json(f"/api/books/{book_id}")["parts"][0]["textId"]
    for term in terms:
        word = client.json("/api/words", {"textId": text_id, "term": term, "translation": "cat", "status": 2})
        client.json("/api/srs/mine", {"wordId": word["wordId"], "sentence": f"{term} mira la luna.",
                                     "textId": text_id, "textTitle": "Review seed"})


def latency(records):
    grouped = defaultdict(list)
    for operation, status, start, end in records:
        grouped[operation].append((status, (end - start) * 1000))
    result = {}
    for operation, values in grouped.items():
        times = sorted(duration for _, duration in values)
        errors = sum(status not in (200, 201) for status, _ in values)
        result[operation] = {"requests": len(times), "errors": errors, "error_rate": errors / len(times),
                             "statuses": dict(Counter(status for status, _ in values)),
                             "p50_ms": round(times[math.ceil(0.50 * len(times)) - 1], 1),
                             "p95_ms": round(times[math.ceil(0.95 * len(times)) - 1], 1),
                             "max_ms": round(times[-1], 1)}
    return result


def sample_resources(services, done):
    samples = defaultdict(list)
    while not done.is_set():
        rows = docker("stats", "--no-stream", "--no-trunc", "--format", "{{json .}}", *services.values())
        services_by_id = {container: service for service, container in services.items()}
        for line in rows.splitlines():
            row = json.loads(line)
            ram = row["MemUsage"].split(" / ")[0]
            unit = next(unit for unit in ("GiB", "MiB", "KiB", "B") if ram.endswith(unit))
            ram_bytes = float(ram[:-len(unit)]) * {"GiB": MIB * 1024, "MiB": MIB, "KiB": 1024, "B": 1}[unit]
            samples[services_by_id[row["ID"]]].append((float(row["CPUPerc"].removesuffix("%")), ram_bytes))
        done.wait(0.25)
    return {service: {"samples": len(points), "max_cpu_percent_one_core": max(cpu for cpu, _ in points),
                      "mean_cpu_percent_one_core": round(sum(cpu for cpu, _ in points) / len(points), 2),
                      "max_ram_mib": round(max(ram for _, ram in points) / MIB, 2)}
            for service, points in samples.items()}


def checked_book(client, peer, body):
    book = json.loads(body)
    book_path = f"/api/books/{book['bookId']}"
    require(client.json(book_path)["parts"], "Imported book has no text parts")
    cover = "/" + book["coverImagePath"].lstrip("/")
    status, image, _ = client.request(cover)
    require(status == 200 and image.startswith(b"\x89PNG\r\n\x1a\n"), "Owner cannot read the imported artwork")
    require(peer.request(book_path)[0] == 404 and peer.request(cover)[0] == 404, "Peer obtained access to imported data")


def workload(stack, big, small):
    baseline = stack.disk()
    require(baseline["docker_filesystem_free_bytes"] >= 1024 * MIB, "Need 1 GiB free on the Docker filesystem")
    importers = [Client.profile(stack.port, f"Importer {index}") for index in range(2)]
    readers = [Client.profile(stack.port, f"Reader {index}") for index in range(2)]
    for reader in readers:
        load_cards(reader)
    before = stack.disk()
    records, checks, failures = [], [], []
    ready = Barrier(5)
    done = Event()

    def timed(operation, request):
        started = time.monotonic()
        try:
            status, body, *_ = request()
        except (OSError, http.client.HTTPException):
            records.append((operation, "transport_error", started, time.monotonic()))
            return None, b""
        records.append((operation, status, started, time.monotonic()))
        return status, body

    def imports(client, peer):
        created = []
        ready.wait(10)
        start = time.monotonic()
        for index in range(ROUNDS):
            status, body = timed("epub_import", lambda: client.upload(big, f"Illustrated book {index + 1}"))
            if status == 201:
                created.append(body)
            elif len(failures) < 10:
                failures.append(f"epub_import returned {status}: {body[:200]!r}")
            if index < ROUNDS - 1:
                time.sleep(max(0, start + (index + 1) * 3 - time.monotonic()))
        checks.extend((client, peer, body) for body in created)

    def study(client):
        last_review = None
        ready.wait(10)
        start = time.monotonic()
        for index in range(REVIEWS):
            status, body = timed("srs_due", lambda: client.request(f"/api/srs/due?languageId={client.language}&limit=1"))
            cards = json.loads(body) if status == 200 else []
            if cards:
                event = {"srsCardReviewId": cards[0]["srsCardReviewId"], "grade": 3,
                         "clientEventId": str(uuid.uuid4())}
                status, body = timed("srs_grade", lambda: client.request("/api/srs/review", event))
                if status == 200:
                    review = json.loads(body)
                    require(review["stability"] > 0 and review["difficulty"] > 0, "FSRS did not grade the card")
                    last_review = review["srsReviewLogId"]
            else:
                failures.append(f"No card available during review {index + 1} (due response {status})")
            if index < REVIEWS - 1:
                time.sleep(max(0, start + index + 1 - time.monotonic()))
        fresh = Client(client.port)
        fresh.select(client.owner)
        require(last_review is not None and fresh.json("/api/srs/last-review")["srsReviewLogId"] == last_review,
                "Last SRS grade did not persist across sessions")

    with ThreadPoolExecutor(max_workers=5) as pool:
        monitor = pool.submit(sample_resources, stack.ids, done)
        try:
            jobs = [pool.submit(imports, client, importers[1 - index]) for index, client in enumerate(importers)]
            jobs += [pool.submit(study, reader) for reader in readers]
            ready.wait(10)
            started = time.monotonic()
            for job in jobs:
                job.result()
        finally:
            done.set()
        elapsed = time.monotonic() - started
        resources = monitor.result()

    after = stack.disk()
    for client, peer, body in checks:
        checked_book(client, peer, body)
    state = stack.state()
    quota = quota_check(stack, small, *importers)
    database_quota = database_quota_check(stack, small, importers[0], readers[0])
    imports_in_flight = [(start, end) for operation, _, start, end in records if operation == "epub_import"]
    overlapping_import_pairs = sum(first_start < second_end and second_start < first_end
                                   for index, (first_start, first_end) in enumerate(imports_in_flight)
                                   for second_start, second_end in imports_in_flight[index + 1:])
    overlapping_grades = sum(any(start < import_end and import_start < end
                                 for import_start, import_end in imports_in_flight)
                             for operation, _, start, end in records if operation == "srs_grade")
    result = {"duration_seconds": round(elapsed, 2), "http": latency(records), "resources": resources,
              "overlap": {"import_pairs": overlapping_import_pairs, "grades_during_import": overlapping_grades},
              "storage": {"before_setup": baseline, "before_load": before, "after_load": after,
                          "load_delta_bytes": {key: after[key] - before[key] for key in after}},
              "containers": {service: {"oom_killed": value["OOMKilled"], "running": value["Running"]}
                             for service, value in state.items()}, "media_quota": quota,
              "database_quota": database_quota, "failures": failures}
    return result


def quota_check(stack, small, owner, peer):
    marker = f"{MEDIA}/{uuid.UUID(owner.owner)}/synthetic-quota-marker"
    stack.command_in("api", "truncate", "-s", "512M", marker)
    try:
        status, body = owner.upload(small, "Blocked by owner media quota")
        require(status == 409 and "storage limit reached" in json.loads(body)["message"],
                f"Wrong response when owner media is over quota: {status} {body[:300]!r}")
        peer_status, peer_body = peer.upload(small, "Peer import during owner quota rejection")
        require(peer_status == 201, f"Peer import failed while the owner was over quota: {peer_status}")
        checked_book(peer, owner, peer_body)
    finally:
        stack.command_in("api", "rm", "-f", "--", marker)
    recovered, recovered_body = owner.upload(small, "Import after owner media cleanup")
    require(recovered == 201, f"Owner import did not recover after freeing quota: {recovered}")
    checked_book(owner, peer, recovered_body)
    return {"owner_over_quota": status, "peer_success": peer_status, "after_cleanup": recovered}


def database_quota_check(stack, small, importer, reader):
    oid = stack.command_in("db", "psql", "-U", "fixture", "-d", "fixture", "-Atc",
                           "SELECT oid FROM pg_database WHERE datname = current_database()")
    require(oid.isascii() and oid.isdecimal(), "Unexpected OID for the synthetic database")
    marker = f'"$PGDATA/base/{oid}/synthetic-capacity-marker"'
    # PostgreSQL counts file lengths for pg_database_size. A sparse marker tests the
    # real admission threshold without allocating 10 GiB or altering table contents.
    stack.command_in("db", "sh", "-ec", f"truncate -s 10G {marker}")
    try:
        measured_bytes = stack.disk()["database_bytes"]
        require(measured_bytes >= 10 * MIB * 1024, "Synthetic marker did not trigger the logical database limit")
        status, body = importer.upload(small, "Blocked by database quota")
        require(status == 409 and "storage limit reached" in json.loads(body)["message"],
                f"Wrong response when database is over quota: {status} {body[:300]!r}")
        require(reader.json("/api/srs/last-review")["srsReviewLogId"] > 0,
                "Study history became unavailable at the database admission ceiling")
    finally:
        stack.command_in("db", "sh", "-ec", f"rm -f -- {marker}")
    recovered, body = importer.upload(small, "Import after database quota cleanup")
    require(recovered == 201, f"Import after freeing database quota returned {recovered}")
    checked_book(importer, reader, body)
    return {"logical_database_bytes": measured_bytes, "import_over_quota": status,
            "existing_review_readable": True, "after_cleanup": recovered}


def disk_full(stack, big, small, expected_status):
    owner = Client.profile(stack.port, "Disk fixture owner")
    peer = Client.profile(stack.port, "Disk fixture peer")
    capacity = stack.command_in("api", "df", "-k", MEDIA).splitlines()[-1].split()
    require(capacity[0] == "tmpfs" and int(capacity[1]) == 4096, "Expected the dedicated 4 MiB media tmpfs")
    status, error = owner.upload(big, "Exhausted verification media mount")
    log = stack.compose("logs", "--no-color", "api")
    require(status == expected_status and "No space left on device" in log,
            f"Expected media ENOSPC with HTTP {expected_status}, got HTTP {status}")
    if expected_status == 507:
        require(json.loads(error) == {"message": "There is not enough space to save this EPUB's images. "
                                                "Free space on the server or contact the host, then try again."},
                "Disk-full response must be actionable and free of private paths")
    require(owner.json("/api/books") == [], "Failed import left visible book metadata")
    require(not stack.command_in("api", "find", MEDIA, "-type", "f"), "Failed import left extracted files")
    recovered, body = owner.upload(small, "Import after disk-full cleanup")
    require(recovered == 201, f"Import after media ENOSPC returned {recovered}")
    checked_book(owner, peer, body)
    return {"limit_bytes": 4 * MIB, "exhaustion_http_status": status, "kernel_enospc": True,
            "partial_book_or_media": False, "recovery_http_status": recovered}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--api-image", required=True, help="locally available production API image")
    parser.add_argument("--web-image", required=True, help="locally available production web image")
    parser.add_argument("--expected-disk-full-status", type=int, choices=(500, 507), default=507,
                        help="use 500 only with a previously released image that predates the 507 fix")
    args = parser.parse_args()
    images = {service: docker("image", "inspect", "--format", "{{.Id}}", image)
              for service, image in {"api": args.api_image, "web": args.web_image, "db": "postgres:18.7"}.items()}
    host = json.loads(docker("info", "--format", "{{json .}}"))
    big, small = epub(12), epub(1)
    result = {"utc": datetime.now(timezone.utc).isoformat(), "image_ids": images,
              "host": {key: host[key] for key in ("NCPU", "MemTotal", "Architecture", "ServerVersion", "CgroupVersion")},
              "container_limits": {service: {"cpus": cpus, "ram_mib": memory, "ram_and_swap_mib": memory * 2}
                                   for service, (cpus, memory) in CAPS.items()},
              "epub": {"bytes": len(big), "chapters": 12, "images": 12, "small_bytes": len(small)}}
    with tempfile.TemporaryDirectory(prefix="linguaread-capacity-") as directory:
        path = Path(directory)
        (path / "empty.env").touch()
        with isolated_stack(path, args) as stack:
            result["mixed_workload"] = workload(stack, big, small)
        with isolated_stack(path, args, fault=True) as stack:
            result["disk_full"] = disk_full(stack, big, small, args.expected_disk_full_status)
    print(json.dumps(result, indent=2))
    measured = result["mixed_workload"]
    require(not measured["failures"] and all(item["errors"] == 0 for item in measured["http"].values()),
            "Unexpected errors under concurrent study/import workload")
    require(all(measured["overlap"].values()), "Study and import requests did not overlap")
    require(all(item["running"] and not item["oom_killed"] for item in measured["containers"].values()),
            "A container exited during the concurrent workload")


if __name__ == "__main__":
    main()
