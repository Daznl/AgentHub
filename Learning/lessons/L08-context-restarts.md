---
id: L08
title: Worker sessions restart too often and each re-reads too much
status: open
applies: planning
---
**Slows the run:** a fresh worker session holds ~60k tokens before its first action and ~90k after reading the handoff and the whole plan; with the handoff at 30 % of 1M, there is ~210k of room, about 30 min of work. Every turn re-reads the whole context, so a long session costs more per turn.

**Seen:** Emerging Risk stage U, 19 worker sessions, ~3.4M output tokens and ~670M re-read tokens for nine slices.

**Check before Go:** what a fresh worker loads (instruction files, tool lists) and how long the plan is.

**Prevention:** a short brief per stage instead of the whole plan; keep instruction files lean; choose the handoff threshold per run.
