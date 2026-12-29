#:property TargetFramework=net10.0
#:property TreatWarningsAsErrors=false
// The factory script: the referee for /build (ADR-006).
//
// Claude calls it; it decides. It counts attempts, stops after too many
// failures, and refuses to commit work that has not passed the check.
//
//   dotnet run "$METHODOLOGY_ROOT/scripts/factory.cs" -- start  specs/001-cart.md
//   dotnet run "$METHODOLOGY_ROOT/scripts/factory.cs" -- red    1 --test "dotnet test --filter AddBook" (must FAIL and run tests: test first)
//   dotnet run "$METHODOLOGY_ROOT/scripts/factory.cs" -- red    1 --skip "docs only"           (task needs no test)
//   dotnet run "$METHODOLOGY_ROOT/scripts/factory.cs" -- check  1   (runs red's test command, then the earlier tasks' tests)
//   dotnet run "$METHODOLOGY_ROOT/scripts/factory.cs" -- review 1 --pass | --fail "findings" (when config names a reviewer)
//   dotnet run "$METHODOLOGY_ROOT/scripts/factory.cs" -- commit 1 -m "add-to-cart button"
//   dotnet run "$METHODOLOGY_ROOT/scripts/factory.cs" -- status
//   dotnet run "$METHODOLOGY_ROOT/scripts/factory.cs" -- task   1   (only what task 1 needs from the plan: saves tokens per subagent)
//   dotnet run "$METHODOLOGY_ROOT/scripts/factory.cs" -- route  1   (model and effort for task 1's next implementer, from its size)
//   dotnet run "$METHODOLOGY_ROOT/scripts/factory.cs" -- final-check   (the full check once all tasks are committed; one repair try)
//   dotnet run "$METHODOLOGY_ROOT/scripts/factory.cs" -- fix "finding" | fix --file f (a review finding becomes a fix task in this build, v0.3.0)
//   dotnet run "$METHODOLOGY_ROOT/scripts/factory.cs" -- design      (where the finished design is, its date, and the reference projects, v0.3.0)
//   dotnet run "$METHODOLOGY_ROOT/scripts/factory.cs" -- stop "reason" (Code Evaluation failed: hand back to you)
//   dotnet run "$METHODOLOGY_ROOT/scripts/factory.cs" -- finish        (end of feature: metrics + PR body)
//   dotnet run "$METHODOLOGY_ROOT/scripts/factory.cs" -- open-pr [--dry-run] (GitHub PR or GitLab MR into the base branch)
//   dotnet run "$METHODOLOGY_ROOT/scripts/factory.cs" -- decide --bucket context-gap --change "..." --metric first_pass_rate
//   dotnet run "$METHODOLOGY_ROOT/scripts/factory.cs" -- decide --none "reason"   (the retro decision; start waits for it)
//   dotnet run "$METHODOLOGY_ROOT/scripts/factory.cs" -- note "finding" | note --file f (adds to the newest retro, for the next /spec)
//   dotnet run "$METHODOLOGY_ROOT/scripts/factory.cs" -- propose --file f   (a change to CLAUDE.md, rules or docs, with evidence)
//   dotnet run "$METHODOLOGY_ROOT/scripts/factory.cs" -- proposals [--count] (the ones waiting for you)
//   dotnet run "$METHODOLOGY_ROOT/scripts/factory.cs" -- proposal N --accept | --reject "reason" (accept always asks you)
//   dotnet run "$METHODOLOGY_ROOT/scripts/factory.cs" -- report [--days N] [--html] (summary; --html writes and opens a page with charts)
//   dotnet run "$METHODOLOGY_ROOT/scripts/factory.cs" -- next-number [short-name] (next free spec number across all branches and
//                                                       worktrees; with a name it is reserved for this PC's worktrees, v0.4.0)
//   dotnet run "$METHODOLOGY_ROOT/scripts/factory.cs" -- release start|finish <version>   (Gitflow only, v0.4.0)
//   dotnet run "$METHODOLOGY_ROOT/scripts/factory.cs" -- hotfix  start|finish <version>   (Gitflow only, v0.4.0)
//   dotnet run "$METHODOLOGY_ROOT/scripts/factory.cs" -- tag <version>  (on main after the release/hotfix merged: tag v<version>)
//
// .factory/config.json: "check" (required: the full check, run once at the end), "reviewer" (agent name, per task;
// leave it out to rely on the review of the whole feature), "host" ("gitlab" | "github", default from the origin URL),
// "base" (branch PRs/MRs target, default "main"), "specs" (plan folder, default "specs"), "adrs" (ADR folder, default
// "docs/adr"), "flaky_rerun" (false: never re-run a failed test alone), "test_budget_seconds" (default 2, 0 = off: a
// passing done-when test slower than this fails the check, as a mechanical failure, unless tagged Slow),
// "feature_tests" (default true; false: an attempt does not re-run the earlier tasks' tests), "check_each_task"
// (default false since v0.2.0; true: every attempt also runs the full check), "design" (path to the finished design,
// for example an HTML file; v0.3.0), "references" (projects, folders or URLs to look in for existing solutions; v0.3.0).
// With "design" or "references" in config, every task in a plan needs a "**Reuse:**" line, and with "design" a
// "**Design:**" line too (start refuses without them).
// "branching": "gitflow" (v0.4.0, ADR-017) turns on the Gitflow guards: "base" is develop (default "develop"), "main"
// is the live branch (default "main"). start then only runs on develop, on the plan's own feature/<NNN>-... branch
// that /spec made (plan files only), or on a release/ or hotfix/ branch (its merge request goes back into that branch).
// Without "branching" (or with "simple") everything works as before.
// "final_check": "ci" (v0.4.1) with "final_check_local": "<command>": the pipeline of the merge request runs the full
// suite, so final-check runs only the local command (what CI can't run, such as Windows-only tests, build, format).
// The PR body then says to merge only on a green pipeline. Without it, final-check runs "check" as before.
//
// Improvement loop (ADR-016): finish writes a retro to <git common dir>/factory/retros/, shared by all
// worktrees and never pushed. The next start refuses until 'decide' records what changes because of it.
//
// Exit codes: 0 = ok, 1 = failed (rework allowed), 2 = STOP (needs you).
// Needs the .NET 10 SDK and git. Stores numbers and IDs only, never code or prompts.

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

const int MaxAttempts = 3; // first try + 2 reworks (ADR-004)
const int MaxFinalRepairs = 1; // repair tries after the full check finds new problems (v0.2.0)
const int MaxMechanical = 5; // failures that are only build, format or a locked file: not attempts, but capped
const int MaxPlanWords = 2500; // above this, start warns: every subagent pays for the shared sections
const string Factory = ".factory";
string StatePath = Path.Combine(Factory, "state.json");
string ConfigPath = Path.Combine(Factory, "config.json");
string BaselinePath = Path.Combine(Factory, "baseline.txt");
string LastCheckPath = Path.Combine(Factory, "last-check.txt");
string MetricsPath = Path.Combine(Factory, "metrics.jsonl");
string PrBodyPath = Path.Combine(Factory, "pr-body.md");

// In a worktree .git is a file, not a folder.
if (!Directory.Exists(".git") && !File.Exists(".git")) Die("run this from the repo root.");
Directory.CreateDirectory(Factory);
// The improvement loop's files live in the shared .git folder: they survive a STOP on an unmerged branch,
// every worktree sees the same ones, and they are never pushed.
string LoopDir = Path.Combine(Path.GetFullPath(Git("rev-parse", "--git-common-dir")), "factory");
string RetroDir = Path.Combine(LoopDir, "retros");
const string TextTaskWords = @"\b(pars(e|es|ed|er|ing)|redact\w*|mask\w*|saniti[sz]\w*|escap\w*|normali[sz]\w*|validat\w*|regex\w*|deserializ\w*)\b";
const int MinInputRows = 5;
// The gap checklist every task answers in /spec (v0.1.26). Almost every spec gap in the retros was one of these:
// something interrupted or overlapping, a slow or missing service, data saved before the change, a session ending,
// another file that depends on what the task changes, or typed text. One list instead of a new rule per retro.
string[] GapCases = { "Interrupted", "Two at once", "Slow or down", "Old data", "Session ends", "Who else uses it", "Typed input" };
string LoopMetricsPath = Path.Combine(LoopDir, "metrics.jsonl");
string ImprovementsPath = Path.Combine(LoopDir, "improvements.jsonl");
// Proposed changes to Claude's context files (CLAUDE.md, .claude/rules/, docs). Claude proposes, you decide.
string ProposalsPath = Path.Combine(LoopDir, "context-proposals.jsonl");
const int MaxPendingProposals = 5; // more than this and nobody reads them
// Metrics where higher is better; for every other number lower is better.
string[] HigherIsBetter = { "first_pass_rate", "done_when_coverage", "test_first_rate", "first_pass_rate_sonnet", "first_pass_rate_opus" };
// The retro changes this repo's context only (v0.2.0): the plan, CLAUDE.md, .claude/rules/, folder CLAUDE.md files.
// Ideas for the plugin itself are not retro decisions.
// v0.3.0: design-gap (built from an old or unread design) and reinvention (wrote what a library already does).
string[] Buckets = { "spec-gap", "context-gap", "model-slip", "design-gap", "reinvention" };
const int MaxFixTasks = 5; // review findings turned into fix tasks in one build (v0.3.0); more means the plan was wrong
const int MaxFixRounds = 2; // v0.3.2: a second, small round (at most MaxSecondRoundFixes findings) before a review stops the build
const int MaxSecondRoundFixes = 2;

if (args.Length == 0) Usage();
switch (args[0])
{
    case "start": if (args.Length < 2) Usage(); Start(args[1]); break;
    case "red": if (args.Length < 2) Usage(); Red(args[1], Option("--test"), Option("--skip")); break;
    case "check": if (args.Length < 2) Usage(); Check(args[1], Option("--test")); break;
    case "review": if (args.Length < 2) Usage(); Review(args[1], args.Contains("--pass"), Option("--fail")); break;
    case "commit": if (args.Length < 2) Usage(); Commit(args[1], Option("-m")); break;
    case "status": Status(); break;
    case "task": if (args.Length < 2) Usage(); TaskBrief(args[1]); break;
    case "route": if (args.Length < 2) Usage(); RouteCommand(args[1]); break;
    case "final-check": FinalCheckCommand(); break;
    case "finish": Finish(); break;
    case "open-pr": OpenPr(args.Contains("--dry-run")); break;
    case "note": if (args.Length < 2) Usage(); Note(NoteText()); break;
    case "propose": if (args.Length < 2) Usage(); Propose(NoteText()); break;
    case "proposals": Proposals(args.Contains("--count")); break;
    case "proposal": if (args.Length < 3) Usage(); DecideProposal(args[1], args.Contains("--accept"), Option("--reject")); break;
    case "decide": Decide(Option("--bucket"), Option("--change"), Option("--metric"), Option("--where"), Option("--none"), Option("--feature")); break;
    case "fix": if (args.Length < 2) Usage(); Fix(NoteText()); break;
    case "design": DesignCommand(); break;
    case "stop": StopCommand(args.Length > 1 ? args[1] : "stopped by /build"); break;
    case "next-number": NextNumber(args.Length > 1 ? args[1] : null); break;
    case "release": if (args.Length < 3) Usage(); FlowBranch("release", args[1], args[2]); break;
    case "hotfix": if (args.Length < 3) Usage(); FlowBranch("hotfix", args[1], args[2]); break;
    case "tag": if (args.Length < 2) Usage(); TagRelease(args[1]); break;
    case "report": Report(int.TryParse(Option("--days") ?? (args.Length > 1 ? args[1] : ""), out var d) ? d : 14, args.Contains("--html")); break;
    default: Usage(); break;
}
return 0;

// ---------- commands ----------

void Start(string plan)
{
    plan = plan.TrimStart('@'); // "@docs/specs/x.md" is how Claude Code mentions a file
    if (!File.Exists(plan)) Die($"plan {plan} not found.");
    var text = File.ReadAllText(plan);
    if (!Regex.IsMatch(text, @"^Status:\s*Approved", RegexOptions.Multiline))
        Die("plan is not approved. Run /spec and approve it first.");
    if (Git("ls-files", plan) == "" || Git("status", "--porcelain", "--", plan) != "")
        Die("plan has uncommitted changes. An approved plan must be committed as-is.");
    var specs = Folder(LoadJson(ConfigPath, "Run /onboard first."), "specs", "specs");
    if (!RepoPath(plan).StartsWith(specs + "/"))
        Die($"plans live in {specs}/ (\"specs\" in {ConfigPath}), where the hooks lock them during /build. Move the plan there.");
    var earlier = SameGoalPlans(plan, text, specs);
    if (earlier.Count > 0)
        Console.WriteLine($"Warning: {earlier.Count} earlier plan(s) have the same goal \"{PlanTitle(text)}\" ({string.Join(", ", earlier)}). " +
            $"This is try {earlier.Count + 1} at the same goal. If those builds stopped, the design may be the problem, not the plan: " +
            "rethink the approach (a library that already does it, a different design) before building again.");
    var planWords = Regex.Matches(text, @"\S+").Count;
    if (planWords > MaxPlanWords)
        Console.WriteLine($"Warning: the plan is {planWords} words (aim for under {MaxPlanWords}). Every implementer and reviewer reads its shared sections, " +
            "so a long glossary or design costs tokens on every task. Split the plan, or move rules into code and tests.");

    if (File.Exists(StatePath))
    {
        var old = LoadJson(StatePath, "");
        if (Str(old, "plan") == plan && Str(old, "status") == "building")
        {
            if (!PlanUnchanged(old)) Stop(old, "the plan changed since the build started. Rerun /spec.");
            Git("switch", Str(old, "branch"));
            Console.WriteLine($"Resuming {Str(old, "feature")} on {Str(old, "branch")}.");
            Status();
            return;
        }
        if (Str(old, "status") == "building")
            Die($"another feature is still building ({Str(old, "plan")}). Finish or stop it first.");
    }

    // Improvement loop gate: the last build's retro needs a decision before the next build starts.
    var undecided = UndecidedRetros();
    if (undecided.Count > 0)
        Die($"the last build ({string.Join(", ", undecided)}) has no retro decision. Run /retro, or: factory decide --none \"<reason>\"");

    var startConfig = LoadJson(ConfigPath, "Run /onboard first.");
    var planProblems = PlanProblems(text, startConfig);
    if (planProblems.Count > 0)
        Die("the plan has gaps the build would trip over. Fix them with /spec and approve again:\n  - " + string.Join("\n  - ", planProblems));

    if (Git("status", "--porcelain", "--untracked-files=no") != "")
        Die("working tree has uncommitted changes. Commit or stash them first.");
    // Untracked files that are already lying around (drafts, notes, an uncommitted metrics.jsonl) are not part of
    // this feature: remember them so "factory commit" never sweeps them into a task commit.
    var leftOut = new JsonArray();
    foreach (var f in Git("ls-files", "--others", "--exclude-standard").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        leftOut.Add(JsonValue.Create(f.Trim()));

    var tasks = new JsonArray();
    foreach (Match m in Regex.Matches(text, @"^###\s*Task\s+(\d+)\s*:\s*(.+?)\s*$", RegexOptions.Multiline))
        tasks.Add(new JsonObject
        {
            ["id"] = m.Groups[1].Value,
            ["name"] = m.Groups[2].Value,
            ["status"] = "pending",
            ["attempts"] = 0,
            ["started"] = null,
            ["ended"] = null,
        });
    if (tasks.Count == 0) Die("no tasks found. Tasks must be headed '### Task 1: <name>'.");

    var feature = Path.GetFileNameWithoutExtension(plan);
    var branch = $"feat/{feature}";
    // The feature must start from the configured base branch, or the PR/MR would carry unrelated commits.
    var current = Git("branch", "--show-current");
    var configBase = IsGitflow(startConfig) ? DevelopOf(startConfig) : Str(startConfig, "base");
    // A follow-up spec may build on top of a stopped build's branch: its commits then go into this MR too.
    var previous = File.Exists(StatePath) ? LoadJson(StatePath, "") : null;
    var stackedOn = previous != null && Str(previous, "status") == "stopped-recorded" && Str(previous, "branch") == current ? previous : null;
    string baseBranch = "";
    if (IsGitflow(startConfig) && stackedOn == null)
    {
        // Gitflow guard (v0.4.0): a feature never starts from another feature, from main or from a stray branch.
        if (current.StartsWith("release/") || current.StartsWith("hotfix/"))
            baseBranch = current; // a fix for the release or hotfix being tested: its merge request goes back into it
        else if (current == configBase)
            baseBranch = configBase;
        else if (OwnPlanBranchProblem(current, feature, configBase, specs, Folder(startConfig, "adrs", "docs/adr")) is { } why)
        {
            if (why != "") Die(why);
            baseBranch = configBase; // the plan's own branch from /spec: plan and code go into develop in one merge request
        }
        else
            Die($"Gitflow: you are on '{current}'. A build starts from '{configBase}', from this plan's own branch " +
                $"(feature/{PlanNumber(feature)}-..., made by /spec), or from a release/ or hotfix/ branch. Switch there and pull first.");
    }
    else
    {
        if (configBase != "" && current != configBase && stackedOn == null)
            Die($"you are on '{current}'. Switch to the base branch '{configBase}' (and pull) first, or to the branch of the stopped build this plan follows up.");
        // main, master, develop...: whatever the feature starts from, or what the stopped build was heading for.
        baseBranch = configBase != "" ? configBase : stackedOn != null ? BaseOf(new JsonObject(), stackedOn) : current;
    }
    if (Git("branch", "--list", branch) != "") Die($"branch {branch} already exists. Delete it or rename the plan.");
    Git("switch", "-c", branch);

    var state = new JsonObject
    {
        ["feature"] = feature,
        ["plan"] = plan,
        ["plan_hash"] = FileHash(plan),
        ["plan_commit"] = Git("log", "-1", "--format=%H", "--", plan),
        ["branch"] = branch,
        ["base"] = baseBranch,
        ["stacked_on"] = stackedOn != null ? Str(stackedOn, "feature") : null,
        ["status"] = "building",
        ["started"] = Now(),
        ["ended"] = null,
        ["tasks"] = tasks,
        ["left_out"] = leftOut,
        ["same_goal_tries"] = earlier.Count + 1,
        ["design"] = DesignInfo(startConfig, text),
    };
    Save(state);
    Console.WriteLine($"Started {feature} on branch {branch} with {tasks.Count} tasks.");
    if (stackedOn != null) Console.WriteLine($"Built on top of the stopped build {Str(stackedOn, "feature")}: its commits go into the same merge request, into {baseBranch}.");
    foreach (var t in tasks) Console.WriteLine($"  Task {Str(t!, "id")}: {Str(t!, "name")}");
    if (state["design"]?["stale"]?.GetValue<bool>() == true)
        Console.WriteLine($"Warning: the design file {Str(state["design"]!, "path")} changed on {Str(state["design"]!, "modified")}, after the date the plan's Design lines name. " +
            "If the screens changed, rerun /spec; otherwise the retro will ask whether this build used an old design.");
    if (leftOut.Count > 0)
        Console.WriteLine($"Note: {leftOut.Count} untracked file(s) were already here (for example {leftOut[0]}). They stay out of every task commit.");
}

// Test first: the task's new tests must fail before any code is written, or they do not test the new behaviour.
void Red(string taskId, string? testCmd, string? skipReason)
{
    var state = LoadJson(StatePath, "Run 'factory start <plan>' first.");
    if (Str(state, "status") != "building") Die($"feature is {Str(state, "status")}, not building.", 2);
    if (!PlanUnchanged(state)) Stop(state, "the plan changed during the build. Rerun /spec.");
    var task = FindTask(state, taskId);
    if (Str(task, "status") == "committed") Die($"task {taskId} is already committed.");

    if (skipReason != null)
    {
        task["red"] = new JsonObject { ["at"] = Now(), ["skipped"] = skipReason };
        Save(state);
        Console.WriteLine($"Task {taskId}: no test, recorded as skipped ({skipReason}). Now run: factory check {taskId}");
        return;
    }
    if (testCmd == null) Die("red needs --test \"<command for the new tests>\", or --skip \"<reason>\" for a task with no test.");

    Touch(task);
    var clock = Stopwatch.StartNew();
    var (code, output) = Shell(testCmd);
    AddTestTime(task, clock);
    // A filter that matches nothing runs no test, and that proves nothing (v0.2.0): with dotnet test it even exits 0.
    if (TestsRun(output) == 0)
    {
        Save(state);
        Die($"the command ran no tests (\"{testCmd}\"). Check the filter and the project path, then run red again.");
    }
    if (code == 0) { Save(state); Die("the tests passed before the code was written, so they do not test the new behaviour. Write a test that fails first."); }
    // The test files as they are now: check warns when they change afterwards (v0.2.0).
    var testFiles = TestFilesNow(state);
    task["red"] = new JsonObject
    {
        ["at"] = Now(),
        ["test"] = testCmd,
        ["test_files"] = new JsonArray(testFiles.Select(f => (JsonNode?)JsonValue.Create(f)).ToArray()),
        ["tests_hash"] = FilesHash(testFiles),
    };
    Save(state);
    Console.WriteLine($"RED: task {taskId} has a failing test. Write the code, then run: factory check {taskId}");
}

void Check(string taskId, string? testCmd)
{
    var state = LoadJson(StatePath, "Run 'factory start <plan>' first.");
    if (Str(state, "status") != "building") Die($"feature is {Str(state, "status")}, not building.", 2);
    if (!PlanUnchanged(state)) Stop(state, "the plan changed during the build. Rerun /spec.");
    var task = FindTask(state, taskId);
    if (Str(task, "status") == "committed") Die($"task {taskId} is already committed.");
    if (task["red"] == null)
        Die($"task {taskId} has no failing test on record. Test first: run 'factory red {taskId} --test \"<cmd>\"' before writing code.");
    task["review"] = null;
    Touch(task);

    var attempts = task["attempts"]!.GetValue<int>() + 1;
    task["started"] ??= Now();
    var config = LoadJson(ConfigPath, "Run /onboard first.");
    var clock = Stopwatch.StartNew();
    FormatChangedFiles(config, state);

    // The tests that must pass (v0.2.0): the command red saw fail, always, so the proof of red and the proof of green
    // are the same tests. A different --test is run as well, never instead.
    var redCmd = task["red"]?["test"]?.GetValue<string>();
    var commands = new List<string>();
    if (redCmd != null) commands.Add(redCmd);
    if (testCmd != null && testCmd != redCmd)
    {
        commands.Add(testCmd);
        if (redCmd != null) Console.WriteLine($"Note: --test differs from the command red recorded; both run (\"{redCmd}\" and \"{testCmd}\").");
    }

    var results = new List<(string Name, bool Ok, string Output)>();
    var newProblemLines = new List<string>();
    if (commands.Count > 0)
    {
        var step = Stopwatch.StartNew();
        foreach (var cmd in commands)
        {
            var (tc, tout, overBudget) = DoneWhenTests(cmd, BudgetSeconds(config));
            // A run that matched no test is not a pass: a mistyped filter would let every task through.
            if (TestsRun(tout) == 0)
            {
                tc = 1;
                tout += $"\nerror NOTESTS: \"{cmd}\" ran no tests. Fix the filter or the project path.";
            }
            results.Add(("done-when test", tc == 0, tout));
            // Test time budget (v0.1.29): a passing done-when test slower than the budget must get faster (fake time,
            // no real waits) or carry [Trait("Category", "Slow")].
            if (overBudget.Count > 0)
            {
                task["over_budget"] = (task["over_budget"]?.GetValue<int>() ?? 0) + 1;
                results.Add(("test time budget", false, string.Join("\n", overBudget.Select(t =>
                    $"error SLOWTEST: {t.Name} took {t.Seconds:0.0} s, over the {BudgetSeconds(config):0.#} s budget. Use fake time (FakeTimeProvider) instead of real waits, or tag it [Trait(\"Category\", \"Slow\")] if it must be slow."))));
            }
        }
        AddStepTime(task, "done_when", step);
        task["has_test"] = true;
    }
    // Tests edited after red (v0.2.0): allowed, because an honest fix to a test's setup is common, but recorded and
    // shown to the review of the whole feature, the retro and the merge request.
    var redFiles = (task["red"]?["test_files"] as JsonArray)?.Select(n => n!.GetValue<string>()).ToList();
    if (redFiles != null && redFiles.Count > 0 && FilesHash(redFiles) != Str(task["red"]!, "tests_hash"))
    {
        task["tests_changed_after_red"] = true;
        Console.WriteLine($"WARNING: test files changed after red ({string.Join(", ", redFiles)}). Recorded for the review and the merge request. " +
            "Change a test only when it is wrong, and say why in your report.");
    }

    // Fail fast (v0.1.29): when the task's own tests fail, nothing else can pass, so nothing else runs.
    var doneWhenFailed = results.Any(r => !r.Ok);
    if (doneWhenFailed)
    {
        task["fail_fast"] = (task["fail_fast"]?.GetValue<int>() ?? 0) + 1;
        newProblemLines = results.Where(r => !r.Ok).SelectMany(r => ProblemLines(r.Output)).OrderBy(x => x).ToList();
    }
    else if (config["feature_tests"] is not JsonValue ft || ft.GetValueKind() != JsonValueKind.False)
    {
        // The feature's earlier tests (v0.2.0): every attempt also re-runs the test commands of the tasks already
        // committed in this build, so a task that breaks an earlier one fails its own attempt, not the end of the build.
        var earlier = state["tasks"]!.AsArray().Select(t => t!)
            .Where(t => Str(t, "status") == "committed" && t["red"]?["test"] != null)
            .Select(t => (Id: Str(t, "id"), Cmd: t["red"]!["test"]!.GetValue<string>()))
            .Where(e => !commands.Contains(e.Cmd))
            .GroupBy(e => e.Cmd).Select(g => (Ids: string.Join(", ", g.Select(e => e.Id)), Cmd: g.Key)).ToList();
        if (earlier.Count > 0)
        {
            var step = Stopwatch.StartNew();
            Console.WriteLine($"Running the tests of the {earlier.Count} earlier task command(s) of this feature.");
            foreach (var (ids, cmd) in earlier)
            {
                var (ec, eout) = Shell(cmd);
                results.Add(($"earlier tests (task {ids})", ec == 0, eout));
            }
            AddStepTime(task, "feature_tests", step);
            task["feature_test_runs"] = (task["feature_test_runs"]?.GetValue<int>() ?? 0) + 1;
            newProblemLines = results.Where(r => !r.Ok).SelectMany(r => ProblemLines(r.Output)).OrderBy(x => x).ToList();
        }
    }

    // Check only at the end (default since v0.2.0): the full check runs once, in final-check, which stops the build on
    // any new problem, so nothing reaches the merge request unchecked. "check_each_task": true runs it every attempt.
    var everyAttempt = config["check_each_task"] is JsonValue each && each.GetValueKind() == JsonValueKind.True;
    if (!results.Any(r => !r.Ok) && everyAttempt)
    {
        var checkStep = Stopwatch.StartNew();
        var (code, output) = Shell(Str(config, "check"));
        AddStepTime(task, "check", checkStep);
        if (code == 0) results.Add(("check", true, output));
        else
        {
            var baseline = File.Exists(BaselinePath) ? ProblemLines(File.ReadAllText(BaselinePath)) : new HashSet<string>();
            var problems = ProblemLines(output);
            var newProblems = problems.Except(baseline).OrderBy(x => x).ToList();
            newProblemLines = newProblems;
            if (newProblems.Count > 0)
                output += "\n--- NEW problems (not in baseline) ---\n" + string.Join("\n", newProblems);
            // A check that fails without printing any recognisable problem (for example, it could not start)
            // must never count as a pass, or a broken check command would let every task through.
            var unrecognisedFailure = problems.Count == 0;
            if (unrecognisedFailure)
                output += $"\n--- The check exited with code {code} but printed no recognisable problem. Treated as a failure. ---";
            results.Add(("check vs baseline", newProblems.Count == 0 && !unrecognisedFailure, output));
        }
    }
    else if (!results.Any(r => !r.Ok))
        Console.WriteLine(commands.Count > 0 ? "Tests passed. The full check runs once all tasks are committed (factory final-check)." :
            "No test for this task: nothing runs now. The full check runs once all tasks are committed (factory final-check).");
    AddTestTime(task, clock);

    var passed = results.All(r => r.Ok);
    // A test that fails in a file this task did not touch may be flaky (timing, load). Re-run just that test once:
    // if it passes now, the attempt is not used up and the test is listed for the retro. Failing twice is a real failure.
    List<string>? flaky = null;
    if (!passed && config["flaky_rerun"]?.GetValue<bool>() != false)
    {
        flaky = FlakyRerun(string.Join("\n", results.Where(r => !r.Ok).Select(r => r.Output)), ChangedFiles(state));
        if (flaky != null)
        {
            passed = true;
            RecordFlaky(state, task, flaky);
            results.Add(("flaky re-run", true, "Failed, then passed when re-run alone: " + string.Join(", ", flaky) +
                "\nThe rest of the check after the tests did not run this time; final-check runs the full check."));
        }
    }
    File.WriteAllText(LastCheckPath, string.Join("\n\n", results.Select(r => $"===== {r.Name} =====\n{r.Output}")));
    task["last_check"] = new JsonObject { ["at"] = Now(), ["passed"] = passed };

    if (passed)
    {
        task["attempts"] = attempts;
        task["status"] = "passed";
        task["fingerprint"] = TreeFingerprint();
        Save(state);
        if (flaky != null)
            Console.WriteLine($"FLAKY: {string.Join(", ", flaky)} failed in a file this task did not change, then passed when re-run alone. Recorded for the retro.");
        Console.WriteLine($"PASS: task {taskId} on attempt {attempts}. Now run: factory commit {taskId}");
        return;
    }
    task["status"] = "failed";
    var failed = string.Join(", ", results.Where(r => !r.Ok).Select(r => r.Name).Distinct());
    // A failure that is only a compile error, a locked file, formatting or a filter that ran nothing says nothing about
    // the task's logic: it does not use up one of the 3 attempts, but more than MaxMechanical of them stop the build.
    // Lines already in the baseline are old problems, not this task's: leave them out of the decision.
    var known = File.Exists(BaselinePath) ? ProblemLines(File.ReadAllText(BaselinePath)) : new HashSet<string>();
    var mechanical = MechanicalFailure(string.Join("\n", results.Where(r => !r.Ok)
        .SelectMany(r => r.Output.Split('\n')).Where(l => !known.Contains(Regex.Replace(l.Trim(), @"\d+", "N")))));
    if (mechanical != null)
    {
        var count = (task["mechanical_failures"]?.GetValue<int>() ?? 0) + 1;
        task["mechanical_failures"] = count;
        Append(task, "check_log", new JsonObject
        {
            ["attempt"] = attempts - 1,
            ["failed"] = $"{failed} ({mechanical}, not counted)",
            ["problems"] = new JsonArray(newProblemLines.Take(5).Select(l => (JsonNode?)JsonValue.Create(l)).ToArray()),
        });
        if (count >= MaxMechanical) Stop(state, $"task {taskId} failed {count} times on build, format, a locked file or a filter (not counted as attempts). See {LastCheckPath}.");
        Save(state);
        Console.WriteLine($"FAIL: task {taskId}, {mechanical} only. Not counted as an attempt ({count} of {MaxMechanical} such failures).");
        Console.WriteLine($"Details in {LastCheckPath}. Fix the problem and run the check again.");
        Environment.Exit(1);
    }
    task["attempts"] = attempts;
    // Evidence for the retro: what failed on which attempt (the first few new problem lines, not the whole log).
    Append(task, "check_log", new JsonObject
    {
        ["attempt"] = attempts,
        ["failed"] = failed,
        ["problems"] = new JsonArray(newProblemLines.Take(5).Select(l => (JsonNode?)JsonValue.Create(l)).ToArray()),
    });
    if (attempts >= MaxAttempts) Stop(state, $"task {taskId} failed {attempts} times ({failed}). See {LastCheckPath}.");
    Save(state);
    Console.WriteLine($"FAIL: task {taskId}, attempt {attempts} of {MaxAttempts} ({failed}).");
    Console.WriteLine($"Details in {LastCheckPath}. Fix the problem and run the check again.");
    Environment.Exit(1);
}

// Records the project reviewer's verdict on a task that passed the check. A failed review counts as an attempt.
void Review(string taskId, bool pass, string? findings)
{
    var state = LoadJson(StatePath, "Run 'factory start <plan>' first.");
    var task = FindTask(state, taskId);
    if (Str(task, "status") != "passed") Die($"task {taskId} has not passed the check (status: {Str(task, "status")}). Review comes after a passing check.");
    if (!pass && findings == null) Die("review needs --pass, or --fail \"<findings>\".");
    Touch(task);

    if (pass)
    {
        task["review"] = new JsonObject { ["result"] = "pass", ["at"] = Now(), ["fingerprint"] = TreeFingerprint() };
        Save(state);
        Console.WriteLine($"Review passed for task {taskId}. Now run: factory commit {taskId}");
        return;
    }

    task["review_findings"] = (task["review_findings"]?.GetValue<int>() ?? 0) + 1;
    task["status"] = "failed";
    var attempts = task["attempts"]!.GetValue<int>();
    Append(task, "review_log", new JsonObject { ["attempt"] = attempts, ["findings"] = findings });
    if (attempts >= MaxAttempts) Stop(state, $"task {taskId} failed review on attempt {attempts}: {findings}");
    Save(state);
    Console.WriteLine($"REVIEW FAILED: task {taskId}, attempt {attempts} of {MaxAttempts}. Send the findings to a new implementer:");
    Console.WriteLine(findings);
    Environment.Exit(1);
}

void Commit(string taskId, string? message)
{
    var state = LoadJson(StatePath, "Run 'factory start <plan>' first.");
    var task = FindTask(state, taskId);
    if (Str(task, "status") != "passed")
        Die($"task {taskId} has not passed the check (status: {Str(task, "status")}). Refusing to commit.");
    Touch(task);
    var reviewer = Str(LoadJson(ConfigPath, "Run /onboard first."), "reviewer");
    if (reviewer != "")
    {
        var review = task["review"];
        if (review == null || Str(review, "result") != "pass")
            Die($"task {taskId} has not passed review by '{reviewer}'. Run the reviewer, then 'factory review {taskId} --pass'.");
        if (Str(review, "fingerprint") != TreeFingerprint())
            Die("files changed after the review. Run the check and the review again.");
    }
    if (TreeFingerprint() != Str(task, "fingerprint"))
    {
        task["status"] = "failed";
        Save(state);
        Die("files changed after the check passed. Run the check again.");
    }
    if (!PlanUnchanged(state)) Stop(state, "the plan changed during the build. Rerun /spec.");

    Git("add", "-A");
    // Keep files that were untracked before the build out of the commit (see Start).
    var keepOut = (state["left_out"]?.AsArray() ?? new JsonArray()).Select(n => n!.GetValue<string>()).Where(File.Exists).ToList();
    if (keepOut.Count > 0) Git(new[] { "reset", "-q", "--" }.Concat(keepOut).ToArray());
    var msg = $"task {taskId}: {message ?? Str(task, "name")}";
    // FACTORY_COMMIT lets the "no raw commit" hook allow this commit.
    var (rc, rout) = Run("git", new[] { "commit", "-m", msg }, new() { ["FACTORY_COMMIT"] = "1" });
    if (rc != 0)
    {
        if (Regex.IsMatch(rout, "leaks? found", RegexOptions.IgnoreCase))
        {
            state["secrets_caught"] = (state["secrets_caught"]?.GetValue<int>() ?? 0) + 1;
            task["status"] = "failed";
            Save(state);
            Die($"the secrets scan blocked this commit. Remove the secret, then check again:\n{rout}");
        }
        Die($"git commit failed (pre-commit hook or nothing to commit):\n{rout}");
    }

    task["status"] = "committed";
    task["ended"] = Now();
    task["commit"] = Git("rev-parse", "HEAD");
    var tasks = state["tasks"]!.AsArray();
    if (tasks.All(t => Str(t!, "status") == "committed"))
    {
        state["status"] = "tasks-done";
        // A fix round is done once its fix tasks are committed (v0.3.2: up to two rounds per build).
        var lastRound = tasks.Where(t => t!["fix"]?.GetValue<bool>() == true).Select(t => t!["round"]?.GetValue<int>() ?? 1).DefaultIfEmpty(0).Max();
        if (lastRound > 0) state["fix_rounds_done"] = lastRound;
    }
    Save(state);
    Console.WriteLine($"Committed task {taskId}: {msg}");
    var left = tasks.Where(t => Str(t!, "status") != "committed").Select(t => Str(t!, "id")).ToList();
    Console.WriteLine(left.Count > 0 ? $"Tasks left: {string.Join(", ", left)}"
        : FixRoundsDone(state) > 0 ? "All tasks and fixes done. Next: review the fixes, then factory final-check."
        : "All tasks done. Next: Code Evaluation.");
}

void StopCommand(string reason)
{
    var state = LoadJson(StatePath, "No build in progress.");
    Stop(state, reason);
}

// A real problem the review of the whole feature found becomes a fix task in this same build (v0.3.0), instead of a
// stop, a new /spec and a second build with its own full check. Up to two rounds (v0.3.2): the second takes at most two
// small findings (often a test that no longer guards moved code); findings of a third review stop the build.
void Fix(string finding)
{
    var state = LoadJson(StatePath, "No build in progress.");
    if (string.IsNullOrWhiteSpace(finding)) Die("fix needs the finding: factory fix \"<finding>\" or factory fix --file <path>.");
    var tasks = state["tasks"]!.AsArray();
    var fixes = tasks.Where(t => t!["fix"]?.GetValue<bool>() == true).ToList();
    var status = Str(state, "status");
    var done = FixRoundsDone(state);
    var round = done + 1;
    bool InRound(JsonNode t) => (t["round"]?.GetValue<int>() ?? 1) == round;
    var inRound = fixes.Count(t => InRound(t!));
    // More findings may join the round until its first fix task starts.
    var roundOpen = status == "tasks-done"
        || status == "building" && inRound > 0
           && fixes.Where(t => InRound(t!)).All(t => t!["red"] == null && t!["attempts"]!.GetValue<int>() == 0)
           && tasks.Where(t => !(t!["fix"]?.GetValue<bool>() == true && InRound(t!))).All(t => Str(t!, "status") == "committed");
    if (done >= MaxFixRounds)
        Die($"this build already had {done} fix rounds. A review that still finds problems stops the build: factory stop \"<reason>\".", 2);
    if (!roundOpen) Die($"feature is {status}; fix runs after every task is committed and the review of the whole feature found problems.");
    if (fixes.Count >= MaxFixTasks)
        Die($"{fixes.Count} fix tasks already: this many findings mean the plan was wrong. Stop the build: factory stop \"<reason>\".", 2);
    if (round > 1 && inRound >= MaxSecondRoundFixes)
        Die($"the second fix round takes at most {MaxSecondRoundFixes} small findings. More means the first fixes went wrong: factory stop \"<reason>\".", 2);
    var id = $"F{fixes.Count + 1}";
    var name = finding.Replace("\r", "").Split('\n')[0].Trim();
    if (name.Length > 80) name = name[..77] + "...";
    tasks.Add(new JsonObject
    {
        ["id"] = id,
        ["name"] = name,
        ["status"] = "pending",
        ["attempts"] = 0,
        ["started"] = null,
        ["ended"] = null,
        ["fix"] = true,
        ["round"] = round,
        ["finding"] = finding.Trim(),
    });
    state["status"] = "building";
    state["final_check"] = null;
    Save(state);
    Console.WriteLine($"Fix task {id} added (fix round {round} of {MaxFixRounds}): {name}");
    Console.WriteLine($"Build it like any task: factory route {id}, a new implementer (red, check), then factory commit {id}. After the fixes, review again, then factory final-check.");
}

// Fix rounds whose fix tasks are all committed. Builds started before v0.3.2 recorded one round as fix_round_done.
int FixRoundsDone(JsonNode state) =>
    state["fix_rounds_done"]?.GetValue<int>() ?? (state["fix_round_done"]?.GetValue<bool>() == true ? 1 : 0);

// Where the finished design is and how old it is, and the places to look for existing solutions (v0.3.0).
// /spec runs this before planning, so the design agent reads the right file and the plan can name its date.
void DesignCommand()
{
    var config = LoadJson(ConfigPath, "Run /onboard first.");
    var path = Str(config, "design");
    if (path == "") Console.WriteLine("design: not set. Add \"design\": \"<path to the finished design>\" to .factory/config.json when the project has one.");
    else if (!File.Exists(path)) Console.WriteLine($"design: {path} NOT FOUND. Fix the path in .factory/config.json before planning screens.");
    else Console.WriteLine($"design: {path} (changed {File.GetLastWriteTime(path):yyyy-MM-dd HH:mm})");
    var refs = (config["references"] as JsonArray)?.Select(r => r?.GetValue<string>() ?? "").Where(r => r != "").ToList() ?? new List<string>();
    Console.WriteLine(refs.Count == 0 ? "references: none listed (\"references\" in .factory/config.json)" : "references:\n  " + string.Join("\n  ", refs));
    var libs = LibraryNames();
    if (libs.Count > 0) Console.WriteLine("libraries: " + string.Join(", ", libs.Select(l => $"{l.Name} {l.Version}".Trim())));
    if (File.Exists("docs/libraries.md")) Console.WriteLine("library notes: docs/libraries.md (read it before searching the web)");
}

// The design file as the build starts: its date and hash, and whether it is newer than the dates the plan's Design
// lines name (the plan was then written from an older design).
JsonNode? DesignInfo(JsonNode config, string planText)
{
    var path = Str(config, "design");
    if (path == "" || !File.Exists(path)) return null;
    var modified = File.GetLastWriteTime(path);
    var dates = Regex.Matches(planText, @"^\s*-?\s*(?:\*\*Design:\*\*|Design:).*$", RegexOptions.Multiline | RegexOptions.IgnoreCase)
        .SelectMany(m => Regex.Matches(m.Value, @"\b(\d{4}-\d{2}-\d{2})\b").Select(d => d.Groups[1].Value))
        .Select(d => DateTime.TryParse(d, out var x) ? x : (DateTime?)null).Where(d => d != null).Select(d => d!.Value).ToList();
    return new JsonObject
    {
        ["path"] = path,
        ["modified"] = modified.ToString("yyyy-MM-dd"),
        ["hash"] = FileHash(path),
        ["plan_date"] = dates.Count > 0 ? dates.Max().ToString("yyyy-MM-dd") : null,
        ["stale"] = dates.Count > 0 && modified.Date > dates.Max().Date,
    };
}

// The packages the repo's own (non-test) projects use, with versions: the libraries the reuse agent looks up.
List<(string Name, string Version)> LibraryNames()
{
    var list = new List<(string, string)>();
    foreach (var f in Git("ls-files", "*.csproj", "Directory.Packages.props", "package.json").Split('\n', StringSplitOptions.RemoveEmptyEntries))
    {
        var file = f.Trim();
        if (Regex.IsMatch(file, "test", RegexOptions.IgnoreCase) || !File.Exists(file)) continue;
        var text = File.ReadAllText(file);
        foreach (Match m in Regex.Matches(text, @"<Package(?:Reference|Version)\s+(?:Include|Update)=""([^""]+)""(?:\s+Version=""([^""]*)"")?"))
            list.Add((m.Groups[1].Value, m.Groups[2].Value));
    }
    return list.GroupBy(l => l.Item1, StringComparer.OrdinalIgnoreCase).Select(g => g.OrderByDescending(x => x.Item2.Length).First())
        .Where(l => !Regex.IsMatch(l.Item1, @"^(Microsoft\.(NET\.Test|CodeAnalysis|SourceLink)|coverlet|xunit|NUnit|MSTest|Moq|NSubstitute|FluentAssertions|StyleCop)", RegexOptions.IgnoreCase))
        .OrderBy(l => l.Item1).ToList();
}

// Warning signs the retro asks about (v0.3.0). Reinvention: a task that needed retries (or a review fix) while
// working with a library, so maybe the library already did it. Design-gap: the design changed after the plan or
// during the build, or the review found problems with what the screen shows.
List<(string Kind, string Text)> WarningSigns(JsonNode state, JsonNode config)
{
    var signs = new List<(string, string)>();
    var tasks = state["tasks"]!.AsArray().Select(t => t!).ToList();
    var libs = LibraryNames().Select(l => l.Name).ToList();
    // "SIPSorceryMedia.Abstractions" is also found as "SIPSorceryMedia" and "SIPSorcery"-style first words.
    var names = libs.SelectMany(l => new[] { l, l.Split('.')[0] }).Where(n => n.Length >= 4)
        .Where(n => !Regex.IsMatch(n, @"^(Microsoft|System|Newtonsoft|Serilog)$", RegexOptions.IgnoreCase))
        .Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(n => n.Length).ToList();
    foreach (var t in tasks)
    {
        var fix = t["fix"]?.GetValue<bool>() == true;
        var tries = t["attempts"]!.GetValue<int>();
        if (tries < 2 && !fix) continue;
        var text = new StringBuilder(fix ? Str(t, "finding") : TaskText(state, Str(t, "id")));
        foreach (var r in t["review_log"]?.AsArray() ?? new JsonArray()) text.AppendLine(Str(r!, "findings"));
        foreach (var c in t["check_log"]?.AsArray() ?? new JsonArray())
            foreach (var p in c!["problems"]?.AsArray() ?? new JsonArray()) text.AppendLine(p!.GetValue<string>());
        var files = Regex.Matches(Regex.Match(TaskText(state, Str(t, "id")), @"\*\*Files:\*\*(.*)").Groups[1].Value, @"`([^`]+)`")
            .Select(m => m.Groups[1].Value).Where(File.Exists).ToList();
        foreach (var f in files) text.AppendLine(File.ReadAllText(f));
        var hit = names.FirstOrDefault(n => Regex.IsMatch(text.ToString(), $@"\b{Regex.Escape(n)}\b", RegexOptions.IgnoreCase));
        if (hit == null) continue;
        var reuse = TaskLine(TaskText(state, Str(t, "id")), "Reuse");
        signs.Add(("reinvention", $"Task {Str(t, "id")} {(fix ? "was a review fix" : $"took {tries} tries")} in code that uses {hit}" +
            $"{(reuse != null && !fix ? $" (its Reuse line: \"{reuse}\")" : "")}. Did we write something {hit} already does? Check its docs; if yes, add the right call to docs/libraries.md."));
    }
    var design = state["design"];
    var path = Str(config, "design");
    if (design != null && design["stale"]?.GetValue<bool>() == true)
        signs.Add(("design-gap", $"The plan's Design lines name {Str(design, "plan_date")}, but the design file {Str(design, "path")} changed on {Str(design, "modified")}. Was this built from an old design?"));
    if (design != null && path != "" && File.Exists(path) && FileHash(path) != Str(design, "hash"))
        signs.Add(("design-gap", $"The design file {path} changed during the build (now {File.GetLastWriteTime(path):yyyy-MM-dd}). Do the screens still match it?"));
    if (path != "")
    {
        var findings = tasks.SelectMany(t => (t["review_log"]?.AsArray() ?? new JsonArray()).Select(r => Str(r!, "findings")))
            .Concat(tasks.Where(t => t["fix"]?.GetValue<bool>() == true).Select(t => Str(t, "finding")))
            .Count(f => Regex.IsMatch(f, @"\b(design|icons?|colou?rs?|layout|fonts?|spacing|label|wording|words|text on|button text|screen|mock-?up|pixel|align\w*)\b", RegexOptions.IgnoreCase));
        if (findings > 0)
            signs.Add(("design-gap", $"{findings} review finding(s) were about what the screen shows. Did the plan's Design lines name the right design, and did the implementer read it?"));
    }
    return signs;
}

void Finish()
{
    var state = LoadJson(StatePath, "No build to finish.");
    var status = Str(state, "status");
    if (status != "tasks-done" && status != "stopped") Die($"feature is {status}; finish runs after all tasks are committed, or after a STOP.");
    var tasks = state["tasks"]!.AsArray().Select(t => t!).ToList();
    var plan = Str(state, "plan");
    var planText = File.Exists(plan) ? File.ReadAllText(plan) : "";
    var config = LoadJson(ConfigPath, "Run /onboard first.");

    // Dependencies added on this branch that the plan does not name.
    var depDiff = Git("diff", $"{BaseOf(config, state)}...HEAD", "--", "*.csproj", "package.json", "Directory.Packages.props");
    var added = Regex.Matches(depDiff, @"^\+.*(?:PackageReference|PackageVersion)\s+(?:Include|Update)=""([^""]+)""", RegexOptions.Multiline).Select(m => m.Groups[1].Value)
        .Concat(Regex.Matches(depDiff, @"^\+\s*""([@\w./-]+)""\s*:\s*""[\^~]?\d", RegexOptions.Multiline).Select(m => m.Groups[1].Value))
        .Distinct().ToList();
    // Packages the repo already used on the base branch (for example xUnit in another test project) are not new.
    var baseRef = BaseOf(config, state);
    var unapproved = added
        .Where(dep => !planText.Contains(dep, StringComparison.OrdinalIgnoreCase))
        .Where(dep => Run("git", new[] { "grep", "-q", "-F", dep, baseRef, "--", "*.csproj", "package.json", "Directory.Packages.props" }).Item1 != 0)
        .ToList();

    // Docs check: code changed on the branch, but no Markdown outside the plan folder did.
    var specsFolder = Folder(config, "specs", "specs");
    var changed = Git("diff", "--name-only", $"{baseRef}...HEAD").Split('\n', StringSplitOptions.RemoveEmptyEntries)
        .Where(f => !f.StartsWith(".factory/") && !f.StartsWith(specsFolder + "/")).ToList();
    var docsWarning = changed.Any(f => !f.EndsWith(".md")) && !changed.Any(f => f.EndsWith(".md"))
        ? "Code changed but no docs did: is CLAUDE.md (and any README or roadmap) still right?" : null;

    // Structure check: a new project, solution, top-level folder or package means the next session's map of the repo
    // (CLAUDE.md or .claude/rules) must change too, or every later agent starts from an out-of-date picture.
    if (status == "tasks-done" && config["claude_md_check"]?.GetValue<bool>() != false)
    {
        var structure = StructureChanges(baseRef, specsFolder, added);
        var mapUpdated = changed.Any(f => f == "CLAUDE.md" || f.EndsWith("/CLAUDE.md") || f.StartsWith(".claude/rules/"));
        if (structure.Count > 0 && !mapUpdated)
            Die("The project structure changed but CLAUDE.md did not:\n  " + string.Join("\n  ", structure) +
                "\nAdd these to the project structure part of CLAUDE.md (or a file in .claude/rules/), commit it with " +
                "`git commit -m \"docs: CLAUDE.md structure\"`, then run finish again.");
    }

    // The full check (after the structure check, so a refusal comes before the slow part). /build normally ran it
    // already with final-check, alongside the review; it is reused when nothing but docs changed since then.
    // A stopped build skips it (v0.1.33): nothing goes to a merge request. new_problems and complexity stay empty.
    var stoppedBuild = status == "stopped";
    int? newProblems = null, complexity = null;
    if (stoppedBuild) Console.WriteLine("Stopped build: the full check is skipped (no merge request follows). Recording the stop.");
    else
    {
        if (!FinalCheckFresh(state)) FinalCheck(state, config);
        newProblems = 0;
        complexity = state["final_check"]?["complexity"]?.GetValue<int>();
    }

    var planCommits = Git("log", "--format=%cI", "--", plan).Split('\n', StringSplitOptions.RemoveEmptyEntries);
    var specStart = planCommits.Length > 0 ? DateTimeOffset.Parse(planCommits[^1]) : DateTimeOffset.Parse(Str(state, "started"));
    var (tokensTotal, tokensOutput) = Tokens(DateTimeOffset.Parse(Str(state, "started")));
    var committed = tasks.Where(t => Str(t, "status") == "committed").ToList();
    // Tasks a stopped build never reached have 0 attempts: leave them out, or they pull every rate down.
    var tried = tasks.Where(t => t["attempts"]!.GetValue<int>() > 0).ToList();
    // v0.3.0: what the plan reused and followed, the review fix round, and the warning signs the retro asks about.
    var signs = WarningSigns(state, config);
    var planTasks = tasks.Where(t => t["fix"]?.GetValue<bool>() != true).Select(t => TaskText(state, Str(t, "id"))).ToList();
    var reuseNamed = planTasks.Count(t => TaskLine(t, "Reuse") is { Length: > 0 } r && !Regex.IsMatch(r, @"^(build new|none|n/?a)\b", RegexOptions.IgnoreCase));
    var designTasks = planTasks.Count(t => TaskLine(t, "Design") is { Length: > 0 } d && !Regex.IsMatch(d, @"^n/?a\b", RegexOptions.IgnoreCase));
    var taskMinutes = committed.Where(t => t["started"] != null && t["ended"] != null)
        .Select(t => (DateTimeOffset.Parse(Str(t, "ended")) - DateTimeOffset.Parse(Str(t, "started"))).TotalMinutes).ToList();

    var metrics = new JsonObject
    {
        ["feature"] = Str(state, "feature"),
        ["date"] = DateTimeOffset.Now.ToString("yyyy-MM-dd"),
        ["tasks"] = tasks.Count,
        ["tasks_reached"] = tried.Count,
        ["tasks_committed"] = committed.Count,
        ["first_pass_rate"] = Ratio(committed.Count(t => t["attempts"]!.GetValue<int>() == 1), tried.Count),
        ["attempts_per_task"] = Ratio(tried.Sum(t => t["attempts"]!.GetValue<int>()), tried.Count),
        ["needs_you"] = status == "stopped" ? 1 : 0,
        ["spec_bounces"] = Math.Max(0, planCommits.Length - 1),
        ["spec_to_pr_hours"] = Math.Round((DateTimeOffset.Now - specStart).TotalHours, 1),
        ["build_hours"] = Math.Round((DateTimeOffset.Now - DateTimeOffset.Parse(Str(state, "started"))).TotalHours, 1),
        ["minutes_per_task"] = taskMinutes.Count > 0 ? JsonValue.Create(Math.Round(taskMinutes.Average(), 0)) : null,
        // Where the time went (from v0.1.22): minutes inside checks per task, and the longest gap between referee calls.
        ["check_minutes_per_task"] = tried.Any(t => t["check_seconds"] != null)
            ? JsonValue.Create(Math.Round(tried.Average(t => Num(t["check_seconds"])) / 60, 0)) : null,
        ["longest_gap_minutes"] = tasks.Any(t => t["max_gap_minutes"] != null)
            ? JsonValue.Create(Math.Round(tasks.Max(t => Num(t["max_gap_minutes"])), 0)) : null,
        ["same_goal_tries"] = state["same_goal_tries"]?.GetValue<int>() ?? 1,
        ["new_problems"] = newProblems,
        ["complexity_warnings"] = complexity,
        ["done_when_coverage"] = Ratio(committed.Count(t => t["has_test"]?.GetValue<bool>() == true), committed.Count),
        ["test_first_rate"] = Ratio(committed.Count(t => t["red"]?["test"] != null), committed.Count),
        ["review_findings"] = tasks.Sum(t => t["review_findings"]?.GetValue<int>() ?? 0),
        ["mechanical_failures"] = tasks.Sum(t => t["mechanical_failures"]?.GetValue<int>() ?? 0),
        // Tests that failed, then passed when re-run alone (v0.1.27).
        ["flaky_passes"] = (state["flaky"] as JsonArray)?.Count ?? 0,
        // Minutes per task in each part of the check, done-when tests over the time budget (v0.1.29), and attempts
        // that stopped at a failing done-when test.
        ["check_minutes_by_step"] = StepMinutes(tried),
        ["over_budget"] = tasks.Sum(t => t["over_budget"]?.GetValue<int>() ?? 0),
        ["fail_fast"] = tasks.Sum(t => t["fail_fast"]?.GetValue<int>() ?? 0),
        // v0.2.0: attempts that re-ran the earlier tasks' tests, tasks whose tests changed after red, repair tries
        // after the full check, and minutes in the full check.
        ["feature_test_runs"] = tasks.Sum(t => t["feature_test_runs"]?.GetValue<int>() ?? 0),
        ["tests_changed_after_red"] = tasks.Count(t => t["tests_changed_after_red"]?.GetValue<bool>() == true),
        ["final_repairs"] = state["final_repairs"]?.GetValue<int>() ?? 0,
        ["final_check_minutes"] = state["final_check_minutes"] is JsonNode fcm ? JsonValue.Create(Num(fcm)) : null,
        ["final_check_mode"] = state["final_check"]?["mode"]?.GetValue<string>() ?? (FinalCheckInCi(config) ? "ci" : "local"),
        ["slow_tags_added"] = SlowTagsAdded(baseRef),
        ["attempts_sonnet"] = tried.Sum(t => AttemptsOn(t, "sonnet")),
        ["attempts_opus"] = tried.Sum(t => AttemptsOn(t, "opus")),
        ["first_pass_rate_sonnet"] = FirstPassOn(tried, "sonnet"),
        ["first_pass_rate_opus"] = FirstPassOn(tried, "opus"),
        // Tasks that passed on a Fable try, whether Fable started them (hardest) or rescued them.
        ["attempts_fable"] = tried.Sum(t => AttemptsOn(t, "fable")),
        ["passed_on_fable"] = committed.Count(t => ((t["routes"] as JsonObject)?[t["attempts"]!.GetValue<int>().ToString()]?.GetValue<string>() ?? "").Contains("fable", StringComparison.OrdinalIgnoreCase)),
        ["first_pass_rate_fable"] = FirstPassOn(tried, "fable"),
        // Per model and effort (v0.1.28): tries on each setting, and the first-pass rate of tasks that started on it.
        ["attempts_by_setting"] = BySetting(tried, t => (t["routes"] as JsonObject)?.Where(r => int.Parse(r.Key) <= t["attempts"]!.GetValue<int>()).Select(r => r.Value?.GetValue<string>() ?? "") ?? Enumerable.Empty<string>(), null),
        ["first_pass_rate_by_setting"] = BySetting(tried, t => new[] { (t["routes"] as JsonObject)?["1"]?.GetValue<string>() ?? "" }, t => Str(t, "status") == "committed" && t["attempts"]!.GetValue<int>() == 1),
        ["review_fix_tasks"] = tasks.Count(t => t["fix"]?.GetValue<bool>() == true),
        ["reuse_named"] = reuseNamed,
        ["design_tasks"] = designTasks,
        ["reinvention_flags"] = signs.Count(x => x.Kind == "reinvention"),
        ["design_gap_flags"] = signs.Count(x => x.Kind == "design-gap"),
        ["secrets_caught"] = state["secrets_caught"]?.GetValue<int>() ?? 0,
        ["unapproved_deps"] = unapproved.Count,
        ["tokens_total"] = tokensTotal,
        ["tokens_output"] = tokensOutput,
    };
    File.AppendAllText(MetricsPath, metrics.ToJsonString() + "\n");
    Directory.CreateDirectory(LoopDir);
    File.AppendAllText(LoopMetricsPath, metrics.ToJsonString() + "\n");
    // A stopped build leaves its half-done attempt uncommitted, and the next "factory start" refuses a dirty tree.
    // Save it as a named stash, and say where it is in the retro, so the folder is clean and nothing is lost.
    if (status == "stopped")
    {
        var stash = StashLeftovers(state);
        if (stash != null)
        {
            var notes = state["notes"] as JsonArray ?? new JsonArray();
            notes.Add(JsonValue.Create($"The unfinished work of this build is saved in the git stash \"{stash}\". " +
                "To build on it: `git stash list`, then `git stash apply stash@{N}` with the number shown for it."));
            state["notes"] = notes;
            Console.WriteLine($"Saved the unfinished work in the git stash \"{stash}\". The working folder is clean again.");
        }
    }
    var retroPath = WriteRetro(state, metrics, status == "stopped", unapproved, docsWarning, signs);

    // PR body: goal, scenarios with ticks, the numbers.
    var goal = Regex.Match(planText, @"^## Goal\s*\n(.*?)(?=^## )", RegexOptions.Multiline | RegexOptions.Singleline).Groups[1].Value.Trim();
    var body = new StringBuilder();
    body.AppendLine($"## {Str(state, "feature")}").AppendLine().AppendLine(goal).AppendLine();
    body.AppendLine($"Plan: `{plan}`").AppendLine().AppendLine("### Scenarios");
    foreach (var t in tasks)
        body.AppendLine($"- [{(Str(t, "status") == "committed" ? "x" : " ")}] Task {Str(t, "id")}: {Str(t, "name")} (attempts: {t["attempts"]})");
    body.AppendLine().AppendLine("### Numbers").AppendLine().AppendLine("| Metric | Value |").AppendLine("|---|---|");
    foreach (var (k, v) in metrics) if (k != "feature" && k != "date") body.AppendLine($"| {k} | {v?.ToJsonString() ?? "n/a"} |");
    if (unapproved.Count > 0) body.AppendLine().AppendLine($"**Dependencies not in the plan:** {string.Join(", ", unapproved)}");
    if (docsWarning != null) body.AppendLine().AppendLine($"**Docs:** {docsWarning}");
    if (Num(metrics["slow_tags_added"]) > 0)
        body.AppendLine().AppendLine($"**Tests tagged Slow added:** {metrics["slow_tags_added"]}.");
    var editedTests = tasks.Where(t => t["tests_changed_after_red"]?.GetValue<bool>() == true).Select(t => Str(t, "id")).ToList();
    if (editedTests.Count > 0)
        body.AppendLine().AppendLine($"**Tests changed after red:** task {string.Join(", ", editedTests)}. Check that each change fixed the test, not weakened it.");
    if (state["final_check"]?["mode"]?.GetValue<string>() == "ci")
        body.AppendLine().AppendLine("**Full test suite:** runs in this merge request's CI pipeline, not on the build PC. Merge only when the pipeline is green.");
    if (Num(metrics["final_repairs"]) > 0)
        body.AppendLine().AppendLine("**Repair:** the final check found new problems once; a repair commit fixed them.");
    var fixTasks = tasks.Where(t => t["fix"]?.GetValue<bool>() == true).ToList();
    if (fixTasks.Count > 0)
    {
        body.AppendLine().AppendLine($"**Review fixes in this build:** {fixTasks.Count}");
        foreach (var t in fixTasks) body.AppendLine($"- {Str(t, "id")}: {Str(t, "name")} ({Str(t, "status")})");
    }
    body.AppendLine().AppendLine("### Code Evaluation").AppendLine().AppendLine("<filled in by /build>");
    File.WriteAllText(PrBodyPath, body.ToString());

    state["ended"] = Now();
    state["status"] = status == "stopped" ? "stopped-recorded" : "finished";
    Save(state);
    // Commit the metrics line, or the next "factory start" finds an uncommitted change after every build.
    if (Run("git", new[] { "check-ignore", "-q", MetricsPath }).Item1 != 0)
    {
        Git("add", "--", MetricsPath);
        var (mrc, mout) = Run("git", new[] { "commit", "-q", "-m", $"metrics: {Str(state, "feature")}", "--", MetricsPath }, new() { ["FACTORY_COMMIT"] = "1" });
        if (mrc != 0) Console.WriteLine($"Could not commit {MetricsPath}: {mout.Trim()}");
    }
    Console.WriteLine(metrics.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"Metrics appended to {MetricsPath} and committed. PR body written to {PrBodyPath}.");
    Console.WriteLine($"Retro written to {retroPath}. Run /retro when you review the merge request; the next build waits for its decision.");
}

// The full check once all tasks are committed (v0.2.0). /build runs it at the same time as the review of the whole
// feature. New problems get ONE repair try: a fresh implementer fixes what .factory/last-check.txt shows, final-check
// runs again and commits the repair when it passes. A second failure stops the build.
void FinalCheckCommand()
{
    var state = LoadJson(StatePath, "No build in progress.");
    if (Str(state, "status") != "tasks-done") Die($"feature is {Str(state, "status")}; final-check runs after all tasks are committed.");
    FinalCheck(state, LoadJson(ConfigPath, "Run /onboard first."));
}

// The command final-check runs: "check", or "final_check_local" when "final_check" is "ci" (v0.4.1).
bool FinalCheckInCi(JsonNode config) => Str(config, "final_check") == "ci";

string FinalCheckCommandOf(JsonNode config)
{
    var mode = Str(config, "final_check");
    if (mode != "" && mode != "ci" && mode != "local") Die($"final_check in {ConfigPath} must be \"ci\" or \"local\", not \"{mode}\".");
    if (!FinalCheckInCi(config)) return Str(config, "check");
    var local = Str(config, "final_check_local");
    if (local == "") Die($"\"final_check\": \"ci\" needs \"final_check_local\" in {ConfigPath}: the command for what CI can't run (for example Windows-only tests, build and format).");
    return local;
}

void FinalCheck(JsonNode state, JsonNode config)
{
    var checkCommand = FinalCheckCommandOf(config);
    var label = FinalCheckInCi(config) ? "local part of the check (CI runs the full suite)" : "full check";
    var repairing = ChangedFiles(state).Count > 0;
    if (repairing) FormatChangedFiles(config, state);
    var clock = Stopwatch.StartNew();
    var (code, output) = Shell(checkCommand);
    var baseline = File.Exists(BaselinePath) ? ProblemLines(File.ReadAllText(BaselinePath)) : new HashSet<string>();
    var newProblems = code == 0 ? 0 : ProblemLines(output).Except(baseline).Count();
    // A failure in a test file this branch never touched gets one re-run alone first; if it passes, the whole check
    // runs once more, because its later steps did not run.
    if (newProblems > 0 && config["flaky_rerun"]?.GetValue<bool>() != false)
    {
        var branchFiles = Git("diff", "--name-only", $"{BaseOf(config, state)}...HEAD").Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(f => f.Trim()).Concat(ChangedFiles(state)).ToHashSet();
        var flaky = FlakyRerun(output, branchFiles);
        if (flaky != null)
        {
            RecordFlaky(state, null, flaky);
            Console.WriteLine($"FLAKY: {string.Join(", ", flaky)} failed in the {label}, then passed alone. Running it once more.");
            (code, output) = Shell(checkCommand);
            newProblems = code == 0 ? 0 : ProblemLines(output).Except(baseline).Count();
        }
    }
    state["final_check_minutes"] = Math.Round(Num(state["final_check_minutes"]) + clock.Elapsed.TotalMinutes, 1);
    if (newProblems > 0)
    {
        var lines = ProblemLines(output).Except(baseline).OrderBy(x => x);
        File.WriteAllText(LastCheckPath, $"===== {label} =====\n" + output + "\n--- NEW problems (not in baseline) ---\n" + string.Join("\n", lines));
        var repairs = state["final_repairs"]?.GetValue<int>() ?? 0;
        if (repairs < MaxFinalRepairs)
        {
            state["final_repairs"] = repairs + 1;
            state["final_check"] = null;
            Save(state);
            Console.WriteLine($"FAIL: the {label} found {newProblems} new problem(s). One repair try: give {LastCheckPath} to a new implementer, then run factory final-check again.");
            Environment.Exit(1);
        }
        Stop(state, $"the {label} found {newProblems} new problem(s) after the repair try. See {LastCheckPath}.");
    }
    if (repairing)
    {
        Git("add", "-A");
        var keepOut = (state["left_out"]?.AsArray() ?? new JsonArray()).Select(n => n!.GetValue<string>()).Where(File.Exists).ToList();
        if (keepOut.Count > 0) Git(new[] { "reset", "-q", "--" }.Concat(keepOut).ToArray());
        var (rc, rout) = Run("git", new[] { "commit", "-m", "repair: fix what the full check found" }, new() { ["FACTORY_COMMIT"] = "1" });
        if (rc != 0) Die($"git commit of the repair failed (pre-commit hook or secrets scan):\n{rout}");
    }
    state["final_check"] = new JsonObject
    {
        ["at"] = Now(),
        ["head"] = Git("rev-parse", "HEAD"),
        ["mode"] = FinalCheckInCi(config) ? "ci" : "local",
        ["complexity"] = Regex.Matches(output, @"CA1502|CA1505|S3776|S1541|cyclomatic|cognitive complexity", RegexOptions.IgnoreCase).Count,
    };
    Save(state);
    Console.WriteLine($"PASS: the {label} found no new problems{(repairing ? "; the repair is committed" : "")}. Next: factory finish." +
        (FinalCheckInCi(config) ? " Merge only when the merge request's pipeline is green." : ""));
}

// A passing final-check still counts when the folder is clean and only docs (.md) were committed since.
bool FinalCheckFresh(JsonNode state)
{
    var head = state["final_check"]?["head"]?.GetValue<string>();
    if (head == null || ChangedFiles(state).Count > 0) return false;
    return Git("diff", "--name-only", $"{head}..HEAD").Split('\n', StringSplitOptions.RemoveEmptyEntries)
        .All(f => f.Trim().EndsWith(".md", StringComparison.OrdinalIgnoreCase));
}

// Opens a GitHub pull request or GitLab merge request from the feature branch into the base branch.
// The CLI gets its arguments as a list, so the multi-line body needs no shell quoting.
void OpenPr(bool dryRun)
{
    var state = LoadJson(StatePath, "No build to open.");
    if (Str(state, "status") != "finished") Die($"feature is {Str(state, "status")}; open-pr runs after 'factory finish' on a completed build.");
    if (!File.Exists(PrBodyPath)) Die($"{PrBodyPath} not found. Run 'factory finish' first.");
    var body = File.ReadAllText(PrBodyPath);
    if (body.Contains("<filled in by /build>")) Die($"fill in the Code Evaluation section of {PrBodyPath} first.");

    var config = LoadJson(ConfigPath, "Run /onboard first.");
    var host = HostOf(config);
    var baseBranch = BaseOf(config, state);
    var branch = Str(state, "branch");
    var planPath = Str(state, "plan");
    var planTitle = File.Exists(planPath) ? Regex.Match(File.ReadAllText(planPath), @"^#\s*Plan:\s*(.+?)\s*$", RegexOptions.Multiline).Groups[1].Value : "";
    var title = planTitle != "" ? planTitle : Str(state, "feature");

    var (cli, cliArgs) = host == "gitlab"
        ? ("glab", new[] { "mr", "create", "--source-branch", branch, "--target-branch", baseBranch, "--title", title, "--description", body, "--yes" })
        : ("gh", new[] { "pr", "create", "--head", branch, "--base", baseBranch, "--title", title, "--body-file", PrBodyPath });
    Console.WriteLine($"{host}: {cli} {string.Join(' ', cliArgs.Select(a => a == body ? "<pr-body.md>" : a.Contains(' ') ? $"\"{a}\"" : a))}");
    if (dryRun) return;

    try
    {
        var (code, output) = Run(cli, cliArgs);
        Console.WriteLine(output.Trim());
        if (code != 0) Die($"{cli} failed. Is it signed in (`{cli} auth login`) and is the branch pushed?");
    }
    catch (System.ComponentModel.Win32Exception)
    {
        Die($"{cli} is not installed. Install it, sign in with `{cli} auth login`, then run open-pr again.");
    }
}

void Report(int days, bool html)
{
    // The shared copy also holds stopped builds whose branch was never merged.
    var metricsFile = File.Exists(LoopMetricsPath) ? LoopMetricsPath : MetricsPath;
    if (!File.Exists(metricsFile)) Die("no metrics yet. They appear after the first 'factory finish'.");
    var since = DateTimeOffset.Now.AddDays(-days).ToString("yyyy-MM-dd");
    var rows = File.ReadAllLines(metricsFile).Where(l => l.Trim() != "").Select(l => JsonNode.Parse(l)!)
        .Where(r => string.CompareOrdinal(Str(r, "date"), since) >= 0).ToList();
    if (rows.Count == 0) Die($"no features finished in the last {days} days.");
    double Avg(string k) => rows.Where(r => r[k] != null).Select(r => Num(r[k]!)).DefaultIfEmpty(0).Average();
    double Sum(string k) => rows.Where(r => r[k] != null).Select(r => Num(r[k]!)).Sum();
    var medianHours = rows.Select(r => Num(r["spec_to_pr_hours"]!)).OrderBy(x => x).ElementAt(rows.Count / 2);
    var config = LoadJson(ConfigPath, "Run /onboard first.");
    var escaped = EscapedBugs(config, since);
    var reverts = Git("log", $"--since={since}", "--grep=^Revert", "--oneline").Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
    // Builds recorded before v0.1.12 have no try number: work it out from the plans still in the specs folder.
    var specsFolder = Folder(config, "specs", "specs");
    foreach (var r in rows.Where(r => r["same_goal_tries"] == null))
    {
        var planFile = Path.Combine(specsFolder, Str(r, "feature") + ".md");
        if (File.Exists(planFile)) r["same_goal_tries"] = SameGoalPlans(planFile, File.ReadAllText(planFile), specsFolder, true).Count + 1;
    }
    var repeats = rows.Count(r => (r["same_goal_tries"]?.GetValue<int>() ?? 1) > 1);

    var lines = new List<(string Name, string Value)>
    {
        ("first-pass rate", $"{Avg("first_pass_rate"):P0}"),
        ("attempts per task", $"{Avg("attempts_per_task"):0.0}"),
        ("needs-you", $"{Sum("needs_you")} of {rows.Count}"),
        ("repeat tries", $"{repeats} of {rows.Count} (plans with the same goal as an earlier plan)"),
        ("spec bounces", $"{Sum("spec_bounces")}"),
        ("spec-to-PR (median)", $"{medianHours:0.0}h"),
        ("build hours (avg)", rows.Any(r => r["build_hours"] != null) ? $"{Avg("build_hours"):0.0}h" : "n/a (recorded from v0.1.12)"),
        ("minutes per task", rows.Any(r => r["minutes_per_task"] != null) ? $"{Avg("minutes_per_task"):0}" : "n/a (recorded from v0.1.12)"),
        ("  of which in checks", rows.Any(r => r["check_minutes_per_task"] != null) ? $"{Avg("check_minutes_per_task"):0}" : "n/a (recorded from v0.1.22)"),
        ("longest gap (avg per build)", rows.Any(r => r["longest_gap_minutes"] != null) ? $"{Avg("longest_gap_minutes"):0} min" : "n/a (recorded from v0.1.22)"),
        ("new problems", $"{Sum("new_problems")}"),
        ("complexity warnings", $"{Sum("complexity_warnings")}"),
        ("done-when coverage", $"{Avg("done_when_coverage"):P0}"),
        ("test-first rate", $"{Avg("test_first_rate"):P0}"),
        ("review findings", $"{Sum("review_findings")}"),
        ("escaped bugs", escaped?.ToString() ?? $"n/a (needs {(HostOf(config) == "gitlab" ? "glab" : "gh")}, signed in)"),
        ("reverts", $"{reverts}"),
        ("secrets caught", $"{Sum("secrets_caught")}"),
        ("unapproved deps", $"{Sum("unapproved_deps")}"),
        ("tokens per feature", $"{Avg("tokens_total"):N0} (output {Avg("tokens_output"):N0})"),
    };
    if (rows.Any(r => r["attempts_sonnet"] != null))
    {
        string Rate(string k) => rows.Any(r => r[k] != null) ? $"{Avg(k):P0}" : "n/a";
        lines.Add(("by model", $"Sonnet: {Sum("attempts_sonnet")} attempts, first pass {Rate("first_pass_rate_sonnet")} · Opus: {Sum("attempts_opus")} attempts, first pass {Rate("first_pass_rate_opus")}"
            + (rows.Any(r => r["attempts_fable"] != null && Num(r["attempts_fable"]) > 0) ? $" · Fable: {Sum("attempts_fable")} attempts, {Sum("passed_on_fable")} tasks passed on Fable" : "")));
    }
    var changes = Improvements(metricsFile);

    Console.WriteLine($"Last {days} days · {rows.Count} features · {Sum("tasks")} tasks");
    foreach (var (name, value) in lines) Console.WriteLine($"{name,-21}{value}");
    if (changes.Count > 0)
    {
        Console.WriteLine();
        Console.WriteLine("Changes from retros (before = the build that caused it, after = average of builds since):");
        foreach (var c in changes)
        {
            Console.WriteLine($"  {c.Change}");
            Console.WriteLine($"    {c.Metric}: {c.Before?.ToString("0.##") ?? "n/a"} -> {c.After?.ToString("0.##") ?? "n/a"} over {c.Builds} build(s): {c.Verdict}");
        }
    }
    if (!html) return;

    var page = Path.Combine(LoopDir, "report.html");
    File.WriteAllText(page, HtmlReport(days, rows, lines, changes));
    Console.WriteLine();
    Console.WriteLine($"Report page written to {page}");
    Console.WriteLine($"Open it again any time with: start \"{page}\"");
    // Opens in the default browser on Windows through Explorer, which follows the .html file association
    // even where shell-execute from a console app does nothing. The tests set METHODOLOGY_NO_OPEN.
    if (OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("METHODOLOGY_NO_OPEN") == null)
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{page}\"") { UseShellExecute = false }); }
        catch (Exception e) { Console.WriteLine($"Could not open it automatically ({e.Message})."); }
}

// For each retro decision: its number on the build that caused it, and the average over the builds since.
List<(string Change, string Metric, double? Before, double? After, int Builds, string Verdict)> Improvements(string metricsFile)
{
    var result = new List<(string, string, double?, double?, int, string)>();
    if (!File.Exists(ImprovementsPath)) return result;
    var all = File.ReadAllLines(metricsFile).Where(l => l.Trim() != "").Select(l => JsonNode.Parse(l)!).ToList();
    var changes = File.ReadAllLines(ImprovementsPath).Where(l => l.Trim() != "").Select(l => JsonNode.Parse(l)!)
        .Where(c => Str(c, "bucket") != "none").ToList();
    foreach (var c in changes)
    {
        var metric = Str(c, "metric");
        var causedAt = all.FindLastIndex(r => Str(r, "feature") == Str(c, "feature"));
        var since = all.Skip(causedAt + 1).Where(r => r[metric] != null).Select(r => Num(r[metric]!)).ToList();
        var before = c["before"] is JsonNode b ? Num(b) : (double?)null;
        var after = since.Count > 0 ? since.Average() : (double?)null;
        var verdict = before == null || after == null ? "too early"
            : after == before ? "no change"
            : (after > before) == HigherIsBetter.Contains(metric) ? "better" : "WORSE: revert or replace it";
        result.Add((Str(c, "change"), metric, before, after, since.Count, verdict));
    }
    return result;
}

// A JSON number as a double, whether it was read from a file or set in memory as an int (GetValue<double> throws on the latter).
double Num(JsonNode? n) => n == null ? 0 : double.Parse(n.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture);

// One self-contained page: summary numbers, a bar chart per number across builds, every build, every retro change.
string HtmlReport(int days, List<JsonNode> rows, List<(string Name, string Value)> lines,
    List<(string Change, string Metric, double? Before, double? After, int Builds, string Verdict)> changes)
{
    string E(string t) => System.Net.WebUtility.HtmlEncode(t);
    double? N(JsonNode r, string k) => r[k] == null ? null : Num(r[k]!);
    var h = new StringBuilder();
    h.AppendLine("<!doctype html><html><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width\"><title>Build report</title><style>");
    h.AppendLine(":root{--bg:#f6f7f9;--card:#fff;--ink:#1b2230;--muted:#5a6476;--line:#dde2ea;--bar:#3d6fd8;--bad:#c2410c;--good:#15803d}");
    h.AppendLine("@media (prefers-color-scheme:dark){:root{--bg:#12161d;--card:#1a2029;--ink:#e3e8f0;--muted:#9aa4b5;--line:#2c3442;--bar:#7aa2f7;--bad:#fb923c;--good:#4ade80}}");
    h.AppendLine("body{background:var(--bg);color:var(--ink);font:15px/1.5 'Segoe UI',system-ui,sans-serif;margin:0;padding:24px max(16px,4vw)}");
    h.AppendLine("h1{font-size:24px;margin:0 0 4px}h2{font-size:18px;margin:32px 0 10px}.muted{color:var(--muted)}");
    h.AppendLine(".grid{display:grid;grid-template-columns:repeat(auto-fill,minmax(300px,1fr));gap:14px}.card{background:var(--card);border:1px solid var(--line);border-radius:8px;padding:12px 14px;min-width:0}");
    h.AppendLine(".card h3{font-size:14px;margin:0 0 6px}.wrap{overflow-x:auto}table{border-collapse:collapse;width:100%;font-size:14px;font-variant-numeric:tabular-nums}");
    h.AppendLine("th,td{border-bottom:1px solid var(--line);padding:6px 8px;text-align:left;white-space:nowrap}td.t{white-space:normal}.bad{color:var(--bad);font-weight:600}.good{color:var(--good);font-weight:600}");
    h.AppendLine("svg text{fill:var(--muted);font-size:10px}</style></head><body>");
    h.AppendLine($"<h1>Build report</h1><p class=\"muted\">Last {days} days · {rows.Count} builds · written {DateTimeOffset.Now:yyyy-MM-dd HH:mm}. Rerun <code>factory report --html</code> to refresh.</p>");

    h.AppendLine("<h2>Summary</h2><div class=\"card wrap\"><table>");
    foreach (var (name, value) in lines) h.AppendLine($"<tr><th>{E(name)}</th><td>{E(value)}</td></tr>");
    h.AppendLine("</table></div>");

    var charts = new (string Key, string Title)[]
    {
        ("needs_you", "Stopped for you (1 = stopped)"), ("first_pass_rate", "First-pass rate (higher is better)"),
        ("attempts_per_task", "Attempts per task (1.0 is best)"), ("build_hours", "Build hours"),
        ("minutes_per_task", "Minutes per task"), ("check_minutes_per_task", "Minutes in checks per task"),
        ("longest_gap_minutes", "Longest gap without a referee call (minutes)"), ("review_findings", "Review findings"),
        ("same_goal_tries", "Try number at the same goal"), ("tokens_total", "Tokens per build"),
    };
    h.AppendLine("<h2>Across builds (oldest to newest)</h2><div class=\"grid\">");
    foreach (var (key, title) in charts)
    {
        var values = rows.Select(r => N(r, key)).ToList();
        if (values.All(v => v == null)) continue;
        double max = Math.Max(values.Max(v => v ?? 0), key.EndsWith("_rate") ? 1 : 0.0001);
        const int W = 300, H = 110, Top = 14, Bottom = 18;
        var bw = (double)W / values.Count;
        h.AppendLine($"<div class=\"card\"><h3>{E(title)}</h3><svg viewBox=\"0 0 {W} {H}\" width=\"100%\" role=\"img\" aria-label=\"{E(title)}\">");
        for (var i = 0; i < values.Count; i++)
        {
            var x = i * bw + bw * 0.15;
            var label = Str(rows[i], "feature");
            label = label.Length > 3 ? label[..3] : label;
            if (values[i] is double v)
            {
                var bh = (H - Top - Bottom) * v / max;
                var shown = key.EndsWith("_rate") ? $"{v:P0}" : key == "tokens_total" ? $"{v / 1e6:0.#}M" : $"{v:0.#}";
                h.AppendLine($"<rect x=\"{x:0.#}\" y=\"{H - Bottom - bh:0.#}\" width=\"{bw * 0.7:0.#}\" height=\"{bh:0.#}\" fill=\"var(--bar)\"><title>{E(Str(rows[i], "feature"))}: {shown}</title></rect>");
                h.AppendLine($"<text x=\"{x + bw * 0.35:0.#}\" y=\"{H - Bottom - bh - 3:0.#}\" text-anchor=\"middle\">{shown}</text>");
            }
            h.AppendLine($"<text x=\"{x + bw * 0.35:0.#}\" y=\"{H - 5}\" text-anchor=\"middle\">{E(label)}</text>");
        }
        h.AppendLine("</svg></div>");
    }
    h.AppendLine("</div>");

    var cols = new[] { "date", "tasks", "tasks_reached", "tasks_committed", "needs_you", "first_pass_rate", "attempts_per_task", "build_hours", "minutes_per_task", "check_minutes_per_task", "longest_gap_minutes", "review_findings", "same_goal_tries", "tokens_total" };
    h.AppendLine("<h2>Every build</h2><div class=\"card wrap\"><table><tr><th>feature</th>" + string.Join("", cols.Select(c => $"<th>{c.Replace('_', ' ')}</th>")) + "</tr>");
    foreach (var r in rows)
    {
        h.Append($"<tr><td>{E(Str(r, "feature"))}</td>");
        foreach (var c in cols)
        {
            var cell = r[c] == null ? "" : r[c]!.GetValueKind() == JsonValueKind.String ? Str(r, c) : c.EndsWith("_rate") ? $"{Num(r[c]!):P0}" : c == "tokens_total" ? $"{Num(r[c]!):N0}" : r[c]!.ToJsonString();
            var css = c == "needs_you" && cell == "1" ? " class=\"bad\"" : c == "same_goal_tries" && N(r, c) > 1 ? " class=\"bad\"" : "";
            h.Append($"<td{css}>{E(cell)}</td>");
        }
        h.AppendLine("</tr>");
    }
    h.AppendLine("</table></div>");

    if (changes.Count > 0)
    {
        h.AppendLine("<h2>Changes from retros</h2><div class=\"card wrap\"><table><tr><th>change</th><th>number</th><th>before</th><th>after</th><th>builds since</th><th>verdict</th></tr>");
        foreach (var c in changes)
        {
            var css = c.Verdict.StartsWith("WORSE") ? "bad" : c.Verdict == "better" ? "good" : "muted";
            h.AppendLine($"<tr><td class=\"t\">{E(c.Change)}</td><td>{E(c.Metric)}</td><td>{c.Before?.ToString("0.##") ?? "n/a"}</td><td>{c.After?.ToString("0.##") ?? "n/a"}</td><td>{c.Builds}</td><td class=\"{css}\">{E(c.Verdict)}</td></tr>");
        }
        h.AppendLine("</table></div>");
    }
    h.AppendLine("</body></html>");
    return h.ToString();
}

// The plan's title: its first "# ..." heading without a leading "Plan:".
string PlanTitle(string text)
{
    var m = Regex.Match(text, @"^#\s+(?:Plan:\s*)?(.+?)\s*$", RegexOptions.Multiline);
    return m.Success ? m.Groups[1].Value : "";
}

// Title words that name the goal: "Caller-number fixes (after the stopped 006 build)" and
// "Caller-number fixes, after the stopped 007 build" both become "caller number fixes".
string[] GoalWords(string title)
{
    var t = Regex.Replace(title.ToLowerInvariant(), @"\(.*?\)", " ");
    t = Regex.Replace(t, @",?\s+after\b.*$", "");
    return Regex.Split(t, @"[^a-z0-9]+").Where(w => w != "" && !w.All(char.IsDigit)).ToArray();
}

// Same goal: the same words, or one title's words start the other's (at least two words), so follow-up suffixes still match.
bool SameGoal(string a, string b)
{
    var (wa, wb) = (GoalWords(a), GoalWords(b));
    var n = Math.Min(wa.Length, wb.Length);
    return n > 0 && wa.Take(n).SequenceEqual(wb.Take(n)) && (n >= 2 || wa.Length == wb.Length);
}

// Other plans in the specs folder with the same goal: each one is an earlier try at it.
// With "before", only plans whose file name sorts before it (the report uses this for builds recorded before v0.1.12).
List<string> SameGoalPlans(string plan, string text, string specsFolder, bool onlyEarlier = false)
{
    var title = PlanTitle(text);
    if (title == "" || !Directory.Exists(specsFolder)) return new List<string>();
    var self = Path.GetFullPath(plan);
    return Directory.GetFiles(specsFolder, "*.md")
        .Where(f => Path.GetFullPath(f) != self)
        .Where(f => !onlyEarlier || string.CompareOrdinal(Path.GetFileName(f), Path.GetFileName(plan)) < 0)
        .Where(f => SameGoal(PlanTitle(File.ReadAllText(f)), title))
        .Select(f => Path.GetFileName(f)).OrderBy(f => f).ToList();
}

// Adds a finding to the newest retro, the one permanent place for what the next /spec must know.
// The finding as typed, from a file (--file path) or standard input (-): shells cut quoted text in arguments.
string NoteText() =>
    args[1] == "--file" && args.Length > 2 ? File.ReadAllText(args[2]).Trim()
    : args[1] == "-" ? Console.In.ReadToEnd().Trim()
    : string.Join(' ', args.Skip(1));

void Note(string text)
{
    // A note belongs to the current build, whatever order /build runs note and finish in: before finish it waits
    // in state.json and finish writes it into the retro; after finish it goes straight into that build's retro.
    var state = File.Exists(StatePath) ? LoadJson(StatePath, "") : null;
    var recorded = state != null && Str(state, "status") is "finished" or "stopped-recorded";
    if (state != null && !recorded)
    {
        var notes = state["notes"]?.AsArray() ?? new JsonArray();
        notes.Add(JsonValue.Create(text));
        state["notes"] = notes;
        Save(state);
        Console.WriteLine($"Noted for the {Str(state, "feature")} retro (written by 'factory finish').");
        return;
    }
    var own = state != null ? Path.Combine(RetroDir, Str(state, "feature") + ".md") : null;
    var latest = own != null && File.Exists(own) ? own
        : Directory.Exists(RetroDir) ? Directory.GetFiles(RetroDir, "*.md").OrderBy(File.GetLastWriteTimeUtc).LastOrDefault() : null;
    if (latest == null) Die("no retro yet. Notes go into the retro that 'factory finish' writes.");
    var md = File.ReadAllText(latest);
    const string heading = "## Notes for the next spec";
    if (!md.Contains(heading)) md = md.Replace("## Buckets", heading + "\n\n## Buckets");
    var at = md.IndexOf("## Buckets");
    md = md[..at].TrimEnd() + "\n- " + text.Replace("\r", "").Replace("\n", "\n  ") + "\n\n" + md[at..];
    File.WriteAllText(latest, md);
    Console.WriteLine($"Noted in {latest}");
}

// ---------- context proposals ----------
// After a build or a session Claude may propose a change to a file that steers it (CLAUDE.md, .claude/rules/,
// the spec template, the roadmap). It never edits those on its own: each proposal names the file, the change,
// why, and the evidence, and waits here until you accept or reject it. The file lives in the shared .git folder,
// so it survives branch switches and is never pushed.
List<JsonNode> LoadProposals() =>
    File.Exists(ProposalsPath)
        ? File.ReadAllLines(ProposalsPath).Where(l => l.Trim() != "").Select(l => JsonNode.Parse(l)!).ToList()
        : new List<JsonNode>();

void SaveProposals(List<JsonNode> all)
{
    Directory.CreateDirectory(LoopDir);
    File.WriteAllLines(ProposalsPath, all.Select(p => p.ToJsonString()));
}

string Field(string text, string name) =>
    Regex.Match(text, $@"^\s*{name}\s*:\s*(.+)$", RegexOptions.Multiline | RegexOptions.IgnoreCase).Groups[1].Value.Trim();

void Propose(string text)
{
    var file = Field(text, "File");
    var size = Field(text, "Size").ToLowerInvariant();
    var missing = new[] { "File", "Change", "Why", "Evidence", "Size" }.Where(f => Field(text, f) == "").ToList();
    if (missing.Count > 0)
        Die($"a proposal needs the lines File:, Change:, Why:, Evidence: and Size: (missing: {string.Join(", ", missing)}). " +
            "Evidence is a commit, a test, a file and line, or the user's own words, never your own belief.");
    if (size is not ("minor" or "significant")) Die("Size: must be minor (wording, facts) or significant (adds, changes or removes a rule).");
    var all = LoadProposals();
    var pending = all.Count(p => Str(p, "status") == "pending");
    if (pending >= MaxPendingProposals)
        Die($"{pending} proposals are already waiting. Keep only the most important: ask the user to accept or reject some first (factory proposals).");
    var id = all.Count == 0 ? 1 : all.Max(p => p["id"]!.GetValue<int>()) + 1;
    all.Add(new JsonObject
    {
        ["id"] = id,
        ["date"] = Now(),
        ["file"] = file,
        ["size"] = size,
        ["status"] = "pending",
        ["branch"] = Git("rev-parse", "--abbrev-ref", "HEAD"),
        ["text"] = text.Replace("\r", ""),
    });
    SaveProposals(all);
    Console.WriteLine($"Proposal {id} saved ({size}, {file}). It waits for the user; do not edit {file} now.");
}

void Proposals(bool countOnly)
{
    var pending = LoadProposals().Where(p => Str(p, "status") == "pending").ToList();
    if (countOnly) { Console.WriteLine(pending.Count); return; }
    if (pending.Count == 0) { Console.WriteLine("No context proposals waiting."); return; }
    Console.WriteLine($"{pending.Count} context proposal(s) waiting for you:");
    foreach (var p in pending)
        Console.WriteLine($"\n### Proposal {p["id"]} ({Str(p, "size")}, {Str(p, "date")[..10]})\n{Str(p, "text")}");
}

void DecideProposal(string idText, bool accept, string? reject)
{
    if (accept == (reject != null)) Die("use exactly one of --accept or --reject \"reason\".");
    var all = LoadProposals();
    var p = all.FirstOrDefault(x => x["id"]!.GetValue<int>().ToString() == idText);
    if (p == null) Die($"no proposal {idText}.");
    if (Str(p!, "status") != "pending") Die($"proposal {idText} is already {Str(p!, "status")}.");
    p!["status"] = accept ? "accepted" : "rejected";
    p["decided"] = Now();
    if (reject != null) p["reason"] = reject;
    SaveProposals(all);
    Console.WriteLine(accept
        ? $"Proposal {idText} accepted. Now make exactly that change to {Str(p, "file")}" +
          (Regex.IsMatch(Str(p, "file"), @"(^|/)(CLAUDE\.md|\.claude/)", RegexOptions.IgnoreCase)
              ? " on a separate harness/ branch, not the feature branch (see the /retro skill)." : ".")
        : $"Proposal {idText} rejected.");
}

// Records the retro decision: one change (bucket, what, which number should move) or none with a reason.
void Decide(string? bucket, string? change, string? metric, string? place, string? none, string? feature)
{
    var targets = UndecidedRetros();
    if (feature != null) targets = targets.Where(f => f == feature).ToList();
    if (targets.Count == 0) Die(feature != null ? $"no undecided retro for {feature}." : "no retro is waiting for a decision.");
    var target = targets[^1];
    var path = Path.Combine(RetroDir, target + ".md");

    string line;
    var entry = new JsonObject { ["date"] = DateTimeOffset.Now.ToString("yyyy-MM-dd"), ["feature"] = target };
    if (none != null)
    {
        line = $"none: {none}";
        entry["bucket"] = "none";
        entry["change"] = none;
    }
    else
    {
        if (bucket == "rule-gap") bucket = "context-gap"; // the name before v0.2.0
        if (bucket == "harness-gap" || place == "plugin")
            Die("the retro changes only this repo's context (the plan, CLAUDE.md, .claude/rules/, folder CLAUDE.md files), never the plugin. " +
                "Pick the context change that would have helped most, or: factory decide --none \"<reason>\".");
        if (bucket == null || !Buckets.Contains(bucket)) Die($"decide needs --bucket {string.Join(" | ", Buckets)} (or --none \"<reason>\").");
        if (string.IsNullOrWhiteSpace(change)) Die("decide needs --change \"<the one change>\".");
        var row = File.Exists(LoopMetricsPath)
            ? File.ReadAllLines(LoopMetricsPath).Where(l => l.Trim() != "").Select(l => JsonNode.Parse(l)!).LastOrDefault(r => Str(r, "feature") == target)
            : null;
        var numeric = row?.AsObject().Where(kv => kv.Value is JsonValue v && v.GetValueKind() == JsonValueKind.Number).Select(kv => kv.Key).ToList() ?? new List<string>();
        if (metric == null || !numeric.Contains(metric))
            Die($"decide needs --metric, the number this change should move. One of: {string.Join(", ", numeric)}");
        line = $"{bucket}: {change} (moves {metric}, lives in {place ?? "repo"})";
        entry["bucket"] = bucket;
        entry["change"] = change;
        entry["metric"] = metric;
        entry["where"] = place ?? "repo";
        entry["before"] = Num(row![metric]!);
    }
    var text = File.ReadAllText(path);
    File.WriteAllText(path, Regex.Replace(text, @"^## Decision:.*$", $"## Decision: {line}", RegexOptions.Multiline));
    File.AppendAllText(ImprovementsPath, entry.ToJsonString() + "\n");
    Console.WriteLine($"Decision recorded for {target}: {line}");
    Console.WriteLine("The next build can start. 'factory report' will show whether the number moved.");
}

// The part of the plan one task needs: the shared sections, that task and the plan's Assumptions,
// never the other tasks or checklist. Assumptions are included because plans put behaviour there
// (062: "the Filter resets to All after sign-out"), which implementers missed when it was left out.
// Each implementer and reviewer reads this instead of the whole plan.
void TaskBrief(string taskId)
{
    var state = LoadJson(StatePath, "Run 'factory start <plan>' first.");
    var text = File.ReadAllText(Str(state, "plan"));
    FindTask(state, taskId);
    string Section(string heading)
    {
        var m = Regex.Match(text, $@"^##\s+{heading}\b.*?(?=^##\s|\z)", RegexOptions.Multiline | RegexOptions.Singleline | RegexOptions.IgnoreCase);
        return m.Success ? m.Value.TrimEnd() + "\n\n" : "";
    }
    var taskText = TaskText(state, taskId);
    var sb = new StringBuilder();
    sb.AppendLine($"Plan: {Str(state, "plan")} (only the parts task {taskId} needs)").AppendLine();
    foreach (var h in new[] { "Goal", "Glossary", "Scope", "Out of scope", "Differences from existing behaviour", "Design" }) sb.Append(Section(h));
    sb.AppendLine(taskText.TrimEnd());
    if (Regex.IsMatch(taskText, @"Scenario:\s*End-to-end", RegexOptions.IgnoreCase)) sb.AppendLine().Append(Section("End-to-end check"));
    var assumptions = Section("Assumptions");
    if (assumptions != "") sb.AppendLine().Append(assumptions);
    Console.WriteLine(sb.ToString().TrimEnd());
}

// Model routing: the plan's own task text decides how hard the task is, so the choice is the same every run.
// Size (v0.1.30, docs left out in v0.1.31): large = async, dispose, cancel, timers, threads or media words, or 2+ non-test projects; medium = 3+
// non-test files or an input/output table; hardest = threads or media across 2+ projects, or 8+ non-test files.
// Four sizes, each with its own ladder of three tries (MaxAttempts). The size picks where a task starts; each real
// failed attempt moves the next implementer one step along its ladder, always to a setting that thinks harder:
//   small    Sonnet xhigh   -> Opus high   -> Fable high
//   medium   Opus medium    -> Opus high   -> Fable high
//   large    Opus high      -> Fable high  -> Fable xhigh
//   hardest  Opus xhigh     -> Fable high  -> Fable xhigh
// No size starts on Fable (v0.1.31): Fable is the rescue for a failed try, never the first try.
// "fable": false in .factory/config.json (accounts without Fable) runs Opus instead: Fable medium as Opus high,
// Fable high and xhigh as Opus xhigh. "models": {"implementer": ...} fixes the model and keeps the ladder's effort;
// "model_routing": false turns sizing off (Sonnet, no effort set).
(string Model, string? Effort, string Why) Route(JsonNode config, JsonNode task, string taskText)
{
    var fixedModel = config["models"]?["implementer"]?.GetValue<string>();
    if (config["model_routing"] is JsonValue off && off.GetValueKind() == JsonValueKind.False)
        return (fixedModel ?? "sonnet", null, "model routing is off");
    var files = Regex.Match(taskText, @"\*\*Files:\*\*(.*)").Groups[1].Value;
    var paths = Regex.Matches(files, @"`([^`]+)`").Select(m => m.Groups[1].Value.Replace('\\', '/')).ToList();
    // Test files and test projects are left out: every task adds tests, so counting them made every task look wide.
    // Docs (docs/, any .md file) are left out too (v0.1.31): many tasks add a line to docs/KNOWN-ISSUES.md, and
    // counting docs as a second project sent one-project audio and SIP tasks to hardest (build 109).
    var src = paths.Where(p => !Regex.IsMatch(p, @"test", RegexOptions.IgnoreCase)
        && !Regex.IsMatch(p, @"(^|/)docs/|\.md$", RegexOptions.IgnoreCase)).ToList();
    var projects = src.Select(p => string.Join('/', p.Split('/').Take(Math.Max(1, p.Split('/').Length - 1)).Take(2))).Distinct().Count();
    // Tricky scenarios do not count toward size (v0.1.30): the gap checklist gives every task several, so they no
    // longer told hard tasks apart (build 107: every task came out hardest and started on Fable).
    var table = Regex.IsMatch(taskText, @"\|\s*Input\s*\|\s*Output\s*\|", RegexOptions.IgnoreCase);
    var hard = Regex.Matches(taskText, @"\b(thread\w*|lock\w*|async|await|concurren\w*|race|deadlock|dispos\w*|cancel\w*|timer\w*|SIP|RTP|audio|NAudio|socket\w*|codec\w*)\b", RegexOptions.IgnoreCase)
        .Select(m => m.Value.ToLowerInvariant()).Distinct().ToList();
    // Threads, media and network words: the work where a first try fails most. async, dispose, cancel and timers
    // alone stay large, because nearly every task in an async codebase mentions them.
    var strong = hard.Where(h => Regex.IsMatch(h, @"^(thread|locks?$|locking$|concurren|race$|deadlock|sip$|rtp$|audio$|naudio$|sockets?$|codecs?$)")).ToList();
    var why = new List<string>();
    var level = 0;
    if (hard.Count > 0) { level = 2; why.Add(string.Join(", ", hard.Take(3))); }
    if (projects > 1) { level = 2; why.Add($"{projects} projects"); }
    if (level < 2 && (src.Count >= 3 || table))
    {
        level = 1;
        if (src.Count >= 3) why.Add($"{src.Count} files");
        if (table) why.Add("input/output table");
    }
    // Hardest: threads or media across 2+ projects, or a very wide task (8+ non-test files, like a screen rebuild).
    if (strong.Count > 0 && projects > 1) { level = 3; why.Add("threads or media across projects"); }
    else if (src.Count >= 8) { level = 3; why.Add($"very wide task ({src.Count} files)"); }
    // A fix task (v0.3.0) is a problem a review found after every task passed: subtle by nature, so it starts large.
    if (task["fix"]?.GetValue<bool>() == true && level < 2) { level = 2; why.Add("review fix"); }
    var size = new[] { "small", "medium", "large", "hardest" }[level];
    var failed = task["attempts"]!.GetValue<int>();
    var step = Math.Min(2, failed);
    if (failed > 0) why.Add($"after {failed} failed attempt(s)");
    (string, string)[][] ladders =
    {
        new[] { ("sonnet", "xhigh"), ("opus", "high"), ("fable", "high") },
        new[] { ("opus", "medium"), ("opus", "high"), ("fable", "high") },
        new[] { ("opus", "high"), ("fable", "high"), ("fable", "xhigh") },
        new[] { ("opus", "xhigh"), ("fable", "high"), ("fable", "xhigh") },
    };
    var (model, effort) = ladders[level][step];
    var noFable = config["fable"] is JsonValue nf && nf.GetValueKind() == JsonValueKind.False;
    if (noFable && model == "fable") (model, effort) = effort == "medium" ? ("opus", "high") : ("opus", "xhigh");
    if (fixedModel != null) { model = fixedModel; why.Add("model fixed in .factory/config.json"); }
    return (model, effort, $"{size} task{(why.Count > 0 ? ": " + string.Join(", ", why) : "")}");
}

string TaskText(JsonNode state, string taskId)
{
    // A fix task (v0.3.0) is not in the plan: its text is the review finding it was made from.
    var fix = state["tasks"]!.AsArray().FirstOrDefault(t => Str(t!, "id") == taskId && t!["fix"]?.GetValue<bool>() == true);
    if (fix != null)
        return $"### Task {taskId}: {Str(fix, "name")}\n" +
            "- **Fix for a review finding of the whole feature.** Fix only this problem, in the code the earlier tasks wrote.\n" +
            $"- **Finding:**\n  {Str(fix, "finding").Replace("\n", "\n  ")}\n" +
            "- **Done when:** a test that reproduces the finding fails first (red), then passes, and the earlier tasks' tests still pass.\n" +
            "- **Tests that guard moved code:** if the fix moves or rewrites code that earlier tests cover (another thread, another class, async), list those tests in your report and, for each, say why it would still FAIL if the old bug came back. If one would not, make it do so in this task.\n";
    var text = File.ReadAllText(Str(state, "plan"));
    return Regex.Match(text, $@"^###\s*Task\s+{Regex.Escape(taskId)}\s*:.*?(?=^###?\s|\z)", RegexOptions.Multiline | RegexOptions.Singleline).Value;
}

// Prints the model and effort for the task's next implementer and records it, so finish can count attempts per model.
void RouteCommand(string taskId)
{
    var state = LoadJson(StatePath, "Run 'factory start <plan>' first.");
    var config = LoadJson(ConfigPath, "Run /onboard first.");
    var task = FindTask(state, taskId);
    Touch(task);
    var (model, effort, why) = Route(config, task, TaskText(state, taskId));
    var attempt = task["attempts"]!.GetValue<int>() + 1;
    var routes = task["routes"] as JsonObject ?? new JsonObject();
    // "model effort", so finish can count attempts and first passes per setting (from v0.1.28); the model name alone
    // still matches, so per-model counts work for old and new builds alike.
    routes[attempt.ToString()] = effort != null ? $"{model} {effort}" : model;
    task["routes"] = routes;
    // Why each try got its model, so a surprising choice can be read back from state.json (v0.1.31).
    var whys = task["route_why"] as JsonObject ?? new JsonObject();
    whys[attempt.ToString()] = why;
    task["route_why"] = whys;
    Save(state);
    Console.WriteLine($"model: {model}");
    if (effort != null) Console.WriteLine($"effort: {effort}");
    Console.WriteLine($"why: {why} (attempt {attempt})");
}

// Where a task's time goes. The check (tests) is timed; every other referee call marks the task as active, so the
// longest gap between two calls shows an implementer that was stuck, or a build waiting (a prompt, a sleeping laptop).
void Touch(JsonNode task)
{
    if (task["last_seen"] != null)
    {
        var gap = Math.Round((DateTimeOffset.Now - DateTimeOffset.Parse(Str(task, "last_seen"))).TotalMinutes, 1);
        // The first gap is always recorded (even 0), so a task with two referee calls never reports "no gap".
        if (task["max_gap_minutes"] == null || gap > Num(task["max_gap_minutes"])) task["max_gap_minutes"] = gap;
    }
    task["last_seen"] = Now();
}

// Time spent in tests does not count as a gap: the clock restarts when the check ends.
void AddTestTime(JsonNode task, Stopwatch clock)
{
    task["check_seconds"] = Math.Round(Num(task["check_seconds"]) + clock.Elapsed.TotalSeconds, 0);
    task["last_seen"] = Now();
}

// Seconds spent in each part of an attempt: the done-when test, the earlier tasks' tests, the full check (if on).
// finish averages them per task, so a slow build shows which part grew.
void AddStepTime(JsonNode task, string step, Stopwatch clock)
{
    var steps = task["step_seconds"] as JsonObject ?? new JsonObject();
    steps[step] = Math.Round(Num(steps[step]) + clock.Elapsed.TotalSeconds, 0);
    task["step_seconds"] = steps;
}

// Average minutes per tried task in each check step ("done_when", "feature_tests", "check"); empty before v0.1.29.
JsonObject StepMinutes(List<JsonNode> tried)
{
    var result = new JsonObject();
    if (tried.Count == 0) return result;
    foreach (var step in new[] { "done_when", "feature_tests", "check" })
        if (tried.Any(t => t["step_seconds"]?[step] != null))
            result[step] = Math.Round(tried.Sum(t => Num(t["step_seconds"]?[step])) / tried.Count / 60, 1);
    return result;
}

// Lines this branch added that tag a test [Trait("Category", "Slow")]: the escape from the time budget, kept visible.
int SlowTagsAdded(string baseRef) =>
    Git("diff", $"{baseRef}...HEAD", "--unified=0", "--", "*.cs").Split('\n')
        .Count(l => l.StartsWith('+') && Regex.IsMatch(l, @"Trait\(\s*""Category""\s*,\s*""Slow""\s*\)"));

// The per-test time budget from config ("test_budget_seconds", default 2; 0 turns it off).
double BudgetSeconds(JsonNode config) =>
    config["test_budget_seconds"] is JsonValue v && v.TryGetValue<double>(out var b) ? b : 2;

// Runs the done-when test command. When it is a plain "dotnet test" (VSTest) with no logger of its own, it also
// writes a trx file to a temp folder, and the passing tests slower than the budget are returned, except those
// tagged [Trait("Category", "Slow")] (asked from the test runner with --list-tests, since trx files carry no traits).
(int Code, string Output, List<(string Name, double Seconds)> OverBudget) DoneWhenTests(string testCmd, double budget)
{
    var none = new List<(string, double)>();
    var parts = DirectDotnet(testCmd);
    if (budget <= 0 || parts == null || parts.Count < 2 || !parts[1].Equals("test", StringComparison.OrdinalIgnoreCase)
        || parts.Any(p => p is "-l" or "--report-trx" || p.StartsWith("--logger", StringComparison.OrdinalIgnoreCase)))
    {
        var (c, o) = Shell(testCmd);
        return (c, o, none);
    }
    var dir = Path.Combine(Path.GetTempPath(), "factory-trx-" + Guid.NewGuid().ToString("N")[..8]);
    try
    {
        var (code, output) = Run(parts[0], parts.Skip(1).Concat(new[] { "--logger", "trx", "--results-directory", dir }));
        if (code != 0 || !Directory.Exists(dir)) return (code, output, none);
        var slow = new List<(string Name, double Seconds)>();
        foreach (var trx in Directory.GetFiles(dir, "*.trx", SearchOption.AllDirectories))
        {
            var doc = System.Xml.Linq.XDocument.Load(trx);
            foreach (var r in doc.Descendants().Where(e => e.Name.LocalName == "UnitTestResult"))
            {
                if ((string?)r.Attribute("outcome") != "Passed") continue;
                if (!TimeSpan.TryParse((string?)r.Attribute("duration") ?? "", System.Globalization.CultureInfo.InvariantCulture, out var d)) continue;
                if (d.TotalSeconds > budget) slow.Add(((string?)r.Attribute("testName") ?? "?", d.TotalSeconds));
            }
        }
        if (slow.Count == 0) return (code, output, none);
        // Ask the runner which of these tests carry the Slow tag: the same projects, without the task's filter.
        var listArgs = new List<string>();
        for (var i = 1; i < parts.Count; i++)
        {
            if (parts[i] is "--filter" && i + 1 < parts.Count) { i++; continue; }
            if (parts[i].StartsWith("--filter:", StringComparison.OrdinalIgnoreCase)) continue;
            listArgs.Add(parts[i]);
        }
        if (!listArgs.Contains("--no-build")) listArgs.Add("--no-build");
        listArgs.AddRange(new[] { "--list-tests", "--filter", "Category=Slow" });
        var (_, listed) = Run(parts[0], listArgs);
        var tagged = listed.Split('\n').Select(l => l.Trim()).ToHashSet();
        return (code, output, slow.Where(t => !tagged.Contains(t.Name)).OrderByDescending(t => t.Seconds).ToList());
    }
    finally
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

double TaskMinutes(JsonNode t) =>
    t["started"] == null ? 0
    : ((t["ended"] != null ? DateTimeOffset.Parse(Str(t, "ended")) : DateTimeOffset.Now) - DateTimeOffset.Parse(Str(t, "started"))).TotalMinutes;

void Status()
{
    var state = LoadJson(StatePath, "No build in progress.");
    Console.WriteLine($"{Str(state, "feature")} on {Str(state, "branch")}: {Str(state, "status")}");
    foreach (var t in state["tasks"]!.AsArray())
        Console.WriteLine($"  Task {Str(t!, "id")}: {Str(t!, "status"),-10} attempts {t!["attempts"]}  {Str(t!, "name")}");
    if (state["stop_reason"] != null) Console.WriteLine($"Stopped because: {Str(state, "stop_reason")}");
}

// ---------- Gitflow (v0.4.0, ADR-017) ----------

// "branching": "gitflow" in config turns on the guards below; anything else keeps the old single-base behaviour.
bool IsGitflow(JsonNode config) => Str(config, "branching").Equals("gitflow", StringComparison.OrdinalIgnoreCase);
string DevelopOf(JsonNode config) => Str(config, "base") is { Length: > 0 } b ? b : "develop";
string MainOf(JsonNode config) => Str(config, "main") is { Length: > 0 } m ? m : "main";

// "184" from "184-ci-tests"; "" when the plan name has no number.
string PlanNumber(string feature) => Regex.Match(feature, @"^\d+").Value;

// null: not this plan's own branch. "": it is, and it holds only plan files on top of develop. Otherwise: why not.
// /spec (Gitflow) commits the plan on feature/<NNN>-<name>; building from there keeps plan and code in one merge request.
string? OwnPlanBranchProblem(string current, string feature, string develop, string specs, string adrs)
{
    var number = PlanNumber(feature);
    if (number == "" || !Regex.IsMatch(current, $@"^feature/0*{int.Parse(number)}-")) return null;
    if (Run("git", new[] { "rev-parse", "--verify", "--quiet", develop }).Item1 != 0)
        return $"Gitflow: the branch '{develop}' does not exist here. Run `git fetch origin {develop}` and `git branch {develop} origin/{develop}`.";
    var extra = Git("diff", "--name-only", $"{develop}...HEAD").Split('\n', StringSplitOptions.RemoveEmptyEntries)
        .Select(f => f.Trim()).Where(f => !f.StartsWith(specs + "/") && !f.StartsWith(adrs + "/") && f != "docs/libraries.md").ToList();
    if (extra.Count > 0)
        return $"Gitflow: '{current}' holds more than the plan (for example {extra[0]}), so it is stacked on other work. " +
               $"Start the plan's branch from '{develop}' again with /spec.";
    var behind = Git("rev-list", "--count", $"HEAD..{develop}");
    if (behind != "0")
        Console.WriteLine($"Note: '{develop}' has {behind} commit(s) this plan branch does not have. The merge request will show them as already merged; nothing to do.");
    return "";
}

// The next free spec number, so two sessions or worktrees never write two plans with the same number.
// Counts plans in the specs folder on every local and remote branch, plus the numbers reserved on this PC
// (<git common dir>/factory/reserved-numbers.json, shared by all worktrees). With a name, reserves the number.
void NextNumber(string? name)
{
    var config = LoadJson(ConfigPath, "Run /onboard first.");
    var specs = Folder(config, "specs", "specs");
    var numbers = new List<int>();
    var width = 3;
    void Add(string file)
    {
        var m = Regex.Match(Path.GetFileName(file.Trim()), @"^(\d+)-");
        if (!m.Success) return;
        numbers.Add(int.Parse(m.Groups[1].Value));
        width = Math.Max(width, m.Groups[1].Value.Length);
    }
    if (Directory.Exists(specs)) foreach (var f in Directory.GetFiles(specs)) Add(f);
    foreach (var gitRef in Git("for-each-ref", "--format=%(refname)", "refs/heads", "refs/remotes").Split('\n', StringSplitOptions.RemoveEmptyEntries))
    {
        if (gitRef.EndsWith("/HEAD")) continue;
        var (code, listing) = Run("git", new[] { "ls-tree", "--name-only", gitRef.Trim(), specs + "/" });
        if (code == 0) foreach (var f in listing.Split('\n', StringSplitOptions.RemoveEmptyEntries)) Add(f);
    }
    var reservedPath = Path.Combine(LoopDir, "reserved-numbers.json");
    var reserved = File.Exists(reservedPath) ? JsonNode.Parse(File.ReadAllText(reservedPath))!.AsArray() : new JsonArray();
    foreach (var r in reserved) numbers.Add(r!["number"]!.GetValue<int>());
    var next = (numbers.Count == 0 ? 0 : numbers.Max()) + 1;
    var text = next.ToString().PadLeft(width, '0');
    Console.WriteLine(text);
    if (string.IsNullOrWhiteSpace(name)) return;
    reserved.Add(new JsonObject { ["number"] = next, ["name"] = name.Trim(), ["branch"] = Git("branch", "--show-current"), ["date"] = Now() });
    Directory.CreateDirectory(LoopDir);
    File.WriteAllText(reservedPath, reserved.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"Reserved {text} for '{name.Trim()}' (every worktree on this PC skips it). Push the plan branch soon so other PCs see it too.");
}

// release start|finish <version> and hotfix start|finish <version>.
// start: release/<v> from develop, hotfix/<v> from main, both up to date with origin, then pushed.
// finish: opens the two merge requests Gitflow needs: into main (to go live) and into develop (so nothing is lost).
void FlowBranch(string kind, string action, string version)
{
    var config = LoadJson(ConfigPath, "Run /onboard first.");
    if (!IsGitflow(config)) Die($"{kind} branches are a Gitflow step. Set \"branching\": \"gitflow\" in {ConfigPath} (run /onboard) first.");
    if (!Regex.IsMatch(version, @"^\d+\.\d+(\.\d+)?$")) Die($"version '{version}' should look like 1.0 or 1.0.1.");
    var develop = DevelopOf(config);
    var main = MainOf(config);
    var branch = $"{kind}/{version}";
    var from = kind == "release" ? develop : main;
    if (Git("status", "--porcelain", "--untracked-files=no") != "") Die("working tree has uncommitted changes. Commit or stash them first.");
    if (File.Exists(StatePath) && Str(LoadJson(StatePath, ""), "status") == "building") Die("a /build is in progress. Finish or stop it first.");
    var current = Git("branch", "--show-current");
    if (action == "start")
    {
        if (current != from) Die($"a {kind} starts from '{from}'. Run `git switch {from}` and `git pull` first.");
        if (Git("branch", "--list", branch) != "") Die($"branch {branch} already exists.");
        var others = Git("branch", "-a", "--list", $"*{kind}/*").Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(b => b.Trim().TrimStart('*').Trim()).ToList();
        if (kind == "release" && others.Count > 0)
            Console.WriteLine($"Warning: another release branch exists ({others[0]}). Gitflow keeps one release at a time; finish that one first if you can.");
        if (OriginBehind(from) is { } msg) Die(msg);
        Git("switch", "-c", branch);
        var (code, output) = Run("git", new[] { "push", "-u", "origin", branch });
        Console.WriteLine(code == 0 ? $"Created and pushed {branch} from {from}." : $"Created {branch} from {from}, but the push failed: {output.Trim()}\nPush it yourself: git push -u origin {branch}");
        Console.WriteLine(kind == "release"
            ? $"Next: set the version to {version} where this project keeps it (for .NET: <Version> in Directory.Build.props) and commit it here. " +
              $"Deploy {branch} to the test server. Fixes: /build a small plan from this branch (its merge request goes into {branch}). " +
              $"When it is approved: factory release finish {version}"
            : $"Next: fix only the bug. /build a small plan from this branch (its merge request goes into {branch}), set the version to {version}, then: factory hotfix finish {version}");
        return;
    }
    if (action != "finish") Usage();
    if (current != branch) Die($"run this on {branch} (git switch {branch}).");
    var (fetchCode, _) = Run("git", new[] { "fetch", "origin", branch });
    if (fetchCode != 0 || Git("rev-parse", "HEAD") != Git("rev-parse", $"origin/{branch}"))
        Die($"{branch} is not the same as on origin. Push it (git push origin {branch}) or pull it first.");
    var host = HostOf(config);
    var title = kind == "release" ? $"Release {version}" : $"Hotfix {version}";
    foreach (var target in new[] { main, develop })
    {
        var body = target == main
            ? $"{title}: merge into {main} to go live. After it is merged: `factory tag {version}` on {main}, then deploy the tag."
            : $"{title}: merge the same fixes back into {develop}, so the next version keeps them.";
        var (cli, cliArgs) = host == "gitlab"
            ? ("glab", new[] { "mr", "create", "--source-branch", branch, "--target-branch", target, "--title", $"{title} into {target}", "--description", body, "--yes" })
            : ("gh", new[] { "pr", "create", "--head", branch, "--base", target, "--title", $"{title} into {target}", "--body", body });
        try
        {
            var (code, output) = Run(cli, cliArgs);
            Console.WriteLine(output.Trim());
            if (code != 0) Console.WriteLine($"Could not open the merge request into {target}. Open it by hand: {branch} -> {target}.");
        }
        catch (System.ComponentModel.Win32Exception)
        {
            Console.WriteLine($"{cli} is not installed. Open two merge requests by hand: {branch} -> {main} and {branch} -> {develop}.");
            break;
        }
    }
    Console.WriteLine($"Merge the one into {main} first. Then on {main}: git pull, factory tag {version}. Then merge the one into {develop} and delete {branch}.");
}

// tag <version>: on main, after the release or hotfix merged. Tags v<version> and pushes the tag: the deploy builds from it.
void TagRelease(string version)
{
    var config = LoadJson(ConfigPath, "Run /onboard first.");
    if (!IsGitflow(config)) Die($"tag is a Gitflow step. Set \"branching\": \"gitflow\" in {ConfigPath} first.");
    if (!Regex.IsMatch(version, @"^\d+\.\d+(\.\d+)?$")) Die($"version '{version}' should look like 1.0.0.");
    var main = MainOf(config);
    var tag = "v" + version;
    if (Git("branch", "--show-current") != main) Die($"tags go on '{main}', the live branch. Run `git switch {main}` and `git pull` first.");
    if (Git("status", "--porcelain", "--untracked-files=no") != "") Die("working tree has uncommitted changes.");
    if (OriginBehind(main) is { } msg) Die(msg);
    if (Run("git", new[] { "rev-parse", "--verify", "--quiet", $"refs/tags/{tag}" }).Item1 == 0) Die($"tag {tag} already exists.");
    // The release or hotfix branch must already be merged, or the tag would mark code that never went through it.
    var short2 = string.Join('.', version.Split('.').Take(2));
    var merged = new[] { $"release/{version}", $"release/{short2}", $"hotfix/{version}" }
        .Select(b => $"origin/{b}").Where(r => Run("git", new[] { "rev-parse", "--verify", "--quiet", r }).Item1 == 0).ToList();
    if (merged.Count > 0 && !merged.Any(r => Run("git", new[] { "merge-base", "--is-ancestor", r, "HEAD" }).Item1 == 0))
        Die($"{merged[0]} is not merged into {main} yet. Merge its merge request first, then git pull.");
    Git("tag", "-a", tag, "-m", $"Release {version}");
    var (code, output) = Run("git", new[] { "push", "origin", tag });
    Console.WriteLine(code == 0 ? $"Tagged {main} as {tag} and pushed the tag. Deploy {tag}." : $"Tagged {tag} here, but the push failed: {output.Trim()}\nPush it: git push origin {tag}");
}

// A message if the local branch is behind origin (fetch first; no origin = fine), otherwise null.
string? OriginBehind(string branch)
{
    if (Run("git", new[] { "remote", "get-url", "origin" }).Item1 != 0) return null;
    var (fetchCode, fetchOut) = Run("git", new[] { "fetch", "origin", branch });
    if (fetchCode != 0) return $"could not fetch {branch} from origin: {fetchOut.Trim()}";
    var behind = Git("rev-list", "--count", $"{branch}..origin/{branch}");
    return behind == "0" ? null : $"'{branch}' is {behind} commit(s) behind origin. Run `git pull` first.";
}

// ---------- helpers ----------

double Ratio(int part, int whole) => whole == 0 ? 0 : Math.Round((double)part / whole, 2);

string HostOf(JsonNode config)
{
    var host = Str(config, "host");
    if (host != "") return host;
    var (code, url) = Run("git", new[] { "remote", "get-url", "origin" });
    return code == 0 && url.Contains("gitlab", StringComparison.OrdinalIgnoreCase) ? "gitlab" : "github";
}

// The branch PRs/MRs target: "base" in config, else the branch the feature started from, else main.
// What changed in the shape of the repo on this branch: new projects or solutions, new top-level folders, new packages.
List<string> StructureChanges(string baseRef, string specsFolder, List<string> addedDeps)
{
    var list = new List<string>();
    var newFiles = Git("diff", "--name-only", "--diff-filter=A", $"{baseRef}...HEAD").Split('\n', StringSplitOptions.RemoveEmptyEntries);
    foreach (var f in newFiles.Where(f => Regex.IsMatch(f, @"\.(csproj|fsproj|vbproj|sln|slnx)$|(^|/)package\.json$")))
        list.Add($"new project file {f}");
    var baseTop = Git("ls-tree", "--name-only", baseRef).Split('\n', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
    var specsTop = specsFolder.Split('/')[0];
    foreach (var top in newFiles.Where(f => f.Contains('/')).Select(f => f.Split('/')[0]).Distinct()
        .Where(t => !t.StartsWith(".") && t != specsTop && !baseTop.Contains(t)))
        list.Add($"new folder {top}/");
    foreach (var dep in addedDeps.Where(dep => Run("git", new[] { "grep", "-q", "-F", dep, baseRef, "--", "*.csproj", "package.json", "Directory.Packages.props" }).Item1 != 0))
        list.Add($"new package {dep}");
    return list;
}

string BaseOf(JsonNode config, JsonNode state) =>
    // Gitflow: a fix built on a release/ or hotfix/ branch goes back into that branch, not into develop.
    IsGitflow(config) && Str(state, "base") is { } sb && (sb.StartsWith("release/") || sb.StartsWith("hotfix/")) ? sb
    : IsGitflow(config) ? DevelopOf(config)
    : Str(config, "base") is { Length: > 0 } fromConfig ? fromConfig
    : Str(state, "base") is { Length: > 0 } fromState ? fromState
    : "main";

// A repo folder named in config, such as "docs/specs/", as "docs/specs".
string Folder(JsonNode config, string key, string fallback) =>
    Str(config, key).Replace('\\', '/').Trim('/') is { Length: > 0 } folder ? folder : fallback;

// A path relative to the repo root with forward slashes, however it was typed.
string RepoPath(string path) => Path.GetRelativePath(Directory.GetCurrentDirectory(), Path.GetFullPath(path)).Replace('\\', '/');

// "group/sub/project" from an https or ssh origin URL, for GitLab API calls.
string? ProjectPath()
{
    var (code, output) = Run("git", new[] { "remote", "get-url", "origin" });
    if (code != 0) return null;
    var url = output.Trim();
    var path = url.StartsWith("git@") ? url[(url.IndexOf(':') + 1)..] : new Uri(url).AbsolutePath.TrimStart('/');
    return path.EndsWith(".git") ? path[..^4] : path;
}

// Issues labelled "escaped" (bugs found after merge) created since the date, or null if the host CLI is unavailable.
int? EscapedBugs(JsonNode config, string since)
{
    try
    {
        if (HostOf(config) == "gitlab")
        {
            var project = ProjectPath();
            if (project == null) return null;
            var (code, output) = Run("glab", new[] { "api", $"projects/{Uri.EscapeDataString(project)}/issues?labels=escaped&scope=all&created_after={since}T00:00:00Z&per_page=100" });
            return code == 0 ? JsonNode.Parse(output)?.AsArray().Count : null;
        }
        var (ghCode, ghOutput) = Run("gh", new[] { "issue", "list", "--label", "escaped", "--state", "all", "--search", $"created:>={since}", "--json", "number", "--jq", "length" });
        return ghCode == 0 && int.TryParse(ghOutput.Trim(), out var count) ? count : null;
    }
    catch (System.ComponentModel.Win32Exception)
    {
        return null;
    }
}

// Sums token usage from Claude Code's local session logs for this repo since the build started.
// Logs live in ~/.claude/projects/<repo path with non-alphanumerics as '-'>/**/*.jsonl.
// Returns (null, null) if they cannot be found; the format is Claude Code's, so check it after updates.
(long?, long?) Tokens(DateTimeOffset since)
{
    var home = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
    var dir = Path.Combine(home, "projects", Regex.Replace(Directory.GetCurrentDirectory(), "[^A-Za-z0-9]", "-"));
    if (!Directory.Exists(dir)) return (null, null);
    long total = 0, output = 0;
    foreach (var file in Directory.EnumerateFiles(dir, "*.jsonl", SearchOption.AllDirectories))
    {
        if (File.GetLastWriteTime(file) < since.LocalDateTime) continue;
        foreach (var line in File.ReadLines(file))
        {
            if (!line.Contains("\"usage\"")) continue;
            JsonNode? n;
            try { n = JsonNode.Parse(line); } catch { continue; }
            var ts = n?["timestamp"]?.GetValue<string>();
            if (ts == null || DateTimeOffset.Parse(ts) < since) continue;
            var u = n?["message"]?["usage"];
            if (u == null) continue;
            long Get(string k) => u[k]?.GetValue<long>() ?? 0;
            output += Get("output_tokens");
            total += Get("input_tokens") + Get("output_tokens") + Get("cache_creation_input_tokens") + Get("cache_read_input_tokens");
        }
    }
    return (total, output);
}

// Adds an entry to a list field of a JSON object, creating the list if needed.
void Append(JsonNode node, string key, JsonNode entry)
{
    if (node[key] is not JsonArray list) node[key] = list = new JsonArray();
    list.Add(entry);
}

// Retros whose "## Decision:" line is still empty, oldest first.
List<string> UndecidedRetros() =>
    !Directory.Exists(RetroDir) ? new List<string>()
    : Directory.GetFiles(RetroDir, "*.md").OrderBy(File.GetLastWriteTimeUtc)
        .Where(f => Regex.IsMatch(File.ReadAllText(f), @"^## Decision:\s*$", RegexOptions.Multiline))
        .Select(f => Path.GetFileNameWithoutExtension(f)).ToList();

// Writes the retro: the facts of this build, for the /retro conversation and the start gate.
string WriteRetro(JsonNode state, JsonObject metrics, bool stopped, List<string> unapproved, string? docsWarning, List<(string Kind, string Text)>? signs = null)
{
    Directory.CreateDirectory(RetroDir);
    var feature = Str(state, "feature");
    var tasks = state["tasks"]!.AsArray().Select(t => t!).ToList();
    var md = new StringBuilder();
    md.AppendLine($"# Retro: {feature}").AppendLine();
    md.AppendLine($"Outcome: {(stopped ? $"STOPPED: {Str(state, "stop_reason")}" : "finished, merge request ready")}");
    md.AppendLine($"Date: {DateTimeOffset.Now:yyyy-MM-dd} · Plan: `{Str(state, "plan")}` · Branch: `{Str(state, "branch")}`");
    md.AppendLine($"Numbers: first try {metrics["first_pass_rate"]} · attempts per task {metrics["attempts_per_task"]} · review findings {metrics["review_findings"]} · new problems {metrics["new_problems"]}");
    md.AppendLine().AppendLine("## Tasks").AppendLine().AppendLine("| Task | Status | Attempts | Test first | Minutes | In checks | Longest gap |").AppendLine("|---|---|---|---|---|---|---|");
    foreach (var t in tasks)
    {
        var red = t["red"] == null ? "no" : t["red"]!["skipped"] != null ? $"skipped ({Str(t["red"]!, "skipped")})" : "yes";
        md.AppendLine($"| {Str(t, "id")}: {Str(t, "name")} | {Str(t, "status")} | {t["attempts"]} | {red} | {TaskMinutes(t):0} | {Num(t["check_seconds"]) / 60:0} | {Num(t["max_gap_minutes"]):0} |");
    }
    // A task over an hour: say where the time went, so the retro can fix the right thing.
    var slow = tasks.Where(t => TaskMinutes(t) > 60).ToList();
    if (slow.Count > 0)
    {
        md.AppendLine().AppendLine("## Slow tasks").AppendLine();
        foreach (var t in slow)
        {
            double total = TaskMinutes(t), inChecks = Num(t["check_seconds"]) / 60, gap = Num(t["max_gap_minutes"]);
            var why = inChecks > total / 2
                ? "mostly tests: speed up the check (run only this task's tests in the done-when command, or move slow tests out of the default check)"
                : gap > 30
                    ? "a long gap with no referee call: the implementer was stuck, or the build was waiting (a permission prompt, the laptop asleep)"
                    : "spread over many steps: the task may be too big; split it in /spec";
            md.AppendLine($"- Task {Str(t, "id")}: {total:0} min, {inChecks:0} in checks, longest gap {gap:0} min. Likely {why}.");
        }
    }
    // v0.3.0: questions /retro asks first, with the evidence; a yes is decided as reinvention or design-gap.
    if (signs != null && signs.Count > 0)
    {
        md.AppendLine().AppendLine("## Warning signs").AppendLine();
        foreach (var (kind, text) in signs) md.AppendLine($"- {kind}: {text}");
    }
    md.AppendLine().AppendLine("## Evidence").AppendLine();
    var evidence = 0;
    foreach (var t in tasks)
    {
        if (t["fix"]?.GetValue<bool>() == true)
        {
            md.AppendLine($"- Review of the whole feature found: {Str(t, "finding").Replace("\n", " ")} (fixed in task {Str(t, "id")}: {Str(t, "status")}). Which task or plan line should have caught it?");
            evidence++;
        }
        foreach (var r in t["review_log"]?.AsArray() ?? new JsonArray())
        {
            md.AppendLine($"- Task {Str(t, "id")} review failed (attempt {r!["attempt"]}): {Str(r, "findings")}");
            evidence++;
        }
        foreach (var c in t["check_log"]?.AsArray() ?? new JsonArray())
        {
            var problems = c!["problems"]?.AsArray().Select(p => p!.GetValue<string>()).ToList() ?? new List<string>();
            md.AppendLine($"- Task {Str(t, "id")} check failed (attempt {c["attempt"]}, {Str(c, "failed")}){(problems.Count > 0 ? ": " + string.Join(" | ", problems) : "")}");
            evidence++;
        }
    }
    foreach (var f in state["flaky"]?.AsArray() ?? new JsonArray())
    {
        md.AppendLine($"- Flaky test ({(f!["task"] == null ? "full check at finish" : $"task {Str(f, "task")}")}): {Str(f, "test")} failed, then passed when re-run alone. Fix it (fake time, no shared state) before it hides a real bug.");
        evidence++;
    }
    foreach (var t in tasks.Where(t => t["tests_changed_after_red"]?.GetValue<bool>() == true))
    {
        md.AppendLine($"- Task {Str(t, "id")}: its test files changed after red. Was the test wrong (a spec-gap), or was it bent to the code?");
        evidence++;
    }
    if (state["final_repairs"]?.GetValue<int>() > 0)
    {
        md.AppendLine("- The full check at the end found new problems; a repair try fixed them. Which task should have caught it?");
        evidence++;
    }
    if (unapproved.Count > 0) { md.AppendLine($"- Dependencies not in the plan: {string.Join(", ", unapproved)}"); evidence++; }
    if (docsWarning != null) { md.AppendLine($"- {docsWarning}"); evidence++; }
    if (evidence == 0) md.AppendLine("- Nothing failed.");
    var notes = state["notes"]?.AsArray().Select(n => n!.GetValue<string>()).ToList() ?? new List<string>();
    if (notes.Count > 0)
    {
        md.AppendLine().AppendLine("## Notes for the next spec").AppendLine();
        foreach (var n in notes) md.AppendLine("- " + n.Replace("\r", "").Replace("\n", "\n  "));
    }
    md.AppendLine().AppendLine("## Buckets").AppendLine();
    md.AppendLine("<one line per problem: spec-gap | context-gap | model-slip | design-gap | reinvention, and why (filled in with /retro)>");
    md.AppendLine().AppendLine("## Decision:");
    var path = Path.Combine(RetroDir, feature + ".md");
    File.WriteAllText(path, md.ToString());
    return path;
}

// Checks on the approved plan that catch the gaps which cost attempts later (ADR-016). Plain text rules, no AI.
List<string> PlanProblems(string text, JsonNode? config = null)
{
    var problems = new List<string>();
    var lines = text.Replace("\r\n", "\n").Split('\n');

    // 1. Since v0.2.0 the gap checklist is answered once for the whole feature ("## Gap checklist", each case that
    // applies names the task that tests it). Plans written before keep one checklist and Tricky scenario per task.
    var taskHeads = Regex.Matches(text, @"^###\s*Task\s+(\d+)\s*:.*$", RegexOptions.Multiline).ToList();
    var featureGaps = Regex.Match(text, @"^##\s*Gap checklist\s*$(.*?)(?=^## |\z)", RegexOptions.Multiline | RegexOptions.Singleline);
    var sections = new Dictionary<string, string>();
    for (var i = 0; i < taskHeads.Count; i++)
    {
        var start = taskHeads[i].Index;
        var nextTask = i + 1 < taskHeads.Count ? taskHeads[i + 1].Index : text.Length;
        var bodyStart = start + taskHeads[i].Length;
        var nextSection = Regex.Match(text[bodyStart..], @"^## ", RegexOptions.Multiline);
        var end = nextSection.Success ? Math.Min(nextTask, bodyStart + nextSection.Index) : nextTask;
        var section = text[start..end];
        sections[taskHeads[i].Groups[1].Value] = section;
        if (featureGaps.Success) { problems.AddRange(InputTableProblems(taskHeads[i].Groups[1].Value, section)); continue; }
        if (!Regex.IsMatch(section, @"Scenario:\s*Tricky\b", RegexOptions.IgnoreCase)
            && !Regex.IsMatch(section, @"Tricky inputs:\s*none\s*\(.+\)", RegexOptions.IgnoreCase))
            problems.Add($"Task {taskHeads[i].Groups[1].Value} has no \"Scenario: Tricky ...\" and no \"Tricky inputs: none (reason)\" line.");
        problems.AddRange(GapChecklistProblems(taskHeads[i].Groups[1].Value, section));
        problems.AddRange(InputTableProblems(taskHeads[i].Groups[1].Value, section));
    }
    if (featureGaps.Success) problems.AddRange(FeatureGapProblems(featureGaps.Groups[1].Value, sections));

    // 1a. Nothing is left open: /spec marks an unanswered question NEEDS DECISION, and the build never guesses it.
    var open = Regex.Matches(text, @"NEEDS DECISION").Count;
    if (open > 0)
        problems.Add($"The plan still has {open} NEEDS DECISION mark(s). Answer each one in /spec (or move it to Out of scope) and approve again.");

    // 1b. The end-to-end check belongs to a task, so it gets a test instead of being left to /verify.
    var e2e = Regex.Match(text, @"^##\s*End-to-end check\s*$(.*?)(?=^## |\z)", RegexOptions.Multiline | RegexOptions.Singleline);
    if (e2e.Success && !Regex.IsMatch(e2e.Groups[1].Value.Trim(), @"^none\b", RegexOptions.IgnoreCase)
        && !Regex.IsMatch(text, @"Scenario:\s*End-to-end\b", RegexOptions.IgnoreCase))
        problems.Add("No task owns the end-to-end check. Add it to a task as \"Scenario: End-to-end: ...\" so it gets a test (or write \"none (reason)\" under the section).");

    // 2. The plan says how it differs from what exists today (or that it does not).
    if (!Regex.IsMatch(text, @"^##\s*Differences from existing behaviou?r", RegexOptions.Multiline | RegexOptions.IgnoreCase))
        problems.Add("No \"## Differences from existing behaviour\" section (write \"none\" if there are none).");

    // 3. A glossary with at least one term, so the plan's words mean one thing.
    var glossary = Regex.Match(text, @"^##\s*Glossary\s*$(.*?)(?=^## |\z)", RegexOptions.Multiline | RegexOptions.Singleline);
    if (!glossary.Success || !Regex.IsMatch(glossary.Groups[1].Value, @"^\|(?!\s*-)(?!\s*Term\s*\|).+\|.+\|", RegexOptions.Multiline))
        problems.Add("No \"## Glossary\" table with at least one term.");

    // 4. Every file (name.ext) or folder (ending in /) the plan mentions exists, is listed in a task's Files line (the build makes it), or is marked (new).
    var taskFiles = lines.Where(l => Regex.IsMatch(l, @"\*\*Files:\*\*|^\s*-?\s*Files:", RegexOptions.IgnoreCase))
        .SelectMany(l => Regex.Matches(l, "`([^`]+)`").Select(m => m.Groups[1].Value)).ToHashSet();
    var pathLike = new Regex(@"`([^`\s<>*:]+/|[^`\s<>*:]*\.(?:cs|csproj|sln|slnx|props|targets|md|json|ps1|cmd|sh|xml|xaml|axaml|yml|yaml|config|txt|ts|js|py|go|html|css))`", RegexOptions.IgnoreCase);
    var missing = new List<string>();
    var designName = config == null ? "" : Path.GetFileName(Str(config, "design").Replace('\\', '/'));
    var taskFileNames = taskFiles.Select(f => Path.GetFileName(f.TrimEnd('/'))).ToHashSet(StringComparer.OrdinalIgnoreCase);
    foreach (var line in lines)
    {
        if (line.Contains("(new)", StringComparison.OrdinalIgnoreCase)) continue;
        foreach (Match m in pathLike.Matches(line))
        {
            // A lone `name/` is as often a branch (`harness/`, `feat/`) as a folder: only paths with a folder in them
            // (`docs/drafts/`) or a file extension are checked.
            if (m.Groups[1].Value.EndsWith('/') && m.Groups[1].Value.TrimEnd('/').IndexOf('/') < 0) continue;
            var p = m.Groups[1].Value.TrimEnd('/', '.', ',');
            if (taskFiles.Contains(m.Groups[1].Value) || File.Exists(p) || Directory.Exists(p) || missing.Contains(p)) continue;
            // v0.3.2: the design file lives where config "design" says (often outside the repo, e.g. Downloads), and a
            // bare file name is fine when a task's Files line already gives its full path.
            if (designName != "" && string.Equals(Path.GetFileName(p.Replace('\\', '/')), designName, StringComparison.OrdinalIgnoreCase)) continue;
            if (p.IndexOf('/') < 0 && p.IndexOf('\\') < 0 && taskFileNames.Contains(p)) continue;
            missing.Add(p);
        }
    }
    foreach (var p in missing)
        problems.Add($"The plan mentions {p}, which does not exist. Create it, add it to a task's Files line, or mark the line (new).");

    // 5. Look before building (v0.3.0): with "references" or "design" in config, every task says what it reuses
    // (a library feature, with its docs link, or "build new because ...") and, with "design", which design it follows.
    if (config != null)
    {
        var wantReuse = config["references"] != null || config["design"] != null;
        var wantDesign = Str(config, "design") != "";
        foreach (var (id, section) in sections)
        {
            var reuse = TaskLine(section, "Reuse");
            if (wantReuse && (reuse == null || reuse == "" || reuse.StartsWith("<")))
                problems.Add($"Task {id} has no \"**Reuse:**\" line. Write what it reuses (for example a library call and its docs link), or \"build new because <reason>\".");
            if (!wantDesign) continue;
            var design = TaskLine(section, "Design");
            if (design == null || design == "" || design.StartsWith("<"))
                problems.Add($"Task {id} has no \"**Design:**\" line. Name the design file and its date, or write \"n/a (<reason>)\" for a task with no screen.");
            else if (Regex.IsMatch(design, @"^n/?a\b", RegexOptions.IgnoreCase) && UiFiles(section).Count > 0)
                problems.Add($"Task {id} changes screen files ({string.Join(", ", UiFiles(section).Take(3))}) but its Design line is n/a. Name the part of the design it follows.");
            else if (Regex.IsMatch(design, @"^n/?a\s*$", RegexOptions.IgnoreCase))
                problems.Add($"Task {id}: \"Design: n/a\" needs a reason, for example \"n/a (no screen)\".");
        }
    }
    return problems;
}

// The text after "**Name:**" (or "Name:" at the start of a list line) in a task, or null when the task has none.
string? TaskLine(string section, string name)
{
    var m = Regex.Match(section, $@"^\s*-?\s*(?:\*\*{name}:\*\*|{name}:)[ \t]*(.*)$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
    return m.Success ? m.Groups[1].Value.Trim() : null;
}

// Screen files a task names in its Files line: views, markup and styles.
List<string> UiFiles(string section)
{
    var files = Regex.Match(section, @"\*\*Files:\*\*(.*)").Groups[1].Value;
    return Regex.Matches(files, @"`([^`]+)`").Select(m => m.Groups[1].Value)
        .Where(f => Regex.IsMatch(f, @"\.(axaml|xaml|razor|cshtml|html|css|scss|tsx|jsx|vue|svelte)$", RegexOptions.IgnoreCase)).ToList();
}

// A task that parses, masks or checks text gets an exact input -> output table: a few loose scenarios let
// reviewers find the next leak one attempt at a time (retro 002, log masking).
List<string> InputTableProblems(string id, string section) =>
    Regex.IsMatch(section, TextTaskWords, RegexOptions.IgnoreCase)
    && InputTableRows(section) < MinInputRows
    && !Regex.IsMatch(section, @"Input table:\s*none\s*\(.+\)", RegexOptions.IgnoreCase)
        ? new List<string> { $"Task {id} parses or transforms text but has no input -> output table with at least {MinInputRows} rows (| Input | Output |), and no \"Input table: none (reason)\" line." }
        : new List<string>();

// The feature's one gap checklist (v0.2.0): | Case | What happens | Task |. Every case is answered or "n/a (reason)";
// each case that applies names the task whose Tricky scenario tests it, and that task has one Tricky scenario per case.
List<string> FeatureGapProblems(string table, Dictionary<string, string> sections)
{
    var problems = new List<string>();
    var rows = table.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith('|'))
        .Select(l => l.Trim('|').Split('|').Select(c => c.Trim()).ToArray()).Where(c => c.Length >= 2).ToList();
    var perTask = new Dictionary<string, int>();
    foreach (var gap in GapCases)
    {
        var row = rows.FirstOrDefault(c => c[0].StartsWith(gap, StringComparison.OrdinalIgnoreCase));
        if (row == null) { problems.Add($"Gap checklist has no row for \"{gap}\"."); continue; }
        var answer = row[1];
        if (answer == "" || Regex.IsMatch(answer, @"^<.*>$") || answer.Contains("NEEDS DECISION"))
            problems.Add($"Gap checklist: \"{gap}\" has no answer. Say what happens, or \"n/a (reason)\".");
        else if (Regex.IsMatch(answer, @"^n/?a\b", RegexOptions.IgnoreCase))
        {
            if (!Regex.IsMatch(answer, @"\(.+\)")) problems.Add($"Gap checklist: \"{gap}\" is n/a without a reason. Write \"n/a (reason)\".");
        }
        else
        {
            var ids = row.Length >= 3 ? Regex.Matches(row[2], @"\d+").Select(m => m.Value).ToList() : new List<string>();
            if (ids.Count == 0) { problems.Add($"Gap checklist: \"{gap}\" applies but names no task (the Task column, for example \"Task 2\")."); continue; }
            foreach (var id in ids)
            {
                if (!sections.ContainsKey(id)) problems.Add($"Gap checklist: \"{gap}\" names Task {id}, which the plan does not have.");
                else perTask[id] = perTask.GetValueOrDefault(id) + 1;
            }
            if (gap == "Typed input" && ids.All(id => sections.ContainsKey(id) && InputTableRows(sections[id]) < MinInputRows
                && !Regex.IsMatch(sections[id], @"Input table:\s*none\s*\(.+\)", RegexOptions.IgnoreCase)))
                problems.Add($"Gap checklist: \"Typed input\" applies, but Task {string.Join(", ", ids)} has no input -> output table with at least {MinInputRows} rows (| Input | Output |).");
        }
    }
    foreach (var (id, count) in perTask)
    {
        var tricky = Regex.Matches(sections[id], @"Scenario:\s*Tricky\b", RegexOptions.IgnoreCase).Count;
        if (count > tricky)
            problems.Add($"Task {id}: the gap checklist gives it {count} case(s) but it has only {tricky} \"Scenario: Tricky\" line(s). Give each case its own Tricky scenario, so it gets a test.");
    }
    return problems;
}

// Every task answers each gap case: what happens, or "n/a (reason)". Each case that applies needs its own
// Tricky scenario, so it gets a test. A task with nothing to go wrong (docs only) says "Gap checklist: none (reason)".
List<string> GapChecklistProblems(string id, string section)
{
    var problems = new List<string>();
    if (Regex.IsMatch(section, @"Gap checklist:\s*none\s*\(.+\)", RegexOptions.IgnoreCase)) return problems;
    var rows = section.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith('|'))
        .Select(l => l.Trim('|').Split('|').Select(c => c.Trim()).ToArray()).Where(c => c.Length >= 2).ToList();
    var missing = new List<string>();
    var applies = 0;
    foreach (var gap in GapCases)
    {
        var row = rows.FirstOrDefault(c => c[0].StartsWith(gap, StringComparison.OrdinalIgnoreCase));
        if (row == null) { missing.Add(gap); continue; }
        var answer = row[1];
        if (answer == "" || Regex.IsMatch(answer, @"^<.*>$") || answer.Contains("NEEDS DECISION"))
            problems.Add($"Task {id} gap checklist: \"{gap}\" has no answer. Say what happens, or \"n/a (reason)\".");
        else if (Regex.IsMatch(answer, @"^n/?a\b", RegexOptions.IgnoreCase))
        {
            if (!Regex.IsMatch(answer, @"\(.+\)")) problems.Add($"Task {id} gap checklist: \"{gap}\" is n/a without a reason. Write \"n/a (reason)\".");
        }
        else
        {
            applies++;
            if (gap == "Typed input" && InputTableRows(section) < MinInputRows && !Regex.IsMatch(section, @"Input table:\s*none\s*\(.+\)", RegexOptions.IgnoreCase))
                problems.Add($"Task {id} takes typed input but has no input -> output table with at least {MinInputRows} rows (| Input | Output |).");
        }
    }
    if (missing.Count == GapCases.Length)
        problems.Add($"Task {id} has no gap checklist (| Case | What happens | with rows {string.Join(", ", GapCases)}), and no \"Gap checklist: none (reason)\" line.");
    else if (missing.Count > 0)
        problems.Add($"Task {id} gap checklist has no row for: {string.Join(", ", missing)}.");
    var tricky = Regex.Matches(section, @"Scenario:\s*Tricky\b", RegexOptions.IgnoreCase).Count;
    if (applies > tricky)
        problems.Add($"Task {id}: {applies} gap-checklist case(s) apply but there are only {tricky} \"Scenario: Tricky\" line(s). Give each case that applies its own Tricky scenario, so it gets a test.");
    return problems;
}

// Rows of a markdown table whose header has an Input and an Output column (the separator row is not counted).
int InputTableRows(string section)
{
    var rows = 0;
    var inTable = false;
    foreach (var raw in section.Replace("\r\n", "\n").Split('\n'))
    {
        var line = raw.Trim();
        if (!line.StartsWith('|')) { inTable = false; continue; }
        if (Regex.IsMatch(line, @"^\|\s*Input\b.*\|\s*(Expected\s+)?Output\b", RegexOptions.IgnoreCase)) { inTable = true; continue; }
        if (inTable && !Regex.IsMatch(line, @"^\|[\s:|-]+\|$")) rows++;
    }
    return rows;
}

string Now() => DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:sszzz");

string Str(JsonNode node, string key) => node[key]?.GetValue<string>() ?? "";

string? Option(string name)
{
    var i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}

void Usage()
{
    Console.Error.WriteLine("usage: factory start <plan> | fix \"finding\" | fix --file <path> | design | red <task> --test \"cmd\" | red <task> --skip \"reason\" | check <task> [--test \"cmd\"] | review <task> --pass | review <task> --fail \"findings\" | commit <task> [-m \"msg\"] | status | task <task> | route <task> | stop \"reason\" | finish | open-pr [--dry-run] | final-check | decide --bucket <b> --change \"what\" --metric <m> [--where w] | decide --none \"reason\" | note \"finding for the next spec\" | note --file <path> | note - (stdin) | propose --file <path> | proposals [--count] | proposal <N> --accept | proposal <N> --reject \"reason\" | report [--days N] [--html] | next-number [name] | release start|finish <version> | hotfix start|finish <version> | tag <version>");
    Environment.Exit(1);
}

void Die(string msg, int code = 1)
{
    Console.Error.WriteLine($"factory: {msg}");
    Environment.Exit(code);
}

void Stop(JsonNode state, string msg)
{
    state["status"] = "stopped";
    state["stop_reason"] = msg;
    Save(state);
    Console.WriteLine($"STOP: {msg}");
    Console.WriteLine("Hand this back to the user. Work is kept on the branch.");
    Environment.Exit(2);
}

JsonNode LoadJson(string path, string hint)
{
    if (!File.Exists(path)) Die($"{path} not found. {hint}");
    return JsonNode.Parse(File.ReadAllText(path))!;
}

void Save(JsonNode state) =>
    File.WriteAllText(StatePath, state.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");

string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

string FileHash(string path) => Hash(File.ReadAllBytes(path));

bool PlanUnchanged(JsonNode state) =>
    File.Exists(Str(state, "plan")) && FileHash(Str(state, "plan")) == Str(state, "plan_hash");

JsonNode FindTask(JsonNode state, string id)
{
    var tasks = state["tasks"]!.AsArray();
    var task = tasks.FirstOrDefault(t => Str(t!, "id") == id);
    if (task == null) Die($"no task {id} in the plan. Tasks: {string.Join(", ", tasks.Select(t => Str(t!, "id")))}");
    return task!;
}

// Hash of every uncommitted change, so commit can tell if files moved after check.
string TreeFingerprint()
{
    using var ms = new MemoryStream();
    void Add(byte[] b) => ms.Write(b, 0, b.Length);
    Add(Encoding.UTF8.GetBytes(Git("diff", "HEAD", "--binary")));
    var untracked = Git("ls-files", "--others", "--exclude-standard")
        .Split('\n', StringSplitOptions.RemoveEmptyEntries).OrderBy(f => f, StringComparer.Ordinal);
    foreach (var f in untracked)
    {
        if (f.StartsWith(".factory/")) continue;
        Add(Encoding.UTF8.GetBytes(f));
        if (File.Exists(f)) Add(File.ReadAllBytes(f));
    }
    return Hash(ms.ToArray());
}

// Lines that look like errors or failures, with numbers replaced by N.
// v1 heuristic for "new compared to the baseline": a line is new if it is not in the baseline.
HashSet<string> ProblemLines(string text)
{
    var pattern = new Regex("(error|fail|failed|failure|exception)", RegexOptions.IgnoreCase);
    return text.Split('\n')
        .Where(l => pattern.IsMatch(l))
        .Select(l => Regex.Replace(l.Trim(), @"\d+", "N"))
        .ToHashSet();
}

string Git(params string[] gitArgs)
{
    var (code, output) = Run("git", gitArgs);
    if (code != 0 && gitArgs[0] is not ("diff" or "ls-files"))
        Die($"git {string.Join(' ', gitArgs)} failed: {output.Trim()}");
    return output.Trim();
}

// Attempts of a task that ran on a model (from "factory route"); tasks routed before v0.1.18 count nowhere.
int AttemptsOn(JsonNode task, string model) =>
    (task["routes"] as JsonObject)?.Count(r => int.Parse(r.Key) <= task["attempts"]!.GetValue<int>()
        && (r.Value?.GetValue<string>() ?? "").Contains(model, StringComparison.OrdinalIgnoreCase)) ?? 0;

// First-pass rate of the tasks whose first attempt ran on a model; null when none did.
JsonNode? FirstPassOn(List<JsonNode> tried, string model)
{
    var started = tried.Where(t => ((t["routes"] as JsonObject)?["1"]?.GetValue<string>() ?? "").Contains(model, StringComparison.OrdinalIgnoreCase)).ToList();
    return started.Count == 0 ? null : JsonValue.Create(Ratio(started.Count(t => Str(t, "status") == "committed" && t["attempts"]!.GetValue<int>() == 1), started.Count));
}

// Counts per "model effort" setting (only settings that name an effort, so builds before v0.1.28 give an empty
// object). With passed: the share of the tasks that started on each setting that passed; without: the tries.
JsonObject BySetting(List<JsonNode> tried, Func<JsonNode, IEnumerable<string>> settings, Func<JsonNode, bool>? passed)
{
    var result = new JsonObject();
    var groups = tried.SelectMany(t => settings(t).Where(s => s.Contains(' ')).Select(s => (Setting: s, Task: t)))
        .GroupBy(x => x.Setting).OrderBy(g => g.Key);
    foreach (var g in groups)
        result[g.Key] = passed == null ? JsonValue.Create(g.Count()) : JsonValue.Create(Ratio(g.Count(x => passed(x.Task)), g.Count()));
    return result;
}

// Stashes the files a stopped build changed but never committed (not .factory/, not files left out at start).
// Returns the stash message, or null when there was nothing to save.
string? StashLeftovers(JsonNode state)
{
    var leftOut = (state["left_out"]?.AsArray() ?? new JsonArray()).Select(n => n!.GetValue<string>()).ToHashSet();
    var files = Git("diff", "--name-only", "HEAD").Split('\n', StringSplitOptions.RemoveEmptyEntries)
        .Concat(Git("ls-files", "--others", "--exclude-standard").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        // Git's stderr is mixed into this output: drop its warnings (for example "LF will be replaced by CRLF").
        .Select(f => f.Trim()).Where(f => f != "" && !f.StartsWith("warning:") && !f.StartsWith(".factory/") && !leftOut.Contains(f))
        .Distinct().ToList();
    if (files.Count == 0) return null;
    var tasks = state["tasks"]!.AsArray().Select(t => t!).ToList();
    var task = tasks.FirstOrDefault(t => Str(t, "status") != "committed" && t["attempts"]!.GetValue<int>() > 0)
        ?? tasks.FirstOrDefault(t => Str(t, "status") != "committed");
    var msg = task == null
        ? $"{Str(state, "feature")} unfinished work"
        : $"{Str(state, "feature")} task {Str(task, "id")}" + (task["attempts"]!.GetValue<int>() > 0 ? $" attempt {task["attempts"]}" : "");
    var (code, output) = Run("git", new[] { "stash", "push", "--include-untracked", "-m", msg, "--" }.Concat(files));
    if (code != 0)
    {
        Console.WriteLine($"Could not stash the unfinished work ({output.Trim()}). Commit or stash it yourself before the next build.");
        return null;
    }
    return msg;
}

// Fixes spacing and line endings of the .cs files this task changed, so a CRLF file never fails a check.
// Off with "format": false in .factory/config.json. Only whitespace: it never changes what the code does.
void FormatChangedFiles(JsonNode config, JsonNode state)
{
    if (config["format"] is JsonValue v && v.GetValueKind() == JsonValueKind.False) return;
    var leftOut = (state["left_out"]?.AsArray() ?? new JsonArray()).Select(n => n!.GetValue<string>()).ToHashSet();
    var files = Git("diff", "--name-only", "HEAD").Split('\n', StringSplitOptions.RemoveEmptyEntries)
        .Concat(Git("ls-files", "--others", "--exclude-standard").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        .Select(f => f.Trim()).Where(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && File.Exists(f) && !leftOut.Contains(f))
        .Distinct().ToList();
    if (files.Count == 0) return;
    try
    {
        var (code, _) = Run("dotnet", new[] { "format", "whitespace", "--folder", "--include" }.Concat(files));
        Console.WriteLine(code == 0
            ? $"Formatted {files.Count} changed .cs file(s) (spacing and line endings) before the check."
            : "Note: formatting the changed files failed; the check runs anyway.");
    }
    catch (System.ComponentModel.Win32Exception) { } // no dotnet on this machine: nothing to format with
}

// The files this task changed and has not committed yet (tracked changes plus new files), as repo paths.
HashSet<string> ChangedFiles(JsonNode state)
{
    var leftOut = (state["left_out"]?.AsArray() ?? new JsonArray()).Select(n => n!.GetValue<string>()).ToHashSet();
    return Git("diff", "--name-only", "HEAD").Split('\n', StringSplitOptions.RemoveEmptyEntries)
        .Concat(Git("ls-files", "--others", "--exclude-standard").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        .Select(f => f.Trim()).Where(f => f != "" && !f.StartsWith("warning:") && !f.StartsWith(".factory/") && !leftOut.Contains(f))
        .ToHashSet();
}

// Every .csproj in the repo (tracked or new), with its folder and the projects it references.
Dictionary<string, (string Dir, HashSet<string> Refs, bool IsTest)> Projects()
{
    var files = Git("ls-files", "--cached", "--others", "--exclude-standard", "--", "*.csproj")
        .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(f => f.Trim())
        .Where(f => f.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) && File.Exists(f)).Distinct();
    var result = new Dictionary<string, (string, HashSet<string>, bool)>(StringComparer.OrdinalIgnoreCase);
    foreach (var proj in files)
    {
        var text = File.ReadAllText(proj);
        var dir = Path.GetDirectoryName(proj)!.Replace('\\', '/');
        var refs = Regex.Matches(text, @"<ProjectReference\s+Include=""([^""]+)""")
            .Select(m => RepoPath(Path.Combine(dir == "" ? "." : dir, m.Groups[1].Value.Replace('\\', '/'))))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var isTest = Regex.IsMatch(text, @"Microsoft\.NET\.Test\.Sdk|<IsTestProject>\s*true", RegexOptions.IgnoreCase)
            || Regex.IsMatch(Path.GetFileName(proj), @"\.Tests?\.csproj$", RegexOptions.IgnoreCase);
        result[proj] = (dir, refs, isTest);
    }
    return result;
}

// The project that owns a file: the one whose folder is the longest prefix of its path, or null (a repo-wide file).
string? OwnerProject(string file, Dictionary<string, (string Dir, HashSet<string> Refs, bool IsTest)> projects) =>
    projects.Where(p => p.Value.Dir == "" || file.StartsWith(p.Value.Dir + "/", StringComparison.OrdinalIgnoreCase))
        .OrderByDescending(p => p.Value.Dir.Length).Select(p => p.Key).FirstOrDefault();

// Re-runs each failed .NET test once, alone, when the failure is in a test file outside `changed`. Returns the
// tests when all of them pass this time (flaky), otherwise null: a real failure, or more than MaxFlakyTests failed,
// or a failed test could not be matched to one file and project.
List<string>? FlakyRerun(string output, HashSet<string> changed)
{
    const int MaxFlakyTests = 3; // more failures than this at once is not timing noise
    var names = Regex.Matches(output, @"^\s*Failed\s+(?<n>[A-Za-z_][\w.]*)(?:\(.*?\))?\s+\[", RegexOptions.Multiline)
        .Select(m => m.Groups["n"].Value).Distinct().ToList();
    if (names.Count == 0 || names.Count > MaxFlakyTests) return null;
    var projects = Projects();
    var csFiles = Git("ls-files", "--", "*.cs").Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(f => f.Trim()).Where(File.Exists).ToList();
    var runs = new List<(string Name, string Project)>();
    foreach (var name in names)
    {
        var parts = name.Split('.');
        if (parts.Length < 3) return null;
        var cls = new Regex($@"\bclass\s+{Regex.Escape(parts[^2])}\b");
        var files = csFiles.Where(f => cls.IsMatch(File.ReadAllText(f))).ToList();
        var owners = files.Select(f => OwnerProject(f, projects)).Distinct().ToList();
        if (files.Count == 0 || owners.Count != 1 || owners[0] == null || !projects[owners[0]!].IsTest) return null;
        if (files.Any(changed.Contains)) return null; // the task changed this test's file: its failure is the task's
        runs.Add((name, owners[0]!));
    }
    foreach (var (name, project) in runs)
    {
        Console.WriteLine($"Re-running {name} alone (it failed in a file this work did not change).");
        var (rc, rout) = Run("dotnet", new[] { "test", project, "--no-build", "--filter", $"FullyQualifiedName={name}" });
        // "No test matches" also exits 0: only a run that passed at least one test and failed none counts.
        if (rc != 0 || !Regex.IsMatch(rout, @"Passed!\s+-\s+Failed:\s+0,\s+Passed:\s+[1-9]")) return null;
    }
    return runs.Select(r => r.Name).ToList();
}

// Keeps flaky tests on the build (for the retro and metrics) and in the shared loop folder (across builds).
void RecordFlaky(JsonNode state, JsonNode? task, List<string> tests)
{
    Directory.CreateDirectory(LoopDir);
    foreach (var test in tests)
    {
        var entry = new JsonObject { ["test"] = test, ["task"] = task == null ? null : Str(task, "id"), ["at"] = Now() };
        Append(state, "flaky", entry);
        File.AppendAllText(Path.Combine(LoopDir, "flaky.jsonl"),
            new JsonObject { ["feature"] = Str(state, "feature"), ["test"] = test, ["at"] = Now() }.ToJsonString() + "\n");
    }
    Save(state);
}

// How many tests a test run reported, or null when its output shows no count (not a test run, or a build error).
// dotnet test (VSTest) prints "Total: N" per project, or "No test matches the given testcase filter" and exits 0;
// Microsoft.Testing.Platform prints "total: N"; older runners print "Total tests: N".
int? TestsRun(string output)
{
    if (Regex.IsMatch(output, @"No test matches the given testcase filter|No test is available in|Zero tests ran", RegexOptions.IgnoreCase)
        && !Regex.IsMatch(output, @"\btotal(?: tests)?:\s*[1-9]", RegexOptions.IgnoreCase))
        return 0;
    var counts = Regex.Matches(output, @"\btotal(?: tests)?:\s*(\d+)", RegexOptions.IgnoreCase).Select(m => int.Parse(m.Groups[1].Value)).ToList();
    return counts.Count == 0 ? null : counts.Sum();
}

// The test files changed in the folder right now (new or edited, not committed): files in a test project, or named
// like a test file. Red records them, so check can tell when they changed afterwards.
List<string> TestFilesNow(JsonNode state)
{
    var testDirs = Projects().Where(p => p.Value.IsTest && p.Value.Dir != "").Select(p => p.Value.Dir + "/").ToList();
    return ChangedFiles(state)
        .Where(f => testDirs.Any(d => f.StartsWith(d, StringComparison.OrdinalIgnoreCase))
            || Regex.IsMatch(f, @"(^|/)tests?/|Tests?\.cs$|\.(test|spec)\.\w+$", RegexOptions.IgnoreCase))
        .OrderBy(f => f, StringComparer.Ordinal).ToList();
}

// One hash over the names and contents of these files (a deleted file counts as its name only).
string FilesHash(IEnumerable<string> files)
{
    using var ms = new MemoryStream();
    foreach (var f in files)
    {
        var name = Encoding.UTF8.GetBytes(f + "\n");
        ms.Write(name, 0, name.Length);
        if (File.Exists(f)) { var b = File.ReadAllBytes(f); ms.Write(b, 0, b.Length); }
    }
    return Hash(ms.ToArray());
}

// Names the kind of failure when it is only mechanical (no test failed), otherwise null.
string? MechanicalFailure(string output)
{
    if (Regex.IsMatch(output, @"Failed!\s+-\s+Failed:|\[FAIL\]|^\s*Failed\s+\S+\s+\[", RegexOptions.Multiline)) return null;
    if (Regex.IsMatch(output, @"\berror SLOWTEST\b")) return "slow test";
    if (Regex.IsMatch(output, @"\berror NOTESTS\b")) return "no tests ran";
    if (Regex.IsMatch(output, @"being used by another process|\bMSB302[1-7]\b", RegexOptions.IgnoreCase)) return "locked file";
    if (Regex.IsMatch(output, @"\berror (CS|MSB|NETSDK)\d{4}\b")) return "build";
    if (Regex.IsMatch(output, @"\berror (WHITESPACE|ENDOFLINE|FINALNEWLINE|CHARSET|IDE0055)\b")) return "format";
    return null;
}

(int, string) Shell(string command)
{
    // A dotnet command runs without a shell, so a '|' in "dotnet test --filter A|B" reaches dotnet
    // instead of being read as a pipe by cmd.exe or sh (it stopped builds 035, 053 and 055).
    var direct = DirectDotnet(command);
    if (direct != null) return Run(direct[0], direct.Skip(1));

    if (!OperatingSystem.IsWindows()) return Run("/bin/sh", new[] { "-c", command });

    // cmd.exe cannot run a PowerShell script such as "./scripts/verify.ps1", so run .ps1 checks with PowerShell.
    var script = Regex.Match(command, @"^\s*""?(?<path>[^""\s]+\.ps1)""?(?<rest>.*)$", RegexOptions.IgnoreCase);
    if (!script.Success) return Run("cmd.exe", new[] { "/c", command });

    var psArgs = new List<string> { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script.Groups["path"].Value };
    psArgs.AddRange(script.Groups["rest"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    return Run("powershell.exe", psArgs);
}

// Splits a command that starts with dotnet into its arguments, honouring double quotes, or returns
// null when it needs a shell: another program first, or &, ;, < or > outside quotes.
List<string>? DirectDotnet(string command)
{
    var parts = new List<string>();
    var current = new StringBuilder();
    bool quoted = false, inToken = false;
    foreach (var c in command)
    {
        if (c == '"') { quoted = !quoted; inToken = true; continue; }
        if (!quoted && "&;<>".Contains(c)) return null;
        if (!quoted && char.IsWhiteSpace(c))
        {
            if (inToken) { parts.Add(current.ToString()); current.Clear(); inToken = false; }
            continue;
        }
        current.Append(c);
        inToken = true;
    }
    if (quoted) return null;
    if (inToken) parts.Add(current.ToString());
    if (parts.Count == 0) return null;
    var program = parts[0];
    return program.Equals("dotnet", StringComparison.OrdinalIgnoreCase)
        || program.Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase) ? parts : null;
}

(int, string) Run(string file, IEnumerable<string> argList, Dictionary<string, string>? env = null)
{
    var psi = new ProcessStartInfo(file)
    {
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
    };
    foreach (var a in argList) psi.ArgumentList.Add(a);
    if (env != null) foreach (var (k, v) in env) psi.Environment[k] = v;
    using var p = Process.Start(psi)!;
    var stdout = p.StandardOutput.ReadToEndAsync();
    var stderr = p.StandardError.ReadToEndAsync();
    p.WaitForExit();
    return (p.ExitCode, stdout.Result + stderr.Result);
}
