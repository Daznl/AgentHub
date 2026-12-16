---
id: L05
title: The owner talks to the worker while the run is paused
status: fixed
applies: running
---
**Stopped the run:** the owner typed into the worker during a pause; it built and merged a whole stage the run did not know about. The orchestrator then told it to change nothing and could not skip ahead.

**Seen:** Newsfeed P2.

**Fixed (2026-12-11):** the orchestrator is told what the worker did during the pause (`WorkDuringPause`), and can skip ahead on the owner's word (`skip_to`).
