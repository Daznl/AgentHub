---
id: L06
title: A "fresh" worker session resumes the old conversation
status: fixed
applies: running
---
**Stopped the run:** the pane had been opened with a resume flag, so every new session reopened the same full conversation.

**Seen:** Emerging Risk U2.

**Fixed (2026-12-11):** resume flags are removed from the command of every fresh session (`OrchestratorMessages.WithoutResume`).
