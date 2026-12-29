---
name: build
description: Build an approved plan task by task with fresh subagents, the factory referee and hooks, then evaluate the whole feature and open a pull request (GitHub) or merge request (GitLab).
disable-model-invocation: true
argument-hint: "<specs folder>/<NNN>-<name>.md"
---

# /build

Build the approved plan `$ARGUMENTS`. You are a thin coordinator: subagents write the code, the factory script decides pass, fail or stop. Keep your own context small: do not read large parts of the code yourself.

The referee is `dotnet run "${CLAUDE_PLUGIN_ROOT}/scripts/factory.cs" -- <command>`, written below as `factory <command>`. The path is filled in by Claude Code and works in Bash and PowerShell alike.

## 1. Start
- **Gitflow** (`"branching": "gitflow"` in `.factory/config.json`, v0.4.0): stay on the plan's own branch `feature/<NNN>-...` that /spec made (pull it), or switch to develop and pull. For a fix to a release or hotfix being tested, start on that `release/...` or `hotfix/...` branch: its merge request goes back into it. `factory start` refuses anything else (main, another feature, a plan branch that holds code).
- Otherwise switch to the base branch first (`base` in `.factory/config.json`; if none, the repo's `main` or `master`) and pull. Exception: a plan that follows up a stopped build starts on that build's branch; `factory start` accepts that and puts both in one merge request. Then run `factory start $ARGUMENTS`. If it refuses, tell the user why and stop.
- If it prints "try N at the same goal" (earlier plans have the same goal in their title, follow-up suffixes like "after the stopped 006 build" ignored), tell the user. At try 3 or more, stop before Task 1 and ask whether to build anyway: repeated stops on one goal usually mean the design needs to change, not the plan.
- It creates the branch `feat/<plan>` and lists the tasks. If it says "Resuming", continue with the first task that is not committed (`factory status`).

## 2. For each task, in order
1. Run `factory route <task>`. It prints the `model:` and `effort:` for this attempt, chosen from the task's size and how many attempts failed. Each size has a ladder of three tries: small Sonnet xhigh, Opus high, Fable high; medium Opus medium, Opus high, Fable high; large (async, dispose, timers or several projects) Opus high, Fable high, Fable xhigh; hardest (threads, locks, SIP, RTP, audio or sockets across more than one project, or 8+ non-test files) Opus xhigh, Fable high, Fable xhigh. No first try runs on Fable. If the Agent tool refuses the `fable` model (the account has no access), run that implementer on `opus` with `xhigh` effort instead (`high` where Fable would run at `medium`) and tell the user once to add `"fable": false` to `.factory/config.json`. Then launch a **fresh `implementer` subagent** with exactly that model and that effort (the Agent tool's `model` and `effort` inputs; this skill is your instruction to set them), and give it only: the plan path, the task number, and the referee path `${CLAUDE_PLUGIN_ROOT}/scripts/factory.cs`. **Run every implementer in the foreground** (never `run_in_background`): you have nothing else to do until it reports, and a background implementer makes the session reply early, which wakes the Stop hook again and lets other hooks hold back the result. Run `factory route` again before every new implementer, including after a failed check or review.
2. When it reports:
   - **PASS**, and `.factory/config.json` names a `reviewer` agent (optional; without one, the review of the whole feature in step 3 is the review): launch that agent (fresh, read-only) on the task's uncommitted changes (`git diff HEAD` plus new files) with the task number and the output of `factory task <task>` (not the whole plan), on the model in `"models": {"reviewer": "<model>"}` if set, otherwise Sonnet. It checks the project's own rules. Then record its verdict:
     - no real problems: `factory review <task> --pass`, then `factory commit <task>`.
     - real problems: `factory review <task> --fail "<one-line summary>"`, and send the findings to a **new** implementer for the same task. If `factory` exits with code 2, go to step 5.
   - **PASS** and no `reviewer` configured: run `factory commit <task>`.
   - If the commit is refused (files changed, secrets found), send the problem to a new implementer for the same task.
   - If the implementer reports **TEST_WRONG** (a test contradicts the plan), do not let a new implementer bend the code to it: run `factory stop "task <N>: test contradicts the plan: <one line>"` and go to step 5. The plan needs fixing in `/spec`.
   - **STOP**, or `factory` exits with code 2: go to step 5 (Needs you). Do not try to fix it yourself.
3. Tell the user one line per task: "Task 2 of 5 done (attempt 1)."

Never edit code yourself, never commit with git directly, never change the plan. The hooks block the last two.

**One run, no questions.** The user approved the plan; from here, run to the end without asking them anything. The only reasons to stop and talk to them are the ones the referee decides: `STOP` / exit code 2, a refused `start`, or a missing or signed-out `glab`/`gh`. Each ends the run with one message (step 4 or 5).

## 3. Code Evaluation (whole feature): review first, fix in this build, then one full check
When `factory commit` says "All tasks done", the review comes **before** the full check (v0.3.0), so the slow check runs once, on the code that goes to the merge request:
1. **Review:** launch a subagent (fresh, read-only) that runs the `/code-review` skill on this branch against the base branch (`base` in `.factory/config.json`, otherwise `base` in `.factory/state.json`). Only correctness problems and requirement gaps count, not style. Also ask it to look at every task the referee marked "tests changed after red" (`.factory/state.json`, `tests_changed_after_red`), at code that only special-cases the test inputs, and, when the plan has Design lines, at whether the screens match them. Run this review in the **background** (`run_in_background`) and do item 4 below (plan coverage) while it runs; it only reads. Wait for its result before item 2. Every other agent in this skill runs in the foreground.
2. **Real problems found: fix them in this build (up to two rounds).** For each real correctness problem or requirement gap, run `factory fix "<the finding, with its example data>"` (or `factory fix --file .factory/note.txt` for a finding with quotes). Each becomes a fix task (`F1`, `F2`, ...). Build each exactly like a plan task (step 2: `factory route`, a fresh implementer with the task id, its review if configured, `factory commit`). Then review again, the same way, but only the fix commits.
   - **Second review finds something small** (a test that no longer guards code a fix moved, or at most 2 small code problems): that is fix round 2. Run `factory fix` for each (at most 2), build them the same way, and review only those commits once more (v0.3.2).
   - Stop instead (`factory stop "<one-line reason>"`, then step 5) when a finding needs the user's decision (the plan is wrong or two requirements clash), when `factory fix` refuses (more than 5 fix tasks in all, more than 2 in round 2, or a third round), or when the review after round 2 still finds a real problem. Record each finding with `factory note` first.
3. **Full check, once:** `factory final-check`. With `"final_check": "ci"` in config (v0.4.1) it runs only the `"final_check_local"` command, because the merge request's pipeline runs the full suite; say so in the final message and that the MR is merged only when its pipeline is green.
   - `PASS`: go on.
   - `FAIL` with "One repair try": launch a **new `implementer`** on Opus at high effort with the plan path, the referee path and this instruction: "Repair: make the full check pass. The problems are in `.factory/last-check.txt` under NEW problems. Fix the code, not the tests, unless a test is wrong (then report TEST_WRONG). Don't run `factory check` or commit." Then run `factory final-check` again; on a pass it commits the repair.
   - `STOP` (exit 2): go to step 5.
4. **Plan coverage:** every task in the plan is committed and every Given/When/Then has a test. The end-to-end check in the plan: run it if it can be run automatically, otherwise list it for the user's `/verify`.
5. **ADR gaps:** list new dependencies or new patterns in the diff that no ADR in the `adrs` folder covers (`.factory/config.json`, default `docs/adr/`). For each, write a short ADR with `Status: Proposed` there, in that folder's format, and commit them: `git commit -m "docs: proposed ADRs"`. The user accepts or rejects them in the PR.

## 4. Pull request (Done)
1. Run `factory finish`. It records the metrics in `.factory/metrics.jsonl` and writes `.factory/pr-body.md`. It reuses the passing `final-check` when only docs changed since; otherwise it runs the full check again (with the same one repair try). If it refuses because the project structure changed but `CLAUDE.md` did not, add each thing it names (new project, folder or package, one line on what it is for) to the project structure part of `CLAUDE.md`, commit with `git commit -m "docs: CLAUDE.md structure"`, and run `factory finish` again.
2. Replace "<filled in by /build>" in `.factory/pr-body.md` with: the review result (and what the fix tasks fixed), the ADR gaps found, and the end-to-end check for `/verify`.
3. Push the branch: `git push -u origin feat/<plan>` (allowed by the onboarded settings, so no prompt; pushing to the base branch stays denied).
4. Open the pull request (GitHub) or merge request (GitLab): `factory open-pr`. The referee picks the host from the origin URL (or `host` in `.factory/config.json`) and targets the `base` branch. If it says the CLI is missing or not signed in, tell the user the exact command it printed (`glab auth login` or `gh auth login`) and stop; the branch is already pushed.
5. **Context proposals:** follow steps 1 to 3 of `${CLAUDE_PLUGIN_ROOT}/skills/wrap-up/SKILL.md` for this build (at most 3, each with evidence). Never edit `CLAUDE.md`, `.claude/` or the spec template yourself for this; the hooks lock `.claude/` during the build anyway.
6. Tell the user in ONE message: the PR or MR link, the numbers in one line, the retro file `factory finish` printed, how many context proposals you saved, and "Run `/verify`, read the diff, merge it yourself, and run `/retro` while you are there: the next build waits for its decision."

## 5. Needs you (STOP)
- Run `factory finish` so the stop is counted in the metrics (no PR is opened; it skips the full check, so it is quick). It writes the retro, and saves the unfinished attempt (files changed but not committed) in a git stash named `<feature> task N attempt M`, so the folder is clean for the next build. The retro's notes say which stash it is.
- Save everything the follow-up `/spec` needs (each review finding with its example data, decisions to make, test cases that broke an attempt) with `factory note`, one call per finding. A finding with quotes or example data goes through a file so the shell can't cut it: write it to `.factory/note.txt`, then `factory note --file .factory/note.txt`. It goes into the retro, which survives the session, `/clear` and an unmerged branch. Never put build findings in the session scratchpad, a temp folder or only in your reply: those disappear.
- Context proposals: follow steps 1 to 3 of `${CLAUDE_PLUGIN_ROOT}/skills/wrap-up/SKILL.md`. A stop often shows a rule or fact in `CLAUDE.md` that misled the implementer.
- Tell the user, in plain words: which task or check stopped, the reason (from `factory status` and `.factory/last-check.txt`), and that the committed tasks are on the branch and the unfinished attempt is in the stash `factory finish` named.
- Suggest the next step: usually the plan was unclear, so rerun `/spec` for this feature with what was learned. Point to the retro file `factory finish` printed and `/retro`: the next build waits for its decision.
- This is the only message of the run. Do not ask the user anything earlier: everything between plan approval and this point runs without them.
