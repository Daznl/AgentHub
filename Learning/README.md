# Learning: what stops orchestrated runs

A shared record of every time an orchestrated run stopped or slowed, and the lessons drawn from it, so later
runs can foresee the same thing. Started 2026-12-16 from the Newsfeed and Emerging Risk runs
([retrospective](../docs/ORCHESTRATION_RETROSPECTIVE_2026-12.md)).

**This repository is public.** Nothing here may hold a secret or an internal detail: no tenant or object ids,
account names, email addresses, hostnames, sign-in codes, user paths or file contents. AgentHub removes these
from the text it writes (`LearningText.Redact`); write by hand the same way.

## Folders

One file per record, so two computers never write the same file and git merges their additions cleanly.

| Folder | One file per | Written by |
|---|---|---|
| `lessons/` | lesson (`L01-<slug>.md`) | the owner, or a Claude session reviewing stops |
| `runs/` | run (`<run id>.md`) | AgentHub, when a run finishes or is taken off its pane |
| `stops/<run id>/` | stop (`<yyyyMMdd-HHmmss>-<step>.md`) | AgentHub, when a run pauses; the resume time added when it goes on |

## File format

Each file starts with a header of `key: value` lines between `---` lines, then free text.

**Lesson**

```
---
id: L01
title: A sign-in, token or role the run needs is missing or expires
status: open            # open | fixed (built into AgentHub)
applies: before-go      # any of planning, before-go, running (comma-separated)
---
What stops the run, where it was seen, the check before Go, the prevention.
```

`applies` decides where AgentHub uses it: `planning` and `before-go` lessons go to the Template helper (it adds
a check stage to new templates); `running` lessons go to the orchestrator's prompt. `fixed` lessons are kept
for the record and given to neither.

**Stop**

```
---
run: 20261211-160800-emerging-risk-hands-off-u-to-3
project: emerging-risk
step: u2-build
cause: escalation       # escalation | question | problem | owner | before-start
stopped: 2026-12-11T17:38:00+08:00
resumed: 2026-12-11T18:50+08:00   # empty while still stopped
waited-minutes: 72
lessons: L01            # empty until reviewed
---
What the owner was told (redacted).
```

**Run**

```
---
run: <run id>
project: <folder name>
template: <template name>
started: …
ended: …
state: finished | paused | ready
steps: 266
done: 101
stops: 4
waited-minutes: 863
---
One paragraph: what it produced, what held it up.
```

## Adding records from this computer

AgentHub writes new files here as untracked files (the deploy script ignores them). To put them on `main`:
`scripts\Share-Learning.cmd`. It copies the new files to a fresh branch in a separate worktree, opens a pull
request and merges it, and leaves this checkout as it is.

## Reviewing

Stops with an empty `lessons:` are new. Read them, then either add the lesson id they match or write a new
lesson. When AgentHub builds in a prevention, set that lesson's `status: fixed`.
