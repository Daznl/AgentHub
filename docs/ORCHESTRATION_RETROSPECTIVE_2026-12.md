# Orchestration retrospective: Newsfeed and Emerging Risk, 2026-12-11 to 12

Written 2026-12-16 from the saved runs (`C:\data\agenthub\runs\*\run.json`), the orchestrator transcripts
(`~\.claude\projects\C--data-agenthub-pane-orchestrators-<run>\*.jsonl`), the worker transcripts
(`~\.claude\projects\C--Projects-Newsfeed`, `…-Emerging-Risk-emerging-risk`) and each project's docs and git log.
Times are Perth time (AWST). Token figures are read from the transcripts' `usage` fields: exact for what was
recorded, not a bill.

Purpose: find what stopped or slowed each run, so future runs can foresee it. Second half: the scope of a
record kept in this repository that collects every stop, on any computer.

## The runs

| Run | Project | Steps done | Wall time | Outcome |
|---|---|---|---|---|
| `20261211-144657-emerging-risk-hands-off-u-to-3` | Emerging Risk | 0 of 276 | — | Never started; replaced (template save bug, fixed 12-11) |
| `20261211-160800-emerging-risk-hands-off-u-to-3` | Emerging Risk | 101 of 266 | 16:08 12-11 → 15:20 12-12 | Slices U1–U9 merged (PRs #30–#38), paused at the pictures gate |
| `20261212-163002-emerging-risk-build-stages-1-to-3-test-l` | Emerging Risk | 43 of 43 | 16:30 → 18:12 12-12 | Finished: stages 1–3 built, merged, deployed to dev, untested |
| `20261211-172101/172140-demo-parity-on-dev` | Newsfeed | 0 of 248 | 17:21 → 18:20 12-11 | Never started; an hour of Entra sign-in work through the orchestrator |
| `20261211-210728-demo-parity-on-dev` | Newsfeed | 0 of 228 | — | Never started; recreated 7 min later |
| `20261211-211435-demo-parity-on-dev` | Newsfeed | 15 of 228 | 21:14 → 23:22 12-11 | P1 merged, P2 merged outside the run, paused on P3 gaps; abandoned |

After the Newsfeed run was dropped, hand-driven sessions took Newsfeed from P3 to P17 plus email (PRs #43–#69)
in about two days.

## Emerging Risk: why it ran long and still produced little

**What went right**

- **Decisions settled before Go.** `docs/build-plan.md` → "Run decisions (2026-12-11)" pre-answered merge
  policy, dev address, who may be contacted, deploy switch, data carry-forward. Its read steps never
  escalated. This is the single biggest difference from Newsfeed.
- **Unattended for 9 hours.** U1 to U8 ran 16:08 → 01:18 with two stops (the U2 sign-in, a 16 min pause in U3). Eight merged PRs, CI green each.
- **The orchestrator decided small things itself** and told the owner afterwards (theme maximum fixed at 20,
  free-text deletion at approval, theme history option A), instead of stopping.

**What cost the time and tokens**

| Cause | Evidence |
|---|---|
| Context restarts | 19 worker sessions for stage U, one every ~30 min. A fresh session holds ~60k tokens before its first action (system prompt, CLAUDE.md files, tool and skill lists) and ~90k after reading the handoff and the 2,000-line build plan. Handoff fires at 30 % of 1M = 300k, so ~210k of working room per session. |
| Every turn re-reads the whole context | Stage U: ~3.4M output tokens but ~670M cache-read input tokens. A turn at 250k context costs 250k of reading; a long session is expensive per turn, not only at its end. |
| Verification per slice | Each slice: full backend and client suites, lint, pictures compared with the prototype, dev emptied. About a third of worker shell calls were tests, lint or pictures. Backend tests grew 274 → 627. Thorough, but repeated nine times. |
| Ceremony per slice | 11–12 steps per slice (new session, start, branch, read, build, watch, handoff, commit, PR, merge, close): ~10 min per slice plus a CI wait per PR. |
| Owner gates outside working hours | U9 asked at 02:09 whether the prototype walk may open windows on the desktop; answered 14:16. **12 hours blocked.** The pictures gate then waited another ~70 min. |
| Credential expiry mid-run | U2: `az` sign-in expired; ~70 min blocked until the owner signed in. |

**The comparison that settles it.** On 12-12 the owner switched to "Build only, test later" (build-plan.md,
"Stages 1 to 3"): one branch and one PR per stage, no new tests, no pictures, no hand checks; CI must stay
green. Result: three stages built, merged and deployed to dev in 1 h 40 min, 5 worker sessions, ~0.54M output and
~100M cache-read tokens. Stage U by contrast used ~670M cache-read tokens for nine UI slices. The cost of
build-only: stages 1–3 are on dev untested, and the test pass is still owed.

**One real mistake.** At stage 3 the owner answered "no commit it" to "commit the deck template (A) or keep it
out (B)". The orchestrator read it as A and the deck, whose sample slides paraphrase licensed Gartner material,
is on `main`. An ambiguous answer about an irreversible, licence-sensitive action should have been asked
again.

## Newsfeed: why it failed almost at once

1. **Prerequisites were not ready, and the run was used to fix them** (run 1, 17:21–18:20). The plan's dev
   checks needed an Azure CLI token for the API; Entra refused it (`AADSTS65001`). Then Privileged Identity
   Management was not active at sign-in, then a cached Graph token outlived the activation, then `az login`
   from a Claude session never returned (device code works). It ended in a redesign of sign-in to the
   Contractor Management shape (docs/sessions/2026-12-11.md in Newsfeed). Twenty orchestrator decisions,
   zero run steps. None of this was knowable from the plan; all of it was checkable before Go.
2. **Decisions were not settled before Go.** Every package's "read the context" step escalated on gaps between
   plan, code and demo: P1 five, P2 three, P3 six. Each needed the owner. Emerging Risk had answered these in
   advance.
3. **Owner input outside the run desynchronised it.** While paused at P2, the owner typed "do what you think is
   best" into the worker; it built, merged and checked P2. The orchestrator, told the run was paused, then
   told the worker to change no code, and had no way to skip ahead. (Fixed 12-11: `WorkDuringPause`, `skip_to`.)
4. **Template churn.** Four run records for one template in four hours (two created 40 s apart), step counts
   248 → 228. Each restart lost the orchestrator's context.
5. **Escalation was the default.** The Newsfeed template marks 44 steps `escalate`, and its read steps said
   "anything not settled is escalate, not your own call". With an unsettled plan, that guarantees a stop per
   package. When the owner pressed Go without answering, the orchestrator took the worker's recommendations,
   and nothing went wrong: the gaps were low-risk.

Hand-driven, the same work went quickly because the owner answered gaps the moment they appeared. The
orchestrator added a round trip to every one of them.

## Lessons

Status: **fixed** = already built into AgentHub; **open** = not yet.

| Id | Stops a run because | Foresight (check before Go) | Prevention | Status |
|---|---|---|---|---|
| L01 | A sign-in, token or role the plan needs is missing or expires mid-run | Run each access the plan uses (`az account get-access-token --resource …`, `gh auth status`, role claim in token, time left on the activation) | Preflight step; device-code sign-in; long-lived roles activated before Go | open |
| L02 | The plan leaves decisions open; each read step stops | A "decision sweep": read every stage against code and demo, list gaps, owner answers in one sitting, written as "Run decisions" | Template helper adds the sweep as stage 0; low-risk gaps take the worker's recommendation and are reported | open |
| L03 | An owner gate falls outside working hours | List the gates and when the run will reach them | Gates batched at the end of a stage; work that does not depend on the gate carries on; "Waiting on people" list instead of a stop | open |
| L04 | A step needs the desktop (prototype walk, screenshots) | Does every visual check have an off-screen mode? Does IGO Edge policy allow headless control? | Headless `--shots` mode built before the run; check `npm run shots` runs | open |
| L05 | The owner talks to the worker while the run is paused | — | `WorkDuringPause`, `skip_to` | fixed |
| L06 | A "fresh" session resumes the old conversation | — | `OrchestratorMessages.WithoutResume` | fixed |
| L07 | The run holds a stale copy of the template; runs recreated | — | Save gives the run the new version; delete paused runs | fixed |
| L08 | Sessions restart every ~30 min; each re-reads ~90k | Measure the baseline context of a fresh worker | Per-stage brief file instead of the whole plan; trim what loads into worker sessions; threshold chosen per run | open |
| L09 | Verification repeated per slice burns tokens | Template declares its test level | Targeted tests per slice, full suite and CI before merge, pictures and hand tests once per stage | open |
| L10 | Too many steps and PRs per unit of work | Steps per stage in the template | One branch and PR per stage, not per slice | open |
| L11 | An ambiguous owner answer is read as the risky option | — | Answer maps to more than one option and one is irreversible, licensed or external → ask again with the options | open |
| L12 | Plan assumes an access path the architecture does not allow (CLI token to the API) | Dry-run one command of each kind the plan's checks use | Preflight | open |

## Scope: a shared record of what stops runs

Expected behaviour, as the owner would walk through it. Not a design; the demo comes next.

1. **A run stops.** Whenever a run pauses (escalation, question, problem, owner gate, worker idle, credential
   failure), AgentHub writes a stop record: run, project, step, cause, the text shown to the owner, when it
   stopped, and later when and how it was resumed. Nothing to do by hand.
2. **A run ends or is abandoned.** AgentHub writes a run summary: steps done, worker sessions, tokens, total
   time blocked on the owner and why.
3. **Lessons.** Stop records point at a lesson (L01…) or are marked new. A review, by the owner or a Claude
   session on request, turns new stops into new lessons or adds them to old ones.
4. **Foresight when planning.** The Template helper reads the open lessons when it builds a template: it adds a
   preflight stage (access checks, decision sweep), declares the test level, and says which lessons the plan
   still risks.
5. **Preflight before Go.** Before a run starts, its checks run and the owner sees what fails.
6. **The orchestrator knows the policies.** Lessons that are rules for running (L03, L11, low-risk gaps) go into
   the orchestrator's prompt.
7. **Every computer adds to it.** The record lives in this repository, one file per stop, run or lesson, so two
   clones never write the same file and git merges them without conflicts. Records reach `main` through a
   branch and pull request like any other change.

Past runs (the six above) are the first records, harvested from the files listed at the top.

**Built 2026-12-16** (pull requests #93 to #100): `Learning/` holds the seeded records; items 1, 2, 4, 6 and 7 work as described (see "Learning from runs" in [ADVANCED_TEMPLATES.md](ADVANCED_TEMPLATES.md)). Not built: item 3's review, and item 5 as a separate preflight (the Template helper puts the checks into the template's first stage instead).
