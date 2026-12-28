---
name: retro
description: After a /build (finished or stopped), bring this repo's context up to date (CLAUDE.md, .claude/rules/, folder CLAUDE.md files) and turn what went wrong into ONE lasting change, recorded so the next build can start.
disable-model-invocation: true
---

# /retro

Ten minutes after each `/build`, usually while the user reviews the merge request. The referee wrote the facts; you help the user keep the repo's context true and turn the facts into **one** change. The next `factory start` refuses until the decision is recorded, so this step can't be skipped.

**Only this repo's context changes here:** the spec habits, the root `CLAUDE.md`, `.claude/rules/`, `CLAUDE.md` files inside folders, `docs/libraries.md` and the `design` and `references` lines of `.factory/config.json`. Never suggest a change to the methodology plugin (the referee, hooks, skills or agents). If something looks like a plugin problem, tell the user in one line and move on; it is not a retro decision.

The referee is `dotnet run "${CLAUDE_PLUGIN_ROOT}/scripts/factory.cs" -- <command>`, written below as `factory <command>`.

## How to ask (v0.3.2): at most 3 questions, in this order
Do all the reading and sorting first, silently. Then ask the user **at most three questions, one at a time**, each a pick-one question (the AskUserQuestion tool when you have it) with your recommended answer first and marked "(recommended)", in plain words with no bucket names:
1. **What went wrong:** "The main problem was <one sentence, with its evidence>. Agree?" A warning sign with evidence (step 1b) is part of this question, not its own.
2. **The one change:** "To stop it next time I'd <change>, which should lower <number in plain words>. Do it / something else / no change?"
3. **Context updates** (only if any are waiting, step 6): one numbered list, "Accept all / Reject some (tell me the numbers) / Reject all".
Never list every problem with its bucket for the user to confirm. Never ask a question whose answer would not change what gets recorded. After a clean first-try build with nothing waiting, ask only question 2 with "no change" recommended.

## 1. Read the retro
- `git rev-parse --git-common-dir` gives the shared git folder. The retro is in `<that folder>/factory/retros/<feature>.md` (the newest one with an empty `## Decision:` line).
- Read it and the plan it names. Read code only if a finding can't be understood without it.

## 1b. Warning signs first
If the retro has a `## Warning signs` section, check each sign yourself first (docs, `factory design`). Only a sign the evidence supports goes into question 1 (see How to ask); drop the rest silently:
- **reinvention** ("Task 2 took 3 tries in code that uses SIPSorcery. Did we write something SIPSorcery already does?"): look it up in the library's official docs for the version in use (or ask the `reuse-scout` agent). If the library does it, the answer is yes: the change is a line in `docs/libraries.md`, `<library> <version>: <job> -> <call> (<docs link>)`, so the next /spec uses the call instead of new code. Mention that the code written for it may be replaced by a follow-up spec.
- **design-gap** ("The plan used the 3 Dec design, the file changed on 10 Dec. Built from an old design?"): check `factory design`. If yes, the change is the `design` path in `.factory/config.json` (or a note to rerun /spec for the screens), so the next plan names the current design.
A "no" from the user means nothing changes for that sign. A "yes" goes into step 3 with its bucket.

## 2. Context sync (after a finished build; skip after a stop)
The aim: the next session knows where things are and which rules apply **without searching the code**.
- List what this build added or changed: `git diff --stat <base>...HEAD` and `git log <base>..HEAD` (the base is in `.factory/state.json`).
- Compare with what the context files say. Look for:
  - a new project, folder or main class, and what it is for;
  - a new command, setting, endpoint or message;
  - a new pattern or convention the code now follows (how errors, time, threads or logging are handled here);
  - a decision record (ADR) that was added or changed;
  - a fact in a context file that is now wrong, or a file it names that no longer exists.
- For each real gap, write a proposal (`.factory/proposal.txt`, then `factory propose --file .factory/proposal.txt`, in the format of `/wrap-up`) for the closest file:
  - **the root `CLAUDE.md`:** the map of the repo (one line per project or top folder) and rules for the whole repo;
  - **`.claude/rules/<topic>.md`:** a rule for one kind of work (tests, UI, SIP), with `paths:` when it applies to some folders only;
  - **`<folder>/CLAUDE.md`:** what lives in that folder and its local rules, for a folder that gained real code. Keep it under about 30 lines.
- Write map lines, not stories: "`src/Sip/Registration/`: SIP REGISTER and refresh timers; all timers take a `TimeProvider`." Prefer replacing or removing an out-of-date line over adding one.
- Evidence is the commit or the file that shows it. No proposal without evidence.

## 3. Sort each problem into ONE bucket
Sort every problem from the Evidence section yourself, one line each, with its bucket and why (this goes into the retro file, not into a question):
- **spec-gap:** the plan didn't say something it needed to (an edge case, an order of steps, a term, a doc to update). The fix is a spec habit written into the repo's context, for example a line in `.claude/rules/specs.md`: "plans that touch SIP list the re-register case". First check whether it fits one of the 7 gap-checklist cases in `/spec` (interrupted, two at once, slow or down, old data, session ends, who else uses it, typed input): if it does, the fix is a better example for that case, not a new narrow rule.
- **context-gap:** the root `CLAUDE.md`, `.claude/rules` or a folder `CLAUDE.md` is wrong, out of date, or missing a fact the implementer had to search for or got wrong.
- **design-gap:** the screen was built from an old, wrong or unread design. The fix: the `design` path or date, or a Design line habit in `.claude/rules/specs.md`.
- **reinvention:** code was written for something a library we use, or a reference project, already does. The fix: a line in `docs/libraries.md` with the call and its docs link, or a `references` entry in `.factory/config.json`.
- **model-slip:** the context was clear and was ignored. Move the rule closer to where it is needed (a folder `CLAUDE.md` or a path-scoped rule), or make it shorter and more concrete. Never just repeat it louder.

Do not ask the user about buckets. Only the main problem is shown to them, as question 1.

## 4. Pick ONE change
- Suggest the single context change that would have prevented the most attempts or the stop. It is often one of the proposals from step 2.
- Name the number it should move, from the retro's metrics (for example `first_pass_rate`, `attempts_per_task`, `review_findings`, `needs_you`, `review_fix_tasks`, `reinvention_flags`, `design_gap_flags`).
- Ask it as question 2. The user decides. If nothing is worth changing (for example, a clean first-try build), that's a valid decision too.

## 5. Record it
- `factory decide --bucket <spec-gap|context-gap|model-slip|design-gap|reinvention> --change "<the change in one line>" --metric <number>`
- or `factory decide --none "<why nothing changes>"`
- Fill in the retro's `## Buckets` section with the lines from step 3.
- `factory report` later shows whether the number moved (`factory report --html` opens the same numbers as charts across builds). If it got worse after a few builds, the next retro reverts or replaces the change.

## 6. Context proposals
- Run `factory proposals`. If none are waiting, skip this step.
- Show them as ONE numbered list (question 3): for each, the file, the change in one line, and your recommendation with one reason. The user answers once: accept all, reject all, or the numbers to reject.
- **Accept:** run `factory proposal <N> --accept`. Claude Code asks the user to approve that command: that prompt is their signature, so never work around it. Then make exactly the proposed change, nothing more.
  - `CLAUDE.md` (root or folder) or `.claude/`: put all accepted changes of this retro on ONE branch `harness/context-<YYYY-MM-DD>` from the base branch (with Gitflow that is develop, never main, so main only changes at a release), commit them there (never on a feature branch), and tell the user to open the merge request for whoever approves harness changes in this repo.
  - Other docs (for example the roadmap): commit on the current branch or with the next feature, as the user prefers.
- **Reject:** `factory proposal <N> --reject "<the user's reason>"`.
