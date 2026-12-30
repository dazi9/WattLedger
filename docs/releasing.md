# Publishing WattLedger

Pushing a **new** stable tag such as `v0.3.0` publishes a public release automatically once the checks pass. Use a reviewed commit and restrict who can create version tags in the repository settings. The separate rolling `nightly` prerelease keeps its existing schedule.

## Prepare the release

1. Set `Version` in `Directory.Build.props` to the intended three-part version. Add a matching section such as `## [0.3.0] - YYYY-MM-DD` to `CHANGELOG.md`. The workflow uses the section body and falls back to `## [Unreleased]` only when the version heading is absent.
2. Run `python3 -B tools/test_release_notes.py` and preview the text with `python3 tools/release_notes.py v0.3.0`, substituting the intended tag. Invalid tags, mismatched versions, duplicate headings and empty notes stop publication.
3. Merge the reviewed changes. To rehearse packaging, run **Actions → package → Run workflow** on the intended commit's branch. Download `release-bundle` and inspect the four self-contained x64 ZIPs, the Debian package and `checksums.txt`. A manual package run cannot publish a release.
4. When ready to publish, create a lightweight or annotated tag on the reviewed commit and push that one tag. For example, with the reviewed commit checked out:

   ```sh
   git tag -a v0.3.0 -m "WattLedger 0.3.0"
   git push origin refs/tags/v0.3.0
   ```

## Checks and retries

The release workflow runs the Windows and Linux solution tests, publishes both CLI and desktop builds, exercises Linux startup under Xvfb, checks Debian metadata, restores executable permissions for Linux ZIPs, and hashes the final downloads. Pull requests changing the release workflows or release scripts rehearse validation and packaging with read-only permissions.

Only the publishing job has `contents: write`. It checks the transferred files and resolves the tag again before creating the release. It uses the repository's built-in token. The GitHub CLI uploads all files before making the release public.

Re-run failed jobs from the original tag run. If the seven-day bundle or changelog artifacts expired, re-run all jobs. An existing stable release is left untouched. If a draft or prerelease already claims the tag, inspect it before retrying. A moved or deleted tag cannot be published by the original run. Publish corrections under a new version.
