"""Offline negative controls for the release checks. Uses only synthetic data."""
from pathlib import Path
import sys
import tempfile
import unittest

sys.dont_write_bytecode = True
sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "scripts"))
import privacy


class ReleaseChecks(unittest.TestCase):
    def test_preview_setup_has_no_stable_channel_or_manifest(self):
        with tempfile.TemporaryDirectory() as root:
            folder = Path(root)
            setup = folder / "Upracadabra-Setup-1.2.3-preview-win-x64.exe"
            setup.write_bytes(b"MZ" + bytes(128))
            privacy.installer(folder, "1.2.3-preview")
            with self.assertRaises(ValueError):
                privacy.installer(folder, "1.2.3")
            setup.write_bytes(b"invalid")
            with self.assertRaises(ValueError):
                privacy.installer(folder, "1.2.3-preview")
            setup.write_bytes(b"MZ" + bytes(128))
            (folder / "upracadabra-win-x64-stable.json").write_text("{}")
            with self.assertRaises(ValueError):
                privacy.installer(folder, "1.2.3-preview")

    def test_stable_setup_still_requires_the_exact_release_manifest(self):
        with tempfile.TemporaryDirectory() as root:
            folder = Path(root)
            name = "Upracadabra-Setup-1.2.3-win-x64-stable.exe"
            setup = folder / name
            setup.write_bytes(b"MZ" + bytes(128))
            with self.assertRaises(ValueError):
                privacy.installer(folder, "1.2.3")
            import hashlib
            import json
            manifest = dict(SchemaVersion=1, PackageId="JRF.Upracadabra", Version="1.2.3",
                            Channel="win-x64-stable", Architecture="x64", FileName=name,
                            Size=130, Sha256=hashlib.sha256(setup.read_bytes()).hexdigest().upper())
            (folder / "upracadabra-win-x64-stable.json").write_text(json.dumps(manifest))
            privacy.installer(folder, "1.2.3")
            setup.write_bytes(b"MZ" + bytes(129))
            with self.assertRaises(ValueError):
                privacy.installer(folder, "1.2.3")

    def test_identity_exception_only_for_original_docs(self):
        docs = b"Upracadabra Documentation <docs@upracadabra.invalid>\n"
        owner = privacy.PROJECT_ID + b"\n"
        privacy.check_identity(privacy.DOCS_ROOT, docs * 2)
        privacy.check_identity("new", owner * 2)
        for people in [docs * 2, docs + owner, owner + docs, owner,
                       owner + b"Example <author@example.invalid>\n"]:
            with self.assertRaises(ValueError):
                privacy.check_identity("new", people)

    def test_nested_and_escaped_profile_paths(self):
        for slash in ["/", "\\", "\\\\"]:
            value = slash.join(["Z:", "Users", "example", "settings"])
            for enc in ("utf-8", "utf-16"):
                with self.assertRaises(ValueError):
                    privacy.inspect_data(value.encode(enc), "sample")

    def test_unaligned_binary_markers(self):
        for value in ["Z:" + "/Users/example", "run." + "pdb", "--owner-" + "test",
                      "S-1-5-21-" + "456789-10-11-12"]:
            for enc in ("utf-8", "utf-16le"):
                with self.assertRaises(ValueError):
                    privacy.inspect_data(b"\x01" + value.encode(enc), "sample.dll",
                                         binary=True, product=True)

    def test_no_device_captures(self):
        for data in [b'{"ComputerName":' + b'"fixture"}', b'{"Snapshot":' + b'{"Rows":[]}}',
                     b'{"Installed":' + b'{"InstalledVersion":"1"}}']:
            with self.assertRaises(ValueError):
                privacy.inspect_data(data, "sample")

    def test_forbidden_history_paths(self):
        for name in ["src/archive/example.cs", "src/snapshot.json", "docs/proof.png",
                     "tests/sample.trx", "scripts/export.bundle", "tests/Fixtures/new.jsonl"]:
            with self.assertRaises(ValueError):
                privacy.check_path(name, {})

    def test_distributions_cannot_be_exchanged(self):
        dependency = "--native-dependency-worker".encode("utf-16le")
        elevated = "--native-elevated-batch".encode("utf-16le")
        verb = "runas".encode("utf-16le")
        app, core, windows = ("Upracadabra.dll", "Upracadabra.Core.dll",
                              "Upracadabra.Platform.Windows.dll")
        store = {app: dependency + b"StoreManaged", core: b"", windows: b""}
        desktop = {app: dependency + elevated + b"GitHubInstallerUpdateBackend",
                   core: b"", windows: elevated + verb}
        privacy.check_distribution(store, True)
        privacy.check_distribution(desktop, False)
        with self.assertRaises(ValueError):
            privacy.check_distribution(store, False)
        for sample in [desktop, store | {app: b"StoreManaged"}, store | {core: verb},
                       store | {windows: elevated}, store | {app: store[app] + b"WindowsInstallerLauncher"}]:
            with self.assertRaises(ValueError):
                privacy.check_distribution(sample, True)

    def test_closed_file_list(self):
        with tempfile.TemporaryDirectory() as temp:
            folder = Path(temp)
            (folder / "expected.txt").write_text("fixture", encoding="utf-8")
            privacy.validate_files(folder, {"expected.txt"})
            (folder / "snapshot.json").write_text("{}", encoding="utf-8")
            with self.assertRaises(ValueError):
                privacy.validate_files(folder, {"expected.txt"})


if __name__ == "__main__":
    unittest.main()
