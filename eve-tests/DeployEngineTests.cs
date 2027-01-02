using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Text.Json;
using System.Text.RegularExpressions;
using System;
using Xunit;
using maas.Data;
using maas.Deploy;
using maas.Import;
using System.Threading;
using System.Threading.Tasks;

namespace maas.Tests;

// A write that is lost must fail the step, because the state file is the only record of what a deployment found.
public class DeployStateWriteTests
{
    // A refusal that does not clear is reported the first time rather than turned into a half-written file.
    [SkippableFact]
    public void A_refusal_is_reported_and_leaves_the_file_that_was_there()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "the refusal is a file held open with FileShare.None, which locks only on Windows; elsewhere the lock is advisory and the write goes through");

        string directory = TempDirectory();

        try
        {
            string path = Path.Combine(directory, DeployState.FileName);

            // Discovered, not declared, because a declared value routes to appsettings.json, found by its own walk, which a test must not share with the real file.
            Assert.True(DeployState.Write(path, "20260101010101", [], Discovered("first"), out string seed), seed);

            bool wrote;
            string failure;

            // Scoped, because the assertions below read the file and this handle is the thing
            // stopping anyone from doing that.
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                wrote = DeployState.Write(path, "20260101010202", [], Discovered("second"), out failure);
            }

            Assert.False(wrote, "a refusal was reported as a successful write");
            Assert.False(string.IsNullOrWhiteSpace(failure));

            // Nothing half-written is left behind, and the file that could not be displaced is
            // still the one that was there.
            Assert.False(File.Exists(Path.Combine(directory, DeployState.WritingFileName)));
            var preserved = DeployState.LoadFrom(path);
            Assert.Equal("first", preserved.Discovered["callHandlerName"]?.GetValue<string>());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // An uncontended write lands, and the copy it displaces is kept.
    [Fact]
    public void A_write_lands_and_keeps_the_copy_it_displaced()
    {
        string directory = TempDirectory();

        try
        {
            string path = Path.Combine(directory, DeployState.FileName);

            Assert.True(DeployState.Write(path, "20260101010101", [], Discovered("first"), out string seed), seed);
            Assert.True(DeployState.Write(path, "20260101010202", [], Discovered("second"), out string second), second);

            var current = DeployState.LoadFrom(path);
            var previous = DeployState.LoadFrom(Path.Combine(directory, DeployState.PreviousFileName));
            Assert.Equal("second", current.Discovered["callHandlerName"]?.GetValue<string>());
            Assert.Equal("first", previous.Discovered["callHandlerName"]?.GetValue<string>());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
    // A lost write costs a redeploy and, for the declared storageAccountName, cannot be recovered at all, which is why the step must fail rather than warn.
    [Fact]
    public void The_storage_account_name_is_declared_so_no_redeploy_recovers_a_lost_write()
    {
        Assert.True(DeployState.IsDeclared("storageAccountName"));
        Assert.Contains("storageAccountName", DeployState.DeclaredKeys);
    }

    // ---- declared values route to appsettings.json, not the state file ------------------------

    // Update's own temp snapshot, never the one Load() finds by walking up from the running binary,
    // so this test cannot touch the real appsettings.json the app and every other test share.
    [Fact]
    public void A_declared_value_lands_in_its_own_tracked_file_rather_than_the_state_file()
    {
        string directory = TempDirectory();

        try
        {
            string path = Path.Combine(directory, DeclaredSettings.FileName);
            File.WriteAllText(path, "{}");

            var snapshot = DeclaredSettings.LoadFrom(path);
            var values = new Dictionary<string, JsonNode?> { ["storageAccountName"] = "evestorageblob" };

            Assert.True(DeclaredSettings.UpdateSnapshot(snapshot, values, out string failure), failure);
            Assert.Equal(
                "evestorageblob",
                DeclaredSettings.LoadFrom(path).Declared()["storageAccountName"]?.GetValue<string>());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // The tenant must never reach the tracked file: the local file wins on read, takes every write, and gets none of the tracked file's other keys.
    [Fact]
    public void A_declared_value_is_read_over_and_written_to_the_local_file_only()
    {
        string directory = TempDirectory();

        try
        {
            string tracked = Path.Combine(directory, DeclaredSettings.FileName);
            string local = Path.Combine(directory, DeclaredSettings.LocalFileName);
            File.WriteAllText(tracked, """{ "permanentPrefix": "eve", "storageAccountName": "tracked" }""");

            var snapshot = DeclaredSettings.LoadLayered(tracked);
            Assert.Equal(local, snapshot.Path);
            Assert.Equal("tracked", snapshot.Declared()["storageAccountName"]?.GetValue<string>());

            var values = new Dictionary<string, JsonNode?> { ["tenantId"] = "tenant-a", ["storageAccountName"] = "local" };
            Assert.True(DeclaredSettings.UpdateSnapshot(snapshot, values, out string failure), failure);

            Assert.DoesNotContain("tenant-a", File.ReadAllText(tracked));
            Assert.Null(JsonNode.Parse(File.ReadAllText(local))!["permanentPrefix"]);
            var reread = DeclaredSettings.LoadLayered(tracked).Declared();
            Assert.Equal("tenant-a", reread["tenantId"]?.GetValue<string>());
            Assert.Equal("local", reread["storageAccountName"]?.GetValue<string>());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // A prefix set in the local file names the deployment, read from the layered root the app settings are made from, since the tracked file says eve.
    [Fact]
    public void A_prefix_in_the_local_file_is_read_over_the_tracked_one()
    {
        string directory = TempDirectory();

        try
        {
            string tracked = Path.Combine(directory, DeclaredSettings.FileName);
            File.WriteAllText(tracked, """{ "permanentPrefix": "eve", "azureRegion": "westus3" }""");
            File.WriteAllText(Path.Combine(directory, DeclaredSettings.LocalFileName), """{ "permanentPrefix": "maas" }""");

            var root = DeclaredSettings.LoadLayered(tracked).Root;
            Assert.Equal("maas", root["permanentPrefix"]?.GetValue<string>());
            Assert.Equal("westus3", root["azureRegion"]?.GetValue<string>());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // A local gitHubDeploy naming only its prefix once replaced the tracked one whole, so its resource group fell back to the bare prefix "eve".
    [Fact]
    public void A_local_object_is_laid_over_the_tracked_one_key_by_key()
    {
        string directory = TempDirectory();

        try
        {
            string tracked = Path.Combine(directory, DeclaredSettings.FileName);
            File.WriteAllText(tracked, """{ "gitHubDeploy": { "resourceGroup": "everg", "permanentPrefix": "eve" } }""");
            File.WriteAllText(Path.Combine(directory, DeclaredSettings.LocalFileName), """{ "gitHubDeploy": { "permanentPrefix": "evenew" } }""");

            var root = DeclaredSettings.LoadLayered(tracked).Root;
            Assert.Equal("everg", DeployContextBuilder.GitHubDeployText(root, "resourceGroup"));
            Assert.Equal("evenew", DeployContextBuilder.GitHubDeployText(root, "permanentPrefix"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // A value a deploy records that the tracked file already holds stays out of the local file, so the tracked file's next change is not shadowed.
    [Fact]
    public void A_value_the_tracked_file_holds_is_not_repeated_in_the_local_file()
    {
        string directory = TempDirectory();

        try
        {
            string tracked = Path.Combine(directory, DeclaredSettings.FileName);
            File.WriteAllText(tracked, """{ "storageAccountName": "evest" }""");
            File.WriteAllText(Path.Combine(directory, DeclaredSettings.LocalFileName), """{ "storageAccountName": "oldstorage", "subscriptionId": "sub" }""");

            var snapshot = DeclaredSettings.LoadLayered(tracked);
            var values = new Dictionary<string, JsonNode?> { ["storageAccountName"] = "evest" };
            Assert.True(DeclaredSettings.UpdateSnapshot(snapshot, values, out string failure), failure);

            var local = JsonNode.Parse(File.ReadAllText(Path.Combine(directory, DeclaredSettings.LocalFileName)))!.AsObject();
            Assert.Null(local["storageAccountName"]);
            Assert.Equal("sub", local["subscriptionId"]?.GetValue<string>());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // A caller that does not know which file a key belongs to must not be able to smuggle a secret into either one.
    [Fact]
    public void A_declared_update_refuses_the_client_secret()
    {
        string directory = TempDirectory();

        try
        {
            string path = Path.Combine(directory, DeclaredSettings.FileName);
            File.WriteAllText(path, "{}");

            var snapshot = DeclaredSettings.LoadFrom(path);
            var values = new Dictionary<string, JsonNode?> { ["clientSecret"] = "shh" };

            Assert.False(DeclaredSettings.UpdateSnapshot(snapshot, values, out string failure));
            Assert.False(string.IsNullOrWhiteSpace(failure));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // A trial must not be able to find and modify the tracked appsettings.json by accident.
    [Fact]
    public void The_careless_declared_settings_path_is_blocked_under_tests()
    {
        var loaded = DeclaredSettings.Load();

        Assert.NotNull(loaded.Problem);
        Assert.False(DeclaredSettings.Update(
            new Dictionary<string, JsonNode?> { ["storageAccountName"] = "must-not-land" },
            out string failure));
        Assert.Contains("trials must use LoadFrom", failure, StringComparison.Ordinal);
    }

    private static string RowResultsDirectory()
    {
        string directory = Path.Combine(Path.GetTempPath(), "row-results-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static JsonObject Discovered(string value) => new() { ["callHandlerName"] = value };

    private static string TempDirectory()
    {
        string directory = Path.Combine(Path.GetTempPath(), "eve-state-" + Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}

public sealed class DeployResultContractTests
{
    // A failed step may still have learned something, such as an identity it read, and that fact must reach the result file.
    [Fact]
    public void AFailedResultCanCarryWhatTheStepObserved()
    {
        var failed = DeployStepResult.Failed("read-back differs", new Dictionary<string, string> { ["ID"] = "an-item-id" });

        Assert.False(failed.Succeeded);
        Assert.Equal("an-item-id", failed.Outputs["ID"]);
    }
}

// Guards the deployment state file: decision-one-key-one-home-in-the-deploy-state-file.
public sealed class DeployStateTests
{
    private static string TempDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), "eve-deploy-state-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    // No deploy state file is an empty state, not an error, so a first run starts clean.
    [Fact]
    public void MissingDeployStateLoadsAsAnEmptySnapshot()
    {
        var snapshot = DeployState.LoadFrom(null);

        Assert.Null(snapshot.Path);
        Assert.Null(snapshot.Problem);
        Assert.Empty(snapshot.Declared);
        Assert.Empty(snapshot.Discovered);
    }

    // ---- one key, one home ------------------------------------------------------------------------

    // A key in both sections would bring back a precedence order, so this holds only while the sections stay disjoint.
    [Fact]
    public void TheSectionsAreDisjointSoFlatteningCannotPreferOneOverTheOther()
    {
        var declared = new JsonObject { ["storageAccountName"] = "evestorageblob", ["subscriptionId"] = "sub" };
        var discovered = new JsonObject { ["foundryAccountName"] = "evefoundry" };

        var flat = new DeployState.Snapshot("20260101010101", declared, discovered, null, null)
            .Flatten(out var conflicts);

        Assert.Empty(conflicts);
        Assert.Equal("evestorageblob", flat["storageAccountName"]!.GetValue<string>());
        Assert.Equal("evefoundry", flat["foundryAccountName"]!.GetValue<string>());
    }

    // NEGATIVE CONTROL. If the sections ever overlap, Flatten reports it rather than silently choosing.
    [Fact]
    public void AnOverlapIsReportedRatherThanResolved()
    {
        var snapshot = new DeployState.Snapshot(
            null,
            new JsonObject { ["subscriptionId"] = "declared-value" },
            new JsonObject { ["subscriptionId"] = "discovered-value" },
            null,
            null);

        _ = snapshot.Flatten(out var conflicts);

        Assert.Equal(["subscriptionId"], conflicts);
    }

    // Nothing writes the record any more, so an old address in it must not outrank what Azure answers now; what Azure did not answer still falls back to it.
    [Theory]
    [InlineData("now.azurewebsites.net", "now.azurewebsites.net", "the live read answered, so the record yields")]
    [InlineData("", "old.azurewebsites.net", "the live read found no value, so the record stands in")]
    [InlineData(null, "old.azurewebsites.net", "the live read is not in yet")]
    public void WhatAzureAnswersNowOutranksTheOldRecord(string? live, string expected, string equivalenceClass)
    {
        var record = new DeployState.Snapshot(null, [], new JsonObject { ["callHandlerHost"] = "old.azurewebsites.net" }, null, null);
        var values = record.WithLive(live is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["callHandlerHost"] = live });

        Assert.True(values["CallHandlerHost"] == expected, equivalenceClass);
    }

    // ---- the run identifier ------------------------------------------------------------------------

    // A field beside the sections rather than a key inside one, and not the filename either.
    [Fact]
    public void TheRunIdentifierIsAFieldRatherThanTheFileName()
    {
        string directory = TempDirectory();

        try
        {
            string path = Path.Combine(directory, DeployState.FileName);
            Assert.True(DeployState.Write(path, "20260101010101", [], new JsonObject { ["callHandlerName"] = "evefunc" }, out string failure), failure);

            var root = JsonNode.Parse(File.ReadAllText(path))!.AsObject();

            Assert.Equal("20260101010101", root[DeployState.RunIdKey]!.GetValue<string>());
            Assert.False(root[DeployState.DiscoveredSection]!.AsObject().ContainsKey(DeployState.RunIdKey));

            // Declared values are not written here at all; they live in appsettings.json instead.
            Assert.False(root.ContainsKey(DeployState.DeclaredSection));

            // The name carries no run identifier, so every run writes the same one file.
            Assert.Equal(DeployState.FileName, Path.GetFileName(path));
            Assert.DoesNotMatch(new Regex(@"\d{12}"), DeployState.FileName);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // ---- the file is not committable ----------------------------------------------------------------

    // The deploy state lives in the interface project, never in bin or obj, so a clean build does not lose it.
    [Fact]
    public void TheStateFileHomeIsTheInterfaceProjectNotBuildOutput()
    {
        string path = DeployState.ResolveWritePath();

        Assert.Equal(Path.Combine(RepositoryFolder.FindUpward("eve.slnx")!, "eve-interface", DeployState.FileName), path);
        Assert.DoesNotContain($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", path, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", path, StringComparison.OrdinalIgnoreCase);
    }
}

// Cover for skipping what is already right, naming what a row is, and saying so when something happened.
// The fingerprint runs against real temporary files, so identical trees agreeing and different trees differing is established.
public sealed class DeployRoundTests
{
    // The point of the whole exercise: an unchanged tree tags the same, so the image is found and
    // the build is skipped.
    [Fact]
    public void AnUnchangedTreeFingerprintsTheSame()
    {
        using var a = new Tree(("Dockerfile", "FROM base"), ("src/app.py", "print(1)"));
        using var b = new Tree(("Dockerfile", "FROM base"), ("src/app.py", "print(1)"));

        Assert.Equal(SourceFingerprint.Of(a.Root), SourceFingerprint.Of(b.Root));
    }

    // A changed file changes the fingerprint, so changed code is published and unchanged code is skipped.
    [Fact]
    public void AChangedFileFingerprintsDifferently()
    {
        using var a = new Tree(("Dockerfile", "FROM base"), ("src/app.py", "print(1)"));
        using var b = new Tree(("Dockerfile", "FROM base"), ("src/app.py", "print(2)"));

        Assert.NotEqual(SourceFingerprint.Of(a.Root), SourceFingerprint.Of(b.Root));
    }

    // A build deploys itself only when what Deploy All publishes changed: the function app or eve-interface/Deploy, and nothing else.
    [Theory]
    [InlineData("eve-functions/Functions/Echo.cs", true)] // function app code is published
    [InlineData("eve-interface/Deploy/azure-event-hub.json", true)] // a template is published
    [InlineData("eve-interface/MainWindow.xaml", false)] // the desktop is installed by Update, not deployed
    public void A_deploy_is_due_only_when_what_it_publishes_changed(string edited, bool due)
    {
        (string, string)[] files =
        [
            ("eve-functions/eve-functions.csproj", "<Project />"), ("eve-functions/Functions/Echo.cs", "class Echo {}"),
            ("eve-interface/Deploy/azure-event-hub.json", "{}"), ("eve-interface/MainWindow.xaml", "<Page />"),
        ];
        using var before = new Tree(files);
        using var after = new Tree(files.Select(file => file.Item1 == edited ? (file.Item1, file.Item2 + " ") : file).ToArray());

        Assert.Equal(due, DeploySource.IsDue(DeploySource.Fingerprint(after.Root), DeploySource.Fingerprint(before.Root)));
    }

    // A step runs again only when the source it publishes changed: a function edit reaches the function app alone, a Data file reaches Data
    // Explorer alone, a template reaches every Azure step, and the desktop changes none.
    [Theory]
    [InlineData("eve-functions/Functions/Echo.cs", true, false, false)] // function app code
    [InlineData("eve-interface/Data/ChunkFolding.cs", false, true, false)] // a Data Explorer command written in Data
    [InlineData("eve-interface/Deploy/azure-event-hub.json", false, true, true)] // a template is Deploy, which Data Explorer's steps also read
    [InlineData("eve-interface/MainWindow.xaml", false, false, false)] // the desktop is installed by Update, not deployed
    [InlineData("appsettings.local.json", true, true, true)] // a declared setting reaches every step
    public void A_steps_lineage_changes_only_with_the_source_it_publishes(string edited, bool functionApp, bool dataExplorer, bool azure)
    {
        (string, string)[] files =
        [
            ("eve-functions/eve-functions.csproj", "<Project />"), ("eve-functions/Functions/Echo.cs", "class Echo {}"),
            ("eve-interface/Data/ChunkFolding.cs", "class ChunkFolding {}"), ("eve-interface/Deploy/azure-event-hub.json", "{}"),
            ("eve-interface/MainWindow.xaml", "<Page />"), ("appsettings.local.json", "{}"),
        ];
        using var before = new Tree(files);
        using var after = new Tree(files.Select(file => file.Item1 == edited ? (file.Item1, file.Item2 + " ") : file).ToArray());
        var was = DeployLineage.Read(before.Root);
        var now = DeployLineage.Read(after.Root);

        Assert.Equal((functionApp, dataExplorer, azure), (was.FunctionApp != now.FunctionApp, was.DataExplorer != now.DataExplorer, was.Azure != now.Azure));
    }

    // Each step follows the source it publishes; the desktop package always runs, since it answers from its own record.
    [Theory]
    [InlineData("azure-call-handler-code", "FunctionApp")] // the function app's code
    [InlineData("data-explorer-function-parse_nouns", "DataExplorer")] // a Data Explorer function
    [InlineData("data-factory-costs-pipeline", "DataExplorer")] // a pipeline whose command is written in Data
    [InlineData("azure-event-hub", "Azure")] // a resource from a template
    [InlineData("eve-desktop-package", "Always")] // never skipped
    public void Each_step_follows_the_source_it_publishes(string stepId, string expected)
        => Assert.Equal(expected, DeployLineage.Of(stepId).ToString());

    // A Data Explorer table or function follows exactly the commands it declares, so editing one function reruns that row alone, and a setting
    // still reaches every row.
    [Theory]
    [InlineData(".create-or-alter function f() { 1 }", "abc", ".create-or-alter function f() { 1 }", "xyz", "s1", false)] // other source moved, this text did not
    [InlineData(".create-or-alter function f() { 1 }", "abc", ".create-or-alter function f() { 2 }", "abc", "s1", true)] // this function's body changed
    [InlineData(".create-or-alter function f() { 1 }", "abc", ".create-or-alter function f() { 1 }", "abc", "s2", true)] // a declared setting changed
    public void A_step_that_says_what_it_publishes_follows_that_alone(string wasText, string wasSource, string nowText, string nowSource, string nowSettings, bool changed)
    {
        var was = new DeployLineage.Fingerprints("f", wasSource, "a", "s1");
        var now = new DeployLineage.Fingerprints("f", nowSource, "a", nowSettings);

        Assert.Equal(changed, DeployLineage.For("data-explorer-function-f", wasText, was) != DeployLineage.For("data-explorer-function-f", nowText, now));
    }

    // An Azure step follows the templates and its own class's file, so editing another step's code does not rerun it, and editing a template does.
    [Theory]
    [InlineData("eve-interface/Deploy/DeployEventHub.cs", false)] // another step's code
    [InlineData("eve-interface/Deploy/DeployKeyVault.cs", true)] // its own code
    [InlineData("eve-interface/Deploy/azure-key-vault.json", true)] // a template
    public void An_azure_step_follows_its_own_file_and_the_templates(string edited, bool changed)
    {
        (string, string)[] files =
        [
            ("eve-functions/eve-functions.csproj", "<Project />"), ("eve-interface/Data/ChunkFolding.cs", "class ChunkFolding {}"),
            ("eve-interface/Deploy/DeployKeyVault.cs", "class DeployKeyVault {}"), ("eve-interface/Deploy/DeployEventHub.cs", "class DeployEventHub {}"),
            ("eve-interface/Deploy/azure-key-vault.json", "{}"), ("appsettings.local.json", "{}"),
        ];
        using var before = new Tree(files);
        using var after = new Tree(files.Select(file => file.Item1 == edited ? (file.Item1, file.Item2 + " ") : file).ToArray());

        Assert.Equal(changed, DeployLineage.For("azure-key-vault", null, DeployLineage.Read(before.Root), "DeployKeyVault")
            != DeployLineage.For("azure-key-vault", null, DeployLineage.Read(after.Root), "DeployKeyVault"));
    }

    // A record from an older way of measuring is told apart from a change, so the step is checked against Azure rather than redeployed.
    [Theory]
    [InlineData("abc|2026-12-09T12:00:00Z", true)] // made before the measure had a version
    [InlineData("2|abc|2026-12-09T12:00:00Z", false)] // made the current way
    [InlineData("", false)] // nothing recorded: the step runs
    public void A_record_from_an_older_measure_is_checked_not_redeployed(string recorded, bool olderMeasure)
        => Assert.Equal(olderMeasure, DeployLineage.MeasuredOtherwise(recorded));

    // A step is skipped only on the same lineage, recorded within a week; anything else, or nothing recorded, runs it.
    [Theory]
    [InlineData("2|abc|2026-12-09T12:00:00Z", "abc", "2026-12-10T12:00:00Z", true)] // same lineage, a day ago
    [InlineData("2|abc|2026-12-09T12:00:00Z", "abd", "2026-12-10T12:00:00Z", false)] // the source changed
    [InlineData("2|abc|2026-12-01T12:00:00Z", "abc", "2026-12-10T12:00:00Z", false)] // older than the weekly full run
    [InlineData("", "abc", "2026-12-10T12:00:00Z", false)] // cleared when the step last started and never confirmed
    [InlineData("2|abc|2026-12-09T12:00:00Z", null, "2026-12-10T12:00:00Z", false)] // a step that always runs
    [InlineData("abc|2026-12-09T12:00:00Z", "abc", "2026-12-10T12:00:00Z", false)] // recorded under an older measure: Azure is asked instead
    public void A_step_is_skipped_only_on_the_same_lineage_within_a_week(string recorded, string? current, string now, bool skipped)
        => Assert.Equal(skipped, DeployLineage.UnchangedSince(recorded, current, DateTimeOffset.Parse(now, CultureInfo.InvariantCulture)) is not null);

    // Never deployed is due, and an unreadable source never is, so no deploy starts on a guess.
    [Theory]
    [InlineData("abc", null, true)] // no deploy recorded yet
    [InlineData(null, "abc", false)] // the source could not be read
    public void A_deploy_is_due_when_never_recorded_and_never_on_no_source(string? current, string? lastDeployed, bool due)
        => Assert.Equal(due, DeploySource.IsDue(current, lastDeployed));

    // A moved file is a changed context even with identical bytes: decision-one-source-fingerprint-decides-whether-a-step-rebuilds.
    [Fact]
    public void AMovedFileFingerprintsDifferently()
    {
        using var a = new Tree(("Dockerfile", "FROM base"), ("src/app.py", "print(1)"));
        using var b = new Tree(("Dockerfile", "FROM base"), ("lib/app.py", "print(1)"));

        Assert.NotEqual(SourceFingerprint.Of(a.Root), SourceFingerprint.Of(b.Root));
    }

    // A NEW FILE IS A CHANGE even when nothing existing moved or was edited.
    [Fact]
    public void AnAddedFileFingerprintsDifferently()
    {
        using var a = new Tree(("Dockerfile", "FROM base"));
        using var b = new Tree(("Dockerfile", "FROM base"), ("extra.txt", ""));

        Assert.NotEqual(SourceFingerprint.Of(a.Root), SourceFingerprint.Of(b.Root));
    }

    // Build output is not source, since dotnet publish stamps every assembly: decision-one-source-fingerprint-decides-whether-a-step-rebuilds.
    [Fact]
    public void BuildOutputDoesNotChangeTheFingerprint()
    {
        using var a = new Tree(("Program.cs", "class P {}"));
        using var b = new Tree(
            ("Program.cs", "class P {}"),
            ("bin/Debug/app.dll", "compiled at 10:04:11"),
            ("obj/project.assets.json", "{}"));

        Assert.Equal(
            SourceFingerprint.Of(a.Root, SourceFingerprint.BuildOutputDirectories),
            SourceFingerprint.Of(b.Root, SourceFingerprint.BuildOutputDirectories));
    }

    // The tag is short enough to read in a registry listing and long enough not to collide.
    [Fact]
    public void TheShortFingerprintIsATagLengthOfHex()
    {
        using var tree = new Tree(("Dockerfile", "FROM base"));

        string tag = SourceFingerprint.Short(tree.Root);

        Assert.Equal(SourceFingerprint.TagLength, tag.Length);
        Assert.Matches("^[0-9a-f]+$", tag);
    }

    // The call handler's skip compares against an application setting the engine writes and reads back, because OneDeploy discards the deployment message.
    [Theory]
    [InlineData("7c1312577e66", "7c1312577e66", true)] // this source recorded
    [InlineData("7c1312577e66", "111111111111", false)] // another source recorded
    [InlineData(null, "7c1312577e66", false)] // nothing recorded: a first run, or a run that failed before recording
    [InlineData("", "7c1312577e66", false)] // an empty setting
    [InlineData("   ", "7c1312577e66", false)] // blank: the shape an app setting takes when something cleared it
    public void OnlyTheRecordedFingerprintOfThisSourceIsSkipped(string? recorded, string fingerprint, bool expected)
    {
        Assert.Equal(expected, DeployAzureCallHandlerCode.Matches(recorded, fingerprint));
    }

    // ---- the call handler's fingerprint covers the source it links ---------------------------------

    // Shaped like eve-functions: Windows separators, a wildcard in the file name, and an Exclude beside the Include.
    private const string LinkingProject = """
        <Project Sdk="Microsoft.NET.Sdk">
          <ItemGroup>
            <Compile Include="..\shared\Data\*.cs" LinkBase="Shared\Data" />
            <Compile Include="..\shared\Providers\*.cs" Exclude="..\shared\Providers\Speech.cs" />
            <Compile Include="..\shared\Root.cs" />
          </ItemGroup>
        </Project>
        """;

    private static Tree LinkingTree(string dataSource = "class D {}", string speechSource = "class S {}", string unlinkedSource = "class U {}")
        => new(
            ("app/app.csproj", LinkingProject),
            ("app/Program.cs", "class P {}"),
            ("app/bin/Debug/app.dll", "compiled"),
            ("shared/Data/Record.cs", dataSource),
            ("shared/Providers/Client.cs", "class C {}"),
            ("shared/Providers/Speech.cs", speechSource),
            ("shared/Root.cs", "class R {}"),
            ("shared/Unlinked/Window.cs", unlinkedSource));

    private static string ProjectFingerprint(Tree tree)
        => SourceFingerprint.OfProject(Path.Combine(tree.Root, "app", "app.csproj"), SourceFingerprint.BuildOutputDirectories);

    // The functions compile eve-interface's Data and Providers, so an edit there must change the fingerprint and republish.
    [Fact]
    public void AnEditToLinkedSourceChangesTheProjectFingerprint()
    {
        using var before = LinkingTree();
        using var after = LinkingTree(dataSource: "class D { int changed; }");

        Assert.NotEqual(ProjectFingerprint(before), ProjectFingerprint(after));
    }

    // What the project does not compile does not move it: an excluded file, a file no Include names, and build output.
    [Theory]
    [InlineData("speech")] // named by the Exclude beside a wildcard Include
    [InlineData("unlinked")] // in the shared tree and named by no Include
    public void SourceTheProjectDoesNotCompileLeavesTheFingerprintAlone(string changed)
    {
        using var before = LinkingTree();
        using var after = changed == "speech"
            ? LinkingTree(speechSource: "class S { int changed; }")
            : LinkingTree(unlinkedSource: "class U { int changed; }");

        Assert.Equal(ProjectFingerprint(before), ProjectFingerprint(after));
    }

    // The linked set is what the Includes name, after the Exclude, and nothing inside the project folder.
    [Fact]
    public void TheLinkedFilesAreTheIncludesLessTheExcludes()
    {
        using var tree = LinkingTree();

        var linked = SourceFingerprint.LinkedCompileFiles(Path.Combine(tree.Root, "app", "app.csproj"))
            .Select(file => Path.GetRelativePath(tree.Root, file).Replace('\\', '/'))
            .ToArray();

        Assert.Equal(["shared/Data/Record.cs", "shared/Providers/Client.cs", "shared/Root.cs"], linked);
    }

    // A named file that is not there is refused, because a fingerprint that quietly left it out would skip a publish the build needs.
    [Fact]
    public void ALinkedFileThatIsMissingIsRefused()
    {
        using var tree = new Tree(
            ("app/app.csproj", "<Project><ItemGroup><Compile Include=\"..\\shared\\Gone.cs\" /></ItemGroup></Project>"),
            ("app/Program.cs", "class P {}"));

        Assert.Throws<InvalidOperationException>(() => ProjectFingerprint(tree));
    }

    // The real eve-functions project, read the way the publish step reads it: its linked Providers are hashed.
    [Fact]
    public void TheCallHandlerFingerprintCoversTheProvidersItLinks()
    {
        string? root = RepositoryFolder.FindUpward("eve.slnx")!;
        Assert.NotNull(root);

        var linked = SourceFingerprint.LinkedCompileFiles(Path.Combine(root!, "eve-functions", "eve-functions.csproj"))
            .Select(file => Path.GetRelativePath(root!, file).Replace('\\', '/'))
            .ToArray();

        Assert.Contains("eve-interface/Providers/GenerateClient.cs", linked);
        Assert.Contains("eve-interface/Data/PrepareConversation.cs", linked);
    }

    // Case is not close enough: a fingerprint differing in case was not written by SourceFingerprint, so it is no evidence about what is deployed.
    [Fact]
    public void AFingerprintRecordedInAnotherCaseIsNotSkipped()
    {
        Assert.False(DeployAzureCallHandlerCode.Matches("7C1312577E66", "7c1312577e66"));
    }

    // Wait only after a grant was actually created, because re-PUTting an existing assignment answers 201 rather than 409.
    [Fact]
    public void OnlyANewGrantNeedsPropagationTime()
    {
        Assert.True(new RoleGrant(RoleGrantOutcome.Granted, "created").NeedsPropagation);
        Assert.False(new RoleGrant(RoleGrantOutcome.AlreadyHeld, "already held").NeedsPropagation);
    }

    // A grant that failed is not a grant to wait for either, and it is not a success.
    [Fact]
    public void ARefusedGrantIsNeitherSuccessfulNorWaitedFor()
    {
        var refused = new RoleGrant(RoleGrantOutcome.Refused, "403");

        Assert.False(refused.Ok);
        Assert.False(refused.NeedsPropagation);
    }

    // An identity that already holds the role is a success. It is the ordinary second-deploy answer,
    // and a step that treated it as a failure would report the steady state as broken.
    [Fact]
    public void AlreadyHeldIsASuccess()
    {
        Assert.True(new RoleGrant(RoleGrantOutcome.AlreadyHeld, "already held").Ok);
        Assert.True(new RoleGrant(RoleGrantOutcome.Granted, "created").Ok);
    }

    // A throwaway directory tree, so the fingerprint is exercised against real files rather than
    // against a description of some.
    private sealed class Tree : IDisposable
    {
        public Tree(params (string Path, string Content)[] files)
        {
            Root = Path.Combine(Path.GetTempPath(), "eve-fingerprint-" + Guid.NewGuid().ToString("N"));

            foreach (var (path, content) in files)
            {
                string full = Path.Combine(Root, path.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, content);
            }

            Directory.CreateDirectory(Root);
        }

        public string Root { get; }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Root))
                    Directory.Delete(Root, recursive: true);
            }
            catch (IOException)
            {
                // A temp tree that outlives the test is untidy, not wrong.
            }
        }
    }
}

// Deployment skip decisions are exercised through the returned comparisons and states.
public sealed class DeploySkipUnchangedTests
{
    // A step that found Azure already matching reads as matched, not as a skip; a skip for a reason that matters keeps the word Skipped.
    [Theory]
    [InlineData(true, false, " Already matched: Words_Treebank, Words_WordNet.", "every skip found the tables already matching")]
    [InlineData(false, true, " Skipped: Anthropic Admin Key.", "a skip for a reason the person should read")]
    [InlineData(true, true, " Already matched: Words_Treebank, Words_WordNet. Skipped: Anthropic Admin Key.", "both kinds in one run")]
    [InlineData(false, false, "", "nothing skipped")]
    public void AStepThatAlreadyMatchedIsNamedApartFromASkip(bool matched, bool skipped, string expected, string equivalenceClass)
    {
        var steps = new List<(string Title, bool AlreadyMatched)>();
        if (matched)
            steps.AddRange([("Words_Treebank", true), ("Words_WordNet", true)]);
        if (skipped)
            steps.Add(("Anthropic Admin Key", false));

        Assert.True(DeploySkipSummary.Clauses(steps) == expected, equivalenceClass);
        Assert.True(DeployStepResult.SkippedAsAlreadyMatched("20,515 rows already match").AlreadyMatched);
        Assert.True(DeployStepResult.SkippedAsAlreadyMatched("20,515 rows already match").WasSkipped);
        Assert.False(DeployStepResult.Skipped("the key is unset").AlreadyMatched);
    }

    private static string Module(string name, string body, params string[] dependsOn)
        => "{\"type\":\"Microsoft.Resources/deployments\",\"apiVersion\":\"2022-09-01\",\"name\":\"[format('{0}-" + name + "', parameters('namePrefix'))]\","
            + "\"properties\":{\"template\":{\"body\":\"" + body + "\"},\"parameters\":{\"toolNamePrefix\":{\"value\":\"[parameters('toolNamePrefix')]\"}}},"
            + "\"dependsOn\":[" + string.Join(",", dependsOn.Select(Reference)) + "]}";

    private static string Reference(string name) => "\"[resourceId('Microsoft.Resources/deployments', format('{0}-" + name + "', parameters('namePrefix')))]\"";

    private static string Chain(string middleBody)
        => "{\"resources\":[" + Module("schema", "s") + "," + Module("tool-a", middleBody, "schema") + "," + Module("tool-b", "b", "tool-a") + "]}";

    private static readonly Dictionary<string, string> ChainParameters = new() { ["namePrefix"] = "evetest", ["toolNamePrefix"] = "evetest_" };

    private static List<string> DependsOn(JsonObject template, string name)
        => template["resources"]!.AsArray().First(r => r!["name"]!.GetValue<string>().Contains($"-{name}'", StringComparison.Ordinal))!["dependsOn"]!.AsArray().Select(d => d!.GetValue<string>()).ToList();

    // The gateway's chain of 92 modules costs about 7 s each, so a republish writes only the modules whose digest moved, and the chain's order holds for those.
    [Theory]
    [InlineData("a", 3, "nothing kept, as on the first run or a new server: every module is written")]
    [InlineData("a", 0, "nothing changed: no module is written")]
    [InlineData("a2", 1, "one tool changed: it alone is written")]
    public void OnlyTheModulesThatChangedAreWritten(string middleBody, int written, string equivalenceClass)
    {
        var first = ArmTemplateDeployment.KeepChangedModules(Chain("a"), ChainParameters, null);
        var published = written == 3 ? null : first.Digests.ToHashSet();
        var plan = ArmTemplateDeployment.KeepChangedModules(Chain(middleBody), ChainParameters, published);
        Assert.True(plan.Written.Count == written && plan.Total == 3 && plan.Template["resources"]!.AsArray().Count == written, equivalenceClass);
    }

    // A module whose neighbour before it is not written waits on what that neighbour waited on, so two writes never reach one API at once.
    [Fact]
    public void AModuleAfterOneNotWrittenWaitsOnWhatThatOneWaitedOn()
    {
        var first = ArmTemplateDeployment.KeepChangedModules(Chain("a"), ChainParameters, null);
        var changedLast = "{\"resources\":[" + Module("schema", "s2") + "," + Module("tool-a", "a", "schema") + "," + Module("tool-b", "b2", "tool-a") + "]}";
        var plan = ArmTemplateDeployment.KeepChangedModules(changedLast, ChainParameters, first.Digests.ToHashSet());
        Assert.Equal(2, plan.Written.Count);
        Assert.Equal(new[] { "[resourceId('Microsoft.Resources/deployments', format('{0}-schema', parameters('namePrefix')))]" }, DependsOn(plan.Template, "tool-b"));
    }

    // A parameter's value is part of what a module publishes, so another tool prefix writes every module that names it.
    [Fact]
    public void AParameterAModuleNamesMovesItsDigest()
    {
        var first = ArmTemplateDeployment.KeepChangedModules(Chain("a"), ChainParameters, null);
        var plan = ArmTemplateDeployment.KeepChangedModules(Chain("a"), new Dictionary<string, string> { ["namePrefix"] = "evetest", ["toolNamePrefix"] = "other_" }, first.Digests.ToHashSet());
        Assert.Equal(3, plan.Written.Count);
    }

    // The digests are trusted only beside the publish they were written with, since a build without them rewrites the gateway and leaves them stale.
    [Theory]
    [InlineData(null, "p1", 0, "no named value yet")]
    [InlineData("", "p1", 0, "an empty named value")]
    [InlineData("for:p1 0a1b2c3d 4e5f6a7b", "p1", 2, "two digests kept beside the last publish")]
    [InlineData("for:p0 0a1b2c3d 4e5f6a7b", "p1", 0, "another build published since, so none are trusted")]
    [InlineData("0a1b2c3d 4e5f6a7b", "p1", 0, "kept before they were tagged")]
    [InlineData("for:p1 0a1b2c3d", null, 0, "no publish recorded")]
    public void TheDigestsKeptAreReadBackAsASet(string? value, string? lastPublished, int count, string equivalenceClass)
        => Assert.True((DeployApiManagementMcpServer.PublishedModules(value, lastPublished)?.Count ?? 0) == count, equivalenceClass);

    // What is written is what is read back while nothing else has published.
    [Fact]
    public void TheDigestsWrittenAreReadBackBesideTheirPublish()
        => Assert.Equal(2, DeployApiManagementMcpServer.PublishedModules(DeployApiManagementMcpServer.PublishedModulesValue("p1", new[] { "0a1b2c3d", "4e5f6a7b" }), "p1")!.Count);
}

public sealed class DeployProvenanceTests
{

    // ---- bulk loads ------------------------------------------------------------------------------------

    // A bulk load is done only when Data Explorer says its operation completed, and a throttled one is sent again, since Data Explorer stopped it unrun.
    [Theory]
    // Finished well: the load goes on.
    [InlineData("Completed", OperationOutcome.Completed, "completed")]
    // Still working: keep waiting.
    [InlineData("InProgress", OperationOutcome.Running, "in progress")]
    // Stopped at the ingestion limit: send it again, not wait on it.
    [InlineData("Throttled", OperationOutcome.Throttled, "throttled")]
    // Anything else is a failure, named.
    [InlineData("Failed", OperationOutcome.Failed, "failed")]
    public void ABulkLoadIsDoneOnlyWhenItsOperationCompletes(string state, OperationOutcome expected, string equivalenceClass)
        => Assert.True(BulkIngestCommands.Outcome(state) == expected, equivalenceClass);

    // A throttled load is sent again after a wait that doubles to five minutes, and fails once the waits are spent, rather than waiting for ever.
    [Theory]
    [InlineData(1, 15)]   // the first throttle waits briefly
    [InlineData(3, 60)]   // the wait doubles
    [InlineData(10, 300)] // the last allowed wait is capped at five minutes
    [InlineData(11, -1)]  // past the ceiling there is no wait: the load fails
    public void A_throttled_load_waits_longer_each_time_then_gives_up(int throttled, int expectedSeconds)
        => Assert.Equal(expectedSeconds < 0 ? null : TimeSpan.FromSeconds(expectedSeconds), BulkIngestCommands.ThrottleWait(throttled));

    // A bulk command's wait says its state in words, Data Explorer's own status where it gives one, and the time waited.
    [Theory]
    [InlineData("Scheduled", "", 492, "reading x: Scheduled, waiting for Data Explorer to start it, elapsed 8:12")] // queued, no status
    [InlineData("InProgress", "Ingesting 3 of 5 blobs.", 65, "reading x: Running, Ingesting 3 of 5 blobs, elapsed 1:05")]           // running, its status kept
    public void A_bulk_wait_says_what_it_waits_on(string state, string status, int seconds, string expected)
        => Assert.Equal(expected, BulkIngestCommands.WaitLine("reading x", state, status, TimeSpan.FromSeconds(seconds)));

    // A throttle says when the load is sent again and how many tries are left, so a long wait reads as progress and not as stuck.
    [Fact]
    public void A_throttle_says_when_it_sends_again()
        => Assert.Equal("reading x: Throttled at Data Explorer's ingestion limit, sending again in 30s, attempt 3 of 11, elapsed 1:05",
            BulkIngestCommands.ThrottledLine("reading x", 2, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(65)));

    // A file from this machine goes to the storage the cluster lends: its ingest endpoint, a lent container, and the file inside it signed by the container's signature.
    [Fact]
    public void AnUploadGoesIntoAContainerTheClusterLends()
    {
        string response = """{"Tables":[{"TableName":"Table_0","Columns":[{"ColumnName":"ResourceTypeName"},{"ColumnName":"StorageRoot"}],"Rows":[["SecuredReadyForAggregationQueue","https://q.queue.core.windows.net/x?sig=a"],["TempStorage","https://t.blob.core.windows.net/temp?sv=1&sig=b"]]}]}""";
        var roots = BulkIngestCommands.TempStorageRoots(KustoTable.Read(response));

        Assert.Equal("https://ingest-evedec.westus3.kusto.windows.net", BulkIngestCommands.IngestionEndpoint("https://evedec.westus3.kusto.windows.net"));
        Assert.Equal(["https://t.blob.core.windows.net/temp?sv=1&sig=b"], roots);
        Assert.Equal("https://t.blob.core.windows.net/temp/file.json?sv=1&sig=b", BulkIngestCommands.BlobAddress(roots[0], "file.json"));
    }

    // Every block id is the same length, as storage requires, and the list names them in order.
    [Fact]
    public void AnUploadsBlocksAreNamedAlikeAndListedInOrder()
    {
        var ids = new[] { 0, 9, 341 }.Select(BulkIngestCommands.BlockId).ToArray();

        Assert.Single(ids.Select(id => id.Length).Distinct());
        Assert.Contains($"<Latest>{ids[0]}</Latest><Latest>{ids[1]}</Latest><Latest>{ids[2]}</Latest>", BulkIngestCommands.BlockListBody(ids), StringComparison.Ordinal);
    }

    // A signed address is a credential, so the signature never reaches a log line, and an address without one is left alone.
    [Theory]
    [InlineData("ingest failed for https://t.blob.core.windows.net/temp/f.json?sv=1&sig=secret here", "ingest failed for https://t.blob.core.windows.net/temp/f.json?<signature removed> here", "a signed address")]
    [InlineData("no address at all", "no address at all", "text with no address")]
    public void AnUploadsSignatureNeverReachesALogLine(string text, string expected, string equivalenceClass)
        => Assert.True(BulkIngestCommands.RemoveSignatures(text) == expected, equivalenceClass);
}

public sealed class RepositoryFolderTests
{
    private static string TempDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), "eve-repository-folder-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    // A build inside the clone must search above itself first, as it always has, and the folder it was built from only after.
    [Fact]
    public void TheBinaryComesFirstAndTheBuiltFromFolderLast()
        => Assert.Equal(["C:\\repo\\bin", "C:\\work", "C:\\repo"], RepositoryFolder.SearchStarts("C:\\repo\\bin", "C:\\work", "C:\\repo"));

    // The working directory is usually the binary's own, and a stamp may be absent; neither should be searched twice or as an empty path.
    [Fact]
    public void ARepeatedOrBlankStartIsNoStart()
        => Assert.Equal(["C:\\repo\\bin"], RepositoryFolder.SearchStarts("C:\\repo\\bin", "c:\\REPO\\bin", " "));

    // An installed package has no clone above it, so the file has to be found from a later start; this is the case packaging needs.
    [Fact]
    public void AFileNotAboveTheFirstStartIsFoundFromALaterOne()
    {
        string installed = TempDirectory();
        string clone = TempDirectory();
        try
        {
            string deep = Directory.CreateDirectory(Path.Combine(installed, "WindowsApps", "eve")).FullName;
            File.WriteAllText(Path.Combine(clone, "appsettings.json"), "{}");
            string below = Directory.CreateDirectory(Path.Combine(clone, "eve-interface")).FullName;

            Assert.Equal(clone, RepositoryFolder.FindUpward([deep, below], "appsettings.json"));
        }
        finally
        {
            Directory.Delete(installed, true);
            Directory.Delete(clone, true);
        }
    }

    // With no clone anywhere the callers say so in their own words, so the search must answer nothing rather than a guess.
    [Fact]
    public void NoStartHoldingTheFileFindsNothing()
    {
        string empty = TempDirectory();
        try
        {
            Assert.Null(RepositoryFolder.FindUpward([empty], "eve-" + Guid.NewGuid().ToString("N") + ".slnx"));
        }
        finally
        {
            Directory.Delete(empty, true);
        }
    }

    // Only eve-interface.csproj stamps the folder; an assembly it did not stamp, as this one, adds no start.
    [Fact]
    public void AnUnstampedAssemblyWasBuiltFromNowhere()
        => Assert.Null(RepositoryFolder.BuiltFrom(typeof(RepositoryFolderTests).Assembly));
}

public sealed class DesktopPackageTests
{
    // A failed Update says why: MSBuild's first error, else the last line that is not a tool's banner.
    [Theory]
    [InlineData("build the package\nMainWindow.xaml(880,5): error WMC0001: Unknown member\nThe package did not build.", "MainWindow.xaml(880,5): error WMC0001: Unknown member", "a build error")]
    [InlineData("moved the clone\nCopyright (C) Microsoft Corporation. All rights reserved.", "moved the clone", "a banner last")]
    [InlineData("git could not fetch, so the clone was not pulled.", "git could not fetch, so the clone was not pulled.", "one plain line")]
    public void A_failed_update_says_why(string output, string expected, string equivalenceClass)
        => Assert.True(DesktopPackage.LastLine(output) == expected, equivalenceClass);

    // An update stopped at its limit once said only that, so nobody could tell what it had been doing for twenty minutes.
    [Theory]
    [InlineData(20, "pulled 2 commit(s)\nbuild the package", "publish-package.ps1 did not finish within 20 minutes and was stopped, the last it said: build the package", "stopped in a build")]
    [InlineData(1, "", "publish-package.ps1 did not finish within a minute and was stopped.", "stopped before it said anything")]
    public void An_update_stopped_at_its_limit_says_what_it_was_doing(int minutes, string output, string expected, string equivalenceClass)
        => Assert.True(DesktopPackage.StoppedAtItsLimit(TimeSpan.FromMinutes(minutes), output) == expected, equivalenceClass);

    // A pull the script held back is what Update says, never "eve is current" over it.
    [Theory]
    [InlineData("The clone has uncommitted changes (appsettings.json), so 2 newer commit(s) were not pulled.", true, "uncommitted changes")]
    [InlineData("The clone could not move to 202612031747, so it stays on main.", true, "no move")]
    [InlineData("pulled 2 commit(s)", false, "a pull that happened")]
    public void A_held_back_pull_is_named(string line, bool heldBack, string equivalenceClass)
        => Assert.True(DesktopPackage.HeldBack(line) == heldBack, equivalenceClass);

    // Update hands the script what the person chose on Update, so the clone follows the newest push or main and nothing chooses for them.
    [Theory]
    [InlineData(UpdateTrack.Latest, "latest", "the newest push, the open branch when there is one")]
    [InlineData(UpdateTrack.Main, "main", "main alone")]
    public void Update_follows_what_the_person_chose(UpdateTrack track, string expected, string equivalenceClass)
    {
        var arguments = DesktopPackage.ScriptArguments("C:\\eve", pull: true, track);
        Assert.True(arguments[^2] == "-Track" && arguments[^1] == expected, equivalenceClass);
    }

    // The build number a merge bumps is what decides whether Deploy All packages again, so it must be read from the manifest's Identity.
    [Fact]
    public void TheSourceBuildIsTheManifestIdentitysVersion()
        => Assert.Equal("1.2026.1202.758", DesktopPackage.ManifestVersion(System.Xml.Linq.XDocument.Parse(
            "<Package xmlns=\"http://schemas.microsoft.com/appx/manifest/foundation/windows10\"><Identity Name=\"eve\" Publisher=\"CN=adoe\" Version=\"1.2026.1202.758\" /></Package>")));

    // The same build already published needs no Release build, which is the slowest one in the repository.
    [Fact]
    public void TheSameBuildAlreadyPublishedIsCurrent()
        => Assert.Equal(DeployStepPresenceState.Exists, DesktopPackage.Compare("1.2026.1202.758", "1.2026.1202.758", "C:\\repos\\maas-packages").State);

    // A merge moves the build number, and that alone is what sends a new package to the installed eve.
    [Fact]
    public void ANewerSourceBuildIsMissing()
        => Assert.Equal(DeployStepPresenceState.Missing, DesktopPackage.Compare("1.2026.1203.900", "1.2026.1202.758", "C:\\repos\\maas-packages").State);

    // A folder with no package or no App Installer file holds nothing an installed eve could update from.
    [Fact]
    public void NothingPublishedIsMissing()
    {
        string folder = Path.Combine(Path.GetTempPath(), "maas-packages-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, DesktopPackage.AppInstallerFileName), "<AppInstaller Version=\"1.2026.1202.758\" />");

            Assert.Null(DesktopPackage.PublishedVersion(folder));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    // App Installer reads the package from outside the app, so it goes beside the clone and not into AppData, where a packaged app's writes stay private.
    [Fact]
    public void ThePackageGoesBesideTheClone()
        => Assert.Equal(Path.Combine(Path.GetTempPath(), "maas-packages"), DesktopPackage.OutputFolder(Path.Combine(Path.GetTempPath(), "eve")));
}

public sealed class DesktopUpdateTests
{
    // The Update bar names what an offered build brings: every CHANGELOG title newer than the build running, newest first, and none it already has.
    [Theory]
    [InlineData("1.2026.1209.1513", "Sonnet judges|fold_chunks")] // two rounds newer than the one running
    [InlineData("1.2026.1209.1534", "")] // running the newest: nothing to name
    [InlineData("not a build", "")] // an unreadable running build names nothing rather than everything
    public void The_update_bar_names_what_the_offered_build_brings(string running, string expected)
    {
        const string changelog = "# Changelog\n\n### 2026-12-09 · Build 1.2026.1209.1534 · Sonnet judges\n\ntext\n\n### 2026-12-09 · Build 1.2026.1209.1528 · fold_chunks\n\n### 2026-12-09 · Build 1.2026.1209.1513 · the fold\n";
        Assert.Equal(expected, string.Join("|", maas.Data.ChangelogTitles.Since(changelog, running)));
    }

    // The bar says the first thing left, since each needs the one before it: a newer build, then tests not passed on this one, then a deploy.
    [Theory]
    [InlineData("1.2026.1204.1700", "src", "src", true, "pub", "pub", PendingKind.Update, "a newer build, ahead of all else")]
    [InlineData("1.2026.1204.1635", "src", "old", true, "pub", "old", PendingKind.Test, "tests not yet run on this build")]
    [InlineData(null, "src", "src", false, "pub", "old", PendingKind.Test, "tests that failed, before the deploy they hold back")]
    [InlineData(null, "src", "src", true, "pub", "old", PendingKind.Deploy, "a deploy Azure has not taken")]
    [InlineData(null, "src", "src", true, "pub", "pub", PendingKind.None, "nothing left, so no bar")]
    public void TheBarSaysTheFirstThingLeft(string? offered, string testSource, string tested, bool passed, string deploySource, string deployed, PendingKind kind, string equivalenceClass)
        => Assert.True(PendingWork.Decide(offered, "202612041700", "1.2026.1204.1635", testSource, tested, passed, deploySource, deployed).Kind == kind, equivalenceClass);

    // A deploy that already ran on this build and did not finish waits on a press, so a failing row is not deployed again every minute and a half.
    [Theory]
    [InlineData(null, true, "a deploy not yet tried on this build counts down")]
    [InlineData("old", true, "a deploy tried on an earlier build counts down")]
    [InlineData("pub", false, "a deploy that ran on this build and failed waits on a press")]
    public void AFailedDeployWaitsOnAPress(string? attempted, bool counts, string equivalenceClass)
        => Assert.True(PendingWork.Decide(null, "main", "1.2026.1204.1635", "src", "src", true, "pub", "old", attempted).Counts == counts, equivalenceClass);

    // A waiting build says when it installs, minutes with no leading zero, and that it waits when a run is in progress.
    [Theory]
    [InlineData(161, false, "Build 1.2026.1206.1731: updating in 2:41")] // counting down
    [InlineData(-5, false, "Build 1.2026.1206.1731: updating in 0:00")] // due, never negative
    [InlineData(100, true, "Build 1.2026.1206.1731: updating when the run in progress ends")] // held by a run
    public void AWaitingBuildSaysWhenItInstalls(int secondsLeft, bool busy, string shown)
        => Assert.Equal(shown, PendingWork.Countdown("Build 1.2026.1206.1731", TimeSpan.FromSeconds(secondsLeft), busy));

    // A pending deploy counts down too, over the same minute as an update, so the bar always says when the next thing starts.
    [Theory]
    [InlineData(59, false, "Build 1.2026.1211.1705: deploying in 0:59")] // counting down
    [InlineData(100, true, "Build 1.2026.1211.1705: deploying when the run in progress ends")] // held by a run
    public void APendingDeploySaysWhenItStarts(int secondsLeft, bool busy, string shown)
    {
        Assert.Equal(shown, PendingWork.Countdown("Build 1.2026.1211.1705", TimeSpan.FromSeconds(secondsLeft), busy, PendingKind.Deploy));
        Assert.Equal(TimeSpan.FromMinutes(1), PendingWork.Wait(PendingKind.Deploy));
    }

    // While the update itself runs the bar says so in its title and names the build, with nothing to press.
    [Theory]
    [InlineData("1.2026.1206.1731", "Build 1.2026.1206.1731")] // the offered build is known
    [InlineData(null, "a newer build")] // started before any build was offered
    public void AnUpdateUnderWaySaysUpdating(string? build, string message)
    {
        var work = PendingWork.Updating(build);
        Assert.Equal(("UPDATING:", message, string.Empty), (work.Title, work.Message, work.Action));
    }

    // A newer build is offered with Update Later, since it installs on its own unless put off.
    [Fact]
    public void ANewerBuildIsOfferedWithUpdateLater()
        => Assert.Equal(PendingWork.UpdateLater, PendingWork.Decide("1.2026.1206.1731", "main", "1.2026.1206.1719", null, null, true, null, null).Action);

    // The look for a newer build reads its one line, "available <build> on <branch>", and anything else is no offer, never a guess.
    [Theory]
    [InlineData("available 1.2026.1204.1635 on 202612041635\r\n", "1.2026.1204.1635", "202612041635", "the open branch, with Windows' line end")]
    [InlineData("eve 1.2026.1204.1600\navailable 1.2026.1204.1600 on main\n", "1.2026.1204.1600", "main", "main, after another line")]
    [InlineData("git could not fetch, so no newer build could be looked for.", null, null, "a look that failed")]
    public void TheLookForANewerBuildReadsItsLine(string output, string? build, string? branch, string equivalenceClass)
        => Assert.True(UpdateOffer.Read(output) is var offer && offer?.Build == build && offer?.Branch == branch, equivalenceClass);

    // A push the installed eve has not run yet is what makes her install and open again.
    [Fact]
    public void ALaterPublishedBuildIsNewer()
        => Assert.True(DesktopPackage.IsNewer("1.2026.1203.905", "1.2026.1202.758"));

    // The build she is already running must never close her for nothing.
    [Fact]
    public void TheRunningBuildIsNotNewer()
        => Assert.False(DesktopPackage.IsNewer("1.2026.1202.758", "1.2026.1202.758"));

    // A missing or damaged App Installer file must never be read as an update.
    [Fact]
    public void AnUnreadableBuildIsNeverNewer()
        => Assert.False(DesktopPackage.IsNewer(null, "1.2026.1202.758"));

    // The parts compare as numbers, since a build cut at 9:05 is 905 and one cut at 10:12 is 1012.
    [Fact]
    public void BuildPartsCompareAsNumbersNotText()
        => Assert.True(DesktopPackage.IsNewer("1.2026.1202.1012", "1.2026.1202.905"));
}

// Every name the engine composes must be one Azure accepts for its resource type.
public sealed class DeployNamingAndCascadeTests
{
    // Every name the engine composes is checked against its type's rule, so an illegal prefix fails in the suite and not minutes into a deploy.
    // The storage account is not here, because a person creates it and declares the name.
    public static TheoryData<AzureResourceKind, string> EveryComposedName()
    {
        var context = DeployContexts.Create();

        return new TheoryData<AzureResourceKind, string>
        {
            { AzureResourceKind.ResourceGroup, context.PermanentResourceGroupName },

            // The factory, whose name is globally unique and takes single hyphens only between letters and digits.
            { AzureResourceKind.DataFactory, context.DataFactoryName }
        };
    }

    // A name Azure would refuse fails here rather than halfway through Deploy All.
    [Theory]
    [MemberData(nameof(EveryComposedName))]
    public void EveryNameIsLegalForItsResourceType(AzureResourceKind kind, string name)
    {
        Assert.True(
            AzureResourceNaming.IsLegal(kind, name, out string? problem),
            $"{kind} name '{name}' would be rejected by Azure: {problem}");
    }

    // Every permanent name comes from the one prefix, so changing it changes them all.
    [Fact]
    public void ChangingThePrefixChangesBothPermanentNames()
    {
        var renamed = DeployContexts.Create() with { PermanentPrefix = "atlas" };

        Assert.Equal("atlas", renamed.PermanentResourceGroupName);
        Assert.Equal("atlasfunc", renamed.CallHandlerName);
    }

    // The instance GitHub deploys composes every name from its own prefix and storage, so a row run for it can touch nothing of the desktop's.
    [Fact]
    public void TheGitHubDeployInstanceComposesEveryNameFromItsOwnPrefix()
    {
        var desktop = DeployContexts.Create() with { PermanentPrefix = "maas", DeclaredStorageAccountName = "maasstorage", GitHubDeployPrefix = "eve", GitHubDeployStorageAccountName = "evestorage" };
        var instance = desktop.ForGitHubDeploy();

        Assert.Equal("eve", desktop.GitHubDeployResourceGroupName);
        Assert.Equal(("eve", "eve", "evekv", "evefunc", "eveappregistration", "evestorage"),
            (instance.PermanentPrefix, instance.PermanentResourceGroupName, instance.KeyVaultName, instance.CallHandlerName, instance.ApplicationRegistrationName, instance.CallHandlerStorageName));
        Assert.Equal("maas", desktop.PermanentResourceGroupName);

        // A declared group keeps its name while every resource and the directory's names follow the prefix, so a new group never needs a new sign-in.
        var renamed = (desktop with { GitHubDeployDeclaredResourceGroupName = "everg" }).ForGitHubDeploy();
        Assert.Equal(("everg", "evekv", "evefunc", "eveappregistration", "eveusers"),
            (renamed.PermanentResourceGroupName, renamed.KeyVaultName, renamed.CallHandlerName, renamed.ApplicationRegistrationName, DeployEveUsers.Name(renamed)));
    }

    // A test instance's name check asks only for the names it makes, since prod's cluster, gateway and namespace answer in DNS by design and
    // would be read as a stranger's; prod asks for all seven.
    [Fact]
    public void ATestInstanceChecksOnlyTheNamesItMakes()
    {
        var prod = DeployContexts.Create() with { PermanentPrefix = "eve", DeclaredResourceGroupName = "everg" };
        var test = prod with { PermanentPrefix = "evetest", DeclaredResourceGroupName = "evetestrg", SharedParentsPrefix = "eve", SharedParentsResourceGroupName = "everg" };

        Assert.Equal(7, maas.DeployFromGitHub.CheckNames.For(prod).Count);
        Assert.Equal(new[] { "Key Vault", "Storage Account", "Function App", "Foundry" }, maas.DeployFromGitHub.CheckNames.For(test).Select(name => name.Resource));

        // A further copy uses the first copy's storage account, which answers too, so test02's first try stopped at its name.
        var further = (DeployContexts.Prod() with { TestCopies = ["test02"] }).AsTestCopy("test02")!.ForGitHubDeploy();
        Assert.Equal(new[] { "Key Vault", "Function App", "Foundry" }, maas.DeployFromGitHub.CheckNames.For(further).Select(name => name.Resource));
    }

    // In Flight splits GitHub's row of open pull requests on its bars and on each part's first colon, so the row is written oldest first, a title's
    // bars taken out, and a list with nothing open says none rather than nothing.
    [Theory]
    [InlineData("[]", "Pull requests open: none")] // nothing open
    [InlineData("[{\"number\":481,\"title\":\"Reruns | once\",\"check\":\"build and test passed\"},{\"number\":467,\"title\":\"Why: the device\",\"check\":\"build and test running\"}]",
        "Pull requests open | #467 build and test running: Why: the device | #481 build and test passed: Reruns / once")] // two, out of order, a bar and a colon in titles
    [InlineData("[{\"title\":\"no number\"}]", "Pull requests open: none")] // a row with no number is left out
    public void GitHubsOpenPullRequestsAreWrittenAsOneRowInFlightCanSplit(string list, string expected)
        => Assert.Equal(expected, maas.DeployFromGitHub.PullRequestReport.Line(maas.DeployFromGitHub.PullRequestReport.Read(list)));

    // A right to send one line to the live eve's Logs is a right to write any of her tables, so a try keeps its lines and main sends them.
    [Fact]
    public void OnlyATryKeepsItsLinesForMainToSend()
    {
        var copy = DeployContexts.TestCopy();

        Assert.Equal(Path.Combine("temp", "deploy", maas.DeployFromGitHub.TryLines.FileName), maas.DeployFromGitHub.TryLines.PathFor(copy, "temp"));
        Assert.Null(maas.DeployFromGitHub.TryLines.PathFor(DeployContexts.Prod(), "temp"));                     // the live eve's own deploy
        Assert.Null(maas.DeployFromGitHub.TryLines.PathFor(copy with { MainWritesFrontDoor = true }, "temp"));  // main, writing the copy's front door
        Assert.Null(maas.DeployFromGitHub.TryLines.PathFor(copy, null));                                        // off GitHub
    }

    // What a try kept comes back as it was said, but for the ids GitHub would have masked in its log, since the file can be downloaded by anybody.
    [Fact]
    public void ATrysLinesComeBackWithTheirIdsMasked()
    {
        var copy = DeployContexts.TestCopy() with { PublisherEmail = "alex@example.com" };
        string folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("n"));
        string path = maas.DeployFromGitHub.TryLines.PathFor(copy, folder)!;
        try
        {
            var refused = maas.DeployFromGitHub.DeployAll.Entry(maas.Data.LogLevels.Error, $"Deploy step a failed: /subscriptions/{copy.SubscriptionId}\nin {copy.TenantId}, ask Alex@example.com");
            maas.DeployFromGitHub.TryLines.Keep(path, [refused], copy);
            maas.DeployFromGitHub.TryLines.Keep(path, [maas.DeployFromGitHub.DeployAll.Entry(maas.Data.LogLevels.Info, "Try of evetest: up, passed, a change")], copy);

            var (lines, leftOut) = maas.DeployFromGitHub.TryLines.Read(File.ReadLines(path), ["evetest"], DateTimeOffset.UtcNow);

            Assert.Equal(0, leftOut);
            Assert.Equal([(maas.Data.LogLevels.Error, "Deploy step a failed: /subscriptions/***\nin ***, ask ***"), (maas.Data.LogLevels.Info, "Try of evetest: up, passed, a change")],
                lines.Select(line => (line.Level, line.Message)));
            Assert.Equal(refused.Timestamp, lines[0].Timestamp);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    // A branch writes the file, so main takes a time, a level and a message from it, and nothing that speaks for the live eve.
    [Theory]
    [InlineData("{\"Timestamp\":\"2026-12-25T06:00:00Z\",\"Level\":\"INFO\",\"Message\":\"Deploy of evetest: 106 of 106 rows done, 0 not\"}", "2026-12-25T06:00:00Z")] // a copy's own verdict
    [InlineData("{\"Timestamp\":\"2026-12-25T06:00:00Z\",\"Level\":\"INFO\",\"Message\":\"a row\",\"Type\":\"errors\",\"Source\":\"github\",\"TurnId\":\"t\"}", "2026-12-25T06:00:00Z")] // fields it may not choose are not read
    [InlineData("{\"Timestamp\":\"2027-06-01T00:00:00Z\",\"Level\":\"WARN\",\"Message\":\"a row\"}", "2026-12-25T06:30:00Z")] // a time that has not come
    [InlineData("{\"Level\":\"WARN\",\"Message\":\"a row\"}", "2026-12-25T06:30:00Z")] // no time, or one long past
    [InlineData("{\"Timestamp\":\"2026-12-25T06:00:00Z\",\"Level\":\"INFO\",\"Message\":\"Deploy of eve: 106 of 106 rows done, 0 not\"}", null)] // the live eve's verdict
    [InlineData("{\"Timestamp\":\"2026-12-25T06:00:00Z\",\"Level\":\"LOUD\",\"Message\":\"a row\"}", null)] // a level there is none of
    [InlineData("{\"Timestamp\":\"2026-12-25T06:00:00Z\",\"Level\":\"INFO\"}", null)] // no message
    [InlineData("$(curl evil) not json", null)] // not a line at all
    public void MainReadsATrysLinesAsTextAlone(string line, string? at)
    {
        var (lines, leftOut) = maas.DeployFromGitHub.TryLines.Read([line, ""], ["evetest", "evetest02"], DateTimeOffset.Parse("2026-12-25T06:30:00Z"));

        Assert.Equal(at is null ? 1 : 0, leftOut);
        Assert.Equal(at is null ? [] : [(DateTimeOffset.Parse(at), maas.Data.LogTypes.Deploy, maas.DeployFromGitHub.TryLines.Source, "")],
            lines.Select(kept => (kept.Timestamp, kept.Type, kept.Source, kept.TurnId)));
    }

    // A file as long as a branch likes neither floods Logs nor puts one endless row in them.
    [Fact]
    public void ATrysLinesAreCutAtTheirMost()
    {
        string line = System.Text.Json.JsonSerializer.Serialize(new { Timestamp = DateTimeOffset.UtcNow, Level = "INFO", Message = new string('a', maas.DeployFromGitHub.TryLines.LongestMessage + 1) });

        var (lines, leftOut) = maas.DeployFromGitHub.TryLines.Read(Enumerable.Repeat(line, maas.DeployFromGitHub.TryLines.MostLines + 3), [], DateTimeOffset.UtcNow);

        Assert.Equal((maas.DeployFromGitHub.TryLines.MostLines, 3), (lines.Count, leftOut));
        Assert.All(lines, kept => Assert.Equal(maas.DeployFromGitHub.TryLines.LongestMessage, kept.Message.Length));
    }

    // Prod and a test instance deploy into the shared parents' group at the same time, so the same step gives each its own deployment record there.
    [Theory]
    [InlineData("eve", "eveapim-mcp-server", "eve-eveapim-mcp-server")] // prod, a step's name gains the instance
    [InlineData("evetest", "eveapim-mcp-server", "evetest-eveapim-mcp-server")] // the test instance, the same step, another record
    [InlineData("evetest", "evetest-evedec-eventhubrecords", "evetest-evedec-eventhubrecords")] // already carrying the instance, kept
    public void EachInstanceHasItsOwnDeploymentInTheSharedGroup(string prefix, string step, string expected)
        => Assert.Equal(expected, ArmTemplateDeployment.SharedGroupDeploymentName(DeployContexts.Create() with { PermanentPrefix = prefix }, step));

    // Data Explorer refused the test database's "eventhubrecords" while prod held that name in the same cluster, so an instance sharing the cluster names its own.
    [Theory]
    [InlineData("eve", null, "eventhubrecords")] // prod, its own cluster, the name unchanged
    [InlineData("evetest", "eve", "evetest-eventhubrecords")] // the test instance in prod's cluster, its own name
    public void AnInstanceSharingTheClusterNamesItsOwnDataConnection(string prefix, string? sharedParentsPrefix, string expected)
        => Assert.Equal(expected, DeployDataExplorerEventHubConnection.DataConnectionName(DeployContexts.Create() with { PermanentPrefix = prefix, SharedParentsPrefix = sharedParentsPrefix }));

    // A deploy that follows one whose poll was lost meets its deployment still running, and waits it out only on ARM's DeploymentActive refusal.
    [Theory]
    [InlineData(409, "{\"error\":{\"code\":\"DeploymentActive\",\"message\":\"cannot be saved\"}}", true)] // the same name still running, waited out
    [InlineData(409, "{\"error\":{\"code\":\"Conflict\",\"message\":\"another conflict\"}}", false)] // any other conflict, refused at once
    [InlineData(400, "{\"error\":{\"code\":\"DeploymentActive\"}}", false)] // the code under another status, refused at once
    public void OnlyAnActiveDeploymentOfTheSameNameIsWaitedOut(int status, string body, bool expected)
        => Assert.Equal(expected, ArmTemplateDeployment.IsDeploymentActive(status, body));

    // A full gateway deployment takes over sixteen minutes and the gateway's row gave up at fifteen, so it is held to the limit that row really has.
    [Theory]
    [InlineData(17, true)] // a full write ends inside the row's limit, so this one deploys
    [InlineData(35, false)] // the earlier one outlasts it, so the row fails with ARM's refusal
    public async Task AnActiveDeploymentIsWaitedOutForAsLongAsTheRowAllows(int earlierRunsMinutes, bool deploys)
    {
        var clock = new SkippingClock();
        var earlierEnds = clock.GetUtcNow().AddMinutes(earlierRunsMinutes);
        using var http = new HttpClient(new ScriptedHandler(request => Task.FromResult(
            request.Method == HttpMethod.Get ? Answer(HttpStatusCode.OK, "{\"properties\":{\"provisioningState\":\"Succeeded\"}}")
            : clock.GetUtcNow() < earlierEnds ? Answer(HttpStatusCode.Conflict, "{\"error\":{\"code\":\"DeploymentActive\"}}")
            : Answer(HttpStatusCode.Created, "{}"))));

        Task deploying = ArmTemplateDeployment.DeployToAsync(http, "https://management.example/deployments/gateway", "gateway",
            new JsonObject(), DeployApiManagementMcpServer.FullWriteLimit, new CapturingLog(), CancellationToken.None, clock);

        if (deploys)
            await deploying;
        else
            Assert.Contains("DeploymentActive", (await Assert.ThrowsAsync<InvalidOperationException>(() => deploying)).Message, StringComparison.Ordinal);

        static HttpResponseMessage Answer(HttpStatusCode status, string body) => new(status) { Content = new StringContent(body) };
    }

    // Fire drills: an old failure played back at a real row, run as Deploy All runs one, so a net is known to work joined to the rest and not only alone.
    // decision-a-safety-net-is-done-when-its-drill-passes
    [Theory]
    [InlineData("lost read", true, "")] // December 23, 10:47Z: a read of the state dropped, the deployment running on in Azure
    [InlineData("lost write", true, "")] // the same drop before Azure answered the write, so the row itself is tried again
    [InlineData("slow read", true, "")] // a read that outlasts the client's two minutes, which .NET reports as a cancellation nobody asked for
    [InlineData("slow write", true, "")] // the same on the write
    [InlineData("page on read", true, "")] // December 23, 11:36Z: a gateway's HTML page in place of the state
    [InlineData("page on write", true, "")] // the same page in place of the write's answer
    [InlineData("active", true, "")] // December 23, 10:51Z: an earlier deployment of the same name running for thirteen minutes
    [InlineData("failed", false, "eventhubrecords: InvalidDataConnectionName: Data Connection name is taken")] // December 23, 12:22Z: Azure's reason lies in the operations, not in the error
    public async Task ARowSurvivesTheFailureItsSafetyNetIsFor(string failure, bool deploys, string saying)
    {
        const string page = "<html><head><title>502 Bad Gateway</title></head><body>502 Bad Gateway</body></html>";
        var clock = new SkippingClock();
        var earlierEnds = clock.GetUtcNow().AddMinutes(13);
        bool struck = false, written = false;
        bool Strikes(string named) => failure == named && !struck && (struck = true);
        var azure = new ScriptedHandler(request =>
        {
            string uri = request.RequestUri!.AbsoluteUri;
            if (uri.Contains("/dataConnections/", StringComparison.OrdinalIgnoreCase))
                return Answer(HttpStatusCode.NotFound, """{"error":{"code":"ResourceNotFound","message":"The resource was not found."}}""");
            if (uri.Contains("/operations?", StringComparison.Ordinal))
                return Answer(HttpStatusCode.OK, """
                    {"value":[{"properties":{"provisioningState":"Failed","targetResource":{"resourceType":"Microsoft.Kusto/clusters/databases/dataConnections","resourceName":"evedec/evededb/eventhubrecords"},
                      "statusMessage":{"error":{"code":"InvalidDataConnectionName","message":"Data Connection name is taken"}}}}]}
                    """);
            string side = request.Method == HttpMethod.Put ? "write" : "read";
            if (Strikes("lost " + side))
                throw new HttpRequestException("An error occurred while sending the request.", new System.IO.IOException("The response ended prematurely."));
            if (Strikes("slow " + side))
                throw new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout of 120 seconds elapsing.", new TimeoutException("A task was canceled."));
            if (Strikes("page on " + side))
                return Answer(HttpStatusCode.BadGateway, page);
            if (side == "write")
            {
                if (failure == "active" && clock.GetUtcNow() < earlierEnds)
                    return Answer(HttpStatusCode.Conflict, """{"error":{"code":"DeploymentActive","message":"The deployment with resource id '/subscriptions/s/resourceGroups/everg/providers/Microsoft.Resources/deployments/eve-evedec-eventhubrecords' cannot be saved, because this would overwrite an existing deployment which is still active."}}""");
                written = true;
                return Answer(HttpStatusCode.Created, """{"properties":{"provisioningState":"Accepted"}}""");
            }
            Assert.True(written, "the state was read before Azure took the write");
            return Answer(HttpStatusCode.OK, failure == "failed"
                ? """{"properties":{"provisioningState":"Failed","correlationId":"c0ffee00-0000-4000-8000-000000000001","error":{"code":"DeploymentFailed","message":"At least one resource deployment operation failed. Please list deployment operations for details. Please see https://aka.ms/arm-deployment-operations for usage details."}}}"""
                : """{"properties":{"provisioningState":"Succeeded"}}""");
        });
        var row = new DeployDataExplorerEventHubConnection(_ => new DrillCredential());
        DeployArm.Drill.Value = (azure, clock);

        var result = await RetryDeployStep.RunAsync(() => row.RunAsync(DeployContexts.Create(), new CapturingLog(), CancellationToken.None), _ => { }, ran => !ran.Succeeded);

        Assert.True(result.Succeeded == deploys, $"{failure}: {result.Summary}");
        Assert.Contains(saying, result.Summary, StringComparison.Ordinal);

        static Task<HttpResponseMessage> Answer(HttpStatusCode status, string body) => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
    }

    // A connection reads every hub as the cluster, so the live eve's deploy writes each copy's and a copy's own run writes none.
    // decision-main-makes-every-copys-data-connection
    [Theory]
    [InlineData("live", "none", true, "eve,evetest", "the live eve, whose copies have none yet")]
    [InlineData("live", "refused", true, "eve", "the live eve, still hers when a copy's is refused")]
    [InlineData("live", "no database", true, "eve", "the live eve, before a copy's first try has made its database")]
    [InlineData("copy", "none", false, "", "a copy without one, which would keep nothing it is told")]
    [InlineData("copy", "other", true, "", "a copy whose connection differs, which main puts right")]
    public async Task OnlyTheLiveEveWritesADataConnection(string runs, string copyHas, bool succeeds, string written, string equivalenceClass)
    {
        var writes = new List<string>();
        var azure = new ScriptedHandler(request =>
        {
            string uri = request.RequestUri!.AbsoluteUri;
            bool copys = uri.Contains("evetest", StringComparison.Ordinal);
            if (request.Method == HttpMethod.Put)
            {
                if (copys && copyHas == "refused")
                    return Answer(HttpStatusCode.Forbidden, "{\"error\":{\"code\":\"AuthorizationFailed\",\"message\":\"refused\"}}");
                writes.Add(copys ? "evetest" : "eve");
                return Answer(HttpStatusCode.Created, "{\"properties\":{\"provisioningState\":\"Accepted\"}}");
            }
            if (uri.Contains("/dataConnections/", StringComparison.Ordinal))
                return copys && copyHas == "other" ? Answer(HttpStatusCode.OK, "{\"properties\":{\"consumerGroup\":\"another\"}}") : Answer(HttpStatusCode.NotFound, "{}");
            if (uri.Contains("/databases/", StringComparison.Ordinal) && copyHas == "no database")
                return Answer(HttpStatusCode.NotFound, "{}");
            return Answer(HttpStatusCode.OK, "{\"properties\":{\"provisioningState\":\"Succeeded\"}}");
        });
        DeployArm.Drill.Value = (azure, new SkippingClock());

        var result = await new DeployDataExplorerEventHubConnection(_ => new DrillCredential())
            .RunAsync(runs == "live" ? DeployContexts.Prod() : DeployContexts.TestCopy(), new CapturingLog(), CancellationToken.None);

        Assert.True(result.Succeeded == succeeds, $"{equivalenceClass}: {result.Summary}");
        Assert.True(written == string.Join(",", writes.Order(StringComparer.Ordinal)), $"{equivalenceClass}: {string.Join(",", writes)}");

        static Task<HttpResponseMessage> Answer(HttpStatusCode status, string body) => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
    }

    // A policy of the whole cluster is the live eve's too, so her deploy writes it for every copy and a branch's try sends none.
    // decision-main-writes-the-policies-of-the-shared-cluster
    [Theory]
    [InlineData("live", "evef,evetestf,evetest02f", 1, "the live eve, for herself and both copies")]
    [InlineData("first", "", 0, "the first copy")]
    [InlineData("further", "", 0, "a further copy")]
    public void OnlyTheLiveEveWritesAPolicyOfTheWholeCluster(string runs, string admitted, int identityPolicies, string equivalenceClass)
    {
        var context = OfInstance(runs);
        var sent = DataExplorerTables.Functions(context.FoundryAccountName)
            .SelectMany(function => DeployDataExplorerFunction.CommandsInItsRow(context, function.Name))
            .Select(command => command.Command)
            .Where(DataExplorerSchemaScript.IsOfTheWholeCluster)
            .ToList();

        var expected = admitted.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(EmbeddingFunction.CalloutPolicyCommand);
        Assert.True(expected.SequenceEqual(sent.Where(command => command != EmbeddingFunction.ManagedIdentityPolicyCommand)), equivalenceClass);
        Assert.True(identityPolicies == sent.Count(command => command == EmbeddingFunction.ManagedIdentityPolicyCommand), equivalenceClass);
    }

    // The live eve's check names each account the cluster would refuse, or a copy main left out would never be heard of.
    [Theory]
    [InlineData("evef,evetestf,evetest02f", "", "every account admitted")]
    [InlineData("evef,evetestf", "evetest02f", "a copy added since the policy was last written")]
    [InlineData("evetestf,evetest02f", "evef", "the live eve's own missing, whose name another's does not stand for")]
    [InlineData(null, "evef,evetestf,evetest02f", "a policy that could not be read")]
    public void AnAccountTheCalloutPolicyLeavesOutIsNamed(string? admitted, string refused, string equivalenceClass)
    {
        // The cluster prints the policy as JSON of its own, inside the answer's JSON.
        string? policy = admitted is null ? null : System.Text.Json.JsonSerializer.Serialize(string.Join("\n", admitted.Split(',').Select(EmbeddingFunction.CalloutPolicyCommand)));

        Assert.True(refused == string.Join(",", DeployDataExplorerFunction.AccountsNotAdmitted(OfInstance("live"), policy)), equivalenceClass);
    }

    private static DeployContext OfInstance(string runs)
    {
        var live = DeployContexts.Prod() with { FoundryAccountPrefix = "f", GitHubDeployPrefix = "eve", TestCopies = ["test02"] };
        return runs switch { "live" => live, "first" => live.TestCopyContexts()[0], _ => live.TestCopyContexts()[1] };
    }

    private sealed class DrillCredential : global::Azure.Core.TokenCredential
    {
        public override global::Azure.Core.AccessToken GetToken(global::Azure.Core.TokenRequestContext requestContext, CancellationToken cancellationToken) => new("drill", DateTimeOffset.MaxValue);
        public override ValueTask<global::Azure.Core.AccessToken> GetTokenAsync(global::Azure.Core.TokenRequestContext requestContext, CancellationToken cancellationToken) => new(GetToken(requestContext, cancellationToken));
    }

    // A deployment Azure finishes in seconds cost the full ten of the first wait, a dozen times in a row, on every deploy.
    [Theory]
    [InlineData(3, 4)] // done in seconds, seen in seconds
    [InlineData(18, 20)] // longer than the close looks, seen no later than a look every ten seconds would
    [InlineData(95, 100)] // a long one, asked every ten seconds as before
    public async Task ADeploymentIsSeenSoonAfterItEnds(int runsSeconds, int seenAtSeconds)
    {
        var clock = new SkippingClock();
        var started = clock.GetUtcNow();
        using var http = new HttpClient(new ScriptedHandler(request => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(clock.GetUtcNow() - started < TimeSpan.FromSeconds(runsSeconds)
                ? "{\"properties\":{\"provisioningState\":\"Running\"}}"
                : "{\"properties\":{\"provisioningState\":\"Succeeded\"}}")
        })));

        await ArmTemplateDeployment.DeployToAsync(http, "https://management.example/deployments/pipeline", "pipeline",
            new JsonObject(), TimeSpan.FromMinutes(15), new CapturingLog(), CancellationToken.None, clock);

        Assert.Equal(seenAtSeconds, (clock.GetUtcNow() - started).TotalSeconds);
    }

    // GitHub's identity may not read the directory, and every deploy asked it three times, ten seconds apart, before asking ARM, which knew.
    [Theory]
    [InlineData("app", null, 1, "app")] // the directory answers, nothing else is asked for
    [InlineData(null, "client", 1, "client")] // the directory refuses, ARM answers on the same try
    [InlineData(null, null, 3, null)] // a fresh identity neither knows yet, asked again to the last try
    public async Task TheFactorysIdIsAskedOfArmOnTheTryTheDirectoryRefuses(string? directory, string? arm, int tries, string? expected)
    {
        int asked = 0;
        var (id, _) = await DataFactoryIdentity.ApplicationIdAsync(
            _ => { asked++; return directory is null ? throw new InvalidOperationException("403 Forbidden") : Task.FromResult<string?>(directory); },
            _ => Task.FromResult(arm), attempts: 3, TimeSpan.Zero, CancellationToken.None);

        Assert.Equal((expected, tries), (id, asked));
    }

    // A poll answered by a gateway's HTML page failed the nightly pipeline's row on '<', so only ARM's JSON is read as a state.
    [Theory]
    [InlineData("{\"properties\":{\"provisioningState\":\"Running\"}}", true)] // ARM's answer, read
    [InlineData("<html><body>502 Bad Gateway</body></html>", false)] // a gateway's page, read again
    [InlineData("", false)] // an empty body, read again
    public void OnlyArmsJsonIsReadAsADeploymentState(string body, bool expected)
        => Assert.Equal(expected, ArmTemplateDeployment.IsStateReply(body));

    // ARM refuses a deployment name over 64 characters, so a long one is cut rather than refused.
    [Fact]
    public void ASharedGroupDeploymentNameFitsArmsLimit()
        => Assert.Equal(64, ArmTemplateDeployment.SharedGroupDeploymentName(DeployContexts.Create() with { PermanentPrefix = "evetest" }, new string('x', 80)).Length);

    // ARM's own failure says only "list deployment operations", so a failed deploy names the failed resource and its innermost message itself.
    [Fact]
    public void AFailedDeploymentNamesItsFailedOperationAndItsInnermostMessage()
    {
        const string body = """
            {"value":[
              {"properties":{"provisioningState":"Succeeded","targetResource":{"resourceType":"Microsoft.ApiManagement/service/apis","resourceName":"eveapim/evetest-functions"}}},
              {"properties":{"provisioningState":"Failed","targetResource":{"id":"/subscriptions/s/resourceGroups/everg/providers/Microsoft.Resources/deployments/tools","resourceType":"Microsoft.Resources/deployments","resourceName":"tools"},
                "statusMessage":{"status":"Failed","error":{"code":"DeploymentFailed","message":"At least one resource deployment operation failed.","details":[{"code":"ValidationError","message":"Tool name is taken"}]}}}}
            ]}
            """;

        var failed = Assert.Single(ArmTemplateDeployment.FailedOperations(body));
        Assert.True(failed.IsDeployment);
        Assert.Equal("/subscriptions/s/resourceGroups/everg/providers/Microsoft.Resources/deployments/tools", failed.Id);
        Assert.Equal("ValidationError: Tool name is taken", failed.Message);
    }

    // A database script's failure leads with the command that failed, not Data Explorer's words around it, or the table's name is lost in the cut.
    [Fact]
    public void AFailedScriptLeadsWithItsCommand()
        => Assert.Equal("scripts eve/schema: Command: .alter table Costs policy update, Error: columns differ", new ArmTemplateDeployment.FailedOperation("Microsoft.Kusto/clusters/databases/scripts", "cluster/eve/schema", "",
            "ScriptExecutionFailed: [BadRequest] Failed to execute script on database 'eve'. Here is a list of the commands that failed:\r\n Command: .alter table Costs policy update, Error: columns differ").Line);

    // Logs keep 200 characters of a link and ARM's DeploymentFailed text alone is longer, so the failed operation leads and survives the cut.
    [Fact]
    public void AFailedDeploymentsOperationSurvivesTheCutInLogs()
    {
        const string reply = """
            {"properties":{"provisioningState":"Failed","correlationId":"c0ffee00-0000-4000-8000-000000000001",
              "error":{"code":"DeploymentFailed","target":"/subscriptions/s/resourceGroups/evetestrg/providers/Microsoft.Resources/deployments/evetest-evedec-evetestschema",
                "message":"At least one resource deployment operation failed. Please list deployment operations for details. Please see https://aka.ms/arm-deployment-operations for usage details.",
                "details":[{"code":"BadRequest","message":"See the operations."}]}}}
            """;
        var operation = new ArmTemplateDeployment.FailedOperation("Microsoft.Kusto/clusters/databases/scripts", "evedec/evetestdedb/schema", "", "BadRequest: Column is in use");

        string logged = maas.Diagnostics.FailureChain.Describe(
            new InvalidOperationException(ArmTemplateDeployment.FailureMessage("evetest-evedec-evetestschema", reply, operation.Line)));

        Assert.Contains("scripts evetestdedb/schema: BadRequest: Column is in use", logged, StringComparison.Ordinal);
        Assert.DoesNotContain("list deployment operations", logged, StringComparison.Ordinal);
    }

    // The names of what failed once filled the 200 characters by themselves, and a reason on Azure's second line was dropped with the line.
    [Fact]
    public void AFailedDeploymentWithLongNamesStillSaysWhy()
    {
        var operation = new ArmTemplateDeployment.FailedOperation("Microsoft.ApiManagement/service/apis/operations/policies",
            "eveapim/evetest-eveapim-web-interface/evetest-web-interface-page/policy", "",
            "ValidationError: One or more fields contain incorrect values:\r\nThe policy document is larger than the 512 KB allowed");

        string logged = maas.Diagnostics.FailureChain.Describe(new InvalidOperationException(ArmTemplateDeployment.FailureMessage(
            "evetest-eveapim-web-interface-page", "{\"properties\":{\"provisioningState\":\"Failed\",\"error\":{\"code\":\"DeploymentFailed\"}}}", operation.Line)));

        Assert.Contains("evetest-web-interface-page/policy: ValidationError", logged, StringComparison.Ordinal);
        Assert.Contains("larger than the 512 KB allowed", logged, StringComparison.Ordinal);
    }

    // Logs keep the first 200 characters of the first line alone, so a query of two lines once hid what Data Explorer said of it.
    [Theory]
    [InlineData("""
        {
            "error": {
                "code": "General_BadRequest",
                "message": "Request is invalid and cannot be executed.",
                "@type": "Kusto.Data.Exceptions.KustoBadRequestException",
                "@message": "Request is invalid and cannot be processed: Semantic error: SEM0100:\n'where' operator: Failed to resolve table 'Copy'"
            }
        }
        """, "Semantic error: SEM0100: 'where' operator: Failed to resolve table 'Copy' (Data Explorer answered 400, a query)")] // its own answer: the reason, not the message that gives none
    [InlineData("""{"error":{"code":"Unauthorized","message":"Principal is not authorized."}}""", "Principal is not authorized (Data Explorer answered 400, a query)")] // no reason of its own: the message is all there is
    [InlineData("<html>\n502 Bad Gateway</html>", "<html> 502 Bad Gateway</html> (Data Explorer answered 400, a query)")] // not Data Explorer's: a gateway's words
    [InlineData("", "No reason given (Data Explorer answered 400, a query)")] // nothing said
    public void ARefusedQuerySaysWhyBeforeItSaysWhatWasAsked(string body, string said)
    {
        string query = "let Copied = BackupRehearsalCopy | extend RowHash = hash(Id);\n" + new string('x', 300);

        string refusal = KustoRequest.Refusal(400, "a query", query, body);

        Assert.StartsWith(said, maas.Diagnostics.FailureChain.Describe(new InvalidOperationException(refusal)), StringComparison.Ordinal);
        Assert.EndsWith($"csl={query} response={body}", refusal, StringComparison.Ordinal);
    }

    // With no operations to read, ARM's own error is all there is, so it is kept whole.
    [Fact]
    public void AFailedDeploymentWithNoOperationsKeepsArmsOwnError()
        => Assert.Equal("The ARM deployment d ended Canceled: {\"code\":\"Canceled\"}",
            ArmTemplateDeployment.FailureMessage("d", "{\"properties\":{\"provisioningState\":\"Canceled\",\"error\":{\"code\":\"Canceled\"}}}", string.Empty));

    // A test instance names and finds the three hourly-billed parents by prod's prefix and group, and everything of its own by its own, so it
    // costs nothing idle; prod, sharing nothing, names both from its own prefix exactly as before.
    [Fact]
    public void ATestInstanceFindsTheSharedParentsUnderProdAndKeepsTheRestItsOwn()
    {
        var prod = DeployContexts.Create() with { PermanentPrefix = "eve", DeclaredResourceGroupName = "everg" };
        var test = prod with { PermanentPrefix = "evetest", DeclaredResourceGroupName = "evetestrg", SharedParentsPrefix = "eve", SharedParentsResourceGroupName = "everg" };

        Assert.False(prod.SharesParents);
        Assert.Equal(("eveapim", "eveevhns", "evedec", "everg"),
            (DeployAzureApiManagement.ServiceName(prod), DeployAzureEventHub.NamespaceName(prod), DeployAzureDataExplorer.ClusterName(prod), prod.ParentResourceGroupName));
        Assert.True(test.SharesParents);
        Assert.Equal(("eveapim", "eveevhns", "evedec", "everg"),
            (DeployAzureApiManagement.ServiceName(test), DeployAzureEventHub.NamespaceName(test), DeployAzureDataExplorer.ClusterName(test), test.ParentResourceGroupName));
        Assert.Equal(("evetestrg", "evetestfunc", "evetestkv", "evetestdedb"),
            (test.PermanentResourceGroupName, test.CallHandlerName, test.KeyVaultName, DeployAzureDataExplorer.DatabaseName(test)));
        Assert.Contains("/resourceGroups/everg/providers/Microsoft.ApiManagement/service/eveapim", DeployAzureApiManagement.ServiceResourceId(test), StringComparison.Ordinal);
        Assert.Contains("/resourceGroups/everg/providers/Microsoft.ApiManagement/service/apis/eveapim/evetest-mcp", DeployManifest.ArmIdFor(DeployApiManagementMcpServer.StepId, test), StringComparison.Ordinal);

        // On the shared gateway the test instance's REST and well-known APIs take paths of their own; prod's keep theirs.
        Assert.Equal(("false", "true"),
            (DeployApiManagementMcpServer.TemplateParameters(prod, "host", "client", "group")["sharesGateway"],
             DeployApiManagementMcpServer.TemplateParameters(test, "host", "client", "group")["sharesGateway"]));
        Assert.Equal("https://eveapim.azure-api.net/.well-known/oauth-protected-resource/evetest-mcp/mcp", DeployApiManagementMcpServer.ProtectedResourceUrl(test));

        // A tool's name is unique across one gateway, so the test instance's tool resources lead with its prefix; prod's keep the function's name.
        Assert.Equal(("", "evetest_"),
            (DeployApiManagementMcpServer.TemplateParameters(prod, "host", "client", "group")["toolNamePrefix"],
             DeployApiManagementMcpServer.TemplateParameters(test, "host", "client", "group")["toolNamePrefix"]));

        // On the shared namespace the test instance's hubs carry its prefix, so it never reads or writes prod's; prod's names are as before.
        Assert.Equal(("records", "lexicon-jobs", "benchmark-jobs"), (DeployAzureEventHub.RecordsHub(prod), DeployAzureEventHub.LexiconJobsHub(prod), DeployAzureEventHub.BenchmarkJobsHub(prod)));
        Assert.Equal(("evetest-records", "evetest-lexicon-jobs", "evetest-benchmark-jobs"), (DeployAzureEventHub.RecordsHub(test), DeployAzureEventHub.LexiconJobsHub(test), DeployAzureEventHub.BenchmarkJobsHub(test)));
    }

    // A row for the instance GitHub deploys answers under its own id and hands its work that instance's context, probe and run alike.
    [Fact]
    public async Task AnInstanceRowRunsItsWorkAgainstTheGitHubDeployInstance()
    {
        var work = new ContextRecordingStep();
        var row = DeployInstanceStep.ForGitHubDeploy("github-deploy-eve-users", work);
        var desktop = DeployContexts.Create() with { PermanentPrefix = "maas", GitHubDeployPrefix = "eve" };

        await row.CheckAsync(desktop, default);
        await row.RunAsync(desktop, new CapturingLog(), default);

        Assert.Equal("github-deploy-eve-users", row.Id);
        Assert.Equal(new[] { "eve", "eve" }, work.Prefixes.ToArray());
        Assert.Equal("eveusers", row.ExpectedName(desktop));
        Assert.Null(row.DeployResultKey);
    }

    // A test instance's row does its GitHub Deploy twin's work against the test instance, sharing prod's parents; a twin that runs as the desktop
    // and reads the GitHub deploy's names itself, as the group's row does, keeps the desktop's own prefix, so its identity is still prod's.
    [Fact]
    public async Task ATestDeployRowRunsItsTwinsWorkAgainstTheTestInstance()
    {
        var work = new ContextRecordingStep();
        var desktop = DeployContexts.Create() with { PermanentPrefix = "eve", GitHubDeployPrefix = "eve", GitHubDeployDeclaredResourceGroupName = "everg", TestDeployDeclaredResourceGroupName = "evetestrg" };
        var instance = DeployInstanceStep.ForTestDeploy("test-deploy-eve-users", work, asInstance: true);
        var group = DeployInstanceStep.ForTestDeploy("role-assignment-test-deploy-resource-group", work, asInstance: false);

        await instance.RunAsync(desktop, new CapturingLog(), default);
        await group.RunAsync(desktop, new CapturingLog(), default);

        Assert.Equal(new[] { "evetest", "eve" }, work.Prefixes.ToArray());
        Assert.Equal(("evetestrg", "eveapim"), (desktop.AsTestDeploy().ForGitHubDeploy().PermanentResourceGroupName, DeployAzureApiManagement.ServiceName(desktop.AsTestDeploy().ForGitHubDeploy())));
        Assert.Equal("evetestrg", desktop.AsTestDeploy().GitHubDeployResourceGroupName);
        Assert.Equal("github-deploy-eve-users", DeployStepCatalog.TwinOf(DeployManifest.Steps().Single(step => step.Id == "test-deploy-eve-users"), DeployManifest.Steps()).Id);
        Assert.Equal("repo:o@1/r@2:environment:test", DeployGitHubDeployIdentity.TestSubject(DeployGitHubDeployIdentity.Subject("o/r", 1, 2)));
    }

    private sealed class ContextRecordingStep : IDeployStep
    {
        public List<string> Prefixes { get; } = [];
        public string Id => "recording";
        public string? DeployResultKey => "recorded";
        public string? ExpectedName(DeployContext context) => $"{context.PermanentPrefix}users";

        public Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
        {
            Prefixes.Add(context.PermanentPrefix);
            return Task.FromResult(DeployStepResult.Ok("ran", new Dictionary<string, string>()));
        }

        public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        {
            Prefixes.Add(context.PermanentPrefix);
            return Task.FromResult(DeployStepPresence.Exists("checked"));
        }
    }

    // A name too short for its type is a configuration error; asserted against Compose directly, since the appended suffix makes even a one-character prefix legal.
    [Fact]
    public void ANameTooShortForItsTypeIsRejectedHereRatherThanByAzure()
    {
        var tooShort = Assert.Throws<InvalidOperationException>(
            () => AzureResourceNaming.Compose(AzureResourceKind.DataFactory, "ab"));

        Assert.Contains("Microsoft.DataFactory/factories", tooShort.Message);
        Assert.Contains("appsettings.json", tooShort.Message);

        // A one-character permanent prefix is still fine, because the group allows one character
        // and the factory name carries its own suffix.
        var shortPrefix = DeployContexts.Create() with { PermanentPrefix = "e" };

        Assert.Equal("e", shortPrefix.PermanentResourceGroupName);
        Assert.Equal("edf", shortPrefix.DataFactoryName);
    }
}

