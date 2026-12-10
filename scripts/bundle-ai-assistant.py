#!/usr/bin/env python3
"""Build the built-in assistant from its reviewed sources; standard library only.

Tests and user settings are excluded by an explicit package file allowlist.
Run from any directory: python scripts/bundle-ai-assistant.py [--check]
"""
from pathlib import Path
from zipfile import ZipFile, ZipInfo, ZIP_DEFLATED
from io import BytesIO
import argparse
import hashlib
import re

ROOT = Path(__file__).resolve().parents[1]
SOURCE = ROOT / "plugins/ai-assistant"
TARGET = ROOT / "app/src/learning/assets/builtin-plugins/ai-assistant.xipk"
FILES = (
    "LICENSE", "README.txt", "main.lua", "manifest.yaml",
    "libs/api.lua", "libs/calc.lua", "libs/response.lua", "libs/skills.lua",
)


def build() -> bytes:
    manifest = (SOURCE / "manifest.yaml").read_text(encoding="utf-8")
    assert re.search(r"^id: org\.cyime\.community\.ai_assistant$", manifest, re.M)
    version = re.search(r"^version: (\d+\.\d+\.\d+)$", manifest, re.M).group(1)
    installer = (ROOT / "app/src/main/java/com/kingzcheung/xime/settings/BuiltinAiAssistant.kt").read_text(encoding="utf-8")
    assert f'const val VERSION = "{version}"' in installer, "Bump installer and manifest together"
    archive = BytesIO()
    with ZipFile(archive, "w", compression=ZIP_DEFLATED, compresslevel=9) as output:
        for name in sorted(FILES):
            content = (SOURCE / name).read_bytes()
            assert not re.search(rb"sk-[A-Za-z0-9]{16,}", content), f"Credential-like literal in {name}"
            entry = ZipInfo(name, date_time=(2026, 1, 1, 0, 0, 0))
            entry.compress_type = ZIP_DEFLATED
            entry.external_attr = 0o644 << 16
            output.writestr(entry, content)
    data = archive.getvalue()
    with ZipFile(BytesIO(data)) as package:
        assert package.testzip() is None
        assert set(package.namelist()) == set(FILES)
    return data


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--check", action="store_true", help="Verify checked-in asset exactly matches sources")
    args = parser.parse_args()
    data = build()
    if args.check:
        if not TARGET.is_file() or TARGET.read_bytes() != data:
            raise SystemExit("Bundled assistant is stale: run python scripts/bundle-ai-assistant.py")
    else:
        TARGET.parent.mkdir(parents=True, exist_ok=True)
        TARGET.write_bytes(data)
    print(f"{TARGET.relative_to(ROOT)} {len(data)} bytes sha256={hashlib.sha256(data).hexdigest()}")
