---
name: spec
description: Turn a feature idea into an approved plan with Given/When/Then done-whens, by interviewing the user. Use for features with new behavior and several tasks.
disable-model-invocation: true
argument-hint: "<the idea in 2-3 lines>"
---

# /spec

Turn the idea in `$ARGUMENTS` into an approved, committed plan.
**Folders:** plans go in the `specs` folder and ADRs in the `adrs` folder named in `.factory/config.json` (defaults `specs/` and `docs/adr/`). Below they are written `<specs>/` and `<adrs>/`.
**You are read-only until step 5.** Read code freely, but do not create or change any file before the plan is approved.

## 0. Check the size first
If the idea is a tiny change, a single bug, or a medium change with an obvious approach, say so and suggest the lighter path (just ask / failing test first / plan mode). Continue only if the user confirms it is a feature.

## 1. Idea
- Restate the idea in 2-3 lines and ask the user to confirm.
- **Look before you plan: four read-only agents at the same time** (one message with four Agent calls, each in the **background** with `run_in_background`; wait for all four before asking the user anything), so your questions are informed, the plan respects existing decisions, and nothing is built that already exists:
  0. **Already built** (v0.4.2): the `feature-scout` agent of this plugin, with the idea (and, for a design-driven idea, the design file and the screens it names). It answers one row per part of the idea: **Built**, **Built, differs** or **Missing**, with the file and line, the tests that cover it, and what the plan should do (reuse, smallest change, or new).
  1. **Code:** the Explore subagent reads the relevant code, `CLAUDE.md` and `<adrs>/`.
  2. **Reuse:** the `reuse-scout` agent of this plugin, with the idea, the output of `factory design` (libraries with versions, reference projects) and `docs/libraries.md` if it exists. It answers, with docs links: does a library we already use, or a reference project, already do this, and what is the recommended way to write it?
  3. **Design** (only when `factory design` shows a design file and the idea touches a screen): the `design-checker` agent of this plugin, with the idea and the design file path. It lists what the screen must show (layout, words, colours, icons, states) as checks you can turn into Given/When/Then.
  Run `factory design` first. If it says the design file is NOT FOUND, ask the user for the current path before planning screens.
- If this follows up a stopped build, read its retro (`git rev-parse --git-common-dir`, then `factory/retros/<feature>.md`): the Evidence and "Notes for the next spec" sections are your brief. Every finding there needs a task or a line in Out of scope. If the notes name a git stash with the unfinished attempt, ask the user whether to build on it or start fresh. To build on it, tell them to run `git stash apply` for it and commit it (`git commit -m "wip: <feature> task N"`) before `/build`, and write the tasks to finish that code.

**Build on what exists.** Show the user the feature-scout table before the interview and let them correct it. Then: a **Built** part gets no task (name it once under Scope as already built); a **Built, differs** part gets the smallest task that changes the existing code, and that task's Files are the existing files; only a **Missing** part gets new code. If every part is Built, say so and stop: there is nothing to plan. Put the corrected table in the plan under `## Already built`.

## 2. Interview: the gap checklist
Research on coding agents shows they uncover less than half of a user's hidden requirements when they interview free-form, and they miss behaviour gaps more than simple ones. So work from a fixed list, not from memory.

**a. Sketch the tasks first** (in your head or your reply, not on disk). Aim for **2 to 4 tasks** per feature: each a slice a user would notice, a few files, done in one fresh subagent. A task costs a fixed setup (a fresh agent reads the rules and code, red, check, commit), so do not split work that fits in one.

**b. Fill the gap checklist ONCE for the whole feature, from the code** (Explore subagent if needed). For each case below, write what happens, or `n/a (reason)`, and for each case that applies, the task whose test covers it:

| Case | Ask yourself |
|---|---|
| Interrupted | The user cancels, closes the window, signs out, or the call ends while this runs. What is left half-done? |
| Two at once | Double press, two requests in flight, an older answer arriving after a newer one, two windows. Which one wins? |
| Slow or down | The server, network, device or SIP line is slow, refuses, times out or never answers. What does the user see? |
| Old data | Values saved before this change (database rows, settings files, cached tokens) that the new rule or format now rejects or reads differently. |
| Session ends | The login expires, the role changes, or a temporary password is reset mid-flow. Is every piece of session state cleared? |
| Who else uses it | Other code, tests, docs or settings that read, call or reference what this task changes, renames or deletes (search the repo). |
| Typed input | Text the user types or pastes (search, filter, parse, validate). If it applies, it needs the exact input -> output table (step 3). |

**c. Show your answers as assumptions, all at once:** one numbered list "I assumed: ...", for everything the code answered. The user replies with the numbers that are wrong. This is quick for them and catches wrong guesses before they become code.

**d. Ask only the real decisions, one at a time** (the `AskUserQuestion` tool when available), hardest and most consequential first. Offer 2-4 likely answers plus "other". Ask in terms of what the user will *see* ("the call ends and shows 'Disconnected'"), not code. There is no question limit: stop when no checklist row is blank. Also cover who uses it and why, the main flow, out of scope, and anything needing a new dependency or decision.

**e. Never guess an open question.** If the user says "you pick", pick, and write it under Assumptions as "Claude chose X because Y". If something can't be answered now, write `NEEDS DECISION` next to it: `/build` refuses a plan that still has one, so it is answered or moved to Out of scope before approval.

Build a **glossary** as you go: the customer's words and what each means (for example "Cart = items picked but not paid for"). Use those words exactly in the plan.

## 3. Plan file
- Write the plan in your reply first (not to disk yet), using `plan-template.md` next to this skill.
- 2 to 4 tasks, each small enough for one fresh subagent: a few files, one behaviour a user would notice.
- Every task has at least one done-when written as **Given / When / Then**, with real example input and a result a user would notice. No vague ones like "login works".
- Name the files and interfaces each task touches, what is out of scope, any new dependency, any decision that needs an ADR, and one end-to-end check for the whole feature.
- **Every task gets a `**Reuse:**` line** from the reuse agent and the feature-scout: the existing app code it builds on (file and method, from the feature-scout table), the library call or reference code it uses, with the docs link (for example ``Reuse: SIPSorcery `SIPUserAgent.Hold()` (https://...)``), or `build new because <reason>`. When `.factory/config.json` has `"design"`, **every task also gets a `**Design:**` line**: the design file, the part of it, and its date (for example `Design: softphone-design.html, "Incoming call" panel (2026-12-10)`), or `n/a (<reason>)` for a task with no screen. A task whose Files include screen files (`.axaml`, `.xaml`, `.html`, `.css` ...) can't be `n/a`. `/build` refuses a plan without these lines. The design agent's checks become that task's Given/When/Then.
- The plan has ONE `## Gap checklist` section (the 7 rows from step 2, each answered or `n/a (reason)`, with a Task column naming the task that tests each case that applies). That task gets one `Scenario: Tricky:` per case it owns, so each case gets a test. List differences from existing behaviour (or "none"). `/build` refuses a plan without these (missing rows, `n/a` without a reason, a case that applies with no task, a task with fewer Tricky scenarios than the cases it owns, or any `NEEDS DECISION`), and refuses a plan that mentions a file that doesn't exist and isn't in a task's Files line or marked (new).
- **Adversarial pass, for any task that parses, masks, redacts, escapes, normalizes or validates text** (`/build` spots these by those words). Before approval, play the attacker: list at least 5 awkward inputs for the task (other spellings and casing, quotes and escaped quotes, JSON and `key=value` forms, separators such as `:` `=` `=>` `:=`, numbers in names, spaces, empty values, line breaks, very long input, and every case a past retro or review found). Ask the user to accept, change or drop each one, one question at a time. Each accepted input becomes a row of an exact table in the task's Done-when, with the exact output, not a description:
  ```
  | Input | Output |
  |---|---|
  | `password2=hunter2` | `password2=***` |
  ```
  `/build` refuses such a task with fewer than 5 rows, unless it says `Input table: none (<reason>)`. When a decision is the user's (is `nonce` a secret?), ask it here; never leave it for the build.
- The end-to-end check belongs to a task: write it again in that task as `Scenario: End-to-end: ...`, so it gets a test. `/build` refuses a plan whose end-to-end check no task owns (unless the section says `none (<reason>)`).

## 4. Approve
- Before approval, launch a **fresh edge-case reviewer** (a general-purpose subagent, read-only, in the foreground) with only the plan text and the repo: "Find cases in the gap checklist that are wrong or missing for this codebase." Add a Tricky scenario for each real one, or ask the user about it.
- Check the approval checklist at the end of the template yourself. Show the user the plan with the checklist result in ONE message: "All items pass" or the numbers that fail and why. The user approves, or replies with what to change. Do not walk through the items one by one.
- If anything fails, or the user says "not yet", go back to step 2 for the missing part. The user can also edit the plan directly (Ctrl+G).
- Continue only when the user clearly says the plan is approved.

## 5. Record
Only now may you write files:
- Get the number from the referee: `factory next-number <short-name>` (written `factory` as in /build: `dotnet run "${CLAUDE_PLUGIN_ROOT}/scripts/factory.cs" -- next-number <short-name>`). It looks at the plans on every branch and reserves the number for all worktrees on this PC, so two sessions never use the same one. Use the number it prints, unless the user set one by hand.
- **Gitflow** (`"branching": "gitflow"` in `.factory/config.json`, v0.4.0): before saving, switch to the base branch (`base`, default `develop`) and pull, then create the plan's own branch `feature/<NNN>-<short-name>` from it. Save and commit there (below), then push it: `git push -u origin feature/<NNN>-<short-name>`. `/build` starts from this branch, and the plan and the code go into develop in ONE merge request. Never start the plan branch from another feature branch.
- Save the plan to `<specs>/<NNN>-<short-name>.md`, with `Status: Approved <YYYY-MM-DD>`.
- Add what the reuse agent found that is new to `docs/libraries.md` (create it if missing): one line per finding, `<library> <version>: <job> -> <call or pattern> (<docs link>)`. The next spec reads this before searching the web.
- For each decision the plan lists, write an ADR in `<adrs>/` using the next free number. Follow the format and index in that folder's README if it has one; otherwise create the folder and an index.
- Commit only those files (the plan, its ADRs, `docs/libraries.md`): `spec: <short-name>`. Do not start building.
- Tell the user: "Plan approved and committed. Run `/build <specs>/<file>` when ready." After approval the plan is locked: changing it means running `/spec` again.
