# Plan: <feature name>
Status: Draft
Spec number: <NNN>

## Goal
<2-3 lines: who gets what, and why>

## Glossary
| Term | Meaning |
|---|---|
| <customer's word> | <what it means here> |

## Scope
- **In:** <what this feature does>
- **Out of scope:** <what it deliberately does not do>

## Already built
<the feature-scout table, corrected by the user: | Part | Status | Where (file:line) | What the plan does |. Built parts get no task; Built, differs parts change the existing files; only Missing parts get new code>

## Differences from existing behaviour
<where this deliberately differs from today's app, the POC or the docs, and why; or "none">

## Design
- **Files and interfaces:** <files to add or change; public functions, endpoints, tables>. Mark a file the build will create with (new).
- **New dependencies:** <exact package IDs and why, or "none">. Nothing else may be installed.
- **Decisions needing an ADR:** <choice and short reason, or "none">

## Tasks
### Task 1: <name>
- **Files:** `<path>`, `<path>`
- **Reuse:** <library call or reference code it uses, with the docs link; or "build new because <reason>">
- **Design:** <design file, the part of it, and its date; or "n/a (<reason>)" for a task with no screen. Only when config has "design">
- **Done when:**
  ```
  Scenario: <short name>
  Given <starting situation, with real example data>
  When <the user's action>
  Then <result the user would notice>

  Scenario: Tricky: <the input most likely to break it>
  Given <the awkward case: empty, spaces, quotes, separators, very long, wrong order, camelCase name...>
  When <the same action>
  Then <what must happen>
  ```
  (One `Scenario: Tricky:` for each gap-checklist case this task owns. A task that owns none needs none.)
- **Input → output** (only for a task that parses, masks, redacts, escapes, normalizes or validates text; at least 5 rows from the adversarial pass, each one exact):
  | Input | Output |
  |---|---|
  | `<awkward input>` | `<exact result>` |

### Task N: <the task that owns the end-to-end check>
- **Done when:** ... plus
  ```
  Scenario: End-to-end: <the scenario from "End-to-end check" below>
  ```

### Task 2: <name>
...

## Gap checklist
Every row answered, or `n/a (reason)`. Each row that applies names the task whose `Scenario: Tricky:` tests it.
| Case | What happens | Task |
|---|---|---|
| Interrupted | <cancel, window closes, sign out or call ends mid-way: what happens> | <Task N> |
| Two at once | <double press, two requests in flight, older answer last: which wins> | <Task N> |
| Slow or down | <server, network, device or line slow or failing: what the user sees> | <Task N> |
| Old data | <values saved before this change: how they are read or migrated> | <Task N> |
| Session ends | <login expires or role changes mid-flow: what is cleared> | <Task N> |
| Who else uses it | <files, tests, docs that use what this feature changes, renames or deletes> | <Task N> |
| Typed input | <text the user types: see the task's input -> output table> | <Task N> |

## End-to-end check
<one Given/When/Then scenario for the whole feature. A task repeats it as "Scenario: End-to-end:", so it gets a test>

## Assumptions
<what Claude assumed from the code and the user confirmed, and anything the user left to Claude ("Claude chose X because Y"); or "none">

## Approval checklist
- [ ] The goal is clear in 2-3 lines.
- [ ] Glossary terms are used consistently in the plan.
- [ ] Out of scope is listed.
- [ ] Files and interfaces are named for every task.
- [ ] 2 to 4 tasks, each a few files and one behaviour a user would notice.
- [ ] Every task has at least one Given/When/Then with real example data and a user-visible result.
- [ ] New dependencies are listed (or "none").
- [ ] Decisions needing an ADR are listed (or "none").
- [ ] The gap checklist has all 7 rows answered (or `n/a (reason)`), and each row that applies names a task with its own Tricky scenario.
- [ ] Nothing is left open: every question is answered, written as an assumption, or moved to Out of scope.
- [ ] A fresh edge-case reviewer read the plan, and its real findings are in.
- [ ] Every file the plan mentions exists, is in a task's Files line, or is marked (new).
- [ ] Differences from existing behaviour are listed (or "none").
- [ ] If behaviour or structure changes (a new project, folder or package), a task updates `CLAUDE.md` and the docs that describe it. `factory finish` refuses a new project, folder or package that CLAUDE.md doesn't mention.
- [ ] There is one end-to-end check, and a task owns it (`Scenario: End-to-end:`).
- [ ] Every task that parses, masks or validates text has an input → output table of at least 5 exact rows, from the adversarial pass.
- [ ] Every task has a Reuse line (a library call with its docs link, or "build new because ..."), and, when the project has a design file, a Design line naming its part and date.
- [ ] Optional: the customer has read the scenarios.
