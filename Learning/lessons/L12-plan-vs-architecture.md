---
id: L12
title: The plan assumes an access path the architecture does not allow
status: open
applies: before-go
---
**Stops the run:** the plan's checks use a command the system was not set up for (a command-line token to the project's own API), found only when the run reaches it.

**Seen:** Newsfeed run 1, ending in a redesign of sign-in.

**Check before Go:** dry-run one command of each kind the plan's checks use, against the real environment.
