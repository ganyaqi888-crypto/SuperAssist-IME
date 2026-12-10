"""Offline safety/format checks for the pinned runtime preparation recipe."""
import hashlib
import importlib.util
import io
import json
from pathlib import Path
import stat
import tarfile
import tempfile
import unittest
from unittest.mock import patch
import zipfile

spec = importlib.util.spec_from_file_location("runtime_recipe", Path(__file__).with_name("prepare-superassist-runtime.py"))
recipe = importlib.util.module_from_spec(spec)
spec.loader.exec_module(recipe)


def record(data):
    return {"bytes": len(data), "sha256": hashlib.sha256(data).hexdigest()}


class RuntimePreparationTest(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="superassist-recipe-test-")
        self.root = Path(self.temp.name)

    def tearDown(self):
        self.temp.cleanup()

    def fixture(self):
        apk, aar = self.root / "official.apk", self.root / "official.aar"
        native, jar = b"native-fixture", b"jar-fixture"
        with zipfile.ZipFile(apk, "w") as archive:
            archive.writestr("META-INF/CyIME:app_release.kotlin_module", b"unused")
            archive.writestr("classes.dex", b"never copied")
            archive.writestr("assets/rime/schema.yaml", b"schema fixture")
            archive.writestr("assets/ChaiPUA-0.2.7-snow.ttf", b"excluded")
            archive.writestr("lib/arm64-v8a/librime_jni.so", native)
        with zipfile.ZipFile(aar, "w") as archive:
            archive.writestr("classes.jar", jar)
        manifest = {"origin": record(apk.read_bytes()),
                    "sherpa_aar": {**record(aar.read_bytes()), "classes_jar_sha256": record(jar)["sha256"]},
                    "libraries": [{"path": "lib/arm64-v8a/librime_jni.so", **record(native)}]}
        return apk, aar, manifest

    def test_public_provenance_is_fixed(self):
        manifest = recipe.load_provenance()
        self.assertEqual(14, len(manifest["libraries"]))
        self.assertEqual("97c2f34f555fa4f13f2d717ad8976c05e2eb6d1dde220f580c92414a501405a3", manifest["origin"]["sha256"])

    def test_local_wrong_digest_is_rejected(self):
        path = self.root / "wrong.apk"
        path.write_bytes(b"bad")
        with self.assertRaisesRegex(ValueError, "SHA-256 mismatch"):
            recipe.verify(path, record(b"new"))

    def test_offline_missing_input_never_opens_network(self):
        wanted = {"url": recipe.APK_URL, **record(b"fixture")}
        with patch.object(recipe.urllib.request, "build_opener", side_effect=AssertionError("network attempted")):
            with self.assertRaisesRegex(ValueError, "Offline input missing"):
                recipe.obtain(wanted, None, self.root / "cache", True)

    def test_redirects_only_allow_github_https(self):
        for url in (recipe.APK_URL, recipe.AAR_URL, "https://release-assets.githubusercontent.com/a?token=placeholder"):
            recipe.official_https(url)
        for url in ("http://github.com/a", "https://google.com/a", "https://github.com.example.org/a", "https://user@github.com/a", "https://github.com:8443/a"):
            with self.assertRaises(ValueError):
                recipe.official_https(url)

    def test_archive_paths_cannot_escape_or_create_windows_streams(self):
        for name in ("assets/../../outside", "/assets/x", "assets/../x", "assets/x:y", "assets\\x", "assets/./x"):
            info = zipfile.ZipInfo(name)
            # ZipInfo normalizes backslashes when constructed on Windows.
            info.filename = name
            with self.assertRaises(ValueError, msg=name):
                recipe.safe_member(info)
        link = zipfile.ZipInfo("assets/link")
        link.external_attr = (stat.S_IFLNK | 0o777) << 16
        with self.assertRaises(ValueError):
            recipe.safe_member(link)

    def test_case_collisions_are_rejected_on_every_platform(self):
        apk = self.root / "case.apk"
        with zipfile.ZipFile(apk, "w") as archive:
            archive.writestr("assets/A.txt", b"a")
            archive.writestr("assets/a.txt", b"b")
        with self.assertRaisesRegex(ValueError, "case-colliding"):
            recipe.extract_apk(apk, self.root / "staging", [])

    def test_preparation_maps_inputs_and_is_idempotent(self):
        apk, aar, manifest = self.fixture()
        out, jar = self.root / "prepared", self.root / "deps/classes.jar"
        recipe.prepare(apk, aar, out, jar, manifest)
        before = {path.relative_to(out).as_posix(): recipe.sha256(path) for path in out.rglob("*") if path.is_file()}
        self.assertIn("assets/rime/schema.yaml", before)
        self.assertIn("jniLibs/arm64-v8a/librime_jni.so", before)
        self.assertFalse((out / "classes.dex").exists())
        self.assertFalse((out / "assets/ChaiPUA-0.2.7-snow.ttf").exists())
        recipe.prepare(apk, aar, out, jar, manifest)
        self.assertEqual(before, {path.relative_to(out).as_posix(): recipe.sha256(path) for path in out.rglob("*") if path.is_file()})

    def test_conflicting_existing_data_survives_failed_preflight(self):
        apk, aar, manifest = self.fixture()
        out, jar = self.root / "prepared", self.root / "deps/classes.jar"
        out.mkdir()
        (out / "my-data.txt").write_bytes(b"keep me")
        with self.assertRaisesRegex(ValueError, "Unexpected existing output"):
            recipe.prepare(apk, aar, out, jar, manifest)
        self.assertEqual(b"keep me", (out / "my-data.txt").read_bytes())
        self.assertFalse(jar.exists())
        self.assertFalse((out / "assets").exists())

    def test_wrong_native_or_speech_content_is_rejected(self):
        apk, aar, manifest = self.fixture()
        manifest["libraries"][0]["sha256"] = "0" * 64
        with self.assertRaisesRegex(ValueError, "SHA-256 mismatch"):
            recipe.extract_apk(apk, self.root / "native", manifest["libraries"])
        manifest["sherpa_aar"]["classes_jar_sha256"] = "0" * 64
        with self.assertRaisesRegex(ValueError, "classes.jar SHA-256 mismatch"):
            recipe.extract_speech(aar, self.root / "classes.jar", manifest["sherpa_aar"])

    def office_fixture(self):
        archive = self.root / "office.tgz"
        files = []
        with tarfile.open(archive, "w:gz") as target:
            for name in ("index.js", "odr-core.mjs", "odr-core.wasm"):
                payload = ("fixture " + name).encode()
                member = tarfile.TarInfo("package/" + name)
                member.size = len(payload)
                target.addfile(member, io.BytesIO(payload))
                files.append({"path": name, "archive_path": member.name, **record(payload)})
        manifest = {"package": {"version": "7.12.6", "url": recipe.OFFICE_URL, **record(archive.read_bytes())}, "files": files}
        provenance = self.root / "office.json"
        provenance.write_text(json.dumps(manifest), encoding="utf-8")
        return archive, provenance

    def test_office_missing_requires_explicit_restore(self):
        archive, provenance = self.office_fixture()
        with patch.object(recipe, "OFFICE_PROVENANCE", provenance):
            with self.assertRaisesRegex(ValueError, "Office engine files missing"):
                recipe.prepare_office(self.root / "cache", True, False, archive, self.root / "office")
        self.assertFalse((self.root / "office").exists())

    def test_office_offline_restore_and_repeat(self):
        archive, provenance = self.office_fixture()
        directory = self.root / "office"
        with patch.object(recipe, "OFFICE_PROVENANCE", provenance):
            recipe.prepare_office(self.root / "cache", True, True, archive, directory)
            recipe.prepare_office(self.root / "cache", True, False, None, directory)
        self.assertEqual(3, len(list(directory.iterdir())))
        self.assertEqual(b"fixture odr-core.wasm", (directory / "odr-core.wasm").read_bytes())

    def test_office_existing_edits_are_not_overwritten(self):
        archive, provenance = self.office_fixture()
        directory = self.root / "office"
        directory.mkdir()
        target = directory / "index.js"
        target.write_bytes(b"local edit")
        with patch.object(recipe, "OFFICE_PROVENANCE", provenance):
            with self.assertRaisesRegex(ValueError, "SHA-256 mismatch"):
                recipe.prepare_office(self.root / "cache", True, True, archive, directory)
        self.assertEqual(b"local edit", target.read_bytes())
        self.assertFalse((directory / "odr-core.wasm").exists())


if __name__ == "__main__":
    unittest.main()
