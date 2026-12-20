"""Fail closed before Inno sees a payload. Requires Python 3.12+ and Git."""
from __future__ import annotations

import argparse
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import re
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[1]
PRODUCT = {
    "Upracadabra.exe", "Upracadabra.dll", "Upracadabra.Core.dll",
    "Upracadabra.Platform.Windows.dll", "Upracadabra.deps.json",
    "Upracadabra.runtimeconfig.json",
}
LEGAL = {"LICENSE.txt", "THIRD-PARTY-NOTICES.txt"}
ROOT_FILES = LEGAL | {".gitignore", ".gitattributes", "Directory.Build.props",
                      "NuGet.Config", "NuGet.offline.config", "README.md", "PRIVACY.md",
                      ".github/ISSUE_TEMPLATE/bug_report.md", ".github/workflows/windows.yml"}
# The public documentation commit predates the MIT source release. Only this
# exact root can contain the superseded license and documentation identity.
DOCS_ROOT = "295076322144b7d21a53eb9f4693591499d0d4da"
PROJECT_ID = b"JRFworks <builds@jrf.invalid>"
INPUTS = {"installer/Upracadabra.iss", "scripts/Pack.ps1", "scripts/privacy.py",
          "scripts/Pack-Store.ps1", "installer/Store/AppxManifest.xml",
          "scripts/runtime.sha256", "scripts/approved-inputs.sha256"}
CODE = {".cs", ".csproj", ".xaml", ".manifest", ".ps1", ".py"}
BANNED = re.compile(
    r"(?i)(?:[a-z]:[/\\]+(?:users|documents and settings|code)[/\\]+|"
    r"/(?:home|users)/[^/\s]+/|S-1-5-21-\d{4,}-\d+-\d+-\d+|"
    r"-----BEGIN (?:\w+ )?PRIVATE KEY-----|gh[pousr]_[A-Za-z0-9]{30,}|"
    r"github_pat_[\w]{30,}|"
    r'"(?:ComputerName|MachineName|UserProfile|UserSid|NetworkAdapters|'
    r'WindowsProductId|SerialNumber|Hostname|IpAddress|LocalAppData)"\s*:\s*"[^"]+"|'
    r'"Snapshot"\s*:\s*\{[^}]{0,256}"Rows"\s*:|'
    r'"Installed"\s*:\s*\{[^}]{0,400}"InstalledVersion"\s*:)')
DEBUG_MARKERS = [
    "RunSmokeAsync", "SaveWindowScreenshot", "NativeFrameCapture",
    "RunInstalledAcceptanceAsync", "ApprovalFixture", "InspectionCommandDispatcher",
    "OwnerReadOnlyDiagnostic", "BatchElevationDiagnostic", "ProviderUiProbe",
    "RunOwnerAcceptanceDiagnosticAsync", "RunDialogDesignPreviewAsync",
    "CreateMockupValidationViewModel", "UI_DIAGNOSTICS", "InstalledUpdateAcceptance",
    "--prepare-", "--smoke-test", "--inspect-", "--owner-", "--recover-cancel-",
    "--batch-elevation-test", "--motion-test", "--dialog-design-preview",
]
# Never store a developer's username, machine name or working path as filter data.
LOCAL = [os.environ.get(x, "") for x in
         ("COMPUTERNAME", "USERPROFILE", "LOCALAPPDATA", "APPDATA", "HOMEPATH")]
LOCAL += [str(ROOT), str(ROOT).replace("\\", "/")]
LOCAL = {s.casefold() for s in LOCAL if len(s) >= 4}
USER = os.environ.get("USERNAME", "").casefold()


def require(ok, message):
    if not ok:
        raise ValueError(message)


def git(*args):
    return subprocess.check_output(["git", "-C", str(ROOT), *args])


def sha(data):
    return hashlib.sha256(data).hexdigest()


def inspect_data(data, label, *, binary=False, product=False, legal=False, sample=False):
    # Check paths even in embedded, NUL-separated and unaligned .NET strings.
    if binary:
        lower = data.lower()
        for term in [*LOCAL, ":\\users\\", ":/users/", ":\\code\\", ":/code/"]:
            for codec in ("utf-8", "utf-16le"):
                require(term.encode(codec) not in lower, f"Local path or host in {label}")
        if product:
            # The SDK's unmodified native host carries one upstream debug record.
            # Authorize that specific record, never a path produced by the local compiler.
            if label == "Upracadabra.exe":
                refs = re.findall(rb"[\x20-\x7e]+\.pdb", data)
                require(len(refs) == lower.count(b".pdb") == 1 and sha(refs[0]) ==
                        "296975cfe549ee10d585b24805769129c027872ee8085ccfb35f5192ab57dc48", "Unreviewed native apphost")
            else:
                require(b".pdb" not in lower.replace(b"\x00", b""), f"Unexpected debug reference in {label}")
            # User strings in the CLR metadata heap are UTF-16LE. Vendor notices use UTF-8.
            if len(USER) >= 4 and USER not in {"user", "admin", "administrator", "default", "system", "build", "test", "runner"}:
                require(USER.encode("utf-16le") not in lower, f"Account marker in {label}")
            for term in DEBUG_MARKERS:
                for codec in ("utf-8", "utf-16le"):
                    require(term.encode(codec) not in data, f"Test code in {label}")
            require(not re.search(rb"S-1-5-21-\d{4,}-\d+-\d+-\d+", data.replace(b"\0", b"")),
                    f"Account identifier in {label}")
        return
    if data.startswith((b"\xff\xfe", b"\xfe\xff")):
        text = data.decode("utf-16")
    else:
        text = data.decode("utf-8-sig")
    require("\0" not in text, f"Unexpected binary in {label}")
    folded = text.casefold()
    require(not any(x in folded for x in LOCAL), f"Local path or host in {label}")
    if not legal and not sample:
        require(not BANNED.search(text), f"Private data or captured inventory in {label}")
        if len(USER) >= 4 and USER not in {"user", "admin", "administrator", "default", "system", "build", "test", "runner"}:
            require(not re.search(r"(?<![\w])" + re.escape(USER) + r"(?![\w])", folded),
                    f"Local account reference in {label}")


def hashes(name):
    values = {}
    for line in (ROOT / "scripts" / name).read_text(encoding="utf-8").splitlines():
        digest, path = line.split("  ", 1)
        require(re.fullmatch("[a-f0-9]{64}", digest) and path not in values,
                "Invalid approved file list")
        values[path] = digest
    return values


def check_path(name, approved):
    p = PurePosixPath(name)
    require(not any(c.casefold() in {"bin", "obj", "artifacts", "evidence", "archive",
                                      "testresults", "smoke-cache", "update-attempts"}
                    for c in p.parts), "Private build or evidence path")
    allowed = (name in ROOT_FILES | INPUTS or name in approved or
               (p.parts[0] in {"src", "tests"} and p.suffix in CODE))
    require(allowed, f"Unexpected tracked file type ({p.suffix}). Review before release.")


def check_identity(rev, meta):
    inspect_data(meta, "commit metadata")
    identity = (b"Upracadabra Documentation <docs@upracadabra.invalid>"
                if rev == DOCS_ROOT else PROJECT_ID)
    require(meta.splitlines()[:2] == [identity, identity],
            "Use the project build identity for preserved commits")


def source():
    require(not git("status", "--porcelain=v1", "--untracked-files=all"),
            "Use a clean, committed checkout for packaging")
    require(git("rev-parse", "--is-shallow-repository").strip() == b"false",
            "Cannot review incomplete history")
    require(not git("replace", "-l"), "Cannot review substituted Git objects")
    require(git("rev-list", "--max-parents=0", "--all").decode().splitlines() == [DOCS_ROOT],
            "Unexpected history root")
    approved = hashes("approved-inputs.sha256")
    commits = git("rev-list", "--all").decode().splitlines()
    require(commits, "Missing source history")
    blobs = {}
    for rev in commits:
        meta = git("show", "-s", "--format=%an <%ae>%n%cn <%ce>%n%B", rev)
        check_identity(rev, meta)
        for line in git("ls-tree", "-r", "-z", rev).split(b"\0"):
            if not line:
                continue
            fields, raw = line.split(b"\t", 1)
            mode, kind, oid = fields.split()
            require(kind == b"blob" and mode in (b"100644", b"100755"), "Linked file in history")
            name = raw.decode("utf-8")
            inspect_data(raw, "source path")
            check_path(name, approved)
            if rev == DOCS_ROOT and name == "LICENSE.txt":
                require(oid == b"038b64b99054e1c4c547e0ceef11bc564694b2ae",
                        "Unexpected original license")
                inspect_data(git("cat-file", "blob", oid.decode()), name, legal=True)
                continue
            blobs.setdefault(oid, set()).add(name)
    # Stream all unique stored objects, including files deleted in later commits.
    with subprocess.Popen(["git", "-C", str(ROOT), "cat-file", "--batch"],
                          stdin=subprocess.PIPE, stdout=subprocess.PIPE) as proc:
        try:
            for oid, names in blobs.items():
                proc.stdin.write(oid + b"\n")
                proc.stdin.flush()
                key, kind, length = proc.stdout.readline().split()
                require(key == oid and kind == b"blob", "Unexpected Git object")
                data = proc.stdout.read(int(length))
                require(proc.stdout.read(1) == b"\n", "Incomplete Git object")
                for name in names:
                    locked = name in approved
                    if locked:
                        require(sha(data) == approved[name], f"Unreviewed static asset in history: {name}")
                    inspect_data(data, name, binary=name.endswith((".png", ".ico", ".rtf")),
                                 legal=name.startswith("LICENSES/") or name in LEGAL,
                                 sample=locked and name.startswith("tests/"))
        finally:
            proc.stdin.close()
        require(proc.wait() == 0, "Could not read source history")
    for name, digest in approved.items():
        require((ROOT / name).is_file() and sha((ROOT / name).read_bytes()) == digest,
                f"Unreviewed or missing input: {name}")
    print(f"Source verified: {len(commits)} commits, {len(blobs)} unique objects")


def validate_files(folder, expected):
    require(folder.is_dir() and not folder.is_symlink() and not folder.is_junction(),
            "Invalid output directory")
    actual = set()
    for f in folder.rglob("*"):
        require(not f.is_symlink() and not f.is_junction(), "Linked release path")
        if f.is_file():
            require(f.stat().st_nlink == 1, "Hard-linked release file")
            actual.add(f.relative_to(folder).as_posix())
    require(actual == expected, f"Unapproved release contents ({len(actual - expected)} unexpected, "
                                f"{len(expected - actual)} missing)")


def check_distribution(images, store):
    app = images["Upracadabra.dll"]
    worker = "--native-dependency-worker".encode("utf-16le")
    elevation = "--native-elevated-batch".encode("utf-16le")
    verb = "runas".encode("utf-16le")
    require(worker in app, "Missing dependency worker")
    if store:
        for data in images.values():
            require(elevation not in data and verb not in data, "Unexpected elevation support")
        for marker in (b"GitHubInstallerUpdateBackend", b"WindowsInstallerLauncher"):
            require(marker not in app, "Unexpected desktop self-update support")
        require(b"StoreManaged" in app, "Missing Store policy")
    else:
        platform = images["Upracadabra.Platform.Windows.dll"]
        require(elevation in app and elevation in platform and verb in platform,
                "Missing desktop approval worker")
        require(b"GitHubInstallerUpdateBackend" in app and b"StoreManaged" not in app,
                "Unexpected desktop update policy")


def payload(folder, version, store=False):
    runtime = hashes("runtime.sha256")
    licenses = {p for p in hashes("approved-inputs.sha256") if p.startswith("LICENSES/")} | LEGAL
    require(not (runtime.keys() & (PRODUCT | licenses)), "Overlapping file policies")
    validate_files(folder, set(runtime) | licenses | PRODUCT)
    for name, digest in runtime.items():
        require(sha((folder / name).read_bytes()) == digest, f"Runtime hash changed: {name}")
    for name in licenses:
        require((folder / name).read_bytes() == (ROOT / name).read_bytes(), "License mismatch")
    for name in PRODUCT:
        data = (folder / name).read_bytes()
        inspect_data(data, name, binary=not name.endswith(".json"), product=True)
    check_distribution({p: (folder / p).read_bytes() for p in PRODUCT if p.endswith(".dll")}, store)
    config = json.loads((folder / "Upracadabra.runtimeconfig.json").read_bytes())["runtimeOptions"]
    require({"Microsoft.NETCore.App", "Microsoft.WindowsDesktop.App"} ==
            {x["name"] for x in config.get("includedFrameworks", [])}, "Missing bundled desktop runtime")
    deps = json.loads((folder / "Upracadabra.deps.json").read_bytes())
    require("Upracadabra/" + version in deps["libraries"], "Build version mismatch")
    require(deps["runtimeTarget"]["name"].endswith("/win-x64"), "Wrong platform")
    print(f"Verified {version} for Windows x64 including {len(runtime)} pinned runtime files")


def installer(folder, version):
    require(re.fullmatch(r"[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}(?:-preview)?", version), "Invalid version")
    preview = version.endswith("-preview")
    name = f"Upracadabra-Setup-{version}-win-x64" + (".exe" if preview else "-stable.exe")
    manifest = "upracadabra-win-x64-stable.json"
    validate_files(folder, {name} if preview else {name, manifest})
    data = (folder / name).read_bytes()
    require(data.startswith(b"MZ") and len(data) <= 268435456, "Invalid installer")
    inspect_data(data, name, binary=True)
    if preview:
        print("Local preview installer verified")
        return
    require(json.loads((folder / manifest).read_bytes()) == dict(
        SchemaVersion=1, PackageId="JRF.Upracadabra", Version=version,
        Channel="win-x64-stable", Architecture="x64", FileName=name,
        Size=len(data), Sha256=sha(data).upper()), "Installer manifest mismatch")
    print("Installer and manifest verified")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("phase", choices=["source", "payload", "installer"])
    parser.add_argument("--folder", type=Path)
    parser.add_argument("--version")
    parser.add_argument("--store", action="store_true")
    args = parser.parse_args()
    require(not args.store or args.phase == "payload", "Use --store with payload only")
    if args.phase == "source":
        source()
    else:
        require(args.folder and args.version, "Specify folder and version")
        if args.phase == "payload":
            payload(args.folder, args.version, args.store)
        else:
            installer(args.folder, args.version)


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, subprocess.CalledProcessError) as error:
        sys.exit(f"Release check failed: {error}")
