---
id: L13
title: The worker leaves scratch files in hidden system folders
status: open
applies: running
---
**Went wrong:** a worker wrote its scratch scripts to the session's temporary folder under the user's hidden application-data folder, which the owner's standing rules forbid (the owner cannot open it).

**Seen:** Emerging Risk U3; the orchestrator noticed only afterwards, in its report.

**Prevention:** the orchestrator's first instruction to every worker session names the project's visible scratch folder (for example `C:\data\<project>\scratch`), and it checks the worker's reports for hidden-folder paths.
