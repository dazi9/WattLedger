import unittest

from release_notes import release_notes


class ReleaseNotesTests(unittest.TestCase):
    def test_only_exact_section_including_nested_headings(self):
        changelog = (
            "## [Unreleased]\nfuture\n"
            "## [0.2.10]\nlater\n"
            "## [0.2.1] - 2026-11-11\n\n### Added\n\n- 本地记录\n\n"
            "## [0.2.0]\nearlier\n"
        )
        self.assertEqual(release_notes("v0.2.1", "0.2.1", changelog), "### Added\n\n- 本地记录\n")

    def test_unreleased_fallback(self):
        self.assertEqual(release_notes("v1.0.0", "1.0.0", "## [Unreleased]\nchanges"), "changes\n")

    def test_reject_invalid_tags(self):
        for tag in ("v0.1", "v1.2.3-rc.1", "v1.2.3+dev", "v01.2.3", "v1.02.3",
                    "v1.2.03", "1.2.3", "v1.2.3/other", "v1.2.3\n", "v1.a.3"):
            with self.subTest(tag=tag), self.assertRaises(ValueError):
                release_notes(tag, tag[1:], "## [Unreleased]\nchanges")

    def test_reject_mismatched_source_version(self):
        with self.assertRaises(ValueError):
            release_notes("v1.2.3", "1.2.2", "## [1.2.3]\nnotes")

    def test_reject_missing_ambiguous_or_empty_notes(self):
        for text in ("## [1.2.30]\nnotes", "## [1.2.3]\n\n## [1.2.2]\nnotes",
                     "## [1.2.3]\nfirst\n## [1.2.3]\nsecond"):
            with self.subTest(text=text), self.assertRaises(ValueError):
                release_notes("v1.2.3", "1.2.3", text)


if __name__ == "__main__":
    unittest.main()
