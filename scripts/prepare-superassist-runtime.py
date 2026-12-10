#!/usr/bin/env python3
"""Prepare pinned arm64 runtime inputs without building or executing native code.

Python 3.10+, standard library only. Download provenance is stored in the repo;
downloaded archives, extracted APK resources and JARs stay outside the checkout.
Optional --restore-office restores only missing pinned engine assets in the repo.
"""
from __future__ import annotations

import argparse
import base64
import hashlib
import json
from pathlib import Path, PurePosixPath
import re
import shutil
import stat
import sys
import tarfile
import tempfile
import urllib.parse
import urllib.request
import zipfile

REPO = Path(__file__).resolve().parents[1]
PROVENANCE = REPO / "release/provenance/native-binaries.json"
APK_URL = "https://github.com/Cyletix/CyIME/releases/download/1.16.8/CyIME-1.16.8-arm64-v8a.apk"
AAR_URL = "https://github.com/k2-fsa/sherpa-onnx/releases/download/v1.13.8/sherpa-onnx-static-link-onnxruntime-1.13.8.aar"
OFFICE_URL = "https://registry.npmjs.org/@opendocument/odr-core/-/odr-core-7.12.6.tgz"
OFFICE_PROVENANCE = REPO / "release/provenance/office-binaries.json"
OFFICE_DIRECTORY = REPO / "app/src/learning/assets/library-office"
GITHUB_HOSTS = {"github.com", "release-assets.githubusercontent.com", "objects.githubusercontent.com"}
RECEIPT = ".superassist-runtime.json"
MAX_EXTRACTED_BYTES = 2 * 1024 * 1024 * 1024


def sha256(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as source:
        for block in iter(lambda: source.read(1024 * 1024), b""):
            digest.update(block)
    return digest.hexdigest()


def verify(path: Path, record: dict) -> None:
    if not path.is_file() or path.is_symlink():
        raise ValueError(f"Expected a regular local file: {path}")
    if path.stat().st_size != record["bytes"] or sha256(path) != record["sha256"]:
        raise ValueError(f"Size/SHA-256 mismatch: {path.name}; expected {record['sha256']}")
    if "integrity" in record:
        actual = "sha512-" + base64.b64encode(hashlib.sha512(path.read_bytes()).digest()).decode("ascii")
        if actual != record["integrity"]:
            raise ValueError(f"npm integrity mismatch: {path.name}")


def load_provenance() -> dict:
    manifest = json.loads(PROVENANCE.read_text(encoding="utf-8"))
    if manifest["origin"].get("release") != "1.16.8" or manifest["origin"]["url"] != APK_URL:
        raise ValueError("This recipe requires the pinned official CyIME 1.16.8 arm64 APK")
    if manifest["sherpa_aar"]["url"] != AAR_URL:
        raise ValueError("This recipe requires the pinned official Sherpa 1.13.8 AAR")
    for record in [manifest["origin"], manifest["sherpa_aar"], *manifest["libraries"]]:
        if not re.fullmatch(r"[0-9a-f]{64}", record["sha256"]) or record["bytes"] < 1:
            raise ValueError("Invalid size or SHA-256 in native provenance")
    if not re.fullmatch(r"[0-9a-f]{64}", manifest["sherpa_aar"]["classes_jar_sha256"]):
        raise ValueError("Invalid classes.jar digest in native provenance")
    paths = [entry["path"] for entry in manifest["libraries"]]
    if len(paths) != len(set(paths)) or not all(p.startswith("lib/arm64-v8a/") for p in paths):
        raise ValueError("Invalid native library inventory")
    return manifest


def official_https(url: str, hosts: set[str] = GITHUB_HOSTS) -> None:
    parsed = urllib.parse.urlsplit(url)
    if (parsed.scheme != "https" or parsed.hostname not in hosts
            or parsed.username or parsed.password or parsed.port not in (None, 443)):
        raise ValueError("Refusing a download or redirect outside the permitted official HTTPS hosts")


class GitHubRedirects(urllib.request.HTTPRedirectHandler):
    def __init__(self, hosts: set[str] = GITHUB_HOSTS):
        super().__init__()
        self.hosts = hosts

    def redirect_request(self, req, fp, code, msg, headers, newurl):
        official_https(newurl, self.hosts)
        return super().redirect_request(req, fp, code, msg, headers, newurl)


def outside_checkout(path: Path, label: str) -> Path:
    path = path.expanduser().resolve()
    if path == REPO or REPO in path.parents:
        raise ValueError(f"{label} must be outside the source checkout: {path}")
    return path


def obtain(record: dict, supplied: Path | None, cache: Path, offline: bool) -> Path:
    if supplied is not None:
        path = supplied.expanduser().resolve()
        verify(path, record)
        print(f"Verified local {path.name}")
        return path
    name = PurePosixPath(urllib.parse.urlsplit(record["url"]).path).name
    target = cache / name
    if target.exists():
        verify(target, record)
        print(f"Verified cached {name}")
        return target
    if offline:
        raise ValueError(f"Offline input missing: {name}; supply --apk/--aar or populate --cache-dir")
    hosts = {"registry.npmjs.org"} if record["url"] == OFFICE_URL else GITHUB_HOSTS
    official_https(record["url"], hosts)
    cache.mkdir(parents=True, exist_ok=True)
    with tempfile.NamedTemporaryFile(prefix=f".{name}.", suffix=".part", dir=cache, delete=False) as temporary:
        partial = Path(temporary.name).resolve()
    assert partial.parent == cache.resolve()
    try:
        request = urllib.request.Request(record["url"], headers={"User-Agent": "SuperAssist-IME-runtime-preparer/1"})
        print(f"Downloading official {name}", flush=True)
        with urllib.request.build_opener(GitHubRedirects(hosts)).open(request, timeout=60) as response:
            official_https(response.url, hosts)
            with partial.open("wb") as output:
                count = 0
                while block := response.read(1024 * 1024):
                    count += len(block)
                    if count > record["bytes"]:
                        raise ValueError(f"Download exceeds pinned size: {name}")
                    output.write(block)
        verify(partial, record)
        if target.exists():
            verify(target, record)
        else:
            partial.replace(target)
        return target
    finally:
        if partial.exists():
            partial.unlink()


def safe_member(info: zipfile.ZipInfo) -> PurePosixPath:
    raw = info.filename
    path = PurePosixPath(raw)
    if (path.is_absolute() or "\\" in raw or ":" in raw or "\x00" in raw
            or any(part in ("", ".", "..") for part in raw.rstrip("/").split("/"))):
        raise ValueError(f"Unsafe archive member: {raw!r}")
    if stat.S_ISLNK(info.external_attr >> 16):
        raise ValueError(f"Archive links are not supported: {raw!r}")
    return path


def extract_apk(apk: Path, destination: Path, libraries: list[dict]) -> list[dict]:
    seen: set[str] = set()
    inventory = []
    total = 0
    with zipfile.ZipFile(apk) as archive:
        for info in archive.infolist():
            # APK signing/Kotlin metadata can use ':' names; they are never extracted.
            if not info.filename.startswith(("assets/", "lib/arm64-v8a/")):
                continue
            path = safe_member(info)
            if info.is_dir():
                continue
            parts = path.parts
            if parts[0] == "assets":
                # This font's redistribution permission has not been established.
                if path.name == "ChaiPUA-0.2.7-snow.ttf":
                    continue
                relative = path
            elif parts[:2] == ("lib", "arm64-v8a"):
                relative = PurePosixPath("jniLibs", *parts[1:])
            else:
                continue
            name = relative.as_posix()
            if name.casefold() in seen:
                raise ValueError(f"Duplicate/case-colliding output: {name}")
            seen.add(name.casefold())
            total += info.file_size
            if total > MAX_EXTRACTED_BYTES or len(seen) > 20000:
                raise ValueError("Archive exceeds extraction bounds")
            target = destination.joinpath(*relative.parts)
            target.parent.mkdir(parents=True, exist_ok=True)
            with archive.open(info) as source, target.open("xb") as output:
                shutil.copyfileobj(source, output, 1024 * 1024)
            inventory.append({"path": name, "bytes": target.stat().st_size, "sha256": sha256(target)})
    actual_native = {entry["path"] for entry in inventory if entry["path"].startswith("jniLibs/")}
    expected_native = {"jniLibs/" + entry["path"].removeprefix("lib/") for entry in libraries}
    if actual_native != expected_native:
        raise ValueError("APK native library inventory differs from pinned provenance")
    if not any(entry["path"].startswith("assets/") for entry in inventory):
        raise ValueError("APK contains no assets")
    for entry in libraries:
        verify(destination / ("jniLibs/" + entry["path"].removeprefix("lib/")), entry)
    return sorted(inventory, key=lambda entry: entry["path"])


def extract_speech(aar: Path, destination: Path, record: dict) -> None:
    with zipfile.ZipFile(aar) as archive:
        members = [entry for entry in archive.infolist() if entry.filename == "classes.jar"]
        if len(members) != 1:
            raise ValueError("AAR must contain exactly one classes.jar")
        safe_member(members[0])
        if members[0].file_size > 32 * 1024 * 1024:
            raise ValueError("Unexpected classes.jar size")
        with archive.open(members[0]) as source, destination.open("xb") as output:
            shutil.copyfileobj(source, output)
    if sha256(destination) != record["classes_jar_sha256"]:
        raise ValueError("AAR classes.jar SHA-256 mismatch")


def check_destination(source: Path, destination: Path) -> None:
    if destination.is_symlink():
        raise ValueError(f"Refusing output symlink: {destination}")
    if destination.exists() and (not destination.is_file() or sha256(destination) != sha256(source)):
        raise ValueError(f"Existing output differs; choose a clean output directory instead: {destination}")


def install_file(source: Path, destination: Path) -> None:
    if destination.exists():
        return  # Preflight has verified every existing file before any output is written.
    destination.parent.mkdir(parents=True, exist_ok=True)
    with source.open("rb") as stream, destination.open("xb") as output:
        shutil.copyfileobj(stream, output, 1024 * 1024)


def prepare(apk: Path, aar: Path, prebuilt: Path, speech: Path, manifest: dict) -> None:
    # TemporaryDirectory only owns its newly-created directory under the checkout's parent.
    # Existing runtime inputs are never recursively removed or replaced.
    with tempfile.TemporaryDirectory(prefix=".superassist-runtime-", dir=REPO.parent) as temporary:
        stage = Path(temporary).resolve()
        assert stage.parent == REPO.parent.resolve() and stage.name.startswith(".superassist-runtime-")
        native_stage = stage / "runtime"
        native_stage.mkdir()
        inventory = extract_apk(apk, native_stage, manifest["libraries"])
        jar_stage = stage / "sherpa-classes.jar"
        extract_speech(aar, jar_stage, manifest["sherpa_aar"])
        receipt = {"schema": 1, "origin": manifest["origin"], "sherpa_aar": manifest["sherpa_aar"],
                   "excluded_assets": ["ChaiPUA-0.2.7-snow.ttf"], "files": inventory}
        (native_stage / RECEIPT).write_text(json.dumps(receipt, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
        expected = {entry["path"] for entry in inventory} | {RECEIPT}
        if prebuilt.exists():
            for target in prebuilt.rglob("*"):
                if target.is_symlink() or (target.is_file() and target.relative_to(prebuilt).as_posix() not in expected):
                    raise ValueError(f"Unexpected existing output; use a clean --prebuilt-dir: {target}")
        pairs = [(native_stage / name, prebuilt / name) for name in sorted(expected)] + [(jar_stage, speech)]
        for source, target in pairs:
            check_destination(source, target)
        for source, target in pairs:
            install_file(source, target)
        print(f"Prepared and verified {len(inventory)} assets/libraries; {len(manifest['libraries'])} arm64 native libraries")
        print(f"Runtime directory: {prebuilt}\nSpeech classes: {speech}")


def prepare_office(cache: Path, offline: bool, restore: bool, supplied: Path | None,
                   directory: Path = OFFICE_DIRECTORY) -> None:
    manifest = json.loads(OFFICE_PROVENANCE.read_text(encoding="utf-8"))
    package = manifest["package"]
    if package["url"] != OFFICE_URL or package["version"] != "7.12.6":
        raise ValueError("Office recipe requires the pinned official npm 7.12.6 package")
    expected_names = {"index.js", "odr-core.mjs", "odr-core.wasm"}
    if {item["path"] for item in manifest["files"]} != expected_names or len(manifest["files"]) != 3:
        raise ValueError("Invalid Office file inventory")
    missing = []
    for item in manifest["files"]:
        if item["archive_path"] != "package/" + item["path"]:
            raise ValueError("Invalid Office archive mapping")
        target = directory / item["path"]
        if target.exists() or target.is_symlink():
            verify(target, item)
        else:
            missing.append(item)
    if missing and not restore:
        raise ValueError("Office engine files missing; run with --restore-office (or restore checked-in files)")
    if missing or supplied is not None:
        archive = obtain(package, supplied, cache, offline)
        # Read only the three fixed regular members; never unpack arbitrary TAR paths.
        with tarfile.open(archive, "r:gz") as source:
            payloads = {}
            for item in manifest["files"]:
                matches = [entry for entry in source.getmembers() if entry.name == item["archive_path"]]
                if len(matches) != 1 or not matches[0].isfile() or matches[0].size != item["bytes"]:
                    raise ValueError(f"Invalid Office TAR member: {item['path']}")
                stream = source.extractfile(matches[0])
                assert stream is not None
                with stream:
                    data = stream.read(item["bytes"] + 1)
                if len(data) != item["bytes"] or hashlib.sha256(data).hexdigest() != item["sha256"]:
                    raise ValueError(f"Office content SHA-256 mismatch: {item['path']}")
                payloads[item["path"]] = data
            directory.mkdir(parents=True, exist_ok=True)
            for item in missing:
                with (directory / item["path"]).open("xb") as target:
                    target.write(payloads[item["path"]])
    print("Verified Office 7.12.6 engine files (JavaScript, module and WASM)")


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--offline", action="store_true", help="Never access the network; use supplied inputs or verified cache")
    parser.add_argument("--apk", type=Path, help="Local official CyIME 1.16.8 arm64 APK")
    parser.add_argument("--aar", type=Path, help="Local official Sherpa 1.13.8 static-link AAR")
    parser.add_argument("--restore-office", action="store_true", help="Restore missing fixed Office engine files from official npm")
    parser.add_argument("--office-tgz", type=Path, help="Local official odr-core 7.12.6 TGZ; use with --restore-office if files are missing")
    parser.add_argument("--cache-dir", type=Path, default=REPO.parent / "superassist-runtime-downloads")
    parser.add_argument("--prebuilt-dir", type=Path, default=REPO.parent / "learning-prebuilt")
    parser.add_argument("--speech-jar", type=Path, default=REPO.parent / "learning-deps/sherpa-classes.jar")
    args = parser.parse_args(argv)
    try:
        manifest = load_provenance()
        cache = outside_checkout(args.cache_dir, "Cache")
        prebuilt = outside_checkout(args.prebuilt_dir, "Runtime output")
        speech = outside_checkout(args.speech_jar, "Speech classes output")
        if prebuilt in speech.parents or prebuilt == speech or speech in prebuilt.parents:
            raise ValueError("Runtime directory and speech JAR must be separate output paths")
        prepare_office(cache, args.offline, args.restore_office, args.office_tgz)
        apk = obtain(manifest["origin"], args.apk, cache, args.offline)
        aar = obtain(manifest["sherpa_aar"], args.aar, cache, args.offline)
        prepare(apk, aar, prebuilt, speech, manifest)
    except (OSError, ValueError, KeyError, zipfile.BadZipFile, tarfile.TarError) as error:
        print(f"Preparation failed: {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
