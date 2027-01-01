using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using maas.Deploy;

namespace maas.Tests;

// Guards your access to the Foundry account, granted by the Role Assignment You Foundry row, asserting on the requests sent rather than on source text.
// Without the grant fnEmbed refuses the embeddings your graph and recall queries ask for, on a deployment that reports success.
public sealed class SignedInUserAccessTests
{
    private const string PrincipalId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";

    // The GUIDs the stub answers with are deliberately not the real ones, so hardcoded GUIDs would fail the assertions.
    private static readonly Dictionary<string, string> RoleGuids = new(StringComparer.Ordinal)
    {
        ["Cognitive Services OpenAI User"] = "33333333-3333-3333-3333-333333333333"
    };

    private static IReadOnlyList<AccessGrant> Declared()
        => DeployAccess.GrantsFrom("role-assignment-you-foundry", DeployContexts.Create());

    private static RecordingHandler Handler(bool resolveRoles = true)
        => new((request, _) =>
        {
            string uri = request.RequestUri!.ToString();

            if (request.Method == HttpMethod.Get && uri.Contains("/providers/Microsoft.Authorization/roleDefinitions", StringComparison.Ordinal))
            {
                var name = Regex.Match(Uri.UnescapeDataString(uri), @"roleName eq '(?<name>[^']+)'");
                Assert.True(name.Success, $"The role definition lookup did not filter by roleName: {uri}");

                if (!resolveRoles || !RoleGuids.TryGetValue(name.Groups["name"].Value, out string? guid))
                    return RecordingHandler.Json(HttpStatusCode.OK, """{"value":[]}""");

                return RecordingHandler.Json(
                    HttpStatusCode.OK,
                    $$"""{"value":[{"id":"/subscriptions/x/providers/Microsoft.Authorization/roleDefinitions/{{guid}}","name":"{{guid}}"}]}""");
            }

            // A grant is a template deployment, read back as finished.
            if (request.Method == HttpMethod.Get && uri.Contains("/providers/Microsoft.Resources/deployments/", StringComparison.Ordinal))
                return RecordingHandler.Json(HttpStatusCode.OK, """{"properties":{"provisioningState":"Succeeded"}}""");

            return RecordingHandler.Json(HttpStatusCode.Created, "{}");
        });

    private static List<RecordedRequest> Grants(RecordingHandler handler)
        => handler.Requests
            .Where(r => r.Method == HttpMethod.Put && r.Uri.Contains("/providers/Microsoft.Resources/deployments/role-", StringComparison.Ordinal))
            .ToList();

    // One grant's template parameter, as the deployment sends it.
    private static string Parameter(RecordedRequest grant, string name)
        => JsonDocument.Parse(grant.Body).RootElement.GetProperty("properties").GetProperty("parameters").GetProperty(name).GetProperty("value").GetString()!;

    private static async Task<(RecordingHandler Handler, CapturingLog Log, IReadOnlyList<string> Failures)> RunAsync(bool resolveRoles = true)
    {
        var handler = Handler(resolveRoles);
        var log = new CapturingLog();
        using var http = new HttpClient(handler);

        var context = DeployContexts.Create();

        var applied = await DeployAccess.ApplyAsync(
            http, context.SubscriptionId, PrincipalId, Declared(), log, "User", CancellationToken.None);

        return (handler, log, applied.Failures);
    }

    // ---- the grant actually goes out ---------------------------------------------------------------

    // The person's role on Foundry is granted at the account, so every deployment under it is reachable with one grant.
    [Fact]
    public async Task EveryRoleIsGrantedAtTheFoundryAccountScope()
    {
        var grants = Grants((await RunAsync()).Handler);

        Assert.Single(grants);

        var context = DeployContexts.Create();

        foreach (var grant in grants)
        {
            Assert.StartsWith(
                $"https://management.azure.com/subscriptions/{context.SubscriptionId}/resourcegroups/{context.PermanentResourceGroupName}/providers/Microsoft.Resources/deployments/role-",
                grant.Uri,
                StringComparison.Ordinal);
            Assert.Equal(context.FoundryAccountName, Parameter(grant, "targetName"));
        }
    }

    // The assignment must carry the GUID the subscription answered with, because a hardcoded role id can be renamed out from under it.
    [Fact]
    public async Task TheRoleIdsAreTheOnesTheSubscriptionResolved()
    {
        var grants = Grants((await RunAsync()).Handler);

        var granted = grants
            .Select(grant => Parameter(grant, "roleDefinitionId"))
            .Select(id => id[(id.LastIndexOf('/') + 1)..])
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(RoleGuids.Values.OrderBy(id => id, StringComparer.Ordinal).ToArray(), granted);
    }

    // The roles are looked up by name, and every name is asked for.
    [Fact]
    public async Task EveryRoleIsResolvedByName()
    {
        var handler = (await RunAsync()).Handler;

        var asked = handler.Requests
            .Where(r => r.Method == HttpMethod.Get && r.Uri.Contains("roleDefinitions", StringComparison.Ordinal))
            .Select(r => Regex.Match(Uri.UnescapeDataString(r.Uri), @"roleName eq '(?<name>[^']+)'").Groups["name"].Value)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            Declared().Select(grant => grant.Role).OrderBy(name => name, StringComparer.Ordinal).ToArray(),
            asked);
    }

    // ---- the principal is described correctly ------------------------------------------------------

    // A user declared as a service principal is rejected by Entra rather than ignored, and every
    // other grant in this engine is to a managed identity, so the default is the wrong answer here.
    [Fact]
    public async Task TheGrantDeclaresAUserRatherThanAServicePrincipal()
    {
        foreach (var grant in Grants((await RunAsync()).Handler))
        {
            Assert.Equal("User", Parameter(grant, "principalType"));
            Assert.Equal(PrincipalId, Parameter(grant, "principalId"));
        }
    }

    // ---- an unresolvable role is reported, not guessed ---------------------------------------------

    // If the subscription does not publish the role, the honest answer is to say so rather than assign something.
    // The embedding role is required, so an unresolvable one fails the step as well as being reported.
    [Fact]
    public async Task AnUnresolvableRoleGrantsNothingAndSaysSo()
    {
        var (handler, log, failures) = await RunAsync(resolveRoles: false);

        Assert.Empty(Grants(handler));
        Assert.Contains(failures, failure => failure.Contains("Cognitive Services OpenAI User", StringComparison.Ordinal));
        Assert.Single(failures);

        foreach (var role in Declared().Select(grant => grant.Role))
            Assert.Contains(log.Lines, line => line.Contains($"No role definition named \"{role}\"", StringComparison.Ordinal));
    }

    // ---- who is signed in, for the header's upper right ----------------------------------------------

    private static RecordingHandler GraphMe(HttpStatusCode meStatus, string meJson, HttpStatusCode photoStatus, byte[]? photo = null)
        => new((request, _) => request.RequestUri!.AbsolutePath.EndsWith("/$value", StringComparison.Ordinal)
            ? new HttpResponseMessage(photoStatus) { Content = new ByteArrayContent(photo ?? []) }
            : RecordingHandler.Json(meStatus, meJson));

    private static Task<maas.Azure.SignedInPerson?> ReadPerson(RecordingHandler handler, string? fallback = "ash@example.com")
        => maas.Azure.ReadSignedInPerson.RunAsync(new JwtCredential(new System.Text.Json.Nodes.JsonObject()), new HttpClient(handler), fallback);

    // The header shows the name, address and photo Graph returns, read from /me and nowhere else.
    [Fact]
    public async Task TheHeaderShowsGraphsNameAndPhoto()
    {
        var handler = GraphMe(HttpStatusCode.OK, """{"displayName":"Alex Doe","mail":"ash@contoso.com"}""", HttpStatusCode.OK, [1, 2, 3]);
        var person = await ReadPerson(handler);

        Assert.Equal("Alex Doe (ash@contoso.com)", person!.Label);
        Assert.Equal(new byte[] { 1, 2, 3 }, person.Photo);
        Assert.All(handler.Requests, request => Assert.StartsWith("https://graph.microsoft.com/v1.0/me", request.Uri, StringComparison.Ordinal));
    }

    // A person with no photo still gets their name, so a missing photo never blanks the header.
    [Theory]
    [InlineData(HttpStatusCode.NotFound)] // a person who never set a photo
    [InlineData(HttpStatusCode.OK)] // a photo answer with no bytes in it
    public async Task APersonWithNoPhotoStillGetsTheirName(HttpStatusCode photoStatus)
    {
        var person = await ReadPerson(GraphMe(HttpStatusCode.OK, """{"displayName":"Alex Doe"}""", photoStatus));

        Assert.Equal("Alex Doe", person!.DisplayName);
        Assert.Null(person.Photo);
    }

    // When Graph will not say who it is, the header uses the sign-in's name, so it never reads nobody for a signed-in person.
    [Fact]
    public async Task GraphWithNoNameFallsBackToTheSignIn()
    {
        var person = await ReadPerson(GraphMe(HttpStatusCode.Forbidden, "{}", HttpStatusCode.NotFound));

        Assert.Equal("ash@example.com", person!.Label);
    }

    // The name carries the address in brackets, so two people with one name can be told apart.
    [Theory]
    [InlineData("""{"displayName":"System Administrator","mail":null,"userPrincipalName":"admin@contoso.com"}""", "System Administrator (admin@contoso.com)")] // no mailbox, the sign-in address
    [InlineData("""{"displayName":"System Administrator","mail":"sa@contoso.com","userPrincipalName":"admin@contoso.com"}""", "System Administrator (sa@contoso.com)")] // the mailbox over the sign-in name
    [InlineData("""{"displayName":"System Administrator"}""", "System Administrator (ash@example.com)")] // Graph gives no address, the sign-in's account name
    public async Task TheNameCarriesTheAddressInBrackets(string me, string label)
        => Assert.Equal(label, (await ReadPerson(GraphMe(HttpStatusCode.OK, me, HttpStatusCode.NotFound)))!.Label);

    // With no name from Graph or the sign-in, nobody is shown, rather than an invented name.
    [Fact]
    public async Task NobodyNamedAnywhereShowsNobody()
        => Assert.Null(await ReadPerson(GraphMe(HttpStatusCode.Forbidden, "{}", HttpStatusCode.NotFound), fallback: null));

    // A refused photo request is an error, not a missing photo, so a permission problem is seen.
    [Fact]
    public async Task APhotoGraphRefusesIsAnErrorNotAMissingPhoto()
        => await Assert.ThrowsAsync<HttpRequestException>(() => ReadPerson(GraphMe(HttpStatusCode.OK, """{"displayName":"Alex"}""", HttpStatusCode.Unauthorized)));

    // The build reads as its four parts alone, so a screenshot says which build it shows.
    [Fact]
    public void TheBuildIsItsNumberAlone()
        => Assert.Equal("1.2026.1130.629", BuildNumber.Text(1, 2026, 1130, 629));

    // What's New reads git's two marked logs: each manifest change with its Version line, and every commit, newest first.
    private static string ReleaseLog(int builds, int commitsEach)
    {
        var manifest = new System.Text.StringBuilder();
        var commits = new System.Text.StringBuilder();
        for (int build = 0; build < builds; build++)
        {
            manifest.Append($"@M\tb{build}\t2026-12-{10 - build:00}T10:{build:00}:00-06:00\r\n+++ b/eve-interface/Package.appxmanifest\n+    Version=\"1.2026.1210.{900 - build}\" />\n-    Version=\"1.2026.1210.{899 - build}\" />\n");
            commits.Append($"@C\tb{build}\tRelease {build} itself\n");
            for (int extra = 1; extra < commitsEach; extra++)
                commits.Append($"@C\tc{build}-{extra}\t{(extra == 1 ? "BACKLOG: a note" : $"Release {build} change {extra}")}\n");
        }
        return manifest.ToString() + commits.ToString();
    }

    // The last ten releases, newest first, each under its build number and date, its own commits as bullets and a notes-only change left out.
    [Fact]
    public void WhatsNewShowsTheLastTenReleasesEachUnderItsBuild()
    {
        var releases = BuildNumber.WhatsNew(ReleaseLog(builds: 11, commitsEach: 3));

        Assert.Equal(Enumerable.Range(0, BuildNumber.WhatsNewReleases).Select(back => $"1.2026.1210.{900 - back}"), releases.Select(release => release.Build));
        Assert.Equal(DateTimeOffset.Parse("2026-12-09T10:01:00-06:00", System.Globalization.CultureInfo.InvariantCulture), releases[1].At);
        Assert.Equal(new[] { "• Release 1 itself", "• Release 1 change 2" }, releases[1].Changes);
    }

    // The build and the pull request are said once, in the release's heading, and never again in a change, and a warning sign in its subject stays one.
    [Theory]
    [InlineData("Build 1.2026.1211.917: ⚠️ Big change: get_prices", "Build 1.2026.1211.917")]               // the build before the words
    [InlineData("⚠️ Big change: get_prices (build 1.2026.1211.917) (#561)", "Build 1.2026.1211.917 · #561")] // the build after them, then the pull request
    public void WhatsNewSaysTheBuildAndPullRequestOnceInTheHeading(string subject, string heading)
    {
        string log = "@M\tb1\t2026-12-11T09:17:00-06:00\n+  <Identity Version=\"1.2026.1211.917\" />\n@C\tb1\t" + subject + "\n";

        var release = BuildNumber.WhatsNew(log)[0];
        Assert.Equal(new[] { "• ⚠️ Big change: get_prices" }, release.Changes);
        Assert.Equal(heading, release.Heading);
    }

    // A commit's message beneath its subject says what the change is about, the last line that does, and no line of it is a change of its own.
    [Fact]
    public void WhatsNewReadsWhatAChangeIsAbout()
    {
        const string log = "@M\tb1\t2026-12-24T09:17:00-06:00\n+  <Identity Version=\"1.2026.1224.917\" />\n@C\tb1\tWorker 4: icons (build 1.2026.1224.917) (#702)\n* A commit\nAbout: Queue\nAbout: Interface\n@C\tc2\tNo word\n";

        Assert.Equal(new[] { new ChangeNote("Icons", "Developer 4", "Interface"), new ChangeNote("No word", "", "") }, BuildNumber.WhatsNew(log)[0].Notes);
    }

    // A change reaches main as its work and its build stamp, and is stamped again when main moves: one line, under the newest build, saying what any of them says.
    [Theory]
    [InlineData("@C\tb2\tMemory: Kites (build 1.2026.1231.917)\nAbout: Memory\n@C\tc2\tMemory: Kites\nA kite is kept once.\nBy: Vigil\n")]                              // the stamp and the work
    [InlineData("@C\tb2\tMemory: Kites (build 1.2026.1231.917)\nAbout: Memory\n@C\tb1\tMemory: Kites (build 1.2026.1231.900) (#7)\nA kite is kept once.\nBy: Vigil\n")] // stamped twice, the older a build of its own
    public void WhatsNewListsAChangeOnceUnderItsNewestBuild(string commits)
    {
        const string stamps = "@M\tb2\t2026-12-31T09:17:00-06:00\n+  Version=\"1.2026.1231.917\"\n@M\tb1\t2026-12-31T09:00:00-06:00\n+  Version=\"1.2026.1231.900\"\n";

        var releases = BuildNumber.WhatsNew(stamps + commits + (commits.Contains("@C\tb1", StringComparison.Ordinal) ? "" : "@C\tb1\tMemory: Boats\n"));

        Assert.Equal("1.2026.1231.917", releases[0].Build);
        Assert.Equal(new[] { new ChangeNote("Kites", "Vigil", "Memory") { Sentence = "A kite is kept once." } }, releases[0].Notes);
        Assert.DoesNotContain("• Memory: Kites", releases.Skip(1).SelectMany(release => release.Changes));
    }

    // Ten are counted after a change's commits are joined, so a release whose every change has two commits still lists ten.
    [Fact]
    public void WhatsNewCountsChangesAndNotTheirCommits()
    {
        string commits = string.Concat(Enumerable.Range(0, 12).Select(change => $"@C\t{(change == 0 ? "b1" : "s" + change)}\tKite {change} (build 1.2026.1231.917)\n@C\tw{change}\tKite {change}\n"));

        Assert.Equal(Enumerable.Range(0, BuildNumber.WhatsNewCount).Select(change => $"• Kite {change}"), BuildNumber.WhatsNew("@M\tb1\t2026-12-31T09:17:00-06:00\n+  Version=\"1.2026.1231.917\"\n" + commits)[0].Changes);
    }

    // Nothing is shown when the build had no git, or git said only that it could not answer.
    [Theory]
    [InlineData("")]                            // built without git
    [InlineData(null)]                          // no list in the build at all
    [InlineData("fatal: not a git repository")] // git's complaint, captured with its log
    public void WhatsNewIsEmptyWithoutGitsLog(string? log)
        => Assert.Empty(BuildNumber.WhatsNew(log));

    // No more than ten changes are listed under a release, the newest.
    [Fact]
    public void WhatsNewListsTheNewestTenOfARelease()
        => Assert.Equal(BuildNumber.WhatsNewCount, BuildNumber.WhatsNew(ReleaseLog(builds: 2, commitsEach: 30))[0].Changes.Count);

    // A release's time reads as a person writes it, in this machine's zone by its plain name, the hour with no leading zero.
    [Fact]
    public void WhatsNewWritesWhenAsAPersonWould()
    {
        var central = System.TimeZoneInfo.CreateCustomTimeZone("Test Central", System.TimeSpan.FromHours(-6), "Central Standard Time", "Central Standard Time");
        Assert.Equal("December 10, 2026 2:35pm Central", WhatsNewRelease.Written(new System.DateTimeOffset(2026, 12, 10, 20, 35, 0, System.TimeSpan.Zero), central));
    }
}
