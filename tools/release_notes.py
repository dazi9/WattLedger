"""Validate an exact stable version and print the corresponding release notes."""

import re
import sys
import xml.etree.ElementTree as ET
from pathlib import Path


def release_notes(tag: str, version: str, changelog: str) -> str:
    if not re.fullmatch(r"v(?:0|[1-9][0-9]*)(?:\.(?:0|[1-9][0-9]*)){2}", tag):
        raise ValueError("Expected a stable tag in the form vMAJOR.MINOR.PATCH")
    if tag != f"v{version}":
        raise ValueError(f"{tag} disagrees with Directory.Build.props ({version})")

    sections = re.split(r"(?m)^## ", changelog)
    for key in (version, "Unreleased"):
        entries = [s for s in sections[1:] if re.match(rf"\[{re.escape(key)}\](?:\s|$)", s)]
        if len(entries) > 1:
            raise ValueError(f"Duplicate changelog heading for [{key}]")
        if entries:
            body = entries[0].partition("\n")[2].strip()
            if body:
                return body + "\n"
            break
    raise ValueError(f"Missing or empty changelog for {tag}")


if __name__ == "__main__":
    root = Path(__file__).resolve().parents[1]
    project = ET.parse(root / "Directory.Build.props")
    version = project.findtext("./PropertyGroup/Version", "").strip()
    changelog = (root / "CHANGELOG.md").read_text(encoding="utf-8-sig")
    try:
        tag = f"v{version}" if sys.argv[1:] == ["--preview"] else sys.argv[1]
        sys.stdout.write(release_notes(tag, version, changelog))
    except (IndexError, ValueError) as error:
        raise SystemExit(str(error))
