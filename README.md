# methodology (Claude Code plugin)

Spec-first agentic coding with Claude Code, for .NET repos: `/onboard`, `/spec`, `/build`, a referee script that counts attempts and refuses failing commits, hooks Claude cannot skip, and quality metrics. Design and decisions: ADR-001 to ADR-015.

## Install (once per laptop)
In Claude Code:
```
/plugin marketplace add <github-user>/methodology
/plugin install methodology@methodology
```
Restart Claude Code. Update later with `/plugin marketplace update methodology`.

Needs: git, the .NET 10 SDK (one that matches the repo's `global.json`, because the hooks and referee run with `dotnet run` inside the repo), `glab` for GitLab or `gh` for GitHub (signed in; the referee picks one from the origin URL), gitleaks (recommended). Hooks run without a shell, so Git Bash is not required for them.

## Use in a repo
1. Make sure the repo has a `CLAUDE.md`.
2. `/onboard` once. Review and merge the `chore/onboard` branch. It adds `.factory/` (check command, baseline, metrics), `.claude/settings.json` (safety rules) and `.githooks/pre-commit` (secrets scan).
3. Size each piece of work:
   - **Tiny:** just ask, run the check, commit.
   - **Bug:** failing test first, fix, check, PR.
   - **Medium:** plan mode, Ctrl+G to edit, build, check, PR.
   - **Feature:** `/spec <idea>`, approve, `/clear`, `/build specs/<file>` (or the `specs` folder set in `.factory/config.json`). The build runs to the end without asking you anything; you get one message (and a Windows notification) when the MR is ready or the build needs you. Then `/verify`, merge the MR yourself, and run `/retro`.
4. Context stays true: after every build (and when you type `/wrap-up` after any other session) Claude saves up to 3 **context proposals** for `CLAUDE.md`, `.claude/rules/`, the spec template or the roadmap, each with evidence (`factory propose`). It never edits those files itself, and the hooks lock `.claude/` during a build. Every session start reminds you of the ones waiting; in `/retro` you accept or reject each, and accepting asks you to approve the command, so only you can say yes. Accepted harness changes go on one `harness/context-<date>` branch.
5. After every build, `/retro` turns the worst problem into ONE change (`factory decide`). The next `/build` waits until that decision is recorded. `factory report` shows whether each change moved its number, and `factory report --days 30 --html` opens them as a page with a chart per number across builds. Label bugs found after merge `escaped`.

If a skill name clashes with another plugin, use the full name, e.g. `/methodology:spec`.

## What's inside
| Path | What it does |
|---|---|
| `plugins/methodology/skills/onboard` | `/onboard`: check command, baseline, safety rules, secrets scan |
| `plugins/methodology/skills/spec` | `/spec`: interview, glossary, plan with Given/When/Then, approval checklist |
| `plugins/methodology/skills/build` | `/build`: one fresh subagent per task, referee, per-task project review, Code Evaluation, PR; one uninterrupted run |
| `plugins/methodology/skills/retro` | `/retro`: sort what went wrong into a bucket, pick ONE change, record it with `factory decide`; then accept or reject the waiting context proposals |
| `plugins/methodology/skills/wrap-up` | `/wrap-up`: at the end of a session, propose up to 3 changes to CLAUDE.md, rules or docs, each with evidence (`/build` does this itself) |
| `plugins/methodology/agents/implementer.md` | Builds one task, test first (proves the test fails with `factory red`) |
| `plugins/methodology/scripts/factory.cs` | The referee: start (with plan checks and the retro gate), red, check, review, commit, status, stop, finish (writes the retro), open-pr, decide, report |
| `plugins/methodology/scripts/hooks.cs` | Lock the plan, no raw commit, format `.cs`, no finishing with open tasks, Windows notification when a build ends or Claude waits |
| `plugins/methodology/hooks/hooks.json` | When each hook runs (only in onboarded repos) |
| `plugins/methodology/templates/` | Safety settings and pre-commit hook that `/onboard` copies into a repo |
| `plugins/methodology/scripts/test-factory.ps1` | Tests the referee in a throwaway repo |
| `plugins/methodology/scripts/test-hooks.ps1` | Tests the hooks and the git commit guard |

Status: on Windows with the .NET 10 SDK, the referee passes `test-factory.ps1` and the hooks and git commit guard pass `test-hooks.ps1` (v0.1.5). Both run automatically on a Windows machine for every PR and push to `main` (`.github/workflows/test.yml`); a red tick means a guard rail has a hole. The `/spec`, `/build` and `/onboard` flows, and real `glab`/`gh` calls, are not yet tested end to end.

## How test-first is enforced
Prompts guide; hooks and gates enforce. The implementer is told to write tests first, the referee refuses `check` until `factory red` saw those tests fail, and only `factory commit` may commit during `/build`. That last rule is held by two layers: a Claude Code hook that blocks `git commit` (including `git -C . commit` and `--no-verify`), and a git `pre-commit` guard that refuses any commit during a build without the referee's marker, however it was started. Guard hooks fail closed: if they cannot read their input, they block. Remaining limit: something that rewrites `.factory/state.json` from a shell could forge the referee's records; the per-task reviewer and the merge request review are the backstop.

## How the workflow improves itself (ADR-016)
After every build, passed or stopped, `factory finish` writes a retro: each task's attempts, whether test first ran, the reviewer findings text, the check failures, dependencies not in the plan, and a docs warning. It's kept in the shared git folder (`.git/factory/retros/`), so it survives a stop on an unmerged branch, all worktrees see it, and it's never pushed. `/retro` sorts each problem into spec gap, harness gap, rule gap or model slip, and you pick ONE change, preferably a check in code. `factory decide` records it with its number before; `factory start` refuses the next build until that's done; `factory report` shows the number after. To keep token use down, each implementer (its model is picked per task by `factory route`, see below; the reviewer runs on Sonnet unless `"models": {"reviewer": "..."}` in `.factory/config.json` says otherwise) reads only its own part of the plan through `factory task N`, and `factory start` warns when a plan is over 2,500 words. `factory start` also warns when a plan has the same goal in its title as an earlier plan, ignoring suffixes like "(after the stopped 006 build)" ("try 3 at the same goal"); `report` counts these repeat tries: a goal that keeps stopping usually needs a different design, not another spec. Before each `factory check`, the referee fixes spacing and line endings of the `.cs` files the task changed (`dotnet format whitespace`; turn off with `"format": false` in `.factory/config.json`). A check that fails only on a compile error, formatting or a locked file is not one of the 3 attempts; 5 such failures on one task stop the build, and `finish` records them as `mechanical_failures`. `finish` also refuses a finished build that added a project or solution file, a new top-level folder or a new package without changing `CLAUDE.md` (or a file in `.claude/rules/`): every new session starts from CLAUDE.md, so it has to show the repo as it is now. It names what changed; `/build` adds it to CLAUDE.md, commits, and runs `finish` again. Turn off with `"claude_md_check": false`. Before each implementer starts, `factory route N` picks its model and effort from the task in the plan (v0.1.28). The task's size picks a ladder of three tries, one per allowed attempt, and each real failed attempt moves the next implementer one step along it, always to a setting that thinks harder:

| Size | Try 1 | Try 2 | Try 3 |
| --- | --- | --- | --- |
| small | Sonnet xhigh | Opus high | Fable high |
| medium (3+ files, an input → output table, several tricky scenarios) | Opus medium | Opus high | Fable high |
| large (async, dispose, cancel, timers, or more than one project) | Opus high | Fable high | Fable xhigh |
| hardest (threads, locks, SIP, RTP, audio, sockets or codecs in a task with more than one project, 5+ files or 2+ tricky scenarios; or any task with 8+ files) | Fable medium | Fable high | Fable xhigh |

Fable is Anthropic's most capable model, about twice the price of Opus. `"fable": false` in `.factory/config.json` runs Opus instead, for accounts without Fable (Fable medium as Opus high, Fable high and xhigh as Opus xhigh). `factory route` records each attempt's model and effort ("opus high"), and `finish` records attempts and first-pass rate per model, plus `attempts_by_setting` and `first_pass_rate_by_setting` per model and effort, so a retro can tell which settings pay off. `"models": {"implementer": "..."}` fixes the model for every try and keeps only the ladder's effort, so leave it out unless you mean to turn model choice off; `"model_routing": false` turns sizing off. To show where build time goes, the referee times every check (`check_minutes_per_task`) and records the longest gap between two referee calls on a task (`longest_gap_minutes`: an implementer that was stuck, or a build waiting for a prompt or a sleeping laptop). The retro lists both per task and explains any task over an hour; `factory report` shows them across builds. When a build stops, `factory finish` saves the unfinished attempt in a named git stash (`<feature> task N attempt M`, noted in the retro), so the next `factory start` finds a clean folder; `/build` saves what the follow-up spec needs with `factory note` into the same retro (never a temp folder), `/spec` reads it, and the follow-up may start on the stopped branch so both land in one merge request.

**Faster checks (v0.1.27).** Two things cut the time spent in checks without dropping any test. First, with `"check_affected": "<command with {tests}>"` in `.factory/config.json`, each attempt runs only the test projects its changes can reach: the projects that own a changed file plus every project that references them (a change to `Domain` still runs everything that uses `Domain`). A change to a repo-wide file (`Directory.Build.props`, `global.json`, a solution or a script), or one that reaches every test project, runs the full check. `factory finish` always runs the full `check` once before the merge request and STOPs the build if it finds a new problem, so nothing reaches you that the full suite did not pass. This is how Google (TAP) and Microsoft (Test Impact Analysis) keep big suites fast. Second, when a test fails in a file the task did not change, the referee re-runs that one test alone (`dotnet test <project> --no-build --filter FullyQualifiedName=<test>`). If it passes, the attempt is not used up; the test is listed as flaky in the retro and in `.git/factory/flaky.jsonl`, and `finish` counts `flaky_passes`. A test that fails twice, more than 3 failed tests at once, or a failure in a file the task changed is a real failure. Turn the re-run off with `"flaky_rerun": false`. `finish` also counts `affected_checks`.

The first round of changes (from the first real build, which stopped on log masking) is built in: `factory start` refuses a plan where a task has no `Scenario: Tricky:` (or `Tricky inputs: none (reason)`), where the "Differences from existing behaviour" section or the glossary is missing, or which mentions a file that doesn't exist, isn't in a task's Files line, and isn't marked (new). Since v0.1.26, `/spec` interviews from a fixed **gap checklist** (interrupted, two at once, slow or down, old data, session ends, who else uses it, typed input), shows what it worked out from the code as "I assumed ..." for a quick yes/no, and asks only the real decisions with no question cap; `factory start` refuses a task without the checklist, an `n/a` without a reason, fewer Tricky scenarios than cases that apply, or any `NEEDS DECISION` left in the plan.

The second round (from build 002, which stopped on the same log masking) adds three things. A task that parses, masks, redacts, escapes, normalizes or validates text needs an exact `| Input | Output |` table of at least 5 rows; `/spec` builds it with an adversarial pass you approve row by row. The end-to-end check must be owned by a task (`Scenario: End-to-end:`), so it gets a test. Files that were untracked before the build stay out of task commits. `factory note --file` keeps findings with quotes intact.
