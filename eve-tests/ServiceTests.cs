using maas.Service;

namespace maas.Tests;

// The service's pass over its jobs: what one failing job does to the others decides whether a broken folder read stops every other local job.
public sealed class ServiceTests
{
    private sealed class Job(string name, Exception? failure = null) : IServiceJob
    {
        public string Name => name;

        public bool Ran { get; private set; }

        public Task RunAsync(CancellationToken cancellationToken)
        {
            Ran = true;
            return failure is null ? Task.CompletedTask : Task.FromException(failure);
        }
    }

    [Fact]
    public async Task AJobThatFailsIsReportedAndTheRestStillRun()
    {
        var first = new Job("Read Folder", new InvalidOperationException("folder gone"));
        var second = new Job("Read Inbox");

        var results = await RunPass.RunAsync([first, second], CancellationToken.None);

        Assert.True(second.Ran);
        Assert.Equal([new JobResult("Read Folder", false, "folder gone"), new JobResult("Read Inbox", true, "")], results);
    }

    [Fact]
    public async Task AStoppedServiceStopsThePass()
    {
        // Cancellation is the service stopping, not a job failing, so it ends the pass rather than being reported.
        var job = new Job("Read Folder", new OperationCanceledException());

        await Assert.ThrowsAsync<OperationCanceledException>(() => RunPass.RunAsync([job], CancellationToken.None));
    }

    // The person's rows deploy when GitHub's do, on a new commit to main and nightly, so they never lag the rows GitHub deploys.
    [Theory]
    [InlineData(null, "a1", null, true)]     // never run on this device
    [InlineData("a1", "a1", 23.9, false)]    // same commit, ran within the day
    [InlineData("a1", "b2", 0.1, true)]      // a new commit on main
    [InlineData("a1", null, 1.0, false)]     // GitHub unread, ran within the day
    [InlineData("a1", "a1", 24.0, true)]     // a day has passed, the nightly run
    public void ThePersonsRowsDeployWhenGitHubDoes(string? lastCommit, string? mainCommit, double? hoursAgo, bool due)
    {
        var now = new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal(due, DeployPersonRows.IsDue(lastCommit, mainCommit, hoursAgo is null ? null : now.AddHours(-hoursAgo.Value), now));
    }

    // The service follows the repository the desktop updates from, whichever way the clone was made.
    [Theory]
    [InlineData("https://github.com/example-owner/example-repo.git", "example-owner/example-repo")]  // HTTPS with .git
    [InlineData("https://github.com/example-owner/example-repo", "example-owner/example-repo")]      // HTTPS without .git
    [InlineData("ssh-host github.com:example-owner/example-repo.git", "example-owner/example-repo")] // SSH's host:path form, its user left out, which Privacy reads as an address
    [InlineData("https://dev.azure.com/example/repo", null)]                                       // not GitHub
    [InlineData("", null)]                                                                         // no origin
    public void TheServiceFollowsTheClonesRepository(string remote, string? repository)
        => Assert.Equal(repository, EveServiceInstall.RepositoryFromRemote(remote));

    // The settings the desktop writes are the ones the service's Program reads to register Deploy Person Rows.
    [Fact]
    public void TheServicesSettingsNameWhatItsJobNeeds()
    {
        var eve = System.Text.Json.Nodes.JsonNode.Parse(EveServiceInstall.Settings(@"C:\eve\deploy\eve-deploy.exe", "tenant", "subscription", "example-owner/example-repo"))!["Eve"]!;
        Assert.Equal(@"C:\eve\deploy\eve-deploy.exe", (string?)eve["DeployExecutable"]);
        Assert.Equal("tenant", (string?)eve["TenantId"]);
        Assert.Equal("subscription", (string?)eve["SubscriptionId"]);
        Assert.Equal("example-owner/example-repo", (string?)eve["Repository"]);
    }

    // The task starts at this account's own sign-in, the one logon trigger a standard user may register, and runs from beside the clone, outside
    // the AppData the packaged desktop's writes are hidden in.
    [Fact]
    public void TheTaskStartsAtThisAccountsSignInFromBesideTheClone()
    {
        string executable = EveServiceInstall.ServiceExecutable(@"C:\repos\eve");
        var task = System.Xml.Linq.XDocument.Parse(EveServiceInstall.TaskXml(@"DOMAIN\person", executable));
        System.Xml.Linq.XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

        Assert.Equal(@"C:\repos\eve-installed\service\eve-service.exe", executable);
        Assert.Equal(@"DOMAIN\person", (string?)task.Descendants(ns + "LogonTrigger").Single().Element(ns + "UserId"));
        Assert.Equal("LeastPrivilege", (string?)task.Descendants(ns + "RunLevel").Single());
        Assert.Equal(executable, (string?)task.Descendants(ns + "Command").Single());
    }

    // The service rebuilds itself only when main has moved past the commit it was built from, an unknown install included.
    [Theory]
    [InlineData("abc123", "abc123", false, "main has not moved")]
    [InlineData("ABC123", "abc123", false, "the same commit in another case")]
    [InlineData("abc123", "def456", true, "main moved on")]
    [InlineData("", "def456", true, "nothing recorded, as a desktop install before 1.2026.1215 left it")]
    public void The_service_updates_only_when_main_moves(string installed, string main, bool behind, string equivalenceClass)
        => Assert.True(behind == UpdateSelf.IsBehind(installed, main), equivalenceClass);

    // The swap waits for the old copy to end, puts the new folders in, records what is installed, and only then starts the new copy itself.
    [Fact]
    public void The_swap_records_the_build_before_it_starts_the_service_again()
    {
        var lines = UpdateSelf.SwapScript(@"C:\repos\eve-installed", 42, "def456", "1.2026.1215.800").Split('\n').Select(line => line.Trim()).ToList();
        int waits = lines.FindIndex(line => line.Contains("PID eq 42")), moves = lines.FindIndex(line => line.StartsWith("move \"C:\\repos\\eve-installed\\staging\\service\""));
        int records = lines.FindIndex(line => line.EndsWith("echo def456")), starts = lines.FindIndex(line => line.StartsWith("start \"\" /D") && line.EndsWith("service\\eve-service.exe\""));
        Assert.True(waits >= 0 && waits < moves && moves < records && records < starts);
    }

    // The build main offers is read from its manifest's Identity, not from any other Version in it.
    [Theory]
    [InlineData("<Identity Name=\"x\" Version=\"1.2026.1215.800\" />", "1.2026.1215.800")] // on one line
    [InlineData("<Identity\n  Name=\"x\"\n  Version=\"1.2026.1215.800\" />", "1.2026.1215.800")] // across lines, as the manifest writes it
    [InlineData("<Dependency Version=\"10.0.1\" />", null)] // no Identity
    public void The_offered_build_is_the_manifests_identity(string manifest, string? build)
        => Assert.Equal(build, GitHubMain.BuildOf(manifest));

    // A Check for Updates answers in plain words whether eve is current, updating or could not look, and names a job that failed.
    [Theory]
    [InlineData("nothing newer", false, "eve is up to date, build 1.2026.1215.1006", "current")]
    [InlineData("Build 1.2026.1215.1030, installing", false, "Updating to Build 1.2026.1215.1030; eve restarts by itself when it is ready", "a newer build being installed")]
    [InlineData("GitHub could not be read", false, "Could not check for updates: GitHub could not be read", "GitHub unreachable")]
    [InlineData("nothing newer", true, "eve is up to date, build 1.2026.1215.1006. Failed: Deploy", "current, with a job that failed")]
    public void A_check_for_updates_answers_in_plain_words(string available, bool deployFailed, string answer, string equivalenceClass)
        => Assert.True(answer == ServiceState.CheckAnswer("1.2026.1215.1006", available, deployFailed ? new[] { new JobResult("Deploy", false, "exited 1") } : Array.Empty<JobResult>()), equivalenceClass);
}
