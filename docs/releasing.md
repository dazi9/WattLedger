# Publishing WattLedger

Pushing a **new** stable tag such as `v0.2.1` validates the release, runs both test
suites, packages the supported downloads and creates a **draft** GitHub release.
Review the draft and publish it manually from the Releases page. The rolling
`nightly` prerelease keeps its separate workflow.

## Prepare the release

1. Set `Version` in `Directory.Build.props` to the intended three-part version. Add a
   matching section such as `## [0.2.1] - YYYY-MM-DD` to `CHANGELOG.md`. The workflow
   uses that section and falls back to `## [Unreleased]` only when the version heading
   is absent.
2. Run `python3 -B tools/test_release_notes.py` and preview the text with
   `python3 tools/release_notes.py --preview`. Invalid tags, mismatched versions,
   duplicate headings and empty notes stop publication.
3. Merge the reviewed changes. To rehearse packaging, run **Actions → package → Run
   workflow** on the intended branch. Download `release-bundle` and inspect the four
   self-contained x64 ZIPs, the Windows installer, the Debian package and
   `checksums.txt`. A manual package run cannot publish a release.
4. When ready, create a lightweight or annotated tag on the reviewed commit and push
   that one tag. For example, with the reviewed commit checked out:

   ```sh
   git tag -a v0.2.1 -m "WattLedger 0.2.1"
   git push origin refs/tags/v0.2.1
   ```

5. The tag run creates a draft release containing the validated bundle. Review its
   notes and files, then publish it manually. Restrict who can create version tags in
   the repository settings and only tag reviewed commits from `main`.

## Checks and retries

The release workflow runs the Windows and Linux solution tests, publishes both CLI
and desktop builds without debug symbols, exercises Linux startup under Xvfb, checks
Debian metadata, restores executable permissions for Linux ZIPs, builds the Windows
installer and hashes the final downloads. Pull requests changing the release
workflows, release scripts, packaging or version metadata preview the proposed notes
and rehearse packaging with read-only permissions.

Only the draft-release job has `contents: write`. It does not check out or execute
packaged code; it verifies the transferred files, resolves the tag again and creates
a draft with the repository's built-in token. Publishing remains a manual action.

Re-run failed jobs from the original tag run. If the seven-day bundle or changelog
artifacts expired, re-run all jobs. An existing published release is left untouched.
If a draft or prerelease already claims the tag, inspect it before retrying. A moved
or deleted tag cannot create a draft from the original run. Publish corrections under
a new version.

## Windows installer from an existing ZIP

The package workflow builds the per-user installer from the same desktop files as the
Windows ZIP. The installer does not include the CLI. Its hash is included in the
published checksums. To reproduce this step locally, use NSIS 3.09 or 3.10 with the
AMD64 Unicode target. On Linux, run these commands from the repository root with the
release ZIP and its original checksum list in a fresh `artifacts/input` directory.
Match the version to the ZIP (`0.2.1` in this example).

```sh
(cd artifacts/input && grep '  wattledger-desktop-win-x64.zip$' checksums.txt | sha256sum -c -)
unzip artifacts/input/wattledger-desktop-win-x64.zip -d artifacts/desktop
makensis -INPUTCHARSET UTF8 -DVERSION=0.2.1 \
  -DPAYLOAD="$PWD/artifacts/desktop" \
  -DOUTPUT="$PWD/artifacts/wattledger-setup-win-x64.exe" packaging/windows/setup.nsi
(cd artifacts && sha256sum wattledger-setup-win-x64.exe)
```

Check that the installer opens in English and Simplified Chinese, adds one Start menu
shortcut and launches the app. Compare the installed executable with the ZIP. Test
reinstall and uninstall from a disposable Windows user profile with sample history.
The installer and uninstaller accept `/S` for unattended tests. A silent installation
skips launching the app. Use the workflow output for publication.
