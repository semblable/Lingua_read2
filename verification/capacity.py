"""Measure synthetic shared-local study and EPUB imports through the production proxy.

Run with Python 3.10+ and local Docker images. Both stacks are disposable. The
disk-full test mounts a private 4 MiB tmpfs in place of its EPUB media volume.
Use --sustained-seconds for the mixed workload alone, with cgroup measurements.
"""

import argparse
from collections import Counter, defaultdict
from concurrent.futures import ThreadPoolExecutor
from contextlib import contextmanager
from datetime import datetime, timezone
from functools import partial
import http.client
import io
import json
import math
import os
from pathlib import Path
import random
import signal
import socket
import struct
import subprocess
import sys
import tempfile
import threading
from threading import Barrier, Event
import time
import uuid
import zipfile
import zlib


HERE = Path(__file__).resolve().parent
MIB = 1024 * 1024
MEDIA = "/app/wwwroot/epub_assets"
CAPS = {"api": (0.85, 384), "db": (0.65, 160), "web": (0.20, 64)}
CHAPTERS = 12
ROUNDS = 6
REVIEWS = 18
IMPORT_PERIOD = 6
REVIEW_PERIOD = 3
SAMPLE_PERIOD = 2
WINDOW_SECONDS = 30
SENTENCE = "El gato mira la luna mientras su amiga camina por la plaza."

# Read counters from the container's own cgroups, bracketed by kernel uptime.
# Use shell builtins to keep the sampling processes small.
CGROUP_SAMPLE = r"""
while IFS=: read -r hierarchy controllers group; do
    [ "$group" = / ] || exit 1
done </proc/self/cgroup
capture() {
    [ -r "$2" ] || exit 1
    printf '[%s]\n' "$1"
    while IFS= read -r line; do printf '%s\n' "$line"; done <"$2"
}
read -r uptime _ </proc/uptime
printf '%s\n' "$uptime"
root=/sys/fs/cgroup
if [ "$1" = 2 ]; then
    for file in cpu.max cpu.stat memory.max memory.current memory.peak memory.stat \
        memory.swap.max memory.swap.current memory.events io.stat; do
        capture "$file" "$root/$file"
    done
else
    for file in cpu.cfs_quota_us cpu.cfs_period_us cpu.stat; do
        capture "$file" "$root/cpu/$file"
    done
    capture cpuacct.usage "$root/cpuacct/cpuacct.usage"
    for file in memory.limit_in_bytes memory.usage_in_bytes memory.max_usage_in_bytes \
        memory.stat memory.memsw.limit_in_bytes memory.failcnt memory.oom_control; do
        capture "$file" "$root/memory/$file"
    done
    for file in blkio.throttle.io_service_bytes blkio.throttle.io_serviced; do
        if [ -r "$root/blkio/$file" ]; then
            capture "$file" "$root/blkio/$file"
        fi
    done
fi
read -r uptime _ </proc/uptime
printf '[end]\n%s\n' "$uptime"
"""


def require(condition, detail):
    if not condition:
        raise RuntimeError(detail)


def docker(*args, env=None, timeout=30):
    return subprocess.run(["docker", *args], env=env, timeout=timeout, check=True,
                          capture_output=True, text=True).stdout.strip()


class Stack:
    def __init__(self, path, args, fault):
        self.name = f"linguaread-capacity-{uuid.uuid4().hex[:12]}"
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
            if getattr(args, "sustained_seconds", None):
                services[service]["cgroup"] = "private"
        services["api"]["image"] = args.api_image
        services["web"]["image"] = args.web_image
        if fault:
            services["api"]["volumes"] = [{"type": "tmpfs", "target": MEDIA,
                                           "tmpfs": {"size": 4 * MIB, "mode": 0o1777}}]
        override = path / f"{self.name}.json"
        override.write_text(json.dumps({"services": services}), encoding="utf-8")
        self.command = ["compose", "--env-file", str(path / "empty.env"), "-p", self.name,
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
        database_allocated = self.command_in("db", "du", "-sk", "/var/lib/postgresql").split()[0]
        media = self.command_in("api", "du", "-sk", MEDIA).split()[0]
        return {"database_bytes": int(database), "database_volume_allocated_bytes": int(database_allocated) * 1024,
                "media_allocated_bytes": int(media) * 1024,
                "docker_filesystem_free_bytes": int(disk[3]) * 1024}

    def state(self):
        fields = '{"OOMKilled":{{.State.OOMKilled}},"Running":{{.State.Running}},"StartedAt":{{json .State.StartedAt}}}'
        return {service: json.loads(docker("inspect", "--format", fields, container))
                for service, container in self.ids.items()}


@contextmanager
def isolated_stack(path, args, fault=False, *, stack=None):
    if stack is None:
        stack = Stack(path, args, fault)
    install_sigterm = hasattr(signal, "SIGTERM") and threading.current_thread() is threading.main_thread()
    previous_sigterm = None
    if install_sigterm:
        def _handle_sigterm(_signum, _frame):
            raise SystemExit(143)

        previous_sigterm = signal.signal(signal.SIGTERM, _handle_sigterm)
    primary_error = None
    try:
        try:
            stack.start()
            yield stack
        except BaseException as exc:
            primary_error = exc
            raise
        finally:
            down_error = None
            try:
                stack.compose("down", "--volumes", "--timeout", "10", timeout=75)
            except BaseException as exc:
                down_error = exc
            try:
                label = f"label=com.docker.compose.project={stack.name}"
                for kind in ("container", "volume", "network"):
                    flags = ["--all", "-q"] if kind == "container" else ["-q"]
                    require(not docker(kind, "ls", *flags, "--filter", label),
                            f"Cleanup left a {kind} in {stack.name}")
                if down_error is not None:
                    raise down_error
            except BaseException as cleanup_error:
                if primary_error is not None:
                    print(f"Cleanup error for {stack.name}: {cleanup_error}", file=sys.stderr)
                else:
                    raise
    finally:
        if install_sigterm and previous_sigterm is not None:
            signal.signal(signal.SIGTERM, previous_sigterm)


class Client:
    def __init__(self, port):
        self.port = port
        self.headers = {"Origin": f"http://localhost:{port}", "Host": f"localhost:{port}",
                        "X-LinguaRead-Protocol": "1", "X-Requested-With": "XMLHttpRequest"}

    def request(self, path, body=None, content_type=None, timeout=90, method=None):
        if isinstance(body, dict):
            body, content_type = json.dumps(body).encode(), "application/json"
        headers = self.headers.copy()
        if content_type:
            headers["Content-Type"] = content_type
        connection = http.client.HTTPConnection("127.0.0.1", self.port, timeout=timeout)
        try:
            connection.request(method or ("POST" if body is not None else "GET"), path, body, headers)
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

    def upload(self, fixture, title, filename="fixture.epub", *, timeout=90, tag=None):
        boundary = "linguaread-synthetic-epub"
        fields = {"LanguageId": self.language, "TitleOverride": title, "SplitMethod": "chapter"}
        if tag is not None:
            fields["Tags"] = tag
        prefix = "".join(f'--{boundary}\r\nContent-Disposition: form-data; name="{key}"\r\n\r\n{value}\r\n'
                         for key, value in fields.items())
        prefix += f'--{boundary}\r\nContent-Disposition: form-data; name="File"; filename="{filename}"\r\n\r\n'
        body = b"".join((prefix.encode(), fixture, f"\r\n--{boundary}--\r\n".encode()))
        return self.request("/api/books/upload", body, f"multipart/form-data; boundary={boundary}", timeout)[:2]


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


def load_cards(client, count=REVIEWS):
    if count > REVIEWS:
        path = f"/api/srs/decks/{client.language}/settings"
        status, _, _ = client.request(path, {"maxNewCards": count}, method="PUT")
        require(status == 200 and client.json(path)["maxNewCards"] == count,
                "Could not set the synthetic deck's daily new-card limit")
    terms = [f"gato{chr(ord('a') + index % 26)}" + "a" * (index // 26) for index in range(count)]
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
        expected = 201 if operation == "epub_import" else 200
        errors = sum(status != expected for status, _ in values)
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


def read_cgroup(container, version):
    host_begin = time.monotonic()
    output = docker("exec", container, "sh", "-ec", CGROUP_SAMPLE, "cgroup-sample", version)
    host_end = time.monotonic()
    uptime, *sections = output.split("\n[")
    contents = dict(section.split("]\n", 1) if "]\n" in section else (section.rstrip("]"), "")
                    for section in sections)

    def keyed(name):
        return {key: int(value) for key, value in map(str.split, contents[name].splitlines())}

    start, end = float(uptime), float(contents["end"])
    cpu, memory = (keyed(name) for name in ("cpu.stat", "memory.stat"))
    if version == "2":
        quota, period = map(int, contents["cpu.max"].split())
        memory_limit = int(contents["memory.max"])
        swap_limit = int(contents["memory.swap.max"])
        current = int(contents["memory.current"])
        peak = int(contents["memory.peak"])
        inactive = memory["inactive_file"]
        swap = int(contents["memory.swap.current"])
        events = keyed("memory.events")
        io = Counter()
        for row in contents["io.stat"].splitlines():
            _, *fields = row.split()
            counters = dict(field.split("=", 1) for field in fields)
            io.update({key: int(counters[key]) for key in ("rbytes", "wbytes", "rios", "wios")})
        io_available = bool(contents["io.stat"].strip())
    else:
        quota, period = (int(contents[name]) for name in ("cpu.cfs_quota_us", "cpu.cfs_period_us"))
        cpu["usage_usec"] = int(contents["cpuacct.usage"]) // 1000
        cpu["throttled_usec"] = cpu["throttled_time"] // 1000
        memory_limit = int(contents["memory.limit_in_bytes"])
        swap_limit = int(contents["memory.memsw.limit_in_bytes"]) - memory_limit
        current = int(contents["memory.usage_in_bytes"])
        peak = int(contents["memory.max_usage_in_bytes"])
        inactive, swap = memory["total_inactive_file"], memory["total_swap"]
        # v1 exposes limit hits and OOM kills, with no cumulative count of OOMs without a kill.
        events = {"max": int(contents["memory.failcnt"]), "oom_kill": keyed("memory.oom_control")["oom_kill"]}
        io = Counter()
        io_available = False
        for name, read, write in (("io_service_bytes", "rbytes", "wbytes"), ("io_serviced", "rios", "wios")):
            for row in contents.get(f"blkio.throttle.{name}", "").splitlines():
                fields = row.split()
                if len(fields) == 3 and fields[1] in ("Read", "Write"):
                    io[read if fields[1] == "Read" else write] += int(fields[2])
                    io_available = True
    return {
        "uptime": (start + end) / 2, "read_seconds": end - start,
        "host_read_interval": (host_begin, host_end),
        "limits": (quota / period, memory_limit, swap_limit), "period_seconds": period / 1e6,
        "memory_current": current, "memory_peak": peak, "working_set": max(0, current - inactive),
        "swap": swap, "io_device_rows": io_available,
        "counters": {**{key: cpu[key] for key in ("usage_usec", "nr_periods", "nr_throttled", "throttled_usec")},
                     **{f"memory_{key}": events[key] for key in ("max", "oom", "oom_kill") if key in events},
                     **{key: io[key] for key in ("rbytes", "wbytes", "rios", "wios")}},
    }


def cgroup_summary(points, cpus, ram_mib):
    first, last = points[0], points[-1]
    elapsed = last["uptime"] - first["uptime"]
    # Guest uptime and the workload's host clock can advance at different rates.
    # Use the guest clock for CPU counters and the host clock for test coverage.
    host_elapsed = last["host_read_interval"][1] - first["host_read_interval"][0]
    intervals = [(after["uptime"] - before["uptime"],
                  after["counters"]["usage_usec"] - before["counters"]["usage_usec"])
                 for before, after in zip(points, points[1:])]
    require(elapsed > 0 and all(seconds > 0 for seconds, _ in intervals), "Cgroup sample clock did not advance")
    delta = {key: value - first["counters"][key] for key, value in last["counters"].items()}
    max_gap = max(seconds for seconds, _ in intervals)
    max_read = max(point["read_seconds"] for point in points)
    average_cpus = delta["usage_usec"] / 1e6 / elapsed
    issues = []
    if any(point["limits"] != (cpus, ram_mib * MIB, ram_mib * MIB) for point in points):
        issues.append("Measured CPU, RAM or swap limit differs from the fixture configuration")
    if any(after["counters"][key] < value for before, after in zip(points, points[1:])
           for key, value in before["counters"].items()):
        issues.append("A cumulative cgroup counter decreased")
    if max_gap > 4 * SAMPLE_PERIOD or max_read > SAMPLE_PERIOD / 2:
        issues.append("Cgroup sample gaps or read times exceeded the sampling budget")
    # A finite span can cross partial quota periods at either edge. Include
    # the counter-read bracket and uptime's centisecond resolution as well.
    tolerance = 2 * first["period_seconds"] + max_read + 0.02
    if average_cpus > cpus * (1 + tolerance / elapsed):
        issues.append("Mean CPU exceeds the cgroup quota and timing tolerance")
    return {
        "samples": len(points), "cgroup_elapsed_seconds": round(elapsed, 2),
        "host_sample_span_seconds": round(host_elapsed, 2),
        "max_sample_gap_seconds": round(max_gap, 2), "max_read_span_seconds": round(max_read, 2),
        "sample_issues": issues, "cpu_usage_seconds": round(delta["usage_usec"] / 1e6, 3),
        "mean_cpu_percent_one_core": round(average_cpus * 100, 2),
        "max_interval_cpu_percent_one_core": round(max(use / seconds / 1e4 for seconds, use in intervals), 2),
        "cpu_periods": delta["nr_periods"], "cpu_throttled_periods": delta["nr_throttled"],
        "cpu_throttled_seconds": round(delta["throttled_usec"] / 1e6, 3),
        "max_sampled_memory_mib": round(max(point["memory_current"] for point in points) / MIB, 2),
        "max_sampled_working_set_mib": round(max(point["working_set"] for point in points) / MIB, 2),
        "cgroup_lifetime_peak_memory_mib": round(last["memory_peak"] / MIB, 2),
        "max_sampled_swap_mib": round(max(point["swap"] for point in points) / MIB, 2),
        "memory_events": {key: delta.get(f"memory_{key}") for key in ("max", "oom", "oom_kill")},
        "block_io": {key: delta[key] for key in ("rbytes", "wbytes", "rios", "wios")}
        if any(point["io_device_rows"] for point in points) else None,
    }


def sample_cgroups(sampler, baseline, done):
    points = {service: [point] for service, point in baseline.items()}
    while not done.wait(SAMPLE_PERIOD):
        for service, point in sampler().items():
            points[service].append(point)
    for service, point in sampler().items():
        # A final sample can share the previous sample's centisecond timestamp.
        # Keep the newer counter values and the original baseline.
        if len(points[service]) > 1 and point["uptime"] == points[service][-1]["uptime"]:
            points[service][-1] = point
        else:
            points[service].append(point)
    return {service: cgroup_summary(samples, *CAPS[service]) for service, samples in points.items()}


def checked_book(client, peer, body, expected_parts=None):
    book = json.loads(body)
    book_path = f"/api/books/{book['bookId']}"
    parts = client.json(book_path)["parts"]
    require(parts, "Imported book has no text parts")
    if expected_parts is not None:
        require(len(parts) == expected_parts,
                f"Imported book has {len(parts)} text parts; expected {expected_parts}")
    cover = "/" + book["coverImagePath"].lstrip("/")
    status, image, _ = client.request(cover)
    require(status == 200 and image.startswith(b"\x89PNG\r\n\x1a\n"), "Owner cannot read the imported artwork")
    require(peer.request(book_path)[0] == 404 and peer.request(cover)[0] == 404, "Peer obtained access to imported data")


def paced_slots(start, count, period, duration, done):
    for index in range(count):
        target = start + index * period
        if done.wait(max(0, target - time.monotonic())):
            return
        if duration and time.monotonic() >= min(target + period, start + duration):
            continue  # Skip expired slots instead of making up their requests.
        yield index
    if duration:
        done.wait(max(0, start + duration - time.monotonic()))


def overlap(records):
    imports = [(start, end) for operation, _, start, end in records if operation == "epub_import"]
    return {
        "import_pairs": sum(first_start < second_end and second_start < first_end
                            for index, (first_start, first_end) in enumerate(imports)
                            for second_start, second_end in imports[index + 1:]),
        "grades_during_import": sum(any(start < import_end and import_start < end for import_start, import_end in imports)
                                    for operation, _, start, end in records if operation == "srs_grade"),
    }


def window_summary(records, window_start, window_end):
    started_in_window = [record for record in records if window_start <= record[2] < window_end]
    overlapping = [record for record in records if record[2] < window_end and record[3] > window_start]
    return {"http": latency(started_in_window), "overlap": overlap(overlapping)}


def workload(stack, big, small, duration=None, cgroup_version=None):
    rounds = math.ceil(duration / IMPORT_PERIOD) if duration else ROUNDS
    reviews = math.ceil(duration / REVIEW_PERIOD) if duration else REVIEWS
    timeout = 30 if duration else 90
    # Account for the planned extracted images and an extra allocation of that
    # size for request buffering and filesystem overhead over a 1 GiB reserve.
    required_free = 1024 * MIB + (2 * 2 * rounds * len(big) if duration else 0)
    baseline = stack.disk()
    require(baseline["docker_filesystem_free_bytes"] >= required_free,
            f"Need {math.ceil(required_free / MIB)} MiB free on the Docker filesystem")
    importers = [Client.profile(stack.port, f"Importer {index}") for index in range(2)]
    readers = [Client.profile(stack.port, f"Reader {index}") for index in range(2)]
    for reader in readers:
        load_cards(reader, reviews)
    before = stack.disk()
    require(before["docker_filesystem_free_bytes"] >= required_free, "Docker filesystem lost the workload reserve")
    initial_state = stack.state()
    records, checks, failures = [], [], []
    started = None
    utc_started = None
    done = Event()

    def mark_start():
        nonlocal started, utc_started
        started = time.monotonic()
        utc_started = time.time()

    ready = Barrier(5, action=mark_start)

    def timed(operation, request):
        begin = time.monotonic()
        try:
            status, body, *_ = request()
        except TimeoutError:
            status, body = "timeout", b""
        except (OSError, http.client.HTTPException):
            status, body = "transport_error", b""
        records.append((operation, status, begin, time.monotonic()))
        return status, body

    def imports(client, peer):
        created = []
        ready.wait(10)
        for index in paced_slots(started, rounds, IMPORT_PERIOD if duration else 3, duration, done):
            status, body = timed("epub_import", lambda: client.upload(big, f"Illustrated book {index + 1}", timeout=timeout))
            if status == 201:
                created.append(body)
        checks.extend((client, peer, body) for body in created)

    def study(client):
        last_review = None
        due_path = f"/api/srs/due?languageId={client.language}&limit=1"
        ready.wait(10)
        for index in paced_slots(started, reviews, REVIEW_PERIOD if duration else 1, duration, done):
            status, body = timed("srs_due", lambda: client.request(due_path, timeout=timeout))
            cards = json.loads(body) if status == 200 else []
            if done.is_set():
                break
            if cards:
                event = {"srsCardReviewId": cards[0]["srsCardReviewId"], "grade": 3,
                         "clientEventId": str(uuid.uuid4())}
                status, body = timed("srs_grade", lambda: client.request("/api/srs/review", event, timeout=timeout))
                if status == 200:
                    review = json.loads(body)
                    require(review["stability"] > 0 and review["difficulty"] > 0, "FSRS did not grade the card")
                    last_review = review["srsReviewLogId"]
            else:
                failures.append(f"No card available during review {index + 1} (due response {status})")
        return last_review

    with ThreadPoolExecutor(max_workers=5) as pool, ThreadPoolExecutor(max_workers=len(CAPS)) as cgroups:
        if duration:
            def sample():
                read = partial(read_cgroup, version=cgroup_version)
                return dict(zip(stack.ids, cgroups.map(read, stack.ids.values())))

            initial_cgroups = sample()
            monitor = pool.submit(sample_cgroups, sample, initial_cgroups, done)
        else:
            monitor = pool.submit(sample_resources, stack.ids, done)
        try:
            jobs = [pool.submit(imports, client, importers[1 - index]) for index, client in enumerate(importers)]
            study_jobs = [pool.submit(study, reader) for reader in readers]
            ready.wait(10)
            for job in jobs + study_jobs:
                job.result()
        finally:
            done.set()
        elapsed = time.monotonic() - started
        utc_elapsed = time.time() - utc_started
        resources = monitor.result()

    after = stack.disk()
    state = stack.state()
    for reader, job in zip(readers, study_jobs):
        fresh = Client(reader.port)
        fresh.select(reader.owner)
        last_review = job.result()
        if last_review is None or fresh.json("/api/srs/last-review")["srsReviewLogId"] != last_review:
            failures.append("Last SRS grade did not persist across sessions")
    for client, peer, body in checks:
        checked_book(client, peer, body, expected_parts=CHAPTERS)
    result = {"duration_seconds": round(elapsed, 2), "utc_elapsed_seconds": round(utc_elapsed, 2),
              "http": latency(records), "resources": resources,
              "overlap": overlap(records),
              "storage": {"before_setup": baseline, "before_load": before, "after_load": after,
                          "load_delta_bytes": {key: after[key] - before[key] for key in after}},
              "containers": {service: {"oom_killed": value["OOMKilled"], "running": value["Running"],
                                       "restarted": value["StartedAt"] != initial_state[service]["StartedAt"]}
                             for service, value in state.items()}, "failures": failures}
    if duration:
        missed = {operation: planned - result["http"].get(operation, {}).get("requests", 0)
                  for operation, planned in (("epub_import", rounds * len(importers)),
                                             ("srs_due", reviews * len(readers)),
                                             ("srs_grade", reviews * len(readers)))}
        result["plan"] = {"duration_seconds": duration, "importers": len(importers), "readers": len(readers),
                          "import_period_seconds": IMPORT_PERIOD, "review_period_seconds": REVIEW_PERIOD,
                          "planned_epub_imports": rounds * len(importers), "planned_review_cycles": reviews * len(readers),
                          "request_socket_timeout_seconds": timeout, "minimum_free_bytes_before_load": required_free,
                          "resource_sample_period_seconds": SAMPLE_PERIOD, "missing_requests": missed}
        result["windows"] = []
        for begin in range(0, duration, WINDOW_SECONDS):
            end = min(begin + WINDOW_SECONDS, duration)
            result["windows"].append({"start_second": begin, "end_second": end,
                                      **window_summary(records, started + begin, started + end)})
    else:
        result["media_quota"] = quota_check(stack, small, *importers)
        result["database_quota"] = database_quota_check(stack, small, importers[0], readers[0])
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
        checked_book(peer, owner, peer_body, expected_parts=1)
    finally:
        stack.command_in("api", "rm", "-f", "--", marker)
    recovered, recovered_body = owner.upload(small, "Import after owner media cleanup")
    require(recovered == 201, f"Owner import did not recover after freeing quota: {recovered}")
    checked_book(owner, peer, recovered_body, expected_parts=1)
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
    checked_book(importer, reader, body, expected_parts=1)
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
    checked_book(owner, peer, body, expected_parts=1)
    return {"limit_bytes": 4 * MIB, "exhaustion_http_status": status, "kernel_enospc": True,
            "partial_book_or_media": False, "recovery_http_status": recovered}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--api-image", required=True, help="locally available production API image")
    parser.add_argument("--web-image", required=True, help="locally available production web image")
    parser.add_argument("--expected-disk-full-status", type=int, choices=(500, 507), default=507,
                        help="use 500 only with a previously released image that predates the 507 fix")
    parser.add_argument("--sustained-seconds", type=int, metavar="SECONDS",
                        help="run only the mixed workload for 60 to 300 seconds, sampling container cgroups")
    args = parser.parse_args()
    duration = args.sustained_seconds
    if duration is not None and not 60 <= duration <= 300:
        parser.error("--sustained-seconds must be between 60 and 300")
    refs = {"api": args.api_image, "web": args.web_image, "db": "postgres:18.7"}
    images = {service: docker("image", "inspect", "--format", "{{.Id}}", image) for service, image in refs.items()}
    host_fields = ("NCPU", "MemTotal", "Architecture", "ServerVersion", "CgroupVersion")
    host = dict(zip(host_fields, map(json.loads, docker("info", "--format",
                    "\n".join("{{json ." + key + "}}" for key in host_fields)).splitlines())))
    if duration:
        require(host["CgroupVersion"] in ("1", "2"), "Sustained resource sampling requires Linux container cgroups")
    big, small = epub(CHAPTERS), epub(1)
    result = {"utc": datetime.now(timezone.utc).isoformat(), "image_refs": refs, "image_ids": images,
              "host": host,
              "container_limits": {service: {"cpus": cpus, "ram_mib": memory, "ram_and_swap_mib": memory * 2}
                                   for service, (cpus, memory) in CAPS.items()},
              "epub": {"bytes": len(big), "chapters": CHAPTERS, "images": CHAPTERS, "small_bytes": len(small)}}
    with tempfile.TemporaryDirectory(prefix="linguaread-capacity-") as directory:
        path = Path(directory)
        (path / "empty.env").touch()
        with isolated_stack(path, args) as stack:
            result["mixed_workload"] = workload(stack, big, small, duration, host["CgroupVersion"])
        if not duration:
            with isolated_stack(path, args, fault=True) as stack:
                result["disk_full"] = disk_full(stack, big, small, args.expected_disk_full_status)
    print(json.dumps(result, indent=2))
    measured = result["mixed_workload"]
    require(not measured["failures"] and set(measured["http"]) == {"epub_import", "srs_due", "srs_grade"}
            and all(item["errors"] == 0 for item in measured["http"].values()),
            "Unexpected errors under concurrent study/import workload")
    require(all(measured["overlap"].values()), "Study and import requests did not overlap")
    require(all(item["running"] and not item["oom_killed"] and not item["restarted"]
                for item in measured["containers"].values()), "A container exited or restarted during the workload")
    if duration:
        require(not any(measured["plan"]["missing_requests"].values()), "The sustained workload missed planned requests")
        require(all(not item["sample_issues"] and
                    abs(item["host_sample_span_seconds"] - measured["duration_seconds"]) <= 4 * SAMPLE_PERIOD
                    for item in measured["resources"].values()), "Invalid cgroup sampling window or counters")
        require(all(not item["memory_events"]["oom"] and not item["memory_events"]["oom_kill"]
                    for item in measured["resources"].values()),
                "A service cgroup reached OOM during the concurrent workload")
        require(all(all(window["overlap"].values()) for window in measured["windows"]
                    if window["end_second"] - window["start_second"] == WINDOW_SECONDS),
                "A full workload window did not contain both forms of overlap")
    else:
        require(measured["http"]["epub_import"]["requests"] == ROUNDS * 2
                and measured["http"]["srs_due"]["requests"] == REVIEWS * 2
                and measured["http"]["srs_grade"]["requests"] == REVIEWS * 2,
                "The short workload did not complete all planned requests")


if __name__ == "__main__":
    main()
