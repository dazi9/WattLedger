#!/usr/bin/env python3
"""Reproduce the vendored backend from the pinned upstream Git object and patch.

Normal dotnet builds use checked-in source and do not need Python or Git/network.
Maintainers: python verify-source.py --patch PATH [--source EXISTING_CLONE]
Offline check: python verify-source.py --manifest-only [--patch PATH]
Without --source (or --manifest-only), a temporary shallow clone is downloaded and discarded.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import subprocess
import tempfile
import xml.etree.ElementTree as ET


DEFAULT_PATCH_RELPATH = Path("docs") / "patches" / "avalonia-12.1.4-wayland-pinch.patch"


def git(source, *args):
    return subprocess.run(["git", "-C", str(source), *args], check=True, capture_output=True).stdout


def digest(data):
    return hashlib.sha256(data).hexdigest()


def resolve_patch_path(bundle, patch_arg):
    if patch_arg is not None:
        patch = patch_arg.resolve()
        if not patch.is_file():
            raise SystemExit(f"Patch file not found: {patch}")
        return patch

    default_patch = (bundle.parent.parent / DEFAULT_PATCH_RELPATH).resolve()
    if not default_patch.is_file():
        raise SystemExit(f"Default patch file not found at {default_patch}; pass --patch PATH")
    return default_patch


def verify_manifest(bundle, manifest, patch):
    if digest(patch.read_bytes()) != manifest["patchSha256"]:
        raise SystemExit("Patch SHA256 differs from source-manifest.json")

    upstream = bundle / "upstream"
    if upstream.is_symlink() or not upstream.is_dir():
        raise SystemExit(f"Vendored upstream directory not found: {upstream}")

    expected_files = manifest.get("files")
    if not isinstance(expected_files, dict) or not expected_files:
        raise SystemExit("source-manifest.json does not list any vendored files")

    for name, expected in expected_files.items():
        if not isinstance(name, str) or not isinstance(expected, str):
            raise SystemExit("source-manifest.json has an invalid file entry")
        relative = PurePosixPath(name)
        if (not name or "\\" in name or relative.is_absolute()
                or str(relative) != name
                or any(part in ("", ".", "..") for part in relative.parts)):
            raise SystemExit(f"Invalid vendored source path in manifest: {name!r}")
        target = upstream.joinpath(*relative.parts)
        if target.is_symlink() or not target.is_file():
            raise SystemExit(f"Missing vendored source file listed in manifest: {name}")
        if digest(target.read_bytes()) != expected:
            raise SystemExit(f"Vendored source differs from manifest: {name}")

    actual_files = set()
    for root, dirs, files in os.walk(upstream, followlinks=False):
        root_path = Path(root)
        for directory in dirs:
            if (root_path / directory).is_symlink():
                raise SystemExit(f"Symlinked directory under upstream/: {directory}")
        for filename in files:
            path = root_path / filename
            if path.is_symlink():
                raise SystemExit(f"Symlink under upstream/: {path.relative_to(upstream).as_posix()}")
            actual_files.add(path.relative_to(upstream).as_posix())

    expected_set = set(expected_files)
    unexpected = sorted(actual_files - expected_set)
    if unexpected:
        raise SystemExit("Unexpected extra files under upstream/: " + ", ".join(unexpected))
    missing = sorted(expected_set - actual_files)
    if missing:
        raise SystemExit("Missing vendored files under upstream/: " + ", ".join(missing))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--patch", type=Path, help="Path to the Avalonia Wayland patch file")
    parser.add_argument("--source", type=Path, help="Existing official Avalonia clone containing the pinned revision")
    parser.add_argument(
        "--manifest-only",
        action="store_true",
        help="Verify vendored upstream/ files and patch SHA-256 against source-manifest.json without Git/network",
    )
    args = parser.parse_args()
    bundle = Path(__file__).resolve().parent
    manifest = json.loads((bundle / "source-manifest.json").read_text(encoding="utf-8"))
    if not args.manifest_only and args.patch is None:
        parser.error("--patch is required unless --manifest-only is specified")
    patch = resolve_patch_path(bundle, args.patch)
    verify_manifest(bundle, manifest, patch)
    if args.manifest_only:
        print(f"Verified {len(manifest['files'])} vendored source files and patch against source-manifest.json.")
        return

    with tempfile.TemporaryDirectory(prefix="wattledger-wayland-verify-") as scratch:
        scratch = Path(scratch)
        source = args.source.resolve() if args.source else scratch / "checkout"
        if not args.source:
            subprocess.run(["git", "init", "--quiet", str(source)], check=True)
            subprocess.run(["git", "-C", str(source), "fetch", "--depth", "1",
                            manifest["repository"], manifest["revision"]], check=True)
        revision = manifest["revision"]
        if git(source, "rev-parse", revision + "^{commit}").decode().strip() != revision:
            raise SystemExit("Upstream Git revision verification failed")
        files = set(git(source, "ls-tree", "-r", "--name-only", revision).decode().splitlines())
        staging = scratch / "reproduced"
        staging.mkdir()
        for name in manifest["files"]:
            if name in files:
                target = staging / name
                target.parent.mkdir(parents=True, exist_ok=True)
                target.write_bytes(git(source, "show", f"{revision}:{name}"))
        subprocess.run(["git", "apply", "--check", str(patch)], cwd=staging, check=True)
        subprocess.run(["git", "apply", str(patch)], cwd=staging, check=True)
        for name, expected in manifest["files"].items():
            if digest((staging / name).read_bytes()) != expected:
                raise SystemExit(f"Reproduced source differs from manifest: {name}")
        if git(source, "show", revision + ":licence.md") != (bundle / "LICENSE-Avalonia.md").read_bytes():
            raise SystemExit("Upstream license differs")
        key_props = ET.fromstring(git(source, "show", revision + ":build/AvaloniaPublicKey.props"))
        public_key = next(node.text for node in key_props.iter() if node.tag.endswith("AvaloniaPublicKey"))
        if bytes.fromhex(public_key) != (bundle / "avalonia-public.snk").read_bytes():
            raise SystemExit("Avalonia public signing key differs")
        print(f"Verified {len(manifest['files'])} source files from {revision}, with clean patch application.")


if __name__ == "__main__":
    main()
