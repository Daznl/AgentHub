# Advanced templates

An **orchestration template** (📚 Templates, `workflows/*.md`) gives an orchestrator instructions and leaves the sequence to it. An **advanced template** is the sequence itself: stages and steps the orchestrator follows one by one, ticking each off, pausing when something needs the owner.

Status (2026-11-13): the file format, its checks and the project store are built (`AdvancedTemplate`, `AdvancedTemplateStore`), a window shows a project's templates as trees (`AdvancedTemplatesWindow`, `AdvancedTemplateTree`), and an orchestrator on a pane can follow one step by step, started, paused and sent on from that window (`TemplateRun`, `PaneOrchestrator.Run.cs`). Every run is kept on disk and can be picked up again after a detach or a restart, from **⏯ Runs** (`RunStore`, `RunRecorder`, `RunsWindow`). Templates are edited in the window through drafts, and a saved change can be given to a run that stands still (`TemplateEditing`, `TemplateRun.Rebase`). Since 2026-11-14 the crab at the top right of the window, the Template helper, builds a template from a written plan and changes the one on screen (`TemplateHelper`); tested live with Claude Code. Runs are tested with a scripted orchestrator only, not yet with a real Claude session end to end.

## Following one

1. Start a session in a pane, in the project.
2. **🧭 Orchestrate → 🗺 Follow: <template>**. Only templates without problems are offered. An orchestrator is put on the session and the template's window opens with a purple run bar: **RUN READY**. Nothing is sent yet; tell the orchestrator anything it should know in its box on the pane.
3. **▶ Go** in the run bar. The current step is outlined and marked **● NOW**; steps turn green and **✓ DONE** as the orchestrator calls them done; the window follows the run down the tree.
4. **⏸ Pause** stops the run at its step (**⏸ PAUSED HERE**); **▶ Go** carries it on.
5. **▶ from here** on a step (shown under the pointer, or with the keyboard on it) sends the run on from that step after a confirmation: steps before it that are not done become **SKIPPED**.
6. When the run needs you (an ask-owner step, or an escalation) the bar says **RUN WAITING FOR YOU** with the question, the step says **🙋 WAITING FOR YOU**, and the pane pulses as for any orchestrator message. Answer in the orchestrator's box on the pane.
7. **🗺 Run** in the orchestrator's box brings the window back. **✕ Detach** takes the orchestrator off; the run stays, paused, in **⏯ Runs**.
8. **◨ Tree** in the orchestrator's box shows the run tree beside the session, without leaving the Cockpit, and hides it again (so does **✕** in the tree's corner). It is hidden until asked for, and stays open for the pane's next run. Each stage and step is a small card on a trunk, in the run's order: done is green with a ✓, the step the run is at is outlined blue with a ●, its stage is blue, skipped steps are dimmed. A click on a step opens it: the whole title, its kind and state, its text, and **⚑ pauses for you** on an escalation point; a second click closes it. The tree follows the run down once per step and scrolls on its own. It only shows the run; Go, Pause and going on from a step stay in the window (`RunTreePanel`, `RunTreeView`; tests `RunTreeViewTests`, `RunTreePanelTests`, `tests/ui/run-tree-panel.ps1`).

The run follows the template as it was when the orchestrator was attached. 💾 Save in the window gives it the new version (see "Editing" below); when the file changed some other way, the window says so and offers **⤵ Apply to this run**.

## Paused runs: ⏯ Runs

A run is written to `C:\data\agenthub\runs\<started>-<template>\run.json` (`AGENTHUB_RUNS_DIR` replaces the folder) from the moment its orchestrator is attached, and again each time it moves: the template as the run follows it, each step's state, the step it is at, why it is paused, how the worker session was started, and the orchestrator's own Claude session. Outside any project: a run is your work in progress, not part of the repository.

**A run that no pane follows is paused**, whatever it was doing: its orchestrator was detached (**✕ Detach**), or AgentHub was closed. Closing AgentHub in the middle of a run is therefore safe: the worker session lives on in its host and finishes its turn; nothing is sent to it until the run is resumed.

**⏯ Runs** in the header lists them in three groups:

- **Followed on a pane now**: state, pane and place, with **🗺 Open tree**.
- **Paused**: place, why it stopped, done steps as a bar, with **▶ Resume…** and **🗑 Delete**. The PAUSED heading has **🗑 Delete all paused (N)…**: one question listing every paused run (all projects), then all go; any a pane picked up meanwhile stays.
- **Finished**: kept until deleted.

**▶ Resume…** offers the running sessions of the run's project that have no orchestrator; pick one and the run carries on there at once. A run is never put on a session by itself. With no such session, it says to start one in the project first. The paused runs of a pane's project are also in its **🧭 Orchestrate** menu (**▶ Resume run: …**, the five latest). Each opens to **▶ Resume on this session** or **🗑 Delete run…** (asks first, as ⏯ Runs does), and **⏯ All runs…** under them opens ⏯ Runs, saying how many more are paused there; **🗑 Delete all paused runs here (N)…** lists them and, after one question, deletes them all (runs followed on a pane and finished runs stay).

On resume the orchestrator is shown the worker's latest reply and judges whether the step it stood at is done already, so a step that finished while AgentHub was closed is not sent again. It goes on with the same orchestrator session as before, which remembers the job and your instructions, as long as Claude Code still has that session's transcript; otherwise a new one, which is shown the worker's conversation from its start. A run paused on a question or an escalation asks again. Resumed on a session started a moment ago, the run waits until that session has gone quiet.

**🗑 Delete** forgets the run after a confirmation. The project, its template and its sessions are not touched.

## Seeing them

**🧭 Orchestrate → 🗺 Advanced templates of this project…** on a running pane opens the window for the checkout the pane's folder is in (one window per project). `AgentHub.exe --advanced-templates <folder>` opens it at start.

The list on the left holds every file in `orchestration/`; a file that cannot be read, or has problems, is listed in amber and says what is wrong. The tree on the right runs from Start to Done: each stage a purple node with its steps beneath it, in the order a single worker follows. A step shows its kind on the right and **⚑ pauses for you** when it is an escalation point. A project without templates offers **➕ Add the staged build example**, which writes `orchestration/staged-build.json` (`AdvancedTemplate.StagedBuildExample`) to look at and change. The files are re-read on **↻ Refresh** and whenever the window is come back to.

## Editing

**✏ Edit** above the tree (**✏ Open the draft** when one is waiting) turns the tree into an editor of the template's draft:

- Each stage's title can be typed over; **➕ Step** adds a step at its end; **↑ ↓** move it among the stages; **✕** removes it with its steps, after a confirmation. **➕ Add a stage** sits before Done.
- Each step has **↑ ↓** (over the edge of its stage into the next), **✏** and **✕**. **✏**, or a click on the step, opens its fields: kind, title, the text (the instruction, the question, or extra detail, by kind), branch and target where the kind uses them, and the escalation point. **➕ Step below** adds one under it. Esc closes the fields.
- The draft's name and description are in the edit bar.

Every change goes to `orchestration/<id>.draft.json` a moment after it is made; the template itself is untouched. The draft's problems are listed as they come and go (a step with no text, a merge with no target); **💾 Save** is disabled while there are any. **💾 Save** puts the draft in the template's place (`AdvancedTemplateStore.AcceptDraftAsync`, which refuses a draft with problems all the same); **🗑 Discard** drops it, after a confirmation; **✓ Done** stops editing and keeps the draft for later. Closing the window writes the last change to the draft first. A new step gets an id of the form `<stage>-step-<n>` that no step of the saved template or of a run of it has had.

### Changing a template while it is run

**🗑 Delete** beside ✏ Edit removes the template file and its draft after a question (`AdvancedTemplateStore.Delete`); it refuses while an orchestrator on a pane follows the template (✕ Detach first), and saved runs keep their own copy.

A run on a pane keeps the template it was given until the owner gives it another, and 💾 Save is how (owner, 2026-12-11: "what is the point of the save button?"):

- Saving changes the file and the run of it on a pane (TemplateRun.OnSave, AdvancedTemplatesWindow.GiveSavedToRun): a run not started (ready) takes the saved version without a question; a paused or finished one is asked about once (No keeps its version); a running one keeps its version and the status line says to pause it, then **⤵ Apply to this run**. A saved run on disk with no pane keeps its copy. While the saved template differs from the run's, the run bar offers **⤵ Apply to this run**; it is disabled while the run is running.
- **Only steps the run has not reached can change.** The steps it has done or skipped and the one it is at stay as they are, in their place; new steps go after the step it is at. The editor shows those steps with 🔒 and without tools, and says when the draft could not be given to the run and why. Apply checks again (`TemplateRun.ProblemsWith`) and says what stops it.
- Applied, the run is rebuilt on the new template (`TemplateRun.Rebase`): steps keep their state by id, new ones are to do, a paused run stays paused as it was (an escalation or a question too), and a finished run that was given new steps is paused at the first of them. The saved run (`run.json`) holds the new template from then on.
- The orchestrator is told with its next message: its `[RUN]` section carries the new outline once, with the steps done, skipped and current marked. Its system prompt keeps the outline it was attached with and says `[RUN]` wins.

## The Template helper

The crab at the top right of the window opens the **Template helper** beside the tree. Tell it what you want in your own words:

- **Build from a plan.** It lists the plan files it finds (Markdown at the top of the project or in `docs/` whose name says plan, roadmap, spec, stage, milestone or design) as **📄 Build a template from …** buttons; or name any file, or paste the plan. It reads the plan itself and writes a stage per stage of it: by default a branch, a "read the context" instruction, the build (that stage only, with tests), a watch that pauses for you, a handoff and a commit, a fresh session for the next stage, and a pull request at the end. Where the plan or your request states a workflow (a pull request per stage, say), it follows that.
- **Change the template on screen.** "Add a code review step after each build", "open a pull request after every stage", "split stage 2 in two". It is given the template as you see it (the draft when one is waiting or being edited) and replies with the whole changed template.
- **Ask about templates.** What a step kind does, what an escalation point is. Nothing is written.

What it builds or changes is never saved by it. AgentHub writes it as the template's draft (`orchestration/<id>.draft.json`; a new template is only a draft until saved, listed on the left as **New, not saved yet**) and opens it in the editor: check it, change what you like, then **💾 Save** or **🗑 Discard**. A draft with problems is shown with them and cannot be saved. Before writing, AgentHub makes its ids safe (`TemplateHelper.Prepare`): an invalid id is made valid, and a step id used twice, or that a step removed earlier had, gets a new one, as a run's progress is recorded against ids; the crab says when it did. If you change the template while the helper works, its version is not written over yours: it says so, and you can ask again.

It runs Claude Code in print mode on your own login (the command in Settings → Agents) as a standard session in the project folder: every tool, your settings, permission rules, hooks and MCP servers, the project's `CLAUDE.md`, file edits accepted (`--permission-mode acceptEdits`); anything else your permission rules do not allow is refused, and it says so. So it can update the plan or any other file when you ask, and says which files it changed. It may also read, not change, the folder that holds the project (`Read(//c/Projects/<Project>/**)`), so a plan in a sibling worktree or the project files is not refused; none when that folder is a drive root. Its own instructions are `C:\data\agenthub\template-helper\CLAUDE.md`, opened by **✎ Instructions** in its header in a Context window like every other instruction file (the same editor, Save, reload, and the crab that suggests edits): written on first use with the default way to build from a plan, then yours to edit (the helper may edit it too when asked), read again on every request and added after its fixed rules (reply format, step kinds, ids). No saved session: the conversation goes with each request. It cannot write `orchestration/` itself: its edit tools are refused there (`--disallowedTools "Edit(orchestration/**)"`), so a template always comes back to the draft. **💾 Save** also checks the template file and its draft on disk: if something else changed either since editing started, it asks before putting the draft over that change. `AGENTHUB_TEMPLATE_HELPER_COMMAND` replaces the command, for UI tests with a scripted helper.

**Lessons from past runs.** The helper is also given the open lessons of `Learning/lessons/` marked `planning` or `before-go` (see "Learning from runs" below), and told to start every new template with a **Check before Go** stage: a step running each relevant lesson's check against the project, a decision sweep (every open decision, with a recommendation), and an ask-owner step that puts the list to you in one sitting. It names the lessons the plan still risks.

**A template a run follows** can be changed too, as a draft: the helper is told which steps the run has reached and to keep them as they are. Saved, the change reaches the run as any save does (taken by a run not started, asked about for one that has started), never for reached steps (see "Changing a template while it is run" above).

## Where they live

`orchestration/<id>.json` in the project's own repository, committed with it, so the template travels with the project. Not under `.agenthub/`, which holds the owner's own notes and is often git-ignored.

A change, made by hand or by the helper, is first written beside the template as `orchestration/<id>.draft.json`. The view shows the draft; saving puts it in the template's place in one step. A draft that is not sound cannot be saved over the template. Drafts are kept out of commits by `orchestration/.gitignore`, which AgentHub writes with the first draft.

The file holds the plan only. How far a run has got is recorded elsewhere against the step ids, so steps can be added, removed and moved while a run is paused without losing its progress. Never reuse a step id.

## Format

```json
{
  "version": 1,
  "name": "Staged build",
  "description": "Builds the plan one stage at a time, a fresh session per stage.",
  "stages": [
    {
      "id": "stage-1",
      "title": "Stage 1: data model",
      "steps": [
        { "id": "s1-branch", "kind": "create-branch", "branch": "feature/data-model" },
        { "id": "s1-read", "kind": "instruct", "text": "Read docs/PLAN.md and .agenthub/handoff.md." },
        { "id": "s1-build", "kind": "instruct", "title": "Build stage 1", "text": "Build stage 1 of docs/PLAN.md. Don't start stage 2." },
        { "id": "s1-watch", "kind": "wait-for-worker", "escalate": true },
        { "id": "s1-handoff", "kind": "handoff" },
        { "id": "s1-commit", "kind": "commit" },
        { "id": "s1-close", "kind": "close-session" }
      ]
    },
    {
      "id": "stage-2",
      "title": "Stage 2: screens",
      "steps": [
        { "id": "s2-new", "kind": "new-session" },
        { "id": "s2-build", "kind": "instruct", "text": "Read .agenthub/handoff.md, then build stage 2 of docs/PLAN.md." },
        { "id": "s2-watch", "kind": "wait-for-worker", "escalate": true },
        { "id": "s2-check", "kind": "ask-owner", "text": "Stage 2 is built. Open the pull request?" },
        { "id": "s2-pr", "kind": "open-pull-request", "target": "main" }
      ]
    }
  ]
}
```

Template: `name` (needed), `description`, `model` (the orchestrator's; the setting's when left out), `stages`.

Stage: `id` (needed), `title`, `steps`, `after`.

Step: `id` and `kind` (needed), `title` (the label on the tree; made up from the kind when left out), `text`, `branch`, `target`, `escalate`.

Ids are lower-case letters, digits and dashes. Stage ids are unique among stages; step ids are unique in the whole template. Comments and trailing commas are read; unknown properties are ignored; AgentHub writes the file back without them.

### Step kinds

The worker carries out every step, the git ones included. The orchestrator judges from the worker's reply whether the step is done.

| `kind` | What happens | Needs |
| --- | --- | --- |
| `instruct` | `text` goes to the worker as its next instruction | `text` |
| `wait-for-worker` | the orchestrator watches until the worker's work is finished | |
| `ask-owner` | the run stops and `text` is put to the owner | `text` |
| `new-session` | a fresh worker session starts in the pane | |
| `close-session` | the worker session ends | |
| `handoff` | the worker writes its handoff notes and updates the project's documents | |
| `create-branch` | the worker creates `branch` and switches to it | `branch` |
| `commit` | the worker commits to the current branch | |
| `merge-branch` | the worker merges `branch` into `target` | `branch`, `target` |
| `move-work-to-branch` | the worker moves its uncommitted work onto `branch` | `branch` |
| `open-pull-request` | the worker opens a pull request into `target` (the trunk when left out) | |

`escalate: true` marks an escalation point: anything there the orchestrator cannot answer from the owner's instructions pauses the run and messages the owner.

### Order and parallel stages

`after` lists the stages that must be finished before a stage starts.

- Left out: the stage before it in the file (nothing for the first). A file without any `after` runs top to bottom.
- `[]`: nothing, so the stage can start at once.
- `["api", "ui"]`: once both are finished.

Two stages that do not depend on each other may run side by side on separate workers (`HasParallelStages`). A single worker follows `ExecutionOrder()`: every `after` respected, the stage earlier in the file first among those free to start. Stages cannot loop; a file whose stages wait for each other is refused.

## How a run works

Built 2026-11-13 (`TemplateRun`, `PaneOrchestrator.Run.cs`; tests `TemplateRunTests`, `tests/ui/advanced-template-run.ps1`).

A run is a pane orchestrator (🧭) given an advanced template. It is attached to a running session, like any orchestrator, and waits for **Go**; until then it is an orchestrator like any other, so the owner can tell it the job first.

**AgentHub keeps the place, never the orchestrator.** Every message to the orchestrator has a `[RUN]` section: the current step, what it means, and the step after it. Its reply has a fourth field, `step_outcome`:

| `step_outcome` | Meaning | What AgentHub does |
| --- | --- | --- |
| `done` | the step is complete, judged from the worker's reply | ticks it off, moves to the next step and asks again; a `to_worker` sent with it is dropped |
| `continuing` | under way | types `to_worker` into the worker, if any, and waits for its turn to end |
| `escalate` | the owner must settle something | pauses the run and shows `to_owner`; nothing goes to the worker |
| `null` | no step is concerned | nothing |

Step by step:

- **Steps for the worker** (`instruct`, the git kinds, `handoff`): the orchestrator words the instruction; when the worker's turn ends it judges the reply. If it words nothing, AgentHub sends the step's own instruction (`TemplateRun.WorkerInstruction`).
- **The worker reports to the orchestrator, never to the owner.** The orchestrator never names the owner to the worker or tells it to ask or tell them: a step's "ask Daniel" or "stop and ask" goes to the worker as "tell me" or "stop and say so", and the orchestrator decides what reaches the owner. The Template helper writes step texts the same way and puts anything for the owner in an `ask-owner` step. (Before 2026-12-03 the orchestrator passed a template's "Ask Daniel in the PR body" straight to the worker.)
- **`wait-for-worker`**: nothing is sent. The orchestrator judges the worker's latest reply at once; when the worker is still busy, at its turn end.
- **`ask-owner`**: AgentHub puts the question in the orchestrator box and pauses. The owner's answer goes to the orchestrator, and `done` carries the run on.
- **`new-session`**, **`close-session`**: AgentHub starts a fresh session in the pane, the way the last one was started, or ends the session. The orchestrator stays on the pane while the run is unfinished, session or no session. A new session counts as started once it runs, which for a session in its own host can take several seconds: AgentHub waits up to 90 s (`SessionStartTimeout`), then 4 s more for its prompt, and goes on by itself. Only a session that never comes up pauses the run, at the new-session step, so Go tries again. (Before 2026-11-18 it waited a fixed 4 s; a slower host start paused the run at the next step with "No worker session is running" for no reason.)

Pausing and going on:

- **Pause** stops the run at its current step. The worker's own turn runs on, but it is sent nothing more and its turn ends are not acted on; the orchestrator still answers the owner.
- **Go** carries a paused run on: the orchestrator is shown the worker's latest reply and decides whether the step is done already. Go with a step named goes on from that step, whatever the run was doing: steps before it that were not done count as skipped, it and everything after it are to do.
- An **escalation** is answered in the orchestrator box; the run carries on by itself once the orchestrator has what it needs (`continuing` or `done`), or on Go.
- The run also pauses, saying why, when there is no worker session for a step that needs one, when the session ends by itself, and when the orchestrator fails or reaches a usage limit.

The orchestrator's fixed rules still hold in a run. A step of the template is the owner asking for exactly that action (a `merge-branch` step needs no further approval), but never a force push, a rewrite of pushed history or anything destructive: such a step is escalated.

## Learning from runs

Every run adds to `Learning/` in the AgentHub repository (format: `Learning/README.md`). When a run pauses, `RunRecorder` writes a stop to `Learning/stops/<run>/` (step, cause, what you were told, when), and adds the resume time when it goes on; when a run finishes or is taken off its pane, a summary goes to `Learning/runs/`. The text is redacted first (`LearningText.Redact`: ids, links, addresses, hostnames, user paths, admin accounts, sign-in codes, keys), as the repository is public. The folder is the clone the installed app was built from (`AgentHubRepository`; `C:\data\agenthub\learning` without one; `AGENTHUB_LEARNING_DIR` replaces it). The files stay untracked until `scripts\Share-Learning.cmd` takes them to `main` through a pull request, from a separate worktree; open stops wait for the next share.

Lessons are written from the stops (`Learning/lessons/`, one each). Open lessons marked `running` go into the orchestrator's prompt; those marked `planning` or `before-go` into the Template helper's. A lesson whose prevention AgentHub has built in is marked `fixed` and goes to neither. Origin: [ORCHESTRATION_RETROSPECTIVE_2026-12.md](ORCHESTRATION_RETROSPECTIVE_2026-12.md).

## Build order

1. [x] File format, checks, project store (`AdvancedTemplate.cs`, `AdvancedTemplateTests.cs`)
2. [x] Window: the tree, read-only, opened from 🧭 Orchestrate (`AdvancedTemplatesWindow`, `AdvancedTemplateTree`, `tests/ui/advanced-templates.ps1`)
3. [x] Run engine on `PaneOrchestrator`: step by step, live ticks, pause on escalation, Go / Pause / go on from a step. Remaining: a live run with a real Claude session
4. [x] Runs kept on disk, the ⏯ Runs panel, resume after a detach or an AgentHub restart (`RunStore`, `RunRecorder`, `RunsWindow`, `RunStoreTests`, `tests/ui/saved-runs.ps1`). Remaining: resume into a session AgentHub starts itself
5. [x] Editing by hand through drafts, also while a run is paused (`TemplateEditing`, `AdvancedTemplatesWindow.Editing.cs`, `TemplateRun.Rebase`, `PaneOrchestrator.ApplyTemplate`, `TemplateEditingTests`, `tests/ui/template-editing.ps1`)
6. [x] The helper crab: builds a template from a plan, changes one from a request (`TemplateHelper`, `AdvancedTemplatesWindow.Helper.cs`, `TemplateHelperTests`, `tests/ui/template-helper.ps1`, which with `-Live` runs the real helper)
7. [ ] Parallel stages across panes
8. [x] Learning from runs: stops and summaries recorded, shared to `main`, lessons in the helper's and orchestrator's prompts (`Services/Learning`, `scripts/Share-Learning.ps1`, `LearningTests`). Remaining: a review step that turns new stops into lessons
