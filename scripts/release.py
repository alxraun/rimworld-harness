#!/usr/bin/env python3
# parents: @.frostline/graph/m-distribution.xml
"""Build, verify and publish a RimWorldHarness release on GitHub Releases.

    python scripts/release.py <version> [--dry-run] [--repo OWNER/NAME]
                              [--resume] [--skip-tests] [-v]

<version> is Semantic Versioning with an optional leading v (v0.1.0, 0.2.0-beta.1).
Build metadata (+...) is not accepted: MSBuild rejects it and the tag carries it badly.

Dry run performs the complete local build and verification into artifacts/<tag>/
and touches neither Git nor GitHub. Publishing additionally requires a clean tree,
a pushed HEAD, GitHub CLI authentication and write access to the repository.

Exit codes: 0 success, 1 failure, 2 invalid arguments.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
import re
import shutil
import struct
import subprocess
import sys
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
PROJECT = ROOT / "src" / "RWH" / "RWH.csproj"
ARTIFACTS = ROOT / "artifacts"
BUILD = ARTIFACTS / ".build"
CHANGELOG = ROOT / "CHANGELOG.md"

# rid -> (asset name, expected executable format and machine)
TARGETS = {
    "linux-x64": ("rwh-linux-x64", ("ELF", 0x3E)),
    "win-x64": ("rwh-win-x64.exe", ("PE", 0x8664)),
    "osx-x64": ("rwh-osx-x64", ("MachO", 0x01000007)),
    "osx-arm64": ("rwh-osx-arm64", ("MachO", 0x0100000C)),
}
SEMVER = re.compile(
    r"^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)"
    r"(?:-(?:0|[1-9]\d*|\d*[A-Za-z-][0-9A-Za-z-]*)(?:\.(?:0|[1-9]\d*|\d*[A-Za-z-][0-9A-Za-z-]*))*)?$"
)

VERBOSE = False


class ReleaseError(Exception):
    pass


# -------------------------------------------------------------------------------- output

def log(text: str = "") -> None:
    print(text, flush=True)


def fail(message: str, hint: str | None = None) -> None:
    print(f"error: {message}", file=sys.stderr)
    if hint:
        print(hint, file=sys.stderr)


class step:
    """One workflow stage: prints `label OK` on success. On failure prints FAIL, keeps
    every line the underlying command said (nothing is suppressed) and re-raises."""

    def __init__(self, label: str):
        self.label = label

    def __enter__(self):
        print(f"{self.label:<26} ", end="", flush=True)
        self.start = time.monotonic()
        return self

    def __exit__(self, exc_type, exc, tb):
        if exc is None:
            print(f"OK    {time.monotonic() - self.start:5.1f}s", flush=True)
        else:
            print("FAIL", file=sys.stderr, flush=True)
        return False


def skipped(label: str, reason: str) -> None:
    log(f"{label:<26} SKIP  {reason}")


# -------------------------------------------------------------------------------- subprocess

def run(*cmd, cwd: Path = ROOT, check: bool = True) -> subprocess.CompletedProcess:
    """Output is captured and shown only on failure or with -v: success stays one
    line per step while a broken build keeps its full compiler diagnostics."""
    cmd = [str(c) for c in cmd]
    if VERBOSE:
        log("$ " + " ".join(cmd))
    result = subprocess.run(cmd, cwd=cwd, text=True, capture_output=True)
    if result.returncode != 0 and check:
        if result.stdout.strip():
            print(result.stdout.rstrip(), file=sys.stderr)
        if result.stderr.strip():
            print(result.stderr.rstrip(), file=sys.stderr)
        raise ReleaseError(f"exit {result.returncode}: {' '.join(cmd[:5])}")
    return result


def gh(*args, repo: str | None = None, check: bool = True) -> subprocess.CompletedProcess:
    cmd = ["gh", *args] + (["--repo", repo] if repo else [])
    return run(*cmd, check=check)


def gh_json(*args, repo: str | None = None) -> dict:
    return json.loads(gh(*args, repo=repo).stdout)


# -------------------------------------------------------------------------------- git / github

def detect_repo() -> str:
    env = os.environ.get("RWH_RELEASE_REPO")
    if env:
        return env
    url = run("git", "remote", "get-url", "origin").stdout.strip()
    match = re.search(r"github\.com[:/]([^/]+/[^/]+?)(?:\.git)?/?$", url)
    if not match:
        raise ReleaseError(f"cannot derive OWNER/NAME from the origin remote ({url!r}); pass --repo")
    return match.group(1)


def git_state(tag: str) -> dict:
    head = run("git", "rev-parse", "HEAD").stdout.strip()
    dirty = subprocess.run(["git", "status", "--porcelain", "--untracked-files=normal"], cwd=ROOT, text=True, capture_output=True).stdout
    refs = dict(line.split("\t")[::-1] for line in run("git", "ls-remote", "--tags", "origin", f"refs/tags/{tag}*").stdout.splitlines())
    # An annotated tag publishes its own object; the peeled ^{} entry is the commit.
    remote_tag = refs.get(f"refs/tags/{tag}^{{}}") or refs.get(f"refs/tags/{tag}")
    return {"head": head, "clean": dirty.strip() == "", "dirty_list": dirty, "remote_tag": remote_tag}


def release_notes(version: str) -> tuple[Path, bool]:
    """Notes from the CHANGELOG.md section of this version; second item is True when
    the section is missing and GitHub has to generate the notes instead."""
    path = BUILD / "release-notes.md"
    if CHANGELOG.exists():
        text = CHANGELOG.read_text(encoding="utf-8")
        match = re.search(rf"^## \[{re.escape(version)}\][^\n]*\n(.*?)(?=^## \[|\Z)", text, re.S | re.M)
        if match and match.group(1).strip():
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_text(match.group(1).strip() + "\n", encoding="utf-8")
            return path, False
    return path, True


def rollback_hint(tag: str, repo: str) -> str:
    return (
        "Nothing was overwritten. To roll back:\n"
        f"  gh release delete {tag} --repo {repo} --yes --cleanup-tag\n"
        f"  git tag -d {tag}\n"
        f"To continue the interrupted upload instead: python scripts/release.py {tag[1:]} --resume"
    )


# -------------------------------------------------------------------------------- artifacts

def executable_format(path: Path) -> tuple[str, int]:
    with path.open("rb") as f:
        data = f.read(4096)
        if data[:4] == b"\x7fELF":
            return "ELF", struct.unpack_from("<H", data, 18)[0]
        if data[:2] == b"MZ":
            f.seek(struct.unpack_from("<I", data, 0x3C)[0])
            header = f.read(6)
            if header[:4] == b"PE\0\0":
                return "PE", struct.unpack_from("<H", header, 4)[0]
        if data[:4] in (b"\xcf\xfa\xed\xfe", b"\xfe\xed\xfa\xcf"):
            return "MachO", struct.unpack_from("<I", data, 4)[0]
    return "unknown", 0


def verify_artifact(path: Path, rid: str, version: str) -> None:
    size = path.stat().st_size if path.exists() else 0
    if size < 10 * 1024 * 1024:
        raise ReleaseError(f"{path.name}: {size} bytes, expected a self-contained executable")
    found = executable_format(path)
    if found != TARGETS[rid][1]:
        raise ReleaseError(f"{path.name}: format {found[0]} machine 0x{found[1]:x}, expected {TARGETS[rid][1][0]} 0x{TARGETS[rid][1][1]:x} for {rid}")
    # The informational version attribute is stored as UTF-8 text inside the bundle.
    with path.open("rb") as f:
        if version.encode() not in f.read():
            raise ReleaseError(f"{path.name}: version {version} is not embedded; the build ignored -p:Version")


def smoke_test(binary: Path, version: str) -> None:
    label = "Smoke test"
    if not sys.platform.startswith("linux"):
        skipped(label, f"only the build host runs; {sys.platform} cannot execute {binary.name}")
        return
    with step(label):
        reported = subprocess.run([str(binary), "--version"], text=True, capture_output=True)
        if reported.returncode != 0:
            raise ReleaseError(f"{binary.name} --version exited {reported.returncode}: {reported.stderr.strip()}")
        product = reported.stdout.strip()
        if not re.fullmatch(re.escape(version) + r"(?:\+[0-9a-f]{7,40})?", product):
            raise ReleaseError(f"{binary.name} --version printed {product!r}, expected {version}[+commit]")
        helped = subprocess.run([str(binary), "--help"], text=True, capture_output=True)
        if helped.returncode != 0 or "Usage: rwh" not in helped.stdout:
            raise ReleaseError(f"{binary.name} --help exited {helped.returncode}")


def run_tests(binary: Path) -> None:
    with step("Offline E2E (A)"):
        run("dotnet", "build", "tests/E2E", "-m:1", "--disable-build-servers")
        run("dotnet", "publish", "tests/Fixture", "-m:1", "--disable-build-servers", "-p:PublishSingleFile=false", "-o", ".work/e2e/pub/fixture")
        runner = ROOT / "tests" / "E2E" / "bin" / "Debug" / "net10.0" / "E2E"
        fixture = ROOT / ".work" / "e2e" / "pub" / "fixture" / "RimWorld"
        result = run(runner, binary, fixture, "A", check=False)
        print(result.stdout.rstrip())
        if result.returncode != 0:
            raise ReleaseError(f"offline E2E group A exited {result.returncode}; see the session directory in the output above")


# -------------------------------------------------------------------------------- workflow

def preflight(args, tag: str, repo: str) -> dict:
    with step("Checking git and GitHub"):
        state = git_state(tag)
        if state["remote_tag"] and state["remote_tag"] != state["head"]:
            raise ReleaseError(f"remote tag {tag} points at {state['remote_tag'][:12]}, HEAD is {state['head'][:12]}; tags are never moved")
        if not args.resume:
            if not state["clean"]:
                print(state["dirty_list"], file=sys.stderr, end="")
                raise ReleaseError("uncommitted or untracked changes; commit or remove them first")
            if state["remote_tag"]:
                raise ReleaseError(f"tag {tag} already exists on origin; use --resume to continue a draft release")
        if gh("auth", "status", check=False).returncode != 0:
            raise ReleaseError("GitHub CLI is not authenticated", "run: gh auth login")
        # gh repo view takes the repository as a positional argument, not --repo.
        info = gh_json("repo", "view", repo, "--json", "viewerPermission,defaultBranchRef") if repo \
            else gh_json("repo", "view", "--json", "viewerPermission,defaultBranchRef")
        if info.get("viewerPermission") not in ("ADMIN", "MAINTAIN", "WRITE"):
            raise ReleaseError(f"{repo}: your permission is {info.get('viewerPermission')}; write access is required")
        run("git", "fetch", "--quiet", "origin")
        branch = f"origin/{info['defaultBranchRef']['name']}"
        if run("git", "merge-base", "--is-ancestor", state["head"], branch, check=False).returncode != 0:
            raise ReleaseError(f"HEAD {state['head'][:12]} is not on {branch}; push first")
        if gh("release", "view", tag, repo=repo, check=False).returncode == 0:
            if not gh_json("release", "view", tag, "--json", "isDraft", repo=repo)["isDraft"]:
                raise ReleaseError(f"release {tag} is already published; releases are never overwritten")
            if not args.resume:
                raise ReleaseError(f"draft release {tag} exists; rerun with --resume or delete it")
        return state


def build(version: str) -> dict[str, Path]:
    out = ARTIFACTS / f"v{version}"
    shutil.rmtree(BUILD, ignore_errors=True)
    out.mkdir(parents=True, exist_ok=True)
    with step("Building RWHRuntime"):
        run("dotnet", "build", "src/RWHRuntime", "-c", "Release", "-m:1", "--disable-build-servers")
    assets: dict[str, Path] = {}
    for rid, (name, _) in TARGETS.items():
        with step(f"Publishing {rid}"):
            publish_dir = BUILD / rid
            run("dotnet", "publish", PROJECT, "-c", "Release", "-r", rid, f"-p:Version={version}", "-m:1", "--disable-build-servers", "-o", publish_dir)
            target = out / name
            shutil.copy2(publish_dir / ("rwh.exe" if rid == "win-x64" else "rwh"), target)
            target.chmod(0o755)
            assets[name] = target
    with step("Verifying artifacts"):
        for rid, (name, _) in TARGETS.items():
            verify_artifact(assets[name], rid, version)
    smoke_test(assets["rwh-linux-x64"], version)
    with step("Generating checksums"):
        lines = [f"{hashlib.sha256(assets[name].read_bytes()).hexdigest()}  {name}" for name, _ in TARGETS.values()]
        (out / "checksums.txt").write_text("\n".join(lines) + "\n", encoding="utf-8")
    shutil.rmtree(BUILD, ignore_errors=True)
    return assets


def publish(args, version: str, tag: str, repo: str, state: dict, assets: dict[str, Path]) -> str:
    files = [*assets.values(), assets["rwh-linux-x64"].parent / "checksums.txt"]
    with step("Creating tag"):
        local = run("git", "rev-parse", "-q", "--verify", f"refs/tags/{tag}", check=False)
        if local.returncode == 0:
            if run("git", "rev-parse", f"{tag}^{{commit}}").stdout.strip() != state["head"]:
                raise ReleaseError(f"local tag {tag} points at another commit; tags are never moved")
        else:
            run("git", "tag", "-a", tag, "-m", f"RimWorldHarness {tag}", state["head"])
        if state["remote_tag"] is None:
            run("git", "push", "--quiet", "origin", f"refs/tags/{tag}")
    try:
        with step("Preparing notes"):
            notes, generated = release_notes(version)
        with step("Creating release"):
            if gh("release", "view", tag, repo=repo, check=False).returncode != 0:
                options = ["--generate-notes"] if generated else ["--notes-file", notes]
                if "-" in version:
                    options.append("--prerelease")
                gh("release", "create", tag, "--draft", "--verify-tag", "--title", tag, *options, repo=repo)
            elif gh_json("release", "view", tag, "--json", "isPrerelease", repo=repo)["isPrerelease"] != ("-" in version):
                raise ReleaseError(f"the existing draft {tag} has another prerelease flag; delete it and rerun")
        with step("Uploading assets"):
            gh("release", "upload", tag, *files, "--clobber", repo=repo)
        with step("Verifying upload"):
            uploaded = {a["name"]: a["size"] for a in gh_json("release", "view", tag, "--json", "assets", repo=repo)["assets"]}
            for f in files:
                if uploaded.get(f.name) != f.stat().st_size:
                    raise ReleaseError(f"asset {f.name}: remote size {uploaded.get(f.name)} != local {f.stat().st_size}")
        with step("Publishing release"):
            gh("release", "edit", tag, "--draft=false", repo=repo)
    except ReleaseError:
        fail("the release was not completed", rollback_hint(tag, repo))
        raise
    if generated:
        log(f"{'':<26} notes were generated by GitHub; edit them at the release page if needed")
    return gh_json("release", "view", tag, "--json", "url", repo=repo)["url"]


def main(argv: list[str]) -> int:
    global VERBOSE
    parser = argparse.ArgumentParser(prog="release.py", description=__doc__.split("\n\n")[0], epilog=__doc__.split("\n\n", 1)[1],
                                     formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("version", help="release version, SemVer with an optional leading v")
    parser.add_argument("--dry-run", action="store_true", help="build and verify locally; no Git tags, no GitHub")
    parser.add_argument("--repo", metavar="OWNER/NAME", help="target repository (default: $RWH_RELEASE_REPO, else the origin remote)")
    parser.add_argument("--resume", action="store_true", help="continue a draft release whose tag already points at HEAD")
    parser.add_argument("--skip-tests", action="store_true", help="publish without running offline E2E group A")
    parser.add_argument("-v", "--verbose", action="store_true", help="print every command")
    args = parser.parse_args(argv)
    VERBOSE = args.verbose

    version = args.version[1:] if args.version.startswith("v") else args.version
    if not SEMVER.match(version):
        fail(f"{args.version!r} is not a Semantic Version (examples: v0.1.0, 0.2.0-beta.1)", "build metadata (+...) is not accepted")
        return 2
    tag = f"v{version}"
    if shutil.which("dotnet") is None:
        fail("dotnet SDK not found on PATH")
        return 1
    try:
        repo = args.repo or detect_repo()
        log(f"RimWorldHarness {tag}{' (prerelease)' if '-' in version else ''}{'  -- dry run' if args.dry_run else ''}")
        log(f"{repo}  {ROOT}\n")
        assets = build(version)
        if args.dry_run:
            log(f"\nDry run complete: {assets['rwh-linux-x64'].parent.relative_to(ROOT)}/ (nothing was tagged or published)")
            return 0
        state = preflight(args, tag, repo)
        if args.skip_tests:
            skipped("Offline E2E (A)", "--skip-tests")
        elif not sys.platform.startswith("linux"):
            raise ReleaseError("offline E2E runs on Linux; publish from Linux or pass --skip-tests")
        else:
            run_tests(assets["rwh-linux-x64"])
        url = publish(args, version, tag, repo, state, assets)
        log(f"\nReleased {tag}\n{url}")
        return 0
    except ReleaseError as e:
        fail(str(e))
        return 1
    except KeyboardInterrupt:
        fail("interrupted")
        return 1


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
