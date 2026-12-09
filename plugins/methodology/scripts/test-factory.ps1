# Tests the factory referee in a throwaway repo. Run from anywhere:
#   powershell -ExecutionPolicy Bypass -File <plugin>/scripts/test-factory.ps1
# Needs the .NET 10 SDK and git. Deletes nothing outside its temp folder.

$fc = Join-Path $PSScriptRoot 'factory.cs'
$dir = Join-Path ([IO.Path]::GetTempPath()) ("factory-test-" + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory $dir | Out-Null
Push-Location $dir
$bad = 0

git init -q -b main
git config user.email test@example.com
git config user.name test
New-Item -ItemType Directory .factory, specs | Out-Null
Copy-Item $fc .factory/factory.cs

$onWindows = $env:OS -eq 'Windows_NT'
if ($onWindows) {
    Set-Content check.cmd "@echo off`r`necho old: error in legacy.cs line 99`r`nif exist BAD echo new: error in app.cs`r`nexit /b 1" -Encoding ascii
    # .\ prefix: machines with NoDefaultCurrentDirectoryInExePath=1 do not run programs from the current folder.
    Set-Content .factory/config.json '{"check": ".\\check.cmd"}' -Encoding ascii
} else {
    Set-Content check.sh "echo 'old: error in legacy.cs line 99'`n[ -f BAD ] && echo 'new: error in app.cs'`nexit 1" -Encoding ascii
    Set-Content .factory/config.json '{"check": "sh check.sh"}' -Encoding ascii
}
Set-Content .factory/baseline.txt 'old: error in legacy.cs line 12' -Encoding ascii
Set-Content .gitignore ".factory/state.json`n.factory/last-check.txt" -Encoding ascii
# A plan that passes the plan checks (ADR-016): glossary, differences section, tricky inputs per task.
$good = "Status: Approved 2026-10-23`n## Glossary`n| Term | Meaning |`n|---|---|`n| Cart | items picked, not paid |`n## Differences from existing behaviour`nnone`n## Tasks"
Set-Content specs/001-cart.md "# Plan: cart`n$good`n### Task 1: add button`nTricky inputs: none (test)`nGap checklist: none (test)`n### Task 2: show total`nTricky inputs: none (test)`nGap checklist: none (test)" -Encoding ascii
# A plan with the gaps the checks catch: no tricky inputs, no differences section, a file that does not exist.
Set-Content specs/002-gaps.md "# Plan: gaps`nStatus: Approved 2026-10-23`n## Glossary`n| Term | Meaning |`n|---|---|`n| Cart | items |`n## Tasks`n### Task 1: roadmap`nUpdate ``docs/ROADMAP.md```nOut of scope: moving it to a ``harness/`` branch`n### Task 2: mask passwords`nScenario: Tricky: spaces`n| Input | Output |`n|---|---|`n| a | b |`n## End-to-end check`nGiven a cart When paid Then a receipt" -Encoding ascii
$table = "| Input | Output |`n|---|---|`n| ``SAVE10`` | 10% |`n| ``save10`` | 10% |`n| `` SAVE10 `` | 10% |`n| ``SAVE1O`` | invalid |`n| (empty) | invalid |"
# The gap checklist (v0.1.26): every case answered, n/a with a reason, one Tricky scenario per case that applies.
$gaps = "| Case | What happens |`n|---|---|`n| Interrupted | n/a (pure function) |`n| Two at once | n/a (no shared state) |`n| Slow or down | n/a (no service) |`n| Old data | n/a (codes are not stored) |`n| Session ends | n/a (no session) |`n| Who else uses it | n/a (new file) |`n| Typed input | the user types the code; see the table |"
# A checklist with every kind of gap: rows missing, n/a without a reason, an unanswered row, more cases than Tricky scenarios, an open decision.
$badGaps = "| Case | What happens |`n|---|---|`n| Interrupted | the dialog closes: nothing is saved |`n| Two at once | n/a |`n| Slow or down | <what happens> |`n| Old data | the saved code is checked again |"
Set-Content specs/007-gapcheck.md "# Plan: gapcheck`n$good`n### Task 1: no list`nScenario: Tricky: empty`n### Task 2: half a list`nScenario: Tricky: closed`n$badGaps`nRefund rule: NEEDS DECISION (full or partial?)" -Encoding ascii
Set-Content specs/004-next.md "# Plan: next`n$good`n### Task 1: tricky`nScenario: Tricky: empty cart`nGap checklist: none (test)`n### Task 2: parse coupon codes`nScenario: Tricky: lower case`n$gaps`n$table`nScenario: End-to-end: pay with a coupon`n## End-to-end check`nGiven a coupon When paid Then 10% off" -Encoding ascii
New-Item -ItemType Directory docs | Out-Null
Copy-Item specs/001-cart.md docs/001-cart.md
git add -A; git commit -qm init

# A referee that does not compile also exits 1, so report it as its own code or it would pass every "refuses" check.
function F {
    $out = & dotnet run .factory/factory.cs -- @args 2>&1 | Out-String
    $code = $LASTEXITCODE
    Write-Host $out.TrimEnd()
    if ($out -match 'The build failed') { return 'build-failed' }
    return $code
}
function ExpectOutput($name, [string[]]$fargs, $pattern) {
    $out = & dotnet run .factory/factory.cs -- @fargs 2>&1 | Out-String
    if ($out -match $pattern) { Write-Host "PASS  $name" -ForegroundColor Green }
    else { Write-Host "FAIL  $name (output did not match '$pattern'):`n$out" -ForegroundColor Red; $script:bad++ }
}
function Expect($name, $actual, $expected) {
    if ($actual -eq $expected) { Write-Host "PASS  $name" -ForegroundColor Green }
    else { Write-Host "FAIL  $name (exit $actual, expected $expected)" -ForegroundColor Red; $script:bad++ }
}

Expect "refuses a plan outside specs folder" (F start docs/001-cart.md) 1
$config = Get-Content .factory/config.json -Raw
Set-Content .factory/config.json ($config.Replace('}', ', "specs": "docs/"}')) -Encoding ascii -NoNewline
Expect "specs folder is configurable"        (F start specs/001-cart.md) 1
git checkout -q -- .factory/config.json
Expect "refuses a plan with gaps"            (F start specs/002-gaps.md) 1
ExpectOutput "names the task without tricky inputs" @('start', 'specs/002-gaps.md') 'Task 1 has no'
ExpectOutput "names the missing file"        @('start', 'specs/002-gaps.md') 'docs/ROADMAP.md'
$gapsOut = & dotnet run .factory/factory.cs -- start specs/002-gaps.md 2>&1 | Out-String
Expect "a branch name is not a missing path"  ($gapsOut -match 'mentions harness') $false
ExpectOutput "asks for the differences section" @('start', 'specs/002-gaps.md') 'Differences from existing behaviour'
ExpectOutput "asks for an input/output table"  @('start', 'specs/002-gaps.md') 'Task 2 parses or transforms text'
ExpectOutput "asks a task to own the end-to-end check" @('start', 'specs/002-gaps.md') 'No task owns the end-to-end check'
Expect "refuses a plan with checklist gaps"  (F start specs/007-gapcheck.md) 1
ExpectOutput "asks for a gap checklist"       @('start', 'specs/007-gapcheck.md') 'Task 1 has no gap checklist'
ExpectOutput "names the missing checklist rows" @('start', 'specs/007-gapcheck.md') 'no row for: Session ends, Who else uses it, Typed input'
ExpectOutput "n/a needs a reason"             @('start', 'specs/007-gapcheck.md') 'Two at once" is n/a without a reason'
ExpectOutput "an unanswered row is a gap"     @('start', 'specs/007-gapcheck.md') 'Slow or down" has no answer'
ExpectOutput "each case that applies needs a Tricky scenario" @('start', 'specs/007-gapcheck.md') '2 gap-checklist case\(s\) apply but there are only 1'
ExpectOutput "refuses an open NEEDS DECISION" @('start', 'specs/007-gapcheck.md') '1 NEEDS DECISION mark'
Set-Content draft.md 'old notes, not part of the feature'
Expect "start creates the branch (@path too)" (F start '@specs/001-cart.md') 0
ExpectOutput "task prints its own task"     @('task', '1') 'Task 1: add button'
$brief = & dotnet run .factory/factory.cs -- task 1 2>&1 | Out-String
Expect "task leaves out the other tasks"     ($brief -match 'Task 2: show total') $false
Expect "task keeps the glossary"             ($brief -match 'items picked, not paid') $true
ExpectOutput "route starts a small task on Sonnet at xhigh" @('route', '1') 'model: sonnet\s+effort: xhigh'
Expect "route records model and effort per attempt" ((Get-Content .factory/state.json -Raw) -match '"sonnet xhigh"') $true
Expect "refuses commit before a pass"        (F commit 1) 1
Expect "refuses check before a failing test" (F check 1) 1
Expect "rejects tests that already pass"     (F red 1 --test "exit 0") 1
# A '|' in a dotnet test filter must reach dotnet, not act as a pipe (stopped builds 035, 053, 055).
# The probe exits 0 only when it gets the two arguments intact, so red must reject it as already passing.
New-Item -ItemType Directory probe | Out-Null
Set-Content probe/argcheck.cs 'return args.Length == 2 && args[0] == "--filter" && args[1] == "A|B" ? 0 : 1;' -Encoding ascii
Expect "a | in a dotnet --test filter is not a pipe" (F red 1 --test "dotnet run probe/argcheck.cs -- --filter A|B") 1
Remove-Item -Recurse -Force probe
Expect "records a failing test (red)"        (F red 1 --test "exit 1") 0
Set-Content a.txt 'x'
Expect "ignores errors already in baseline"  (F check 1) 0
Set-Content b.txt 'y'
Expect "refuses commit if files changed"     (F commit 1) 1
Expect "re-check passes"                     (F check 1) 0
Expect "commit after a pass"                 (F commit 1) 0
Expect "old untracked files stay out of commits" ((git show --name-only --format= HEAD) -contains 'draft.md') $false
New-Item BAD -ItemType File | Out-Null
Expect "red can be skipped with a reason"    (F red 2 --skip "no behaviour to test") 0
Expect "new error fails (attempt 1)"         (F check 2) 1
ExpectOutput "a failed small task moves to Opus high" @('route', '2') 'model: opus\s+effort: high'
Expect "new error fails (attempt 2)"         (F check 2) 1
ExpectOutput "two failures move a small task to Fable high" @('route', '2') 'model: fable\s+effort: high'
Expect "STOP after 3 failures"               (F check 2) 2
ExpectOutput "after the stop the ladder stays on its last step" @('route', '2') 'model: fable\s+effort: high'
$cfgText = Get-Content .factory/config.json -Raw
Set-Content .factory/config.json ($cfgText.Trim().TrimEnd('}') + ', "fable": false}') -Encoding ascii
ExpectOutput '"fable": false keeps the last try on Opus xhigh' @('route', '2') 'model: opus\s+effort: xhigh'
git checkout -q -- .factory/config.json

Remove-Item BAD
git switch -q main
git branch -q -D feat/001-cart
Remove-Item .factory/state.json
F start specs/001-cart.md | Out-Null
Add-Content specs/001-cart.md 'sneaky edit'
Expect "STOP if the plan is edited"          (F check 1) 2

git checkout -q -- specs/001-cart.md
git switch -q main
git branch -q -D feat/001-cart
Remove-Item .factory/state.json
F start specs/001-cart.md | Out-Null
Set-Content .factory/config.json '{"check": "no-such-check-command"}' -Encoding ascii
F red 1 --test "exit 1" | Out-Null
Expect "a check that cannot run fails"       (F check 1) 1

# Before each check the changed .cs files get their spacing and line endings fixed, so a CRLF file cannot fail it.
Set-Content .editorconfig "root = true`n[*.cs]`nend_of_line = lf" -Encoding ascii
[IO.File]::WriteAllText((Join-Path $PWD 'Foo.cs'), "class Foo`r`n{`r`n}`r`n")
# A failure that is only a build error, formatting or a locked file is not one of the 3 attempts; 5 of them stop.
Set-Content msg.txt 'Foo.cs(1,1): error ENDOFLINE: Fix end of line marker' -Encoding ascii
if ($onWindows) {
    Set-Content mech.cmd "@echo off`r`ntype msg.txt`r`nexit /b 1" -Encoding ascii
    Set-Content .factory/config.json '{"check": ".\\mech.cmd"}' -Encoding ascii
} else {
    Set-Content mech.sh "cat msg.txt`nexit 1" -Encoding ascii
    Set-Content .factory/config.json '{"check": "sh mech.sh"}' -Encoding ascii
}
ExpectOutput "a format failure is not an attempt" @('check', '1') 'format only\. Not counted as an attempt \(1 of 5'
Expect "changed .cs files get LF line endings" ([IO.File]::ReadAllText((Join-Path $PWD 'Foo.cs')).Contains("`r")) $false
Set-Content msg.txt 'App.cs(3,1): error CS1002: ; expected' -Encoding ascii
ExpectOutput "a build error is not an attempt" @('check', '1') 'build only\. Not counted as an attempt \(2 of 5'
Expect "attempts unchanged by them"          ((Get-Content .factory/state.json -Raw | ConvertFrom-Json).tasks[0].attempts) 1
Set-Content msg.txt "App.cs(3,1): error CS1002: ; expected`nFailed!  - Failed:     1, Passed:     4" -Encoding ascii
Expect "a failing test still counts"         (F check 1) 1
Expect "attempt counted for the failing test" ((Get-Content .factory/state.json -Raw | ConvertFrom-Json).tasks[0].attempts) 2
Set-Content msg.txt 'App.cs(3,1): error CS1002: ; expected' -Encoding ascii
F check 1 | Out-Null; F check 1 | Out-Null
Expect "STOP after 5 build-only failures"    (F check 1) 2
Remove-Item .editorconfig, Foo.cs, msg.txt, mech.*
git checkout -q -- .factory/config.json
git switch -q main
git branch -q -D feat/001-cart
Remove-Item .factory/state.json
F start specs/001-cart.md | Out-Null
F red 1 --test "exit 1" | Out-Null

if ($onWindows) {
    # Prints only a baseline error, so this passes only if the script really ran (a script that cannot start now fails).
    Set-Content check.ps1 "Write-Output 'old: error in legacy.cs line 99'`r`nexit 1" -Encoding ascii
    Set-Content .factory/config.json '{"check": "./check.ps1", "reviewer": "test-reviewer"}' -Encoding ascii
    Expect "a .ps1 check runs"                   (F check 1) 0
    Expect "refuses commit before review"        (F commit 1) 1
    Expect "failed review fails the task"        (F review 1 --fail "event raised under lock") 1
    Expect "re-check after review findings"      (F check 1) 0
    Expect "passed review is recorded"           (F review 1 --pass) 0
    Expect "commit after check and review"       (F commit 1) 0

    F red 2 --skip "docs only" | Out-Null
    Set-Content notes.md 'docs' -Encoding ascii
    F check 2 | Out-Null
    F review 2 --pass | Out-Null
    Expect "last task commits"                   (F commit 2) 0
    # A new project on the branch: finish waits until CLAUDE.md (the next session's map of the repo) changes too.
    New-Item -ItemType Directory tools/Live -Force | Out-Null
    Set-Content tools/Live/Live.csproj '<Project />' -Encoding ascii
    git add -- tools/Live/Live.csproj; git commit -qm "new project"
    Expect "finish refuses when CLAUDE.md missed a new project" (F finish) 1
    ExpectOutput "finish names the new project"  @('finish') 'new project file tools/Live/Live\.csproj'
    Set-Content CLAUDE.md '# Project structure' -Encoding ascii
    git add -- CLAUDE.md; git commit -qm "docs: CLAUDE.md structure"
    Expect "finish records metrics"              (F finish) 0
    Expect "finish commits the metrics line"     ((git status --porcelain -- .factory/metrics.jsonl) -eq $null) $true
    Expect "open-pr refuses an unfilled body"    (F open-pr --dry-run) 1
    (Get-Content .factory/pr-body.md -Raw).Replace('<filled in by /build>', 'Review clean.') | Set-Content .factory/pr-body.md -Encoding ascii
    git remote add origin https://gitlab.example.test/group/project.git
    ExpectOutput "GitLab origin opens an MR into main" @('open-pr', '--dry-run') 'glab mr create --source-branch feat/001-cart --target-branch main'
    Set-Content .factory/config.json '{"check": "./check.ps1", "base": "poc/main"}' -Encoding ascii
    ExpectOutput "base branch is configurable"   @('open-pr', '--dry-run') '--target-branch poc/main'
    git remote set-url origin https://github.com/someone/project.git
    ExpectOutput "GitHub origin opens a PR"      @('open-pr', '--dry-run') 'gh pr create --head feat/001-cart --base poc/main'

    # Improvement loop (ADR-016): finish writes a retro, and the next start waits for its decision.
    $retro = Join-Path (git rev-parse --git-common-dir) 'factory/retros/001-cart.md'
    Expect "finish wrote a retro"                (Test-Path $retro) $true
    Expect "retro keeps the review findings"     ((Get-Content $retro -Raw) -match 'event raised under lock') $true
    Expect "retro shows where task time went"    ((Get-Content $retro -Raw) -match '\| In checks \| Longest gap \|') $true
    $firstRow = Get-Content (Join-Path (git rev-parse --git-common-dir) 'factory/metrics.jsonl') | Select-Object -First 1 | ConvertFrom-Json
    Expect "finish records minutes in checks"    ($null -ne $firstRow.check_minutes_per_task) $true
    Expect "finish records the longest gap"      ($null -ne $firstRow.longest_gap_minutes) $true
    ExpectOutput "report shows minutes in checks" @('report') 'of which in checks'
    Set-Content .factory/config.json '{"check": "./check.ps1"}' -Encoding ascii
    git add -A; git commit -qm "before next feature"
    Expect "start waits for the retro decision"  (F start specs/004-next.md) 1
    Expect "decide needs a known number"         (F decide --bucket spec-gap --change "x" --metric nope) 1
    Expect "decide needs a known bucket"         (F decide --bucket other --change "x" --metric first_pass_rate) 1
    Expect "decide records the change"           (F decide --bucket spec-gap --change "tasks list tricky inputs" --metric first_pass_rate) 0
    ExpectOutput "report shows the change"       @('report') 'tasks list tricky inputs'
    Expect "finish skips unreached tasks"        ((Get-Content (Join-Path (git rev-parse --git-common-dir) 'factory/metrics.jsonl') -Raw) -match '"tasks_reached"') $true
    ExpectOutput "report reads --days"           @('report', '--days', '30') 'Last 30 days'
    $env:METHODOLOGY_NO_OPEN = '1'
    ExpectOutput "report --html writes a page"   @('report', '--days', '30', '--html') 'Report page written'
    Expect "the page lists every build"          ((Get-Content (Join-Path (git rev-parse --git-common-dir) 'factory/report.html') -Raw) -match 'Every build') $true
    Expect "start goes ahead after the decision" (F start specs/004-next.md) 0

    # A follow-up spec builds on top of a stopped build's branch; notes for it go into the retro.
    # The stopped attempt's files: finish saves them in a named stash, so the next start finds a clean folder.
    Set-Content notes.md 'half done' -Encoding ascii
    Set-Content Leftover.cs 'class Leftover {}' -Encoding ascii
    F stop "test stop" | Out-Null
    ExpectOutput "a note before finish waits for this build" @('note', 'noted before finish') 'Noted for the 004-next retro'
    $stoppedFinish = F finish | Out-String
    Expect "finish skips the full check on a stopped build" ($stoppedFinish -match 'full check is skipped') $true
    Expect "a stopped build records no new_problems" ((Get-Content .factory/metrics.jsonl -Tail 1) -match '"new_problems":null') $true
    Expect "finish stashes the unfinished work"   ([bool]((git stash list) -match '004-next task')) $true
    Expect "the changed file is back to committed" ((git status --porcelain -- notes.md) -eq $null) $true
    Expect "the new file went into the stash"     (Test-Path Leftover.cs) $false
    Expect "the retro names the stash"            ((Get-Content (Join-Path (git rev-parse --git-common-dir) 'factory/retros/004-next.md') -Raw) -match 'git stash') $true
    $retros = Join-Path (git rev-parse --git-common-dir) 'factory/retros'
    Expect "early note lands in this build's retro" ((Get-Content (Join-Path $retros '004-next.md') -Raw) -match 'noted before finish') $true
    Expect "early note stays out of the old retro"  ((Get-Content (Join-Path $retros '001-cart.md') -Raw) -match 'noted before finish') $false
    F decide --none "test" | Out-Null
    ExpectOutput "note goes into the retro"      @('note', 'check the + prefix') 'Noted in'
    Expect "note is in the retro"                ((Get-Content (Join-Path (git rev-parse --git-common-dir) 'factory/retros/004-next.md') -Raw) -match 'check the \+ prefix') $true
    Set-Content note.txt 'leaks {\"password\":\"x\"} in escaped JSON' -Encoding ascii
    ExpectOutput "note reads a file"             @('note', '--file', 'note.txt') 'Noted in'
    Expect "quotes survive in a note"            ((Get-Content (Join-Path (git rev-parse --git-common-dir) 'factory/retros/004-next.md') -Raw).Contains('{\"password\":\"x\"}')) $true
    Remove-Item note.txt
    Set-Content .factory/config.json '{"check": "./check.ps1", "base": "main"}' -Encoding ascii
    Set-Content specs/005-follow.md "# Plan: follow`n$good`n### Task 1: fix`nTricky inputs: none (test)`nGap checklist: none (test)" -Encoding ascii
    git add -A; git commit -qm "follow-up plan"
    Expect "follow-up builds on the stopped branch" (F start specs/005-follow.md) 0
    Set-Content specs/006-follow-again.md "# Plan: Follow, after the stopped 005 build`n$good`n### Task 1: fix again`nTricky inputs: none (test)`nGap checklist: none (test)" -Encoding ascii
    git add -A; git commit -qm "same goal again"
    ExpectOutput "warns about a repeated goal"   @('start', 'specs/006-follow-again.md') 'try 2 at the same goal'
    # Builds recorded before v0.1.12 have no try number: report works it out from the plans in the specs folder.
    F stop "test stop" | Out-Null; F finish | Out-Null
    Set-Content specs/003-old.md "# Plan: Follow up fixes" -Encoding ascii
    Set-Content specs/007-x.md "# Plan: Follow up fixes (after the stopped 006 build)" -Encoding ascii
    $loop = Join-Path (git rev-parse --git-common-dir) 'factory/metrics.jsonl'
    Add-Content $loop ('{"feature": "007-x", "date": "' + (Get-Date -Format 'yyyy-MM-dd') + '", "tasks": 1, "spec_to_pr_hours": 1}') -Encoding ascii
    ExpectOutput "report counts older repeat tries" @('report', '--days', '30') 'repeat tries\s+1 of'
    ExpectOutput "report --html with older repeat tries" @('report', '--days', '30', '--html') 'Report page written'
}

# Context proposals: Claude proposes a change to CLAUDE.md or rules, with evidence; the user decides.
Set-Content prop.txt "File: CLAUDE.md`nChange: status says the window exists`nWhy: it says not created`nSize: minor" -Encoding ascii
Expect "a proposal without evidence is refused"  (F propose --file prop.txt) 1
Add-Content prop.txt "Evidence: commit abc123" -Encoding ascii
ExpectOutput "a proposal with evidence is saved"  @('propose', '--file', 'prop.txt') 'Proposal 1 saved'
ExpectOutput "proposals counts the waiting ones"  @('proposals', '--count') '(?m)^\s*1\s*$'
ExpectOutput "proposals lists it"                 @('proposals') 'Proposal 1 \(minor'
ExpectOutput "accepting a CLAUDE.md change names a harness branch" @('proposal', '1', '--accept') 'harness/ branch'
Expect "a decided proposal cannot be decided again" (F proposal 1 --reject "late") 1
foreach ($i in 1..5) { & dotnet run .factory/factory.cs -- propose --file prop.txt 2>&1 | Out-Null }
Expect "no more than 5 proposals wait at once"    (F propose --file prop.txt) 1
ExpectOutput "rejecting one makes room"           @('proposal', '2', '--reject', 'not needed') 'Proposal 2 rejected'

Pop-Location

# Faster checks (v0.1.27): an attempt runs only the test projects its changes reach, and a test that fails in a file
# the task did not touch is re-run once alone. A fresh repo with fake projects, plus one real xUnit project.
$dir2 = Join-Path ([IO.Path]::GetTempPath()) ("factory-fast-" + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory $dir2 | Out-Null
Push-Location $dir2
git init -q -b main
git config user.email test@example.com
git config user.name test
New-Item -ItemType Directory .factory, specs, src/Core, src/Ui, tests/Core.Tests, tests/Ui.Tests | Out-Null
Copy-Item $fc .factory/factory.cs
function Proj($path, $refs) {
    $items = ($refs | ForEach-Object { "<ProjectReference Include=`"$_`" />" }) -join ''
    Set-Content $path "<Project><ItemGroup>$items</ItemGroup></Project>" -Encoding ascii
}
Proj src/Core/Core.csproj @()
Proj src/Ui/Ui.csproj @('..\Core\Core.csproj')
Proj tests/Core.Tests/Core.Tests.csproj @('..\..\src\Core\Core.csproj')
Proj tests/Ui.Tests/Ui.Tests.csproj @('..\..\src\Ui\Ui.csproj')
if ($onWindows) {
    Set-Content full.cmd "@echo off`r`necho FULL CHECK" -Encoding ascii
    Set-Content aff.cmd "@echo off`r`necho AFFECTED %*" -Encoding ascii
    Set-Content .factory/config.json '{"check": ".\\full.cmd", "check_affected": ".\\aff.cmd {tests}"}' -Encoding ascii
} else {
    Set-Content full.sh "echo FULL CHECK" -Encoding ascii
    Set-Content aff.sh 'echo AFFECTED $1' -Encoding ascii
    Set-Content .factory/config.json '{"check": "sh full.sh", "check_affected": "sh aff.sh {tests}"}' -Encoding ascii
}
Set-Content .gitignore ".factory/state.json`n.factory/last-check.txt`nbin/`nobj/" -Encoding ascii
$good2 = "Status: Approved 2026-10-23`n## Glossary`n| Term | Meaning |`n|---|---|`n| Ui | the window |`n## Differences from existing behaviour`nnone`n## Tasks"
$t = "Tricky inputs: none (test)`nGap checklist: none (test)"
Set-Content specs/001-fast.md "# Plan: fast`n$good2`n### Task 1: change`n$t`n### Task 2: flaky`n$t`n### Task 3: broken`n$t" -Encoding ascii

# A real xUnit test that fails once (while the marker file exists), for the flaky re-run.
$flakyProj = Test-Path env:FACTORY_TEST_SKIP_DOTNET_TESTS
if (-not $flakyProj) {
    New-Item -ItemType Directory tests/Flaky.Tests | Out-Null
    Set-Content tests/Flaky.Tests/Flaky.Tests.csproj @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net10.0</TargetFramework><IsPackable>false</IsPackable></PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.14.1" />
    <PackageReference Include="xunit" Version="2.9.3" />
    <PackageReference Include="xunit.runner.visualstudio" Version="3.0.2" />
  </ItemGroup>
</Project>
'@ -Encoding ascii
    Set-Content tests/Flaky.Tests/TimingTests.cs @'
namespace Flaky.Tests;
public class TimingTests
{
    [Xunit.Fact]
    public void Sometimes()
    {
        var once = System.Environment.GetEnvironmentVariable("FLAKY_ONCE")!;
        var always = System.Environment.GetEnvironmentVariable("FLAKY_ALWAYS")!;
        if (System.IO.File.Exists(always)) throw new System.Exception("always fails");
        if (System.IO.File.Exists(once)) { System.IO.File.Delete(once); throw new System.Exception("fails once"); }
    }
}
'@ -Encoding ascii
    $env:FLAKY_ONCE = Join-Path $dir2 'flaky-once'
    $env:FLAKY_ALWAYS = Join-Path $dir2 'flaky-always'
    dotnet build tests/Flaky.Tests -v q --nologo 2>&1 | Out-Null
}
git add -A; git commit -qm init
F start specs/001-fast.md | Out-Null
F red 1 --test "exit 1" | Out-Null

Set-Content src/Ui/View.cs 'class View {}' -Encoding ascii
$expectUi = if ($flakyProj) { '1 of 2 test projects \(Ui\.Tests\)' } else { '1 of 3 test projects \(Ui\.Tests\)' }
ExpectOutput "a Ui change runs only the Ui tests" @('check', '1') $expectUi
Expect "the affected command got the project" ((Get-Content .factory/last-check.txt -Raw) -match 'AFFECTED tests/Ui.Tests/Ui.Tests.csproj') $true
Set-Content src/Core/Rule.cs 'class Rule {}' -Encoding ascii
ExpectOutput "a Core change also runs the tests of projects that use Core" @('check', '1') 'Core\.Tests, Ui\.Tests'
Set-Content Directory.Build.props '<Project />' -Encoding ascii
ExpectOutput "a repo-wide file runs the full check" @('check', '1') 'Full check: Directory\.Build\.props is used by the whole repo'
Remove-Item Directory.Build.props
Expect "affected attempts are recorded" ((Get-Content .factory/state.json -Raw | ConvertFrom-Json).tasks[0].affected_checks -ge 2) $true

if (-not $flakyProj) {
    F check 1 | Out-Null
    Expect "task 1 commits" (F commit 1) 0
    Set-Content .factory/config.json '{"check": "dotnet test tests/Flaky.Tests"}' -Encoding ascii
    git commit -qam "check runs the real test"
    F red 2 --test "exit 1" | Out-Null
    Set-Content src/Ui/Window.cs 'class Window {}' -Encoding ascii
    New-Item flaky-once -ItemType File | Out-Null
    ExpectOutput "a test that fails once in an untouched file is re-run and passes" @('check', '2') 'FLAKY: Flaky\.Tests\.TimingTests\.Sometimes'
    Expect "the flaky pass is a first-try pass" ((Get-Content .factory/state.json -Raw | ConvertFrom-Json).tasks[1].attempts) 1
    Expect "the flaky test is kept for the retro" ([bool]((Get-Content .factory/state.json -Raw | ConvertFrom-Json).flaky)) $true
    Expect "task 2 commits" (F commit 2) 0
    F red 3 --test "exit 1" | Out-Null
    Set-Content src/Ui/Menu.cs 'class Menu {}' -Encoding ascii
    New-Item flaky-always -ItemType File | Out-Null
    Expect "a test that fails twice is a real failure" (F check 3) 1
    Remove-Item flaky-always
    Add-Content tests/Flaky.Tests/TimingTests.cs '// the task changed this file'
    New-Item flaky-once -ItemType File | Out-Null
    Expect "a failing test in a file the task changed is not re-run" (F check 3) 1
    Remove-Item flaky-once -ErrorAction SilentlyContinue
    F check 3 | Out-Null
    Expect "task 3 commits" (F commit 3) 0
    # finish runs the full check as the gate before the merge request: a new problem there stops the build.
    if ($onWindows) {
        Set-Content full.cmd "@echo off`r`necho error: new problem only the full check sees`r`nexit /b 1" -Encoding ascii
        Set-Content .factory/config.json '{"check": ".\\full.cmd", "claude_md_check": false}' -Encoding ascii
    } else {
        Set-Content full.sh "echo 'error: new problem only the full check sees'`nexit 1" -Encoding ascii
        Set-Content .factory/config.json '{"check": "sh full.sh", "claude_md_check": false}' -Encoding ascii
    }
    git add -A; git commit -qm "full check finds a problem"
    Expect "finish stops on a new problem in the full check" (F finish) 2
}
Pop-Location

# Fast stage (v0.1.29): a passing done-when test over the time budget fails the check (not counted as an attempt)
# unless it is tagged Slow; check_fast runs every attempt and check_slow after it passes; a failing done-when test
# stops the check there (fail fast). Needs real xUnit tests.
if (-not (Test-Path env:FACTORY_TEST_SKIP_DOTNET_TESTS)) {
    $dir3 = Join-Path ([IO.Path]::GetTempPath()) ("factory-budget-" + [guid]::NewGuid().ToString('N').Substring(0, 8))
    New-Item -ItemType Directory $dir3 | Out-Null
    Push-Location $dir3
    git init -q -b main
    git config user.email test@example.com
    git config user.name test
    New-Item -ItemType Directory .factory, specs, src/Core, tests/P.Tests | Out-Null
    Copy-Item $fc .factory/factory.cs
    Set-Content src/Core/Core.csproj '<Project><ItemGroup></ItemGroup></Project>' -Encoding ascii
    Set-Content tests/P.Tests/P.Tests.csproj @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net10.0</TargetFramework><IsPackable>false</IsPackable></PropertyGroup>
  <ItemGroup><ProjectReference Include="..\..\src\Core\Core.csproj" /></ItemGroup>
  <ItemGroup>
    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.14.1" />
    <PackageReference Include="xunit" Version="2.9.3" />
    <PackageReference Include="xunit.runner.visualstudio" Version="3.0.2" />
  </ItemGroup>
</Project>
'@ -Encoding ascii
    Set-Content tests/P.Tests/T.cs @'
namespace P.Tests;
public class T
{
    [Xunit.Fact] public void Waits() { System.Threading.Thread.Sleep(2500); }
    [Xunit.Fact, Xunit.Trait("Category", "Slow")] public void TaggedWaits() { System.Threading.Thread.Sleep(2500); }
    [Xunit.Fact] public void Broken() { if (System.IO.File.Exists(System.Environment.GetEnvironmentVariable("BROKEN")!)) throw new System.Exception("broken"); }
}
'@ -Encoding ascii
    $env:BROKEN = Join-Path $dir3 'broken'
    if ($onWindows) {
        Set-Content full.cmd "@echo off`r`necho FULL CHECK" -Encoding ascii
        Set-Content fast.cmd "@echo off`r`necho FAST %*" -Encoding ascii
        Set-Content slow.cmd "@echo off`r`necho SLOW %*" -Encoding ascii
        Set-Content .factory/config.json '{"check": ".\\full.cmd", "check_fast": ".\\fast.cmd {tests}", "check_slow": ".\\slow.cmd {tests}", "format": false}' -Encoding ascii
    } else {
        Set-Content full.sh "echo FULL CHECK" -Encoding ascii
        Set-Content fast.sh 'echo FAST $1' -Encoding ascii
        Set-Content slow.sh 'echo SLOW $1' -Encoding ascii
        Set-Content .factory/config.json '{"check": "sh full.sh", "check_fast": "sh fast.sh {tests}", "check_slow": "sh slow.sh {tests}", "format": false}' -Encoding ascii
    }
    Set-Content .gitignore ".factory/state.json`n.factory/last-check.txt`nbin/`nobj/" -Encoding ascii
    $good3 = "Status: Approved 2026-10-23`n## Glossary`n| Term | Meaning |`n|---|---|`n| Rule | a check |`n## Differences from existing behaviour`nnone`n## Tasks"
    $t3 = "Tricky inputs: none (test)`nGap checklist: none (test)"
    Set-Content specs/001-budget.md "# Plan: budget`n$good3`n### Task 1: budget`n$t3`n### Task 2: fail fast`n$t3" -Encoding ascii
    dotnet build tests/P.Tests -v q --nologo 2>&1 | Out-Null
    git add -A; git commit -qm init
    F start specs/001-budget.md | Out-Null
    F red 1 --test "exit 1" | Out-Null
    Set-Content src/Core/Rule.cs 'class Rule {}' -Encoding ascii
    ExpectOutput "a done-when test over the time budget fails the check" @('check', '1', '--test', 'dotnet test tests/P.Tests --filter FullyQualifiedName=P.Tests.T.Waits') 'slow test only\. Not counted as an attempt'
    Expect "the slow test is named with the fix" ((Get-Content .factory/last-check.txt -Raw) -match 'SLOWTEST: P\.Tests\.T\.Waits') $true
    Expect "an over-budget test is not an attempt" ((Get-Content .factory/state.json -Raw | ConvertFrom-Json).tasks[0].attempts) 0
    ExpectOutput "a slow test tagged Slow passes the budget, then the fast and Slow stages run" @('check', '1', '--test', 'dotnet test tests/P.Tests --filter FullyQualifiedName=P.Tests.T.TaggedWaits') 'Running the tests tagged Slow'
    $lc = Get-Content .factory/last-check.txt -Raw
    Expect "the fast stage got the test projects" ($lc -match 'FAST tests/P\.Tests/P\.Tests\.csproj') $true
    Expect "the Slow stage ran after it" ($lc -match 'SLOW tests/P\.Tests/P\.Tests\.csproj') $true
    Expect "task 1 commits" (F commit 1) 0
    F red 2 --test "exit 1" | Out-Null
    Set-Content src/Core/Rule2.cs 'class Rule2 {}' -Encoding ascii
    New-Item broken -ItemType File | Out-Null
    ExpectOutput "a failing done-when test stops the check there" @('check', '2', '--test', 'dotnet test tests/P.Tests --filter FullyQualifiedName=P.Tests.T.Broken') 'Fail fast'
    Expect "the fast stage did not run" ((Get-Content .factory/last-check.txt -Raw) -match 'FAST ') $false
    Expect "a fail-fast attempt still counts" ((Get-Content .factory/state.json -Raw | ConvertFrom-Json).tasks[1].attempts) 1
    Remove-Item broken
    Set-Content .factory/config.json ((Get-Content .factory/config.json -Raw).Replace('"format": false', '"format": false, "test_budget_seconds": 0, "claude_md_check": false')) -Encoding ascii
    git commit -qam "budget off"
    Set-Content tests/P.Tests/U.cs "namespace P.Tests;`npublic class U { [Xunit.Fact, Xunit.Trait(`"Category`", `"Slow`")] public void Real() { } }" -Encoding ascii
    F red 2 --test "exit 1" | Out-Null
    ExpectOutput "with the budget off, a slow untagged test passes" @('check', '2', '--test', 'dotnet test tests/P.Tests --filter FullyQualifiedName=P.Tests.T.Waits') 'PASS: task 2'
    Expect "the time per check step is recorded" ([bool]((Get-Content .factory/state.json -Raw | ConvertFrom-Json).tasks[1].step_seconds.done_when -ge 0)) $true
    Expect "task 2 commits" (F commit 2) 0
    F finish | Out-Null
    $m = Get-Content .factory/metrics.jsonl | Select-Object -Last 1 | ConvertFrom-Json
    Expect "finish counts the Slow tags the branch added" $m.slow_tags_added 1
    Expect "finish records minutes per check step" ($null -ne $m.check_minutes_by_step.done_when) $true
    Pop-Location
}

# Task sizing (v0.1.30): only non-test files and projects count, and Tricky scenarios do not, so a task with many
# Tricky scenarios or many test files is not sent to Fable. Hardest is threads or media across projects, or 8+ files.
$dir4 = Join-Path ([IO.Path]::GetTempPath()) ("factory-size-" + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory $dir4 | Out-Null
Push-Location $dir4
git init -q -b main
git config user.email test@example.com
git config user.name test
New-Item -ItemType Directory .factory, specs | Out-Null
Copy-Item $fc .factory/factory.cs
Set-Content .factory/config.json '{"check": "git --version"}' -Encoding ascii
$tr = "Scenario: Tricky: a`nScenario: Tricky: b`nScenario: Tricky: c`nScenario: Tricky: d`nGap checklist: none (test)"
$sizes = @"
# Plan: sizes
$good
### Task 1: many tricky scenarios, one file
**Files:** ``src/Core/A.cs``, ``tests/Core.Tests/ATests.cs``, ``tests/Core.Tests/A2Tests.cs``
$tr
### Task 2: three files
**Files:** ``src/Core/B.cs``, ``src/Core/C.cs``, ``src/Core/D.cs``
$tr
### Task 3: dispose the player
**Files:** ``src/Core/E.cs``
$tr
### Task 4: SIP retry in one project
**Files:** ``src/Core/F.cs``, ``src/Core/G.cs``, ``tests/Core.Tests/FTests.cs``, ``tests/Core.Tests/GTests.cs``, ``tests/Core.Tests/HTests.cs``
$tr
### Task 5: lock shared by two projects
**Files:** ``src/Core/I.cs``, ``src/Ui/J.cs``
$tr
### Task 6: screen rebuild
**Files:** ``src/Ui/K1.cs``, ``src/Ui/K2.cs``, ``src/Ui/K3.cs``, ``src/Ui/K4.cs``, ``src/Ui/K5.cs``, ``src/Ui/K6.cs``, ``src/Ui/K7.cs``, ``src/Ui/K8.cs``
$tr
### Task 7: audio fix with a known-issues line
**Files:** ``src/Core/L.cs``, ``tests/Core.Tests/LTests.cs``, ``docs/KNOWN-ISSUES.md``
$tr
"@
Set-Content specs/009-sizes.md $sizes -Encoding ascii
git add -A; git commit -qm init
Expect "a plan with every size starts" (F start specs/009-sizes.md) 0
ExpectOutput "Tricky scenarios and test files do not make a task bigger" @('route', '1') 'model: sonnet\s+effort: xhigh'
ExpectOutput "3 non-test files are medium" @('route', '2') 'model: opus\s+effort: medium'
ExpectOutput "dispose makes a task large" @('route', '3') 'model: opus\s+effort: high'
ExpectOutput "SIP in one project is large, not hardest" @('route', '4') 'model: opus\s+effort: high'
ExpectOutput "a lock across two projects is hardest, which starts on Opus xhigh" @('route', '5') 'model: opus\s+effort: xhigh'
ExpectOutput "the route says why it is hardest" @('route', '5') 'hardest task'
ExpectOutput "8 non-test files are hardest, and no first try runs on Fable" @('route', '6') 'model: opus\s+effort: xhigh'
ExpectOutput "a docs file is not a second project" @('route', '7') 'model: opus\s+effort: high'
Expect "route records why each try got its model" ((Get-Content .factory/state.json -Raw) -match '"route_why"') $true
# Check only at the end (v0.1.32): "check_each_task": false runs only the done-when test per attempt.
Set-Content .factory/config.json '{"check": "exit 1", "check_each_task": false}' -Encoding ascii
Expect "red before the deferred check" (F red 1 --test "exit 1") 0
ExpectOutput "with check_each_task false, only the done-when test runs" @('check', '1', '--test', 'exit 0') 'PASS: task 1'
Expect "the deferred check is counted" ((Get-Content .factory/state.json -Raw) -match '"deferred_checks"') $true
Set-Content .factory/config.json '{"check": "exit 1"}' -Encoding ascii
Expect "by default every attempt runs the check" (F check 1 --test "exit 0") 1
# A stopped build skips the full check at finish (v0.1.33): nothing goes to a merge request.
Set-Content .factory/config.json '{"check": "echo ran> check-ran.txt", "claude_md_check": false}' -Encoding ascii
F stop "test stop" | Out-Null
ExpectOutput "finish on a stopped build says it skips the full check" @('finish') 'full check is skipped'
Expect "finish on a stopped build does not run the check" (Test-Path check-ran.txt) $false
Pop-Location

if ($bad -eq 0) { Write-Host "`nAll checks passed. Test repo left at $dir" -ForegroundColor Green }
else { Write-Host "`n$bad check(s) failed. Test repo left at $dir; send me the output." -ForegroundColor Red }

# Non-zero exit on failure, so CI (and scripts) can tell.
if ($bad -ne 0) { exit 1 }
