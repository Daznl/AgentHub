# Architecture

## Core rule

**Repo first, agent second.**

AgentHub owns the orchestration templates and the orchestrators attached to Cockpit sessions. Git owns code history. GitHub owns the canonical remote. Provider CLIs own model authentication and execution.

## Current components

```text
MainWindow (WPF)
    |
    +-- SettingsService ------- %APPDATA%/AgentHub/settings.json
    +-- GitService ------------ git.exe (status, fetch, pull --ff-only, push)
    +-- GitHubService --------- gh.exe (auth status/accounts, browser device-flow login, account switch, GraphQL repo query, cloning)
    |     +-- GitHubLoginWindow  modal that drives `gh auth login --web` and shows the one-time code
    +-- RepoDiscoveryService -- local folder scanner & auto-detection
    +-- UsageService --------- clean per-provider usage readers + normalized snapshots
    +-- AgentLauncher --------- wt.exe / powershell.exe external launcher
    +-- RepoContextService ---- .agenthub/handoff.md + Explorer/browser
    +-- ContextWindow --------- InstructionFiles (CLAUDE.md / AGENTS.md / GEMINI.md) + InstructionReview (claude -p via ClaudePrint)
    +-- TimelineWindow -------- TimelineSource (git log, for-each-ref, gh pr list, transcripts) -> TimelineBuilder (branch graph, attribution)
    |     +-- SquashMatcher     squash merges (no merge commit): pull request head -> squash commit, else git diff --numstat match
    |     +-- TimelineReview     checks + digest -> ClaudePrint -> scored report; rules go to ContextWindow as review hunks
    |     +-- 🌐 3D              WorldSnapshotBuilder: model + worktrees + live panes -> C:\data\agenthub\world\<repo>\world.json -> Godot (world/), see WORLD_3D.md
    |     +-- story lines        StoryStore.BySession(root) -> last sentences on each session card
    +-- StoryService ---------- live transcripts (owner's messages only) -> StoryWriter -> ClaudePrint (haiku) -> C:\data\agenthub\story\<repo>-<hash>.ndjson
    |
    +-- Multi-Session Cockpit (WPF Grid + Splitters)
         |
         +-- "PowerShell in Folder…" / per-pane 📂  -- FolderBrowserDialog -> session cwd (any folder, not only repos)
         +-- TerminalPaneControl (x N panes)
              |
              +-- EmbeddedTerminalControl (WebView2 + xterm.js)
                   |
                   +-- ITerminalSession
                        |
                        +-- HostedSession (default) -- named pipe --> AgentHub.SessionHost.exe (one per session)
                        |                                                  |
                        |                                                  +-- ReplayBuffer (last 2 MB of output)
                        |                                                  +-- ConPtySession (Win32 PseudoConsole HPCON)
                        |                                                       |
                        |                                                       +-- Process (powershell, cmd, codex, claude, agy)
                        |
                        +-- LocalSession (fallback: no host) -- ConPtySession in-process, ends with AgentHub

AgentHub.Hosting (class library shared by both executables)
    +-- ConPtySession / ConPtyNative (kernel32 CreatePseudoConsole, CreateProcess, anonymous pipes)
    +-- SessionFrame (pipe protocol), ReplayBuffer, SessionRecord / SessionStore (C:\data\agenthub\sessions\<id>\)

External tools
    +-- git
    +-- gh (GitHub CLI)
    +-- codex (OpenAI Codex CLI)
    +-- claude (Anthropic Claude Code CLI)
    +-- agy (Google Antigravity CLI)
```

## Why shell out to Git

Using the user's installed Git keeps behavior consistent with PowerShell/GitHub Desktop and respects their credential manager, SSH setup and global Git config. It also avoids a native Git library dependency in the first version.

## GitHub integration (accounts, sign-in, access-aware browser)

Full detail lives in [GITHUB_INTEGRATION.md](GITHUB_INTEGRATION.md). The essentials:

```text
GitHub Repos view
    |
    +-- Account combo / Sign in / Sign out
    |     +-- gh auth status --json hosts      (who is signed in, which is active)
    |     +-- gh auth switch / gh auth logout  (per host + login)
    |     +-- GitHubLoginWindow -> gh auth login --hostname H --git-protocol https --web --skip-ssh-key
    |          (stdin closed => gh prints the one-time code + URL, never prompts; dialog shows code, opens browser)
    |
    +-- GitHubService.StreamAllRepositoriesAsync
          +-- gh api graphql --paginate  viewer.repositories(affiliations: OWNER, COLLABORATOR, ORGANIZATION_MEMBER)
          +-- one JSON object per line -> ParseRepositoryLine -> Progress<T> -> batched UI render
          +-- viewerPermission + owner + isArchived => CanPush / Category
```

1. **gh owns credentials.** AgentHub never sees a token; it drives `gh` non-interactively and parses
   what `gh` prints. The one-time device code is the only secret-adjacent value shown, and it is
   meant to be shown.
2. **GitHub decides push rights.** `viewerPermission` (ADMIN/MAINTAIN/WRITE => push; TRIAGE/READ =>
   clone/pull only; archived => never push) is read straight from GitHub and drives the Push button,
   the access badge and the group the repo appears in. Everyone can clone anything they can see.
3. **`gh repo list` is not "everything I can see".** Without an owner it lists only personally owned
   repos, which is why organisation-only accounts saw nothing. The GraphQL query with all
   affiliations replaces it.
4. **Stream, don't wait.** Pages arrive as NDJSON lines; the view re-renders every 25 repos / 400 ms
   into a virtualised, grouped `ListBox`. Loads are cancellable so account switches never mix lists.

## Terminal subsystem & ConPTY integration

AgentHub hosts interactive character-mode processes directly inside WPF using:
1. **Windows PseudoConsole (ConPTY):** Win32 API (`CreatePseudoConsole`, `CreateProcess` with `PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE`) handles low-level VT/ANSI translation, process lifecycle, and buffer virtualization.
2. **Synchronous anonymous pipes:** Bidirectional streaming with dedicated background reading threads to avoid deadlocks. Pseudoconsole ends of pipes are closed immediately after child process creation to allow proper EOF detection.
3. **Microsoft WebView2 + xterm.js:** Renders the terminal frontend with hardware-accelerated canvas rendering, full ANSI color palette, and dynamic resizing via `fitAddon`.
4. **Lifecycle & event idempotency:** WPF `Loaded` events fire repeatedly across tab switches and visual tree rearrangements. `EmbeddedTerminalControl` utilizes strict initialization state flags (`_isInitialized`, `_isInitializing`) and idempotent event subscriptions to guarantee zero duplicate input handlers or ghost processes.
5. **Working directory is a first-class input, not derived from repos.** A session's cwd normally comes from the pane's repository dropdown, but the Cockpit toolbar's "📂 PowerShell in Folder…" and each pane's 📂 button let the user pick any folder through the Windows folder picker. The toolbar button always opens plain PowerShell in a new (or idle) pane; the pane button launches that pane's selected shell/agent and confirms before replacing a running session. The last folder is persisted as `AppSettings.LastTerminalFolder`. Details in [MULTI_SESSION_COCKPIT.md §2.3](MULTI_SESSION_COCKPIT.md).

## Sessions that outlive AgentHub (the session host)

A pseudo-console cannot be handed to another process, so a CLI started inside AgentHub died with it. Now the console lives in a separate process, the terminal-multiplexer shape:

- **One `AgentHub.SessionHost.exe` per session.** AgentHub writes `C:\data\agenthub\sessions\<id>\session.json` (command line, folder, title, size, start time) and starts the host with the id. The host creates the pseudo-console and the process, writes its own pid and the CLI's into the record, keeps a 2 MB `ReplayBuffer` of output, and serves the pipe `\\.\pipe\agenthub-session-<id>`. It lives exactly as long as the CLI: on exit it records the exit code, saves the buffer as `replay.bin`, tells an attached client, and stops. One crash takes one session; hosts share nothing.
- **Protocol** (`AgentHub.Hosting.SessionFrame`): length-prefixed frames, one type byte and a little-endian 32-bit length. Client → host: `Hello` (protocol version, client pid, and the stream offset the client already shows, -1 for none), `Input`, `Resize`, `Kill`, `Detach`. Host → client: `Welcome` (version, pid, running, exit code, size, the offset the session's output has reached, and the offset the replay starts at) or `Refused`, then `Replay` (everything after the client's offset when the ring still holds it, else the whole ring trimmed to a UTF-8 character boundary), then `Output` frames and one `Exited`. Snapshot and hand-over happen under the host's output lock, so a reattaching client misses and repeats nothing. The offset fields were added at the end of `Hello` and `Welcome` without a version bump: a short payload reads as "unknown", so a host from the first build still serves a newer AgentHub. One client at a time; a second AgentHub connecting while one is attached times out and treats the session as busy.
- **Exact restore.** Replaying raw output into a fresh terminal only reproduces the screen when the stream is complete and the geometry matches; a 2 MB ring of a TUI's redraws usually starts mid-frame. So on close each pane saves its terminal exactly as shown (`screen.json`: the xterm.js buffer serialised by the serialize addon, with scrollback, colours and cursor, plus the size and the output offset it stands at, which `EmbeddedTerminalControl` tracks on the UI thread as pieces are posted to the page). `MainWindow.OnClosing` holds the close for up to two seconds while the pages answer, then `OnClosed` detaches. On attach the pane sends that offset in `Hello`; when the host's replay starts exactly there and the sizes match, the page is reset, sized as the session's console is, given the saved screen and then only the output since (the `restore` message in `terminal.html`; replies the terminal would send to old queries in that output are dropped, and fitting waits until it is all in), so nothing is drawn twice or in the wrong place. Otherwise the ring is replayed at the console's size and the console is made to repaint everything: by the ordinary `Resize` when the pane's size differs, or by a one-row resize and back when it does not. A session that ended while AgentHub was closed gets the same treatment from the saved screen and the tail of `replay.bin` (the record's `ReplayStart` says where that file begins).
- **In AgentHub**, `ITerminalSession` sits between `EmbeddedTerminalControl` and the process: `HostedSession` (the pipe client; `Detach` releases without ending, `Kill` ends) and `LocalSession` (the old in-process `ConPtySession`, used when the host executable is missing or fails to start; the pane says so). `SessionHostService` starts and attaches hosts and lists live ones (`Process.GetProcessById` + process name check on each record).
- **Closing AgentHub detaches; only explicit actions kill.** `MainWindow.OnClosed` saves the pane layout and detaches every pane. A pane's ✕ (confirmed when a session runs), **Stop**, **Relaunch** (confirmed) and **■ Stop all** (confirmed) send `Kill`. AgentHub never ends a host it did not start in this run without asking.
- **Reattach on start** (`MainWindow.RestorePanes`): one pane per `AppSettings.PaneLayout` entry; a live host → attach and restore (the context badge and last prompt come back on their own, since the record keeps the transcript path and the tracker is started with the recorded start time); a dead host → the record's exit code and its last screen are shown and the launcher opens on the same folder and CLI pointing at the transcript (the launcher hides the terminal while open); no session → the launcher on the saved folder and CLI. Live hosts the layout does not mention get panes too, so a lost layout never hides a running session. A fresh launch through the host also sends the pane's size once attached, since the pane may have been resized while the host was starting.
- **Live publish safety.** The host executable ships beside `AgentHub.exe` (a project reference) but runs from `C:\data\agenthub\host\<hash of its own dll>\`, copied on first use. A publish over the live folder never touches a running host, and an old host keeps its old code while a newer AgentHub attaches; the `Hello`/`Welcome` version field lets a mismatch refuse politely.

Tests: the framing (including the first build's shorter `Hello` and `Welcome`), the ring buffer (slices from an offset) and the record store (records, screen snapshots) are pure (`SessionFrameTests`, `ReplayBufferTests`, `SessionStoreTests`); `SessionHostLiveTests` runs the real host with PowerShell in a folder whose path has spaces, attaches, types, detaches, reattaches from its offset and gets only the delta, resizes and sees the shell report the new width, reattaches without an offset and gets the whole ring, exits, and checks the record and replay on disk.

## Moving to another computer (`Services/Move`)

Everything AgentHub reads lives in plain folders on one computer, and Claude Code files sessions under the encoded working directory (`C--Users-<name>-...`), so a straight copy only works when the username and folders match. `MoveWindow` (⚙ Settings → Move to another computer) packs and unpacks one zip:

- **`MoveLocations`**: the item list and where each item lives on a computer, from the same settings and environment overrides the rest of AgentHub uses (`InstructionFiles.ClaudeHome`, `HistoryArchiveDirectory`, `RunStore`, `PaneOrchestrator.DefaultSessionsRoot`, `WorkflowCatalogue.DefaultOwnFolder`, `TimelineReview.ReportRoot`).
- **`MoveExporter`**: lists each item's files and writes `items/<key>/<relative path>` plus `manifest.json` (format version, source computer, user profile, every item's folder, repositories, MCP server names). The zip is written as `.partial` and renamed when complete. Sign-ins and keys are left out by name at any depth. CLI machine state (caches, telemetry, shell snapshots, live sessions, policy files) is left out by top-level name. The history archive contributes only what the live folder no longer covers: transcripts only grow, so a live file at least as long covers its archived copy. Files are read shared and only up to their length at open, since a CLI may be writing them.
- **`PathMapper`**: rewrites old paths to new ones in three spellings (JSON-escaped, plain, forward slash), whole folders only, longest first. Placeholders keep one mapping's output away from a shorter mapping. It also renames encoded project folders. Text files are streamed line by line, because transcripts reach hundreds of megabytes. Folder names past 200 characters (Claude Code's hashed form) keep their hash and only the leading part is renamed; AgentHub's History still matches them by prefix.
- **`MoveImporter`**: each entry is unpacked (paths rewritten) to `imports\<time>\staging` and then compared. Missing → moved in. Identical → dropped. A transcript whose start agrees with this computer's copy → the longer one wins. Anything else → `conflicts\`, listed, never overwritten. Zip entries that leave their folder, and sign-in files, are refused. `UseImportedCopy` moves this computer's copy to `replaced\` first.
- **`SettingsImport`**: the running AgentHub saves settings.json on exit, so an import leaves `settings.import-pending.json` and `SettingsService.LoadAsync` merges it at the next start. The package's settings are used, with this computer's repositories and panes added, its archive and session folders kept, and imported panes' session ids cleared. The settings from before the merge are backed up and the pending file is renamed so it merges once. **↻ Restart AgentHub** starts a new copy with `--after-exit <pid>`, which waits for this one to finish saving.

Tests: `MovePackageTests`: path spellings and boundaries, no double mapping, encoded folder names, streaming across buffer edges, secrets and machine state left out, archive-only selection, a cancelled export leaving nothing, a round trip to another user (folders renamed, contents rewritten, settings pending, missing repositories), the never-overwrite rules, zip-slip and sign-in entries refused, newer formats refused, and the settings merge, including through `SettingsService`. `tests/ui/move-computer.ps1` drives the window on a test AgentHub with small made-up folders (never the real sessions): computer A packs, computer B (one file already there and different, one session only begun) unpacks, and a restart merges the settings. Run once against this computer's real data (2.7 GB packed to 1.1 GB in about 5 minutes; unpacking onto the same computer wrote nothing over).

## Repository story (`Services/Story`)

A one-sentence-per-message account of what the owner did, per repository, beside the Timeline's facts (sessions, commits, branches). The Timeline says what happened in git; the story says what the owner was asking for.

- **`StoryService`** starts with the main window and runs every 20 seconds until it closes. It lists Claude Code and Codex transcripts written in the last 30 minutes (every project folder, today's and yesterday's Codex days), so sessions outside the Cockpit count too. Per transcript it keeps a byte offset, the end of the latest reply and how many messages after the offset are written up (`state.json`), reads only the new lines with `SessionHistoryReader.ReadEntries`, and keeps the owner's prompts (`StoryWriter.IsOwnerMessage`; not `[AGENTHUB]`, `!` shell, image notes, housekeeping slash commands; not text an orchestrator sent, which `MainWindow.Story.cs` collects from each `PaneOrchestrator.Conversation`). A message younger than five seconds waits a pass, so an orchestrator's message is noted before it is judged. A transcript first seen whose session began before the story keeper's first start is followed from its end, with the last reply read from its final 256 KB. AgentHub's own folders and temporary folders are skipped. A `story.lock` opened without sharing makes one AgentHub the writer; another skips each pass until it can take the lock.
- **`StoryWriter`** builds a bounded request (eight messages at most, 1,200 characters of each, the last 600 characters of the reply before a message under 200 characters, the last four sentences of this session's story or, for a new session, of the repository's) and asks `ClaudePrint` with a JSON schema for `{sentences: [{n, sentence}]}`, on `storyModel` (haiku). An empty sentence means the message carried nothing.
- **`StoryStore`** keys a story by the normalised `origin` URL (host and path, lower case, no scheme, user or `.git`), else the main working tree's path, so worktrees and clones share one file: `<repo-name>-<sha256 8>.ndjson`, appended through `SharedFile`. `GitFolder` reads the git directory, common directory, main root, branch and origin from the `.git` files without running git (`WorldService` uses it too).
- **Failure:** a model call that fails (signed out, usage limit, timeout) leaves the offset where it was and backs off five minutes; batches already written are counted in `Done`, so a retry writes nothing twice. State is replaced through `SharedFile`, because antivirus holds a fresh file for a moment.
- **Timeline:** `TimelineWindow` reads `StoryStore.BySession(scope.Root)` with each refresh (its signature includes the story counts) and puts the last three sentences under each session card's header, the rest under **Story** in the expanded card. Sessions are matched by transcript file name, which archived copies share.
- **Move:** the `story` item packs the `.ndjson` stories only, not `state.json`, whose offsets belong to this computer's transcripts.

Tests: `StoryWriterTests` (which messages count, the short-message reply rule, the request's bound with huge pastes, story-so-far choice, reply mapping, remote spellings) and `StoryServiceTests` (worktrees share a story; two sessions in parallel write their own lines, with their own continuity; restart without duplicates; a new session gets the repository's story; a failed call loses and doubles nothing; orchestrator and housekeeping messages left out; sessions begun earlier followed from their end; one writer at a time). Live, opt-in: `Live_haiku_writes_one_plain_sentence_per_message` (`AGENTHUB_LIVE_REVIEW=1`) and `Live_the_story_keeper_writes_up_this_computers_live_sessions` (`AGENTHUB_LIVE_STORY=1`, writes to `C:\data\agenthub\tests\story-real`).

## Projects (`Services/Projects`, `ProjectsWindow`)

The owner's projects and their tasks, kept by AgentHub (not in the repositories) and drawn as a column per project on one time line, the dates on the left.

- **`PlanNode`** is a project, task or sub-task: id, title, notes, `created`, `done`, `waiting` (by hand), `onHold` (postponed by hand), `waitsOn` (node ids, any project), children; a project also has `folder` and `archived`. One tree per project.
- **`PlanStates`** holds the rules of done. `Derive` gives every node with children its `done` from them (the latest child's when all are done, null otherwise); `ProjectStore.Change` runs it after every change and reading a file runs it too, so a new child or an untick carries up the tree. `Finish` ticks a node and everything open under it (earlier dates kept); `Reopen` opens a node and, down the tree, the children whose `done` equals its own (those that completed it), so earlier gold stays. `Upgrade` (on reading) gives open children of a ticked parent its date, because files from before states could tick a parent alone. **`StateMap`** works out `TaskState` (Active, Waiting, Complete) for every node of every project once per layout: complete when done; on hold when it or an ancestor has `onHold`; waiting when it or an ancestor has `waiting` or an unfinished `waitsOn` target (`Blocked`; links to deleted nodes are ignored; only the node with the link gets an arrow); else a leaf is active and a parent is active while any open child is, else waiting while any waits, else on hold. State never follows links recursively, only `IsDone`, so loops cannot hang it; `CannotLink` still refuses self, own sub-tasks, an ancestor, and a target that already needs the source (through children and links).
- **Drawing states.** `TaskPaint` holds the metallic fills (vertical gradients: gold brightest, green, purple, red dullest; active is green for a leaf, blue for a parent (8% lighter per level down, 3 levels at most), orange for a project) and the ink for each. Every box of a column is the same right edge (`ProjectRootRow.BoxLeft` / `BoxRight`), with `LaneGap` 44 beside it, where **`WaitArrows`** runs: an overlay over the virtualised list that computes each link's ends from the layout and the scroll offsets (`RootLayout.FindShown` falls back to the nearest shown ancestor for a closed box), never from the realised rows. Right end to left end towards a column on the right, left end to right end towards one on the left, round through the gap within a column (an arrow wrapping others in its column bulges `NestStep` further per level, up to `MaxNest`, so nested waits never overlap); red while it holds the task up, solid gold once either end is done (kept, so the history stays).
- **`PlanCascade`.** `ProjectsWindow.ChangeNode` notes the done ids of every project before a change; any that opened (an untick, a new child under a complete task, a reopen carried up by `Derive`) go to `ReopenWaiters`, which reopens every done node whose `waitsOn` names one (through `ProjectStore.Change`, so files are read fresh and parents follow), then repeats with what that opened, until nothing more opens. Deleted nodes are left out: links to them are ignored.
- **Dragging.** A task box (not a project) starts a WPF drag with `ProjectRootRow.DragFormat` (`project id|node id|x where it was picked up`). Sideways: the column under the mouse and the box's left edge (mouse x less the pick-up x) give the lane and level; `PlanDrops.Plan` finds the box above the landing spot in that lane (skipping the dragged subtree), its ancestor path, and takes the parent at the wanted level (clamped between the level of the next box below the spot, so a drop never jumps past the rest of a task's sub-tasks, and a sub-task of the box above). If the next box below sits at that level it becomes `DropPlan.Before`: the start is clamped between it and the sibling above, and `DropPlan.Place` puts the task just before it in the list, since siblings with the same start keep list order. Same parent: `PlanMoves.Move`; new parent in the same project: one `Change`; another project: added to the new project first, then removed from the old, then `PlanCascade` for anything that opened. The list works out the row under the mouse from the scroll offset and zoom (rows are virtualised), shows `WaitArrows.ShowDrop`, scrolls near the edges, and on drop `PlanMoves.DropTime` (the row's time ± 1 second, so it lands after or before what is there) and `PlanMoves.Move` (shift the subtree by the same amount, clamped to the parent's start, done dates kept).
- **Zoom and state filter.** `ProjectRootRow.Zoom` is inherited from the list like `Shift`; each row scales itself with a `LayoutTransform` (so the virtualised list still knows each row's height), and its date column moves back by `Shift / Zoom`. The header scales the same way and its left margin is `DateWidth × Zoom`; `WaitArrows` multiplies its layout coordinates by the zoom. Ctrl + wheel keeps the point under the mouse in place. `RootOptions.HiddenStates` leaves out projects whose `StateMap` state is hidden (never the one picked under Show; colours unchanged). Both kept in `view\view.json`.
- **`ProjectStore`** keeps one indented JSON file per project, `C:\data\agenthub\projects\<id>.json` (`AGENTHUB_PROJECTS_DIR`). It remembers each file's SHA-256; `Change(id, action)` reads the file again first when the hash differs, applies the action, and writes through a temporary file and `SharedFile.Replace`. `Refresh` (on window activation) reads only changed files and drops removed ones. `Delete` moves the file to `deleted\<id>-<time>.json`. The file name is the id, so a copied file never shadows the original. Closed rows are kept in `view\collapsed.json`, out of the project file.
- **`ProjectRoots.Build`** lays the projects out as swim lanes on one time line. Each shown project (oldest first) is a `ProjectLane` (colour, tree columns = deepest shown level + 1) holding its outline: a depth-first walk, children in `created` order (list order breaks ties), so every task is followed straight away by its own sub-tasks. Each `RootCell` carries its depth and one `GuideKind` per ancestor column (`Through` │, `Tee` ├, `Elbow` └, `None`), `ChildrenBelow`, and when closed the hidden and hidden-done counts. A cell's time is its `created`, raised to the one before it in the outline when earlier, so a column never runs backwards. Rows: each local day gets as many rows as its busiest project needs, and every project fills that day's rows from the top; a `RootRow` holds one cell per lane (null where the project has not started or has ended). Between two cells of a lane, pass cells carry the lines that reach the lower one (its guides, with `None` kept and the rest `Through`), which equals the lines leaving the upper one, so lines stay unbroken. A done node keeps its place (no tick row). Colours are counted over every project, shown or not, so a filter never changes them. `RootLayout.Find` gives a node's row and lane.
- **`RootGutter`** draws one cell: its guides, the line on down to its children, the twig to its box and the marker (project ring, task dot, done disc with tick), or, for a pass cell, only the lines passing by; its width follows the node's depth, so boxes indent like a folder tree. **`ProjectRootRow`** builds a row from a `RootRowView` (row, layout, host): the date column, then a fixed-width column per lane (`LaneWidth`: the lane's tree columns plus `BoxWidth` 290). Boxes are selected by clicking (`IProjectRowHost.Select`, double-click `Edit`); the window marks the selection in the rows on screen (`ShowSelected`) without rebuilding them. The list is a virtualising `ListBox` with no row selection, so a long history stays quick. Sideways scrolling moves the project-name header (`ProjectRootRow.Header`, in its own `ScrollViewer`) with the list, and the inherited `ProjectRootRow.Shift` moves each row's date column back by the same amount so the dates stay in view.
- **`TodoImport`** brings a folder's `TODO.md` tasks into a project by indent, skipping titles already under the same parent.
- **`RepoProjectImport`** (⬇ Repositories, `ProjectsWindow.Import.cs`): a repository's folders come from `TimelineSource.ResolveAsync` (local `git worktree list`), its sessions from `SessionHistoryReader.ListSessions` per folder with the history archive, each once by file name. A project is matched by folder (`SameFolder`), a task by `PlanNode.Session` (transcript file name) with `SessionSize`; `NeedsSummary` is true for new sessions and ones that grew, and sessions judged empty are kept in the project's `skippedSessions`. `Start` sets a new project's start (first session) and archives it after 90 quiet days. `Apply` adds or updates the task and its steps, ticking them at the session's end unless written to in the last 30 minutes (a finished session ticks all its steps, `PlanStates.Finish`); it never unticks. `RemoveOldPullRequests` drops the `Merged pull requests` group the first version made (matched by title and its note). Nothing is read from GitHub.
- **`SessionTasks`** turns a session into a task like `StoryWriter` writes sentences: `Turns` keeps the owner's messages (`StoryWriter.IsOwnerMessage`, no sub-agent prompts) each with the agent's last reply before the next message; `BuildRequest` sends at most 40 turns (the first 8 and the latest 32), 400 characters of each message and 250 of each answer (under 30 KB); `ClaudePrint` with the `{title, finished, skip, steps[{title, done}]}` schema on `storyModel`. The window runs four at a time, rebuilds every five answers, stops after three failures in a row, and ■ Stop cancels.

Tests: `ProjectRootsTests` (store round trip, a change on top of another's change, refresh, delete moves aside, unreadable file named; a column per project with its tasks beneath, same-day rows shared from the top, lines passing between a parent and its next child, child order, a done task kept in place, closing hides and counts, finding a node, archived and colours, import and re-import; rows drawn off screen in each project's colour). `PlanStatesTests` (parent complete only with all children, tick down, reopen up and only what finished with it, a new child opens a complete parent, waits by hand and by link, parent active versus dependent, links across projects and refused loops, deleted targets ignored, old files upgraded, store derives and saves links, arrow ends including a closed box). `The_window_renders_off_screen` draws the whole window to `projects-window.png`; it creates the process's WPF `Application`, so it runs only alone with `AGENTHUB_RENDER_WINDOW=1` and `AGENTHUB_RENDER_DIR`.

## Planned v0.2 session model

A session will be a durable record:

```text
Session
- id
- repo id
- worktree path
- branch
- agent id
- task title
- started/ended timestamps
- process id (while live)
- status
- handoff path
- git start/end commit
```

The session model enables real agent switching without losing the relationship between a task, branch and terminal.

## Planned worktree flow

```text
main repo
  |
  +-- task: auth-fix
       |
       +-- branch: agent/auth-fix
       +-- worktree: <AgentHub workspace>/repo/auth-fix
       +-- launch Codex
       +-- optional handoff -> Claude in SAME worktree
```

Different tasks should get different worktrees. Multiple agents should not concurrently edit the same working tree unless the user explicitly chooses to do so.

## Usage monitoring

AgentHub monitors provider rate limits without burning prompt quota or storing API keys. The
guiding principle (learned the hard way): **prefer clean structured sources over scraping redrawn
terminal frames.** Each provider is read from the cleanest signal it exposes:

```text
Cockpit usage dashboard
    |
    +-- UsagePollingBadge (user-set interval, persisted to settings.json)
    +-- Usage interval box (0.25m - 120m; Enter / focus-out applies + refreshes)
    +-- ToggleRawOutputBtn / RawOutputPanel (inspect the raw source text)
    |
    +-- UsageService (parallel collection, isolated per-provider failures)
         |
         +-- CodexUsageReader  ---- ~/.codex/sessions/**/rollout-*.jsonl (on-disk rate_limits)
         +-- ClaudeUsageReader ---- Anthropic OAuth usage endpoint (JSON)
         +-- ProcessRunner + UsageOutputParser -- agy -p /usage (non-interactive stdout)
              |
              +-- UsageSnapshot[] -> WPF display models (cards, % left bars, reset timestamps)
```

1. **Codex — on-disk rate limits (no CLI call):** Codex records the latest server-reported
   `rate_limits` block (primary = 5-hour, secondary = weekly) into its session rollout JSONL files
   as an API side effect. `CodexUsageReader` reads these directly. Because any write bumps a file's
   mtime and several sessions can be open at once, it selects the reading with the newest **recorded
   timestamp** across recent files (not the newest file mtime), and tolerates files locked by a live
   Codex session (shared read). Because Codex only writes a reading on an API call, a window whose
   `resets_at` has already passed is treated as rolled over and fully available again (shown as 100%
   left) rather than surfacing the stale pre-reset number.
2. **Claude — OAuth usage endpoint:** `ClaudeUsageReader` reads Claude's structured usage JSON
   (session/5-hour and weekly utilization + reset times) rather than driving the interactive
   `/status` TUI.
3. **Antigravity — native headless expansion:** `agy -p /usage` prints tab-separated live limits for
   Gemini and Claude/GPT models in ~1s without prompting the LLM; `UsageOutputParser` strips ANSI and
   extracts the limits.
4. **User-controlled polling:** A single refresh interval (minutes) is user-set, persisted to
   `settings.json`, and clamped to a 15-second floor / 120-minute ceiling. The badge shows the active
   terminal count and the current cadence; editing the interval box applies and refreshes immediately.
5. **Presentation:** Bars show percentage **left** (full = plenty remaining, amber ≤ 35%, red ≤ 15%),
   with human-friendly reset text (near-term windows count down; further-out ones show day + clock).
6. **Safety:** AgentHub stores no API keys or provider credentials. Every displayed value identifies
   the local source that supplied it, and parser/read failures are surfaced per-provider instead of
   being presented as a balance. Default providers are preconfigured in `settings.json` and migrated
   on launch.
