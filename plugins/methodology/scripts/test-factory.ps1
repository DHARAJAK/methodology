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
    Set-Content .factory/config.json '{"check": ".\\check.cmd", "check_each_task": true}' -Encoding ascii
} else {
    Set-Content check.sh "echo 'old: error in legacy.cs line 99'`n[ -f BAD ] && echo 'new: error in app.cs'`nexit 1" -Encoding ascii
    Set-Content .factory/config.json '{"check": "sh check.sh", "check_each_task": true}' -Encoding ascii
}
# A done-when test that fails until its marker file exists (v0.2.0: check runs the command red recorded).
function Green($n) { if ($onWindows) { "if exist green-$n (exit /b 0) else (exit /b 1)" } else { "test -f green-$n" } }
function Pass($n) { New-Item "green-$n" -ItemType File -Force | Out-Null }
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
    # Windows PowerShell wraps error text at the console width: match the text with line breaks folded too.
    $flat = $out -replace '\s+', ' '
    if ($out -match $pattern -or $flat -match $pattern) { Write-Host "PASS  $name" -ForegroundColor Green }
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
Expect "records a failing test (red)"        (F red 1 --test (Green 1)) 0
Expect "check runs red's test: fails before the code" (F check 1) 1
Pass 1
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
Set-Content .factory/config.json '{"check": "no-such-check-command", "check_each_task": true}' -Encoding ascii
Remove-Item green-* -ErrorAction SilentlyContinue
F red 1 --test (Green 1) | Out-Null
Pass 1
Expect "a check that cannot run fails"       (F check 1) 1

# Before each check the changed .cs files get their spacing and line endings fixed, so a CRLF file cannot fail it.
Set-Content .editorconfig "root = true`n[*.cs]`nend_of_line = lf" -Encoding ascii
[IO.File]::WriteAllText((Join-Path $PWD 'Foo.cs'), "class Foo`r`n{`r`n}`r`n")
# A failure that is only a build error, formatting or a locked file is not one of the 3 attempts; 5 of them stop.
Set-Content msg.txt 'Foo.cs(1,1): error ENDOFLINE: Fix end of line marker' -Encoding ascii
if ($onWindows) {
    Set-Content mech.cmd "@echo off`r`ntype msg.txt`r`nexit /b 1" -Encoding ascii
    Set-Content .factory/config.json '{"check": ".\\mech.cmd", "check_each_task": true}' -Encoding ascii
} else {
    Set-Content mech.sh "cat msg.txt`nexit 1" -Encoding ascii
    Set-Content .factory/config.json '{"check": "sh mech.sh", "check_each_task": true}' -Encoding ascii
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
# Untracked markers survive branch switches: clear them, or red would see the test already passing.
Remove-Item green-* -ErrorAction SilentlyContinue
F red 1 --test (Green 1) | Out-Null
Pass 1

if ($onWindows) {
    # Prints only a baseline error, so this passes only if the script really ran (a script that cannot start now fails).
    Set-Content check.ps1 "Write-Output 'old: error in legacy.cs line 99'`r`nexit 1" -Encoding ascii
    Set-Content .factory/config.json '{"check": "./check.ps1", "reviewer": "test-reviewer", "check_each_task": true}' -Encoding ascii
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
    $stoppedFinish = & dotnet run .factory/factory.cs -- finish 2>&1 | Out-String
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

# v0.2.0: red and check need tests that ran, check runs red's command and the earlier tasks' tests, tests changed after
# red are flagged (not blocked), the full check runs once in final-check with one repair try, and the retro changes
# only the repo's context. A fresh repo; no real .NET tests needed except for the flaky re-run at the end.
$dir2 = Join-Path ([IO.Path]::GetTempPath()) ("factory-v2-" + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory $dir2 | Out-Null
Push-Location $dir2
git init -q -b main
git config user.email test@example.com
git config user.name test
New-Item -ItemType Directory .factory, specs, tests/App.Tests | Out-Null
Copy-Item $fc .factory/factory.cs
if ($onWindows) {
    Set-Content full.cmd "@echo off`r`necho run>> .factory\runs.txt`r`nif exist BROKEN (echo error: new problem only the full check sees & exit /b 1)`r`necho FULL CHECK" -Encoding ascii
    Set-Content .factory/config.json '{"check": ".\\full.cmd", "claude_md_check": false, "format": false}' -Encoding ascii
    $noMatch = 'echo No test matches the given testcase filter Nope'
} else {
    Set-Content full.sh "echo run >> .factory/runs.txt`nif [ -f BROKEN ]; then echo 'error: new problem only the full check sees'; exit 1; fi`necho FULL CHECK" -Encoding ascii
    Set-Content .factory/config.json '{"check": "sh full.sh", "claude_md_check": false, "format": false}' -Encoding ascii
    $noMatch = "echo 'No test matches the given testcase filter Nope'"
}
Set-Content .gitignore ".factory/state.json`n.factory/last-check.txt`n.factory/runs.txt`nbin/`nobj/" -Encoding ascii
$good2 = "Status: Approved 2026-10-23`n## Glossary`n| Term | Meaning |`n|---|---|`n| App | the app |`n## Differences from existing behaviour`nnone`n## Tasks"
$t = "Tricky inputs: none (test)`nGap checklist: none (test)"
Set-Content specs/001-v2.md "# Plan: v2`n$good2`n### Task 1: one`n$t`n### Task 2: two`n$t`n### Task 3: docs`n$t" -Encoding ascii
Set-Content specs/002-again.md "# Plan: again`n$good2`n### Task 1: only`n$t" -Encoding ascii
# The gap checklist once per feature (v0.2.0): | Case | What happens | Task |, each case that applies owned by a task.
$fg = "## Gap checklist`n| Case | What happens | Task |`n|---|---|---|`n| Interrupted | the dialog closes: nothing saved | Task 1 |`n| Two at once | n/a (one user) | |`n| Slow or down | shows Offline | |`n| Old data | n/a (nothing stored) | |`n| Session ends | n/a (no session) | |`n| Who else uses it | n/a (new file) | |`n| Typed input | n/a (no text) | |"
Set-Content specs/003-feature-gaps.md "# Plan: fg`n$good2`n### Task 1: save`nScenario: Tricky: closed mid-save`n### Task 2: show`nScenario: plain`n$fg`n## End-to-end check`nnone (test)" -Encoding ascii
$fgOk = $fg.Replace('| shows Offline | |', '| shows Offline | Task 2 |')
Set-Content specs/004-feature-gaps-ok.md "# Plan: fg ok`n$good2`n### Task 1: save`nScenario: Tricky: closed mid-save`n### Task 2: show`nScenario: Tricky: server down`n$fgOk`n## End-to-end check`nnone (test)" -Encoding ascii
git add -A; git commit -qm init

Expect "a feature gap checklist case with no task is refused" (F start specs/003-feature-gaps.md) 1
ExpectOutput "names the case without a task" @('start', 'specs/003-feature-gaps.md') 'Slow or down" applies but names no task'
$fgOut = & dotnet run .factory/factory.cs -- start specs/003-feature-gaps.md 2>&1 | Out-String
Expect "a feature checklist needs no per-task checklist" ($fgOut -match 'has no gap checklist') $false
Expect "a complete feature gap checklist starts" (F start specs/004-feature-gaps-ok.md) 0
F stop "test" | Out-Null; F finish | Out-Null; F decide --none "test" | Out-Null
git switch -q main

Expect "start the v2 build" (F start specs/001-v2.md) 0
Expect "red refuses a command that ran no tests" (F red 1 --test $noMatch) 1
ExpectOutput "red says no tests ran" @('red', '1', '--test', $noMatch) 'ran no tests'
Set-Content tests/App.Tests/OneTests.cs 'test one' -Encoding ascii
Expect "red records the failing test and its files" (F red 1 --test (Green 1)) 0
Expect "check without --test runs red's command" (F check 1) 1
Pass 1
ExpectOutput "a --test that ran no tests is not a pass, and not an attempt" @('check', '1', '--test', $noMatch) 'no tests ran only\. Not counted'
ExpectOutput "an attempt runs only tests; the full check waits for final-check" @('check', '1') 'factory final-check'
Expect "the full check did not run per attempt" (Test-Path .factory/runs.txt) $false
Expect "task 1 commits" (F commit 1) 0

Set-Content tests/App.Tests/TwoTests.cs 'test two' -Encoding ascii
F red 2 --test (Green 2) | Out-Null
Pass 2
Add-Content tests/App.Tests/TwoTests.cs 'edited after red'
ExpectOutput "a test file changed after red is flagged, not blocked" @('check', '2') 'test files changed after red'
Expect "the change is recorded on the task" ((Get-Content .factory/state.json -Raw | ConvertFrom-Json).tasks[1].tests_changed_after_red) $true
Remove-Item green-1
Expect "an earlier task's failing test fails this attempt" (F check 2) 1
Expect "the earlier task's tests are named" ((Get-Content .factory/last-check.txt -Raw) -match 'earlier tests \(task 1\)') $true
git checkout -q -- green-1
Expect "with task 1 fixed, task 2 passes" (F check 2) 0
Expect "task 2 commits" (F commit 2) 0
F red 3 --skip "docs only" | Out-Null
Set-Content notes.md 'docs' -Encoding ascii
F check 3 | Out-Null
ExpectOutput "last task commits" @('commit', '3') 'All tasks done'

New-Item BROKEN -ItemType File | Out-Null
git add BROKEN; git commit -qm "a break only the full check sees"
Expect "final-check gives one repair try on new problems" (F final-check) 1
Expect "the problems are in last-check" ((Get-Content .factory/last-check.txt -Raw) -match 'NEW problems') $true
git rm -q BROKEN
ExpectOutput "after the repair final-check passes and commits it" @('final-check') 'the repair is committed'
Expect "the repair commit is on the branch" ((git log -1 --format=%s) -eq 'repair: fix what the full check found') $true
$runsBefore = (Get-Content .factory/runs.txt).Count
Expect "finish after final-check" (F finish) 0
Expect "finish reuses the passing final-check" ((Get-Content .factory/runs.txt).Count) $runsBefore
$m2 = Get-Content .factory/metrics.jsonl | Select-Object -Last 1 | ConvertFrom-Json
Expect "metrics count the repair" $m2.final_repairs 1
Expect "metrics count tests changed after red" $m2.tests_changed_after_red 1
Expect "metrics count earlier-test runs" ($m2.feature_test_runs -ge 1) $true
Expect "the merge request names tests changed after red" ((Get-Content .factory/pr-body.md -Raw) -match 'Tests changed after red:\*\* task 2') $true
Expect "the retro asks about the changed test" ((Get-Content (Join-Path (git rev-parse --git-common-dir) 'factory/retros/001-v2.md') -Raw) -match 'changed after red') $true

Expect "the retro refuses a plugin change (bucket)" (F decide --bucket harness-gap --change "x" --metric first_pass_rate) 1
ExpectOutput "it says the retro is context only" @('decide', '--bucket', 'harness-gap', '--change', 'x', '--metric', 'first_pass_rate') 'never the plugin'
Expect "the retro refuses a plugin change (where)" (F decide --bucket context-gap --change "x" --metric first_pass_rate --where plugin) 1
ExpectOutput "a context change is recorded in the repo" @('decide', '--bucket', 'context-gap', '--change', 'map line for tests/App.Tests', '--metric', 'first_pass_rate') 'lives in repo'

Expect "next build starts" (F start specs/002-again.md) 0
F red 1 --test (Green 21) | Out-Null
Pass 21
F check 1 | Out-Null; F commit 1 | Out-Null
New-Item BROKEN -ItemType File | Out-Null
git add BROKEN; git commit -qm "a break the repair does not fix"
# "final_check": "ci" (v0.4.1): CI runs the full suite, so final-check runs only the local command.
$fullConfig = Get-Content .factory/config.json -Raw
Set-Content .factory/config.json ($fullConfig.Replace('"check":', '"final_check": "ci", "check":')) -Encoding ascii
Expect "final_check ci without final_check_local is refused" (F final-check) 1
ExpectOutput "it names the missing setting" @('final-check') 'needs \"final_check_local\"'
if ($onWindows) { Set-Content local.cmd "@echo off`r`necho LOCAL PART" -Encoding ascii; $localCmd = '.\\local.cmd' } else { Set-Content local.sh "echo LOCAL PART" -Encoding ascii; $localCmd = 'sh local.sh' }
git add local.*; git commit -qm "local check" | Out-Null
Set-Content .factory/config.json ($fullConfig.Replace('"check":', "`"final_check`": `"ci`", `"final_check_local`": `"$localCmd`", `"check`":")) -Encoding ascii
$runsBefore = (Get-Content .factory/runs.txt).Count
ExpectOutput "with final_check ci, final-check runs only the local part and asks for a green pipeline" @('final-check') 'pipeline is green'
Expect "the full check did not run on the PC" ((Get-Content .factory/runs.txt).Count) $runsBefore
Expect "the pass records ci mode" ((Get-Content .factory/state.json -Raw | ConvertFrom-Json).final_check.mode) 'ci'
Set-Content .factory/config.json '{"final_check": "both", "check": "x"}' -Encoding ascii
Expect "an unknown final_check value is refused" (F final-check) 1
Set-Content .factory/config.json $fullConfig -NoNewline -Encoding ascii
Expect "first full-check failure: repair try" (F final-check) 1
Expect "second full-check failure stops the build" (F final-check) 2
Pop-Location

# Flaky re-run in the full check: a test that fails once in a file the branch never touched is re-run alone, then the
# full check runs again. Needs a real xUnit project.
if (-not (Test-Path env:FACTORY_TEST_SKIP_DOTNET_TESTS)) {
    $dir5 = Join-Path ([IO.Path]::GetTempPath()) ("factory-flaky-" + [guid]::NewGuid().ToString('N').Substring(0, 8))
    New-Item -ItemType Directory $dir5 | Out-Null
    Push-Location $dir5
    git init -q -b main
    git config user.email test@example.com
    git config user.name test
    New-Item -ItemType Directory .factory, specs, tests/Flaky.Tests | Out-Null
    Copy-Item $fc .factory/factory.cs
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
        if (System.IO.File.Exists(once)) { System.IO.File.Delete(once); throw new System.Exception("fails once"); }
    }
}
'@ -Encoding ascii
    $env:FLAKY_ONCE = Join-Path $dir5 'flaky-once'
    Set-Content .factory/config.json '{"check": "dotnet test tests/Flaky.Tests", "claude_md_check": false, "format": false}' -Encoding ascii
    Set-Content .gitignore ".factory/state.json`n.factory/last-check.txt`nbin/`nobj/" -Encoding ascii
    Set-Content specs/001-flaky.md "# Plan: flaky`n$good2`n### Task 1: change`n$t" -Encoding ascii
    dotnet build tests/Flaky.Tests -v q --nologo 2>&1 | Out-Null
    git add -A; git commit -qm init
    F start specs/001-flaky.md | Out-Null
    F red 1 --test (Green 1) | Out-Null
    Pass 1
    F check 1 | Out-Null; F commit 1 | Out-Null
    New-Item flaky-once -ItemType File | Out-Null
    ExpectOutput "a test that fails once in an untouched file is re-run in the full check" @('final-check') 'FLAKY: Flaky\.Tests\.TimingTests\.Sometimes'
    Expect "the flaky test is kept for the retro" ([bool]((Get-Content .factory/state.json -Raw | ConvertFrom-Json).flaky)) $true
    Pop-Location
}

# Time budget (v0.1.29): a passing done-when test over the time budget fails the check (not counted as an attempt)
# unless it is tagged Slow; a failing done-when test stops the attempt there (fail fast). Needs real xUnit tests.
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
        Set-Content .factory/config.json '{"check": ".\\full.cmd", "format": false}' -Encoding ascii
    } else {
        Set-Content full.sh "echo FULL CHECK" -Encoding ascii
        Set-Content .factory/config.json '{"check": "sh full.sh", "format": false}' -Encoding ascii
    }
    Set-Content .gitignore ".factory/state.json`n.factory/last-check.txt`nbin/`nobj/" -Encoding ascii
    $good3 = "Status: Approved 2026-10-23`n## Glossary`n| Term | Meaning |`n|---|---|`n| Rule | a check |`n## Differences from existing behaviour`nnone`n## Tasks"
    $t3 = "Tricky inputs: none (test)`nGap checklist: none (test)"
    Set-Content specs/001-budget.md "# Plan: budget`n$good3`n### Task 1: budget`n$t3`n### Task 2: fail fast`n$t3" -Encoding ascii
    dotnet build tests/P.Tests -v q --nologo 2>&1 | Out-Null
    git add -A; git commit -qm init
    F start specs/001-budget.md | Out-Null
    F red 1 --test (Green 1) | Out-Null
    Pass 1
    Set-Content src/Core/Rule.cs 'class Rule {}' -Encoding ascii
    ExpectOutput "a done-when test over the time budget fails the check" @('check', '1', '--test', 'dotnet test tests/P.Tests --filter FullyQualifiedName=P.Tests.T.Waits') 'slow test only\. Not counted as an attempt'
    Expect "the slow test is named with the fix" ((Get-Content .factory/last-check.txt -Raw) -match 'SLOWTEST: P\.Tests\.T\.Waits') $true
    Expect "an over-budget test is not an attempt" ((Get-Content .factory/state.json -Raw | ConvertFrom-Json).tasks[0].attempts) 0
    ExpectOutput "a slow test tagged Slow passes the budget" @('check', '1', '--test', 'dotnet test tests/P.Tests --filter FullyQualifiedName=P.Tests.T.TaggedWaits') 'PASS: task 1'
    Expect "task 1 commits" (F commit 1) 0
    F red 2 --test (Green 2) | Out-Null
    Pass 2
    Set-Content src/Core/Rule2.cs 'class Rule2 {}' -Encoding ascii
    New-Item broken -ItemType File | Out-Null
    Expect "a failing done-when test fails the attempt" (F check 2 --test 'dotnet test tests/P.Tests --filter FullyQualifiedName=P.Tests.T.Broken') 1
    Expect "the earlier tasks' tests did not run after it" ((Get-Content .factory/last-check.txt -Raw) -match 'earlier tests') $false
    Expect "a fail-fast attempt still counts" ((Get-Content .factory/state.json -Raw | ConvertFrom-Json).tasks[1].attempts) 1
    Remove-Item broken
    Set-Content .factory/config.json ((Get-Content .factory/config.json -Raw).Replace('"format": false', '"format": false, "test_budget_seconds": 0, "claude_md_check": false')) -Encoding ascii
    git commit -qam "budget off"
    Set-Content tests/P.Tests/U.cs "namespace P.Tests;`npublic class U { [Xunit.Fact, Xunit.Trait(`"Category`", `"Slow`")] public void Real() { } }" -Encoding ascii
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
# Check only at the end (default since v0.2.0): an attempt runs only tests; "check_each_task": true adds the full check.
Set-Content .factory/config.json '{"check": "exit 1"}' -Encoding ascii
Expect "red before the check" (F red 1 --test (Green 1)) 0
Pass 1
ExpectOutput "by default an attempt runs only the tests" @('check', '1') 'PASS: task 1'
Set-Content .factory/config.json '{"check": "exit 1", "check_each_task": true}' -Encoding ascii
Expect "check_each_task true runs the full check every attempt" (F check 1) 1
# A stopped build skips the full check at finish (v0.1.33): nothing goes to a merge request.
Set-Content .factory/config.json '{"check": "echo ran> check-ran.txt", "claude_md_check": false}' -Encoding ascii
F stop "test stop" | Out-Null
ExpectOutput "finish on a stopped build says it skips the full check" @('finish') 'full check is skipped'
Expect "finish on a stopped build does not run the check" (Test-Path check-ran.txt) $false
Pop-Location

# Look before building and fix in the same build (v0.3.0): with "design" or "references" in config, every task needs a
# Reuse line (and a Design line); review findings become fix tasks F1, F2 in one round; the retro flags warning signs.
$dir5 = Join-Path ([IO.Path]::GetTempPath()) ("factory-look-" + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory $dir5 | Out-Null
Push-Location $dir5
git init -q -b main
git config user.email test@example.com
git config user.name test
New-Item -ItemType Directory .factory, specs, src/App | Out-Null
Copy-Item $fc .factory/factory.cs
Set-Content .factory/config.json '{"check": "git --version", "claude_md_check": false, "design": "design.html", "references": ["../dialsoft"]}' -Encoding ascii
Set-Content .gitignore ".factory/state.json`n.factory/last-check.txt`n.factory/pr-body.md" -Encoding ascii
Set-Content design.html '<div class="call-panel"><button style="color:green">Answer</button></div>' -Encoding ascii
Set-Content src/App/App.csproj '<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><PackageReference Include="SIPSorcery" Version="8.0.23" /></ItemGroup></Project>' -Encoding ascii
$look = "Status: Approved 2026-12-11`n## Glossary`n| Term | Meaning |`n|---|---|`n| Hold | the call waits |`n## Differences from existing behaviour`nnone`n## Tasks"
Set-Content specs/010-nolines.md "# Plan: nolines`n$look`n### Task 1: hold button`n**Files:** ``src/App/Main.axaml```nTricky inputs: none (test)`nGap checklist: none (test)" -Encoding ascii
Set-Content specs/011-na.md "# Plan: na`n$look`n### Task 1: hold button`n**Files:** ``src/App/Main.axaml```n**Reuse:** build new because test`n**Design:** n/a (no screen)`nTricky inputs: none (test)`nGap checklist: none (test)" -Encoding ascii
Set-Content specs/013-paths.md "# Plan: paths`n$look`n### Task 1: hold button`n**Files:** ``src/App/HoldButton.axaml```n**Reuse:** build new because test`n**Design:** ``Downloads/design.html``, call panel (2020-01-01); the button lives in ``HoldButton.axaml``; see ``src/Nope.cs```nTricky inputs: none (test)`nGap checklist: none (test)" -Encoding ascii
Set-Content specs/012-hold.md "# Plan: hold`n$look`n### Task 1: hold button`n**Files:** ``src/App/Main.axaml```n**Reuse:** SIPSorcery ``SIPUserAgent.Hold()`` (https://sipsorcery-org.github.io)`n**Design:** design.html, call panel (2020-01-01)`nTricky inputs: none (test)`nGap checklist: none (test)" -Encoding ascii
git add -A; git commit -qm init
Expect "a plan without Reuse and Design lines is refused" (F start specs/010-nolines.md) 1
ExpectOutput "it asks for the Reuse line" @('start', 'specs/010-nolines.md') 'Task 1 has no "\*\*Reuse:\*\*" line'
ExpectOutput "it asks for the Design line" @('start', 'specs/010-nolines.md') 'Task 1 has no "\*\*Design:\*\*" line'
ExpectOutput "a screen task cannot be Design n/a" @('start', 'specs/011-na.md') 'changes screen files'
ExpectOutput "design prints the design file" @('design') 'design: design\.html'
$pathsOut = & dotnet run .factory/factory.cs -- start specs/013-paths.md 2>&1 | Out-String
Expect "the design file is not a missing path" ($pathsOut -match 'mentions .*design') $false
Expect "a bare file name in a Files line path is not missing" ($pathsOut -match 'mentions HoldButton') $false
Expect "a really missing file is still refused" ($pathsOut -match 'mentions src/Nope\.cs') $true
ExpectOutput "design lists the libraries with versions" @('design') 'SIPSorcery 8\.0\.23'
$startOut = & dotnet run .factory/factory.cs -- start specs/012-hold.md 2>&1 | Out-String
Expect "a plan with Reuse and Design lines starts" $LASTEXITCODE 0
Expect "start warns when the design is newer than the plan's Design lines" ($startOut -match 'changed on') $true
F red 1 --test (Green 1) | Out-Null
Pass 1
Expect "task 1 passes" (F check 1) 0
Expect "task 1 commits" (F commit 1) 0
Expect "a review finding becomes a fix task" (F fix "Hold does not use the SIPSorcery hold; the Answer icon colour differs from the design") 0
Expect "the build is building again" ((Get-Content .factory/state.json -Raw | ConvertFrom-Json).status) 'building'
Expect "a second finding joins the round before it starts" (F fix "second finding") 0
ExpectOutput "the fix task brief carries the finding" @('task', 'F1') 'Finding:'
ExpectOutput "a fix task starts large (Opus high)" @('route', 'F1') 'model: opus\s+effort: high'
F red F1 --test (Green F1) | Out-Null
Expect "once a fix has started, no more findings join" (F fix "late finding") 1
Pass F1
Expect "fix F1 passes" (F check F1) 0
Expect "fix F1 commits" (F commit F1) 0
F red F2 --test (Green F2) | Out-Null
Pass F2
Expect "fix F2 passes" (F check F2) 0
Expect "fix F2 commits" (F commit F2) 0
# v0.3.2: a second, small round (at most 2 findings); a third review with findings stops.
Expect "a second review's small finding becomes fix round 2" (F fix "test no longer guards the moved code") 0
Expect "a second small finding joins round 2" (F fix "second small finding") 0
Expect "round 2 takes at most 2 findings" (F fix "third finding in round 2") 2
ExpectOutput "the fix task brief asks about tests that guard moved code" @('task', 'F3') 'Tests that guard moved code'
foreach ($f in 'F3', 'F4') { F red $f --test (Green $f) | Out-Null; Pass $f; Expect "fix $f passes" (F check $f) 0; Expect "fix $f commits" (F commit $f) 0 }
Expect "a third fix round stops the build" (F fix "still broken") 2
Expect "final-check after the fixes" (F final-check) 0
Expect "finish" (F finish) 0
$m5 = Get-Content .factory/metrics.jsonl | Select-Object -Last 1 | ConvertFrom-Json
Expect "metrics count the review fix tasks" $m5.review_fix_tasks 4
Expect "metrics count the tasks with a library in Reuse" $m5.reuse_named 1
Expect "metrics count the tasks with a Design line" $m5.design_tasks 1
Expect "the retro flags possible reinvention" ($m5.reinvention_flags -ge 1) $true
Expect "the retro flags a design gap" ($m5.design_gap_flags -ge 1) $true
$retro5 = Get-Content (Join-Path (git rev-parse --git-common-dir) 'factory/retros/012-hold.md') -Raw
Expect "the retro has warning signs" ($retro5 -match '## Warning signs') $true
Expect "the retro names the library" ($retro5 -match 'reinvention: .*SIPSorcery') $true
Expect "the merge request lists the review fixes" ((Get-Content .factory/pr-body.md -Raw) -match 'Review fixes in this build:\*\* 4') $true
Expect "reinvention is a retro bucket" (F decide --bucket reinvention --change "docs/libraries.md: hold uses SIPUserAgent.Hold()" --metric reinvention_flags) 0
Pop-Location

# ---------- Gitflow guards (v0.4.0, ADR-017) ----------
$dirG = Join-Path ([IO.Path]::GetTempPath()) ("factory-gitflow-" + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory $dirG | Out-Null
Push-Location $dirG
git init -q -b main
git config user.email test@example.com
git config user.name test
New-Item -ItemType Directory .factory, specs | Out-Null
Copy-Item $fc .factory/factory.cs
Set-Content .gitignore ".factory/state.json`n.factory/last-check.txt" -Encoding ascii
if ($onWindows) { Set-Content .factory/config.json '{"check": "cmd /c exit 0", "branching": "gitflow"}' -Encoding ascii }
else { Set-Content .factory/config.json '{"check": "true", "branching": "gitflow"}' -Encoding ascii }
Set-Content specs/003-old.md "# Plan: old" -Encoding ascii
git add -A; git commit -qm init
git branch develop
# A plan /spec committed on its own branch from develop (Gitflow).
git switch -q -c feature/007-cart develop
Set-Content specs/007-cart.md "# Plan: cart`n$good`n### Task 1: add button`nTricky inputs: none (test)`nGap checklist: none (test)" -Encoding ascii
git add -A; git commit -qm "spec: cart"
# A plan on a branch that also holds code: stacked on other work.
git switch -q -c feature/008-stacked develop
Set-Content app.cs "code" -Encoding ascii
Set-Content specs/008-stacked.md "# Plan: stacked`n$good`n### Task 1: x`nTricky inputs: none (test)`nGap checklist: none (test)" -Encoding ascii
git add -A; git commit -qm "code and spec"
git switch -q main
ExpectOutput "gitflow: next-number counts plans on every branch" @('next-number') '(?m)^009'
ExpectOutput "gitflow: next-number reserves a number" @('next-number', 'refunds') 'Reserved 009'
ExpectOutput "gitflow: a reserved number is skipped" @('next-number') '(?m)^010'
git switch -q feature/007-cart
git switch -q main
git checkout -q feature/007-cart -- specs/007-cart.md; git commit -qm "plan on main" 2>$null | Out-Null
ExpectOutput "gitflow: start refuses main" @('start', 'specs/007-cart.md') 'Gitflow: you are on .main.'
git switch -q feature/008-stacked
ExpectOutput "gitflow: start refuses a plan branch that holds code" @('start', 'specs/008-stacked.md') 'stacked on other work'
git switch -q feature/007-cart
Expect "gitflow: start runs on the plan's own branch" (F start specs/007-cart.md) 0
$stateG = Get-Content .factory/state.json -Raw | ConvertFrom-Json
Expect "gitflow: the merge request goes into develop" $stateG.base 'develop'
F stop "test over" | Out-Null
Remove-Item .factory/state.json
git switch -q develop
ExpectOutput "gitflow: hotfix starts only from main" @('hotfix', 'start', '1.0.1') 'starts from .main.'
ExpectOutput "gitflow: a release needs a real version" @('release', 'start', 'one') 'should look like'
$relOut = & dotnet run .factory/factory.cs -- release start 1.0 2>&1 | Out-String
Expect "gitflow: release start makes the branch" ((git branch --show-current) -eq 'release/1.0') $true
Expect "gitflow: release start says what comes next" ($relOut -match 'factory release finish 1.0') $true
ExpectOutput "gitflow: tag only on main" @('tag', '1.0.0') 'tags go on .main.'
git switch -q main
git merge -q --no-ff release/1.0 -m "Release 1.0" 2>$null | Out-Null
$tagOut = & dotnet run .factory/factory.cs -- tag 1.0.0 2>&1 | Out-String
Expect "gitflow: tag marks main" ((git tag --list 'v1.0.0') -eq 'v1.0.0') $true
ExpectOutput "gitflow: the same tag twice is refused" @('tag', '1.0.0') 'already exists'
Set-Content .factory/config.json '{"check": "true"}' -Encoding ascii
ExpectOutput "simple branching: release is refused" @('release', 'start', '2.0') 'Gitflow step'
Pop-Location

if ($bad -eq 0) { Write-Host "`nAll checks passed. Test repo left at $dir" -ForegroundColor Green }
else { Write-Host "`n$bad check(s) failed. Test repo left at $dir; send me the output." -ForegroundColor Red }

# Non-zero exit on failure, so CI (and scripts) can tell.
if ($bad -ne 0) { exit 1 }
