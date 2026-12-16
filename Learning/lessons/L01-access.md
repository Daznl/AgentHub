---
id: L01
title: A sign-in, token or role the run needs is missing or expires
status: open
applies: before-go
---
**Stops the run:** the worker needs a cloud sign-in, a token for an API or an elevated role, and it is missing, refused or expires part-way. The worker cannot sign in for the owner, so the run waits.

**Seen:** Emerging Risk U2, the cloud command-line sign-in expired (72 min wait). Newsfeed run 1, a token for the project's own API was refused, then the elevated role was not active at sign-in, then a cached token outlived the activation: an hour, the run never started.

**Check before Go:** for every access the plan uses, run the command once and confirm it works without a prompt; for elevated roles, check the role is in the token and how long the activation has left; for the hosting command-line tools, check the sign-in is fresh enough to outlast the run.

**Prevention:** a check stage at the start of every template. From a Claude session, sign in with a device code, not the browser window (the window never returns).
