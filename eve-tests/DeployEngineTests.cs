using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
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
    [Fact]
    public void A_refusal_is_reported_and_leaves_the_file_that_was_there()
    {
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

    // A row's saved result reloads whole, every state, long detail, evidence and its time with its offset, so a restart shows what the last run found.
    [Theory]
    [InlineData(DeployStepState.Unconfirmed)] // No observation yet
    [InlineData(DeployStepState.Running)] // Interrupted operation
    [InlineData(DeployStepState.Confirmed)] // Confirmed observation
    [InlineData(DeployStepState.FailedToConfirm)] // Observation failed
    [InlineData(DeployStepState.NotProven)] // Insufficient evidence
    [InlineData(DeployStepState.Divergent)] // Observed mismatch
    [InlineData(DeployStepState.Error)] // Failed operation
    public void RowResultsReloadEveryStateWithFullDetailsEvidenceAndOffsetTimestamp(DeployStepState state)
    {
        string directory = RowResultsDirectory();
        try
        {
            string path = Path.Combine(directory, DeployRowResults.FileName);
            string longValue = "full detail\r\n" + new string('x', 10000) + "\r\nUnicode: \u221e \ud83d\ude80";
            var completedAt = new DateTimeOffset(2026, 10, 12, 2, 53, 41, TimeSpan.FromHours(-5)).AddTicks(1234567);
            var result = new DeployRowResult("deploy selected\r\noperation", completedAt, state,
                longValue, "observed by explicit check\r\nnot seeded",
                [new("Resource Id", longValue), new("Empty", "")],
                [longValue, "second evidence\r\ncomplete"], DependencySucceeded: true);

            DeployRowResults.Write(new Dictionary<string, DeployRowResult> { ["row"] = result }, path);
            var reloaded = Assert.Single(DeployRowResults.Load(path)).Value;
            Assert.Equal(result.Operation, reloaded.Operation);
            Assert.Equal(completedAt.Ticks, reloaded.CompletedAt.Ticks);
            Assert.Equal(completedAt.Offset, reloaded.CompletedAt.Offset);
            Assert.Equal(state, reloaded.State);
            Assert.Equal(result.Status, reloaded.Status);
            Assert.Equal(result.Provenance, reloaded.Provenance);
            Assert.Equal(result.Details, reloaded.Details);
            Assert.Equal(result.Evidence, reloaded.Evidence);
            Assert.True(reloaded.DependencySucceeded);
            Assert.Single(Directory.GetFiles(directory));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // A failure replaces the row's earlier success and leaves other rows' results alone, so an old success never vouches for a new failure.
    [Fact]
    public void FailedRowResultReplacesItsEarlierSuccessAndRetainsUnrelatedRows()
    {
        string directory = RowResultsDirectory();
        try
        {
            string path = Path.Combine(directory, DeployRowResults.FileName);
            var success = RowResult("deploy", DeployStepState.Confirmed, true);
            var untouched = RowResult("check", DeployStepState.Unconfirmed, false) with
            {
                Details = [new("Held value", "must remain\r\ncomplete")],
                Evidence = ["prior check evidence"]
            };
            var initial = new Dictionary<string, DeployRowResult> { ["selected"] = success, ["unticked"] = untouched };
            DeployRowResults.Write(initial, path);
            var stored = DeployRowResults.Load(path);
            var failed = RowResult("redeploy", DeployStepState.Error, false) with
            {
                CompletedAt = success.CompletedAt.AddMinutes(3),
                Status = "failed after full diagnostic",
                Details = [new("Failure", "all diagnostic lines\r\nsecond line")],
                Evidence = ["failed response"]
            };
            stored["selected"] = failed;
            DeployRowResults.Write(stored, path);

            var reloaded = DeployRowResults.Load(path);
            Assert.Equal(2, reloaded.Count);
            Assert.Equal(failed.Operation, reloaded["selected"].Operation);
            Assert.Equal(failed.CompletedAt, reloaded["selected"].CompletedAt);
            Assert.Equal(DeployStepState.Error, reloaded["selected"].State);
            Assert.False(reloaded["selected"].DependencySucceeded);
            Assert.Equal(failed.Status, reloaded["selected"].Status);
            Assert.Equal(failed.Details, reloaded["selected"].Details);
            Assert.Equal(failed.Evidence, reloaded["selected"].Evidence);
            Assert.Equal(untouched.Details, reloaded["unticked"].Details);
            Assert.Equal(untouched.Evidence, reloaded["unticked"].Evidence);
            Assert.Equal(untouched, reloaded["unticked"] with { Details = untouched.Details, Evidence = untouched.Evidence });
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // With no saved results Deploy starts empty, and they are kept under the person's local app data, apart from the repository.
    [Fact]
    public void MissingRowResultsStartEmptyAndDefaultPathIsDesktopLocalApplicationData()
    {
        string directory = RowResultsDirectory();
        try
        {
            Assert.Empty(DeployRowResults.Load(Path.Combine(directory, "missing", DeployRowResults.FileName)));
            Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "eve", "deploy-row-results.json"), DeployRowResults.DefaultPath);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // A damaged results file throws, rather than reading as no results and running every row as new.
    [Theory]
    [InlineData("{")] // Malformed JSON
    [InlineData("null")] // Missing dictionary
    [InlineData("{\"row\":null}")] // Missing result
    [InlineData("{\"row\":{}}")] // Missing required fields
    public void InvalidRowResultJsonThrowsInsteadOfPretendingThereAreNoResults(string json)
    {
        string directory = RowResultsDirectory();
        try
        {
            string path = Path.Combine(directory, DeployRowResults.FileName);
            File.WriteAllText(path, json);
            Assert.ThrowsAny<System.Text.Json.JsonException>(() => DeployRowResults.Load(path));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // A results file that cannot be read or written throws and leaves no half-written file behind.
    [Fact]
    public void RowResultLoadAndWriteRefusalsThrowAndDoNotLeaveWritingFiles()
    {
        string directory = RowResultsDirectory();
        try
        {
            string path = Path.Combine(directory, DeployRowResults.FileName);
            var original = new Dictionary<string, DeployRowResult> { ["row"] = RowResult("check", DeployStepState.Confirmed, true) };
            DeployRowResults.Write(original, path);
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.Throws<IOException>(() => DeployRowResults.Load(path));
                var refusal = Record.Exception(() => DeployRowResults.Write(
                    new Dictionary<string, DeployRowResult> { ["row"] = RowResult("deploy", DeployStepState.Error, false) }, path));
                Assert.True(refusal is IOException or UnauthorizedAccessException, refusal?.ToString() ?? "Write silently succeeded");
            }
            Assert.Equal("check", DeployRowResults.Load(path)["row"].Operation);
            Assert.Single(Directory.GetFiles(directory));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // Row results are never written over eve-deploy.result.json or its previous copy, since those are the owner's deployment
    // record.
    [Theory]
    [InlineData("eve-deploy.result.json")] // Current protected deployment record
    [InlineData("eve-deploy.result.prev.json")] // Previous protected deployment record
    [InlineData("EVE-DEPLOY.RESULT.JSON")] // Windows case-insensitive name
    public void RowResultsRefuseProtectedDeploymentRecordPathsWithoutWriting(string fileName)
    {
        string directory = RowResultsDirectory();
        try
        {
            string path = Path.Combine(directory, fileName);
            Assert.Throws<ArgumentException>(() => DeployRowResults.Load(path));
            Assert.Throws<ArgumentException>(() => DeployRowResults.Write(new Dictionary<string, DeployRowResult>(), path));
            Assert.Empty(Directory.GetFiles(directory));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // A saved success vouches only for its own tenant and subscription, so a success elsewhere never unblocks a row here.
    [Fact]
    public void SavedDependencyProofOnlyAuthorizesItsOwnTargetAndNotAnotherRunTimestamp()
    {
        var context = DeployContexts.Create();
        string identity = DeployRowResults.TargetIdentityFor(context);
        var success = RowResult("deploy", DeployStepState.Confirmed, true) with { TargetIdentity = identity };
        Assert.True(DeployRowResults.SucceededFor(success, identity));
        Assert.True(DeployRowResults.SucceededFor(success,
            DeployRowResults.TargetIdentityFor(context with { Timestamp = "another-run" })));
        Assert.False(DeployRowResults.SucceededFor(success,
            DeployRowResults.TargetIdentityFor(context with { TenantId = "another-tenant" })));
        Assert.False(DeployRowResults.SucceededFor(success,
            DeployRowResults.TargetIdentityFor(context with { SubscriptionId = "another-subscription" })));
        Assert.False(DeployRowResults.SucceededFor(success,
            DeployRowResults.TargetIdentityFor(context with { PermanentPrefix = "another-prefix" })));
        Assert.False(DeployRowResults.SucceededFor(success with { TargetIdentity = string.Empty }, identity));
        Assert.False(DeployRowResults.SucceededFor(success with { DependencySucceeded = false }, identity));
        Assert.False(DeployRowResults.SucceededFor(success with { State = DeployStepState.Error }, identity));
    }

    // Where a success happened survives a restart, so a reloaded success still vouches only for its own target.
    [Fact]
    public void DependencyTargetIdentitySurvivesSavingAndReloading()
    {
        string directory = RowResultsDirectory();
        try
        {
            string path = Path.Combine(directory, DeployRowResults.FileName);
            string identity = DeployRowResults.TargetIdentityFor(DeployContexts.Create());
            DeployRowResults.Write(new Dictionary<string, DeployRowResult>
            {
                ["parent"] = RowResult("confirm", DeployStepState.Confirmed, true) with { TargetIdentity = identity }
            }, path);
            var restored = DeployRowResults.Load(path)["parent"];
            Assert.Equal(identity, restored.TargetIdentity);
            Assert.True(DeployRowResults.SucceededFor(restored, identity));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // A deploy that ran is not a success when its readback disagrees, so a row that did not land blocks its dependents.
    [Theory]
    [InlineData("matched readback", DeployStepState.Confirmed, true)]
    [InlineData("missing or denied readback", DeployStepState.Error, false)]
    [InlineData("different readback", DeployStepState.Divergent, false)]
    [InlineData("readback did not complete", DeployStepState.FailedToConfirm, false)]
    [InlineData("published rule awaits runtime evidence", DeployStepState.NotProven, true)]
    [InlineData("successful write awaits confirmation", DeployStepState.Unconfirmed, true)]
    [InlineData("nothing written until a Configure value is set", DeployStepState.ConfigurationPending, false)]
    [InlineData("unfinished operation", DeployStepState.Running, false)]
    public void SuccessfulDeployDoesNotOverrideAnUnsuccessfulReadback(string caseName, DeployStepState state, bool expected)
        => Assert.True(DeployRowResults.DependencySucceeded(state, deployed: true) == expected, caseName);

    // A check that confirms a resource is enough for its dependents without deploying it again.
    [Theory]
    [InlineData("confirmed explicit check", DeployStepState.Confirmed, true)]
    [InlineData("unproven runtime", DeployStepState.NotProven, false)]
    [InlineData("failed explicit check", DeployStepState.Error, false)]
    public void CheckWithoutADeployAuthorizesConfirmedExistence(string caseName, DeployStepState state, bool expected)
        => Assert.True(DeployRowResults.DependencySucceeded(state, deployed: false) == expected, caseName);

    // Results saved under the old found state load as confirmed, so older saved runs still unblock their dependents.
    [Theory]
    [InlineData("legacy named state", "\"Found\"")]
    [InlineData("legacy numeric state", "3")]
    public void LegacyFoundResultsLoadAsConfirmedAndSatisfyDependencies(string caseName, string legacyState)
    {
        string directory = RowResultsDirectory();
        try
        {
            string path = Path.Combine(directory, DeployRowResults.FileName);
            var legacyRow = new JsonObject
            {
                ["Operation"] = "confirm",
                ["CompletedAt"] = "2026-10-15T10:00:00-05:00",
                ["State"] = JsonNode.Parse(legacyState),
                ["Status"] = "resource exists - nothing declared to check it against",
                ["Provenance"] = "found 10:00:00",
                ["Details"] = new JsonArray(),
                ["Evidence"] = new JsonArray(),
                ["DependencySucceeded"] = false,
                ["TargetIdentity"] = "target"
            };
            File.WriteAllText(path, new JsonObject { ["row"] = legacyRow }.ToJsonString());

            DeployRowResult restored = DeployRowResults.Load(path)["row"];

            Assert.Equal(DeployStepState.Confirmed, restored.State);
            Assert.Equal("confirmed 10:00:00", restored.Provenance);
            Assert.True(restored.DependencySucceeded, caseName);
            Assert.True(DeployRowResults.SucceededFor(restored, "target"), caseName);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // ---- helpers --------------------------------------------------------------------------------

    private static DeployRowResult RowResult(string operation, DeployStepState state, bool dependencySucceeded)
        => new(operation, new DateTimeOffset(2026, 10, 12, 3, 0, 0, TimeSpan.FromHours(-5)),
            state, "complete status", "explicit operation", [], [], dependencySucceeded);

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

// Guards the deployment state file: eve-documentation/DECISIONS.md#decision-one-key-one-home-in-the-deploy-state-file.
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
    [InlineData("data-explorer-function-fold_chunks", "DataExplorer")] // a Data Explorer function
    [InlineData("data-factory-fold-pipeline", "DataExplorer")] // a pipeline whose command is written in Data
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

    // A moved file is a changed context even with identical bytes: eve-documentation/DECISIONS.md#decision-one-source-fingerprint-decides-whether-a-step-rebuilds.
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

    // Build output is not source, since dotnet publish stamps every assembly: eve-documentation/DECISIONS.md#decision-one-source-fingerprint-decides-whether-a-step-rebuilds.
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
}

public sealed class DeployProvenanceTests
{
    // Evidence sits beside its label only when it fits on one line, so long evidence is not squeezed beside it.
    [Theory]
    [InlineData(180, true)] // Short enough to sit beside its label
    [InlineData(181, false)] // One character more goes behind the chevron
    public void EvidenceSitsBesideItsLabelOnlyWhenItFitsOnOneLine(int length, bool inline)
        => Assert.Equal(inline, DeployRowDisplay.EvidenceFitsOnOneLine(new string('x', length)));

    // Each state reads as its own verdict after the operation and time, so a row says plainly what happened.
    [Theory]
    [InlineData("failed operation", DeployStepState.Error, false, "failed")]
    [InlineData("confirmed observation", DeployStepState.Confirmed, true, "confirmed")]
    [InlineData("successful operation without confirmation", DeployStepState.Unconfirmed, true, "succeeded, unconfirmed")]
    [InlineData("operation not attempted", DeployStepState.Unconfirmed, false, "not attempted")]
    [InlineData("insufficient evidence", DeployStepState.NotProven, false, "not proven")]
    [InlineData("failed observation", DeployStepState.FailedToConfirm, false, "failed to confirm")]
    [InlineData("observed mismatch", DeployStepState.Divergent, false, "divergent")]
    [InlineData("operation still running", DeployStepState.Running, false, "running")]
    [InlineData("queued and not started", DeployStepState.Pending, false, "pending")]
    [InlineData("waiting on a Configure value", DeployStepState.ConfigurationPending, false, "configuration pending")]
    public void OperationResultDescribesEveryState(
        string caseName, DeployStepState state, bool dependencySucceeded, string verdict)
    {
        var completedAt = new DateTimeOffset(2026, 10, 12, 2, 31, 0, TimeSpan.FromHours(-5));

        string result = DeployProvenance.OperationResult("deploy", completedAt, state, dependencySucceeded, "America/Chicago");

        Assert.True(result == $"deploy 02:31 CDT, {verdict}", $"{caseName}: {result}");
    }

    // A row's time is when it finished, in the chosen display zone, so times on Deploy match Logs.
    [Theory]
    [InlineData("historical winter uses standard time", "2020-01-12T08:31:00+00:00", "America/Chicago", "02:31 CST")]
    [InlineData("historical summer uses daylight time", "2020-07-12T07:31:00+00:00", "America/Chicago", "02:31 CDT")]
    [InlineData("just before spring transition", "2026-03-08T07:59:00+00:00", "America/Chicago", "01:59 CST")]
    [InlineData("at spring transition", "2026-03-08T08:00:00+00:00", "America/Chicago", "03:00 CDT")]
    [InlineData("just before autumn transition", "2026-11-01T06:59:00+00:00", "America/Chicago", "01:59 CDT")]
    [InlineData("at autumn transition", "2026-11-01T07:00:00+00:00", "America/Chicago", "01:00 CST")]
    [InlineData("explicit UTC converts stored local offset", "2026-10-12T02:31:00-05:00", "UTC", "07:31 UTC")]
    [InlineData("fractional offset zone crosses the stored date boundary", "2026-10-12T23:31:00-05:00", "Asia/Kathmandu", "10:16 UTC+05:45")]
    public void OperationResultUsesTheCompletionInstantAndExplicitDisplayZone(
        string caseName, string timestamp, string zone, string expectedClock)
    {
        var completedAt = DateTimeOffset.Parse(timestamp, CultureInfo.InvariantCulture);

        string result = DeployProvenance.OperationResult("check", completedAt, DeployStepState.Confirmed, true, zone);

        Assert.True(result == $"check {expectedClock}, confirmed", $"{caseName}: {result}");
    }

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
    [InlineData("Scheduled", "", 492, "reading x: Scheduled, waiting for Data Explorer to start it, elapsed 8:12s")] // queued, no status
    [InlineData("InProgress", "Ingesting 3 of 5 blobs.", 65, "reading x: Running, Ingesting 3 of 5 blobs, elapsed 1:05s")]           // running, its status kept
    public void A_bulk_wait_says_what_it_waits_on(string state, string status, int seconds, string expected)
        => Assert.Equal(expected, BulkIngestCommands.WaitLine("reading x", state, status, TimeSpan.FromSeconds(seconds)));

    // A throttle says when the load is sent again and how many tries are left, so a long wait reads as progress and not as stuck.
    [Fact]
    public void A_throttle_says_when_it_sends_again()
        => Assert.Equal("reading x: Throttled at Data Explorer's ingestion limit, sending again in 30s, attempt 3 of 11, elapsed 1:05s",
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

// What opening a tab does on the UI thread, through TabOpenWork because MainWindow cannot be constructed by a test.
public class DeployToolbarTests
{
    // Deploy shows first and then does only local work, completing synchronously so no read or confirmation can start on open.
    [Fact]
    public async Task OpeningDeployOnlyShowsAndSeedsKnownValuesWithoutExternalWork()
    {
        var events = new List<string>();

        Task open = TabOpenWork.OpenDeployAsync(
            () => events.Add("shown"),
            () => events.Add("known values filled"),
            () => events.Add("known rows seeded"));

        Assert.True(open.IsCompletedSuccessfully);
        await open;
        Assert.Equal(["shown", "known values filled", "known rows seeded"], events);
    }

    // Tabs that read after opening must make the panel visible before the unfinished read can hold the continuation.
    [Theory]
    [InlineData("Configure")] // any tab: the name is only a label to ShowThenRunAsync
    public void A_tab_open_seam_shows_the_tab_before_work_that_has_not_finished(string tab)
    {
        using var singleThread = new SingleThreadSynchronizationContext();
        var unfinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var events = new List<string>();
        Task open = Task.CompletedTask;

        singleThread.Run(() =>
        {
            open = TabOpenWork.ShowThenRunAsync(
                () => events.Add($"{tab} shown"),
                () =>
                {
                    events.Add($"{tab} work started");
                    return unfinished.Task;
                });
        });

        Assert.False(open.IsCompleted);
        Assert.Equal([$"{tab} shown", $"{tab} work started"], events);
    }

    private sealed class SingleThreadSynchronizationContext : SynchronizationContext, IDisposable
    {
        private SynchronizationContext? _previous;

        public void Run(Action action)
        {
            _previous = Current;
            SetSynchronizationContext(this);
            try
            {
                action();
            }
            finally
            {
                SetSynchronizationContext(_previous);
            }
        }

        public void Dispose() => SetSynchronizationContext(_previous);
    }
}
