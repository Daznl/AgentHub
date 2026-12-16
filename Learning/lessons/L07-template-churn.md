---
id: L07
title: The run holds a stale template, or is recreated again and again
status: fixed
applies: planning
---
**Stopped the run:** the run kept its own copy of the template, so saved changes did not reach it; runs were recreated, each losing the orchestrator's context.

**Seen:** four Newsfeed run records for one template in four hours; one Emerging Risk run replaced before it started.

**Fixed (2026-12-11):** saving a template gives the run on the pane the new version. Still worth: finish the template before pressing Go.
