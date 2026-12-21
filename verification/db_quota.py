"""Rehearse PostgreSQL data-file ENOSPC in a disposable 32 MiB tablespace."""

import argparse
import json
from pathlib import Path
import tempfile
import uuid

from capacity import MEDIA, MIB, Client, Stack, checked_book, docker, epub, isolated_stack, require


QUOTA_MIB = 32
QUOTA_MOUNT = "/linguaread-quota"
TABLESPACE = f"{QUOTA_MOUNT}/tablespace"
RESERVE = f"{QUOTA_MOUNT}/synthetic-reserve"
TAG = "quota-retry"
TITLE = "Illustrated quota retry"
CHAPTERS = 24


class QuotaStack(Stack):
    def __init__(self, path, args):
        super().__init__(path, args, fault=False)
        override = path / "database-quota.json"
        override.write_text(json.dumps({"services": {"db": {
            "command": ["postgres", "-c", "log_error_verbosity=verbose"],
            "volumes": [{"type": "tmpfs", "target": QUOTA_MOUNT,
                         "tmpfs": {"size": QUOTA_MIB * MIB, "mode": 0o1777}}],
        }}}), encoding="utf-8")
        self.command += ["-f", str(override)]

    def sql(self, statement):
        return self.command_in("db", "psql", "-XqAt", "-v", "ON_ERROR_STOP=1",
                               "-U", "fixture", "-d", "fixture", "-c", statement)

    def quota_free_kib(self):
        fields = self.command_in("db", "df", "-PTk", QUOTA_MOUNT).splitlines()[-1].split()
        require(len(fields) == 7 and fields[0:2] == ["tmpfs", "tmpfs"]
                and int(fields[2]) == QUOTA_MIB * 1024 and fields[-1] == QUOTA_MOUNT,
                "The PostgreSQL tablespace must be on the dedicated 32 MiB tmpfs")
        return int(fields[4])

    def row_counts(self):
        counts = self.sql("""SELECT
            (SELECT count(*) FROM "Books"),
            (SELECT count(*) FROM "Texts"),
            (SELECT count(*) FROM "Tags"),
            (SELECT count(*) FROM "BookTags")""")
        return tuple(int(count) for count in counts.split("|"))

    def media_paths(self):
        return set(self.command_in("api", "find", MEDIA, "-mindepth", "1").splitlines())


def tablespace_enospc_count(log, tablespace_oid):
    return sum("53100" in line and f"pg_tblspc/{tablespace_oid}/" in line
               and "No space left on device" in line for line in log.splitlines())


def validate_quota_error(status, body):
    try:
        payload = json.loads(body.decode("utf-8"))
    except (UnicodeDecodeError, json.JSONDecodeError):
        return {
            "status_ok": status == 507,
            "valid_json_message": False,
            "reported_rollback": False,
            "offered_recovery": False,
        }
    valid_json_message = (isinstance(payload, dict) and set(payload) == {"message"}
                          and isinstance(payload["message"], str))
    if not valid_json_message:
        return {
            "status_ok": status == 507,
            "valid_json_message": False,
            "reported_rollback": False,
            "offered_recovery": False,
        }
    message = payload["message"]
    return {
        "status_ok": status == 507,
        "valid_json_message": True,
        "reported_rollback": "No partial book was saved" in message,
        "offered_recovery": ("free space" in message and "pg_tblspc" not in message
                             and "/" not in message and "\\" not in message),
    }


def rehearse(stack, small, pressure):
    owner = Client.profile(stack.port, "Quota reader")
    peer = Client.profile(stack.port, "Quota peer")
    seed_status, seed_body = owner.upload(small, "Original book")
    require(seed_status == 201, f"Original EPUB import returned HTTP {seed_status}")
    checked_book(owner, peer, seed_body, expected_parts=1)
    seed_id = json.loads(seed_body)["bookId"]
    text_id = owner.json(f"/api/books/{seed_id}")["parts"][0]["textId"]
    word = owner.json("/api/words", {"textId": text_id, "term": "gato", "translation": "cat", "status": 2})
    owner.json("/api/srs/mine", {"wordId": word["wordId"], "sentence": "El gato mira la luna.",
                                 "textId": text_id, "textTitle": "Original book"})
    due = owner.json(f"/api/srs/due?languageId={owner.language}&limit=1")
    require(len(due) == 1, "The synthetic study card was not due")
    receipt = owner.json("/api/srs/review", {
        "srsCardReviewId": due[0]["srsCardReviewId"], "grade": 3, "clientEventId": str(uuid.uuid4()),
    })["srsReviewLogId"]

    stack.quota_free_kib()
    stack.compose("exec", "-T", "--user", "postgres", "db", "mkdir", "-m", "700", TABLESPACE)
    stack.sql(f"CREATE TABLESPACE quota_probe LOCATION '{TABLESPACE}'")
    stack.sql('ALTER TABLE "Texts" SET TABLESPACE quota_probe')
    tablespace_oid = stack.sql("SELECT oid FROM pg_tablespace WHERE spcname = 'quota_probe'")
    require(tablespace_oid.isascii() and tablespace_oid.isdecimal(), "Missing quota tablespace")
    available = stack.quota_free_kib()
    require(0 < available <= QUOTA_MIB * 1024, "Unexpected capacity before enabling disk pressure")
    before = stack.row_counts()
    media_before = stack.media_paths()
    require(media_before, "Original book artwork must exist before testing rollback")
    try:
        # Write at most the free blocks reported by the verified private mount.
        stack.command_in("db", "dd", "if=/dev/zero", f"of={RESERVE}", "bs=1024",
                         f"count={available}", "status=none")
        require(stack.quota_free_kib() == 0, "The capped tablespace still has free blocks")
        failed_status, failed_body = owner.upload(pressure, TITLE, tag=TAG)
        log = stack.compose("logs", "--no-color", "db")
        failures = tablespace_enospc_count(log, tablespace_oid)
        require(failures == 1, f"Expected one tablespace ENOSPC, got {failures} with HTTP {failed_status}")
        require(stack.row_counts() == before, "Failed import left book, text, tag or link rows")
        require(stack.media_paths() == media_before, "Failed import left or removed EPUB media")
        require([book["bookId"] for book in owner.json("/api/books")] == [seed_id],
                "The library changed after the failed import")
        checked_book(owner, peer, seed_body, expected_parts=1)
        require(owner.json("/api/srs/last-review")["srsReviewLogId"] == receipt,
                "The original study receipt could not be read while the tablespace was full")
        require(all(value["Running"] and not value["OOMKilled"] for value in stack.state().values()),
                "A fixture container exited during the quota error")
    finally:
        stack.command_in("db", "rm", "-f", "--", RESERVE)

    recovered_kib = stack.quota_free_kib()
    require(recovered_kib > 0, "No free space after releasing the reserve")
    retry_status, retry_body = owner.upload(pressure, TITLE, tag=TAG)
    require(retry_status == 201, f"Retry returned HTTP {retry_status}")
    checked_book(owner, peer, retry_body, expected_parts=CHAPTERS)
    retry = json.loads(retry_body)
    require(retry["partCount"] == CHAPTERS and retry["tags"] == [TAG],
            "Retry did not create the expected chapters and tag")
    expected_counts = (before[0] + 1, before[1] + CHAPTERS, before[2] + 1, before[3] + 1)
    require(stack.row_counts() == expected_counts, "Retry did not add exactly one complete book")
    fresh = Client(stack.port)
    fresh.select(owner.owner)
    require({book["bookId"] for book in fresh.json("/api/books")} == {seed_id, retry["bookId"]},
            "The original book and single retry did not persist across sessions")
    require(fresh.json("/api/srs/last-review")["srsReviewLogId"] == receipt,
            "The original study receipt changed after recovery")
    error_check = validate_quota_error(failed_status, failed_body)
    return {
        "test": "PostgreSQL tablespace ENOSPC",
        "postgres_version_num": int(stack.sql("SHOW server_version_num")),
        "limit_bytes": QUOTA_MIB * MIB,
        "free_bytes_at_failure": 0,
        "postgres_sqlstate": "53100",
        "tablespace_enospc_errors": failures,
        "failure_http_status": failed_status,
        "failure_valid_json_message": error_check["valid_json_message"],
        "failure_reported_rollback": error_check["reported_rollback"],
        "failure_offered_recovery": error_check["offered_recovery"],
        "partial_book_text_tags_links_or_media": False,
        "original_book_artwork_and_review_readable": True,
        "free_bytes_after_releasing_reserve": recovered_kib * 1024,
        "retry_http_status": retry_status,
        "retry_book_count": 1,
        "retry_chapters": retry["partCount"],
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.set_defaults(sustained_seconds=None)
    parser.add_argument("--api-image", required=True, help="locally cached reviewed API image")
    parser.add_argument("--web-image", required=True, help="locally cached reviewed web image")
    args = parser.parse_args()
    images = {service: docker("image", "inspect", "--format", "{{.Id}}", image)
              for service, image in {"api": args.api_image, "web": args.web_image, "db": "postgres:18.7"}.items()}
    small, pressure = epub(1), epub(CHAPTERS)
    with tempfile.TemporaryDirectory(prefix="linguaread-db-quota-") as directory:
        path = Path(directory)
        (path / "empty.env").touch()
        with isolated_stack(path, args, stack=QuotaStack(path, args)) as stack:
            result = rehearse(stack, small, pressure)
    print(json.dumps({"image_ids": images, "pressure_epub_bytes": len(pressure), **result}, indent=2))
    require(result["failure_http_status"] == 507 and result["failure_valid_json_message"]
            and result["failure_reported_rollback"] and result["failure_offered_recovery"],
            "Expected an actionable storage-full response (507)")


if __name__ == "__main__":
    main()
