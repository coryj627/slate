// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later
//
// Host-logging census (w0_spec §W0-3 item 4, #715): the C# host installs
// the `host_logging` sink and non-fatal core diagnostics surface in the
// app log. slate-core's sink writes to native fd 2, which in-process
// stderr redirection cannot see — so the census runs the HostLogProbe
// child process and asserts on its captured stderr, the same channel the
// app log reads.
//
// Scope note: stderr IS the current cross-platform host-log contract —
// host_logging.rs is a stderr sink by design, with per-platform durable
// bridges (macOS os_log and any Windows equivalent) explicitly deferred
// (#507). The WPF app installs the same sink at startup (App.OnStartup);
// wiring stderr into a durable app-log destination for the WinExe is
// W1-1 app-shell scope, not W0-3's.

using System.Diagnostics;
using System.Text.Json;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SlateWindows.Tests.Censuses;

[Trait("census", "host-logging")]
public class HostLoggingCensus
{
    [Fact]
    public void ProductionWinExe_SecondLaunchForwardsActivationToPrimary()
    {
        string exe = SlateWindowsExe();
        string directory = Path.Combine(
            Path.GetTempPath(),
            $"slate-single-instance-census-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        string output = Path.Combine(directory, "activation.json");
        string vaultPath = Path.Combine(directory, "Forwarded Vault");
        Directory.CreateDirectory(vaultPath);
        string identity = $"slate-census-{Guid.NewGuid():N}";

        try
        {
            var primaryInfo = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
            };
            primaryInfo.ArgumentList.Add("--census-single-instance-primary");
            primaryInfo.ArgumentList.Add(output);
            primaryInfo.Environment["SLATE_CENSUS_INSTANCE_ID"] = identity;
            primaryInfo.Environment["SLATE_LOG_DIR"] = Path.Combine(directory, "logs");
            using var primary = Process.Start(primaryInfo)!;

            Assert.True(
                SpinWait.SpinUntil(() => File.Exists(output + ".ready"), 30_000),
                "primary instance did not start its activation listener");

            var secondaryInfo = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
            };
            secondaryInfo.ArgumentList.Add(vaultPath);
            secondaryInfo.Environment["SLATE_CENSUS_INSTANCE_ID"] = identity;
            secondaryInfo.Environment["SLATE_LOG_DIR"] = Path.Combine(directory, "logs");
            using var secondary = Process.Start(secondaryInfo)!;
            Assert.True(secondary.WaitForExit(30_000), "secondary Slate instance did not exit");
            Assert.Equal(0, secondary.ExitCode);

            Assert.True(primary.WaitForExit(30_000), "primary Slate census did not exit");
            Assert.Equal(0, primary.ExitCode);
            string[] forwarded = JsonSerializer.Deserialize<string[]>(File.ReadAllBytes(output))
                ?? throw new Xunit.Sdk.XunitException("activation payload decoded as null");
            Assert.Equal([vaultPath], forwarded);
        }
        finally
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    [Fact]
    public void ProductionWinExeStartupPath_AllThemeDictionariesResolve()
    {
        string exe = SlateWindowsExe();
        string logDir = Path.Combine(Path.GetTempPath(), $"slate-theme-census-{Guid.NewGuid():N}");
        try
        {
            var psi = new ProcessStartInfo(exe, "--census-theme-probe")
            {
                UseShellExecute = false,
            };
            psi.Environment["SLATE_LOG_DIR"] = logDir;
            using var app = Process.Start(psi)!;
            Assert.True(app.WaitForExit(60_000), "SlateWindows.exe theme probe did not exit");
            Assert.Equal(0, app.ExitCode);
        }
        finally
        {
            try
            {
                Directory.Delete(logDir, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    [Fact]
    public void ProductionWinExeStartupPath_DiagnosticReachesTheAppLog()
    {
        // The real SlateWindows.exe, launched with --census-log-probe:
        // OnStartup redirects native stderr into the app log (SLATE_LOG_DIR
        // here), installs the sink, triggers the deterministic warn, and
        // exits before any window shows — the exact production startup
        // path, windowless so it runs on CI.
        string exe = SlateWindowsExe();

        string logDir = Path.Combine(Path.GetTempPath(), $"slate-log-census-{Guid.NewGuid():N}");
        try
        {
            var psi = new ProcessStartInfo(exe, "--census-log-probe")
            {
                UseShellExecute = false,
            };
            psi.Environment["SLATE_LOG_DIR"] = logDir;
            using var app = Process.Start(psi)!;
            Assert.True(app.WaitForExit(60_000), "SlateWindows.exe log probe did not exit");
            Assert.Equal(0, app.ExitCode);

            string logFile = Path.Combine(logDir, "slate-windows.log");
            Assert.True(File.Exists(logFile), "app log file was not created by the WinExe startup path");
            string log = File.ReadAllText(logFile);
            Assert.Contains("slate[warn]", log);
            Assert.Contains("palette recents input exceeds", log);
        }
        finally
        {
            try
            {
                Directory.Delete(logDir, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    /// <summary>7602404452.1: the real WinExe's log keeps what an earlier
    /// session wrote, then the native warn, the managed line the probe arm
    /// writes after it and the native warn again, in that order. Native
    /// stderr and managed Console.Error share one file handle, and a .NET
    /// FileStream keeps its own cached offset: unless every write goes to
    /// the end of the file, the managed line lands over the native bytes
    /// written before it.</summary>
    [Fact]
    public void ProductionWinExeStartupPath_TheAppLogKeepsEveryLineInOrder()
    {
        const string sentinel = "census-sentinel: a line an earlier session wrote";
        string exe = SlateWindowsExe();

        string logDir = Path.Combine(Path.GetTempPath(), $"slate-log-order-census-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(logDir);
            string logFile = Path.Combine(logDir, "slate-windows.log");
            File.WriteAllText(logFile, sentinel + "\n");
            var psi = new ProcessStartInfo(exe, "--census-log-probe")
            {
                UseShellExecute = false,
            };
            psi.Environment["SLATE_LOG_DIR"] = logDir;
            using var app = Process.Start(psi)!;
            Assert.True(app.WaitForExit(60_000), "SlateWindows.exe log probe did not exit");
            Assert.Equal(0, app.ExitCode);

            string[] lines = [.. File.ReadAllText(logFile).Split('\n').Select(line => line.TrimEnd('\r'))];
            string read = string.Join(" | ", lines);
            static bool IsWarn(string line) =>
                line.Contains("slate[warn]", StringComparison.Ordinal)
                && line.Contains("palette recents input exceeds", StringComparison.Ordinal);
            int warn = Array.FindIndex(lines, IsWarn);
            int managed = Array.IndexOf(lines, "census-log-probe: a managed line after the native warn");
            int lastWarn = Array.FindLastIndex(lines, IsWarn);
            Assert.True(lines[0] == sentinel, $"the earlier session's line is gone: {read}");
            Assert.True(warn > 0, $"the native warn is missing or written over: {read}");
            Assert.True(managed > warn, $"the managed line does not follow the native warn: {read}");
            Assert.True(lastWarn > managed, $"the second native warn does not follow the managed line: {read}");
        }
        finally
        {
            try
            {
                Directory.Delete(logDir, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    /// <summary>The redirect is <c>App.OnStartup</c>'s first statement, so
    /// every diagnostic startup writes reaches the log. Three can be written
    /// before any window: the MathML bridge's
    /// (<c>MathMlUiaPropertyUnavailable</c>), the DPI probe's
    /// (<c>DpiCensusFailed</c>) and startup's own <c>DpiAwarenessFailed</c>.
    /// Two of them are written inside the calls they report on, so the fact
    /// holds the redirect ahead of every call, not only of the first
    /// <c>HostLog</c> one.</summary>
    [Fact]
    public void TheAppLogRedirectIsOnStartupsFirstStatement()
    {
        string path = Path.Combine(SourceText.ShellSourceRoot(), "App.xaml.cs");
        CompilationUnitSyntax root = CSharpSyntaxTree.ParseText(File.ReadAllText(path), path: path).GetCompilationUnitRoot();
        MethodDeclarationSyntax onStartup = Assert.Single(
            root.DescendantNodes().OfType<MethodDeclarationSyntax>(),
            method => method.Identifier.ValueText == "OnStartup");
        BlockSyntax body = onStartup.Body
            ?? throw new Xunit.Sdk.XunitException("premise: App.OnStartup has no block body");
        Assert.NotEmpty(body.Statements);

        StatementSyntax first = body.Statements[0];
        string called = first is ExpressionStatementSyntax { Expression: InvocationExpressionSyntax call }
            ? call.Expression.ToString()
            : first.ToString();
        Assert.Equal("HostLog.RedirectNativeStderrToAppLog", called);
    }

    [Fact]
    public void NonFatalCoreDiagnostic_SurfacesThroughTheInstalledSink()
    {
        string probeDll = Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "tools", "HostLogProbe", "bin", BuildConfiguration(), "net10.0", "HostLogProbe.dll");
        probeDll = Path.GetFullPath(probeDll);
        Assert.True(
            File.Exists(probeDll),
            $"The declared HostLogProbe project dependency did not build {probeDll}");

        var psi = new ProcessStartInfo("dotnet", $"\"{probeDll}\"")
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        using var probe = Process.Start(psi)!;
        string stderr = probe.StandardError.ReadToEnd();
        string stdout = probe.StandardOutput.ReadToEnd();
        Assert.True(probe.WaitForExit(30_000), "HostLogProbe did not exit");

        Assert.True(probe.ExitCode == 0, $"probe failed: {stdout}\n{stderr}");
        // The sink's format is "slate[warn] <target>: <message>"
        // (crates/slate-uniffi/src/host_logging.rs). The oversized recents
        // input is the deterministic warn trigger.
        Assert.Contains("slate[warn]", stderr);
        Assert.Contains("palette recents input exceeds", stderr);
    }

    private static string BuildConfiguration()
    {
#if DEBUG
        return "Debug";
#else
        return "Release";
#endif
    }

    private static string SlateWindowsExe()
    {
        string exe = Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "SlateWindows", "bin", BuildConfiguration(), "net10.0-windows", "SlateWindows.exe");
        exe = Path.GetFullPath(exe);
        Assert.True(File.Exists(exe), $"SlateWindows.exe not built at {exe} (build the solution first)");
        return exe;
    }
}
