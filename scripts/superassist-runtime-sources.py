#!/usr/bin/env python3
"""Fetch, verify and package pinned third-party source without executing it.

Run from any directory. Python 3.10+, standard library only.
The companion supplements this application's source release; it is not an APK.
"""
from __future__ import annotations

import argparse
import hashlib
import json
from pathlib import Path, PurePosixPath
import shutil
import sys
import tarfile
import urllib.parse
import urllib.request
import zipfile

REPO = Path(__file__).resolve().parents[1]
MANIFEST = REPO / "release/provenance/runtime-sources.json"
USER_AGENT = "SuperAssist-IME-runtime-sources/1"


def digest(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as source:
        for block in iter(lambda: source.read(1024 * 1024), b""):
            h.update(block)
    return h.hexdigest()


def verified(record: dict, path: Path) -> bool:
    return (path.is_file() and path.stat().st_size == record["bytes"]
            and digest(path) == record["sha256"])


def records() -> list[dict]:
    value = json.loads(MANIFEST.read_text(encoding="utf-8"))
    result = value["sources"]
    seen = set()
    for record in result:
        name = record["file"]
        if name in ("", ".", "..") or name != Path(name).name or "/" in name or "\\" in name or name in seen:
            raise ValueError(f"Invalid or repeated archive name: {name}")
        seen.add(name)
        if urllib.parse.urlsplit(record["url"]).scheme != "https":
            raise ValueError(f"HTTPS source required: {record['id']}")
        if (len(record["sha256"]) != 64
                or any(c not in "0123456789abcdef" for c in record["sha256"])
                or record["bytes"] < 1):
            raise ValueError(f"Invalid source digest/size: {record['id']}")
    return result


def fetch(record: dict, directory: Path) -> None:
    target = directory / record["file"]
    if verified(record, target):
        print(f"Verified {record['id']}")
        return
    if target.exists():
        raise ValueError(f"Existing archive has the wrong digest: {target}. Move it aside and retry.")
    temporary = target.with_name(target.name + ".part")
    request = urllib.request.Request(record["url"], headers={"User-Agent": USER_AGENT})
    try:
        with urllib.request.urlopen(request, timeout=120) as response:
            if urllib.parse.urlsplit(response.url).scheme != "https":
                raise ValueError("Refusing a redirect to an unencrypted source")
            with temporary.open("wb") as output:
                shutil.copyfileobj(response, output, 1024 * 1024)
        if not verified(record, temporary):
            raise ValueError(f"Source size/SHA-256 mismatch: {record['id']}")
        temporary.replace(target)
        print(f"Downloaded and verified {record['id']}")
    finally:
        if temporary.exists():
            temporary.unlink()


def write_bytes(archive: zipfile.ZipFile, name: str, data: bytes) -> None:
    info = zipfile.ZipInfo(name, date_time=(2026, 12, 10, 0, 0, 0))
    info.external_attr = 0o100644 << 16
    info.compress_type = zipfile.ZIP_DEFLATED
    archive.writestr(info, data)


def include_cyime_source(path: str) -> bool:
    # Preserve native wrappers, patches and build instructions from the release
    # that produced the libraries. In particular do not redistribute the old
    # Chai PUA font, APKs, model weights, or unrelated precompiled assets.
    prefixes = ("app/src/main/jni/", "tools/offline_translate/", "patches/",
                "app/build-logic/", "gradle/", ".github/workflows/")
    files = {"LICENSE", ".gitmodules", "app/build.gradle.kts", "build.gradle.kts",
             "settings.gradle.kts", "gradle.properties", "gradlew", "gradlew.bat"}
    blocked = {".so", ".a", ".ttf", ".otf", ".onnx", ".apk", ".aar", ".bin", ".jar"}
    return ((path in files or path.startswith(prefixes))
            and PurePosixPath(path).suffix.lower() not in blocked)


def add_cyime_subset(archive: zipfile.ZipFile, source: Path) -> int:
    count = 0
    with tarfile.open(source, "r:*") as original:
        for member in sorted(original.getmembers(), key=lambda m: m.name):
            # Read regular files only; never extract links or filesystem paths.
            if not member.isfile() or "/" not in member.name:
                continue
            name = member.name.split("/", 1)[1]
            parts = PurePosixPath(name).parts
            if name.startswith("/") or ".." in parts or "\\" in name:
                raise ValueError(f"Invalid source member: {member.name}")
            if include_cyime_source(name):
                stream = original.extractfile(member)
                assert stream is not None
                write_bytes(archive, "cyime-runtime-source/" + name, stream.read())
                count += 1
    if count < 100:
        raise ValueError("Unexpected upstream source archive; refusing incomplete native sources")
    return count


def bundle(items: list[dict], directory: Path, target: Path) -> None:
    if target.exists():
        raise ValueError(f"Output exists: {target}. Choose a new filename.")
    target.parent.mkdir(parents=True, exist_ok=True)
    temporary = target.with_name(target.name + ".part")
    try:
        with zipfile.ZipFile(temporary, "w", compression=zipfile.ZIP_STORED, allowZip64=True) as archive:
            write_bytes(archive, "runtime-sources.json", MANIFEST.read_bytes())
            write_bytes(archive, "superassist-runtime-sources.py", Path(__file__).read_bytes())
            write_bytes(archive, "README.md", (REPO / "docs/SUPERASSIST-THIRD-PARTY.md").read_bytes())
            for entry in sorted((REPO / "release/provenance").glob("*.json")):
                write_bytes(archive, "provenance/" + entry.name, entry.read_bytes())
            for record in items:
                source = directory / record["file"]
                if record["id"] == "cyime-native":
                    count = add_cyime_subset(archive, source)
                    print(f"Included {count} upstream native/build source files (font/assets excluded)")
                else:
                    # Retain the exact checked source archive with its own notices.
                    archive.write(source, "archives/" + record["file"])
        temporary.replace(target)
    finally:
        if temporary.exists():
            temporary.unlink()
    checksum = digest(target)
    target.with_name(target.name + ".sha256").write_text(checksum + "  " + target.name + "\n", encoding="ascii")
    print(f"Created {target.name}: {target.stat().st_size} bytes, SHA-256 {checksum}")


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=("fetch", "verify", "bundle"))
    parser.add_argument("--directory", type=Path, default=REPO / "build/runtime-sources")
    parser.add_argument("--output", type=Path, default=REPO / "build/SuperAssist-runtime-sources.zip")
    args = parser.parse_args()
    items = records()
    args.directory.mkdir(parents=True, exist_ok=True)
    if args.action == "fetch":
        for record in items:
            fetch(record, args.directory)
    else:
        invalid = [record["id"] for record in items if not verified(record, args.directory / record["file"])]
        if invalid:
            raise ValueError("Missing or changed sources: " + ", ".join(invalid) + ". Run fetch first.")
        print(f"Verified {len(items)} source archives")
        if args.action == "bundle":
            bundle(items, args.directory, args.output)
    return 0


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except (OSError, ValueError, KeyError, tarfile.TarError, zipfile.BadZipFile) as error:
        print(f"Error: {error}", file=sys.stderr)
        raise SystemExit(1)
