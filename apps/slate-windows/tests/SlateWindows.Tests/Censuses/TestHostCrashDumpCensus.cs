// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

// #1826: a test process that fails fast leaves a dump the run uploads.
//
// On 2026-11-11, main's app job (run 42932655320, attempt 2) passed all
// 6,740 facts, then xUnit reported a TestPipelineException: the test process
// had ended after the last fact. The job kept hang dumps (--blame-hang) but
// nothing for a crash, so which thread ended it, and in what, was lost. The
// runtime writes its own dump on a fail-fast when DOTNET_DbgEnableMiniDump
// is set, in every .NET process the step starts, so the Test step sets it and
// names a file in the results folder the job uploads even when the step fails.
//
// A fail-fast the runtime does not raise itself never reaches createdump, so
// Windows Error Reporting dumps the test processes too (#1826): the app job
// and each model shard arm it before their test step and collect its dumps
// after it, through scripts/windows/wer-dumps.ps1. On a home VM the runner
// cannot write HKLM, so the golden image arms it and the script reads that
// back (#1903); scripts/tests/test_wer_dumps.py runs the script, and these
// facts pin where the jobs call it.

namespace SlateWindows.Tests.Censuses;

[Trait("census", "test-host-crash-dump")]
public sealed class TestHostCrashDumpCensus
{
    private const string Results = @"${{ runner.temp }}\slate-app-results";

    [Fact]
    public void TheAppTestStepDumpsAProcessThatFailsFastIntoItsUploadedResults()
    {
        string workflow = File.ReadAllText(Path.Combine(SourceText.RepoRoot(), ".github", "workflows", "windows.yml"));
        string test = DeviceStateCensus.Step(workflow, "windows", "Test");

        Assert.Contains("DOTNET_DbgEnableMiniDump: '1'", test, StringComparison.Ordinal);
        // A full dump (4), as StaThread's timeout dumps are (#1641): CI's
        // runtime is installed unregistered, so a heap dump (2) can lack the
        // JIT code and module images a managed stack needs, and a mini dump
        // (1) lacks the managed frames altogether (codex round 1).
        Assert.Contains("DOTNET_DbgMiniDumpType: '4'", test, StringComparison.Ordinal);
        // createdump expands %e and %p to the process's name and id, so two
        // processes that fail in one step write two files.
        Assert.Contains($@"DOTNET_DbgMiniDumpName: '{Results}\crash-%e-%p.dmp'", test, StringComparison.Ordinal);
        // createdump says what it wrote, or why it could not, in the step's log.
        Assert.Contains("DOTNET_CreateDumpDiagnostics: '1'", test, StringComparison.Ordinal);

        string upload = DeviceStateCensus.Step(workflow, "windows", "Upload app test results and hang evidence");
        Assert.Contains("if: ${{ always() }}", upload, StringComparison.Ordinal);
        Assert.Contains($@"path: '{Results}\**\*'", upload, StringComparison.Ordinal);
    }

    /// <summary>A fail-fast the runtime doesn't raise itself never reaches
    /// createdump: a process that calls <c>RaiseFailFastException</c> exits
    /// 0xC0000602 (the code #1826 records) and writes nothing under the
    /// DOTNET_ variables, where <c>Environment.FailFast</c> under the same
    /// variables writes a full dump (measured locally). main's run 43059953344
    /// lost its test process that way with no dump. Windows Error Reporting
    /// still sees such a crash, so each job that runs the suite arms its
    /// LocalDumps for the test processes before its test step, full dumps
    /// into a staging folder beside its results that no upload takes, or
    /// reads back what the golden image armed (#1903). The model shards had
    /// no arm before CB-43. The step is its name
    /// and the script's call, nothing else: no <c>if:</c>,
    /// <c>continue-on-error:</c> or <c>env:</c> can skip or soften it.</summary>
    [Theory]
    [InlineData("windows", "slate-app-results", "Test")]
    [InlineData("windows-model-shard", "slate-model-results", "Test (the Connections model)")]
    public void TheJobArmsWindowsErrorReportingToDumpATestProcessIntoItsUploadedResults(string job, string results, string test)
    {
        string workflow = File.ReadAllText(Path.Combine(SourceText.RepoRoot(), ".github", "workflows", "windows.yml"));

        Assert.Equal(
            [$"name: {ArmStep}", $"run: pwsh -NoProfile -File {WerDumps} -Action Arm -Results '${{{{ runner.temp }}}}\\{results}'"],
            OwnLines(workflow, job, ArmStep));
        string[] steps = StepNames(workflow, job);
        int armed = Array.IndexOf(steps, ArmStep);
        Assert.True(armed >= 0 && Array.IndexOf(steps, test) > armed, $"WER's dumps are armed in {job} before {test} starts its processes.");
    }

    /// <summary>The collect step keeps the dumps written in the test window,
    /// which is a time, not a set of processes: an MSBuild node or a compiler
    /// server a build left would live on into it as an armed
    /// <c>dotnet.exe</c>, and its dump would be published. So the step
    /// directly before the arm ends them, through the script: a server that
    /// does not end makes <c>dotnet build-server shutdown</c> exit 1
    /// (measured), which a bare step would turn into a red job before its
    /// tests ran. The script warns instead and leaves a marker beside the
    /// results, and then the arm writes no key and the collect moves no
    /// dump (the merge judge's M1). The step is its name and the script's
    /// call, nothing else.</summary>
    [Theory]
    [InlineData("windows", "slate-app-results")]
    [InlineData("windows-model-shard", "slate-model-results")]
    public void TheJobEndsTheBuildServersBeforeTheTestWindowOpens(string job, string results)
    {
        string workflow = File.ReadAllText(Path.Combine(SourceText.RepoRoot(), ".github", "workflows", "windows.yml"));

        Assert.Equal(
            [$"name: {EndBuildServersStep}", $"run: pwsh -NoProfile -File {WerDumps} -Action EndBuildServers -Results '${{{{ runner.temp }}}}\\{results}'"],
            OwnLines(workflow, job, EndBuildServersStep));
        string[] steps = StepNames(workflow, job);
        Assert.Equal(Array.IndexOf(steps, ArmStep) - 1, Array.IndexOf(steps, EndBuildServersStep));
    }

    /// <summary>WER writes where no upload takes: on Namespace into the
    /// staging folder the arm made beside the results, on a home VM into
    /// the folder the golden image armed. So after the test step each job
    /// moves the dumps written in its test window into the folder it
    /// uploads (a dump written before, by a Build process, stays where it
    /// is: the ruling of 2026-11-29). It runs whatever the test step did, and
    /// directly before the upload that carries the folder: in the shard,
    /// before the report upload, whose dumps are kept out, so the failed
    /// attempt's evidence carries them.</summary>
    [Theory]
    [InlineData("windows", "slate-app-results", "Test", "Upload app test results and hang evidence")]
    [InlineData("windows-model-shard", "slate-model-results", "Test (the Connections model)", "Upload model timings and coverage")]
    public void TheJobCollectsTheDumpsTheImageArmedIntoItsUploadedResults(string job, string results, string test, string upload)
    {
        string workflow = File.ReadAllText(Path.Combine(SourceText.RepoRoot(), ".github", "workflows", "windows.yml"));

        Assert.Equal(
            [$"name: {CollectStep}", "if: ${{ always() }}", $"run: pwsh -NoProfile -File {WerDumps} -Action Collect -Results '${{{{ runner.temp }}}}\\{results}'"],
            OwnLines(workflow, job, CollectStep));
        string[] steps = StepNames(workflow, job);
        int collected = Array.IndexOf(steps, CollectStep);
        Assert.True(collected > Array.IndexOf(steps, test), $"{job} collects WER's dumps after {test}.");
        Assert.Equal(collected + 1, Array.IndexOf(steps, upload));
        if (job == "windows-model-shard")
        {
            Assert.True(collected < Array.IndexOf(steps, "Upload a failed attempt's model evidence"), "the shard collects before its evidence upload.");
        }
    }

    /// <summary>The script's own facts run on Windows in every app job, as
    /// the user the script runs as there; a skip is a failure. The step is
    /// held line for line: an early <c>exit</c>, another <c>if:</c>, a
    /// <c>continue-on-error:</c> or a lost exit check would let the facts
    /// skip or fail green.</summary>
    [Fact]
    public void TheAppJobRunsTheWerDumpScriptsFactsOnWindows()
    {
        string workflow = File.ReadAllText(Path.Combine(SourceText.RepoRoot(), ".github", "workflows", "windows.yml"));

        Assert.Equal(
            [
                "name: Test the device-state scripts",
                "if: ${{ !cancelled() }}",
                "env:",
                "SLATE_REQUIRE_DEVICE_STATE_SCRIPT_TESTS: '1'",
                "run: |",
                "python -I -m unittest discover -v -s scripts/tests -p test_guard_device_state.py",
                "if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }",
                "python -I -m unittest discover -v -s scripts/tests -p test_launch_for_field_pass.py",
                "if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }",
                "python -I -m unittest discover -v -s scripts/tests -p test_foreground_sampler.py",
                "if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }",
                "python -I -m unittest discover -v -s scripts/tests -p test_wer_dumps.py",
                "if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }",
                "python -I -m unittest discover -v -s scripts/tests -p test_run_tests_in_parts.py",
            ],
            OwnLines(workflow, "windows", "Test the device-state scripts"));
    }

    private const string WerDumps = "scripts/windows/wer-dumps.ps1";
    private const string ArmStep = "Arm Windows Error Reporting dumps for the test processes (#1826)";
    private const string CollectStep = "Collect the Windows Error Reporting dumps the image armed (#1903)";
    private const string EndBuildServersStep = "End the build servers before the test window (#1903)";

    /// <summary>The repository is public, so anyone can fetch the job's
    /// artifact, and a full dump holds everything the test process read. It
    /// is safe to publish only while the job gives that process no secret:
    /// no <c>secrets.</c> reference, no GITHUB_TOKEN (a run step gets it only
    /// when it is mapped in) and no id-token grant (Codoki's review of
    /// #1892). A change that adds one fails here, so it has to stop dumping
    /// or stop publishing the dumps first. Both jobs that set the dump
    /// variables are held to it: the app job, and each model shard, whose
    /// stall rule fails fast and whose failed attempt uploads the dump
    /// (#1624). Both publish Windows Error Reporting's dumps of the same
    /// processes too (#1903). A grant or a secret at the workflow's top
    /// level reaches every job, so the text before <c>jobs:</c> is held to
    /// it too. And the checkout keeps no token on disk: by default it writes
    /// the job's token into <c>.git/config</c>, which any process of the job
    /// can read into the memory a dump publishes; nothing in either job uses
    /// the remote after the checkout.</summary>
    [Theory]
    [InlineData("windows")]
    [InlineData("windows-model-shard")]
    public void TheJobThatPublishesTheTestProcessDumpHoldsNoSecret(string job)
    {
        string workflow = File.ReadAllText(Path.Combine(SourceText.RepoRoot(), ".github", "workflows", "windows.yml"));
        // The guard is about a job that dumps: one that stopped setting the
        // variable has left this theory's data without saying so.
        Assert.Contains("DOTNET_DbgEnableMiniDump: '1'", Live(DeviceStateCensus.Job(workflow, job)), StringComparison.Ordinal);
        // Every checkout the job runs, whatever its name or quoting, keeps no
        // token, and no local action could run another out of this guard's sight.
        Assert.Contains(Steps(workflow, job), step => step.Any(line => Uses(line).StartsWith("actions/checkout@", StringComparison.Ordinal)));
        Assert.Empty(CredentialRisks(workflow, job));
        string[] found = SecretsReaching(workflow, job);
        Assert.True(
            found.Length == 0,
            $"The {job} job, or the workflow's top level, now references {string.Join(", ", found.Select(secret => $"`{secret}`"))}. "
            + "The job's test process is dumped in full into a public artifact when it fails fast (DOTNET_DbgEnableMiniDump), "
            + "and the windows job's also when a fact times out (StaThread), so a secret there would be published. Keep the "
            + "secret out of this job and out of the workflow's top level, or stop uploading the dumps.");
    }

    /// <summary>The theory above names its jobs, so the workflow must not
    /// have a third that dumps: a job that starts setting the variable fails
    /// here until it is listed there and held to the guard.</summary>
    [Fact]
    public void TheJobsThatDumpATestProcessAreTheTwoTheSecretGuardHolds()
    {
        string workflow = File.ReadAllText(Path.Combine(SourceText.RepoRoot(), ".github", "workflows", "windows.yml"));
        Assert.Equal(["windows", "windows-model-shard"], DumpingJobs(workflow));
    }

    /// <summary>The teeth of the fact above: a job that sets the variable,
    /// on a step or on itself, is a dumping job, and one whose comment only
    /// names the variable is not.</summary>
    [Fact]
    public void AJobThatStartsDumpingIsSeenAndACommentThatNamesTheVariableIsNot()
    {
        string workflow =
            "name: x\njobs:\n"
            + "  quiet:\n    runs-on: x\n    # DOTNET_DbgEnableMiniDump is not set here\n"
            + "  loud:\n    runs-on: y\n    steps:\n      - name: Test\n        env:\n          DOTNET_DbgEnableMiniDump: '1'\n"
            + "  third:\n    runs-on: z\n    env:\n      DOTNET_DbgEnableMiniDump: '1'\n";
        Assert.Equal(["loud", "third"], DumpingJobs(workflow));
    }

    /// <summary>A job that arms Windows Error Reporting publishes full dumps
    /// of its processes, so it is one of the two the secret guard holds: a
    /// third fails here until it is listed there.</summary>
    [Fact]
    public void TheJobsThatArmWindowsErrorReportingAreTheTwoTheSecretGuardHolds()
    {
        string workflow = File.ReadAllText(Path.Combine(SourceText.RepoRoot(), ".github", "workflows", "windows.yml"));
        Assert.Equal(["windows", "windows-model-shard"], ArmingJobs(workflow));
    }

    /// <summary>The teeth of the fact above: a job that calls the script, or
    /// writes the keys itself, is an arming job, and one whose comment only
    /// names either is not.</summary>
    [Fact]
    public void AJobThatStartsArmingIsSeenAndACommentThatNamesTheScriptIsNot()
    {
        string workflow =
            "name: x\njobs:\n"
            + "  quiet:\n    runs-on: x\n    steps:\n      # scripts/windows/wer-dumps.ps1 and Windows Error Reporting\\LocalDumps are not used here\n      - run: echo\n"
            + "  calls:\n    runs-on: y\n    steps:\n      - run: pwsh -NoProfile -File scripts/windows/wer-dumps.ps1 -Action Arm -Results x\n"
            + "  writes:\n    runs-on: z\n    steps:\n      - run: New-Item 'HKLM:\\SOFTWARE\\Microsoft\\Windows\\Windows Error Reporting\\LocalDumps\\a.exe'\n"
            + "  shouting:\n    runs-on: z\n    steps:\n      - run: pwsh -File SCRIPTS/WINDOWS/WER-DUMPS.PS1 -Action Arm -Results x\n";
        Assert.Equal(["calls", "writes", "shouting"], ArmingJobs(workflow));
    }

    /// <summary>The checkout guard's teeth: a checkout that keeps its token,
    /// however its <c>uses:</c> is quoted or whatever its name, and a local
    /// action, are seen; a checkout that keeps none, quoted or not, is not.</summary>
    [Theory]
    [InlineData("      - uses: 'actions/checkout@abc'\n", 1)]
    [InlineData("      - name: Second\n        uses: \"actions/checkout@abc\"  # v7\n        with:\n          persist-credentials: true\n", 1)]
    [InlineData("      - uses: actions/checkout@abc\n        with:\n          persist-credentials: 'false'\n", 0)]
    [InlineData("      - uses: \"actions/checkout@abc\"\n        with:\n          persist-credentials: false  # no token\n", 0)]
    [InlineData("      - uses: './.github/actions/build'\n", 1)]
    [InlineData("      - name: Local\n        uses: ./.github/actions/build\n", 1)]
    [InlineData("      - uses: actions/checkout@abc\n        env:\n          persist-credentials: false\n", 1)]
    [InlineData("      - uses: actions/checkout@abc\n        with:\n          fetch-depth: 0\n        env:\n          persist-credentials: false\n", 1)]
    public void TheCheckoutGuardSeesEachSpellingOfACheckoutThatKeepsItsToken(string step, int risks)
    {
        string workflow = "name: x\njobs:\n  windows:\n    runs-on: x\n    steps:\n" + step + "  other:\n    runs-on: y\n";
        Assert.Equal(risks, CredentialRisks(workflow, "windows").Length);
    }

    /// <summary>The steps of a job that could put a token on disk or run
    /// steps this guard cannot see: a checkout without
    /// <c>persist-credentials: false</c>, and a local action.</summary>
    private static string[] CredentialRisks(string workflow, string job)
    {
        List<string> risks = [];
        foreach (string raw in DeviceStateCensus.Job(workflow, job).Split("\n      - ").Skip(1))
        {
            string[] lines = raw.Split('\n');
            // The step's own keys: its first line (after the dash) and the
            // lines at its key indentation, not anything nested under them.
            string uses = lines
                .Select((line, i) => i == 0 ? line.Trim() : line.StartsWith(StepKey, StringComparison.Ordinal) && line.Length > StepKey.Length && line[StepKey.Length] != ' ' ? line.Trim() : string.Empty)
                .Select(Uses)
                .FirstOrDefault(value => value.Length > 0) ?? string.Empty;
            if (uses.StartsWith("./", StringComparison.Ordinal))
            {
                risks.Add(lines[0].Trim());
                continue;
            }

            if (!uses.StartsWith("actions/checkout@", StringComparison.Ordinal))
            {
                continue;
            }

            // The input must be under the step's own with: mapping; an env:
            // variable of the same name is not an input.
            bool keepsNoToken = false;
            int with = Array.FindIndex(lines, line => line.TrimEnd() == StepKey + "with:");
            for (int i = with < 0 ? lines.Length : with + 1; i < lines.Length; i++)
            {
                string line = lines[i];
                if (line.Trim().Length == 0 || line.TrimStart().StartsWith('#'))
                {
                    continue;
                }

                if (!line.StartsWith(StepKey + "  ", StringComparison.Ordinal))
                {
                    break;
                }

                keepsNoToken |= System.Text.RegularExpressions.Regex.IsMatch(line.Trim(), "^persist-credentials:\\s*['\"]?false['\"]?\\s*(#.*)?$");
            }

            if (!keepsNoToken)
            {
                risks.Add(lines[0].Trim());
            }
        }

        return [.. risks];
    }

    /// <summary>A step's own keys' indentation in these workflows (the
    /// dash at six spaces).</summary>
    private const string StepKey = "        ";

    /// <summary>A step line's <c>uses:</c> value, unquoted and without a
    /// trailing comment, or the empty string.</summary>
    private static string Uses(string line)
    {
        System.Text.RegularExpressions.Match match = System.Text.RegularExpressions.Regex.Match(line, "^uses:\\s*['\"]?([^'\"\\s#]+)");
        return match.Success ? match.Groups[1].Value : string.Empty;
    }

    /// <summary>The jobs whose own lines call the script or name the keys,
    /// in the workflow's order.</summary>
    private static string[] ArmingJobs(string workflow) =>
        JobsWhoseLinesName(workflow, WerDumps, @"Windows Error Reporting\LocalDumps");

    /// <summary>A step's own lines, trimmed, its comments and blank lines
    /// aside: the comment lines after a step introduce the next one.</summary>
    private static string[] OwnLines(string workflow, string job, string name)
    {
        string[] steps = DeviceStateCensus.Job(workflow, job).Split("\n      - ");
        string step = Assert.Single(steps, candidate => candidate.StartsWith($"name: {name}\n", StringComparison.Ordinal));
        return [.. step.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0 && !line.StartsWith('#'))];
    }

    /// <summary>Each step of a job as its own lines (trimmed, comments and
    /// blank lines aside), in order; a step's first line is its
    /// <c>name:</c> or, for a step without one, its first key.</summary>
    private static string[][] Steps(string workflow, string job) =>
    [
        .. DeviceStateCensus.Job(workflow, job).Split("\n      - ").Skip(1)
            .Select(step => step.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0 && !line.StartsWith('#')).ToArray()),
    ];

    /// <summary>A job's step names, in order.</summary>
    private static string[] StepNames(string workflow, string job) =>
    [
        .. DeviceStateCensus.Job(workflow, job).Split("\n      - ").Skip(1)
            .Select(step => step.Split('\n')[0])
            .Where(first => first.StartsWith("name: ", StringComparison.Ordinal))
            .Select(first => first["name: ".Length..].TrimEnd()),
    ];

    /// <summary>The secret guard's teeth: each kind of reference it looks for
    /// is found in a job that has one and at the workflow's top level, and a
    /// comment that only names one is not a reference.</summary>
    [Theory]
    [InlineData("        env:\n          TOKEN: ${{ secrets.SIGNING_KEY }}", "job", true)]
    [InlineData("        env:\n          GH_TOKEN: ${{ github.token }}", "job", true)]
    [InlineData("        env:\n          GITHUB_TOKEN: ${{ secrets.GITHUB_TOKEN }}", "job", true)]
    [InlineData("    permissions:\n      id-token: write", "job", true)]
    [InlineData("    uses: ./.github/workflows/build.yml\n    secrets: inherit", "job", true)]
    [InlineData("        env:\n          ACTIONS_RUNTIME_TOKEN: ${{ env.ACTIONS_RUNTIME_TOKEN }}", "job", true)]
    [InlineData("        env:\n          ACTIONS_ID_TOKEN_REQUEST_TOKEN: x", "job", true)]
    [InlineData("      # no secrets. here, no GITHUB_TOKEN, no id-token grant", "job", false)]
    [InlineData("permissions:\n  contents: read\n  id-token: write", "top", true)]
    [InlineData("env:\n  SIGNING_KEY: ${{ secrets.SIGNING_KEY }}", "top", true)]
    [InlineData("permissions:\n  contents: read\n# no id-token grant, no secrets. here", "top", false)]
    [InlineData("env:\n  SIGNING_KEY: ${{ secrets.SIGNING_KEY }}", "end", true)]
    public void TheSecretGuardSeesEachKindOfSecret(string planted, string where, bool isSecret)
    {
        // In the job, at the top level before jobs:, or at the top level after the last job.
        string workflow = where switch
        {
            "job" => "name: x\njobs:\n  windows:\n    runs-on: x\n" + planted + "\n  other:\n    runs-on: y\n",
            "top" => "name: x\n" + planted + "\njobs:\n  windows:\n    runs-on: x\n  other:\n    runs-on: y\n",
            _ => "name: x\njobs:\n  windows:\n    runs-on: x\n  other:\n    runs-on: y\n" + planted + "\n",
        };
        Assert.Equal(isSecret, SecretsReaching(workflow, "windows").Length > 0);
    }

    /// <summary>The secret references that reach a job: its own, and the
    /// ones at the workflow's top level, which every job inherits.</summary>
    private static string[] SecretsReaching(string workflow, string job) =>
        SecretReferences(TopLevel(workflow) + "\n" + DeviceStateCensus.Job(workflow, job));

    /// <summary>The jobs whose own lines set the runtime's dump variable,
    /// in the workflow's order.</summary>
    private static string[] DumpingJobs(string workflow) => JobsWhoseLinesName(workflow, "DOTNET_DbgEnableMiniDump");

    /// <summary>The jobs whose own lines, comments aside, name any of the
    /// given texts, in the workflow's order.</summary>
    private static string[] JobsWhoseLinesName(string workflow, params string[] texts)
    {
        string[] lines = Lines(workflow);
        int jobs = Array.IndexOf(lines, "jobs:");
        Assert.True(jobs >= 0, "the workflow has no jobs: line");
        return
        [
            .. lines.Skip(jobs + 1)
                .Select(line => System.Text.RegularExpressions.Regex.Match(line, "^  ([A-Za-z0-9_-]+):\\s*$"))
                .Where(match => match.Success)
                .Select(match => match.Groups[1].Value)
                .Where(job => texts.Any(text => Live(DeviceStateCensus.Job(workflow, job)).Contains(text, StringComparison.OrdinalIgnoreCase))),
        ];
    }

    /// <summary>The workflow's text outside <c>jobs:</c>: its triggers, its
    /// permissions and any <c>env:</c> every job inherits.</summary>
    private static string TopLevel(string workflow)
    {
        string[] lines = Lines(workflow);
        int jobs = Array.IndexOf(lines, "jobs:");
        Assert.True(jobs >= 0, "the workflow has no jobs: line");
        // A top-level key may also follow the last job.
        int after = Array.FindIndex(lines, jobs + 1, line => line.Length > 0 && !char.IsWhiteSpace(line[0]) && line[0] != '#');
        return string.Join("\n", lines[..jobs].Concat(after < 0 ? [] : lines[after..]));
    }

    private static string[] Lines(string workflow) =>
        workflow.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

    /// <summary>The secret references in a piece of the workflow's YAML, its
    /// comment lines aside (the workflow's own comment explains the guard in
    /// these words).</summary>
    private static string[] SecretReferences(string yaml)
    {
        string live = Live(yaml);
        return [.. SecretVectors.Where(secret => live.Contains(secret, StringComparison.OrdinalIgnoreCase))];
    }

    /// <summary>YAML without its comment lines.</summary>
    private static string Live(string yaml) =>
        string.Join("\n", yaml.Split('\n').Where(line => !line.TrimStart().StartsWith('#')));

    /// <summary>Every way a job can hand its steps a secret or token: a
    /// secret reference, inherited secrets (<c>secrets: inherit</c> on a
    /// reusable workflow), the workflow token by either name, an id-token
    /// grant, and the runner's own tokens exported into a step (Codoki's
    /// second review of #1892).</summary>
    private static readonly string[] SecretVectors =
    [
        "secrets.",
        "secrets:",
        "GITHUB_TOKEN",
        "github.token",
        "id-token",
        "ACTIONS_RUNTIME_TOKEN",
        "ACTIONS_ID_TOKEN_REQUEST",
    ];
}
