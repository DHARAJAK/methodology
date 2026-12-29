---
name: release
description: Gitflow release or hotfix, step by step - start the branch, test it, open the merge requests into main and develop, tag main. Only for repos onboarded with "branching": "gitflow".
disable-model-invocation: true
argument-hint: "start|finish|tag <version>  |  hotfix start|finish <version>"
---

# /release

Guide the user through one Gitflow release or hotfix with the referee, `dotnet run "${CLAUDE_PLUGIN_ROOT}/scripts/factory.cs" -- <command>` (written `factory` below). The referee does the git work and refuses steps in the wrong order; you explain each step in one or two plain sentences and run the next command only when the user says so. Never merge a merge request yourself and never push to main or develop.

If `.factory/config.json` has no `"branching": "gitflow"`, say that releases need Gitflow and suggest `/onboard`. Stop.

## Release (new version from develop)
1. **Start:** `factory release start <version>` (for example `1.0`). It needs develop checked out and up to date, then makes and pushes `release/<version>`. From now on new features still go into develop; only fixes go into the release branch.
2. **Version number:** set it where the project keeps it (for .NET, `<Version>` in `Directory.Build.props`) and commit it on the release branch.
3. **Test:** the user deploys the release branch to the test server and tests it. Each bug found: a small `/spec` and `/build` started on the release branch (their merge request goes into the release branch).
4. **Finish:** when the user says it is approved, `factory release finish <version>`. It opens two merge requests: into main (to go live) and into develop (so the fixes are not lost). The user merges the one into main first.
5. **Tag:** after that merge, `git switch main`, `git pull`, then `factory tag <version>` (for example `1.0.0`). The deploy and the installer build from this tag. Then the user merges the second merge request into develop and deletes the release branch.

## Hotfix (urgent fix to what is live)
1. `factory hotfix start <version>` (for example `1.0.1`) on an up-to-date main.
2. Fix only the bug: a small `/spec` and `/build` started on the hotfix branch, and the version number set to `<version>`.
3. `factory hotfix finish <version>`, then the same merge order and `factory tag <version>` as a release.

End with one line saying which step comes next and who does it.
