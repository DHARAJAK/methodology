---
name: onboard
description: Prepare this repo for the methodology, once per repo. Checks CLAUDE.md, sets up one check command, saves a baseline of existing failures, adds safety settings and a secrets scan.
disable-model-invocation: true
---

# /onboard

Run once per repo, before the first `/spec`. The plugin's files are in `${CLAUDE_PLUGIN_ROOT}`. Work through the steps in order.
Tell the user what you found at each step in one or two plain sentences.
**Never fix existing failures here.** Onboarding only records how things are today.

## 1. Start safely
- Confirm this is a git repo and the working tree is clean. If not, stop and ask the user to commit or stash.
- Create a branch: `chore/onboard`.

## 2. CLAUDE.md
- Check that `CLAUDE.md` exists at the repo root.
- If it is missing, stop and tell the user to add it from their CLAUDE.md project. Only if they ask, run `/init` to draft one instead.
- Do not rewrite their CLAUDE.md. You may only add the "Check command" line in step 3, after the user agrees.

## 3. One check command
The methodology needs ONE command that runs every standard check and exits non-zero on failure.
- If CLAUDE.md already names it, use that.
- Otherwise, detect the stack from the files (for example `*.sln`/`*.csproj`, `package.json`, `pyproject.toml`, `go.mod`) and find the real commands for: build, tests, lint or analyzers, format check, type check.
- Propose one wrapper and ask the user to confirm:
  - `make check` if `make` is available, as a `check` target in the `Makefile`
  - otherwise a script: `./check.sh` (macOS/Linux) or `./check.ps1` (Windows)
- Example for .NET: `dotnet build -warnaserror` (only if the repo already builds cleanly), `dotnet test`, `dotnet format --verify-no-changes`.
- Once agreed, add one line to CLAUDE.md under a heading "Check command", and write `.factory/config.json`:
  ```json
  { "check": "make check", "onboarded": "<YYYY-MM-DD>" }
  ```
- **Branching (v0.4.0):** ask the user once: "Gitflow (develop, release and hotfix branches, main = what is live) or simple (every feature goes straight into one branch)?" Recommend Gitflow for a product that is deployed to users, simple for a library or a tool.
  - Gitflow: add `"branching": "gitflow"`, plus `"base": "<develop branch>"` if it is not `develop` and `"main": "<live branch>"` if it is not `main`. If develop does not exist yet, offer to create it from main and push it. Add one line to CLAUDE.md under "Branches": "Gitflow: features from and into develop (/spec makes feature/<NNN>-<name>), harness/* into develop, main only changes through release/* and hotfix/* (/release), tags vX.Y.Z on main." Tell the user to protect develop and main on GitLab/GitHub (merge requests only), the rule no local setting can bypass.
  - Simple: if pull or merge requests target a branch other than `main` (for example `poc/main`), add `"base": "<branch>"`. If the origin URL does not show whether the host is GitLab or GitHub (for example a self-hosted server), add `"host": "gitlab"` or `"host": "github"`.
- If the repo already keeps specs or ADRs somewhere other than `specs/` and `docs/adr/` (CLAUDE.md or the folders show it), add `"specs": "<folder>"` and `"adrs": "<folder>"` so `/spec` and `/build` use them. The referee only builds plans in the `specs` folder, and the hooks lock that folder during `/build`. If the repo has its own spec template, tell the user `/spec` writes plans in the plugin's format (the referee reads its `### Task N:` headings), and suggest they move any project-specific fields into the plan's Design section.
- **How the check is used (v0.2.0):** each task attempt runs only tests: the task's own test command (the one `red` saw fail) and the test commands of the tasks already committed in the same feature. The full `check` runs once, at the end (`factory final-check`), with one repair try before the build stops. So the check may be slow, but keep it complete. Tell the user about the per-test time budget: a done-when test slower than 2 seconds fails the check unless tagged `[Trait("Category", "Slow")]` (`"test_budget_seconds"` changes it; 0 turns it off). Failed tests in files the work did not change are re-run once alone; turn that off with `"flaky_rerun": false`. If the repo's CI pipeline runs the full test suite on every merge request, ask whether to move the full suite there: add `"final_check": "ci"` and `"final_check_local": "<command for what CI can't run, such as Windows-only tests, build and format>"` (v0.4.1).
- **Look before building (v0.3.0):** add `"references": []` to `.factory/config.json`, and ask the user for places where existing solutions live (a sister project's folder such as a DialSoft checkout, or a URL); put each in the list. If the product has a finished design (an HTML file, an export), add `"design": "<its path>"`; when the design moves or changes, that one line is updated. With either key, `/spec` runs a reuse agent (library docs for the versions in use) and, for screens, a design agent, and every task in a plan needs a `Reuse:` line (and a `Design:` line when there is a design). Web search and reading docs sites are allowed in the settings below; add `WebFetch(domain:<site>)` lines for other libraries' docs.
- If the repo has its own review agent in `.claude/agents/` (one that knows the project's rules), add `"reviewer": "<agent name>"`. `/build` then runs it on every task before committing, and the referee refuses to commit a task without a passing review. Without one, only the whole-branch `/code-review` at the end runs. A per-task reviewer adds a model run per task and its "fail" costs a try; suggest it only when the project has rules the end review would miss.

## 4. Baseline of existing failures
- Run the check command once. Do not fix anything, even if it fails.
- Save the full output to `.factory/baseline.txt`.
- Save a summary to `.factory/baseline.json`:
  ```json
  {
    "date": "<YYYY-MM-DD>",
    "commit": "<git sha>",
    "exit_code": 1,
    "failing_tests": ["<test names>"],
    "lint_problems": 0,
    "warnings": 0
  }
  ```
- Later checks fail only on problems that are NOT in this baseline.
- If the check cannot run at all (missing SDK, broken build), stop and tell the user what is missing.

## 5. Safety settings
- Copy `${CLAUDE_PLUGIN_ROOT}/templates/settings.json` (from the methodology plugin) to `.claude/settings.json` in the repo.
- If the repo already has one, merge: keep every existing rule and add the template's `allow`, `deny` and `ask` rules and its `defaultMode`. Never remove a rule, with one exception: remove an old `ask` rule `Bash(git push *)` / `PowerShell(git push *)` (from plugin 0.1.5 or earlier), because ask beats allow and it would stop every `/build` at the push. Keep any hooks it already has, such as a Stop hook that runs the check: they run alongside the plugin's hooks.
- What the template does for a one-flow `/build`: edits are accepted without prompts (`defaultMode: acceptEdits`; the hooks still guard the plan and `.factory/`), the referee and test commands run without prompts, and `git push` to a `feat/*` branch is allowed. Pushing to `main`/`master` or with `HEAD:` stays denied. Tell the user to also protect the base branch on GitLab/GitHub, the only rule no local setting can bypass.
- The template also lets everyday work run without prompts: `dotnet build/test/restore/format/clean/run` (this covers every `factory` command), read-only git, `git add/commit/switch/fetch/pull`, `git checkout -b`, `git stash` (save, list, show, apply) and `gitleaks`. Destructive git stays denied: `git reset --hard`, `git clean`, `git branch -D`, `git checkout -- <file>`, `git restore`, `git rebase`, `git stash drop/clear`, force and delete pushes. Secrets (`.env`, `*.pem`, `*.key`, `secrets/`) cannot be read. Accepting a context proposal (`factory proposal N --accept`) always asks the user: that prompt is their approval.
- Add one more allow rule, twice (`Bash(...)` and `PowerShell(...)`), for the exact check command from step 3 if the template does not already cover it, for example `PowerShell(pwsh -NoProfile -File ./check.ps1 *)`.
- Tell the user: for even fewer prompts, press Shift+Tab in Claude Code to switch to auto mode if their plan shows it. Never suggest `--dangerously-skip-permissions`.
- The template has every command rule twice, as `Bash(...)` and `PowerShell(...)`, because on Windows Claude Code may run commands through PowerShell. Keep both.
- Show the user the final `allow`, `deny` and `ask` lists.

## 6. Secrets scan at pre-commit
- Copy `${CLAUDE_PLUGIN_ROOT}/templates/pre-commit` to `.githooks/pre-commit` in the repo, make it executable, and run `git config core.hooksPath .githooks`.
- If the repo already has a `.githooks/pre-commit`, compare it with the template. If it does only the gitleaks scan, replace it with the template (which adds the `/build` commit guard). If it does more, add the template's `/build` guard block to the top of it and keep the rest.
- Add the line `.githooks/* text eol=lf` to `.gitattributes` (create it if missing), so Windows line endings never break the hook script.
- Check that `gitleaks` is installed (`gitleaks version`). If it is not, do NOT install it yourself: tell the user how (for example `winget install gitleaks`, `brew install gitleaks`), and note it in the summary.

## 7. Ignore and commit
- Add to `.gitignore`: `.factory/state.json`, `.factory/last-check.txt`, `.factory/pr-body.md` and `.factory/baseline.txt` (the raw output holds local paths and the user name). Commit `.factory/config.json`, `.factory/baseline.json`, `.gitattributes` and later `.factory/metrics.jsonl` (numbers only, no code or prompts).
- For typed languages (C#, TypeScript, Java, Go...), suggest the user check `/plugin` for a code-intelligence plugin for their language.
- Commit everything on `chore/onboard` with the message `chore: onboard repo for the methodology`. Do not push.

## 8. Summary for the user
End with a short summary:
- Check command: `<command>`
- Baseline: `<N failing tests, N lint problems, N warnings>` (or "clean")
- Safety rules added: `<count>`
- Secrets scan: on / needs gitleaks installed
- Next step: review the branch, merge it, then run `/spec` for your first feature.
