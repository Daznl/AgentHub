---
id: L10
title: Too many steps and pull requests per unit of work
status: open
applies: planning
---
**Slows the run:** 11 to 12 steps and one pull request (with its CI wait) per small slice.

**Seen:** Emerging Risk stage U, ~10 min of steps around each build plus a CI wait; stages 1 to 3 used one branch and one pull request per stage and went much faster.

**Prevention:** one branch and pull request per stage; slices are commits inside it.
