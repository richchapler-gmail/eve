using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using maas.Deploy;

namespace maas.Test;

// test.ps1's work, run after Update on a new build: build eve-functions and eve-tests, run the suite, and report each case as it finishes.
// eve-interface is not rebuilt, because the app pressing Run is that build. eve-documentation/DECISIONS.md#decision-test-runs-the-suite-test-ps1-runs
public static class RunTests
{
    private const string SolutionFileName = "eve.slnx";
    private const string ResultsFileName = "eve-tests.trx";

    // The suite takes about two minutes on the owner's machine with its builds; ten leaves room for a cold build without hiding a
    // hang.
    private static readonly TimeSpan RunTimeout = TimeSpan.FromMinutes(10);

    // What the suite tests: eve-tests' own folder and every file it links from eve-interface and eve-functions; null outside the repository.
    public static string? TestedSourceFingerprint()
    {
        if (!TryLocateRepository(out string root, out _))
            return null;
        try
        {
            return SourceFingerprint.ShortOfProject(Path.Combine(root, "eve-tests", "eve-tests.csproj"), SourceFingerprint.BuildOutputDirectories);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or System.Xml.XmlException)
        {
            return null;
        }
    }

    // What each test says of itself, keyed "Class.Method"; empty outside the repository or when the source cannot be read.
    public static IReadOnlyDictionary<string, TestMetadata> TestDescriptions()
    {
        if (!TryLocateRepository(out string root, out _))
            return new Dictionary<string, TestMetadata>();
        try
        {
            return ReadTestDescriptions.FromFolder(Path.Combine(root, "eve-tests"));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new Dictionary<string, TestMetadata>();
        }
    }

    // onCase hears each case as dotnet reports it, from a background thread; the outcome's Cases, read from the results file, are the final list.
    public static async Task<TestRunOutcome> RunAsync(Action<string> report, Action<TestCaseResult>? onCase, CancellationToken cancellationToken)
    {
        if (!TryLocateRepository(out string root, out string failure))
            return new TestRunOutcome(false, "the tests could not be found", [failure], []);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RunTimeout);

        string resultsDirectory = Path.Combine(Path.GetTempPath(), "eve-test-results", Guid.NewGuid().ToString("N"));
        try
        {
            // Only the classes a change reached, read before the build so the files read are the files built.
            string recordPath = TestLineage.RecordPath();
            var last = TestLineage.Read(recordPath);
            var manifest = await Task.Run(() => TestLineage.Manifest(root), timeout.Token);
            var testFiles = manifest.Keys.Where(path => path.StartsWith("eve-tests/", StringComparison.Ordinal) && path.EndsWith(".cs", StringComparison.Ordinal))
                .ToDictionary(path => path, path => File.ReadAllText(Path.Combine(root, path)), StringComparer.Ordinal);
            var classes = TestLineage.ClassesToRun(last, manifest, testFiles, DateTimeOffset.UtcNow);
            var outcome = await BuildAndTestAsync(root, resultsDirectory, report, onCase, classes, timeout.Token);
            if (outcome.Passed)
                TestLineage.Write(recordPath, new TestLineage.Record(classes is null ? DateTimeOffset.UtcNow : last!.FullRunAt, manifest));
            return outcome;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new TestRunOutcome(false, $"the builds and tests did not finish within {RunTimeout.TotalMinutes:N0} minutes", [], []);
        }
        finally
        {
            try { if (Directory.Exists(resultsDirectory)) Directory.Delete(resultsDirectory, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    // A build asks NuGet online only when a project's packages may have changed, since the check is the wait on a slow network.
    public static bool NeedsRestore(DateTime? assetsWritten, IEnumerable<DateTime> inputsWritten)
        => assetsWritten is not { } assets || inputsWritten.Any(input => input > assets);

    private static DateTime? AssetsWritten(string root, string project)
    {
        string assets = Path.Combine(root, Path.GetDirectoryName(project) ?? string.Empty, "obj", "project.assets.json");
        return File.Exists(assets) ? File.GetLastWriteTimeUtc(assets) : null;
    }

    // Every .props at the root counts, since eve-linked-source.props carries eve-tests' packages and a package added there went unrestored.
    private static IEnumerable<DateTime> RestoreInputsWritten(string root, string project)
        => new[] { Path.Combine(root, project), Path.Combine(root, "nuget.config"), Path.Combine(root, "NuGet.Config") }
            .Concat(Directory.Exists(root) ? Directory.GetFiles(root, "*.props") : Array.Empty<string>())
            .Where(File.Exists)
            .Select(File.GetLastWriteTimeUtc);

    private static async Task<TestRunOutcome> BuildAndTestAsync(string root, string resultsDirectory, Action<string> report, Action<TestCaseResult>? onCase, IReadOnlyList<string>? classes, CancellationToken cancellationToken)
    {
        foreach (string project in new[] { Path.Combine("eve-functions", "eve-functions.csproj"), Path.Combine("eve-tests", "eve-tests.csproj") })
        {
            string name = Path.GetFileNameWithoutExtension(project);
            report(TestProgress.Building(name));
            string[] arguments = ["build", project, "--nologo", "-v", "quiet", "-c", "Debug"];
            if (!NeedsRestore(AssetsWritten(root, project), RestoreInputsWritten(root, project)))
                arguments = [.. arguments, "--no-restore"];
            var built = await RunDotnetAsync(root, arguments, null, cancellationToken);
            if (built.ExitCode != 0)
                return new TestRunOutcome(false, $"{name} does not compile", Tail(built.Output, 20).ToArray(), []);
        }

        // dotnet vstest on the built assembly, not dotnet test: dotnet test's output passes through MSBuild and reached the page only when the run ended,
        // so no test could be shown as it finished. The analyze group needs the live database, so it is left out here as test.ps1 leaves it out.
        if (TestAssembly(root) is not { } assembly)
            return new TestRunOutcome(false, "eve-tests built, but its eve-tests.dll was not found under eve-tests\\bin\\Debug", [], []);
        // Everything compiled; when no test reaches what changed there is nothing more to run.
        if (classes is { Count: 0 })
            return new TestRunOutcome(true, "all projects compile, and no test reaches what changed", [], [], await AuditPackagesAsync(root, cancellationToken), await AuditGovernanceAsync(root, cancellationToken));
        report(TestProgress.Testing);
        var tested = await RunDotnetAsync(root,
            ["vstest", assembly, $"--TestCaseFilter:{TestLineage.Filter(classes)}",
             $"--logger:trx;LogFileName={ResultsFileName}", "--logger:console;verbosity=normal", $"--ResultsDirectory:{resultsDirectory}"],
            onCase is null ? null : line => { if (ReadTestResults.ReadConsoleLine(line) is { } finished) onCase(finished); },
            cancellationToken);
        string resultsFile = Path.Combine(resultsDirectory, ResultsFileName);
        var cases = File.Exists(resultsFile) ? ReadTestResults.Read(await File.ReadAllTextAsync(resultsFile, cancellationToken)) : [];
        // The results file stands in when the output's summary is in a form the reader does not know, as normal detail's was on 2026-11-07.
        var summary = TestRunSummary.Read(tested.Output) ?? (cases.Count > 0 ? TestRunSummary.Of(cases) : null);

        var packages = await AuditPackagesAsync(root, cancellationToken);
        var governance = await AuditGovernanceAsync(root, cancellationToken);
        if (tested.ExitCode != 0 || summary is null || summary.Failed > 0)
            return new TestRunOutcome(false, summary?.Verdict ?? $"the tests stopped before they reported (exit code {tested.ExitCode})", Tail(tested.Output, 30).ToArray(), cases, packages, governance);

        return new TestRunOutcome(true, classes is null ? summary.Verdict : $"{summary.Verdict}, in the {classes.Count} classes a change reached", [], cases, packages, governance);
    }

    // Each project asked of NuGet's advisories in turn, transitive packages included, after the builds have restored them.
    // Asked of NuGet at most daily, or when a project file changed, since each ask is three slow calls online.
    private static async Task<PackageAudit> AuditPackagesAsync(string root, CancellationToken cancellationToken)
    {
        string[] projects = [Path.Combine("eve-interface", "eve-interface.csproj"), Path.Combine("eve-functions", "eve-functions.csproj"), Path.Combine("eve-tests", "eve-tests.csproj")];
        string fingerprint = TestLineage.ProjectsFingerprint(root, projects);
        string path = TestLineage.PackageAuditPath();
        if (TestLineage.PackageAuditStillGood(TestLineage.ReadPackageAudit(path), fingerprint, DateTimeOffset.UtcNow) is { } kept)
            return kept;
        var outputs = new List<string>();
        foreach (string project in projects)
        {
            var listed = await RunDotnetAsync(root, ["list", project, "package", "--vulnerable", "--include-transitive"], null, cancellationToken);
            outputs.Add(listed.Output);
        }
        var audit = PackageAudit.Read(outputs);
        if (audit.Checked)
        {
            try { TestLineage.WritePackageAudit(path, new TestLineage.PackageAuditRecord(fingerprint, DateTimeOffset.UtcNow, audit)); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
        return audit;
    }

    // The tracked files as git lists them, read against what the local settings file says is private; none when git cannot be asked.
    private static async Task<IReadOnlyList<GovernanceResult>> AuditGovernanceAsync(string root, CancellationToken cancellationToken)
    {
        var listed = await RunProcessAsync("git", root, ["ls-files"], null, cancellationToken);
        if (listed.ExitCode != 0)
            return [];
        var files = listed.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var privateValues = GovernanceAudit.PrivateValues(DeclaredSettings.Load().Root);
        return await Task.Run(() => GovernanceAudit.Audit(root, files, privateValues), cancellationToken);
    }

    // The newest eve-tests.dll the Debug build wrote, whatever framework folder it is in.
    private static string? TestAssembly(string root)
    {
        string folder = Path.Combine(root, "eve-tests", "bin", "Debug");
        return Directory.Exists(folder)
            ? Directory.GetFiles(folder, "eve-tests.dll", SearchOption.AllDirectories).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault()
            : null;
    }

    private static bool TryLocateRepository(out string root, out string failure)
    {
        string? found = RepositoryFolder.FindUpward(SolutionFileName);

        root = found ?? string.Empty;
        failure = found is null
            ? $"No {SolutionFileName} was found above {RepositoryFolder.Searched()}, so the tests cannot be found; they run only from the clone MaaS was built from."
            : string.Empty;
        return found is not null;
    }

    private static Task<(int ExitCode, string Output)> RunDotnetAsync(string root, IReadOnlyList<string> arguments, Action<string>? onLine, CancellationToken cancellationToken)
        => RunProcessAsync("dotnet", root, arguments, onLine, cancellationToken);

    private static async Task<(int ExitCode, string Output)> RunProcessAsync(string program, string root, IReadOnlyList<string> arguments, Action<string>? onLine, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo(program)
        {
            WorkingDirectory = root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (string argument in arguments)
            startInfo.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = startInfo };
        var output = new StringBuilder();
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data == null)
                return;
            lock (output)
                output.AppendLine(e.Data);
            onLine?.Invoke(e.Data);
        };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };

        try
        {
            process.Start();
        }
        catch (Exception exception)
        {
            return (-1, $"{program} could not be started: {exception.Message}. It has to be on PATH to run the tests.");
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw;
        }

        lock (output)
            return (process.ExitCode, output.ToString());
    }

    private static IEnumerable<string> Tail(string text, int lines)
    {
        string[] all = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return all.Length <= lines ? all : all[^lines..];
    }
}

// Whether the suite passed, what the package audit found, its one line ("All tests pass: 2,261 of 2,261"), the end of the output when it did not, and every case it ran.
public sealed record TestRunOutcome(bool Passed, string Line, IReadOnlyList<string> Detail, IReadOnlyList<TestCaseResult> Cases, PackageAudit? Packages = null, IReadOnlyList<GovernanceResult>? Governance = null);

// The test run's one line, on the Test page and in the popup: the stage or the count, and always the time so far, so the line moves even before a test reports.
public static class TestProgress
{
    public const string Testing = "Testing";

    // Each build by its project's name in the solution.
    public static string Building(string project) => $"Building {project}";

    public static string Line(string stage, int done, int expected, TimeSpan elapsed)
    {
        string what = done == 0 ? (stage.Length == 0 ? "Starting" : stage)
            // The last run's count is only a guess at this one's, so once this run passes it the count stands alone.
            : expected >= done ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Testing {done:N0} of about {expected:N0}")
            : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Testing {done:N0} so far");
        return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{what}: elapsed {(int)elapsed.TotalMinutes}:{elapsed.Seconds:00}s");
    }
}
