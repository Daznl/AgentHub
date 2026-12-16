# Handoff: advanced templates

Written 2026-11-14 at the end of the session that built stage 6 (the Template helper), for the next session, on this computer or another (a fresh clone). Stages 1 to 6 are on `main` (stage 6 from `feature/template-helper`); no work is left on a branch.

Read first: `AGENTS.md`, then `docs/ADVANCED_TEMPLATES.md` (what the feature is, how it is used, the file format, how a run works, editing, the build order). This file only adds what that one does not say: where things stand, what was decided, what to do next and what to watch for.

## Side piece, 2026-12-16: Learning, a shared record of what stops runs

Owner asked what went right and wrong in the Newsfeed and Emerging Risk runs, and for a record in this repo every computer can add to. Owner named it `Learning`; said AgentHub does no demos (scope, plan, build). Built, PRs #92 to #100, deployed:
1. `docs/ORCHESTRATION_RETROSPECTIVE_2026-12.md`: the analysis; `Learning/` seeded with 13 lessons, 7 past runs, 9 stops (format `Learning/README.md`).
2. `AgentHubRepository.Find`: the build stamps its clone folder (`AssemblyMetadata SourceRepository`), so the installed app finds `workflows/local` and `Learning/` (it never found this clone, on the OneDrive desktop as `AgentHub-main`).
3. `RunRecorder` + `LearningStore`: a stop per pause (closed on resume, found again after a restart), a run summary when finished or taken off; text through `LearningText.Redact`.
4. `scripts\Share-Learning.cmd` (`-WhatIf`): untracked records to `main` via a worktree in `C:\data\agenthub\learning-share`, PR, checks, merge; local copies then removed and main pulled. Tested live (#97, L13).
5. `LearningGuide`: open `running` lessons in the orchestrator's prompt; `planning`/`before-go` in the Template helper's, which starts new templates with a Check before Go stage.

Decided without asking: the repo is **public**, owner said "build it" without choosing where Learning lives, so records go here with redaction. Moving it to a private repo or making this one private is still open with the owner. Found and repaired: this clone was missing 13 git objects (likely OneDrive); `git fetch --refetch` fixed it. Next: a review step that turns new stops (empty `lessons:`) into lessons; mark a lesson `fixed` when AgentHub builds its prevention in. 589 tests passed, 15 skipped.

## Side piece, 2026-12-11 (late night): work done during a pause, and skips on the owner's word

Owner, Newsfeed run `20261211-211435-demo-parity-on-dev` (Terminal 1): stopped, confused. At step 14 (`p2-read`) the orchestrator escalated three gaps; the owner typed "do what you think is best" into the worker's terminal, and the worker built, merged (#40 `a71b499`, #41) and checked P2 on dev. A paused run ignores worker turns (`HandleTurnEndAsync`), so the orchestrator never saw it; answered later in the box, it told the worker to "change no code", then escalated again offering "accept and skip to P3", which it had no means to do (the run would have re-sent build, commit, pull request and merge of P2). Fixed:
1. `WorkDuringPause`: the owner's message to a paused run's orchestrator carries the worker's unread latest reply (or says it is mid-turn), with a capitalised warning that it may have done this and later steps. A turn ending during a pause adds a note to the box.
2. `skip_to` in the run schema: with `done`, on the owner's word only, the run goes on from that later step (`TemplateRun.Start(id)`, steps between skipped). Not an owner answer, unknown id or not later: nothing skipped, run pauses (Problem). The outline now shows step ids (`[kind] id: title`).
Newsfeed run state: paused on the second escalation at `p2-read`; P2 is on `main`. Recovery: tell its orchestrator "skip to p3-session", once this is deployed, or use **Go on from this step** at `p3-session` now. Not deployed yet: owner said not to restart the app tonight. 564 tests passed, 15 skipped.

## Side piece, 2026-12-11 (night): helper may run git and gh with GH_TOKEN removed

Owner: the Template helper in Newsfeed said to "add gh pr merge". Cause: Newsfeed's and Emerging Risk's `CLAUDE.md` say to remove `GH_TOKEN` first (it signs `gh` in as `Daznl`, who cannot see IGOLimited), so the helper ran `env -u GH_TOKEN gh …` / `unset GH_TOKEN && gh …`; `GitAllowed` only matched commands that start with `git`/`gh`, and print mode cannot ask, so they were refused. Also found: `GitRefused` only matched unprefixed git, so `env -u GH_TOKEN git push --force` would have got past it. Now both lists cover the plain and `env -u GH_TOKEN ` forms, plus `Bash(unset GH_TOKEN)` and `PowerShell(Remove-Item Env:GH_TOKEN)`. Live probe (`claude -p` with these lists, scratch repo `C:\data\agenthub\scratch\helper-gh-probe`): prefixed `gh --version`, `unset … && gh --version`, prefixed `git status` ran; prefixed force-push and `unset … && git reset --hard` refused. 559 tests passed, 15 skipped.

## Side piece, 2026-12-11 (night): "start a new session" during a run went to the old session

Owner, Emerging Risk run (Terminal 2, paused on an az login escalation): "start a new session and continue" did not start one, the handoff limit grew, and the instruction went to the running session. Traced from the run file, the orchestrator transcript (`15084ff1…`) and the worker transcript (`82baefee…`). Three causes, all fixed:
1. The pane was opened as `claude --resume 82baefee…`; every "fresh" session reran that, so session #2 (18:21) was the same conversation at 314k tokens. Over the 30 % limit at its first reading, the anti-loop rule moved its limit to ~65 %. Now `OrchestratorMessages.WithoutResume` (in `FreshSessionCommand`) strips `--resume [id]`, `-r`, `--resume=`, `--continue`, `-c`, `--fork-session`, Codex `resume [id|--last]` on every restart. This was the 2026-12-06 "found, not fixed" item.
2. The owner's answer resumed the paused run (`ApplyStepOutcome`) before `NewSessionRefusal` ran, which then refused for "run in progress"; the to_worker was typed into the old session and the owner still read "Starting a fresh session". Now the refusal is judged first, and an owner's request is refused only when impossible (starting now, not running, launch unknown); during a handoff already under way it carries the instruction to that handoff's fresh session.
3. Refused owner request: instruction not sent, owner sees `[AgentHub] No fresh session was started: …`, a running run pauses (Problem). The orchestrator's own refused requests still send to the current session, as before.
4. First instruction after a restart waits for the CLI to print and go quiet 2 s (`StartupQuiet`, at most `StartupLimit` 60 s) after the 4 s `StartupDelay`; session #2's first instruction (18:21) never reached it, likely typed while it loaded (not proven).

Emerging Risk state: the worker finished U2 in the old conversation, `8946050` on `feat/stage-u2-register` (not pushed); its handoff says next is push, pull request, merge, then U3. Run `20261211-160800-…` is saved paused at step 16 (`u2-build`). 559 tests passed, 15 skipped.

## Side piece, 2026-12-11 (late): helper finishes the pull request flow itself

After #84 the helper still committed (Emerging Risk `docs/run-decisions`, `f292ec0`, worktree `.wt-run-decisions`, not pushed) and said "please push the branch then open and merge". Cause not proven (owner stopped the dry-run probe); likely it chose to ask (global CLAUDE.md: merge only on the owner's go). Fix: the fixed prompt now gives the go once for every request: fresh branch, commit, push the branch, `gh pr create`, `gh pr checks --watch`, `gh pr merge`; stop only on a failed check, refused merge or project rule. `GitRefused` also refuses pushing `main`/`master`/`HEAD:main`. Live test `Live_it_pushes_its_branch_without_asking` (local bare remote; passed, 28 s). Not done: `docs/run-decisions` in Emerging Risk is still unpushed; the owner was asked whether to push and merge it. Helper time limit is 10 min (`TemplateHelper.Timeout`); a slow CI could hit it.
## Side piece, 2026-12-11 (late): Template helper may use git and gh

Owner: git commands were refused for the helper. Cause: it runs in print mode, which cannot ask, and the owner's settings allow no git, so every Bash/PowerShell git command was refused. Owner: "the github standards are still commit, PR, Merge ... and the Template helper can do those". `TemplateHelper.GitAllowed` (`Bash`/`PowerShell` `git *`, `gh *`) goes to `--allowedTools`; `GitRefused` (force-push, reset --hard, rebase, amend, clean, filter-branch) joins the template-file rule in `--disallowedTools`. Checked live in a scratch repo: log and commit ran, amend and reset --hard refused. A project's own git guard hooks still apply. 544 tests passed, 14 skipped.
## Side piece, 2026-12-11 (late): 🗑 Delete a template

Owner could find no delete button in Advanced templates: there was none. Added **🗑 Delete** beside ✏ Edit (hidden while editing): asks first, removes `<id>.json` and its draft (`AdvancedTemplateStore.Delete`), refuses while an orchestrator on a pane follows it. Decided without asking: saved runs are left alone (they hold their own copy); after delete the first template is shown. Render (off screen, `TemplateSaveFlowTests` with `AGENTHUB_RENDER_WINDOW=1`): `C:\data\agenthub\renders\delete-template\templates-window.png`. 543 tests passed, 14 skipped.
## Side piece, 2026-12-11 (late): Save gives the run the new version

Owner: helper said it built a 22-stage template, but the panel (run on Terminal 2, Emerging Risk) showed 5 stages, and Save didn't help. Cause: the file was saved (`orchestration/emerging-risk-hands-off-u-to-3.json`, 22 stages, 276 steps); the run started 2:46 PM holds its own copy (5 stages, 127 steps) and took a saved change only on ⤵ Apply. Owner: "what is the point of the save button?" Chosen: Save now gives the run on a pane the saved version (`TemplateRun.OnSave` → `SaveReach`; `AdvancedTemplatesWindow.GiveSavedToRun`): ready silently, started asked once, running left alone (pause, then ⤵ Apply), refused when reached steps change. Saved runs with no pane keep their copy. The Terminal 2 run was saved before this, so it needs one ⤵ Apply (or save again). Also committed last session's `TemplateSaveFlowTests` (render-window test, skipped by default). 543 tests passed, 14 skipped, 0 warnings.
## Side piece, 2026-12-11 (night): delete paused runs from 🧭 Orchestrate

Owner saw 5 paused Emerging Risk runs in the 🧭 Orchestrate menu (6 on disk in `C:\data\agenthub\runs`) and could not remove them; did not know ⏯ Runs had 🗑 Delete. Each **▶ Resume run: …** item is now a submenu: **▶ Resume on this session** / **🗑 Delete run…** (`MainWindow.DeleteSavedRun`, same question as ⏯ Runs via `RunsWindow.ConfirmDelete`); **⏯ All runs…** below says how many more are paused. Decided without asking: "orchestration panel" read as that menu. First deploy (#77) was broken: the app's menu item template (`App.xaml`, ContextMenu style) had no submenu pop-out, so Delete never showed and the Resume entries did nothing. Owner found it. Fixed: template now has an arrow and `PART_Popup` for submenu headers (any menu in the app). Checked off screen in `ProjectRootsTests.The_window_renders_off_screen` (asserts arrow and two submenu items): `C:\data\agenthub\renders\orchestrate-submenu\menu-items.png`, `menu-submenu.png`. Lesson: render a new menu shape before shipping. 541 tests passed, 13 skipped. Then owner asked for delete all: **🗑 Delete all paused runs here (N)…** under ⏯ All runs… (`MainWindow.DeleteSavedRuns`, one question listing them; skips any a pane picked up meanwhile). Plain menu item, no new shape, so no new render. Owner then said the ⏯ Runs window still had no delete all: true, #79 put it only in the menu. Added **🗑 Delete all paused (N)…** on the PAUSED heading of ⏯ Runs (`RunsWindow.AskDeleteAll`, one question listing all projects' paused runs, re-checks live panes before deleting). No off-screen render of the Runs window exists, so not screenshotted; candidate for a render test.

## Side piece, 2026-12-11 (evening): Save undid the helper's work

Owner pressed 💾 Save on a template and lost what the helper had made. Likely: the helper (full session since #74) edited the template file on disk itself; the editor's draft predated that and Save (`AcceptDraftAsync`) put it over. Not proven (`orchestration/` untracked in Emerging Risk, helper keeps no transcript); the helper's version is lost. Fixes: `TemplateHelper.TemplateFilesRule` = `--disallowedTools Edit(orchestration/**)` (checked by hand: refused for absolute and relative paths, written without it; the live test `Live_it_cannot_write_a_template_file_itself` also passes without the rule, as the prompt alone stops it); Save compares `_diskStamp` (hashes of template and draft at edit start, draft refreshed after own writes) and asks before overwriting. Bash could still write there (owner's rules decide).

## Side piece, 2026-12-11 (evening): helper instructions in a Context window

Owner: the helper's CLAUDE.md should open like every other context panel, editable, with a Claude agent to help. **✎ Instructions** now opens `ContextWindow.ShowSingle` (one file, own heading) via `MainWindow.ShowTemplateHelperInstructions` (one reused window), not Notepad. `InstructionFile` has an optional `Scope` so the review/request helper is told what the file is (`TemplateHelper.InstructionsEntry`) instead of "user-wide". 541 tests passed, 12 skipped.

## Side piece, 2026-12-11 (later still): Template helper as a full Claude Code session

Owner: the helper said it could not update the plan or anything else; wanted it to do what a standard Claude Code session does, with its own editable CLAUDE.md. `TemplateHelper.Arguments` now: cwd = project, no `--tools`/`--setting-sources ""`/`--strict-mcp-config`, `--permission-mode acceptEdits`, `--add-dir C:\data\agenthub\template-helper`. Other tools follow the owner's own permission rules (headless, so an unlisted Bash command is refused, not asked). Own instructions: `TemplateHelper.InstructionsFile` (`C:\data\agenthub\template-helper\CLAUDE.md`), seeded with `DefaultInstructions` (the "building from a plan" defaults moved out of the fixed prompt), appended to the prompt each request, opened by **✎ Instructions** (`AppHelperPane.EditInstructions`, Notepad). Kept: templates come back as JSON and go to the draft (prompt forbids writing `orchestration/`, not enforced by a deny rule); no saved session. Live test `Live_it_updates_the_plan_when_asked` passed (7 s). If the owner wants Bash without allow rules: `bypassPermissions` was not chosen; ask.

## Side piece, 2026-12-11 (later): handoff floor 20 %

Owner typed 30 and it snapped to 40 (the old floor). Floor now 20 % (`PaneOrchestrator.MinContextThreshold`, used by the template clamps too). Safe: a session whose starting size is already over the limit hands off halfway to full instead (`OnContextChanged` baseline), so no handoff loop.

## Side piece, 2026-12-11: handoff limit − / + in the orchestrator box

Owner: could see the **Handoff at** limit in a running orchestrator's box but not change it, and found no limit in the 🗺 Advanced Templates builder (it has none; only 📚 Templates does). Owner chose: no template field, make the box editable. The code already took typing, so the cause is not pinned (suspected: the WebView2 terminal keeps keyboard focus). Added **−** / **+** buttons and the mouse wheel over the number (`TerminalPaneControl.StepOrchestratorThreshold`): 5 % steps to the next multiple of 5, 40–95, applied 900 ms after the last click so several clicks are one change. Typing still works. Not checked on screen (tests/ui opens windows on the owner's desktop); if typing still fails, look at WebView2 focus. 539 tests passed, 11 skipped, 0 warnings.

## Side piece, 2026-12-08: Projects details panel starts closed

Owner restarted AgentHub and still saw the panel: #68 and #70 had been merged but never deployed (install was `48e1923`), and #70 only hid it on Enter. Owner asked: start hidden; creating or clicking a task opens it; closable any time. `_detailsHidden` now starts true; ✕ on the card (`CloseDetails_Click`) and Esc on the tree (`RootList_KeyDown`, after the linking Esc) call `HideDetails`. Not remembered between openings. Deploy note: `dotnet` on PATH is `C:\Program Files\dotnet` (no SDK); put `C:\Tools\dotnet` first before `scripts\Deploy-Taskbar.cmd`.

## Side piece, 2026-12-07: Enter closes the Projects details panel

Owner: after adding a task the details panel stayed open and took much of the screen; Enter should create the task and hide it. Enter in the Name box now saves and collapses the details column (`ProjectsWindow._detailsHidden`, `TitleBox_KeyDown`), keyboard back on the tree. Clicking a box, ＋ Add under it, F2 or ➕ New project opens it again; ↑/↓ stepping keeps it closed. Decided without asking: applies to renaming any box, not only new ones. 539 tests passed, 11 skipped, 0 warnings. Also found: taskbar install was at `48e1923`, before the time line toggle (#68), hence the missing button.

## Side piece, 2026-12-06: worker questions come as replies, not the question box

Owner: the Stage 4d Oil shocks run (EarthPredictionSystem) sat for 8 hours at Phase 3 build. The worker had opened Claude Code's question box ("Stale rule": how to treat 6 slots the publication lags make unscoreable). The box ends no turn and is not in the transcript until answered, and it is not one of the dialogs `FolderTrustPrompt` spots, so the orchestrator got one worker_idle with nothing new, decided "waiting on the backtest", and saw nothing more. Owner chose: turn the box off and have questions come through normal messages (no screen reading). Built: `OrchestratorMessages.WithoutQuestionBox` adds `--disallowedTools AskUserQuestion` to Claude Code launches in `RestartWorkerAsync` (handoffs and new-session steps); `PaneOrchestrator.WithAskInReplyNote` appends `OrchestratorMessages.AskInReplyNote` to the first instruction each Claude session gets (also the held path; not for Codex); the orchestrator prompt says questions arrive in the reply and the owner's matters wait for the owner. Not changed: what the orchestrator may decide by itself (still "answer what the owner's instructions cover, else ask"); the owner was offered a wider rule and has not answered. Tests: 541 passed, 9 skipped, 0 warnings.

**Found 2026-12-06, fixed 2026-12-11 (see the night side piece):** a "fresh" session restarted the pane's own command line, and when the pane was opened with `claude --resume <id>` that resumes the same conversation, so the new session is not fresh (this run: session 2 started at 277k tokens, same transcript `6c7dc2bd…`).

## Side piece, 2026-12-04: Projects time line on/off

Owner: a new project starts on today's row, days below the others, so their tasks scroll out of view; wanted the time line optional, everything at the top when off. **🕒 Time line: on/off** button in the Projects window (`ProjectsWindow.Timeline_Click`), kept as `Timeline` in `view\view.json` (missing = on). Off: `ProjectRoots.Packed`, row k = each project's k-th node, no pass cells, no day rules; `RootLayout.Timeline` false makes `ProjectRootRow.DatesWidth` 0 (date column gone, arrows and drops shift with it) and hides **⤓ Now**. Decided without asking: dragging still works when off; `PlanMoves.DropTime` takes the lane and uses that column's own box time (rows mix unrelated days). Render: `C:\data\agenthub\renders\timeline-toggle\projects-window-no-timeline.png`. 531 tests passed, 11 skipped, 0 warnings.

## Side piece, 2026-12-03: the worker reports only to the orchestrator

The owner, reading the Search 2 build run (Raptor), found that the orchestrator had told the worker "Ask Daniel in the PR body…", copied from the template. Their rule: the worker talks only to the orchestrator; only the orchestrator talks to the owner, and only when needed. Now in the orchestrator prompt (`PaneOrchestrator.BasePrompt`: never name the owner to the worker; "ask/tell Daniel" goes over as "tell me") and the Template helper prompt (no step text names the owner; owner matters are `ask-owner` steps). Tests check both. The worker's own instruction files still say "ask Daniel" in places; the orchestrator rewords those when it passes them on, but the worker can still read them itself. The Search 2 build template still says "stacked on …" in steps 2 to 5, which goes against the owner's trunk-only pull request rule; the orchestrator corrected it in step 1. Also fixed: a CA2021 warning in `WaitArrows.OnRender`, a false alarm that worked at runtime. Build has 0 warnings; 529 tests passed, 11 skipped.

## Side piece, 2026-12-02 (later): task states, drag and drop

Rewritten 2026-12-02 at the end of the session. Everything is on `main` (pull requests 40 to 56) and installed on the taskbar (`C:\Apps\AgentHub`, commit `7c71f72` before this handoff, check said UP TO DATE). No work is left on a branch. Projects backed up before the first install: `C:\data\agenthub\projects-backup-20261202-states`.

**What the owner asked for, confirmed point by point:** each box filled with its state, slightly metallic: **green** active, **red** dependent, **purple** on hold (postponed), **gold** complete (gold shiniest: "scroll up through the year and see a sea of gold", scroll to the bottom for what is to do and what waits). Leaves are set by hand; a parent's state comes from its children at every level. A gold task can turn active again (a new sub-task, or unticking one), and that carries up the chain; the owner may instead start a new task to keep old work gold. Red clears by itself once the awaited task is gold. A task may wait on something unnamed. Links may cross projects. Ticking a parent ticks all under it. No strike-through. W or right-click › Waits on…, then click the target. Arrows to closed boxes go to the nearest shown box.

**Where it stands** (design in `docs/ARCHITECTURE.md`, "Projects"; use in README, "Projects"):
- States: `PlanStates` (`Finish`, `Reopen`, `Derive`, `Upgrade`), `StateMap` (on hold and waiting both pass down to everything open under a task; `Blocked`), `PlanCascade` (reopening a task reopens finished tasks that waited on it, down the chain and across projects). `PlanNode.Waiting` / `OnHold` / `WaitsOn`.
- Drawing: `TaskPaint` metals (on hold is purple; the owner tried blue first); `WaitArrows` overlay, arrows kept in gold once done. Only a project's own box has an edge in its colour; task boxes have none, the gutter lines carry the colour (the owner chose to keep the ✓ circles on the lines). Rows 42 px, boxes 28 px, so 14 px between boxes.
- View: zoom (Ctrl + wheel, 20% to 150%) and **States ▾** to hide projects by state, kept in `view\view.json`; **Active projects** also hides projects on hold.
- Drag and drop (`PlanMoves`, `PlanDrops`, `DropPlan`): up and down moves a task on the time line, sideways sets its level like an outline, into another column moves it to that project. A drop lands before the box below the line, so sub-tasks that start together can be reordered. The owner tried it: "worked great".

**Decisions taken without asking:**
- A parent is active if any open child is, else dependent if any waits, else on hold.
- Unticking a parent reopens only the sub-tasks whose done date equals its own; earlier gold stays.
- Old files: a ticked parent with open children reads as all done (children take its date).
- A finished session from ⬇ Repositories ticks all its steps.
- Any node (a project too) can wait. Links to a deleted task are ignored, not cleaned up.
- A drop is never further left than the box below the line, so it never jumps past the rest of a task's sub-tasks.

**Owner's facts:** the projects are standalone now (moved out of their old folders; 8 of 9 project folders point at locations that no longer exist); the owner wants it kept that way. Their `view.json` hides Complete, which once made a ticked project seem to vanish.

**Checked:** 527 tests passed, 11 skipped, 0 warnings. Window rendered off screen (`AGENTHUB_RENDER_WINDOW=1`, `AGENTHUB_RENDER_DIR`): `C:\data\agenthub\renders\states\projects-window.png`.

**Parent colours (2026-12-02, branch `fix/parent-blue-project-orange`):** owner asked that an active task with sub-tasks be **blue** and the project box at the top **orange**. Paint only (`TaskPaint.Fill`/`Ink` take `isProject`, `hasChildren`); `TaskState` unchanged, so the States filter and "active" wording stay. Decided without asking: every active parent is blue (also grandparents, whose children are blue, not green); the project is orange only while active (gold, red, purple still win); the States filter icon stays green. Render: `C:\data\agenthub\renders\parent-colours\projects-window.png`. Installed (`09338ba`).

**Clean boxes (2026-12-02, branch `fix/clean-task-boxes`):** owner asked for "nice and clean" boxes: tick box, wait labels ("waiting", "waits on N") and done date removed; the on-hold label went too (the fill shows it). Kept: title, ＋, ▾/▸, ✎ notes, archived. The closed-box count ("+1 · 0 done") went next (owner asked); now in the ▸ hover text. Installed only once asked.

**Nested arrows (2026-12-02, branch `fix/nested-wait-arrows`):** owner: arrows between sub-tasks fine, but an arrow spanning sub-tasks that have their own arrows collided with the inner ones. `WaitArrows.NestLevels`: a round (same-column) arrow bulges `NestStep` 12 further per arrow nested inside it, max `MaxNest` 2. `LaneGap` 30 → 44 so the outermost stays clear of the next column's trunk line. Render (temporary sample with nested waits, not committed): `C:datagenthubenders
ested-arrowsprojects-window.png`. Done/wait/hold details moved into the title's hover text. Ticking: Space, right-click › **Done (Space)** (new), or the panel. `BoxCheck` style deleted. Render: `C:\data\agenthub\renders\clean-boxes\projects-window.png`.

**Level step (2026-12-02, branch `fix/wider-level-step`):** owner asked for 15% more width difference between hierarchy levels: `RootGutter.ColumnWidth` 18 → 21 px (20.7 rounded to whole pixels so lines stay sharp), then another 10% on request → 23 px. Render: `C:datagenthubendersevel-stepprojects-window.png`.

**Lighter blue down the tree (2026-12-02, branch `fix/lighter-deeper-blue`):** owner asked that blue parents get slightly lighter down the hierarchy: `TaskPaint.ParentLighten` 8% toward white per level below depth 1, up to `ParentLightenLevels` 3 (white text stays readable). Also fixed on the way: the white square where the two scrollbars of the Projects list meet (`SystemColors.ControlBrushKey` made transparent on `RootList`). Render (temporary sample with 4 levels, not committed): `C:datagenthubendersblue-depthprojects-window.png`.

**Open offers, none accepted yet:** month markers down the left when zoomed out (dates are too small to read at low zoom); point projects at their new folders or clear the old links; **All projects** ignoring the States filter; wrapping a task (drop one on another to make it the parent). Later: the hook into the Timeline tree.

## Side piece, 2026-12-02: Projects window

Written 2026-12-02 at the end of the session that built it. All of it is on `main` (pull requests 34 to 38) and on the taskbar install (`34428b2`, `C:\Apps\AgentHub`, check said UP TO DATE). No work is left on a branch.

**What the owner asked for, in order:**
1. Grow the to-do list into a project manager: every active project with its own list in one panel, tick or cross off as before, tasks with sub-tasks, sections that hide or open, dates on the left so a year of work can be seen. Hooking it into the Timeline tree comes later.
2. Pull in the current repositories as projects.
3. Tasks as boxes on the tree that are clicked and ticked; nothing GitHub-related (no merged pull requests); tasks summarised from the sessions, from the owner's prompts and the plain part of the agent's answers.
4. Projects and tasks must not cross each other: each gets its own space.
5. Projects not lined up one under another: each its own column, its tasks moving downwards. The owner chose one shared date axis over independent columns. Reply to the result: "great".

**Where it stands** (design in `docs/ARCHITECTURE.md`, "Projects"; use in README, "Projects"):
- **🌳 Projects** in the main header opens `ProjectsWindow`. `Services/Projects`: `PlanNode`, `ProjectStore`, `ProjectRoots` (layout), `TodoImport`, `RepoProjectImport`, `SessionTasks`. `Controls/RootGutter` and `Controls/ProjectRootRow` draw the rows; `ProjectsWindow.Import.cs` runs ⬇ Repositories.
- **Layout:** a column per project (oldest on the left), one date axis down the left. Each box sits on the row of its start day; projects busy the same day share that day's rows. Inside a column it is an outline (each task directly above its sub-tasks, ├ │ └ guides); pass cells keep a column's lines unbroken on rows where it has nothing. A box never sits above the one before it in its column (its time is raised to that one's). Done boxes stay in place, struck through, done date inside.
- **Interaction:** click a box to select it (accent edge, no list-row selection), double-click or F2 renames, ↑ / ↓ step within a project, Space ticks, ← / → close and open, Delete asks. A header of project names scrolls sideways with the list; the date column stays in view (inherited `ProjectRootRow.Shift`).
- **⬇ Repositories:** a project per registered repository, a task per Claude Code / Codex session (haiku via `ClaudePrint`, bounded digest of the owner's prompts and the agent's last reply per turn), steps as sub-tasks, `TODO.md` tasks too. Nothing from GitHub.

**Decisions taken without asking:**
- Kept by AgentHub, not in the repositories: `C:\data\agenthub\projects\<id>.json`, one per project (`AGENTHUB_PROJECTS_DIR` moves it); closed boxes in `view\collapsed.json`. The ✅ To do windows (`TODO.md`) are unchanged.
- Tick only, no "cancelled" state. Dates can be typed. Saved at once; a file changed elsewhere is read again before each change. Deleting a project moves its file to `deleted\`.
- Column width is fixed per project (its tree depth plus a 290-pixel box); long titles are cut short with the whole title in the tooltip.

**Checked:** 504 tests passed, 11 skipped, 0 warnings. The window was looked at off screen only (`C:\data\agenthub\renders\projects-window.png`, `project-roots-rows.png`); the owner has looked at the installed app.

**Watch for:**
- The deploy script's plain `dotnet` resolves to `C:\Program Files\dotnet`, which has no SDK here: put `C:\Tools\dotnet` first on `PATH` (and set `DOTNET_ROOT`) before `scripts\Deploy-Taskbar.cmd -CloseRunning`.
- Haiku still lets the odd "Merge the … pull request" step through despite the prompt rule.
- With many active projects the window scrolls sideways a lot; archived projects (90 quiet days) are hidden by default, and **Show** can pick one project.
- Backup of the owner's projects before the session import: `C:\data\agenthub\projects-backup-20261202`.

**Next:** the owner's feedback on the columns; then the hook into the Timeline tree (a project's folder names its repository), and linking a task to the sessions and commits that did it (`docs/ROADMAP.md`, "Projects").

## Side piece, 2026-12-01: repository story

Branch `feature/session-story`. The owner asked for "a little agent that runs alongside all of the runs": it reads only the messages the owner sends, writes one sentence per message of what the owner did (looking at the agent's last reply when the message is unclear), keeps one story per repository that new sessions continue, copes with parallel sessions (two Raptor projects open at once), shows in the Timeline tree as an explanation of what was happening, and never gets overwhelmed by context.

Built (design in `docs/ARCHITECTURE.md`, "Repository story"; use in README):
- `StoryService` starts with the main window, every 20 s tails every transcript written in the last 30 min, writes through `StoryWriter` (haiku, `claude -p`, bounded request) into `C:\data\agenthub\story\<repo>-<hash>.ndjson`; place kept in `state.json`.
- Timeline session cards show the last three sentences, the rest under **Story**.
- `GitFolder` (git facts from `.git` files) replaced `WorldService`'s private copy.
- `ClaudePrint` takes an optional model and timeout.
- Move package carries the stories (`story` item, `.ndjson` only).

Decisions taken without asking:
- **Story keyed by `origin` URL**, so worktrees, a second clone and another computer share one story. Without a remote, by the main folder path.
- **"Unclear" = under 200 characters**: only then the last 600 characters of the previous reply are sent.
- **Haiku** writes the sentences (`storyModel`), about 4 s per batch. On by default (`storyEnabled`).
- **No backfill**: sessions begun before the first start are followed from their end.
- **Left out:** housekeeping slash commands, `!` shell commands, image notes, `[AGENTHUB]` and orchestrator-sent messages. The model may return an empty sentence for "thanks" and the like.
- Stories in `C:\data\agenthub\story`, not in the repositories (no untracked files in the owner's repositories).

Checked: 9 new unit tests and the whole suite (5 runs in a row green, 479 passed). Live: haiku gave "Approved showing the story on each session card in the Timeline rather than in a separate window." for a bare "yes". The keeper over this computer's real transcripts wrote this session's and a parallel Raptor session's lines into two stories, each tagged with its own session and branch (`C:\data\agenthub\tests\story-real`).

Not done: the Timeline card has not been looked at on screen (opening a window needs the owner's go); not on the taskbar install.

## Side piece, 2026-11-26: move to another computer

Branch `feature/move-computer`. The owner wants to move AgentHub, with all past sessions, to another computer by zipping it up and sending it over Teams. Built: ⚙ Settings is now a menu (📝 Edit settings.json, 📦 Move to another computer…) and `MoveWindow` packs or unpacks one zip. Design and rules are in `docs/ARCHITECTURE.md` ("Moving to another computer") and README. Measured on this computer: about 2.6 GB of source data, 2.5 GB of it Claude Code transcripts.

Decisions taken without asking:
- Sign-ins, keys and `~/.claude.json` (MCP server settings can hold keys) are never packed. MCP server names are listed so they can be added again.
- Import never overwrites. Conflicts go to `C:\data\agenthub\imports\<time>\conflicts\`, with a button to use the imported copy that backs up this computer's copy first.
- AgentHub's settings merge at the next start, because the running app saves its own on exit.
- Packages go to `C:\data\agenthub\exports\` by default. The owner chooses where to send them.

Not done: Antigravity sessions; `~/.claude.json` per-project trust. Not tried on a second real computer yet. The result screen has no screenshot yet (the screen was locked): run `testsImove-computer.ps1` (small made-up folders, seconds) and look at `C:datagenthubItestmove-unpacked.png`. Real-data run: 2.7 GB packed to 1.1 GB in about 5 minutes.

## Side piece, 2026-11-16: past sessions on a fresh install

Separate from advanced templates, on branch `feature/discover-session-folders`. The owner noticed that a new user's earlier Claude sessions did not show. Cause: History and the pane launcher only looked in Home, registered repositories and browsed folders. Claude Code keeps sessions on the computer, not in the Claude account, so nothing can be fetched from an account. Now `SessionFolderDiscovery` lists every folder with sessions (from each transcript's recorded `cwd`). Those folders appear in launcher step ① and in History under "Past sessions on this computer", and History offers ➕ Add to repositories for a Git folder. Tests: `SessionFolderDiscoveryTests`, plus `tests/ui/found-folders.ps1` (passes on this computer against the real transcripts; screenshots in `C:\data\agenthub\uitest`).

Defaults taken without an answer: found folders show by themselves (no scan button); Git folders are offered for adding, never added by themselves; scratch folders under AppData/temp and everything under `C:\data\agenthub` except `worktrees` are left out.

## Side piece, 2026-11-17: pull request cleanup and install guide

- **Pull requests 7 and 9 merged.** Both conflicted with the advanced-template work and were brought up to date with `main`. 7 (turns the worker starts by itself) now sends turn ends, missed replies and idle nudges through `AskAndFollowAsync`. 9 (`new_session`) also carries the local follow-up `8909670`, which starts a fresh session by itself for new work over 150k tokens. 9 is now refused during an advanced-template run, which has its own New session steps. No pull requests are open.
- **Install guide.** The new `CLAUDE.md` imports `AGENTS.md` and tells Claude Code how to install from a clone: prerequisite checks with winget installs, build and test, `scripts\Deploy-Taskbar.ps1 -InstallDir C:\Apps\AgentHub`, and a desktop shortcut to pin. README has an "Install with Claude Code" section. Tested with a fresh install into a folder whose path has a space. The winget package names could not be checked live because the winget source is blocked on the IGO network.
- **Open:** 37 remote branches that are fully merged into `main` are waiting for the owner's go to delete them. 8 unmerged branches (`agenthub-workflows`, `compact-header`, two `deploy/taskbar-*`, `feature/animated-background`, `prompt-only-strip`, `turn-capture`, `turn-suggestions`) and the old worktrees under `C:\data\agenthub\worktrees\AgentHub` are untouched. The taskbar app likely still runs the older combined build of 7, 8 and 9; `Deploy-Taskbar.ps1 -Check` will say so.

## Side piece, 2026-11-18: runs stalled after a new session

Branch `fix/run-new-session-wait`. Tuesday run `20261118-104904-stage-1-additions-slices-a-i` (in `C:\data\agenthub\runs`) closed slice A's session, started slice B's (`b-new` done), then paused at `b-sync`: "No worker session is running in this pane. Start one, then press Go." Cause: `RestartWorkerAsync` waited a fixed 4 s, but a hosted session reports running only once its host process has started and connected, which took longer. Now it waits until the session runs (up to `SessionStartTimeout`, 90 s), then the 4 s for the prompt; a session that never starts pauses at the new-session step (Go retries). The handoff cycle uses the same wait. Tests: `A_new_session_that_takes_a_while_to_start_does_not_stop_the_run` (fails on the old fixed wait: Problem instead of Question), `A_new_session_that_never_starts_pauses_the_run_saying_so`. That Tuesday run is still paused at `b-sync`, with the session open: press Go (or ▶ Resume from ⏯ Runs) to carry on.

## Side piece, 2026-11-18: setup for people cloning the repo

Branch `docs/setup-quickstart`. `bootstrap.ps1` now checks the real prerequisites (Windows 1809+, .NET SDK 8+, the .NET 8 Desktop Runtime, Git, WebView2), prints the `winget` command for each missing one, asks before installing, refreshes `PATH` and checks again. New switches: `-CheckOnly`, `-Yes`, `-NoLaunch`. README has a Quick start at the top and an "Install as a taskbar app" section; `CLAUDE.md` step 1 uses `bootstrap.cmd -CheckOnly`. Tested here: all-present path, a faked missing WebView2, and a full build. The winget install path itself is untested (winget source blocked on the IGO network, and this computer has everything).

## Side piece, 2026-11-18: run tree beside the pane

Branch `feature/run-tree-panel`. Owner asked for the run tree next to the terminal a run drives, small, toggled by a button above the session, blue for the current step, green for done, steps clickable for detail, vertical scroll. Built: **◨ Tree** in the orchestrator box (only when it follows an advanced template) toggles `Controls/RunTreePanel` in a column right of the pane; rows from `RunTreeView` (same rows as the window, no Start/Done caps). `OrchestratorBoxView` carries `Run` and `RunStamp`, so the pane redraws when a step moves. Read-only: Go/Pause stay in the window. "Blue" is the app's accent cyan `#2FD4F5`, the colour the window already uses for **● NOW**, so the two views match; when paused the tree stays blue (the window turns amber).

Tests: `RunTreeViewTests`, `RunTreePanelTests` (renders off screen, checks green and blue pixels; `AGENTHUB_RENDER_DIR` saves the PNG), `tests/ui/run-tree-panel.ps1` (24 checks pass). On-screen screenshots were not taken: the screen was locked; `Grab` and `advanced-template-run.ps1`'s menu shot now skip on a locked screen instead of failing. **To do:** look at it on screen with a real run (emoji icons do not show in the off-screen render).

## Side piece, 2026-11-18: 3D world (experiment)

Merged to `main` 2026-11-26 at the owner's request; still marked experimental. The owner wants the coding space in 3D: every project's files, branches, sessions, APIs, frontends, Azure and Snowflake, all connected and explorable. Every running session should be a crab that moves with each tool call, and orchestrators should hover over their sessions.

Built (see `docs/WORLD_3D.md`):
- **🌐 World** in the main header (the Timeline's 🌐 3D opens the same world) starts `WorldService` and Godot.
- **The service:** it tails every live Claude Code and Codex transcript into `C:\data\agenthub\world\events-*.ndjson` and keeps `world.json` (schema 2) with all projects. Each project's island arrives as soon as its files are read; its git tree follows.
- **Godot draws:**
  - islands on a ring, each with a file city and its git tree;
  - a hub with GitHub, Azure, Snowflake and the web;
  - crabs (the mascot sprites) that hop to files, branches and landmarks per event;
  - orchestrator crabs on clouds over their workers;
  - a live feed.

Checked on real data: 4 projects, 1,203 commits, 5 live crabs. Two parallel AgentHub sessions show as separate crabs, and the feed carries both. Screenshots are in `C:\data\agenthub\uitest\` (`world-real.png`, `world-real-crab.png`, `world-sample*.png`).

**The owner's first try showed an empty world.** Two causes, both fixed:
- The service resolved all 8 registered repositories one after another before drawing any of them.
- The owner's Raptor session runs in a Cockpit pane but had been quiet for over 15 minutes, so it did not count as live.

Now:
- Every session whose AgentHub session host is still running counts as live, in any AgentHub copy. A quiet one starts as a sleeping crab.
- Projects are resolved four at a time, live ones first, and each island appears as soon as its files are listed.
- Godot's header lists the projects still being read.
- `AgentHub.exe --world` opens the world at start-up.

On this computer, the first islands and live crabs appear within about 20 s, and all 9 projects' trees within about 4 minutes. The slowest steps are squash matching (up to 96 s on contractor-management) and transcripts (49 s on Raptor). After that everything is cached. The service log `C:\data\agenthub\world\world-service.log` has the timings per step.

**Testing it beside the normal AgentHub:** run the worktree's Debug build with `AGENTHUB_SETTINGS_DIR=C:\data\agenthub\world-test\settings` (a copy of the owner's settings with the pane layout cleared) and `--world`.

Tests:
- `WorldSnapshotTests` (live ones opt in), `TranscriptActionsTests`;
- `world/tests/test_world.gd` (headless, passes).

Owner's rule: the world hooks only into AgentHub. Snowflake, Azure and other connections are worked out from the repositories' code, never by connecting to those services.

Not done:
- The owner has not yet confirmed the fixed world looks right. It is not on the taskbar install.
- An orchestrator over a real run has not been seen (only in the sample).
- The first read is slow on large repositories. Squash matching could be skipped for the world or done last.
- Next is stage 5: resources found in the code, on the hub. See the Next section of `docs/WORLD_3D.md`.
- Question for the owner:
  - Faster world refresh for live sessions?

## Side piece, 2026-11-18: headless AgentHub on Ubuntu (plan)

Branch `docs/linux-headless-plan`. The owner wants AgentHub to run on Ubuntu over SSH for a colleague, with no windows, driven by Claude Code as a tool. Slice 0, the plan, is `docs/linux/PLAN.md`: decisions, the shape (`agenthub daemon` / `agenthub <command>` / `agenthub mcp`), what is Windows-bound, every Windows action with its command and MCP tool, the owner-only actions and how they are kept, how Windows stays unchanged, and slices 1 to 6. Kept in `docs/linux/` so the Windows helper (which packs `docs/*.md`) does not learn of it.

Owner's decisions: same functionality without a user interface; the owner answers the owner's questions; one user per computer; the install steps ask where the data folder goes; the simplest install (Ubuntu's `dotnet-sdk-8.0`, build from the clone); the Windows app must not change. **Next:** slice 1, the Core split. Open: version scheme, the `posix_spawn` pseudo-terminal spike, confirming `dotnet-sdk-8.0` in the Ubuntu archive.

## What the owner asked for

An orchestrator that follows a planned sequence instead of improvising one: a tree of stages and steps (instruct the worker, wait for it, ask the owner, new session, close session, handoff, create branch, commit, merge, move work to a branch, open a pull request), shown like the Timeline tree but forward-looking; ticked off live; pausable at any time and resumable later; editable, also for later steps while a run is under way; and a helper crab that builds the sequence from a written plan.

Called **advanced templates**. The earlier, looser orchestration templates (📚 Templates, `workflows/*.md`, `OrchestratorWorkflow`) stay as they are, for the less formal way of working.

## Where it stands

| Stage | What | State |
| --- | --- | --- |
| 1 | File format, checks, project store (`AdvancedTemplate`, `AdvancedTemplateStore`) | merged, pull request 10 |
| 2 | Window that draws a project's templates as trees (`AdvancedTemplatesWindow`, `AdvancedTemplateTree`) | merged, 11 |
| 3 | Run engine (`TemplateRun`, `PaneOrchestrator.Run.cs`) and its controls: Follow, Go, Pause, from here, live tree | merged, 12 and 13 |
| 4 | Runs kept on disk and resumed (`RunStore`, `RunRecorder`, `RunsWindow`) | merged, 14 |
| 5 | Editing through drafts (`TemplateEditing`, `AdvancedTemplatesWindow.Editing.cs`); a saved change applied to a run that stands still (`TemplateRun.ProblemsWith` / `Rebase`, `PaneOrchestrator.ApplyTemplate`) | merged, 16 |
| 6 | Template helper: the crab of the window builds a template from a plan and changes the one on screen, into a draft (`TemplateHelper`, `AdvancedTemplatesWindow.Helper.cs`) | merged |
| 7 | Parallel stages across panes | **next**, not started; needs the owner's decisions (below) |

Tests on `main`: 363 unit tests pass, 5 live ones skipped unless `AGENTHUB_LIVE_REVIEW=1`. With it, `TemplateHelperTests.Live_it_builds_a_sound_template_from_a_plan_and_changes_it` passes against the real Claude Code (2026-11-14, about a minute). The interface tests pass: `tests/ui/advanced-templates.ps1`, `advanced-template-run.ps1`, `saved-runs.ps1`, `template-editing.ps1`, the new `template-helper.ps1`, and `crab-helper.ps1` (the helper pane changed). `template-helper.ps1 -Live` drives the real helper through the window (build from a plan, then a change) and passed.

**Still not done: a run with a real Claude session, end to end.** Every run so far used a scripted orchestrator. The prompt the real orchestrator gets (`RunPrompt` in `PaneOrchestrator.Run.cs`, the `[RUN]` section from `TemplateRun.Describe`, and the changed-template notice from `DescribeRun`) has never been read by a model. Expect to tune it. This is the biggest unknown; do it before or alongside stage 7. The Template helper's prompt, by contrast, has been tried live and gave sound templates (a branch per stage, a context read, a build with "don't start stage N", an escalating watch, handoff, commit, pull requests as the plan said).

**The taskbar install** is on `f847e17` (stage 4): it has neither stage 5 nor 6. Update it only with `scripts\Deploy-Taskbar.ps1 -CloseRunning` (see `AGENTS.md`), after asking whether AgentHub may be closed, and confirm with `-Check`.

## Decisions the owner made

1. The worker runs every git step; AgentHub runs no git for a run.
2. The orchestrator judges a step done from the worker's reply. AgentHub checks nothing itself.
3. Parallel stages must stay possible: the format has `after` on stages for it. The engine runs one worker in `ExecutionOrder()`.
4. The helper is a crab like the others (`AppHelperPane`, as the Timeline helper uses it), good at building templates.
5. Templates travel with the project and are committed: `orchestration/<id>.json` in the project's repository. Not `.agenthub/`, which this repository and others git-ignore.
6. Editing is both by hand and by the helper. Either writes a draft (`<id>.draft.json`), the view shows it, and saving replaces the original.
7. No loops.
8. This repository does not follow IGO's GitHub policy (it is used at home and at IGO): once a pull request's checks pass, merge it and go on to the next stage without asking. Still no force push and no rewriting pushed history.

## Defaults taken without an answer (confirm or change)

The owner said "start building the next steps" without answering the stage 5 questions, so the proposed answers were taken:

- **During a run only steps not yet reached can be edited or removed.** Done, skipped and current steps are locked (🔒), stay in place, and nothing new can go before the current step.
- **💾 Save reaches the run on a pane** (changed 2026-12-11): ready takes it silently, paused/finished is asked once, running keeps its version until paused and ⤵ Apply. Reached steps never change.
- **Up and down buttons**, no drag. A step moves over the edge of its stage into the next.

From earlier sessions, still unconfirmed:

- A run is attached to a pane that already has a running session. A `new-session` step restarts the session in that same pane.
- A paused run is never put on a session by itself. **▶ Resume…** offers the running sessions of the run's project that have no orchestrator. Resuming into a session AgentHub starts itself is not built.
- Runs live outside any repository: `C:\data\agenthub\runs` (`AGENTHUB_RUNS_DIR`).

Taken in stage 6 without an answer (the owner said "build the rest"):

- **The helper may change a template a run follows**, as a draft. It is told the steps the run has reached and to keep them; ⤵ Apply still refuses a change to them. This was the open stage 6 question.
- **What the helper makes opens in the editor at once**, unless the owner is editing another template; then it waits in the list.
- **The helper reads the project itself** (Read, Grep, Glob on the project, read-only) rather than AgentHub pasting the plan in. It writes nothing; AgentHub writes the draft.

## Stage 6: how it was built

- `TemplateHelper` (service): the system prompt (the step kinds generated from `StepKind`, the id rules, a default stage shape), the reply schema (`answer`, `suggestions`, `action` none / create / change, the whole `template`), the request (the project's templates, the one on screen as JSON, a run's reached steps, the step ids taken, the plan files found, the conversation), `RunAsync` (print mode, prompt in a file, `--add-dir` the project), `Read`, `Prepare` (ids made valid; an id used twice or that a removed step had gets a new one; fields a kind does not use dropped), `NewTemplateId`, `FindPlans`.
- `AppHelperPane` gained `Answerer` (answers in place of `AppHelp`), `WorkingText`, `AskToolTip`, `Ask`, `Stop`, `BusyChanged`. The main window's and the Timeline's helpers are unchanged.
- `AdvancedTemplateStore.List` lists a draft with no template beside it as a new template (`AdvancedTemplateFile.NewDraft`, `IsNew`); the window shows it, opens it in the editor and saves it like any draft.
- `AdvancedTemplatesWindow.Helper.cs`: the crab, the pane, the plan buttons, and `AnswerAsync`: flushes the draft being edited, asks, refuses to write over a template changed meanwhile, prepares and writes the draft, opens it, and adds to the crab's answer where the draft is, its problems, the ids AgentHub corrected and whether the run could take it.
- Fixed on the way: `AdvancedTemplate.HasParallelStages` was written into every template file (`"hasParallelStages": false`), and threw while writing a template whose stages loop. It is `[JsonIgnore]` now. Files saved before carry the property; it is ignored when read and dropped when written again.

## Stage 7: what to decide and build

Parallel stages across panes: two stages that do not wait for each other (`after`) run at once on separate workers. The format, `Predecessors`, `ExecutionOrder` and `HasParallelStages` exist; the engine runs one worker in `ExecutionOrder()`. Questions for the owner before building:

1. **Where the second worker works.** `AGENTS.md` says two autonomous agents must not edit the same working tree by default: parallel work belongs in git worktrees. Should AgentHub create a worktree per parallel stage (where, named how, removed when?), or should the template's steps do it (a new step kind)?
2. **Which panes.** A run attached to one pane needs more: take idle panes, start new ones, or ask each time?
3. **One orchestrator or one per pane.** One orchestrator watching several workers keeps one conversation with the owner; one per pane is simpler for the engine but splits the conversation.
4. **Merging back.** When parallel stages finish, who merges their branches: a `merge-branch` step in a later stage that waits for both (`after`), as the format already allows?

Likely shape: `TemplateRun` keeps a place per lane instead of one index; the run bar and the tree show a lane per pane; `RunStore` records each lane's place.

## Things to watch for

- **Three open pull requests from other sessions touch the same code**: 7 (`fix(orchestrator): report turns the worker starts by itself`), 8 (`fix(terminal): copy reliably…`) and 9 (`feat(orchestrator): let orchestrator start a fresh session on request`). 7 and 9 change `PaneOrchestrator`, which stages 3 to 5 changed heavily. They will need `main` merged in and their conflicts resolved by hand. Do not overwrite them.
- **`PaneOrchestrator.Run` is replaced, not changed, when a template is applied.** Read it once per use; never keep a `TemplateRun` across an await expecting it to be the live one. `ApplyTemplate` takes `_runGate` with no wait and refuses while the run is moving.
- **The changed-template notice is not saved with a run.** If the owner applies a change and detaches before the orchestrator is asked again, a resumed orchestrator with the same Claude session is not told of the change in `[RUN]` (its system prompt is rebuilt from the saved run's template, so it still sees the new outline there).
- **Editing tools are named once per redraw.** Typing a step's text updates its title on the tree at once, but its buttons' names and tooltips ("Move up: …") keep the old title until the next redraw (closing the fields, any structural change). UI tests must close the editor before finding a step's buttons by its new title.
- **The same text can appear twice in the window**: a template's size is both in the list and above the tree. Count with `-ge 1` in UI tests.
- **A fresh session is not "waiting for input".** `IsAwaitingInput` is only true after a session finished a turn. The run treats a session that has been quiet for `TurnSettle` (15 s) as idle, and `FollowWhenQuietAsync` in the loop picks a waiting run up once it is.
- **The interface tests copy `%APPDATA%\AgentHub\settings.json`**, so AgentHub must have been run once on the computer. They take the app as `-Exe`; build one with `dotnet build src\AgentHub -c Release -o C:\data\agenthub\build-test`. They use UI Automation only and write screenshots to `C:\data\agenthub\uitest`. Look at the screenshots: the checks do not see layout.
- **Windows PowerShell 5.1 reads a script without a byte order mark as ANSI.** A test script with non-ASCII text in it must be saved as UTF-8 with a byte order mark, or stay ASCII. Also: `Type` is an alias of `Get-Content`; do not name a helper function after it.
- **A WPF message box reached through its owner window lists its buttons as bare panes** in UI Automation. The tests find them by name and press them with `BM_CLICK` (`Named`, `Press`).
- **An owned window's elements are also descendants of the main window** in UI Automation: a text shown in the tree window and in the pane's box counts twice from the main window.
- **Scripted tests can race the run.** New tests should wait on a state, not on an exact count of messages.
- **The scripted Template helper** is a `.cmd` that hands stdin to `tests/ui/fake-template-helper.ps1` (`AGENTHUB_TEMPLATE_HELPER_COMMAND`); it answers by words in the `<request>` (build … PLAN.md, review step, broken, escalation, fail, slow) and logs every request, so tests check what the helper was told. Wait for the pane's **Ask** button to come back, not for a time.
- **The helper's answer has AgentHub's own lines added** (where the draft is, its problems, ids corrected). The model is told not to say where the draft is; if both say it, look at the prompt's `answer` rule.
- On the IGO computer the active `gh` account is the IGO one and the repository belongs to `Daznl`; commands there pass that account's token for the one call. At home, with `Daznl` as the active account, plain `git` and `gh` work.

## Working rules that held

- One branch and one pull request per stage, from the updated trunk; never based on another branch.
- Build, unit tests and the interface tests before each pull request; screenshots looked at; README, roadmap and `docs/ADVANCED_TEMPLATES.md` updated in the same pull request.
- Pull request titles: `type(scope): verb object`, under 70 characters.

## First steps for the next session

1. `git pull` (or clone), then `dotnet build AgentHub.sln` and `dotnet test tests\AgentHub.Tests`.
2. Ask whether to put the latest `main` on the taskbar (`scripts\Deploy-Taskbar.ps1`); it closes the running app.
3. Confirm the stage 5 and 6 defaults above, ask whether to do the live run with a real Claude session first, and put the stage 7 questions to the owner.
4. Rewrite this file at the end of the session.
