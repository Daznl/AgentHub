<p align="center">
  <img src="docs/AgentHub-icon.png" alt="AgentHub" width="128" height="128" />
</p>

<h1 align="center">AgentHub</h1>

<p align="center">
  A Windows desktop control centre for your GitHub repositories and the AI coding CLIs you run in them.
</p>

<p align="center">
  <img src="https://img.shields.io/badge/platform-Windows%2010%2F11-0078D6" alt="Windows 10/11" />
  <img src="https://img.shields.io/badge/.NET-8.0-512BD4" alt=".NET 8" />
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-green" alt="MIT" /></a>
</p>

---

AgentHub treats the **repository as the workspace** and the AI CLI as an **interchangeable tool**. Register or clone a repo once, see its Git state at a glance, pull and push with one click, then launch Codex, Claude Code or Google Antigravity in that exact working directory, either in Windows Terminal or inside AgentHub's own multi-pane terminal cockpit.

It never stores API keys or provider credentials. Authentication stays with the tools you already use: each coding CLI, the GitHub CLI and Git Credential Manager.

## Quick start

On Windows 10 (1809 or later) or Windows 11, with Git installed:

```powershell
git clone <the AgentHub repository URL>
cd AgentHub
.\bootstrap.cmd
```

The bootstrap script checks for the .NET SDK, the .NET 8 Desktop Runtime, Git and the WebView2 Runtime, offers to install any that are missing with `winget`, builds AgentHub and opens it. No Git yet? Run `winget install --id Git.Git -e` first, or download it from [git-scm.com](https://git-scm.com/download/win).

Then [install it as a taskbar app](#install-as-a-taskbar-app) so it runs from a fixed folder, and follow [First launch](#first-launch). Details and alternatives: [Requirements](#requirements) and [Getting started](#getting-started).

## Contents

- [Quick start](#quick-start)
- [Features](#features)
- [Requirements](#requirements)
- [Getting started](#getting-started)
- [Configuration](#configuration)
- [Context window badge](#context-window-badge)
- [GitHub accounts and permissions](#github-accounts-and-permissions)
- [Usage limit cards](#usage-limit-cards)
- [Handoff convention](#handoff-convention)
- [Safety choices](#safety-choices)
- [Project layout](#project-layout)
- [Development](#development)
- [Roadmap](#roadmap)
- [License](#license)

## Features

### Local repositories

- Register existing Git clones or clone new ones by HTTPS or SSH URL.
- **Scan folder for repos** searches a chosen folder two levels deep, finds every Git clone and links each one to its GitHub remote.
- Colour-coded sync badges: `✓ Up to date`, `⇣ Behind`, `⇡ Ahead`, `✎ Modified`.
- Inspector shows current branch, changed-file count, ahead/behind counts and the origin remote.
- One-click `git fetch --prune`, fast-forward `git pull` and `git push`.
- Open the repository folder in Explorer or the remote on GitHub.

### GitHub repository browser

- Sign in to GitHub from inside the app. AgentHub drives `gh auth login --web`, shows the one-time code and opens the browser. The GitHub CLI keeps the token.
- Sign in to several accounts and switch between them from a dropdown. GitHub Enterprise Server hosts are supported.
- Lists every repository the active account can see: your own, shared with you and every organisation you belong to. Results stream in page by page.
- Repos are grouped by what GitHub says you may do: your own, organisation repos you can push to, organisation repos you can only clone or pull, and archived.
- Each card shows the owner and your role (Admin, Maintain, Push or Read-only). The Push button appears only where GitHub will accept a push.
- Filter by access, visibility or sync status. Clone and register any visible repo with one click.

### Terminal cockpit

- Run up to six interactive sessions side by side inside AgentHub, powered by Windows ConPTY and xterm.js in WebView2.
- Each pane can host Codex, Claude Code, Antigravity, PowerShell or Cmd, in any registered repository or any folder you pick. An idle pane shows a three-step launcher in place of the terminal: **① Repository** (🏠 Home, your user profile folder; a browsed folder; or a registered repository; a filter box appears past 8 entries, and **📂 Browse for another folder…** picks any folder), then **② Function type** (an agent CLI or shell; with Home chosen, also each saved SSH connection and **⚙ Manage SSH connections…**), then **③ Session**. Each finished step folds to one line with **Change**. Function types without recorded sessions (PowerShell, Cmd, Antigravity, SSH) start as soon as they are picked. The terminal stays hidden at full size underneath, so a CLI started from the launcher never sees a resize.
- Draggable splitters, **➕ Add Terminal**, per-pane close buttons (closing a pane with a running session asks first, because it ends that session) and **■ Stop all** (asks, then ends every running session).
- **Sessions survive restarts.** Each session runs in its own small `AgentHub.SessionHost.exe` process that owns the console and the CLI, so closing AgentHub, updating it and opening it again leaves Claude Code (or any shell) running, a turn in flight included. On start, AgentHub brings the panes back in their saved order and reattaches each one to its session, putting the terminal back exactly as it was (each pane saves its screen, scrollback and colours on close as `screen.json`, and the host replays only what the CLI wrote since); without a saved screen (a crash) the last 2 MB of output are replayed and the CLI is made to repaint. A session that ended while AgentHub was away shows its last screen and how it ended, with the launcher open on the same folder and CLI pointing at its transcript for a resume. Only the pane's ✕, **Stop**, **Relaunch** and **■ Stop all** end sessions; closing AgentHub never does. Hosts run from `C:\data\agenthub\host\<build>\`, a copy of the host keyed by its own bytes, so publishing a new AgentHub over the old one never touches a running session; records, replays, saved screens and logs sit under `C:\data\agenthub\sessions\<id>\` (`session.json`, `replay.bin`, `screen.json`, `host.log`). If the host cannot start, the session runs inside AgentHub as before and the pane says so. Off switch: `sessionsOutliveAgentHub` in settings.
- **Pane header.** The title row names the repository or folder. With no session the row below holds **📁 Repo context**, **🌳** (timeline), **🕘**, move and close; after a session ends, **New session** reopens the launcher over its output (**← Back to the last session's output** closes it again). While a session runs it slims down to the context badge, **📂** (opens the session's folder in Explorer), **Relaunch** (asks, then starts a fresh session of the same CLI in the same folder), **📁 Repo context**, **🌳**, move and close. Both layouts are the same height, so starting a session never resizes the terminal under the CLI's first screen.
- **Working and waiting indicators.** A pane running a coding CLI breathes blue while the CLI is producing output. When the CLI goes quiet, or rings the terminal bell, the pane pulses amber with a **⏳ WAITING FOR YOU** badge until you type. If AgentHub is in the background, the taskbar button flashes. Plain shells are never tracked.
- **SSH.** Save connections with the **🔐 SSH** header button: an optional name plus `user@host` or `user@host:port`. In a pane's launcher, choose **🏠 Home** and the saved connections appear under **② Function type**; picking one connects straight away. The session runs your own OpenSSH client inside PowerShell, so `exit` drops you back to a local prompt. AgentHub stores only the address; passwords and keys stay with `ssh`.
- **Copy and paste.** Select text and press **Ctrl+C** or **Ctrl+Shift+C** to copy (a short *Copied* note confirms it), **Ctrl+Shift+V** to paste, or right-click a pane for **Copy** / **Paste**. Right-click itself only opens that menu: it never pastes and is not passed to the program running in the pane. With nothing selected, **Ctrl+C** still interrupts the running command. Claude Code turns mouse tracking on and draws its own selection: drag in it and it copies on release (its *Copy on select* setting), which reaches the clipboard through OSC 52; hold **Shift** while dragging to use the terminal's own selection instead. Programs can write the clipboard this way, never read it. If another program keeps the clipboard locked, the copy is retried and a note says when it still failed.
- **Quick phrases.** The right-click menu also lists prompts you send often ("Can you commit, document everything you have done this session and then handoff", "Read the handoff and continue", "Yes, merge and deploy", …). Picking one types it into the session and presses Enter. Edit, reorder or empty the list in `QuickPhrases` in settings.json (⚙ Settings › 📝 Edit settings.json), then restart AgentHub.
- Launch an agent into a specific pane straight from a repository card, or into a new Windows Terminal tab.
- **Past sessions on this computer.** Launcher step **① Repository** lists, under the repositories, every other folder where Claude Code or Codex sessions ran, newest first, with how many sessions and when the last one was (the newest 8; **Show all N folders…** or the filter for the rest). So a fresh install shows the work you already have without registering anything: pick a folder and continue any of its sessions, and its **🌳** timeline and **🕘** history work as for a repository. The folders come from the transcripts on this computer (Claude Code and Codex keep them locally; there is no copy in your Claude account to fetch), plus AgentHub's history archive, and each session's folder is the one the CLI recorded. Left out: folders that no longer exist, Home and registered repositories (already listed), scratch folders under AppData or the temp folder, and AgentHub's own working folders under `C:\data\agenthub` (orchestrators, helpers, reviews, tests), except task worktrees in `C:\data\agenthub\worktrees`. The list is read at start and every 5 minutes.
- **Continue earlier sessions.** For Claude Code or Codex, launcher step **③ Session** offers **➕ New session** or any earlier session recorded for that folder (newest 30, titled, with time and length). Picking one runs the CLI's own resume (`claude --resume <id>`, `codex resume <id>`) in the pane. Sessions only left in the history archive are copied back first so the CLI can find them. A resumed pane's context badge and last prompt follow that exact session.
- **Context files.** **📄 Context** in the header opens the user-wide instruction file of each CLI in tabs: Claude Code `~/.claude/CLAUDE.md` (or `CLAUDE_CONFIG_DIR`), Codex `~/.codex/AGENTS.md` (or `AGENTS.override.md` when present, or `CODEX_HOME`), Gemini / Antigravity `~/.gemini/GEMINI.md`. **📁 Repo context**, in each pane header, opens the files at the root of the pane's folder (where its session runs, else the launcher's chosen location): `CLAUDE.md`, `AGENTS.md`, `GEMINI.md`, plus `.claude\CLAUDE.md` and `CLAUDE.local.md` when present, starting on the pane's CLI's file. Edit freely and **Save** (Ctrl+S) to write the real file; saving a missing file creates it. Line endings and byte order mark are kept, and the write is atomic. If the file changed elsewhere since it was opened, an untouched editor reloads it; with unsaved edits, Save asks whether to replace it, reload it, or keep editing.
- **To do list.** **✅ To do** in each pane header opens that folder's to-do list: the Markdown task file at its root (`TODO.md`, else `TASKS.md`; created on the first save when none exists). **✅ To do** in the main header opens the general list, not tied to a repository: `TODO.md` in your home folder (the same list a 🏠 Home pane shows). Tick tasks, edit their text, add one at the bottom (Enter) or remove one, and move tasks with **▲ ▼** to set the priority, the top one being next. Only task lines (`- [ ]` / `- [x]`) are touched: headings and notes are written back as they were, and a file changed elsewhere (Claude Code, say) is never replaced without asking.
- **Review context files.** **✨ Review** in the context window sends the editor's text (unsaved edits included) to Claude Code in print mode (`claude -p`) on your own Claude login, so no API key is needed; each review counts against your Claude usage. Every tool is turned off, MCP servers are not loaded, your own settings and `CLAUDE.md` are not loaded (so your personal rules do not leak into a repository's file), no session is saved, and it runs in the empty folder `C:\data\agenthub\review`, so it can only read the text it is sent. It suggests removing contradictions and duplicates, making vague rules specific, and tightening wording, keeping your intent. Claude Code replies with targeted edits in a fixed JSON shape (`--json-schema`), each naming only the first and last line of the passage it replaces, so long passages cost little to condense; a small file takes well under a minute, a 90 KB one about three (time limit 10 minutes, shown as it runs). The result gives an overall verdict, then each change with its reason and its removed / added lines, with its own **Apply** box; edits whose lines cannot be found once in the file are listed and left out; **Apply** puts the ticked changes into the editor, and nothing is written until you **Save**. The editor is read-only while a review runs; **■ Cancel review** stops it. The Claude Code command comes from the enabled Claude Code agent in Settings, else `claude`. Lines an edit keeps as they are are not shown as removed and re-added, so an addition shows as added lines only; after **Apply** the editor selects the first applied change and scrolls to it.
- **Context helper.** The pixel-art crab at the top right of the context window (global and repo) is the helper's button, as the same crab is in the main window: a click (or Tab to it, then Enter or Space) opens a side panel, and the crab glows and stays home while it is open; the crab again or the panel's **✕** closes it. The helper knows it is in the context window and which file is being edited (user-wide or the repository's, with the editor's current text), so its job is building that file up and fixing it. Type what you want added or changed in plain words (Enter sends, Shift+Enter is a new line; three example requests fill the box with a click) and press **Suggest**. Claude Code, run exactly as Review runs it (print mode, tools and your own settings off, no API key), turns the request into rules in the file's style, puts them in the section where they belong, extends an existing rule rather than duplicating it, and says so in a short reply in the panel. The edits appear on the left with **Apply** boxes, as a Review's do; **Apply** puts the ticked ones into the editor and nothing is written until **Save**. An unclear request gets no edits and a reply saying what to ask instead. One request or review runs at a time, a new request waits until the shown suggestions are applied or discarded, and **■ Cancel** stops a running one. The window widens by the panel's width while it is open.
- **AgentHub helper.** The pixel-art crab at the top right of the main window header is the helper's button: a click (or Tab to it, then Enter or Space) opens the **AgentHub helper** pane to the right of the terminals, in every view. The crab hops and waves, glows orange while the pane is open, and stays at home beside the buttons instead of wandering; between outings it also pulls a face now and then (a wink, a laugh, heart eyes, sunglasses, a pirate hat, a crown…), is dizzy for a moment after a roll, and puts on a party hat and dances when work it was busy with (a Timeline review) finishes; the crab again or the pane's **✕** closes it. Ask how to do anything in AgentHub, or what something on screen means, in plain words (Enter asks, Shift+Enter is a new line; four example questions and, after each answer, up to three follow-up questions ask themselves with a click). It answers only about AgentHub: anything else gets a one-line pointer to a Claude Code session in a pane. It knows the app from this README and `docs/*.md`, packed into the build so answers match the installed version, plus a short summary of what is on screen (the view, each pane's title, CLI, folder and whether a session runs, the number of repositories, the settings file); never file contents. It runs Claude Code exactly as Review does (print mode, tools and your own settings off, no API key; each question counts against your Claude usage, and sends about 30,000 tokens of documentation, so an answer takes 10 to 20 seconds). The last ten turns go with each question so follow-ups make sense; **New chat** forgets them, and nothing is saved when AgentHub closes. It cannot click or change anything.

### Session history

- **🕘 History** in the header opens a window listing every Claude Code and Codex session per repository (plus Home and any folder opened from a pane), newest first, with the CLI's generated title, start time, duration and size.
- Under **Past sessions on this computer** it lists the other folders with sessions (the same as the launcher's, plus folders since deleted, marked *folder deleted*: their sessions can still be read). A folder that is a Git repository offers **➕ Add to repositories**, which adds it to AgentHub's list.
- Pick a session to see its full history in order: every prompt you typed, every reply, the agent's visible thinking, each tool call with its input and each tool result (errors in red), plus slash commands, interrupts and compaction.
- Filter by kind with the chips, search the session, expand long tool output, and export what is shown as Markdown. **📄 Transcript file** shows the underlying file in Explorer.
- The open session is followed live: new messages append as the agent writes them, and the view follows the bottom unless you have scrolled up (**↓ Latest** jumps back).
- Each Cockpit pane's **🕘** button opens straight to that pane's session.
- Read from the transcripts the CLIs already write (`~/.claude/projects`, `~/.codex/sessions`), so sessions started outside AgentHub appear too and nothing is scraped from the terminal. Antigravity is not covered yet. Sessions from another computer are not included: the CLIs keep them on the computer they ran on. To bring them over, use [Move to another computer](#move-to-another-computer).
- **Permanent archive.** While AgentHub runs it copies every transcript (including sub-agent transcripts and saved tool output) into `C:\data\agenthub\history` at startup and every minute, appending only new bytes. Nothing is ever deleted from the archive; a transcript that was rewritten keeps its old copy as `*.superseded-<time>.jsonl`. Sessions the CLI has since deleted still appear in History, marked **archived**. Change the folder with `HistoryArchiveDirectory` or turn it off with `HistoryArchiveEnabled` in settings. Keep it outside OneDrive and Git: it can reach gigabytes and holds everything the agents saw. Claude Code still deletes its own copies after `cleanupPeriodDays` (default 30); raising that in `~/.claude/settings.json` also covers time when AgentHub is not running.

### Move to another computer

**⚙ Settings → 📦 Move to another computer…** packs everything AgentHub works from into one zip, and unpacks it in AgentHub on the other computer. Send the zip to yourself over OneDrive or Teams.

- **📦 Pack this computer** lists what goes in, with sizes; untick what you do not want:
  - AgentHub's settings (repositories, agents, usage cards, pane layout)
  - Claude Code sessions (`~/.claude/projects`, with each project's memory), and sessions only AgentHub's history archive still has
  - Claude Code setup: `CLAUDE.md`, settings, skills, plugins, plans, prompt history, file checkpoints
  - Codex setup and sessions
  - the general to-do list (`TODO.md` in your home folder)
  - own workflows, template runs, pane orchestrators, Timeline reviews and repository stories

  The zip goes to `C:\data\agenthub\exports\` unless you choose another place.
- **Never packed:** sign-ins and keys (`.credentials.json`, Codex `auth.json`, `*.pem`/`*.key`), Claude Code's MCP server settings (they can hold keys; their names are listed so you can add them again), caches, and running sessions.
- **Keep the zip private.** Transcripts hold every prompt and reply and the output of every command and file read.
- **📥 Unpack a package** shows where the zip came from and what is in it.
  - **Paths are rewritten.** When your username or a folder differs, paths are changed in file contents and in Claude Code's session folder names (`C--Users-<name>-...`), so History, Resume and Context find the sessions. The folder pairs are shown and can be edited.
  - **Nothing is overwritten.** Files this computer lacks are written and identical ones are left alone. A session this computer has only the start of is completed. Any other difference keeps this computer's copy and sets the imported one aside in `C:\data\agenthub\imports\<time>\conflicts\`, each with **Use the imported copy**, which first moves this computer's copy to `replaced\`.
  - **AgentHub's own settings** are merged when AgentHub next starts (**↻ Restart AgentHub**; sessions keep running). The package's repositories and panes are added to this computer's. Panes from the other computer open on their folder with the resume offer. The settings from before the merge are kept as `settings.before-import-<time>.json`.
  - **Missing repositories** are listed with **Clone**.
  - A report (`import-report.md`) lists everything.
- `AgentHub.exe --move <package.zip>` opens the unpack side with that package.

### Projects

**🌳 Projects** in the main header is every project's to-do list in one window, drawn as a tree with the dates on the left.

- **Each project has its own column**, side by side, oldest project on the left, its name and open and done counts over it (click the name to select the project). Its tasks go down beneath it, each directly under its parent with its sub-tasks right below, indented like a folder tree, with no limit on depth; lines run from a parent down to each child (├, └ for the last), so no project or task crosses another. Scroll sideways for more projects; the dates stay in view.
- **Dates run down the left**, one time line for every column: each box sits on the row of the day it started (a faint rule marks each new day), so reading across shows what each project was doing at the same time. Projects busy on the same day share its rows. Oldest at the top, the latest work at the bottom (**⤓ Now** scrolls there). A box never sits above the one before it in its column: one started earlier than that waits beside the date of the one before.
- **🕒 Time line: on / off** turns the dates off: every project's tasks are then packed from the top row, one box a row, so a new project or a late start never pushes the others down. The date column and **⤓ Now** go; dragging still changes a task's start, taken from its own column. Kept between openings.
- **Each project has its own colour**, the Timeline's branch colours in the order the projects were started, on its lines and box edges.
- **▾ / ▸** closes or opens a box: what is under it hides; hover ▸ for how many, and how many are done. **⊟ Close all** leaves one box per project. Closed boxes are remembered.
- **Mark a box done** with Space, right-click › **Done**, or **Done** in the panel; the same again opens it. **Click a box** to select it (an accent edge); **＋** on a box (or **＋ Add a task** in the panel) adds a new task under it and selects it, so the panel shows the new task with its name ready to type over; selecting a box also makes the field at the bottom add under it (Enter adds, and adds again); with nothing selected (**➕ New project**) it starts a new project.
- **The panel on the right** changes the selected box: name, notes, start and done dates (type `yyyy-MM-dd HH:mm`, so old work can be entered with its real dates), and for a project its folder, **Import TODO.md** (the folder's to-do file, indented tasks as sub-tasks; a second import adds only new ones) and **Archived**. **Show** picks active projects, all of them (archived too) or one.
- **Tasks are boxes on the tree**, edged in their project's colour, with only the title, **＋** and ▾ / ▸: no tick box, done date or wait label, the fill says it all. Hover for when it started and finished and what it waits on; a done box stays in its place.
- **Each box is filled with its state**, a little metallic (only the project's own box has an edge in its colour; the lines beside its tasks carry the colour down): **green** active (can be worked on; **blue** for an active task with sub-tasks, a little lighter each level down, **orange** for an active project), **red** dependent (waiting), **purple** on hold (postponed), **gold** complete. Gold is the shiniest, so a year of finished work scrolls past as a sea of gold, and the bottom shows what is still to do and what waits. Only a box without sub-tasks is set by hand; a task with sub-tasks takes its state from them, at every level: complete when all of them are (done when the last one was), active while any open one can move, else dependent while any waits, else on hold. A task that waits makes everything under it red too (the arrow stays on the task alone). Ticking it ticks everything open under it; unticking it opens the sub-tasks that finished with it (earlier ones stay gold) and every task above it. A new sub-task under a complete task opens it again; to keep finished work gold, start a new task beside it instead. A project is coloured the same way from its tasks (a dot by its name too), orange while active.
- **Waiting.** Select a box and press **W** (or right-click › **Waits on…**, or **⇠ Waits on…** in the panel), then click the task it waits on, in any project: it turns red, with an arrow to that task, until that one is complete; then it turns green by itself and the arrow turns gold. Opening a task again (unticking it, or a new sub-task under it) opens every finished task that waited on it, and so on down the chain, across projects: they turn red, and the status line names them. Arrows stay after either end is ticked, so the history of what waited on what stays. **Waiting on something else** (right-click or the panel) makes it red for a reason the tree does not name, until you clear it. The panel lists its links, each with ✕ to remove it; **Stop waiting** removes them all. An arrow to or from a closed box goes to that box. Within a column, an arrow that spans others (a task waiting past sub-tasks that wait on each other) runs further out, so they never overlap. A task cannot wait on itself, its own sub-tasks, a task it is part of, or one that already waits on it.
- **On hold.** Press **H** on a selected box (or right-click › **On hold**, or **On hold (postponed)** in the panel) to postpone it: it turns purple, with everything open under it, until you take it off hold the same way. Ticking it still makes it gold.
- **Drag a task up or down** its column to move it on the time line: a dashed line shows where it lands, with the start it would get, and the list scrolls when you drag near its top or bottom edge. Dropped on a row it starts at that row's time (just after what is there when dragged down, just before when dragged up), never before the task or project it is part of; its sub-tasks move by the same amount, done dates stay. **Sideways sets its level**, like an outline: drag right to make it a sub-task of the box above where it lands, left to lift it out to the level of a task above (up to a task of the project), but never further left than the box just below the line: in the middle of a task's sub-tasks it stays one of them, landing exactly at the line in order (sub-tasks that start together swap places too), and lifting out is done below the last of them; the dashed line indents to the level and names where it goes ("under …" or "in …"). Drag it into another project's column to move it, with everything under it, to that project (links between tasks stay). A task never goes inside itself. Projects do not drag: their start sets their column and colour; change it in the panel.
- **Zoom out** to see more of the year at once: Ctrl + mouse wheel (it zooms around the mouse), the **−** / **+** buttons, or Ctrl + − / Ctrl + +; click the percentage or press Ctrl + 0 for full size. From 20% (a year of boxes as bands of colour) to 150%.
- **States ▾** picks which projects show by their state: untick **Projects on hold** to hide every project on hold, and so on for active, dependent and complete. The button says how many states show. **Active projects** (under **Show**) also leaves out projects on hold, since on hold is not active; **All projects** shows them. Picking one project under **Show** shows it whatever its state. Zoom and these choices are kept between openings (`view\view.json` beside the projects).
- **⬇ Repositories** makes a project for every registered repository (📁 Local Repos), tied to it by its folder, and a task for every Claude Code and Codex session that ran in it (its worktrees too, archived sessions included). Claude Code (`storyModel`, haiku; your login, no tools) reads your messages with the start of the agent's last answer to each, never the whole transcript, and writes the task: what the session set out to do, with up to six steps as sub-tasks. A task runs from the session's start and is ticked at its end when its aim was reached; steps the answers show done are ticked too; a session written to in the last 30 minutes stays open. Git and GitHub housekeeping is left out. The project starts at its first session and is archived when the last one is 90 days old; its `TODO.md` tasks come too. It asks first, saying how many sessions it will summarise (about six seconds each, four at a time); the window stays usable, **■ Stop** keeps what is done, and pressing it again does only new sessions and sessions that grew. It never unticks, and a project already there keeps its name, dates and archived state. Nothing is read from GitHub; pull request groups an earlier version made are removed.
- Keys on the list: ↑ / ↓ move to the box above or below in the same project, Space ticks, W starts a wait (Esc cancels), H puts on or takes off hold, Delete deletes (asks first), ← / → close and open, Enter goes to the add field, F2 or a double-click renames. The details panel starts closed, giving the tree the full width; clicking a box, F2 or adding a task or project opens it, and ✕, Esc or Enter in the Name box (which saves it) close it again.
- Saved as you go: one file per project, `C:\data\agenthub\projects\<id>.json` (`AGENTHUB_PROJECTS_DIR` moves it). A file changed elsewhere (another AgentHub, a hand edit) is read again before a change, so neither is lost. Deleting a project moves its file to `deleted\`. The move package carries the folder.
- The ✅ **To do** windows (a folder's `TODO.md`, which Claude Code reads) stay as they were; a project only imports from them.

### Project timeline

- **🌳** in a pane header opens the timeline of that pane's repository: the story of the project from its first commit or session to now, one window per repository, beside the Cockpit. The scope is the whole Git repository including every worktree (`git worktree list`), so sessions that ran in a worktree beside the main folder are included; outside Git it is the one folder.
- Three verticals, top to bottom in time. On the left, the tree; in the middle, **what happened**: a **Start** row (the first commit, or the first session) and a card for every Claude Code and Codex session (title, times, duration, CLI, **LIVE** when written to in the last three minutes, how many commits it made); on the right, **what landed in Git**: the commits, level with the session that made them, and a card for each same-day run of commits made outside any session (by hand, on GitHub, from another machine). A commits card shows its first three commits (time, hash, subject, branch when the card spans several) and expands for the rest.
- The tree is the repository's branch graph. The trunk is `main` (or `master`), read from both the local and the remote tip so a stale local `main` does not hide newer work. Every other branch is a lane: it forks off at its first commit or session and curves back into the trunk at the row holding the commit that merged it. A branch started from another branch forks from that branch's lane rather than the trunk, and a branch started at the tip of a branch that was never merged carries its lane on in the same column and colour, so stacked work (one branch continuing the last, nothing merged yet) reads as one stream that leaves the trunk once. Branches deleted after merging are recovered from the merge commit's second parent and named from the merge subject ("Merge pull request #82 from …/feat/map-points"). A branch brought in by a squash merge (GitHub's "Squash and merge", which leaves no merge commit) curves back at the squash commit: AgentHub learns which commit that was from the pull requests (`gh pr list`, read when the window opens and on Refresh) and, for branches no pull request names, by matching the branch's change (files and line counts) against trunk commits whose subject ends in "(#N)"; such a branch is marked **squash-merged**. A branch never merged stays open and is marked **not merged**; its lane stops at its last commit. A branch's local and remote tips are one lane. History that shares no ancestor with the trunk, another repository brought in whole, is an **imported history** lane: it starts on its own instead of forking, curves in at the commit that joined it, and its cards say the commits were made elsewhere (their sessions ran in that repository's folder and are not in this timeline). The project's own history is the one the trunk's first-parent line starts from; when that is only a placeholder such as GitHub's one-commit "Initial commit", the project is what the first merge on the trunk brought into it, and the placeholder stays on the trunk. A session sits on the lane of the branch it committed to (a session that merged its own branch stays on that branch's lane and closes it); a session with no commits sits on the trunk with a hollow node, since nothing ties it to a branch. Each branch gets the next colour of a twelve-colour palette in order of appearance, so two branches that use the same column one after the other still look different (a branch carrying another on keeps its colour); sessions on different branches sit side by side. The header counts the branches not yet merged and, when the repository has a remote, the local branches not yet pushed; a card on such a branch says **not merged** or **not pushed**.
- A commit belongs to the session that made it. Candidates are the sessions that were open at the time (from two minutes before the first entry to five minutes after the last) and wrote something to their transcript within four minutes of the commit, so a session left open for days only counts while it is doing something. With several candidates, the one whose transcript names the commit's hash wins, else the one whose transcript holds the commit's subject line in the minutes before it (the `git commit` it ran). A commit made while no session was active, by hand or on GitHub, goes in an "outside sessions" card.
- Point at a lane in the tree to light that branch: its lane goes bold in every row, its session and commit cards are framed in the lane colour and everything else fades, and the status line gives its session and commit counts and whether it was merged. Click the lane to keep it lit while you scroll; click empty space, another lane or press Escape to clear.
- **The story.** Under its header, each session card shows the last three sentences of the repository's story for that session (below): one sentence per message you sent, in italics, written while you work. Point at a sentence for the message it came from and, with worktrees, the folder and branch. A longer story is listed in full under **Story** when the card is expanded.
- Click a session card to expand it: the prompts you typed (read from the transcript on first expansion) and **🕘 Open in History** for the full transcript. The window re-reads git and the transcripts every 20 seconds while open and keeps what you expanded. Nothing here calls a model; it is built from `git log --branches --remotes`, `git for-each-ref` and the CLIs' own transcript files (including AgentHub's archive). Stashes and tags are left out.
- **Timeline helper.** The pixel-art crab beside **↻ Refresh** is the helper's button, as the same crab is in the main and Context windows: a click (or Tab to it, then Enter or Space) opens the **Timeline helper** pane to the right of the tree, and the crab glows while it is open; the crab again or the pane's **✕** closes it. At the top of the pane sit the two reviews below, **✨ You & Claude** and **✨ GitHub cycle**, each a card that starts it (and reads **■ Cancel** while it runs); under them a conversation that explains the timeline: ask how to read the tree, the lanes or the cards, or what the reviews look at (Enter asks, Shift+Enter is a new line; four example questions ask themselves with a click). It is the AgentHub helper (above) told where it is, so it answers from this README and the docs plus the repository, the counts and the reviews' state, and only about AgentHub. The window widens by the pane while it is open. While a review runs the crab paces the header and pinches, and the pane says when the review started and, when it is done, its score, findings and rules; the status line at the bottom shows the stage and time.
- **Two reviews** ask Claude Code how the project was built and what to do differently, judged against IGO's engineering standards and build pipeline. Each is started from the Timeline helper, has its own digest and its own panel beside the tree (one above the other when both are open); one runs at a time. The reports column widens the window as far as the screen allows; when there is no room for the tree, the helper and a report, the report takes the helper's place and the crab reopens the helper with its conversation kept. Both run `claude -p` with tools and your own settings off on your Claude login, no API key, and send a condensed digest, never the transcripts, under 60 KB. **✨ You & Claude** sends the sessions newest first with the prompts you typed and each session's last reply (the newest 25 in full, older ones one line each), commits made outside sessions, AgentHub's session checks (long sessions, sessions that committed without touching `CLAUDE.md` / the handoff / docs, sessions with no commits, sessions open at once in one folder), the session rules and your user-wide `CLAUDE.md`; the score out of 10 is Claude's judgement of session length and scope, handoffs kept, verifying rather than asking, tests before commits, decisions re-asked and prompts you keep retyping. **✨ GitHub cycle** sends the branches and how each was merged, the pull requests (through `gh`, when available), the sessions one line each with their commits, AgentHub's GitHub checks (branch names not `<type>/<slug>`, commits straight on `main`, merge commits versus squash merges, branches left after merging, self-merged and unreviewed pull requests, pull requests based on a sibling branch, titles over 70 characters), the GitHub rules and your `CLAUDE.md`; its score is computed by AgentHub from those checks, so it is the same on every run, and the findings are Claude's. Each finding says what, the evidence (a session id such as `S3` is a link to that card), what to do instead and whether it is for you or for Claude. Each report ends with **rules to add to your CLAUDE.md**: **Add to CLAUDE.md…** opens the user-wide file in the Context editor with each rule as a change you tick and apply, nothing saved until you press Save there. While a review runs the status line shows the stage, the elapsed time and, once the digest is built, its size and an estimate from earlier reviews on this machine (`C:\data\agenthub\timeline\timings.json`). Reports and the exact digests are saved under `C:\data\agenthub\timeline\<repository>\` as `review-sessions-*` and `review-github-*` (**Open report**, **What was sent**). Pipeline-stage rules apply only to projects that have `docs/pipeline-status.md`.
- `AgentHub.exe --timeline <folder>` opens that folder's timeline at start-up.
- **🌐 3D** opens the 3D world (below), which includes this repository.

### Repository story

While AgentHub runs, a story keeper runs beside every coding session on the computer: Cockpit panes, Windows Terminal, anywhere Claude Code or Codex writes a transcript.

- **One sentence per message you send**, about what you did with it: asked for, decided, approved, corrected or reported ("Approved showing the story on each session card in the Timeline rather than in a separate window"). Only your messages are read. A short one ("yes", "do it", "option 2") goes with the end of the agent's reply before it, so the sentence says what was agreed. Housekeeping commands (`/clear`, `/model` …), `!` shell commands, pasted images and messages an orchestrator or AgentHub typed are left out.
- **One story per repository**, kept by its `origin` URL: every worktree and every clone of it (two Raptor folders open at once) writes into the same story. Each line names its session, folder and branch, so sessions running side by side stay apart. A new session is told the story so far and carries it on. Stories live in `C:\data\agenthub\story\<repo>-<hash>.ndjson`, one JSON line per sentence, appended and never rewritten. The Timeline shows them on the session cards.
- **It cannot be swamped.** It reads only what is new in each transcript, from where it stopped, and each request to Claude Code is small: at most eight messages, each cut to 1,200 characters; the last 600 characters of the reply before a short one; the last four sentences of the story. Never a transcript.
- **Written by Claude Code** in print mode on your own login (no API key, tools and your settings off), with the model in `storyModel` (default `haiku`): about four seconds per batch. When Claude Code cannot be asked (signed out, usage limit), the story keeper waits five minutes and carries on from the same place; nothing is lost or written twice.
- **It remembers its place** in `C:\data\agenthub\story\state.json`, so closing AgentHub, a new session or a restart carries on where it stopped. Sessions begun before the story keeper first ran are followed from their end, not written up after the fact. Only one copy of AgentHub keeps the story at a time; a second waits and takes over when the first closes.
- `storyEnabled: false` in settings turns it off.

### 3D world (experimental)

**🌐 World** in the header opens every project in one 3D world drawn by Godot.
- **Islands:** each registered repository, and each one a live session works in, is an island. Its files form a city: folders are districts, files are buildings coloured by kind. Its git tree stands behind the city: `main` is the trunk, branches fork out and curve back in where they merged.
- **Crabs:** every running Claude Code or Codex session is a crab. It hops to each file it reads or edits (the building lights up), to its branch when it commits, to GitHub when it pushes, and to Snowflake, Azure or the web when its commands go there.
- **Orchestrators:** each one hovers on a cloud over its worker's crab, flashing down each instruction.

AgentHub reads the transcripts as they are written and keeps `C:\data\agenthub\world\world.json` and an events file up to date; Godot only draws them. It needs Godot 4 on `PATH` (or `GodotCommand` in settings). Details: [docs/WORLD_3D.md](docs/WORLD_3D.md).

### Usage limit cards

- Live 5-hour and weekly quota for Codex, Claude Code and Antigravity, shown above the terminals.
- Each card shows percentage left, reset time, the data source and refresh state. Cards can be hidden individually and reopened from chips.
- Polled on a configurable interval. See [Usage limit cards](#usage-limit-cards) for where the numbers come from.

### 🧭 Orchestrate: an orchestrator on any running session

- **Put an orchestrator on a session:** every running pane has a **🧭 Orchestrate** button. Press it, pick a context from the menu (none, or one of the orchestration templates) and an orchestrator is on that session, with nothing started or recorded: the session stays yours, in whatever state it is. A purple box appears above the pane with a message line: everything you type there goes to the orchestrator, never straight to the session, and the orchestrator answers you (*Orchestrator → you*) and/or instructs the session (*Orchestrator → worker*). Your messages are both the job and its standing instructions (there need not be a spec), and it also gets every turn end of the session, so it can report to you and give the next step. **✕ Detach** takes it off again; typing into the terminal itself still works throughout.
- **Two Claude sessions: orchestrator and worker.** The *worker* is the CLI in the pane and does the work. The *orchestrator* is a headless Claude Code session (`claude -p`, Sonnet by default or the template's model, resumed for the whole job so it remembers it) that never does the work itself. At each worker turn end AgentHub sends it the worker's final reply, your messages and a status line, each in a labelled section. Its first message also carries a **[CONVERSATION HISTORY]** section: the session from its start, before the orchestrator was attached, read from its transcript: every message the session was sent, each followed by the last part of its reply (tool calls, tool output and thinking left out; interrupts and compactions marked; capped at 60,000 characters by shortening earlier replies first), introduced as background so it is not taken for a new request. It answers with one JSON reply (`to_owner`, `to_worker`, `note`) that AgentHub carries out. It can read the project folder (Read/Grep/Glob only) to check the worker's claims; no Bash, no edits, no user settings, hooks or MCP servers, and it runs on your Claude login (an inherited `ANTHROPIC_API_KEY` is removed from its environment). As it loads no CLAUDE.md itself, its prompt carries fixed rules (no force push, hard reset, history rewrite, deleting others' work, skipped hooks, unapproved push to the trunk, merge, deploy or publish unless you asked for exactly that; such a step is put to you first) plus a copy, taken when it is attached, of the instruction files the worker loads: the worker CLI's user-wide file and the project's `CLAUDE.md`, `.claude\CLAUDE.md`, `CLAUDE.local.md`, `AGENTS.md` and `GEMINI.md` from the repository root down to the pane's folder (`OrchestratorRules`). Its transcript is kept in `C:\data\agenthub\pane-orchestrators\` (`AGENTHUB_PANE_ORCHESTRATORS_DIR`). It stops at 300 decisions, and goes when the session ends.
- **The box:** the state (LISTENING, ATTACHED, THINKING…, HANDING OFF, WAITING FOR YOU), the orchestrator's one-line note, its own **context bar** (how full its headless session is after its last decision, read from its transcript; the same assumed window as the pane badge, `claudeContextWindowTokens`), the session's context use and the **Handoff at … %** field, and below that the whole conversation of the current worker session in a scrollable list: every worker reply it read, every message it sent, your messages, its replies and AgentHub's own prompts, each with its time and in full. The list follows the newest message unless you have scrolled up, and starts over when a fresh session begins. Your own terminals never get a box.
- **Context window handoff:** when the session's context window reaches the limit (the **Handoff at … %** field: 75 % to start, or the picked template's, 20–95 %; a session that already starts over it hands off halfway to full instead) AgentHub has it write `.agenthub/handoff.md`, ends it and starts a fresh session with the same command in the same pane, minus any resume (`--resume <id>`, `-r`, `--continue`, `-c`; Codex `resume`), so a pane opened on an earlier conversation still gets a fresh one (box: HANDING OFF, then `· session #2`). Its first instruction waits until the new CLI has printed and gone quiet for 2 s (at most 60 s); the orchestrator briefs the fresh session from the handoff and carries the job and your standing instructions over. The field changes the limit while the orchestrator runs: **−** and **+** beside it (or the mouse wheel over it) step 5 % and apply a moment after the last click, so a few clicks make one change; a typed number applies on Enter or Tab. Either way it is checked against the latest reading at once, so a limit set below what the session uses now hands off straight away, and the value is kept (`paneOrchestratorContextThreshold`) as the start for the next orchestrator without a template limit. A fresh session's own starting size (about 46k tokens for Claude Code) is the handoff baseline, so a small context window cannot cause a handoff on every turn. A turn end counts when the terminal goes quiet or when Claude Code's transcript records it, whoever started the turn, so neither a message queued during a busy turn nor a turn the session starts by itself (a background deploy or test run finishing) can stall the job. As a backstop, a session quiet for 10 minutes with no decision since is checked again: an unread reply is a missed turn end, otherwise the orchestrator is told the session is idle (`worker_idle`; then after 20 and 40 minutes, no more until something happens).
- **Fresh session for new work:** the orchestrator can start the same handoff early, before the limit, through a `new_session` field in its reply (the reason, shown in the box). It does so when you ask for it, now or in your standing instructions (for example "a fresh session for each task"), and on its own when new work comes (a new feature, a new stage, a review or test pass over finished work: anything beyond the task in progress) once the current task is finished and the session's context holds 150k tokens or more (`FreshSessionTokens`; half the handoff limit on a small window). The status line it reads gives the context in tokens and that mark, and a message arriving over the mark tells it so. It keeps the session for an answer, a correction or a fix to the task in progress, mid-task, or when you said to stay. The new task is not sent to the old session, which only writes its handoff: AgentHub gives the orchestrator's instruction back to it for the fresh session's first message. AgentHub refuses the request (with a note in the box) while a fresh session is starting, when the session is not running or AgentHub does not know how it was started; on the orchestrator's own initiative also while a handoff is already under way, during an advanced-template run (which starts fresh sessions at its own steps), or when a fresh session has not finished any work yet, so it cannot start session after session. When you asked (also during a run, also paused on an escalation) and it is refused, the instruction meant for the fresh session is not typed into the old one: the box says why ("[AgentHub] No fresh session was started: …") and a run pauses.
- **Worker questions come as replies:** Claude Code's question box (`AskUserQuestion`) waits on screen without ending the turn, so an orchestrator would never see it. Every session AgentHub starts for an orchestrator (a handoff, a template's new-session step) runs with `--disallowedTools AskUserQuestion`, and the first instruction each session gets ends with an `[AGENTHUB]` note: put questions in the reply, with the options and a recommendation, and end the turn. The orchestrator then answers them or brings them to you. A session you started yourself before attaching keeps the box until its next fresh session; the note covers it meanwhile.
- **Security checks are yours:** a folder trust check or a permission dialog in the session is never answered by AgentHub; the box shows WAITING FOR YOU, and anything the orchestrator wants to type is held until you have answered in the terminal (otherwise its Enter would mean "No, exit" or "Yes"). Tested live 2026-11-07 with three Claude Code panes side by side on a 70k-token window (`tests/ui/pane-orchestrator-live.ps1`): all three handed off and restarted within 11 minutes.
- **Advanced templates (being built):** a fixed sequence of stages and steps for the orchestrator to follow, kept in the project's repository as `orchestration/<id>.json`. **🧭 Orchestrate → 🗺 Advanced templates of this project…** shows each as a tree of stages and steps and can write a staged build example to start from. **🧭 Orchestrate → 🗺 Follow: <template>** puts an orchestrator on the session that follows the template step by step: **▶ Go**, **⏸ Pause** and **▶ from here** in the tree's run bar, steps ticked off as they are done, and a pause with a message to you at an ask-owner step or when the orchestrator escalates. A paused run sends the orchestrator none of the worker's turns, but if you set the worker going in its terminal meanwhile, the box notes it and your next message to the orchestrator carries the worker's latest reply, so it sees work done ahead of the run. Say "skip to …" (or accept its offer) and the orchestrator sends the run on from a later step, the steps between marked skipped; it can skip only on your word. **◨ Tree** in the orchestrator's box shows a small copy of the tree beside the session, and hides it again: done steps green, the step the run is at blue, a click on a step for its details. Every run is kept on disk (`C:\data\agenthub\runs`, `AGENTHUB_RUNS_DIR`): after ✕ Detach or closing AgentHub it is paused, and **⏯ Runs** in the header lists the runs followed now, the paused ones and the finished ones, with **▶ Resume…** onto a running session of the project (also in the 🧭 Orchestrate menu), **🗑 Delete** and **🗑 Delete all paused**. **🗑 Delete** beside ✏ Edit removes a template and its draft after a question (not while an orchestrator on a pane follows it; saved runs keep their copy). **✏ Edit** in the tree changes a template through a draft beside the file (add, remove, move and change stages and steps; a draft with problems cannot be saved); 💾 Save also gives the new version to a run of it on a pane that has not started, asks once for one that has started, and leaves a running one alone (pause it, then **⤵ Apply to this run**); steps a run has reached never change. The crab at the top right of that window is the **Template helper**: it builds a template from your written plan (**📄 Build a template from docs/PLAN.md**, or name the file) and changes the one on screen when you ask ("add a review step after each build"). It is a Claude Code session on your login in the project (your settings, permission rules and the project's CLAUDE.md; file edits allowed; git and gh allowed: a change to tracked files goes branch, commit, push the branch, pull request, merge when green by itself, without asking; pushing the trunk and history rewrites such as force-push, reset --hard, rebase and amend refused), so it can update the plan or other files too, and has its own instructions, `C:\data\agenthub\template-helper\CLAUDE.md` (**✎ Instructions** opens it in a Context window, editable, with the crab to help). A template it makes is never written by it: it opens in the editor as a draft for you to check and save. See [docs/ADVANCED_TEMPLATES.md](docs/ADVANCED_TEMPLATES.md).
- **Orchestration templates (📚 Templates):** a template is a context the 🧭 Orchestrate menu offers: the orchestrator's instructions plus its model and handoff limit. The core never changes: the reply JSON, the message format and the handoff in code. Three templates ship in `workflows/`:
  - **Builder:** keep building toward the spec, answer the worker's questions, check its claims.
  - **Data Processing:** works through a pipeline you point it at, one stage at a time, checking each stage's output before the next.
  - **Demo Builder:** like Builder, then a click-through as a named user, with Claude in Chrome or another UI tool. If there is no tool, it tells you which one is missing.
  - **Using a template:** templates are read-only. Duplicate it in **📚 Templates**, fill in its inputs (`pipeline_location: C:\work\…`, used as `{{pipeline_location}}` in the instructions), Save, and pick it from the 🧭 Orchestrate menu.
  - **Where your templates live:** they are saved as Markdown in `workflows/local/` of your AgentHub folder, which git ignores, so a template written for one of your projects (paths, pipeline notes) stays on your computer and is never committed or shared. Copy the files yourself to use them on another machine. Without an AgentHub repository they go to `C:\data\agenthub\workflows`; override with `AGENTHUB_WORKFLOWS_DIR`.
- **Retired 2026-11-09:** the idea queue, Build Now, the Auto-Builder, steers, the usage-cap wait, stages with a fresh worker per stage and the run archive (`C:\data\agenthub\orchestrator-runs`) are gone; orchestration is assigned to a session in the Cockpit instead. Their code is in git history before this date.

## Requirements

### To run AgentHub

| Requirement | Why | Notes |
|---|---|---|
| **Windows 10 version 1809 or later, or Windows 11** | The embedded terminal uses the Windows Pseudo Console (ConPTY) API, which first shipped in 1809. | 64-bit. |
| **.NET 8 Desktop Runtime** | AgentHub is a .NET 8 WPF application. | Included in the .NET 8 SDK. If you only run a published build, install the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0). |
| **Microsoft Edge WebView2 Runtime** | Terminal panes render xterm.js inside WebView2. | Preinstalled on Windows 11 and most up-to-date Windows 10 machines. Otherwise install the [Evergreen runtime](https://developer.microsoft.com/microsoft-edge/webview2/). |
| **Git** on `PATH` | All repository operations shell out to `git`. | [git-scm.com](https://git-scm.com/download/win). Git Credential Manager, bundled with Git for Windows, handles push authentication. |

### To build from source

| Requirement | Notes |
|---|---|
| **.NET 8 SDK** (or later) | `winget install --id Microsoft.DotNet.SDK.8 -e`, or download it from [dotnet.microsoft.com](https://dotnet.microsoft.com/download/dotnet/8.0). Check with `dotnet --list-sdks`. A newer SDK (9, 10…) also builds AgentHub, but the app and the tests still need the .NET 8 Desktop Runtime. Check `dotnet --list-runtimes` for `Microsoft.WindowsDesktop.App 8.`. If it is missing, run `winget install --id Microsoft.DotNet.DesktopRuntime.8 -e`. Open a new terminal after installing so `dotnet` is on `PATH`. |

No IDE is required. Visual Studio 2022 or Rider open `AgentHub.sln` if you prefer one.

### Optional, but this is what makes it useful

| Tool | Command | Used for |
|---|---|---|
| [GitHub CLI](https://cli.github.com/) | `gh` | Sign-in, account switching and the repository browser. Without it the GitHub view is unavailable. Local repos still work. |
| [Windows Terminal](https://aka.ms/terminal) | `wt.exe` | External tabbed launches. Falls back to a plain PowerShell window when absent. |
| [OpenAI Codex CLI](https://github.com/openai/codex) | `codex` | Agent launches and the Codex usage card. |
| [Claude Code](https://docs.anthropic.com/en/docs/claude-code) | `claude` | Agent launches and the Claude usage card. |
| Google Antigravity CLI | `agy` | Agent launches and the Antigravity usage card. |

Every CLI must be on `PATH` and already signed in through its own login flow. AgentHub does not manage provider authentication.

The bootstrap script reports which of these it found. It never installs them.

## Getting started

### Install with Claude Code

If you have [Claude Code](https://docs.anthropic.com/en/docs/claude-code), let it do the whole install. Clone `main`, open Claude Code in the clone and ask for it:

```powershell
git clone <the AgentHub repository URL>
cd AgentHub
claude "Install AgentHub on this computer"
```

[`CLAUDE.md`](CLAUDE.md) gives Claude the steps:

1. Check for Windows 10 1809 or later, a .NET SDK (8 or later) with the .NET 8 Desktop Runtime, Git and the WebView2 runtime. It installs any that are missing with `winget`, after asking you.
2. Build the solution and run the tests.
3. Publish `AgentHub.exe` into an install folder outside the clone (`C:\Apps\AgentHub` unless you name another), using `scripts\Deploy-Taskbar.ps1`.
4. Put a desktop shortcut on your desktop. Right-click it and choose **Pin to taskbar**. Windows does not let a program pin itself.
5. Report the installed commit and which optional tools are missing.

To update later, ask Claude to update AgentHub, or follow [Updating a pinned install](#updating-a-pinned-install).

### Bootstrap script

Run from the repository root. It checks each required tool, prints the `winget` command for anything missing and asks before installing it, then restores, builds (Debug) and launches the app from the clone.

```powershell
.\bootstrap.cmd              # check, offer installs, build, launch
.\bootstrap.cmd -CheckOnly   # report what is installed and what is missing, change nothing
.\bootstrap.cmd -Yes         # install missing required tools without asking
.\bootstrap.cmd -NoLaunch    # build but do not start the app
```

If `winget` is missing or blocked (some company networks block it), the script lists the download pages instead. After a manual install, open a new terminal so the new tools are on `PATH`, then run it again.

### Install as a taskbar app

The bootstrap build runs from the clone, so pulling new code changes it. For everyday use, publish into a fixed folder outside the clone. The script needs a clean working tree that contains `origin/main`; a fresh clone does.

```powershell
.\scripts\Deploy-Taskbar.ps1 -InstallDir 'C:\Apps\AgentHub'
```

It prints `DEPLOYED: <commit> is installed in 'C:\Apps\AgentHub'` and starts the app. Avoid `%APPDATA%`, `%LOCALAPPDATA%` and `%TEMP%` as install folders; they are hidden and hard to find. Then right-click `C:\Apps\AgentHub\AgentHub.exe` and choose **Pin to taskbar** (Windows does not let a program pin itself). Once pinned, the script finds the folder from the pin, so later updates need no `-InstallDir`; see [Updating a pinned install](#updating-a-pinned-install).

### Build and run manually

```powershell
dotnet restore .\AgentHub.sln
dotnet run --project .\src\AgentHub\AgentHub.csproj
```

### Release build

Produces a branded `AgentHub.exe` with its icon on the shortcut and taskbar. This build is framework-dependent, so the target machine needs the .NET 8 Desktop Runtime.

```powershell
dotnet publish .\src\AgentHub\AgentHub.csproj -c Release -r win-x64 --self-contained false
```

The executable is written to:

```text
src\AgentHub\bin\Release\net8.0-windows\win-x64\publish\AgentHub.exe
```

Right-click it and choose **Pin to taskbar**, or **Send to → Desktop** to create a shortcut.

### Updating a pinned install

If your pinned icon points at a separate install folder, pulling and publishing do not update it. `scripts\Deploy-Taskbar.ps1` finds that folder from the pinned shortcut (whatever Windows named it, `AgentHub (2)` included), builds the current commit, backs up the old version to `C:\data\agenthub`, swaps it in, relaunches and confirms the installed commit. It needs a tree containing `origin/main` with no uncommitted changes to tracked files or under `src`. `Deploy-Taskbar.cmd` runs it where the PowerShell execution policy blocks scripts.

```powershell
.\scripts\Deploy-Taskbar.cmd -Check          # is the taskbar app on the latest code?
.\scripts\Deploy-Taskbar.cmd -CloseRunning   # update it, closing the running app
```

### First launch

1. Open **Manage GitHub Repos → GitHub Repos** and click **Sign in**, or skip this and add local repos by path.
2. Use **Scan folder for repos** to pull in every clone under your projects folder.
3. Open **⚡ Cockpit**, pick a repo and a shell for a pane, and start working.

## Configuration

AgentHub keeps all settings in a single JSON file, created on first launch:

```text
%APPDATA%\AgentHub\settings.json
```

Defaults:

```json
{
  "agents": [
    { "id": "codex", "name": "Codex", "command": "codex", "arguments": "", "enabled": true },
    { "id": "claude", "name": "Claude Code", "command": "claude", "arguments": "", "enabled": true },
    { "id": "antigravity", "name": "Antigravity", "command": "agy", "arguments": "", "enabled": true }
  ],
  "usageProviders": [
    { "id": "gemini", "name": "Antigravity", "command": "agy", "arguments": ["-p", "/usage"], "enabled": true },
    { "id": "codex", "name": "Codex", "command": "codex", "arguments": ["/status"], "enabled": true, "unqualifiedPercentagesAreRemaining": true },
    { "id": "claude", "name": "Claude Code", "command": "claude", "arguments": ["/status"], "enabled": true }
  ],
  "usageRefreshMinutes": 2,
  "preferWindowsTerminal": true,
  "animatedBackground": true,
  "crabMascot": true,
  "showUsagePanel": true,
  "hiddenUsageCards": [],
  "attentionFlashEnabled": true,
  "attentionIdleSeconds": 3
}
```

| Setting | What it does |
|---|---|
| `agents` | The CLIs offered in launch menus and pane shell pickers. Add entries to register another tool, or a second profile of an existing one with different `arguments`. Set `enabled` to `false` to hide one. |
| `usageProviders` | Which usage cards appear. Set `enabled` to `false` to drop a provider entirely. |
| `usageRefreshMinutes` | How often usage cards refresh. |
| `preferWindowsTerminal` | Launch external sessions in Windows Terminal when `wt.exe` is available. |
| `animatedBackground` | Drifting glow, scrolling grid and scan sweep behind the main window. Set to `false` for a static backdrop on Remote Desktop, battery or reduced-motion setups. |
| `crabMascot` | Whether the pixel-art crab at the top right of the header (the AgentHub helper's button; the same crab is the Context and Timeline helpers' button in those windows) comes alive. It rests beside the buttons; every 12 to 32 seconds it scuttles, rolls, pinches, waves or dances along the free header strip; after 5 minutes with no input it falls asleep and wakes on the next mouse move or key. It stays still when `animatedBackground` is `false` or Windows animations are off, and stops drawing while AgentHub is minimised. Set to `false` to keep it still at home; it is always shown, since it opens the helper. |
| `showUsagePanel` | Whether the usage section above the terminals is visible. Toggled by the **📊 Usage** header button. |
| `hiddenUsageCards` | Provider ids whose card you have closed. Reopen from the chips beside "Usage limits". |
| `attentionFlashEnabled` | Enable the waiting-for-you pane and taskbar alert. |
| `attentionIdleSeconds` | Seconds of silence after a burst of agent output before a pane counts as waiting. |
| `claudeContextWindowTokens` | Context window size assumed for Claude Code in the pane context badge, which Claude Code does not record. Raised automatically if a session grows past it. Applies to sessions launched after the change. |
| `paneOrchestratorContextThreshold` | Context window fraction (0.20–0.95, default 0.75) at which a 🧭 Orchestrate orchestrator hands its session off, when its workflow sets none. Written automatically from the **Handoff at** field in the orchestrator box. |
| `storyEnabled` | Keep each repository's story (one sentence per message you send, shown on the Timeline's session cards). Default `true`. |
| `storyModel` | The Claude model that writes the story's sentences (`--model`). Default `haiku`; empty uses Claude Code's default. |
| `lastTerminalFolder`, `lastScanFolder` | Remembered folder-picker locations. Written automatically. |
| `sessionsOutliveAgentHub` | Run each Cockpit session in its own `AgentHub.SessionHost.exe` so it survives closing or updating AgentHub, and reattach on start. `false` runs sessions inside AgentHub, where they end with it. |
| `sessionsDirectory` | Where session records, replays and host logs live (`C:\data\agenthub\sessions`). Ended sessions are pruned to the newest 20 at start. |
| `paneLayout` | The Cockpit panes as last saved (order, folder, CLI, running session id). Written automatically; what the next start restores. |

Set `AGENTHUB_SETTINGS_DIR` to run a second copy of AgentHub (a test build, say) with its own settings file and pane layout instead of sharing this one.

A pane is considered waiting when its coding CLI produced at least 1.5 seconds of continuous output after your last keystroke and has then been silent for `attentionIdleSeconds`, or when it rings the bell. Output within 0.75 seconds of a keystroke is treated as echo of your own typing.

If you want an agent profile that skips permission prompts, add a second agent definition with the relevant flag in `arguments` rather than editing the default.

## Context window badge

The badge reads the transcript the CLI already writes; nothing is scraped from the terminal. It refreshes every 3 seconds and only changes after each reply.

| CLI | Source | Window size |
|---|---|---|
| **Claude Code** | `~/.claude/projects/<folder>/<session>.jsonl`. The prompt size of the last main-conversation reply (input plus cache read plus cache write tokens). Sub-agent turns are ignored. | Not recorded by Claude Code, so taken from `claudeContextWindowTokens` and labelled *assumed* in the tooltip. |
| **Codex** | `~/.codex/sessions/yyyy/mm/dd/rollout-*.jsonl`, matched to the pane by working folder. The last `token_count` event. | Recorded by Codex (`model_context_window`). |

After a compaction the badge reads **compacted** until the next reply. The session is matched by folder and launch time, so if you run the same CLI in the same folder outside AgentHub at the same time, the badge may follow that session instead. Two panes in the same folder never show the same session. The pane must be launched with the CLI itself (the launcher or a repository card); a CLI started by typing into a PowerShell pane is not tracked.

### Last prompt strip

Under the pane header, the last prompt you sent is shown on one line so you do not have to scroll back for it. It comes from the same transcript as the badge. Click the text to expand it to the full prompt; click again to collapse. **Copy** puts the full prompt on the clipboard, and hovering **LAST PROMPT** shows when it was sent.

- Claude Code: the last typed user message. Tool results, sub-agent turns, slash and `!` command echoes, background-task notifications and interrupt markers are skipped.
- Codex: the last `user_message` event (the prompt as typed, without the context Codex adds).

The strip clears when the session exits or after `/clear`, until the next prompt.

## GitHub accounts and permissions

The header of the GitHub Repos view shows the active GitHub CLI account.

- **Sign in** runs `gh auth login --web`, shows and copies the one-time code and opens github.com. Approve in the browser and `gh` stores the token. Signing in again with a different account adds it alongside the first.
- **Account dropdown** lists every account `gh` knows about. Picking one runs `gh auth switch` and reloads the list. **Sign out** runs `gh auth logout` for the selected account after confirmation.
- **What you see** is every repository the active account can access.
- **What you can do** is decided by GitHub, not AgentHub. Admin, Maintain and Write roles can push. Read and Triage can clone and pull only. Archived repositories are never pushable.
- **Git credentials are separate.** Switching the active `gh` account does not change what `git push` uses. Run `gh auth setup-git` once if you want Git to follow the active `gh` account.

Design notes and gotchas: [docs/GITHUB_INTEGRATION.md](docs/GITHUB_INTEGRATION.md).

## Usage limit cards

AgentHub reads each provider from its cleanest local source rather than scraping an interactive terminal. Every card names its source so you know how much to trust it.

| Provider | Source | Requires |
|---|---|---|
| **Codex** | The `rate_limits` object Codex writes into its session logs under `~/.codex/sessions`. | A Codex session that has made at least one request. |
| **Claude Code** | Anthropic's OAuth usage endpoint, the same one the `/status` screen uses, authenticated with the token Claude Code stores in `~/.claude/.credentials.json`. Calls are throttled to at most one per minute and the last good reading is cached. | Being signed in to Claude Code. |
| **Antigravity** | The output of `agy -p /usage`, which prints limits non-interactively. | `agy` on `PATH` and signed in. |

Nothing is sent anywhere other than the provider's own endpoint, and no credentials are copied or stored by AgentHub.

## Handoff convention

Each repository can contain a plain Markdown file for passing context between agents:

```text
.agenthub/
  handoff.md
```

Before switching agents, record the current task, completed work, next steps and relevant files. Because it is plain Markdown, every CLI can read it without AgentHub being present. This repository's own [`.agenthub/handoff.md`](.agenthub/handoff.md) is an example.

## Safety choices

- Pull uses `--ff-only`. AgentHub never silently creates a merge commit.
- The app does not auto-commit or auto-push.
- Removing a repository from AgentHub does **not** delete local files or the GitHub repository.
- AgentHub never replaces a running cockpit session without asking. New work goes to a new or idle pane.
- Agent permission and autonomy settings remain controlled by the provider CLI.
- Push and pull rights come from GitHub's own permission data, never inferred from ownership or naming.

## Project layout

```text
AgentHub.sln
bootstrap.cmd / bootstrap.ps1     prerequisite check, build and launch
AGENTS.md / CLAUDE.md             rules for coding agents; CLAUDE.md also tells Claude Code how to install AgentHub
scripts/Deploy-Taskbar.ps1/.cmd   publish into the install folder and prove the installed commit
src/AgentHub/                     WPF application
  Models/                         settings, repository, account and usage models
  Services/                       Git, GitHub CLI, discovery, settings and agent launching
  Services/Usage/                 per-provider usage readers and the output parser
  Services/Context/               per-session context window readers (Claude Code, Codex transcripts)
  Services/History/               session transcripts: listing, reading, permanent archive
  Services/Instructions/          context files, the Claude Code review of them, and ClaudePrint (the shared claude -p lock-down)
  Services/Timeline/              project timeline: commit attribution, lane layout, git, gh and transcript readers, and the timeline review
  Terminal/                       terminal controls, xterm.js assets, the session interface (local or hosted) and the host client
  Sessions/                       interfaces for the planned session layer
src/AgentHub.Hosting/             shared by both executables: ConPTY wrapper, pipe frame protocol, replay buffer, session records
src/AgentHub.SessionHost/         the per-session host process that keeps a CLI running while AgentHub is closed
tests/AgentHub.Tests/             xUnit tests
docs/                             architecture, GitHub integration, cockpit design, roadmap
.github/workflows/build.yml       CI: restore and Release build on windows-latest
```

## Development

Build and test from the repository root:

```powershell
dotnet build .\AgentHub.sln
dotnet test .\AgentHub.sln
```

Notes for contributors:

- The project enables both WPF and Windows Forms, the latter for the native folder picker. Files that touch UI types alias them explicitly, for example `using MessageBox = System.Windows.MessageBox;`.
- Close any running `AgentHub.exe` before building, or the build fails on a locked file.
- Exercise Git command paths with spaces in repository paths before finishing a change.
- Engineering rules for both people and coding agents working on this repo live in [`AGENTS.md`](AGENTS.md). [`CLAUDE.md`](CLAUDE.md) loads it for Claude Code and adds the install steps.

Further reading:

- [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md), the core rule and current components
- [docs/MULTI_SESSION_COCKPIT.md](docs/MULTI_SESSION_COCKPIT.md), terminal cockpit design and staging plan
- [docs/GITHUB_INTEGRATION.md](docs/GITHUB_INTEGRATION.md), accounts, sign-in and the access-aware browser
- [docs/AGENTIC_SESSION_LAYER.md](docs/AGENTIC_SESSION_LAYER.md), draft design for the session layer

## Roadmap

AgentHub is at an early, working stage. The next major steps are **task worktrees** so parallel agents never share a working tree, followed by a fuller **session manager** and a **usage and budget dashboard**. See [docs/ROADMAP.md](docs/ROADMAP.md) for the milestone plan.

Issues and pull requests are welcome.

## License

[MIT](LICENSE)
