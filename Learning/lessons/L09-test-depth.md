---
id: L09
title: Verification is repeated on every slice
status: open
applies: planning
---
**Slows the run:** every slice runs full suites, lint, picture comparisons and cleanup, nine times over.

**Seen:** Emerging Risk stage U. The owner switched to "build only, test later" on 2026-12-12: three stages built, merged and deployed in 1 h 40 min with about a seventh of the tokens, but untested.

**Check before Go:** the template states its test level.

**Prevention:** targeted tests while building, the full suite and CI before each merge, pictures and hand checks once per stage, and a test pass planned, not dropped.
