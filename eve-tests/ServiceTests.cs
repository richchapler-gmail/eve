using System.Security.Cryptography.X509Certificates;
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

    // One job failing is reported and does not stop the jobs after it in the pass.
    [Fact]
    public async Task AJobThatFailsIsReportedAndTheRestStillRun()
    {
        var first = new Job("Read Folder", new InvalidOperationException("folder gone"));
        var second = new Job("Read Inbox");

        var results = await RunPass.RunAsync([first, second], CancellationToken.None);

        Assert.True(second.Ran);
        Assert.Equal([new JobResult("Read Folder", false, "folder gone"), new JobResult("Read Inbox", true, "")], results);
    }

    // The service stopping ends the pass rather than being reported as a job's failure.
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

    // A service whose jobs never ran left no row in Logs, so its start names its build and the jobs it registered.
    [Theory]
    [InlineData("1.2026.1221.1905\r\n", "eve-service started: build 1.2026.1221.1905, jobs Deploy Person Rows, Update")] // an installed build, its file's line end trimmed
    [InlineData("", "eve-service started: build unknown, jobs Deploy Person Rows, Update")]                                // installed before the build was written
    public void TheServicesStartNamesItsBuildAndJobs(string build, string expected)
        => Assert.Equal(expected, SendStartToLogs.Message(build, null, ["Deploy Person Rows", "Update"]));

    // A start that follows a self-update names the build it replaced, so a passing update is read in Logs rather than inferred from silence.
    [Theory]
    [InlineData("1.2026.1221.1905\r\n", "eve-service started: build 1.2026.1222.1507, updated from 1.2026.1221.1905, jobs Update")] // the swap's file, its line end trimmed
    [InlineData("", "eve-service started: build 1.2026.1222.1507, updated from unknown, jobs Update")]                               // replaced an install that named no build
    public void AStartAfterAnUpdateNamesTheBuildItReplaced(string updatedFrom, string expected)
        => Assert.Equal(expected, SendStartToLogs.Message("1.2026.1222.1507", updatedFrom, ["Update"]));

    // Update Desktop writes a row only when it installed a build; a desktop already current leaves none.
    [Theory]
    [InlineData("Pulled main\r\nDesktop updated: build 1.2026.1222.1507, was 1.2026.1222.1449\r\n", "Desktop updated: build 1.2026.1222.1507, was 1.2026.1222.1449")] // installed a newer build
    [InlineData("Desktop: build 1.2026.1222.1507 is current\n", null)]                                                                                              // nothing newer
    public void UpdateDesktopReportsOnlyABuildItInstalled(string output, string? expected)
        => Assert.Equal(expected, UpdateDesktop.Updated(output));

    // An update that took 20 minutes of its 20 went unseen, so the row says how long it took, in the words the service looks for.
    [Fact]
    public void AnUpdateOfTheDesktopSaysHowLongItTook()
        => Assert.Equal("Desktop updated: build 1.2026.1224.828, was 1.2026.1224.802, elapsed 19:58",
            UpdateDesktop.Updated(maas.DeployFromGitHub.UpdateDesktop.UpdatedLine("1.2026.1224.828", "1.2026.1224.802", new TimeSpan(0, 19, 58))));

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
    // The hover says only the build and whether it is current; a failed job's reason ran off its 127 characters, so it stays on Copy Error.
    [Theory]
    [InlineData("nothing newer", "eve 1.2026.1220.226 | Current")]                                                // up to date
    [InlineData("Build 1.2026.1220.300, installing", "eve 1.2026.1220.226 | Update: 1.2026.1220.300, installing")] // a newer build on main
    public void TheHoverSaysOnlyTheBuildAndWhetherItIsCurrent(string available, string expected)
        => Assert.Equal(expected, ServiceState.Status("1.2026.1220.226", available));

    // A crash of eve-deploy person once showed only its stack trace's last frame, "at Program.<Main>", so the reason was the exception's line.
    [Theory]
    [InlineData("Unhandled exception. Azure.Identity.CredentialUnavailableException: Please run 'az login'.\n   at Program.<Main>(String[] args)", "Azure.Identity.CredentialUnavailableException: Please run 'az login'.")] // a crash
    [InlineData("Deploying\nrow Users Group failed: forbidden\n", "row Users Group failed: forbidden")] // an ordinary failure, its last line
    public void APersonRowsFailureSaysWhy(string output, string reason)
        => Assert.Equal(reason, DeployPersonRows.Reason(output));

    // Two deploys' narration once filled the newest thousand rows of Logs, burying everything else; a row that failed or ran twice still tells all of it.
    [Theory]
    [InlineData(false, new[] { "refused", "unproven" })]                    // a row that went well keeps only what it called an error or a warning
    [InlineData(true, new[] { "writing", "refused", "unproven", "done" })]  // a row whose story is needed keeps every line, in order
    public void ADeployRowsStoryReachesLogsOnlyWhereItIsNeeded(bool whole, string[] expected)
        => Assert.Equal(expected, maas.DeployFromGitHub.DeployAll.ForLogs(
            [
                maas.DeployFromGitHub.DeployAll.Entry(maas.Data.LogLevels.Info, "writing"),
                maas.DeployFromGitHub.DeployAll.Entry(maas.Data.LogLevels.Error, "refused"),
                maas.DeployFromGitHub.DeployAll.Entry(maas.Data.LogLevels.Warn, "unproven"),
                maas.DeployFromGitHub.DeployAll.Entry(maas.Data.LogLevels.Info, "done")
            ], whole).Select(entry => entry.Message));

    // A deploy that waited out Data Explorer's nightly stop and ended well still filed two errors on the queue, from its rows' first tries.
    [Fact]
    public void ARowTriedAgainKeepsItsFirstTrysErrorsAsWarnings()
    {
        var narration = new List<maas.Diagnostics.LogEntry>
        {
            maas.DeployFromGitHub.DeployAll.Entry(maas.Data.LogLevels.Info, "writing"),
            maas.DeployFromGitHub.DeployAll.Entry(maas.Data.LogLevels.Error, "first try refused")
        };
        maas.DeployFromGitHub.DeployAll.LeaveToTheSecondTry(narration);
        narration.Add(maas.DeployFromGitHub.DeployAll.Entry(maas.Data.LogLevels.Error, "second try refused"));

        Assert.Equal([(maas.Data.LogLevels.Info, "writing"), (maas.Data.LogLevels.Warn, "first try refused"), (maas.Data.LogLevels.Error, "second try refused")],
            narration.Select(entry => (entry.Level, entry.Message)));
    }

    // The service shows a failed person run's last line on standard error, so it names the first row that failed, not "Sent 53 lines to Logs".
    [Theory]
    [InlineData("Failed", "Deploy of eve as the person: 5 of 31 rows done, 26 not, first GitHub Deploy Identity: group eve could not be found")] // a row failed
    [InlineData("Not attempted", "Deploy of eve as the person: 5 of 31 rows done, 26 not")]                                                       // only rows not attempted
    public void APersonRunsFailureNamesTheFirstRowThatFailed(string state, string expected)
        => Assert.Equal(expected, maas.DeployFromGitHub.DeployAll.FailureLine("Deploy of eve as the person: 5 of 31 rows done, 26 not",
            [("Test Deploy Users", "Not attempted", "waits"), ("GitHub Deploy Identity", state, "group eve\ncould not be found")]));

    // With no appsettings.json every name, the group "eve" among them, is made up, so the run stops before deploying anything.
    [Fact]
    public void APersonRunWithNoSettingsFileDeploysNothing()
        => Assert.Contains("appsettings.json was not found above C:\\eve-installed\\deploy", Assert.Throws<InvalidOperationException>(
            () => maas.DeployFromGitHub.DeployAll.RequireSettings(null, "C:\\eve-installed\\deploy")).Message);

    // The person run's first Logs row names its group and settings file, so a run aimed at the wrong group is read rather than guessed.
    [Fact]
    public void APersonRunSaysWhichGroupAndSettingsItUses()
        => Assert.Equal("Deploy of eve as the person: started, 31 rows, group everg, settings none found",
            maas.DeployFromGitHub.DeployAll.StartedLine(DeployContexts.Create() with { PermanentPrefix = "eve", DeclaredResourceGroupName = "everg" }, 31, null));

    // A group not found is the test instance not made yet, a notice; a group that refuses the run fails it, so a deploy that reached nothing never passes green.
    [Theory]
    [InlineData(404, "ResourceGroupNotFound", false)] // not made yet
    [InlineData(403, "AuthorizationFailed", true)]    // made, but this identity holds no role on it
    [InlineData(429, "TooManyRequests", true)]        // any other refusal
    public void ATestDeployThatCannotReadItsGroupFails(int status, string errorCode, bool fails)
    {
        string? reason = maas.DeployFromGitHub.DeployAll.UnreadableGroup("evetestrg", status, errorCode);
        Assert.Equal(fails, reason is not null);
        if (fails)
            Assert.StartsWith($"evetestrg could not be read ({status} {errorCode})", reason);
    }

    // A run on the owner's device is named for the device in Logs, a run in a workflow for GitHub.
    [Theory]
    [InlineData("true", "github")] // in a workflow
    [InlineData(null, null)]       // on a device: its machine name
    public void ARunsLogRowsNameWhereItRan(string? gitHubActions, string? expected)
        => Assert.Equal(expected ?? Environment.MachineName, maas.DeployFromGitHub.DeployAll.LogSource(gitHubActions));

    // The service reads these four by name when it starts and can deploy nothing with one missing.
    [Fact]
    public void TheServicesSettingsNameWhatItsJobNeeds()
    {
        var eve = System.Text.Json.Nodes.JsonNode.Parse(EveServiceInstall.Settings(@"C:\eve\deploy\eve-deploy.exe", "tenant", "subscription", "example-owner/example-repo"))!["Eve"]!;
        Assert.Equal(@"C:\eve\deploy\eve-deploy.exe", (string?)eve["DeployExecutable"]);
        Assert.Equal("tenant", (string?)eve["TenantId"]);
        Assert.Equal("subscription", (string?)eve["SubscriptionId"]);
        Assert.Equal("example-owner/example-repo", (string?)eve["Repository"]);
    }

    // The desktop puts code nobody checked on the device only when there is no service that can fetch a passing main itself.
    [Theory]
    [InlineData(false, false, false, false, "install")]          // nothing there: the first install
    [InlineData(true, true, true, true, "")]                     // running with its settings: left alone, whatever build the desktop is
    [InlineData(true, true, false, true, "restart")]             // running with old settings: started again, not published
    [InlineData(true, false, true, true, "restart")]             // there but not running: started again, not published
    [InlineData(true, false, true, false, "restart install")]    // there but it will not stay up, so it cannot mend itself
    public async Task TheDesktopInstallsTheServiceOnlyWhenItIsMissingOrWillNotRun(bool installed, bool running, bool settingsCurrent, bool staysRunning, string expected)
    {
        var did = new List<string>();
        await EveServiceInstall.EnsureAsync(installed, () => Task.FromResult(running), settingsCurrent,
            () => { did.Add("restart"); return Task.CompletedTask; }, () => Task.FromResult(staysRunning), () => { did.Add("install"); return Task.FromResult("installed"); });
        Assert.Equal(expected, string.Join(' ', did));
    }

    // An address the desktop could not work out once must not wipe the one the tray's Open uses.
    [Theory]
    [InlineData("https://new.example", "https://old.example", "https://new.example")] // worked out: the new one
    [InlineData("", "https://old.example", "https://old.example")]                   // not worked out: the one held
    [InlineData("", null, "")]                                                        // not worked out and none held
    public void TheServicesSettingsKeepAnAddressThatCouldNotBeWorkedOut(string address, string? heldAddress, string expected)
    {
        string? held = heldAddress is null ? null : EveServiceInstall.Settings("deploy", "tenant", "subscription", "owner/repo", heldAddress);
        Assert.Equal(EveServiceInstall.Settings("deploy", "tenant", "subscription", "owner/repo", expected),
            EveServiceInstall.SettingsFor(held, "deploy", "tenant", "subscription", "owner/repo", address));
    }

    // The task starts at this account's own sign-in, the one logon trigger a standard user may register, and runs from beside the clone, outside
    // the AppData the packaged desktop's writes are hidden in.
    [SkippableFact]
    public void TheTaskStartsAtThisAccountsSignInFromBesideTheClone()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "the service is a Windows scheduled task, and its paths are joined by Windows' separator");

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
        var lines = UpdateSelf.SwapScript(@"C:\repos\eve-installed", 42, "def456", "1.2026.1215.800", "1.2026.1214.700").Split('\n').Select(line => line.Trim()).ToList();
        int waits = lines.FindIndex(line => line.Contains("PID eq 42")), moves = lines.FindIndex(line => line.StartsWith("move \"C:\\repos\\eve-installed\\staging\\service\""));
        int records = lines.FindIndex(line => line.EndsWith("echo def456")), starts = lines.FindIndex(line => line.StartsWith("start \"\" /D") && line.EndsWith("service\\eve-service.exe\""));
        Assert.True(waits >= 0 && waits < moves && moves < records && records < starts);
    }

    // The build a swap replaced is written only after the new build is recorded, so a swap that failed leaves no update for the start row to report.
    [Fact]
    public void The_swap_leaves_the_build_it_replaced_only_when_it_succeeds()
    {
        var lines = UpdateSelf.SwapScript(@"C:\repos\eve-installed", 42, "def456", "1.2026.1215.800", "1.2026.1214.700").Split('\n').Select(line => line.Trim()).ToList();
        int records = lines.FindIndex(line => line.EndsWith("echo 1.2026.1215.800")), replaced = lines.FindIndex(line => line.Contains(UpdateSelf.UpdatedFromFile) && line.EndsWith("echo 1.2026.1214.700"));
        Assert.True(records >= 0 && records < replaced && replaced < lines.IndexOf(":start"));
    }

    // Every move in the swap has a way out that skips recording the build, so a swap that half failed is built again rather than called current.
    [Fact]
    public void A_failed_move_records_nothing_and_leaves_a_reason()
    {
        var lines = UpdateSelf.SwapScript(@"C:\repos\eve-installed", 42, "def456", "1.2026.1215.800", "1.2026.1214.700").Split('\n').Select(line => line.Trim()).ToList();
        var moves = lines.Where(line => line.StartsWith("move ") && !line.EndsWith("goto movedaside")).ToList();
        Assert.Equal(2, moves.Count);
        Assert.All(moves, move => Assert.Contains("|| (", move));
        Assert.All(moves, move => Assert.Contains(UpdateSelf.FailureFile + "\" echo", move));
        Assert.All(moves, move => Assert.EndsWith("goto start)", move));
        Assert.True(lines.IndexOf(":start") > lines.FindIndex(line => line.EndsWith("echo def456")));
    }

    // The move aside is tried again every two seconds, since Windows can hold the old copy's folder a moment after it ends, and only after
    // the last try does it leave its reason and start the old copy, so the build is not recorded.
    [Fact]
    public void The_move_aside_is_tried_again_before_it_gives_up()
    {
        var lines = UpdateSelf.SwapScript(@"C:\repos\eve-installed", 42, "def456", "1.2026.1215.800", "1.2026.1214.700").Split('\n').Select(line => line.Trim()).ToList();
        int loop = lines.IndexOf(":moveaside"), move = lines.FindIndex(line => line.StartsWith("move \"C:\\repos\\eve-installed\\service\""));
        int again = lines.FindIndex(line => line.StartsWith($"if %tries% lss {UpdateSelf.MoveAsideTries} ") && line.EndsWith("goto moveaside)"));
        int gives = lines.FindIndex(line => line.Contains("could not be moved aside") && line.EndsWith("goto start")), moved = lines.IndexOf(":movedaside");
        Assert.True(loop >= 0 && loop < move && move < again && again < gives && gives < moved);
        Assert.EndsWith("&& goto movedaside", lines[move]);
        Assert.True(moved < lines.FindIndex(line => line.EndsWith("echo def456")));
    }

    // A reason the swap left is reported once and then removed, so the pass after it builds again; no note is no failure.
    [Fact]
    public void A_stopped_update_is_reported_once()
    {
        string folder = Directory.CreateTempSubdirectory("eve-update-").FullName;
        try
        {
            Assert.Null(UpdateSelf.TakeLastFailure(folder));
            File.WriteAllText(Path.Combine(folder, UpdateSelf.FailureFile), "the deploy folder could not be cleared \r\n");
            Assert.Equal("the deploy folder could not be cleared", UpdateSelf.TakeLastFailure(folder));
            Assert.Null(UpdateSelf.TakeLastFailure(folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // The build main offers is read from its manifest's Identity, not from any other Version in it.
    [Theory]
    [InlineData("<Identity Name=\"x\" Version=\"1.2026.1215.800\" />", "1.2026.1215.800")] // on one line
    [InlineData("<Identity\n  Name=\"x\"\n  Version=\"1.2026.1215.800\" />", "1.2026.1215.800")] // across lines, as the manifest writes it
    [InlineData("<Dependency Version=\"10.0.1\" />", null)] // no Identity
    public void The_offered_build_is_the_manifests_identity(string manifest, string? build)
        => Assert.Equal(build, GitHubMain.BuildOf(manifest));

    // main's commit is read from git ls-remote's answer, and an answer without main is no commit.
    [Theory]
    [InlineData("0123456789abcdef0123456789abcdef01234567\trefs/heads/main\n", "0123456789abcdef0123456789abcdef01234567", "main listed")]
    [InlineData("", null, "nothing answered")]
    [InlineData("0123456789abcdef0123456789abcdef01234567\trefs/heads/other\n", null, "another branch only")]
    public void Mains_commit_is_read_from_ls_remote(string answer, string? commit, string equivalenceClass)
        => Assert.True(commit == GitHubMain.CommitOf(answer), equivalenceClass);

    // A failure reaches Logs once per reason: written when new or changed, not again on every pass it repeats, and never for a success.
    [Theory]
    [InlineData(null, false, "sign-in expired", true)]                 // first failure since the job last succeeded
    [InlineData("sign-in expired", false, "sign-in expired", false)]   // the same failure on the next pass
    [InlineData("sign-in expired", false, "file not found", true)]     // the reason changed
    [InlineData(null, true, "", false)]                                // the job succeeded
    public void AFailureIsSentToLogsOncePerReason(string? written, bool succeeded, string detail, bool sent)
        => Assert.Equal(sent, SendFailureToLogs.IsNew(written, new JobResult("Deploy Person Rows", succeeded, detail)));

    // The row names the job and gives its whole reason, read in Logs as the tray's hover once showed it.
    [Fact]
    public void AFailuresRowNamesTheJobAndItsReason()
        => Assert.Equal("Update failed: dotnet publish exited 1: NU1101", SendFailureToLogs.Message(new JobResult("Update", false, "dotnet publish exited 1: NU1101")));

    // The tray offers Sign In needed only while a job failed because eve-deploy had no sign-in, not for any other failure.
    [Theory]
    [InlineData(false, "eve-deploy person exited 3: Sign In needed: AADSTS135010", true)] // the sign-in expired
    [InlineData(false, "eve-deploy person exited 1: NU1101", false)]                      // another failure
    [InlineData(true, "", false)]                                                         // the job succeeded
    public void SignInIsNeededOnlyForAMissingSignIn(bool succeeded, string detail, bool needed)
        => Assert.Equal(needed ? "Sign In needed" : "Sign In", SignIn.MenuText(SignIn.IsNeeded([new JobResult("Deploy Person Rows", succeeded, detail)])));

    // An open desktop updates itself, so the service leaves it alone rather than closing it under the owner.
    [Fact]
    public async Task TheServiceLeavesAnOpenDesktopToUpdateItself()
        => await new UpdateDesktop("no-such-eve-deploy", "tenant", "subscription", () => true).RunAsync(CancellationToken.None);

    // A closed desktop is updated through eve-deploy, so a failure to start it is the job's failure, sent to Logs.
    [Fact]
    public async Task TheServiceUpdatesAClosedDesktop()
        => await Assert.ThrowsAnyAsync<Exception>(() => new UpdateDesktop("no-such-eve-deploy", "tenant", "subscription", () => false).RunAsync(CancellationToken.None));

    // The clone the desktop is built from is the one folder beside eve-installed holding the solution; the service's own source clone is inside it.
    [Theory]
    [InlineData("clone", "clone", null)]                     // one clone beside the install
    [InlineData("", null, "no clone holding eve.slnx")]      // none beside it
    [InlineData("clone,old-clone", null, "more than one")]   // two to choose between
    public void TheDesktopIsBuiltFromTheCloneBesideTheInstall(string clones, string? found, string? problem)
    {
        string parent = Path.Combine(Path.GetTempPath(), "devices");
        var holding = clones.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(name => Path.Combine(parent, name)).ToHashSet();
        var (root, why) = maas.DeployFromGitHub.UpdateDesktop.FindClone(Path.Combine(parent, "eve-installed"),
            _ => [.. holding, Path.Combine(parent, "eve-installed"), Path.Combine(parent, "maas-packages")], holding.Contains);
        Assert.Equal(found is null ? null : Path.Combine(parent, found), root);
        if (problem is null)
            Assert.Null(why);
        else
            Assert.Contains(problem, why ?? string.Empty);
    }

    // The owner's archive clone follows the same repository as his working one, so the clone named for the repository is the one built.
    [Theory]
    [InlineData("eve,eve-archive", "eve", "eve")]  // two clones, one named for the repository
    [InlineData("eve,eve-archive", null, null)]    // the repository unread: still two to choose between
    [InlineData("work,eve-archive", "eve", null)]  // neither named for it
    public void OfTwoClonesTheOneNamedForTheRepositoryIsBuilt(string clones, string? repositoryName, string? found)
    {
        string parent = Path.Combine(Path.GetTempPath(), "devices");
        var holding = clones.Split(',').Select(name => Path.Combine(parent, name)).ToHashSet();
        var (root, _) = maas.DeployFromGitHub.UpdateDesktop.FindClone(Path.Combine(parent, "eve-installed"), _ => holding, holding.Contains, repositoryName);
        Assert.Equal(found is null ? null : Path.Combine(parent, found), root);
    }

    // An archive clone of an older repository also holds the solution, so a clone beside the install counts only when it follows the service's repository.
    [Theory]
    [InlineData("owner/eve", "OWNER/eve", true)]          // the followed repository, any case
    [InlineData("owner/eve", "owner/eve-archive", false)] // an archive clone
    [InlineData("owner/eve", null, false)]                // a folder with no GitHub origin
    [InlineData(null, "owner/eve-archive", true)]         // the service's own clone unread
    public void OnlyACloneOfTheFollowedRepositoryCounts(string? followed, string? clone, bool counts)
        => Assert.Equal(counts, maas.DeployFromGitHub.UpdateDesktop.IsOf(followed, clone));

    // A path is handed to PowerShell in single quotes, so a quote in a folder name is doubled rather than ending the string.
    [Fact]
    public void APathIsQuotedForPowerShell()
        => Assert.Equal("'C:\\Owner''s\\maas.appinstaller'", maas.DeployFromGitHub.UpdateDesktop.Quoted("C:\\Owner's\\maas.appinstaller"));

    // The state file is how the desktop sees a service whose own sign-in fails, so what the service writes is what the desktop reads back.
    [Fact]
    public void TheStateFileReadsBackWhatThePassWrote()
    {
        var jobs = new[] { new ServiceJobState("Start", false, "eve-deploy service-started exited 1"), new ServiceJobState("Update", true, "") };

        var read = ServiceStateFile.Read(ServiceStateFile.Write("1.2026.1221.2232", new DateTimeOffset(2026, 12, 22, 4, 40, 0, TimeSpan.Zero), jobs));

        Assert.NotNull(read);
        Assert.Equal("1.2026.1221.2232", read.Value.Build);
        Assert.Equal(new DateTimeOffset(2026, 12, 22, 4, 40, 0, TimeSpan.Zero), read.Value.PassAt);
        Assert.Equal(jobs, read.Value.Jobs);
    }

    // A file caught mid-write, or one from another shape, is no news rather than a failure to report.
    [Theory]
    [InlineData("")] // nothing written yet
    [InlineData("{\"build\":\"1.2026.1221.2232\",\"pass")] // caught mid-write
    [InlineData("{\"build\":7,\"passAt\":\"2026-12-22T04:40:00Z\",\"jobs\":[]}")] // a field of the wrong kind
    public void AStateFileThatIsNotWholeReadsAsNothing(string text)
        => Assert.Null(ServiceStateFile.Read(text));

    // The Logs row names each failed job with its reason, by the status standard, and when every job ran, which ran.
    [Theory]
    [InlineData(false, "eve-service: build 1.2 | Start: failed, eve-deploy exited 1 - not signed in")] // a failure names the job and its reason
    [InlineData(true, "eve-service: build 1.2 | Start, Update: done")] // every job ran
    public void TheReportNamesWhatFailed(bool succeeded, string expected)
        => Assert.Equal(expected, ServiceStateFile.Summary("1.2",
            [new ServiceJobState("Start", succeeded, succeeded ? "" : "eve-deploy exited 1: not signed in."), new ServiceJobState("Update", true, "")]));

    // eve-deploy runs in its own folder, never the service's, whose appsettings.json is not the one it deploys from.
    [Fact]
    public void EveDeployRunsInItsOwnFolder()
    {
        string executable = Path.Combine(Path.GetTempPath(), "eve-installed", "deploy", "eve-deploy.exe");

        var start = RunDeploy.StartInfo(executable, "tenant", null, ["person", "none"]);

        Assert.Equal(Path.GetDirectoryName(executable), start.WorkingDirectory);
    }

    // The panel's status says whether eve is current, in words that need no build beside them unless one is on its way.
    [Theory]
    [InlineData("nothing newer", "Up to date")] // current
    [InlineData("Build 1.2026.1222.526, installing", "Updating: 1.2026.1222.526")] // an update under way names its build
    [InlineData("GitHub could not be read", "GitHub could not be read")] // neither is known, and why
    [InlineData("not looked yet", "Not looked yet")] // the first pass has not run
    public void ThePanelsStatusSaysWhetherEveIsCurrent(string available, string expected)
        => Assert.Equal(expected, PanelContent.Status(available));

    // A look at main says when it was, so a status hours old does not read as now.
    [Fact]
    public void ThePanelsStatusSaysWhenItLooked()
        => Assert.Equal("Up to date, checked 11:08 AM", PanelContent.Status(ServiceState.NothingNewer, new DateTimeOffset(2026, 12, 22, 11, 8, 0, TimeSpan.Zero)));

    // Errors lists every job that failed with its reason, a missing sign-in first, since the others behind it fail until it is done.
    [Fact]
    public void ThePanelListsEveryFailureASignInFirst()
    {
        var errors = PanelContent.Errors([new("Deploy Person Rows", false, "a row failed "), new("Update", true, ""), new("Start", false, "eve-deploy: Sign In needed")]);

        Assert.Equal([new PanelError("Start", "Microsoft needs you to sign in again."), new PanelError("Deploy Person Rows", "a row failed")], errors);
        Assert.Empty(PanelContent.Errors([new("Update", true, "")]));
        // One cause that stopped two jobs is one error naming both.
        Assert.Equal([new PanelError("Deploy Person Rows, Start", "a file was not found.")],
            PanelContent.Errors([new("Deploy Person Rows", false, "eve-deploy person exited 1: a file was not found."), new("Start", false, "eve-deploy service-started exited 1: a file was not found.")]));
    }

    // A failure is shown in plain words; what is cut is what only a developer reads, and Copy Error keeps it.
    [Theory]
    [InlineData("eve-deploy person exited -532462766: System.IO.FileNotFoundException: deploy-manifest.json was not found. The deploy engine cannot check.", "deploy-manifest.json was not found.")] // a crash
    [InlineData("eve-deploy person exited 3: Sign In needed: AADSTS135010", "Microsoft needs you to sign in again.")] // a sign-in that ran out
    [InlineData("the last update stopped: service.old could not be cleared", "the last update stopped: service.old could not be cleared")] // already plain
    [InlineData("build 1.2026.1222.1048 did not install", "build 1.2026.1222.1048 did not install")] // a build's points end no sentence
    public void AFailureIsShownInPlainWords(string detail, string expected)
        => Assert.Equal(expected, PanelContent.Plain(detail));

    // A build's time is said as a person says it.
    [Theory]
    [InlineData("2026-12-22T10:51:00Z", "10:51 AM")] // today
    [InlineData("2026-12-21T16:05:00Z", "Yesterday, 4:05 PM")] // the day before
    [InlineData("2026-12-19T09:00:00Z", "December 19, 9:00 AM")] // earlier
    public void ABuildsTimeIsSaidAsAPersonSaysIt(string when, string expected)
        => Assert.Equal(expected, PanelContent.When(DateTimeOffset.Parse(when, System.Globalization.CultureInfo.InvariantCulture), new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero)));

    // What's New lists main's builds from GitHub's commits, newest first as GitHub gives them, each title without its build and pull request tags, one that names no build among them;
    // a merged pull request's title is its merge commit's second line, and a commit made along the way on its branch is left out.
    [Fact]
    public void WhatsNewListsMainsBuildsByTitle()
    {
        const string commits = """
            [{"commit":{"message":"Worker 4: the desktop takes its own Zoom (build 1.2026.1222.448) (#474)\n\n* The first commit\n\nAbout: Interface\n\n* The next","committer":{"date":"2026-12-22T10:54:00Z"}}},
             {"commit":{"message":"Merge main into 202612220248","committer":{"date":"2026-12-22T10:50:00Z"}}},
             {"commit":{"message":"Merge pull request #475 from example-owner/202612220440\n\nSpacing holds (build 1.2026.1222.440)","committer":{"date":"2026-12-22T10:48:00Z"}}},
             {"commit":{"message":"The test's words (build 1.2026.1222.439)","committer":{"date":"2026-12-22T10:46:00Z"}}},
             {"commit":{"message":"Dark or Light (#473)","committer":{"date":"2026-12-22T10:42:00Z"}}}]
            """;

        var releases = PanelContent.Releases(commits);

        Assert.Equal(new[] { "The desktop takes its own Zoom|1.2026.1222.448", "Spacing holds|1.2026.1222.440", "Dark or Light|" }, releases.Select(release => $"{release.Note.Title}|{release.Build}"));
        Assert.Equal(new ChangeNote("The desktop takes its own Zoom", "Developer 4", "Interface"), releases[0].Note);
        Assert.Equal(string.Empty, releases[1].Note.About);
        Assert.Equal(new DateTimeOffset(2026, 12, 22, 10, 54, 0, TimeSpan.Zero), releases[0].When);
    }

    // Who made a change leaves the front of its title for the small line beneath it, and only a maker's name does.
    [Theory]
    [InlineData("Developer 4: the panel has icons", "The panel has icons", "Developer 4")] // a developer
    [InlineData("Worker 4: the panel has icons", "The panel has icons", "Developer 4")] // the same, merged before the word changed
    [InlineData("Hearth 02: only your press opens it", "Only your press opens it", "Hearth 02", "Hardware")] // a team, whose subject it takes
    [InlineData("eve: the panel has icons", "The panel has icons", "eve")] // the main conversation
    [InlineData("Error Manager: my logs say why", "My logs say why", "Error Manager", "Error")] // a manager, the same
    [InlineData("add_user: one permission", "add_user: one permission", "")] // a colon after something else, its first letter kept
    public void AChangesMakerLeavesItsTitle(string merged, string title, string maker, string about = "")
        => Assert.Equal(new ChangeNote(title, maker, about), ChangeNote.Read(merged, []));

    // A change's title names its category and its message says the rest: what it does for the person, and who made it. A title that names none takes no
    // sentence, since what stands beneath an older one is its commits.
    [Theory]
    [InlineData("Security: Your Press Only", "**Only** you can say yes.|By: Worker 3|Joined-change: 7 abc", "Security", "Your Press Only", "Developer 3", "Only you can say yes.")] // as it is written now
    [InlineData("interface: Smaller Pills", "", "Interface", "Smaller Pills", "", "")] // nothing beneath, and the word in any case
    [InlineData("Security: Your Press Only", "* The first commit|About: Queue", "Security", "Your Press Only", "", "")] // commits beneath, and the title's own word wins
    [InlineData("Hearth 02: only your press opens it", "Some words.|About: Security", "Security", "Only your press opens it", "Hearth 02", "")] // as it was written before
    public void AChangeOpensWithItsCategoryAndSaysWhatItDoes(string title, string beneath, string about, string words, string maker, string sentence)
        => Assert.Equal(new ChangeNote(words, maker, about) { Sentence = sentence }, ChangeNote.Read(title, beneath.Split('|')));

    // A title set_queue_item takes: a category on the list, then one to four words.
    [Theory]
    [InlineData("Security: Your Press Only", true)] // as asked for
    [InlineData("Gardening: Water The Roses", false)] // a category not on the list
    [InlineData("Security:", false)] // a category and nothing else
    [InlineData("Security: a button only you can press", false)] // more than four words
    [InlineData("A button only you can press", false)] // no category
    public void ATitleIsACategoryAndAFewWords(string title, bool taken)
        => Assert.Equal(taken, maas.Data.ShortTitle.Refusal(title) is null);

    // What a change is about is said by a line of its own with a word that has an icon; anything else is nothing, never a guess.
    [Theory]
    [InlineData("About: Hardware", "Hardware")] // said
    [InlineData("  about: github", null)] // the line's name is written as it is named
    [InlineData("About: github", "GitHub")] // the word in any case
    [InlineData("About: Devil's Advocate", "Devil's Advocate")] // a category of two words
    [InlineData("About: Worker", "Developer")] // the word before it changed
    [InlineData("About: Gardening", null)] // a word with no icon
    [InlineData("About: Hardware and its key", null)] // a sentence that happens to begin so
    public void AChangeSaysWhatItIsAbout(string line, string? about)
        => Assert.Equal(about, ChangeNote.AboutOf(line));

    // Every icon, eve's e for none among them, is SVG that reads as XML, since both the page and the panel draw the same text.
    [Fact]
    public void EverySubjectsIconIsWellFormed()
        => Assert.All(maas.Deploy.SubjectIcons.Words.Append(string.Empty), word => Assert.Equal("svg", System.Xml.Linq.XElement.Parse(maas.Deploy.SubjectIcons.Svg(word, "#ffffff")).Name.LocalName));

    // The small line leaves out a maker the change does not name.
    [Theory]
    [InlineData("Developer 4", "Developer 4 | 8:32 AM | 1.2026.1224.828")] // named
    [InlineData("", "8:32 AM | 1.2026.1224.828")] // not named
    public void AChangesSmallLineSaysWhoWhenAndTheBuild(string maker, string line)
        => Assert.Equal(line, new ChangeNote("Icons", maker, string.Empty).Detail("8:32 AM", "1.2026.1224.828"));

    // A machine's locks read through Logs: the gaps lead, since they are what the owner acts on, and an account's name never leaves the machine.
    [Theory]
    [InlineData( // a fresh machine as Hearth was found: one administrator, Remote Desktop open to any address, administrator commands not asked
        """{"bitLocker":2,"secureBoot":0,"firewallOff":"","remoteDesktopDenied":0,"remoteDesktopScopes":"Any","administrators":"DEVICE\\someone","userAccountControl":1,"adminPrompt":0,"antivirus":true,"tamperProtected":true,"signatureAgeDays":0}""",
        "Device locks: disk not encrypted, Secure Boot off, Remote Desktop open to any address, administrator commands not asked, firewall on, Windows Security on, administrators 1")]
    [InlineData( // every lock in place, Remote Desktop kept to the home network
        """{"bitLocker":1,"secureBoot":1,"firewallOff":"","remoteDesktopDenied":0,"remoteDesktopScopes":"LocalSubnet","administrators":"A\\one|A\\two","userAccountControl":1,"adminPrompt":5,"antivirus":true,"tamperProtected":true,"signatureAgeDays":1}""",
        "Device locks: disk encrypted, Secure Boot on, firewall on, Remote Desktop local only, administrator commands asked, Windows Security on, administrators 2")]
    [InlineData( // nothing could be read: each lock is unknown rather than the reading failing
        "",
        "Device locks: disk encryption unknown because Windows gave no answer, Secure Boot unknown because Windows gave no answer, firewall unknown because Windows gave no answer, Remote Desktop's reach unknown because Windows gave no answer, administrator prompt unknown because Windows gave no answer, Windows Security unknown because Windows gave no answer, administrators unknown because Windows gave no answer")]
    [InlineData( // nobody signed in, as Hearth runs: the shell does not know and what Windows recorded at its start answers
        """{"bitLocker":0,"bitLockerAtStart":1,"secureBoot":1,"firewallOff":"","remoteDesktopDenied":1,"userAccountControl":1,"adminPrompt":5,"antivirus":true,"tamperProtected":true,"administrators":"A\\one","why":{}}""",
        "Device locks: disk encrypted when Windows started, Secure Boot on, firewall on, Remote Desktop off, administrator commands asked, Windows Security on, administrators 1")]
    [InlineData( // nobody signed in and the disk open at the start
        """{"bitLocker":null,"bitLockerAtStart":0,"secureBoot":1,"firewallOff":"","remoteDesktopDenied":1,"userAccountControl":1,"adminPrompt":5,"antivirus":true,"tamperProtected":true,"administrators":"A\\one"}""",
        "Device locks: disk not encrypted when Windows started, Secure Boot on, firewall on, Remote Desktop off, administrator commands asked, Windows Security on, administrators 1")]
    [InlineData( // Windows refuses two readings: its own first sentence is the reason, without marks or a path that could name a person; a disk being decrypted is not called encrypted by its start
        """{"bitLocker":4,"bitLockerAtStart":1,"secureBoot":1,"firewallOff":null,"remoteDesktopDenied":1,"userAccountControl":1,"adminPrompt":5,"antivirus":true,"tamperProtected":true,"administrators":null,"why":{"firewallOff":"Access is denied. \r\nTry again","administrators":"Cannot find path 'C:\\Users\\someone' (0x5): refused"}}""",
        "Device locks: disk not encrypted, firewall unknown because Access is denied, Secure Boot on, Remote Desktop off, administrator commands asked, Windows Security on, administrators unknown because Cannot find path 'a path' 0x5 refused")]
    [InlineData( // Remote Desktop refused outright, a firewall profile off and old virus definitions
        """{"bitLocker":3,"secureBoot":1,"firewallOff":"Public|Private","remoteDesktopDenied":1,"userAccountControl":1,"adminPrompt":5,"antivirus":true,"tamperProtected":false,"signatureAgeDays":9,"administrators":""}""",
        "Device locks: firewall off for Public and Private, Windows Security or tamper protection off, virus definitions 9 days old, disk encrypted, Secure Boot on, Remote Desktop off, administrator commands asked, administrators 0")]
    public void ADevicesLocksReadAsOneLogsRow(string reading, string message)
        => Assert.Equal(message, ReadDeviceLocks.Message(ReadDeviceLocks.Parse(reading)));

    // The script runs only on Windows, so GitHub's machine is where a mistake in it shows; its firewall is read either way, never dropped as an empty list.
    [SkippableFact]
    public async Task TheDeviceLocksScriptRunsOnWindows()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows PowerShell and Windows' locks are only on Windows");

        string message = await ReadDeviceLocks.ReadMessageAsync(CancellationToken.None);

        Assert.StartsWith("Device locks: ", message, StringComparison.Ordinal);
        Assert.DoesNotContain("firewall unknown", message, StringComparison.Ordinal);
        Assert.DoesNotContain("administrators unknown", message, StringComparison.Ordinal);
    }

    // An unchanged reading is not news: it is sent when it changes and once a day, so Logs is not filled every five minutes.
    [Theory]
    [InlineData(null, null, true)]           // never sent since the service started
    [InlineData("same", 1.0, false)]         // unchanged within the day
    [InlineData("before", 1.0, true)]        // a lock changed
    [InlineData("same", 24.0, true)]         // a day has passed
    public void ADevicesLocksAreSentWhenTheyChange(string? lastMessage, double? hoursAgo, bool due)
    {
        var now = new DateTimeOffset(2026, 12, 23, 18, 0, 0, TimeSpan.Zero);
        Assert.Equal(due, SendReading.IsDue(lastMessage, "same", hoursAgo is null ? null : now.AddHours(-hoursAgo.Value), now));
    }

    // Remote Desktop fails with one message whatever is wrong with Hearth's name, so each way of asking is told apart, and no address reaches Logs.
    [Theory]
    [InlineData( // the name known to the router alone, which this device never asks
        """{"usual":"not found","local":"not found","router":"answers","neighbours":"not found","neighboursAllowed":false,"localAllowed":true,"network":"Public"}""",
        "Finding Hearth by name: Hearth not found, Hearth.local not found, asked of the router answers, asked of the network not found, asking the network turned off, .local names allowed, network public")]
    [InlineData( // the name known, at an address where Hearth no longer is
        """{"usual":"silent","local":"answers","router":"silent","neighbours":"answers","neighboursAllowed":true,"localAllowed":true,"network":"Private"}""",
        "Finding Hearth by name: Hearth silent, Hearth.local answers, asked of the router silent, asked of the network answers, asking the network allowed, .local names allowed, network private")]
    [InlineData( // nothing could be read: each part is unknown rather than the reading failing
        "",
        "Finding Hearth by name: Hearth unknown, Hearth.local unknown, asked of the router unknown, asked of the network unknown, asking the network unknown, .local names unknown, network unknown")]
    public void HowADeviceFindsHearthReadsAsOneLogsRow(string reading, string message)
        => Assert.Equal(message, ReadHearthName.Message(reading));

    // The script runs only on Windows, so GitHub's machine, on a network with no Hearth, is where a mistake in it shows before the owner's laptop does.
    [SkippableFact]
    public async Task TheHearthNameScriptRunsOnWindows()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows PowerShell and its name lookups are only on Windows");

        string message = await ReadHearthName.ReadMessageAsync(CancellationToken.None);

        Assert.StartsWith("Finding Hearth by name: Hearth not found, Hearth.local not found, asked of the router not found, asked of the network not found, asking the network ", message, StringComparison.Ordinal);
        Assert.DoesNotContain("asking the network unknown", message, StringComparison.Ordinal);
        Assert.DoesNotContain(".local names unknown", message, StringComparison.Ordinal);
    }

    // A slow reading is taken once in its while, not on every pass, and one that could not be sent is tried on the next.
    [Fact]
    public async Task ASlowReadingIsTakenOnceInItsWhileAndAgainAtOnceWhenNotSent()
    {
        var now = new DateTimeOffset(2026, 12, 24, 14, 0, 0, TimeSpan.Zero);
        int reads = 0;
        bool sends = false;
        var job = new SendReading("test", _ => Task.FromResult($"reading {++reads}"), TimeSpan.FromHours(1),
            (_, _) => sends ? Task.CompletedTask : Task.FromException(new InvalidOperationException("not sent")), () => now);

        await Assert.ThrowsAsync<InvalidOperationException>(() => job.RunAsync(CancellationToken.None));
        sends = true;
        await job.RunAsync(CancellationToken.None);
        now = now.AddMinutes(59);
        await job.RunAsync(CancellationToken.None);
        Assert.Equal(2, reads);

        now = now.AddMinutes(1);
        await job.RunAsync(CancellationToken.None);
        Assert.Equal(3, reads);
    }

    // The gateway will trust a device by a token its TPM key signed: one that checks against the public certificate alone, and dies in five minutes.
    [Fact]
    public void ADevicesTokenChecksAgainstItsPublicCertificate()
    {
        using var key = System.Security.Cryptography.RSA.Create(2048);
        var now = new DateTimeOffset(2026, 12, 23, 18, 0, 0, TimeSpan.Zero);
        byte[] certificate = DeviceKey.PublicCertificate(key, "test-device", now);
        string[] parts = DeviceKey.Token(key, certificate, "https://gateway.example", now, "nonce-1").Split('.');

        using var known = new System.Security.Cryptography.X509Certificates.X509Certificate2(certificate);
        Assert.False(known.HasPrivateKey);
        Assert.Equal(known.Thumbprint, DeviceKey.Thumbprint(certificate));
        using var publicKey = known.GetRSAPublicKey()!;
        Assert.True(publicKey.VerifyData(System.Text.Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"), DeviceKey.Decode(parts[2]),
            System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1));
        using var header = System.Text.Json.JsonDocument.Parse(DeviceKey.Decode(parts[0]));
        Assert.Equal("RS256", header.RootElement.GetProperty("alg").GetString());
        Assert.Equal(DeviceKey.Encode(Convert.FromHexString(known.Thumbprint)), header.RootElement.GetProperty("x5t").GetString());
        using var payload = System.Text.Json.JsonDocument.Parse(DeviceKey.Decode(parts[1]));
        Assert.Equal("https://gateway.example", payload.RootElement.GetProperty("aud").GetString());
        Assert.Equal(300, payload.RootElement.GetProperty("exp").GetInt64() - payload.RootElement.GetProperty("iat").GetInt64());
    }

    // The certificate is kept, since a new one each pass would change the thumbprint the gateway trusts; a new key, after the TPM is cleared, gets a new one.
    [Fact]
    public void ADevicesCertificateIsKeptUntilItsKeyChanges()
    {
        string path = Path.Combine(Path.GetTempPath(), $"device-certificate-{Guid.NewGuid():n}.cer");
        try
        {
            using var key = System.Security.Cryptography.RSA.Create(2048);
            var now = new DateTimeOffset(2026, 12, 23, 18, 0, 0, TimeSpan.Zero);
            byte[] first = MakeDeviceKey.KeptCertificate(key, path, "test-device", now);
            Assert.Equal(first, MakeDeviceKey.KeptCertificate(key, path, "test-device", now.AddDays(1)));
            using var cleared = System.Security.Cryptography.RSA.Create(2048);
            Assert.NotEqual(first, MakeDeviceKey.KeptCertificate(cleared, path, "test-device", now.AddDays(2)));
        }
        finally
        {
            File.Delete(path);
        }
    }

    // Eve Remote's requests and answers held in memory, as the app's storage container holds them, so the exchange is tested without Azure.
    private sealed class HeldHearthWork : maas.Data.IHearthWorkStore
    {
        public readonly Dictionary<string, (string Request, DateTimeOffset Written)> Requests = new();
        public readonly Dictionary<string, string> Answers = new();
        public Func<DateTimeOffset> Clock = () => DateTimeOffset.UnixEpoch;
        // What the other side does at that very moment, for the two that can cross.
        public Action<string>? Answered, Deleted;

        public Task WriteRequestAsync(string id, string request, CancellationToken cancellationToken) { Requests[id] = (request, Clock()); return Task.CompletedTask; }
        public Task<IReadOnlyList<(string Id, string Request, DateTimeOffset Written)>> ListRequestsAsync(CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<(string Id, string Request, DateTimeOffset Written)>>(Requests.OrderBy(pair => pair.Value.Written).Select(pair => (pair.Key, pair.Value.Request, pair.Value.Written)).ToList());
        public Task DeleteRequestAsync(string id, CancellationToken cancellationToken) { Requests.Remove(id); Deleted?.Invoke(id); return Task.CompletedTask; }
        public Task WriteAnswerAsync(string id, string answer, CancellationToken cancellationToken) { Answers[id] = answer; Answered?.Invoke(id); return Task.CompletedTask; }
        public Task<string?> TakeAnswerAsync(string id, CancellationToken cancellationToken)
            => Task.FromResult(Answers.Remove(id, out var answer) ? answer : null);

        // Hearth called in a moment ago unless a test says otherwise, as it does every few seconds.
        public readonly Dictionary<string, string> Records = new() { [maas.Data.HearthWork.LastCalledRecord] = "2026-12-23T17:59:30.0000000+00:00" };
        public int RecordsWritten;
        public Task<string?> ReadRecordAsync(string name, CancellationToken cancellationToken) => Task.FromResult(Records.GetValueOrDefault(name));
        public Task WriteRecordAsync(string name, string record, CancellationToken cancellationToken) { Records[name] = record; RecordsWritten++; return Task.CompletedTask; }
        public Task DeleteRecordAsync(string name, CancellationToken cancellationToken) { Records.Remove(name); return Task.CompletedTask; }
    }

    // A call as Hearth's service makes one: the number eve gave last, signed.
    private static async Task<System.Text.Json.Nodes.JsonObject> SignedAsync(maas.Data.HearthWork hearth, System.Text.Json.Nodes.JsonObject? body = null)
    {
        string number = (await hearth.TakeAsync(new System.Text.Json.Nodes.JsonObject(), CancellationToken.None))!["number"]!.GetValue<string>();
        return maas.Data.HearthWork.WithSignedNumber(body ?? new System.Text.Json.Nodes.JsonObject(), number);
    }

    // A token signed ahead for a later day holds no number eve has made since, so it takes no work, leaves no answer and does not make Hearth look
    // present; the number changing never turns away the real Hearth, nor does a second copy of the function app that has not made the number itself.
    [Fact]
    public async Task OnlyANumberEveMadeInTheLastTenMinutesTakesWorkOrLeavesAnAnswer()
    {
        var store = new HeldHearthWork();
        var now = new DateTimeOffset(2026, 12, 23, 18, 0, 0, TimeSpan.Zero);
        store.Clock = () => now;
        maas.Data.HearthWork Copy() => new(store, () => now, (wait, token) => Task.CompletedTask);
        var hearth = Copy();
        string id = Guid.NewGuid().ToString("N");
        void Ask() => store.Requests[id] = ($"{{\"id\":\"{id}\"}}", now);
        async Task<bool> Takes(maas.Data.HearthWork copy, string? number)
        {
            Ask();
            return (await copy.TakeAsync(maas.Data.HearthWork.WithSignedNumber(new System.Text.Json.Nodes.JsonObject(), number), CancellationToken.None))!["work"] is not null;
        }
        async Task<bool> Answers(string? number)
        {
            var body = new System.Text.Json.Nodes.JsonObject { ["id"] = id, ["answer"] = "text" };
            return (await hearth.CompleteAsync(maas.Data.HearthWork.WithSignedNumber(body, number), CancellationToken.None))!["kept"] is not null;
        }
        string called = store.Records[maas.Data.HearthWork.LastCalledRecord];
        now += TimeSpan.FromMinutes(5);

        Assert.False(await Takes(hearth, null));
        Assert.False(await Takes(hearth, Guid.NewGuid().ToString("N")));
        Assert.False(await Answers(Guid.NewGuid().ToString("N")));
        Assert.Empty(store.Answers);
        Assert.Equal(called, store.Records[maas.Data.HearthWork.LastCalledRecord]);

        string first = (await SignedAsync(hearth))["signedNumber"]!.GetValue<string>();
        Assert.True(await Takes(hearth, first));
        Assert.True(await Takes(Copy(), first));
        now += TimeSpan.FromMinutes(9);
        Assert.True(await Takes(Copy(), first));
        Assert.True(await Takes(hearth, first));
        Assert.True(await Answers(first));
        string second = (await SignedAsync(hearth))["signedNumber"]!.GetValue<string>();
        Assert.NotEqual(first, second);
        now += TimeSpan.FromMinutes(5);
        Assert.False(await Takes(hearth, first));
        Assert.True(await Takes(hearth, second));
    }

    // Stop holds against everything that could go round it: work already waiting, a new request, a call from Hearth and an answer to work it took
    // before; Start lets it work again with nothing from before still waiting, and each is logged once.
    [Fact]
    public async Task AStoppedHearthIsAskedHandedAndHeardNothingUntilItIsStarted()
    {
        var store = new HeldHearthWork();
        var now = new DateTimeOffset(2026, 12, 23, 18, 0, 0, TimeSpan.Zero);
        store.Clock = () => now;
        var logged = new List<string>();
        int waits = 0;
        var hearth = new maas.Data.HearthWork(store, () => now, (wait, token) => { waits++; now += wait; return Task.CompletedTask; }, logged.Add);
        var nothing = new System.Text.Json.Nodes.JsonObject();
        var asker = new System.Text.Json.Nodes.JsonObject { ["userId"] = "test-person" };
        string taken = Guid.NewGuid().ToString("N"), waiting = Guid.NewGuid().ToString("N");
        store.Requests[waiting] = ($"{{\"id\":\"{waiting}\"}}", now);

        await hearth.StopAsync(asker, CancellationToken.None);
        now += TimeSpan.FromMinutes(2);
        var again = await hearth.StopAsync(asker, CancellationToken.None);

        Assert.Equal("2026-12-23T18:00:00.0000000+00:00", again!["stoppedAt"]!.GetValue<string>());
        Assert.Empty(store.Requests);
        var status = await hearth.GetStatusAsync(nothing, CancellationToken.None);
        Assert.False(status!["answered"]!.GetValue<bool>());
        Assert.True(status["stopped"]!.GetValue<bool>());
        Assert.Equal(0, waits);

        store.Requests[waiting] = ($"{{\"id\":\"{waiting}\"}}", now);
        Assert.Null((await hearth.TakeAsync(await SignedAsync(hearth), CancellationToken.None))!["work"]);
        await hearth.CompleteAsync(await SignedAsync(hearth, new System.Text.Json.Nodes.JsonObject { ["id"] = taken, ["answer"] = "late" }), CancellationToken.None);
        Assert.Empty(store.Answers);

        await hearth.StartAsync(asker, CancellationToken.None);
        Assert.Empty(store.Requests);
        store.Requests[waiting] = ($"{{\"id\":\"{waiting}\"}}", now);
        Assert.Equal(waiting, (await hearth.TakeAsync(await SignedAsync(hearth), CancellationToken.None))!["work"]!["id"]!.GetValue<string>());
        Assert.Equal(["Hearth stopped by test-person", "Hearth started by test-person"], logged);
    }

    private sealed class HeldAsks : maas.Data.IWaitingAskStore
    {
        public readonly Dictionary<string, string> Asks = new();
        public Task WriteAsync(string id, string ask, CancellationToken cancellationToken) { Asks.Add(id, ask); return Task.CompletedTask; }
        public Task<IReadOnlyList<(string Id, string Ask)>> ListAsync(CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<(string Id, string Ask)>>(Asks.Select(pair => (pair.Key, pair.Value)).ToList());
        public Task<string?> TakeAsync(string id, CancellationToken cancellationToken) => Task.FromResult(Asks.Remove(id, out var ask) ? ask : null);
    }

    private static (maas.Data.OwnerPress Press, HeldAsks Store, List<string> Ran) Press(Func<DateTimeOffset> now)
    {
        var store = new HeldAsks();
        var ran = new List<string>();
        var work = maas.Data.OwnerPress.Actions.ToDictionary(action => action, action => (Func<System.Text.Json.Nodes.JsonObject, CancellationToken, Task<System.Text.Json.Nodes.JsonNode?>>)((body, _) =>
        {
            ran.Add($"{action} {body.ToJsonString()}");
            return Task.FromResult<System.Text.Json.Nodes.JsonNode?>(new System.Text.Json.Nodes.JsonObject { ["ok"] = true });
        }));
        return (new maas.Data.OwnerPress(store, now, work), store, ran);
    }

    private static System.Text.Json.Nodes.JsonObject Body(string json) => (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(json)!;

    // A question on the queue waits in the same box: answered in the words on the screen, once, and one reworded since is not. What touches a lock or a
    // deletion is left out of Approve All, as an erasing is.
    [Fact]
    public async Task AQuestionOnTheQueueIsAnsweredFromTheSameBox()
    {
        string savedAt = "2026-12-25T15:00:00.0000000Z";
        var answered = new List<System.Text.Json.Nodes.JsonObject>();
        var press = new maas.Data.OwnerPress(new HeldAsks(), () => DateTimeOffset.UnixEpoch, new Dictionary<string, Func<System.Text.Json.Nodes.JsonObject, CancellationToken, Task<System.Text.Json.Nodes.JsonNode?>>>(), null,
            (_, _) => Task.FromResult<System.Text.Json.Nodes.JsonNode?>(Body($$"""{"questions":[{"itemId":"q-000a","savedAt":"{{savedAt}}","question":"Put the new icons live?","words":"If you say yes, pull request 7 goes live."},{"itemId":"q-000b","savedAt":"{{savedAt}}","question":"Clear out the leftovers?","words":"Delete seven."}]}""")),
            (body, _) => { answered.Add(body); return Task.FromResult<System.Text.Json.Nodes.JsonNode?>(new System.Text.Json.Nodes.JsonObject { ["saved"] = true }); });

        var asks = (await press.ListAsync(Body("""{"userId":"test-person"}"""), CancellationToken.None))!["asks"]!.AsArray();
        Assert.Equal([true, false], asks.Select(ask => ask!["undone"]!.GetValue<bool>()));
        Assert.Equal([true, false], asks.Select(ask => ask!["inApproveAll"]!.GetValue<bool>()));
        string id = asks[0]!["id"]!.GetValue<string>();
        savedAt = "2026-12-25T15:01:00.0000000Z";
        var late = await press.AnswerAsync(Body($$"""{"id":"{{id}}","yes":true,"userId":"test-person"}"""), CancellationToken.None);
        Assert.False(late!["done"]!.GetValue<bool>());
        Assert.Empty(answered);

        savedAt = "2026-12-25T15:00:00.0000000Z";
        await press.AnswerAsync(Body($$"""{"id":"{{id}}","yes":true,"userId":"test-person"}"""), CancellationToken.None);
        var saved = Assert.Single(answered);
        Assert.Equal(("q-000a", "Yes", "If you say yes, pull request 7 goes live.", "test-person"), (saved["itemId"]!.GetValue<string>(), saved["answer"]!.GetValue<string>(), saved["words"]!.GetValue<string>(), saved["userId"]!.GetValue<string>()));
    }

    // An ask runs nothing until its own person presses yes, then runs once and exactly as it was asked; the same ask twice waits once, and another
    // person neither sees nor starts it.
    [Fact]
    public async Task WhatAChatAsksForRunsOnceAndOnlyByItsOwnPersonsYes()
    {
        var now = new DateTimeOffset(2026, 12, 24, 18, 0, 0, TimeSpan.Zero);
        var (press, store, ran) = Press(() => now);
        const string asked = """{"id":"be-brief","text":"Be brief","userId":"test-person"}""";
        var answer = await press.AskAsync("set_instruction", Body(asked), CancellationToken.None);
        await press.AskAsync("set_instruction", Body(asked), CancellationToken.None);

        Assert.True(answer!["waitingForPress"]!.GetValue<bool>());
        Assert.Empty(ran);
        string id = Assert.Single(store.Asks).Key;
        var listed = Assert.Single((await press.ListAsync(Body("""{"userId":"test-person"}"""), CancellationToken.None))!["asks"]!.AsArray())!;
        Assert.Equal("Change the instruction be-brief to: Be brief", listed["says"]!.GetValue<string>());
        Assert.Equal("""{"id":"be-brief","text":"Be brief"}""", listed["input"]!.ToJsonString());

        Assert.Empty((await press.ListAsync(Body("""{"userId":"someone-else"}"""), CancellationToken.None))!["asks"]!.AsArray());
        await press.AnswerAsync(Body($$"""{"id":"{{id}}","yes":true,"userId":"someone-else"}"""), CancellationToken.None);
        Assert.Empty(ran);

        var yes = Body($$"""{"id":"{{id}}","yes":true,"userId":"test-person"}""");
        Assert.True((await press.AnswerAsync(yes, CancellationToken.None))!["done"]!.GetValue<bool>());
        Assert.False((await press.AnswerAsync(yes, CancellationToken.None))!["done"]!.GetValue<bool>());
        Assert.Equal([$"set_instruction {asked}"], ran);
    }

    // A prompt changed from a chat says eve wrote it, since the press alone would name the person who allowed it.
    [Fact]
    public async Task APromptAskedForInAChatIsStartedAsEves()
    {
        var (press, store, ran) = Press(() => DateTimeOffset.UnixEpoch);
        await press.AskAsync("set_prompt", Body("""{"name":"Find","version":1,"askedInChat":false,"userId":"test-person"}"""), CancellationToken.None);
        await press.AnswerAsync(Body($$"""{"id":"{{store.Asks.Keys.Single()}}","yes":true,"userId":"test-person"}"""), CancellationToken.None);

        Assert.Equal(["set_prompt {\"name\":\"Find\",\"version\":1,\"askedInChat\":true,\"userId\":\"test-person\"}"], ran);
    }

    // No drops the ask, and a day drops it unanswered, so neither can be started afterwards.
    [Theory]
    [InlineData(false, 0, "turned down")]
    [InlineData(true, 25, "pressed the day after")]
    public async Task AnAskTurnedDownOrADayOldStartsNothing(bool yes, int hours, string equivalenceClass)
    {
        var now = new DateTimeOffset(2026, 12, 24, 18, 0, 0, TimeSpan.Zero);
        var (press, store, ran) = Press(() => now);
        await press.AskAsync("purge_data", Body("""{"kind":"graph","userId":"test-person"}"""), CancellationToken.None);
        string id = store.Asks.Keys.Single();
        now += TimeSpan.FromHours(hours);
        var answer = await press.AnswerAsync(Body($$"""{"id":"{{id}}","yes":{{(yes ? "true" : "false")}},"userId":"test-person"}"""), CancellationToken.None);

        Assert.True(!answer!["done"]!.GetValue<bool>() && ran.Count == 0 && store.Asks.Count == 0, equivalenceClass);
    }

    // A chat gone wrong can neither bury the page in asks nor make one too long to read, and an ask for anything else is no ask.
    [Fact]
    public async Task WhatWaitsForAPressIsBounded()
    {
        var (press, store, _) = Press(() => DateTimeOffset.UnixEpoch);
        for (int number = 0; number < maas.Data.OwnerPress.MostWaiting; number++)
            await press.AskAsync("set_instruction", Body($$"""{"text":"{{number}}","userId":"test-person"}"""), CancellationToken.None);

        await Assert.ThrowsAsync<InvalidOperationException>(() => press.AskAsync("start_hearth", Body("""{"userId":"test-person"}"""), CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => press.AskAsync("set_instruction", Body($$"""{"text":"{{new string('a', maas.Data.OwnerPress.LongestAsk)}}","userId":"test-person"}"""), CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => press.AskAsync("set_prices", Body("""{"userId":"test-person"}"""), CancellationToken.None));
        Assert.Equal(maas.Data.OwnerPress.MostWaiting, store.Asks.Count);
    }

    // What waits is one line a thing: a newer ask holds what the older did and takes its place, unless joining would lose or vouch for something nobody asked for together.
    [Theory]
    [InlineData("set_prompt", """{"name":"Find","words":"A"}""", """{"name":"find","words":"B"}""", """{"name":"find","words":"B"}""", "newer words for the same prompt")]
    [InlineData("set_prompt", """{"name":"Find","inUse":true}""", """{"name":"Find","words":"B"}""", """{"name":"Find","words":"B","inUse":true}""", "each asks for something the other doesn't")]
    [InlineData("set_prompt", """{"name":"Find","version":2,"readVersion":3}""", """{"name":"Find","words":"B","readVersion":4}""", """{"name":"Find","words":"B","readVersion":4}""", "made on another version, and the newer settles all of it")]
    [InlineData("set_prompt", """{"name":"Find","inUse":false,"readVersion":3}""", """{"name":"Find","words":"B","readVersion":4}""", null, "made on another version, and it holds more")]
    [InlineData("set_prompt", """{"name":"Say Less","tier":"Silver Chunk","words":"A"}""", """{"name":"Say Less","words":"B"}""", null, "one adds the prompt and one changes it")]
    [InlineData("set_prompt", """{"name":"Find","words":"A"}""", """{"name":"Check","words":"B"}""", null, "two prompts")]
    [InlineData("set_instruction", """{"id":"be-brief","retired":true}""", """{"id":"be-brief","text":"B"}""", """{"id":"be-brief","text":"B"}""", "an instruction kept after all is not deleted by the older ask")]
    [InlineData("set_instruction", """{"text":"A"}""", """{"text":"B"}""", null, "two new instructions")]
    [InlineData("add_user", """{"name":"alex","displayName":"A"}""", """{"name":"Alex"}""", """{"name":"Alex"}""", "one account")]
    [InlineData("purge_data", """{"kind":"graph"}""", """{"kind":"logs"}""", null, "two erasings")]
    public async Task ANewerAskTakesTheOldersPlace(string action, string older, string newer, string? joined, string equivalenceClass)
    {
        var now = new DateTimeOffset(2026, 12, 24, 18, 0, 0, TimeSpan.Zero);
        var (press, store, ran) = Press(() => now);
        System.Text.Json.Nodes.JsonObject Asked(string input) { var body = Body(input); body["userId"] = "test-person"; return body; }
        await press.AskAsync(action, Asked(older), CancellationToken.None);
        string first = store.Asks.Keys.Single();
        now += TimeSpan.FromHours(1);
        var answer = (await press.AskAsync(action, Asked(newer), CancellationToken.None))!;
        var listed = (await press.ListAsync(Body("""{"userId":"test-person"}"""), CancellationToken.None))!["asks"]!.AsArray();

        Assert.True(listed.Count == (joined is null ? 2 : 1) && answer["tookThePlaceOf"] is null == joined is null, equivalenceClass);
        Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(Body(joined ?? newer), listed[^1]!["input"]), $"{equivalenceClass}: {listed[^1]!["input"]}");
        if (joined is null)
            return;
        // A press on the line that went, drawn before the newer ask came, starts nothing.
        Assert.False((await press.AnswerAsync(Body($$"""{"id":"{{first}}","yes":true,"userId":"test-person"}"""), CancellationToken.None))!["done"]!.GetValue<bool>());
        Assert.Empty(ran);
        Assert.Equal(now, DateTimeOffset.Parse(listed[0]!["askedAt"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture));
    }

    // Ten is counted after joining, so a full page still takes a newer ask about something on it; what it refuses, it answers with what is there. Another person's ask is never joined.
    [Fact]
    public async Task AFullPageTakesANewerAskAndNamesWhatItHolds()
    {
        var (press, store, _) = Press(() => DateTimeOffset.UnixEpoch);
        for (int number = 0; number < maas.Data.OwnerPress.MostWaiting; number++)
            await press.AskAsync("set_prompt", Body($$"""{"name":"Prompt {{number}}","words":"A","userId":"test-person"}"""), CancellationToken.None);

        await press.AskAsync("set_prompt", Body("""{"name":"Prompt 3","words":"B","userId":"test-person"}"""), CancellationToken.None);
        Assert.Equal(maas.Data.OwnerPress.MostWaiting, store.Asks.Count);
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => press.AskAsync("set_prompt", Body("""{"name":"One More","words":"A","userId":"test-person"}"""), CancellationToken.None));
        Assert.Contains("\"Prompt 3\"", refused.Message, StringComparison.Ordinal);
        await press.AskAsync("set_prompt", Body("""{"name":"Prompt 3","words":"C","userId":"someone-else"}"""), CancellationToken.None);
        Assert.Equal(maas.Data.OwnerPress.MostWaiting + 1, store.Asks.Count);
    }

    // The words the page shows are eve's own, made from what would run.
    [Theory]
    [InlineData("start_hearth", "{}", "Let Hearth work for eve again")]
    [InlineData("purge_data", """{"kind":"graph"}""", "Erase Graph from memory: the nouns, links and places taken from past turns, and their vectors. The hourly backup keeps its copy until somebody removes it, and restoring it would bring them back")]
    [InlineData("purge_data", """{"kind":"logs"}""", "Erase Logs for good: the record of what went wrong")] // the kind the backup leaves out
    [InlineData("purge_data", """{"kind":"transcripts"}""", "Erase Transcripts from memory: every past turn: what was said and what it ran on. The hourly backup keeps its copy until somebody removes it, and restoring it would bring them back")] // a kind the backup copies is never said to go for good
    [InlineData("set_instruction", """{"text":"Be brief","for":"Developer 2"}""", "Add an instruction for Developer 2: Be brief")]
    [InlineData("set_instruction", """{"id":"be-brief","retired":true,"text":"a kinder telling"}""", "Delete the instruction be-brief")]
    [InlineData("set_prompt", """{"name":"find","words":"New words","because":"a kinder telling"}""", "Change the words of the prompt \"find\"")] // the reason is the chat's own, so it isn't said as eve's
    [InlineData("set_prompt", """{"name":"Find","version":2}""", "Put back version 2 of the prompt \"Find\"")]
    [InlineData("set_prompt", """{"name":"Find","version":2,"inUse":false}""", "Put back version 2 of the prompt \"Find\" and change whether it is in use")] // a second change is never left unsaid
    [InlineData("set_prompt", """{"name":"Find","inUse":false,"position":30}""", "Change the place, whether it is in use of the prompt \"Find\"")]
    [InlineData("set_prompt", """{"name":"Find","newName":"Select Memories"}""", "Change the name, to \"Select Memories\" of the prompt \"Find\"")]
    [InlineData("set_prompt", """{"name":"Say Less","tier":"Silver Chunk","words":"Shorter."}""", "Add the prompt \"Say Less\" to Silver Chunk")]
    [InlineData("add_user", """{"name":"Alex-Phone","displayName":"nobody new"}""", "Let a new person sign in to eve, as the account alex-phone, shown as \"nobody new\"")] // a name shown that tries to say otherwise stands in quotation marks
    [InlineData("add_user", """{"name":"a b"}""", "Add a person to eve under a name no account can have")]
    public void AnAskIsSaidInEvesOwnWords(string action, string input, string says)
        => Assert.Equal(says, maas.Data.OwnerPress.Says(action, Body(input)));

    // A Hearth that is not calling in cannot answer, so the asker is told at once, asking and leaving nothing.
    [Theory]
    [InlineData(null, "never called in", "no call yet, as before its service is installed")]
    [InlineData("2026-12-23T17:50:00.0000000+00:00", "stopped calling in", "a last call ten minutes old")]
    public async Task AHearthNotCallingInIsNotWaitedFor(string? lastCalled, string reason, string equivalenceClass)
    {
        var store = new HeldHearthWork();
        store.Records.Clear();
        if (lastCalled is not null)
            store.Records[maas.Data.HearthWork.LastCalledRecord] = lastCalled;
        var now = new DateTimeOffset(2026, 12, 23, 18, 0, 0, TimeSpan.Zero);
        var hearth = new maas.Data.HearthWork(store, () => now, (wait, token) => throw new InvalidOperationException("waited"));

        var answer = await hearth.GetStatusAsync(new System.Text.Json.Nodes.JsonObject(), CancellationToken.None);

        Assert.True(answer!["reason"]!.GetValue<string>().Contains(reason, StringComparison.Ordinal), equivalenceClass);
        Assert.Equal(lastCalled, answer["lastCalledAt"]?.GetValue<string>());
        Assert.Empty(store.Requests);
    }

    // Hearth calls every five seconds, and a write each time would be seventeen thousand a day, so its last call is kept once a minute.
    [Fact]
    public async Task HearthsLastCallIsKeptOnceAMinute()
    {
        var store = new HeldHearthWork();
        var now = new DateTimeOffset(2026, 12, 23, 18, 0, 0, TimeSpan.Zero);
        var hearth = new maas.Data.HearthWork(store, () => now, (wait, token) => Task.CompletedTask);

        for (int call = 0; call < 24; call++, now += TimeSpan.FromSeconds(5))
            await hearth.TakeAsync(await SignedAsync(hearth), CancellationToken.None);

        // The third is the number eve made for the two minutes.
        Assert.Equal(3, store.RecordsWritten);
        Assert.Equal("2026-12-23T18:01:30.0000000+00:00", store.Records[maas.Data.HearthWork.LastCalledRecord]);
    }

    // A status asked is taken by Hearth, answered, and the answer reaches the asker once, with the request gone: the whole round trip eve makes.
    [Fact]
    public async Task AStatusAskedOfHearthComesBackWithItsAnswer()
    {
        var store = new HeldHearthWork();
        var now = new DateTimeOffset(2026, 12, 23, 18, 0, 0, TimeSpan.Zero);
        store.Clock = () => now;
        maas.Data.HearthWork? hearth = null;
        hearth = new maas.Data.HearthWork(store, () => now, async (wait, token) =>
        {
            // Hearth's service, calling in while the asker waits.
            now += wait;
            var taken = await hearth!.TakeAsync(await SignedAsync(hearth), token);
            if (taken?["work"]?["id"]?.GetValue<string>() is { } id)
                await hearth.CompleteAsync(await SignedAsync(hearth, new System.Text.Json.Nodes.JsonObject { ["id"] = id, ["answer"] = new System.Text.Json.Nodes.JsonObject { ["device"] = "test-device" } }), token);
        });

        var answer = await hearth.GetStatusAsync(new System.Text.Json.Nodes.JsonObject(), CancellationToken.None);

        Assert.True(answer!["answered"]!.GetValue<bool>());
        Assert.Equal("test-device", answer["answer"]!["device"]!.GetValue<string>());
        Assert.Empty(store.Requests);
        Assert.Empty(store.Answers);
    }

    // Hearth silent for the whole wait: the asker is told plainly, and the request goes with the wait, so Hearth is never handed one nobody waits for.
    [Fact]
    public async Task AStatusHearthNeverAnswersSaysSoAndLeavesNothingBehind()
    {
        var store = new HeldHearthWork();
        var now = new DateTimeOffset(2026, 12, 23, 18, 0, 0, TimeSpan.Zero);
        var hearth = new maas.Data.HearthWork(store, () => now, (wait, token) => { now += wait; return Task.CompletedTask; });

        var answer = await hearth.GetStatusAsync(new System.Text.Json.Nodes.JsonObject(), CancellationToken.None);

        Assert.False(answer!["answered"]!.GetValue<bool>());
        Assert.Contains("did not answer in 30 seconds", answer["reason"]!.GetValue<string>());
        Assert.Empty(store.Requests);
    }

    // Hearth's folders in a folder of the test's own, asked as eve asks it: through the tool, Hearth's service and back, with what Logs was told.
    private sealed class MemoryFolders : IDisposable
    {
        public readonly string Folder = Path.Combine(Path.GetTempPath(), "eve-memory-" + Guid.NewGuid().ToString("N"));
        public readonly List<string> Logged = [];
        // Every answer as the store held it.
        public readonly List<string> Crossed = [];
        public string Parts => Path.Combine(Folder, "install", "parts");
        public string Root => Path.Combine(Folder, "Hearth");
        public KeepMemoryFiles Files { get; }
        private readonly maas.Data.HearthWork _hearth;
        private DateTimeOffset _now = new(2026, 12, 23, 18, 0, 0, TimeSpan.Zero);

        public MemoryFolders()
        {
            var store = new HeldHearthWork { Clock = () => _now };
            store.Answered = id => Crossed.Add(store.Answers[id]);
            var photos = new ShowPhotos(Root, (file, across, _) => new StreamReader(file).ReadToEnd() == "torn" ? throw new ArgumentException("torn") : new(System.Text.Encoding.UTF8.GetBytes($"drawn at {across}"), ""));
            var files = Files = new KeepMemoryFiles(Root, Parts, () => _now);
            maas.Data.HearthWork? hearth = null;
            hearth = _hearth = new maas.Data.HearthWork(store, () => _now, async (wait, token) =>
            {
                _now += wait;
                store.Records[maas.Data.HearthWork.LastCalledRecord] = _now.ToString("O");
                if ((await hearth!.TakeAsync(await SignedAsync(hearth), token))?["work"] is not System.Text.Json.Nodes.JsonObject work)
                    return;
                var answer = await TakeHearthWork.AnswerAsync(work, _ => Task.FromResult(new System.Text.Json.Nodes.JsonObject()), token, null, files, new RunHearthJob(Root, (log, count) => [new() { ["source"] = $"{log} {count}" }]), photos);
                await hearth.CompleteAsync(await SignedAsync(hearth, new System.Text.Json.Nodes.JsonObject { ["id"] = work["id"]!.GetValue<string>(), ["answer"] = answer }), token);
            }, Logged.Add);
        }

        public async Task<System.Text.Json.Nodes.JsonObject> AskAsync(string tool, string body)
        {
            var asked = Body(body);
            var said = tool switch
            {
                "list" => await _hearth.ListMemoryFilesAsync(asked, CancellationToken.None),
                "job" => await _hearth.RunJobAsync(asked, CancellationToken.None),
                "read" => await _hearth.ReadMemoryFileAsync(asked, CancellationToken.None),
                "photos" => await _hearth.ListPhotosAsync(asked, CancellationToken.None),
                "photo" => await _hearth.GetPhotoAsync(asked, CancellationToken.None),
                _ => await _hearth.WriteMemoryFileAsync(asked, CancellationToken.None),
            };
            return (System.Text.Json.Nodes.JsonObject)said!["answer"]!;
        }

        public Task<System.Text.Json.Nodes.JsonObject> WriteAsync(string text, string whole, int part = 1, int parts = 1, string replaces = "")
            => AskAsync("write", new System.Text.Json.Nodes.JsonObject { ["name"] = "pets.md", ["text"] = text, ["part"] = part, ["parts"] = parts, ["sha256"] = Sha(whole), ["replaces"] = replaces }.ToJsonString());

        public static string Sha(string text) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

        // A path beneath Hearth's Eve folder, its steps parted by a slash.
        public string At(string path) => Path.Combine([Root, "Eve", .. path.Split('/')]);

        public void Put(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(At(path))!);
            File.WriteAllText(At(path), text);
        }

        // Every file under Hearth's folder with its words, so two moments can be told apart.
        public string[] Held() => Directory.GetFiles(Root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .Select(path => $"{Path.GetRelativePath(Root, path).Replace('\\', '/')}: {File.ReadAllText(path)}").ToArray();

        public void Dispose() { if (Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true); }
    }

    // A memory file goes to Hearth in parts and is there only once whole; the version before it is kept and can still be read, and Logs is told the file and
    // never a word of it.
    [Fact]
    public async Task AMemoryFileIsKeptWholeWithTheVersionBeforeIt()
    {
        using var hearth = new MemoryFolders();
        const string first = "a lamp named Amber\r\n", second = "a lamp named Blue \u00e9 \ud83d\udc3e\n";

        Assert.False((await hearth.WriteAsync(first[7..], first, part: 2, parts: 2))["saved"]!.GetValue<bool>());
        Assert.Empty((await hearth.AskAsync("list", "{}"))["files"]!.AsArray());
        Assert.True((await hearth.WriteAsync(first[..7], first, part: 1, parts: 2))["saved"]!.GetValue<bool>());
        Assert.Equal(first, (await hearth.AskAsync("read", """{"name":"pets.md"}"""))["text"]!.GetValue<string>());

        Assert.True((await hearth.WriteAsync(second, second, replaces: MemoryFolders.Sha(first)))["saved"]!.GetValue<bool>());
        var held = Assert.Single((await hearth.AskAsync("list", "{}"))["files"]!.AsArray())!;
        Assert.Equal(MemoryFolders.Sha(second), held["sha256"]!.GetValue<string>());
        string before = Assert.Single(held["earlierVersions"]!.AsArray())!.GetValue<string>();
        Assert.Equal(first, (await hearth.AskAsync("read", $$"""{"name":"pets.md","version":"{{before}}"}"""))["text"]!.GetValue<string>());
        Assert.Equal(second, (await hearth.AskAsync("read", """{"name":"pets.md"}"""))["text"]!.GetValue<string>());

        Assert.NotEmpty(hearth.Logged);
        Assert.DoesNotContain(hearth.Logged, line => line.Contains("lamp", StringComparison.Ordinal));
    }

    // What would lose words is refused and leaves the file as it stood: parts that are not the file named, and a change made to an older copy than Hearth's.
    [Fact]
    public async Task AWriteThatWouldLoseWordsChangesNothing()
    {
        using var hearth = new MemoryFolders();
        await hearth.WriteAsync("one", "one");

        foreach (var (text, whole, replaces, says) in new[] { ("two", "other", MemoryFolders.Sha("one"), "nothing was saved"), ("two", "two", "", "is not the file you read"), ("two", "two", MemoryFolders.Sha("zero"), "is not the file you read") })
            Assert.Contains(says, (await hearth.WriteAsync(text, whole, replaces: replaces))["failed"]!.GetValue<string>(), StringComparison.Ordinal);

        Assert.Equal("one", (await hearth.AskAsync("read", """{"name":"pets.md"}"""))["text"]!.GetValue<string>());
        Assert.Contains("holds no", (await hearth.AskAsync("read", """{"name":"people.md"}"""))["failed"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    // The name is all an asker says of where a file goes, so nothing in it can lead out of its folder or to a device of Windows'.
    [Theory]
    [InlineData("pets.md", true, "a memory file")]
    [InlineData("family-tree.md", true, "one of two words")]
    [InlineData("../pets.md", false, "a folder above")]
    [InlineData("eve\\pets.md", false, "a folder beneath")]
    [InlineData("c:pets.md", false, "a drive")]
    [InlineData("pets.md:hidden", false, "a stream beside the file")]
    [InlineData("pets.md\n", false, "a line end after it")]
    [InlineData("con.md", false, "a device")]
    [InlineData("Pets.md", false, "a capital, the same file to Windows under another name")]
    [InlineData("pets.txt", false, "another kind of file")]
    [InlineData(".md", false, "no name")]
    public void AMemoryFileHasAPlainName(string name, bool expected, string equivalenceClass)
        => Assert.True(expected == maas.Data.MemoryFileRules.IsName(name), equivalenceClass);

    // A file is cut for travel between characters and never inside one, or its parts would not make it again.
    [Fact]
    public void AFileInPartsIsTheFile()
    {
        const string text = "ab\ud83d\udc3ecd";
        var parts = maas.Data.MemoryFileRules.Split(text, 3);

        Assert.Equal(["ab", "\ud83d\udc3ec", "d"], parts);
    }

    // A folder says what is in it only while each name goes to one place.
    [Theory]
    [InlineData("people.md", "Memory", "one of the memory files")]
    [InlineData("book-words.md", "Book", "a name of the book's")]
    [InlineData("handoff.md", "Notes", "any other name")]
    [InlineData("bookmarks.md", "Notes", "book without its hyphen")]
    public void ANameHasOneFolder(string name, string folder, string equivalenceClass)
        => Assert.True(folder == KeepMemoryFiles.FolderOf(name), equivalenceClass);

    // Hearth's is the copy that counts, so moving its folders must keep every file and version, and change nothing the second time.
    [Fact]
    public async Task TheOldLayoutIsArrangedOnceWithNothingLost()
    {
        using var hearth = new MemoryFolders();
        hearth.Put("Memory/people.md", "mine");
        hearth.Put("Memory/book-words.md", "words");
        hearth.Put("Memory/handoff.md", "notes");
        hearth.Put("Memory/made-up-try.md", "not the trial's words");
        hearth.Put("Memory/versions/handoff.md/earlier.md", "notes before");
        hearth.Put("Memory/parts/pets.md/abc/1", "half");
        hearth.Put("Memory/About This Shelf.txt", "label");
        Directory.CreateDirectory(Path.Combine(hearth.Root, "Code"));
        File.WriteAllText(Path.Combine(hearth.Root, "Code", "About This Shelf.txt"), "label");

        Assert.Null(hearth.Files.Arrange());
        string[] arranged = hearth.Held();
        Assert.Null(hearth.Files.Arrange());

        Assert.Equal(arranged, hearth.Held());
        Assert.Equal(["Code/README.md", "Eve/Book/book-words.md", "Eve/Earlier Versions/handoff.md/earlier.md", "Eve/Memory/README.md", "Eve/Memory/people.md", "Eve/Notes/handoff.md", "Eve/Notes/made-up-try.md"],
            arranged.Select(line => line[..line.IndexOf(':')]));
        Assert.False(Directory.Exists(hearth.At("Memory/versions")) || Directory.Exists(hearth.At("Memory/parts")));
        Assert.True(File.ReadAllLines(hearth.At("Memory/README.md")).Count(line => line.Length > 0) <= 5);
        var listed = (await hearth.AskAsync("list", "{}"))["files"]!.AsArray();
        Assert.Equal(["book-words.md in Book", "handoff.md in Notes", "made-up-try.md in Notes", "people.md in Memory"],
            listed.Select(file => $"{file!["name"]!.GetValue<string>()} in {file["folder"]!.GetValue<string>()}"));
        Assert.Equal("notes before", (await hearth.AskAsync("read", """{"name":"handoff.md","version":"earlier"}"""))["text"]!.GetValue<string>());
    }

    // Two files of one name are both somebody's words, so the move stops and says so.
    [Fact]
    public void WhatAlreadyStandsWhereAFileGoesIsNotWrittenOver()
    {
        using var hearth = new MemoryFolders();
        hearth.Put("Memory/handoff.md", "old");
        hearth.Put("Notes/handoff.md", "new");
        hearth.Put("Memory/versions/handoff.md/a.md", "a");
        hearth.Put("Earlier Versions/handoff.md/b.md", "b");

        string? why = hearth.Files.Arrange();

        Assert.Contains("handoff.md is still in Memory", why, StringComparison.Ordinal);
        Assert.Contains("earlier versions of handoff.md", why, StringComparison.Ordinal);
        Assert.Equal(("old", "new", "a", "b"), (File.ReadAllText(hearth.At("Memory/handoff.md")), File.ReadAllText(hearth.At("Notes/handoff.md")),
            File.ReadAllText(hearth.At("Memory/versions/handoff.md/a.md")), File.ReadAllText(hearth.At("Earlier Versions/handoff.md/b.md"))));
    }

    // A link among the versions would hand out a file from outside Hearth's folder as an earlier version of a memory file.
    [Theory]
    [InlineData("Memory/versions/people.md", true, "in the old layout, never moved")]
    [InlineData("Earlier Versions/people.md", true, "a whole folder where versions are kept")]
    [InlineData("Earlier Versions/people.md/a.md", false, "one version")]
    public void ALinkAmongTheVersionsIsNeverRead(string at, bool folder, string equivalenceClass)
    {
        using var hearth = new MemoryFolders();
        hearth.Put("Memory/people.md", "mine");
        string outside = Directory.CreateTempSubdirectory("outside").FullName, file = Path.Combine(outside, "a.md"), link = hearth.At(at);
        try
        {
            File.WriteAllText(file, "not Hearth's");
            Directory.CreateDirectory(Path.GetDirectoryName(link)!);
            if (folder)
                Directory.CreateSymbolicLink(link, outside);
            else
                File.CreateSymbolicLink(link, file);
            hearth.Files.Arrange();

            var listed = hearth.Files.Answer(maas.Data.HearthWork.ListMemoryFilesJob, new System.Text.Json.Nodes.JsonObject())["files"]![0]!;

            Assert.True((int)listed["earlierVersionsInAll"]! == 0 && File.Exists(file), equivalenceClass);
        }
        finally
        {
            if (folder) Directory.Delete(link); else File.Delete(link);
            Directory.Delete(outside, recursive: true);
        }
    }

    // A link where the old layout kept its versions or parts must not let the move take, or the removal reach, what stands outside Hearth's folder.
    [Theory]
    [InlineData("versions", "moved from")]
    [InlineData("parts", "removed with all in it")]
    public void AnOldFolderThatLeadsAwayIsLeftAlone(string folder, string equivalenceClass)
    {
        using var hearth = new MemoryFolders();
        hearth.Put("Memory/people.md", "mine");
        string outside = Directory.CreateTempSubdirectory("outside").FullName;
        try
        {
            File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(outside, "kept")).FullName, "a.txt"), "not Hearth's");
            Directory.CreateSymbolicLink(hearth.At($"Memory/{folder}"), outside);

            Assert.Contains($"{folder} in Memory leads to another place", hearth.Files.Arrange(), StringComparison.Ordinal);

            Assert.True(File.Exists(Path.Combine(outside, "kept", "a.txt")), equivalenceClass);
        }
        finally
        {
            Directory.Delete(hearth.At($"Memory/{folder}"));
            Directory.Delete(outside, recursive: true);
        }
    }

    // Only whole files stand under Hearth's folder: parts wait beside the install, and the version before goes to Earlier Versions.
    [Fact]
    public async Task APartWaitsOutsideHearthsFolderAndAWriteKeepsTheVersionBefore()
    {
        using var hearth = new MemoryFolders();

        await hearth.WriteAsync("one", "onetwo", part: 1, parts: 2);
        Assert.DoesNotContain(hearth.Held(), line => line.Contains("one", StringComparison.Ordinal));
        Assert.NotEmpty(Directory.GetFiles(hearth.Parts, "1", SearchOption.AllDirectories));

        await hearth.WriteAsync("two", "onetwo", part: 2, parts: 2);
        await hearth.WriteAsync("three", "three", replaces: MemoryFolders.Sha("onetwo"));

        Assert.Equal("three", File.ReadAllText(hearth.At("Memory/pets.md")));
        Assert.Equal("onetwo", File.ReadAllText(Assert.Single(Directory.GetFiles(hearth.At("Earlier Versions/pets.md")))));
        Assert.Equal(["Eve/Earlier Versions/pets.md", "Eve/Memory/README.md", "Eve/Memory/pets.md"],
            hearth.Held().Select(line => line[..line.IndexOf(':')]).Select(path => path.Contains("Earlier", StringComparison.Ordinal) ? path[..path.LastIndexOf('/')] : path));
        Assert.Empty(Directory.GetFiles(hearth.Parts, "*", SearchOption.AllDirectories));
    }

    // Hearth trusts no request, so it turns away a part the function app should never have sent: too long, empty, or beyond the parts the file is in.
    [Theory]
    [InlineData(maas.Data.MemoryFileRules.MostCharactersWritten + 1, 1, "at most", "longer than a part may be")]
    [InlineData(0, 1, "never emptied", "no words")]
    [InlineData(1, 3, "3 of 2", "a part past the last")]
    public void HearthChecksAPartAgain(int length, int part, string says, string equivalenceClass)
    {
        using var hearth = new MemoryFolders();
        var files = hearth.Files;
        string text = new('a', length);

        var refused = Assert.Throws<ArgumentException>(() => files.Answer("write_memory_file", new System.Text.Json.Nodes.JsonObject { ["name"] = "pets.md", ["text"] = text, ["part"] = part, ["parts"] = 2, ["sha256"] = MemoryFolders.Sha(text), ["replaces"] = "" }));

        Assert.True(refused.Message.Contains(says, StringComparison.Ordinal), equivalenceClass);
        Assert.False(Directory.Exists(hearth.Folder), equivalenceClass);
    }

    // Everything kept on Hearth is closed to her other accounts from its first folder down, and one that already stands open, or leads elsewhere, is refused
    // by both jobs rather than filled.
    [SkippableFact]
    public async Task HearthsFoldersAreClosedToOtherAccounts()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows' own rights are what is read");
        if (!OperatingSystem.IsWindows())
            return;
        string top = Path.Combine(Path.GetTempPath(), "eve-closed-" + Guid.NewGuid().ToString("N")), root = Path.Combine(top, "Hearth"), memory = Path.Combine(root, "Eve", "Memory");
        var everyone = new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.WorldSid, null);
        void Open(string folder)
        {
            var info = new DirectoryInfo(folder);
            var rights = info.GetAccessControl();
            rights.AddAccessRule(new(everyone, System.Security.AccessControl.FileSystemRights.Read, System.Security.AccessControl.InheritanceFlags.ContainerInherit, System.Security.AccessControl.PropagationFlags.None, System.Security.AccessControl.AccessControlType.Allow));
            info.SetAccessControl(rights);
        }
        try
        {
            // What the drive's root gives every account must not reach what is made beneath it.
            Directory.CreateDirectory(top);
            Open(top);
            ClosedFolder.Make(root, memory);
            Assert.Null(ClosedFolder.WhyOpen(root, memory));
            Assert.True(new DirectoryInfo(root).GetAccessControl().AreAccessRulesProtected);

            Open(memory);
            var files = new KeepMemoryFiles(root, Path.Combine(top, "parts"), () => DateTimeOffset.UnixEpoch);
            Assert.Contains("Memory", files.Arrange(), StringComparison.Ordinal);
            var answer = await TakeHearthWork.AnswerAsync(new System.Text.Json.Nodes.JsonObject { ["job"] = "list_memory_files" }, _ => Task.FromResult(new System.Text.Json.Nodes.JsonObject()), CancellationToken.None, null, files);
            Assert.Contains("is open to", answer["failed"]!.GetValue<string>(), StringComparison.Ordinal);
            Assert.DoesNotContain(top, answer["failed"]!.GetValue<string>(), StringComparison.Ordinal);

            // The owner's own group is let in, and a machine without that group lets nobody else in for it.
            Assert.Null(ClosedFolder.WhyOpen(root, memory, "Everyone"));
            Assert.NotNull(ClosedFolder.WhyOpen(root, memory, "No Such Group"));

            string stood = Path.Combine(top, "Stood");
            Directory.CreateDirectory(stood);
            var job = new KeepCode(stood, Path.Combine(stood, "Code"), "eve", top, () => DateTimeOffset.UnixEpoch);
            await Assert.ThrowsAsync<FolderIsOpenException>(() => job.RunAsync(CancellationToken.None));
            Assert.Empty(Directory.GetFileSystemEntries(stood));
        }
        finally { Directory.Delete(top, recursive: true); }
    }

    // The owner opens and makes folders on Hearth's own screen, and File Explorer writes his account on them: as a member of his group he never shuts eve out
    // of her files. An account outside the group does, and so does he once he is taken out of it.
    [SkippableFact]
    public void AMemberOfTheOwnersGroupNeverClosesHearth()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows' own accounts are what is read");
        if (!OperatingSystem.IsWindows())
            return;
        static bool Net(params string[] arguments)
        {
            using var net = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("net", arguments) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false })!;
            net.WaitForExit();
            return net.ExitCode == 0;
        }
        string tail = Guid.NewGuid().ToString("N")[..8], owner = "evetry" + tail, stranger = "evenot" + tail, group = "Eve Try " + tail, administrators = $"{Environment.MachineName}\\{group}";
        string root = Path.Combine(Path.GetTempPath(), "eve-owner-" + tail, "Hearth"), memory = Path.Combine(root, "Eve", "Memory"), photos = Path.Combine(root, "Photos");
        try
        {
            Skip.IfNot(Net("localgroup", group, "/add"), "only an administrator makes an account to try this with");
            Assert.True(Net("user", owner, "Aa1!" + Guid.NewGuid().ToString("N")[..9], "/add"));
            Assert.True(Net("user", stranger, "Aa1!" + Guid.NewGuid().ToString("N")[..9], "/add"));
            Assert.True(Net("localgroup", group, owner, "/add"));
            void Give(string folder, string account, bool own)
            {
                var info = new DirectoryInfo(folder);
                var rights = info.GetAccessControl();
                var who = new System.Security.Principal.NTAccount(Environment.MachineName, account);
                rights.AddAccessRule(new(who, System.Security.AccessControl.FileSystemRights.FullControl, System.Security.AccessControl.InheritanceFlags.ContainerInherit | System.Security.AccessControl.InheritanceFlags.ObjectInherit, System.Security.AccessControl.PropagationFlags.None, System.Security.AccessControl.AccessControlType.Allow));
                info.SetAccessControl(rights);
                if (own)
                    Assert.Equal(0, RunIcacls(folder, account));
            }
            static int RunIcacls(string folder, string account)
            {
                using var icacls = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("icacls", [folder, "/setowner", account]) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false })!;
                icacls.WaitForExit();
                return icacls.ExitCode;
            }

            ClosedFolder.Make(root, memory);
            ClosedFolder.Make(root, photos);
            Give(root, owner, own: false);
            Give(photos, owner, own: true);
            Assert.Null(ClosedFolder.WhyOpen(root, memory, administrators));
            Assert.Null(ClosedFolder.WhyOpen(root, photos, administrators));

            Give(memory, stranger, own: false);
            Assert.Contains(stranger, ClosedFolder.WhyOpen(root, memory, administrators), StringComparison.OrdinalIgnoreCase);

            Assert.True(Net("localgroup", group, owner, "/delete"));
            Assert.Contains(owner, ClosedFolder.WhyOpen(root, photos, administrators), StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Net("user", owner, "/delete");
            Net("user", stranger, "/delete");
            Net("localgroup", group, "/delete");
            if (Directory.Exists(Path.GetDirectoryName(root)!))
                Directory.Delete(Path.GetDirectoryName(root)!, recursive: true);
        }
    }

    // eve's repository on Hearth outlives GitHub's: a branch deleted there stays, and where one was rewritten, a tag was moved, or a new name needs the
    // place of an old one, the old end is still held under a name.
    [Fact]
    public async Task TheCodeOnHearthKeepsWhatGitHubDrops()
    {
        string folder = Path.Combine(Path.GetTempPath(), "eve-code-" + Guid.NewGuid().ToString("N")), source = Path.Combine(folder, "source"), codeFolder = Path.Combine(folder, "code");
        Directory.CreateDirectory(source);
        string Git(string where, params string[] arguments)
        {
            var start = new System.Diagnostics.ProcessStartInfo("git", ["-c", "user.name=t", "-c", "user.email=t@example.com", "-c", "commit.gpgsign=false", .. arguments]) { WorkingDirectory = where, RedirectStandardOutput = true, UseShellExecute = false };
            using var git = System.Diagnostics.Process.Start(start)!;
            string said = git.StandardOutput.ReadToEnd();
            git.WaitForExit();
            Assert.Equal(0, git.ExitCode);
            return said.Trim();
        }
        try
        {
            var now = new DateTimeOffset(2026, 12, 25, 9, 0, 0, TimeSpan.Zero);
            string? stopped = "stopped";
            var job = new KeepCode(codeFolder, codeFolder, "eve", source, () => now, () => stopped);
            Git(source, "init", "-q", "--initial-branch=main");
            Git(source, "commit", "-q", "--allow-empty", "-m", "one");
            Git(source, "branch", "old");
            Git(source, "tag", "kept");
            string first = Git(source, "rev-parse", "HEAD");

            await job.RunAsync(CancellationToken.None);
            Assert.False(Directory.Exists(codeFolder), "a stopped Hearth fetches nothing");
            stopped = null;
            await job.RunAsync(CancellationToken.None);
            Git(source, "branch", "-D", "old");
            Git(source, "commit", "-q", "--amend", "--allow-empty", "-m", "rewritten");
            now += KeepCode.Every;
            await job.RunAsync(CancellationToken.None);

            string kept = Path.Combine(codeFolder, "eve");
            Assert.Equal(first, Git(kept, "rev-parse", "refs/heads/old"));
            Assert.Equal(Git(source, "rev-parse", "HEAD"), Git(kept, "rev-parse", "refs/heads/main"));
            Assert.Equal(first, Git(kept, "for-each-ref", "--format=%(objectname)", KeepCode.Replaced));

            string second = Git(source, "rev-parse", "HEAD");
            Git(source, "tag", "-f", "kept");
            Git(source, "branch", "old/next");
            now += KeepCode.Every;
            await job.RunAsync(CancellationToken.None);
            Assert.Equal(second, Git(kept, "rev-parse", "refs/tags/kept"));
            Assert.Equal(second, Git(kept, "rev-parse", "refs/heads/old/next"));
            foreach (string aside in new[] { "tags/kept/", "heads/old/" })
                Assert.Equal(first, Git(kept, "for-each-ref", "--format=%(objectname)", KeepCode.Replaced + aside));
            Assert.Empty(Git(kept, "for-each-ref", "refs/arriving/"));
            Assert.Contains("GitHub", File.ReadAllText(Path.Combine(codeFolder, WriteReadme.FileName)), StringComparison.Ordinal);
        }
        finally
        {
            // git marks its objects read only, and Windows will not delete such a file.
            foreach (string file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(folder, recursive: true);
        }
    }

    // An answer can hold a memory file's words, so one that crosses with the asker giving up is heard or removed, whichever of the two moved last.
    [Fact]
    public async Task AnAnswerThatCrossesWithTheAskerLeavingIsNeverLeftBehind()
    {
        var store = new HeldHearthWork();
        var now = new DateTimeOffset(2026, 12, 23, 18, 0, 0, TimeSpan.Zero);
        store.Clock = () => now;
        var hearth = new maas.Data.HearthWork(store, () => now, (wait, _) => { now += wait; return Task.CompletedTask; });

        store.Deleted = id => store.Answers[id] = "\"just in time\"";
        var heard = await hearth.GetStatusAsync(new System.Text.Json.Nodes.JsonObject(), CancellationToken.None);
        Assert.Equal("just in time", heard!["answer"]!.GetValue<string>());
        Assert.Empty(store.Answers);

        store.Deleted = null;
        store.Answered = id => store.Requests.Remove(id);
        string late = Guid.NewGuid().ToString("N");
        store.Requests[late] = ("{}", now);
        var kept = await hearth.CompleteAsync(await SignedAsync(hearth, new System.Text.Json.Nodes.JsonObject { ["id"] = late, ["answer"] = "private" }), CancellationToken.None);
        Assert.Null(kept!["kept"]);
        Assert.Empty(store.Answers);
    }

    // eve's own folders are listed with what they hold, the owner's are named and never looked in, and a link is neither followed nor told of.
    [Fact]
    public async Task HearthListsEvesFoldersAndOnlyNamesTheOwners()
    {
        using var hearth = new MemoryFolders();
        hearth.Put("Memory/pets.md", "a lamp");
        hearth.Put("Memory/music.md", "lamp");
        Directory.CreateDirectory(Path.Combine(hearth.Root, "Photos"));
        File.WriteAllText(Path.Combine(hearth.Root, "Photos", "beach.jpg"), "a beach");

        var top = await hearth.AskAsync("job", """{"job":"list_folder"}""");
        var memory = await hearth.AskAsync("job", """{"job":"list_folder","folder":"Eve/Memory"}""");

        var eve = top["entries"]!.AsArray().Single(entry => entry!["name"]!.GetValue<string>() == "Eve")!;
        Assert.Equal((2, 10L), (eve["files"]!.GetValue<int>(), eve["bytes"]!.GetValue<long>()));
        Assert.Equal("""{"name":"Photos","kind":"folder"}""", top["entries"]!.AsArray().Single(entry => entry!["name"]!.GetValue<string>() == "Photos")!.ToJsonString());
        Assert.DoesNotContain("beach", top.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(["music.md 4", "pets.md 6"], memory["entries"]!.AsArray().Select(entry => $"{entry!["name"]} {entry["bytes"]}"));
        Assert.Contains(hearth.Logged, line => line.StartsWith("run_hearth_job list_folder: Eve/Memory, asked by", StringComparison.Ordinal) && line.EndsWith("done", StringComparison.Ordinal));

        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(hearth.At("Away"), Path.Combine(hearth.Root, "Photos"));
            Assert.DoesNotContain("Away", (await hearth.AskAsync("job", """{"job":"list_folder","folder":"Eve"}""")).ToJsonString(), StringComparison.Ordinal);
            Assert.Contains("leads to another place", (await hearth.AskAsync("job", """{"job":"list_folder","folder":"Eve/Away"}"""))["failed"]!.GetValue<string>(), StringComparison.Ordinal);
        }
    }

    // Refused by eve before Hearth is asked, and by Hearth itself when it is handed the same.
    [Theory]
    [InlineData("""{"job":"restart_service"}""", "a job not on the list")]
    [InlineData("""{}""", "no job")]
    [InlineData("""{"job":"read_disk_room","folder":"Eve"}""", "an input the job does not take")]
    [InlineData("""{"job":"list_folder","folder":"Photos"}""", "a folder of the owner's")]
    [InlineData("""{"job":"list_folder","folder":"Eve/../Photos"}""", "a step that climbs")]
    [InlineData("""{"job":"list_folder","folder":"Eve\\..\\Photos"}""", "a step that climbs, parted as Windows does")]
    [InlineData("""{"job":"list_folder","folder":"C:\\Users"}""", "a drive")]
    [InlineData("""{"job":"list_folder","folder":"/Eve"}""", "a path from the root")]
    [InlineData("""{"job":"list_folder","folder":"Eve/PHOTOS~1"}""", "Windows' short name for another")]
    [InlineData("""{"job":"read_event_errors","log":"Security"}""", "the log of who signed in")]
    [InlineData("""{"job":"read_event_errors","count":51}""", "more than may be asked for")]
    public async Task AJobHearthDoesNotDoIsRefusedOnBothSides(string body, string equivalenceClass)
    {
        using var hearth = new MemoryFolders();
        Directory.CreateDirectory(hearth.At("Memory"));
        await Assert.ThrowsAsync<maas.Data.RefusedInputException>(() => hearth.AskAsync("job", body));

        var work = (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(body)!;
        var answer = await TakeHearthWork.AnswerAsync(work, _ => Task.FromResult(new System.Text.Json.Nodes.JsonObject()), CancellationToken.None, null, null, new RunHearthJob(hearth.Root));
        Assert.True((answer["failed"] ?? answer["refused"]) is not null, equivalenceClass);
        Assert.Empty(hearth.Logged);
    }

    // What a caller sent wrongly is told to it in plain words and carries no fault, so it is never put on the queue as an error; the same kind of
    // exception from inside the work still is.
    [Theory]
    [InlineData("run_hearth_job", """{"job":"list_folder","folder":"Eve/../Photos"}""", "folder is plain folder names parted by a slash, such as Eve/Memory.")]
    [InlineData("read_memory_file", """{"name":"Pets"}""", "name is a memory file's plain name, lowercase letters and hyphens and .md, such as pets.md.")]
    [InlineData("write_memory_file", """{"name":"pets.md","text":"a","sha256":"short"}""", "sha256 is the whole file's SHA-256 over its UTF-8 bytes, 64 lowercase hexadecimal digits.")]
    [InlineData("a fault inside", "{}", null)]
    public async Task ARefusedInputIsNotAFailure(string function, string body, string? says)
    {
        var hearth = new maas.Data.HearthWork(new HeldHearthWork(), () => DateTimeOffset.UnixEpoch, (_, _) => Task.CompletedTask);
        var answer = await maas.Functions.AnswerInvoke.RunNodeAsync(GenerateFunctionTests.Principal(("roles", "Functions.Invoke")), "Functions.Invoke", null, null, body, (sent, token) => function switch
        {
            "run_hearth_job" => hearth.RunJobAsync(sent, token),
            "read_memory_file" => hearth.ReadMemoryFileAsync(sent, token),
            "write_memory_file" => hearth.WriteMemoryFileAsync(sent, token),
            _ => throw new ArgumentException("a key added twice"),
        }, CancellationToken.None);

        Assert.Equal(says is null ? 500 : maas.Functions.InvokeAnswer.InputRefused, answer.StatusCode);
        Assert.Equal(says is null, answer.Fault is not null);
        if (says is not null)
            Assert.Equal(says, answer.Envelope["errors"]![0]!["message"]!.GetValue<string>());
    }

    // The jobs that read the machine, each answered with what it was asked for and nothing it cannot know.
    [Fact]
    public async Task HearthReadsItsDisksItsAppsAndItsErrors()
    {
        using var hearth = new MemoryFolders();
        Assert.All((await hearth.AskAsync("job", """{"job":"read_disk_room"}"""))["disks"]!.AsArray(), disk => Assert.True(disk!["bytes"]!.GetValue<long>() >= disk["freeBytes"]!.GetValue<long>()));
        Assert.Equal("System 10", (await hearth.AskAsync("job", """{"job":"read_event_errors"}"""))["errors"]![0]!["source"]!.GetValue<string>());
        Assert.Equal("Application 3", (await hearth.AskAsync("job", """{"job":"read_event_errors","log":"Application","count":3}"""))["errors"]![0]!["source"]!.GetValue<string>());
        Assert.StartsWith("not known", (await hearth.AskAsync("job", """{"job":"read_sync_apps"}"""))["finished"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal("""[{"app":"iCloud","running":true},{"app":"OneDrive","running":false}]""", RunHearthJob.ReadSyncApps(["explorer", "iCloudPhotos", "iCloudDrive"])["apps"]!.ToJsonString());
    }

    // The pictures standing in Photos are shown newest first, eight at a time; what is set aside in a folder, hidden by a link or no picture is not, one that can't
    // be drawn says why, and what crosses the store can't be read there nor its names in Logs.
    [Fact]
    public async Task HearthShowsThePicturesInPhotosAndLeavesNoneInTheStore()
    {
        using var hearth = new MemoryFolders();
        string photos = Path.Combine(hearth.Root, "Photos"), aside = Path.Combine(photos, "Set Aside");
        Directory.CreateDirectory(aside);
        void Put(string folder, string name, int day, string text = "drawn") { File.WriteAllText(Path.Combine(folder, name), text); File.SetLastWriteTimeUtc(Path.Combine(folder, name), new DateTime(2026, 11, day, 0, 0, 0, DateTimeKind.Utc)); }
        for (int day = 1; day <= 9; day++)
            Put(photos, $"beach-{day}.JPG", day);
        Put(photos, "lake.heic", 20);
        Put(photos, "torn.png", 19, "torn");
        Put(photos, "notes.txt", 21);
        Put(aside, "hidden.jpg", 22);
        if (!OperatingSystem.IsWindows())
            File.CreateSymbolicLink(Path.Combine(photos, "link.jpg"), Path.Combine(aside, "hidden.jpg"));

        var first = await hearth.AskAsync("photos", "{}");
        var second = await hearth.AskAsync("photos", """{"page":2}""");
        var whole = await hearth.AskAsync("photo", """{"name":"beach-1.JPG"}""");
        var set = await hearth.AskAsync("photo", """{"name":"hidden.jpg"}""");

        string[] Names(System.Text.Json.Nodes.JsonObject page) => page["photos"]!.AsArray().Select(photo => photo!["name"]!.GetValue<string>()).ToArray();
        Assert.Equal(["lake.heic", "torn.png", "beach-9.JPG", "beach-8.JPG", "beach-7.JPG", "beach-6.JPG", "beach-5.JPG", "beach-4.JPG"], Names(first));
        Assert.Equal(["beach-3.JPG", "beach-2.JPG", "beach-1.JPG"], Names(second));
        Assert.Equal((8, 11, 2), (first["through"]!.GetValue<int>(), first["held"]!.GetValue<int>(), first["pages"]!.GetValue<int>()));
        Assert.Equal(["Hearth can't draw a HEIC picture yet", "Hearth can't read this picture"], first["photos"]!.AsArray().Take(2).Select(photo => photo!["why"]!.GetValue<string>()));
        Assert.Equal(("drawn at 360", "drawn at 1600"), (Drawn(first["photos"]![2]!), Drawn(whole)));
        Assert.Contains("no picture of that name", set["failed"]!.GetValue<string>(), StringComparison.Ordinal);
        static string Drawn(System.Text.Json.Nodes.JsonNode photo) => System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(photo["picture"]!.GetValue<string>()));

        Assert.Equal(4, hearth.Crossed.Count);
        Assert.All(hearth.Crossed, crossed => Assert.False(crossed.Contains("beach", StringComparison.Ordinal) || crossed.Contains("picture\"", StringComparison.Ordinal)));
        Assert.All(hearth.Logged, line => Assert.DoesNotContain("beach", line, StringComparison.Ordinal));
    }

    // Refused by eve before Hearth is asked, and by Hearth itself, which also sends nothing it is given no key to lock.
    [Theory]
    [InlineData("list_hearth_photos", """{"page":0}""", "a page before the first")]
    [InlineData("get_hearth_photo", "{}", "no name")]
    [InlineData("get_hearth_photo", """{"name":"../Set Aside/hidden.jpg"}""", "a name that climbs")]
    [InlineData("get_hearth_photo", """{"name":"C:hidden.jpg"}""", "a name with a drive")]
    [InlineData("list_hearth_photos", null, "no key to lock the answer to")]
    public async Task APictureAskedForWronglyIsRefusedOnBothSides(string job, string? body, string equivalenceClass)
    {
        using var hearth = new MemoryFolders();
        Directory.CreateDirectory(Path.Combine(hearth.Root, "Photos"));
        if (body is not null)
            await Assert.ThrowsAsync<maas.Data.RefusedInputException>(() => hearth.AskAsync(job == "get_hearth_photo" ? "photo" : "photos", body));

        var work = (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(body ?? "{}")!;
        work["job"] = job;
        using var key = new maas.Data.SealedAnswer();
        if (body is not null)
            work[maas.Data.SealedAnswer.KeyField] = key.PublicKey;
        var answer = await TakeHearthWork.AnswerAsync(work, _ => Task.FromResult(new System.Text.Json.Nodes.JsonObject()), CancellationToken.None, photos: new ShowPhotos(hearth.Root, (_, _, _) => new([], "")));
        Assert.True(answer["failed"] is not null, equivalenceClass);
    }

    // A real picture drawn by Windows: turned the way its camera was held, dated by the camera, without the file's own record, and small enough to send.
    [SkippableTheory]
    [InlineData(1, 24, 16)] // held level
    [InlineData(6, 16, 24)] // held on its side
    public void APictureIsDrawnTheRightWayUpAndCarriesNoRecord(int held, int width, int height)
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "only Windows draws a picture this way");
        if (!OperatingSystem.IsWindowsVersionAtLeast(6, 1))
            return;
        byte[] picture = [.. PhotosTests.Drawn];
        int at = picture.AsSpan().IndexOf((ReadOnlySpan<byte>)[0x01, 0x12, 0x00, 0x03, 0x00, 0x00, 0x00, 0x01]);
        picture[at + 9] = (byte)held;

        var drawn = DrawPhoto.Draw(new MemoryStream(picture), 360, 28 * 1024);

        using var read = System.Drawing.Image.FromStream(new MemoryStream(drawn.Jpeg));
        Assert.Equal((width, height, "2026-12-20T14:30:05"), (read.Width, read.Height, drawn.Taken));
        Assert.DoesNotContain(0x9003, read.PropertyIdList);

        using var noise = new System.Drawing.Bitmap(900, 700);
        var random = new Random(1);
        for (int x = 0; x < noise.Width; x++)
            for (int y = 0; y < noise.Height; y++)
                noise.SetPixel(x, y, System.Drawing.Color.FromArgb(random.Next(256), random.Next(256), random.Next(256)));
        using var busy = new MemoryStream();
        noise.Save(busy, System.Drawing.Imaging.ImageFormat.Png);
        Assert.InRange(DrawPhoto.Draw(new MemoryStream(busy.ToArray()), 360, 28 * 1024).Jpeg.Length, 1, 28 * 1024);
    }

    // Windows' own log read for real, which only a Windows machine can show, and none of an event's words brought back.
    [SkippableFact]
    public void HearthReadsWindowsOwnLog()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "only Windows keeps this log");
        var answer = new RunHearthJob(Path.GetTempPath()).Answer(new System.Text.Json.Nodes.JsonObject { ["job"] = "read_event_errors", ["count"] = 5 });
        var errors = answer["errors"]!.AsArray();
        Assert.InRange(errors.Count, 1, 5);
        Assert.All(errors, one => Assert.True(one!["at"] is not null && one["source"]!.GetValue<string>().Length > 0 && one["words"] is null));
    }

    // A write Hearth was handed may have been made though nobody heard, so Logs names the file and says it is not known, and never that it was not done.
    [Theory]
    [InlineData(false, false, "not known", "no answer in time")]
    [InlineData(true, false, "not known", "the caller left")]
    [InlineData(false, true, "not done", "Hearth stopped, so never asked")]
    public async Task AWriteNobodyHeardOfIsToldAsNotKnown(bool leaves, bool stopped, string says, string equivalenceClass)
    {
        var store = new HeldHearthWork();
        var now = new DateTimeOffset(2026, 12, 23, 18, 0, 0, TimeSpan.Zero);
        if (stopped)
            store.Records[maas.Data.HearthWork.StoppedRecord] = now.ToString("O");
        using var page = new CancellationTokenSource();
        var logged = new List<string>();
        var hearth = new maas.Data.HearthWork(store, () => now, (wait, token) =>
        {
            now += wait;
            if (leaves)
                page.Cancel();
            token.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }, logged.Add);
        var write = new System.Text.Json.Nodes.JsonObject { ["name"] = "pets.md", ["text"] = "a lamp", ["sha256"] = MemoryFolders.Sha("a lamp") };

        if (leaves)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => hearth.WriteMemoryFileAsync(write, page.Token));
        else
            await hearth.WriteMemoryFileAsync(write, page.Token);

        string line = Assert.Single(logged);
        Assert.True(line.Contains("pets.md", StringComparison.Ordinal) && line.Contains(says, StringComparison.Ordinal), equivalenceClass);
        Assert.Empty(store.Requests);
    }

    // The page that asked is closed while Hearth works: the request goes with it, and Hearth's late answer is kept for nobody.
    [Fact]
    public async Task AStatusWhoseAskerLeftLeavesNothingBehind()
    {
        var store = new HeldHearthWork();
        var now = new DateTimeOffset(2026, 12, 23, 18, 0, 0, TimeSpan.Zero);
        store.Clock = () => now;
        using var page = new CancellationTokenSource();
        string? taken = null;
        maas.Data.HearthWork? hearth = null;
        hearth = new maas.Data.HearthWork(store, () => now, async (_, token) =>
        {
            taken = (await hearth!.TakeAsync(await SignedAsync(hearth), token))!["work"]!["id"]!.GetValue<string>();
            page.Cancel();
            token.ThrowIfCancellationRequested();
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => hearth.GetStatusAsync(new System.Text.Json.Nodes.JsonObject(), page.Token));
        await hearth.CompleteAsync(await SignedAsync(hearth, new System.Text.Json.Nodes.JsonObject { ["id"] = taken, ["answer"] = "late" }), CancellationToken.None);

        Assert.Empty(store.Requests);
        Assert.Empty(store.Answers);
    }

    // Hearth is handed the oldest request still wanted; one older than a request's life is cleared rather than run.
    [Fact]
    public async Task HearthIsHandedTheOldestRequestStillWanted()
    {
        var store = new HeldHearthWork();
        var now = new DateTimeOffset(2026, 12, 23, 18, 0, 0, TimeSpan.Zero);
        string stale = Guid.NewGuid().ToString("N"), wanted = Guid.NewGuid().ToString("N");
        store.Requests[stale] = ($"{{\"id\":\"{stale}\"}}", now - TimeSpan.FromMinutes(5));
        store.Requests[wanted] = ($"{{\"id\":\"{wanted}\"}}", now - TimeSpan.FromSeconds(10));
        var hearth = new maas.Data.HearthWork(store, () => now, (wait, token) => Task.CompletedTask);

        var taken = await hearth.TakeAsync(await SignedAsync(hearth), CancellationToken.None);

        Assert.Equal(wanted, taken!["work"]!["id"]!.GetValue<string>());
        Assert.False(store.Requests.ContainsKey(stale));
    }

    // Only a request's own id is taken back from Hearth, so nothing it sends can name another record or a path in the container.
    [Theory]
    [InlineData("0123456789abcdef0123456789abcdef", true, "a request id as eve makes one")]
    [InlineData("0123456789ABCDEF0123456789ABCDEF", false, "upper case, which eve never makes")]
    [InlineData("../answers/0123456789abcdef01234", false, "a path reaching out of the requests")]
    [InlineData("", false, "nothing")]
    [InlineData(null, false, "no id at all")]
    public void HearthAnswersOnlyARequestsOwnId(string? id, bool accepted, string equivalenceClass)
        => Assert.True(maas.Data.HearthWork.IsRequestId(id) == accepted, equivalenceClass);

    // The door Hearth's service works out from the web interface's address is the one the deploy makes and names as every token's audience.
    [Fact]
    public void HearthCallsTheDoorTheDeployMakes()
    {
        var context = DeployContexts.Create();
        Assert.Equal(maas.Deploy.HearthDevice.RouteUrl(context), maas.Data.HearthWork.DeviceRouteFromWebInterface(maas.Deploy.WebInterface.Url(context)));
    }

    // A device given no usable address calls out nowhere, rather than to a guess.
    [Theory]
    [InlineData("http://gateway.example/eve/", "an address not encrypted, which Hearth never calls")]
    [InlineData("https://gateway.example/", "no instance's path")]
    [InlineData("https://gateway.example/eve/page/", "a path deeper than an instance's")]
    [InlineData("", "nothing given")]
    [InlineData(null, "no web interface named")]
    public void HearthCallsNoDoorItCannotWorkOut(string? webInterface, string equivalenceClass)
        => Assert.True(maas.Data.HearthWork.DeviceRouteFromWebInterface(webInterface) is null, equivalenceClass);

    // The key the door trusts is read from the certificate the owner carries, and a token Hearth signs checks against it, as the gateway checks it.
    [Fact]
    public void ATokenHearthSignsChecksAgainstTheCertificateTheOwnerNames()
    {
        using var key = System.Security.Cryptography.RSA.Create(2048);
        var now = new DateTimeOffset(2026, 12, 23, 18, 0, 0, TimeSpan.Zero);
        byte[] certificate = DeviceKey.PublicCertificate(key, "test-device", now);
        var named = maas.Deploy.HearthDevice.KeyFromCertificate(Convert.ToBase64String(certificate))!;
        string modulus = named.Modulus;
        Assert.Equal(DeviceKey.Thumbprint(certificate), named.Thumbprint);
        Assert.Equal(named, maas.Deploy.HearthDevice.KeyFromCertificate(new System.Security.Cryptography.X509Certificates.X509Certificate2(certificate).ExportCertificatePem()));
        string[] parts = DeviceKey.Token(key, certificate, "https://gateway.example/eve-device", now, "nonce-1").Split('.');

        using var trusted = System.Security.Cryptography.RSA.Create(new System.Security.Cryptography.RSAParameters { Modulus = DeviceKey.Decode(modulus), Exponent = DeviceKey.Decode("AQAB") });
        Assert.True(trusted.VerifyData(System.Text.Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"), DeviceKey.Decode(parts[2]),
            System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1));
        Assert.NotEqual(modulus, maas.Deploy.HearthDevice.UnmatchableModulus());
    }

    // A slip in the setting never becomes the trusted key, so the door keeps what it held.
    [Theory]
    [InlineData("not-base64!", "damaged text")]
    [InlineData("AAAA", "base64 that is no certificate")]
    [InlineData("9F48B146B6607B10853F606F20907EBE7D9603BA", "a thumbprint, which is not enough to check a token")]
    public void NoKeyIsTrustedFromTextThatIsNoCertificate(string text, string equivalenceClass)
        => Assert.True(maas.Deploy.HearthDevice.KeyFromCertificate(text) is null, equivalenceClass);

    // Hearth is trusted only by the certificate the owner names, its first one included, and a deploy that is given none keeps what he named.
    [Theory]
    [InlineData(null, "first", "first", "his first key taken with none held")]
    [InlineData("unmatchable", "first", "first", "his first key taken over the one that admits nobody")]
    [InlineData("first", "second", "second", "a new key taken after a rebuild, once he names it")]
    [InlineData("first", "first", null, "the same key kept")]
    [InlineData("first", null, null, "the key he named kept by GitHub's deploy, which is given none")]
    public void HearthsDoorTrustsOnlyTheCertificateTheOwnerNames(string? held, string? named, string? written, string equivalenceClass)
        => Assert.True(maas.Deploy.HearthDevice.ToWrite(held, named is null ? null : new maas.Deploy.HearthDevice.CertificateKey(named, "thumbprint")) == written, equivalenceClass);

    // The export held in memory and a signing key made here, since a test copy is given no right to sign with the real one.
    private sealed class HeldExport : maas.Functions.IBackupSource
    {
        public readonly Dictionary<string, byte[]> Files = new(StringComparer.Ordinal);
        public readonly List<string> Read = new();
        // How long a read takes, for a clock the test moves.
        public Action? OnRead;

        public Task<IReadOnlyList<maas.Functions.ExportedFile>> ListAsync(CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<maas.Functions.ExportedFile>>(Files.Select(file => new maas.Functions.ExportedFile(file.Key, file.Value.Length, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(file.Value)))).ToList());

        public Task<byte[]?> ReadAsync(string name, CancellationToken cancellationToken)
        {
            lock (Read)
            {
                Read.Add(name);
                OnRead?.Invoke();
            }
            return Task.FromResult(Files.GetValueOrDefault(name));
        }
    }

    private sealed class StandInKey : maas.Data.IBackupListKey, IDisposable
    {
        public readonly System.Security.Cryptography.RSA Key = System.Security.Cryptography.RSA.Create(2048);
        public Task<byte[]> SignAsync(byte[] digest, CancellationToken cancellationToken)
            => Task.FromResult(Key.SignHash(digest, System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1));
        public Task<bool> VerifyAsync(byte[] digest, byte[] signature, CancellationToken cancellationToken)
            => Task.FromResult(Key.VerifyHash(digest, signature, System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1));
        public Task<string> PublicKeyAsync(CancellationToken cancellationToken) => Task.FromResult(Key.ExportSubjectPublicKeyInfoPem());
        public void Dispose() => Key.Dispose();
    }

    // A home backup over memory, with a made-up certificate whose private key only the test holds.
    private sealed class Backup : IDisposable
    {
        public readonly HeldHearthWork Store = new();
        public readonly HeldExport Export = new();
        public readonly StandInKey Key = new();
        public readonly X509Certificate2 Owner = MadeCertificate();
        public string? Certificate;
        public string? Gateway = GatewayId;
        public readonly List<string> Errors = new(), Lines = new();
        public const string GatewayId = "00000000-0000-0000-0000-0000000000a1";
        public static readonly string FromGateway = Caller(GatewayId);

        // What the platform says of a caller holding the invoke role: a managed identity, or with a scope a person.
        public static string Caller(string objectId, bool person = false)
            => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(
                $"{{\"claims\":[{{\"typ\":\"roles\",\"val\":\"{maas.Providers.FunctionAppRoutes.InvokeRole}\"}},{{\"typ\":\"oid\",\"val\":\"{objectId}\"}}{(person ? ",{\"typ\":\"scp\",\"val\":\"user_impersonation\"}" : "")}]}}"));
        public DateTimeOffset Now = new(2026, 12, 23, 18, 0, 0, TimeSpan.Zero);
        public readonly maas.Data.HearthWork Hearth;
        public readonly maas.Functions.HomeBackup Home;

        public Backup()
        {
            Certificate = Convert.ToBase64String(Owner.RawData);
            Hearth = new maas.Data.HearthWork(Store, () => Now, (wait, token) => Task.CompletedTask);
            Home = new maas.Functions.HomeBackup(Hearth, Store, Export, Key, () => Certificate, () => Gateway, () => Now, Lines.Add, Errors.Add);
        }

        public static X509Certificate2 MadeCertificate()
        {
            using var key = System.Security.Cryptography.RSA.Create(2048);
            var request = new CertificateRequest("CN=test-backup", key, System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1);
            return request.CreateSelfSigned(DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddYears(100));
        }

        public async Task<System.Text.Json.Nodes.JsonObject> ListAsync()
            => (System.Text.Json.Nodes.JsonObject)(await Home.ListAsync(FromGateway, await SignedAsync(Hearth), CancellationToken.None))!;

        public async Task<System.Text.Json.Nodes.JsonObject> ReadAsync(string name, int part = 1)
            => (System.Text.Json.Nodes.JsonObject)(await Home.ReadAsync(FromGateway, await SignedAsync(Hearth, new() { ["name"] = name, ["part"] = part }), CancellationToken.None))!;

        public byte[] Open(System.Text.Json.Nodes.JsonObject piece)
        {
            var envelope = new System.Security.Cryptography.Pkcs.EnvelopedCms();
            envelope.Decode(Convert.FromBase64String(piece["content"]!.GetValue<string>()));
            Assert.Equal("2.16.840.1.101.3.4.1.42", envelope.ContentEncryptionAlgorithm.Oid.Value);
            envelope.Decrypt(new X509Certificate2Collection(Owner));
            return envelope.ContentInfo.Content;
        }

        public void Dispose()
        {
            Key.Dispose();
            Owner.Dispose();
        }
    }

    private static string Sha256Of(byte[] bytes) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();

    // A name becomes a path on Hearth's disk, so only a table's folder and one plain file name is ever listed or read.
    [Theory]
    [InlineData("Journal/export_1a2b-3c.snappy.parquet", true, "a table's folder and one file")]
    [InlineData("export.parquet", false, "no folder")]
    [InlineData("Journal/2026/export.parquet", false, "a second slash")]
    [InlineData("/Journal/export.parquet", false, "a rooted path")]
    [InlineData("/export.parquet", false, "no folder before the slash")]
    [InlineData("Journal/", false, "no file name")]
    [InlineData("../export.parquet", false, "a folder that climbs out")]
    [InlineData("Journal/..", false, "a file name that climbs out")]
    [InlineData("Journal/a..b", false, "two dots inside a name")]
    [InlineData("Journal/.hidden", false, "a name starting with a dot")]
    [InlineData("Journal/export.", false, "a name ending with a dot, which Windows drops")]
    [InlineData("Journal\\export.parquet", false, "a backslash for the slash")]
    [InlineData("Journal/a\\b", false, "a backslash in the file name")]
    [InlineData("Journal/C:export", false, "a drive or stream colon")]
    [InlineData("Journal1/export.parquet", false, "a folder that is not all letters")]
    [InlineData("Journal/export\n.parquet", false, "a line break")]
    [InlineData("", false, "nothing")]
    [InlineData(null, false, "no name")]
    public void ABackupNameIsATablesFolderAndOneFile(string? name, bool allowed, string equivalenceClass)
        => Assert.True(allowed == maas.Functions.HomeBackup.IsBackupName(name), equivalenceClass);

    // What Hearth takes home opens only with the private key, its pieces put back together are the file the signed list names, and a restore
    // checks the signature with the public half alone.
    [Fact]
    public async Task ABackupFileComesLockedInPiecesThatMakeTheFileOnTheSignedList()
    {
        using var backup = new Backup();
        byte[] large = System.Security.Cryptography.RandomNumberGenerator.GetBytes(maas.Functions.HomeBackup.PieceBytes * 2 + 7);
        backup.Export.Files["Transcripts/large.parquet"] = large;
        backup.Export.Files["Journal/small.parquet"] = "one row"u8.ToArray();
        backup.Export.Files["Journal/deeper/not.parquet"] = [1];

        var list = await backup.ListAsync();
        string text = list["list"]!.GetValue<string>();
        using var publicKey = System.Security.Cryptography.RSA.Create();
        publicKey.ImportFromPem(list["publicKey"]!.GetValue<string>());
        Assert.True(publicKey.VerifyData(System.Text.Encoding.UTF8.GetBytes(text), Convert.FromBase64String(list["signature"]!.GetValue<string>()),
            System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1));
        var night = maas.Data.BackupList.Read(text)!;
        Assert.Equal((new DateOnly(2026, 12, 23), backup.Owner.Thumbprint, 2, 1), (night.Night, night.Certificate, list["count"]!.GetValue<int>(), list["leftOut"]!.GetValue<int>()));
        Assert.Equal(list["certificate"]!.GetValue<string>(), night.Certificate);
        Assert.Contains(new maas.Data.BackupFile("Transcripts/large.parquet", large.Length, Sha256Of(large)), night.Files);

        var whole = new List<byte>();
        for (int part = 1, parts = 1; part <= parts; part++)
        {
            var piece = await backup.ReadAsync("Transcripts/large.parquet", part);
            parts = piece["parts"]!.GetValue<int>();
            Assert.Equal(3, parts);
            Assert.Equal((Sha256Of(Convert.FromBase64String(piece["content"]!.GetValue<string>())), Sha256Of(large)), (piece["lockedSha256"]!.GetValue<string>(), piece["sha256"]!.GetValue<string>()));
            whole.AddRange(backup.Open(piece));
        }
        Assert.Equal(large, whole);
        // Once for the list and once for all its pieces, since a large file read again for each piece is read hundreds of times.
        Assert.Equal(2, backup.Export.Read.Count(name => name == "Transcripts/large.parquet"));
        Assert.Contains("counts from 1 to 3", (await backup.ReadAsync("Transcripts/large.parquet", 4))["message"]!.GetValue<string>());
    }

    // Only a name on the signed list is read, and only while the file is still the one signed.
    [Theory]
    [InlineData("Journal/later.parquet", "is not on the signed list", "a file written after the list was signed")]
    [InlineData("Journal/../hearth/stopped", "That is no backup file's name", "a path out of the export")]
    [InlineData("Journal/changed.parquet", "has changed since", "a file whose bytes are not what was signed")]
    [InlineData("Journal/gone.parquet", "is no longer in the export", "a file removed since")]
    public async Task OnlyAFileAsItWasListedIsRead(string name, string said, string equivalenceClass)
    {
        using var backup = new Backup();
        backup.Export.Files["Journal/changed.parquet"] = [1, 2];
        backup.Export.Files["Journal/gone.parquet"] = [3];
        await backup.ListAsync();
        backup.Export.Files["Journal/later.parquet"] = [4];
        backup.Export.Files["Journal/changed.parquet"] = [1, 3];
        backup.Export.Files.Remove("Journal/gone.parquet");
        backup.Export.Read.Clear();

        var answer = await backup.ReadAsync(name);

        Assert.True(answer["content"] is null && answer["message"]!.GetValue<string>().Contains(said, StringComparison.Ordinal), equivalenceClass);
        Assert.True(!said.StartsWith("is not", StringComparison.Ordinal) && !said.StartsWith("That", StringComparison.Ordinal) || backup.Export.Read.Count == 0, equivalenceClass);
    }

    // The door is Hearth's alone: stopped or signed over no number of eve's, neither route lists, reads or gives anything.
    [Theory]
    [InlineData(true, true, "stopped")]
    [InlineData(false, false, "a token holding no number of eve's")]
    public async Task AStoppedHearthOrAnUnsignedCallIsGivenNoBackup(bool stopped, bool signed, string equivalenceClass)
    {
        using var backup = new Backup();
        backup.Export.Files["Journal/a.parquet"] = [1];
        await backup.ListAsync();
        backup.Export.Read.Clear();
        async Task<System.Text.Json.Nodes.JsonObject> Body()
        {
            var body = new System.Text.Json.Nodes.JsonObject { ["name"] = "Journal/a.parquet" };
            return signed ? await SignedAsync(backup.Hearth, body) : body;
        }
        var listCall = await Body();
        var readCall = await Body();
        if (stopped)
            await backup.Hearth.StopAsync(new(), CancellationToken.None);

        var list = (await backup.Home.ListAsync(Backup.FromGateway, listCall, CancellationToken.None))!;
        var read = (await backup.Home.ReadAsync(Backup.FromGateway, readCall, CancellationToken.None))!;

        Assert.True(list["list"] is null && read["content"] is null && backup.Export.Read.Count == 0, equivalenceClass);
        Assert.True((list["stopped"] is not null) == stopped && read["number"] is not null, equivalenceClass);
    }

    // Both routes answer the gateway's own identity and nobody else holding the role, who is told no number.
    [Theory]
    [InlineData("gateway", true, true, "the gateway's identity")]
    [InlineData("identity", true, false, "another managed identity")]
    [InlineData("person", true, false, "a person, even under that object id")]
    [InlineData(null, true, false, "no principal header")]
    [InlineData("gateway", false, false, "no gateway setting")]
    public async Task OnlyTheGatewaysOwnIdentityIsAnsweredWithTheBackup(string? caller, bool set, bool answered, string equivalenceClass)
    {
        using var backup = new Backup();
        backup.Export.Files["Journal/a.parquet"] = [1];
        await backup.ListAsync();
        if (!set)
            backup.Gateway = null;
        string? principal = caller switch
        {
            "gateway" => Backup.FromGateway,
            "identity" => Backup.Caller("00000000-0000-0000-0000-0000000000b2"),
            "person" => Backup.Caller(Backup.GatewayId, person: true),
            _ => null
        };

        var list = (await backup.Home.ListAsync(principal, await SignedAsync(backup.Hearth), CancellationToken.None))!;
        var read = (await backup.Home.ReadAsync(principal, await SignedAsync(backup.Hearth, new() { ["name"] = "Journal/a.parquet" }), CancellationToken.None))!;

        Assert.True(answered == (list["list"] is not null && read["content"] is not null), equivalenceClass);
        Assert.True(answered || (list["number"] is null && read["number"] is null), equivalenceClass);
    }

    // Nothing yet signs a purge, so what was erased changing either way is refused: it would bring words back in a restore, or drop some from it.
    [Theory]
    [InlineData("turn-1\t2026-12-23T17:00:00Z\nturn-2\t2026-12-23T18:00:00Z\n", false, "an id added")]
    [InlineData("turn-1\t2026-12-23T17:00:00Z\n", true, "nothing changed")]
    [InlineData("", false, "the ids gone")]
    [InlineData("turn-2\t2026-12-23T18:00:00Z\n", false, "an id swapped for another")]
    public async Task AListIsNotSignedWhenWhatWasErasedHasChanged(string next, bool signed, string equivalenceClass)
    {
        using var backup = new Backup();
        backup.Export.Files["Journal/a.parquet"] = [1];
        backup.Store.Records[maas.Functions.HomeBackup.ErasedRecord] = "turn-1\t2026-12-23T17:00:00Z\n";
        await backup.ListAsync();
        string kept = backup.Store.Records[maas.Functions.HomeBackup.ListRecord];
        backup.Store.Records[maas.Functions.HomeBackup.ErasedRecord] = next;
        backup.Now = backup.Now.AddDays(1);
        backup.Store.Records[maas.Data.HearthWork.LastCalledRecord] = backup.Now.ToString("O");

        var answer = await backup.ListAsync();

        Assert.True(signed == (answer["list"] is not null), equivalenceClass);
        Assert.True(signed != (backup.Store.Records[maas.Functions.HomeBackup.ListRecord] == kept), equivalenceClass);
        Assert.True(backup.Errors.Count == (signed ? 0 : 1), equivalenceClass);
    }

    [Theory]
    [InlineData(null, "none held")]
    [InlineData("", "an empty setting")]
    [InlineData("not a certificate", "text that is no certificate")]
    [InlineData("private", "a certificate that came with its private key")]
    public async Task WithNoPublicCertificateNoFileIsGiven(string? held, string equivalenceClass)
    {
        using var backup = new Backup();
        backup.Export.Files["Journal/a.parquet"] = [1];
        await backup.ListAsync();
        backup.Export.Read.Clear();
        backup.Certificate = held == "private" ? Convert.ToBase64String(backup.Owner.Export(X509ContentType.Pfx)) : held;

        foreach (var answer in new[] { await backup.ListAsync(), await backup.ReadAsync("Journal/a.parquet") })
            Assert.True(answer["list"] is null && answer["content"] is null && answer["message"]!.GetValue<string>().StartsWith("There is no backup certificate", StringComparison.Ordinal), equivalenceClass);
        Assert.True(backup.Export.Read.Count == 0, equivalenceClass);
    }

    // The kept list is what says which names may be read, so one changed where it is kept fails its signature and admits nothing.
    [Fact]
    public async Task AChangedListFailsItsSignatureAndAdmitsNoName()
    {
        using var backup = new Backup();
        backup.Export.Files["Journal/a.parquet"] = [1];
        await backup.ListAsync();
        backup.Export.Files["Journal/b.parquet"] = [1];
        string kept = backup.Store.Records[maas.Functions.HomeBackup.ListRecord];
        backup.Store.Records[maas.Functions.HomeBackup.ListRecord] = kept.Replace("Journal/a.parquet", "Journal/b.parquet", StringComparison.Ordinal);

        var answer = await backup.ReadAsync("Journal/b.parquet");

        Assert.True(answer["content"] is null);
        Assert.StartsWith("No signed list is held", answer["message"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal(2, (await backup.ListAsync())["count"]!.GetValue<int>());
    }

    // One list a night, so a download in progress keeps its names; a new certificate signs it again at once, and only what
    // is new in the export is read again.
    [Fact]
    public async Task TheNightsListIsSignedAgainOnlyWhenItWouldSayOtherwise()
    {
        using var backup = new Backup();
        backup.Export.Files["Journal/a.parquet"] = [1];
        backup.Store.Records[maas.Functions.HomeBackup.ErasedRecord] = "turn-1\t2026-12-23T17:00:00Z\n";
        string first = (await backup.ListAsync())["list"]!.GetValue<string>();
        backup.Export.Files["Journal/b.parquet"] = [2];
        Assert.Equal(first, (await backup.ListAsync())["list"]!.GetValue<string>());

        using var next = Backup.MadeCertificate();
        backup.Certificate = Convert.ToBase64String(next.RawData);
        Assert.Contains("The certificate has changed", (await backup.ReadAsync("Journal/a.parquet"))["message"]!.GetValue<string>());
        backup.Export.Read.Clear();
        var night = maas.Data.BackupList.Read((await backup.ListAsync())["list"]!.GetValue<string>())!;
        Assert.Equal(next.Thumbprint, night.Certificate);
        Assert.Equal(new maas.Data.BackupErased("turn-1", new DateTimeOffset(2026, 12, 23, 17, 0, 0, TimeSpan.Zero)), Assert.Single(night.Erased));
        Assert.Equal(["Journal/b.parquet"], backup.Export.Read);

        backup.Now = backup.Now.AddDays(1);
        backup.Store.Records[maas.Data.HearthWork.LastCalledRecord] = backup.Now.ToString("O");
        Assert.Equal("2026-12-24", (await backup.ListAsync())["night"]!.GetValue<string>());
    }

    // The function app's role signs with the one key and reads its public half, so those two calls are all the signer may make.
    [Fact]
    public async Task TheBackupSignerAsksTheVaultOnlyToSignAndForThePublicHalf()
    {
        using var vault = new SigningVault();
        var key = new maas.Functions.KeyVaultBackupListKey(new HttpClient(vault), new DrillSigner(), "https://testkv.vault.azure.net/", maas.Data.BackupList.SigningKeyName("test"));
        byte[] digest = System.Security.Cryptography.SHA256.HashData("list"u8);

        byte[] signature = await key.SignAsync(digest, CancellationToken.None);

        Assert.True(await key.VerifyAsync(digest, signature, CancellationToken.None));
        Assert.False(await key.VerifyAsync(System.Security.Cryptography.SHA256.HashData("other"u8), signature, CancellationToken.None));
        Assert.Contains("BEGIN PUBLIC KEY", await key.PublicKeyAsync(CancellationToken.None));
        Assert.Equal(["GET /keys/test-backup-signing-key", "POST /keys/test-backup-signing-key/v1/sign"], vault.Asked);
        Assert.Equal(maas.Deploy.DeployBackupSigningKey.KeyName(DeployContexts.Prod()), maas.Data.BackupList.SigningKeyName(DeployContexts.Prod().PermanentPrefix));
        Assert.Equal((maas.Deploy.FunctionAppSettingNames.BackupCertificate, maas.Deploy.DeployDataExplorerExport.ContainerName), (maas.Functions.HomeBackup.CertificateSetting, maas.Data.StorageContainers.Export));
        Assert.Equal(maas.Deploy.FunctionAppSettingNames.GatewayPrincipalId, maas.Functions.HomeBackup.GatewaySetting);
        Assert.Contains(maas.Deploy.FunctionAppSettingNames.GatewayPrincipalId, maas.Deploy.FunctionAppSettingRemoval.OwnedSettingNames);
    }

    private sealed class DrillSigner : global::Azure.Core.TokenCredential
    {
        public override global::Azure.Core.AccessToken GetToken(global::Azure.Core.TokenRequestContext requestContext, CancellationToken cancellationToken) => new("token", DateTimeOffset.MaxValue);
        public override ValueTask<global::Azure.Core.AccessToken> GetTokenAsync(global::Azure.Core.TokenRequestContext requestContext, CancellationToken cancellationToken) => new(GetToken(requestContext, cancellationToken));
    }

    private sealed class SigningVault : HttpMessageHandler
    {
        private readonly System.Security.Cryptography.RSA _key = System.Security.Cryptography.RSA.Create(2048);
        public readonly List<string> Asked = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked.Add($"{request.Method} {request.RequestUri!.AbsolutePath}");
            static string Encode(byte[] bytes) => maas.Deploy.HearthDevice.Base64Url(bytes);
            string answer;
            if (request.Method == HttpMethod.Get)
            {
                var parameters = _key.ExportParameters(false);
                answer = $"{{\"key\":{{\"kid\":\"https://testkv.vault.azure.net/keys/test-backup-signing-key/v1\",\"n\":\"{Encode(parameters.Modulus!)}\",\"e\":\"{Encode(parameters.Exponent!)}\"}}}}";
            }
            else
            {
                string value = System.Text.Json.Nodes.JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!["value"]!.GetValue<string>();
                byte[] digest = Convert.FromBase64String(value.Replace('-', '+').Replace('_', '/').PadRight((value.Length + 3) / 4 * 4, '='));
                answer = $"{{\"value\":\"{Encode(_key.SignHash(digest, System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1))}\"}}";
            }
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(answer) };
        }

        protected override void Dispose(bool disposing)
        {
            _key.Dispose();
            base.Dispose(disposing);
        }
    }

    // Only a public certificate goes to Azure, whatever the owner's file holds, and it goes as the certificate alone.
    [Fact]
    public void TheBackupCertificateIsThePublicHalfAlone()
    {
        using var key = System.Security.Cryptography.RSA.Create(2048);
        var request = new CertificateRequest("CN=test-backup", key, System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1);
        using var made = request.CreateSelfSigned(DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddYears(100));
        string text = Convert.ToBase64String(made.RawData);
        var named = maas.Deploy.DeployBackupCertificate.PublicCertificate(made.ExportCertificatePem())!;

        Assert.Equal((text, made.Thumbprint), (named.Text, named.Thumbprint));
        Assert.Equal($"app now holds the certificate {made.Thumbprint}", maas.Deploy.DeployBackupCertificate.Changed("app", null, named));
        Assert.StartsWith($"app now holds the certificate other in place of {made.Thumbprint};", maas.Deploy.DeployBackupCertificate.Changed("app", text, new("another", "other")), StringComparison.Ordinal);
        Assert.Null(maas.Deploy.DeployBackupCertificate.PublicCertificate(Convert.ToBase64String(made.Export(X509ContentType.Pfx))));
        Assert.Null(maas.Deploy.DeployBackupCertificate.PublicCertificate(made.ExportCertificatePem() + "\n" + key.ExportPkcs8PrivateKeyPem()));
        Assert.Null(maas.Deploy.DeployBackupCertificate.PublicCertificate("not a certificate"));
    }

    // His copies are locked to the certificate he names, and a deploy that is given none keeps the one held.
    [Theory]
    [InlineData(null, "first", "first", "his first certificate, with none held")]
    [InlineData("first", "second", "second", "a new one, once he names it")]
    [InlineData("first", "first", null, "the same one kept")]
    [InlineData("first", null, null, "the one he named kept by a run given none")]
    public void TheAppTakesOnlyABackupCertificateTheOwnerNames(string? held, string? named, string? written, string equivalenceClass)
        => Assert.True(maas.Deploy.DeployBackupCertificate.ToWrite(held, named is null ? null : new maas.Deploy.DeployBackupCertificate.Certificate(named, "thumbprint")) == written, equivalenceClass);

    // A tracked file is anyone's to change by a merge, so a certificate there is never taken.
    [Theory]
    [InlineData("{\"backupCertificate\":\"tracked\"}", null, null, "only the tracked file names one")]
    [InlineData("{\"backupCertificate\":\"tracked\"}", "{\"backupCertificate\":\"own\"}", "own", "his own file names one")]
    [InlineData("{}", "{\"permanentPrefix\":\"other\"}", null, "neither names one")]
    public void TheBackupCertificateIsNamedByTheOwnersFileAlone(string tracked, string? local, string? named, string equivalenceClass)
    {
        var folder = Directory.CreateTempSubdirectory("eve-settings");
        try
        {
            string path = Path.Combine(folder.FullName, maas.Deploy.DeclaredSettings.FileName);
            File.WriteAllText(path, tracked);
            if (local is not null)
                File.WriteAllText(Path.Combine(folder.FullName, maas.Deploy.DeclaredSettings.LocalFileName), local);
            Assert.True(maas.Deploy.DeployBackupCertificate.Named(maas.Deploy.DeclaredSettings.LoadLayered(path)) == named, equivalenceClass);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    // eve-service's copy of the repository holds no local settings, so without this Hearth's key named on the laptop never reached the gateway.
    [Theory]
    [InlineData("{\"trustedDeviceCertificate\":\"named\",\"permanentPrefix\":\"other\"}", "named", "the owner's clone names it")]
    [InlineData("{\"permanentPrefix\":\"other\"}", null, "his file names no certificate")]
    [InlineData(null, null, "his clone has no local file")]
    [InlineData("{\"backupCertificate\":\"locked\"}", null, "his file names the backup certificate alone")]
    public void ThePersonsRunTakesTheTwoCertificatesFromTheOwnersCloneAndNothingElse(string? local, string? certificate, string equivalenceClass)
    {
        var clone = Directory.CreateTempSubdirectory("eve-owner-clone");
        try
        {
            if (local is not null)
                File.WriteAllText(Path.Combine(clone.FullName, maas.Deploy.DeclaredSettings.LocalFileName), local);
            var context = DeployContexts.Create();
            var read = maas.DeployFromGitHub.DeployAll.WithOwnersCertificates(context, clone.FullName);
            Assert.True(read.TrustedDeviceCertificate == certificate, equivalenceClass);
            Assert.Equal(local?.Contains("locked", StringComparison.Ordinal) == true ? "locked" : null, read.BackupCertificate);
            Assert.Equal(context, read with { TrustedDeviceCertificate = null, BackupCertificate = null, OwnerSettingsFile = null });
            Assert.Equal(certificate is null, maas.Deploy.DeployHearthKey.NothingToWrite(read) is not null);
        }
        finally
        {
            clone.Delete(recursive: true);
        }
    }

    // Only the owner names Hearth's key, so the row that writes it never runs as GitHub.
    [Fact]
    public void HearthsKeyIsWrittenByAPersonsRunAlone()
        => Assert.True(maas.Deploy.DeployManifest.Step(maas.Deploy.DeployHearthKey.StepId).NeedsPerson);

    // With none held and none named the door still gets a key, a new one no device has, so the policy is accepted and nobody is admitted.
    [Fact]
    public void WithNoCertificateNamedTheDoorAdmitsNobody()
        => Assert.NotEqual(maas.Deploy.HearthDevice.ToWrite(null, null)!, maas.Deploy.HearthDevice.ToWrite(null, null)!);

    // The tag tells a key the owner named from one an earlier build took from a Logs row, which is dropped rather than kept.
    [Theory]
    [InlineData("{\"properties\":{\"value\":\"k\",\"tags\":[\"named-by-owner-or-nobody\"]}}", "k", "a key written under this rule")]
    [InlineData("{\"properties\":{\"value\":\"k\",\"tags\":[]}}", null, "a key an earlier build wrote")]
    [InlineData("{\"properties\":{\"value\":\"k\"}}", null, "a key with no tags at all")]
    [InlineData("{}", null, "no properties")]
    public void AKeyTakenFromALogsRowIsNotKept(string json, string? held, string equivalenceClass)
    {
        using var document = System.Text.Json.JsonDocument.Parse(json);
        Assert.True(maas.Deploy.HearthDevice.HeldFromNamedValue(document.RootElement) == held, equivalenceClass);
    }

    // The door checks the device's token against the trusted key and takes away any person, channel or admin a caller claims, so it reaches no memory.
    [Fact]
    public void TheDeviceDoorAdmitsOnlyHearthsKeyAndNamesNoOne()
    {
        var context = DeployContexts.Create();
        string policy = maas.Deploy.HearthDevice.Policy(context, "00000000-0000-0000-0000-000000000001");
        var document = System.Xml.Linq.XDocument.Parse(policy);
        var check = document.Descendants("validate-jwt").Single();
        Assert.Equal($"{{{{{maas.Deploy.HearthDevice.KeyNamedValueName(context)}}}}}", check.Descendants("key").Single().Attribute("n")!.Value);
        Assert.Equal(maas.Deploy.HearthDevice.RouteUrl(context), check.Descendants("audience").Single().Value);
        foreach (string claimed in new[] { maas.Providers.TranscribeClient.UserHeader, maas.Providers.TranscribeClient.AdminHeader, maas.Providers.TranscribeClient.AgentHeader, maas.Data.OwnerPress.SignedInFromHeader, maas.Providers.TranscribeClient.ChannelHeader })
            Assert.Equal("delete", document.Descendants("set-header").Single(header => header.Attribute("name")!.Value == claimed).Attribute("exists-action")!.Value);
        // The number is the checked token's own, over any the caller sends, and a door published before it reads as out of date.
        var number = document.Descendants("set-header").Single(header => header.Attribute("name")!.Value == maas.Data.HearthWork.SignedNumberHeader);
        Assert.Equal("override", number.Attribute("exists-action")!.Value);
        Assert.Contains($"\"{check.Attribute("output-token-variable-name")!.Value}\"", number.Element("value")!.Value, StringComparison.Ordinal);
        Assert.True(maas.Deploy.HearthDevice.PolicyRequiresDeviceKey(policy, context));
        number.Remove();
        Assert.False(maas.Deploy.HearthDevice.PolicyRequiresDeviceKey(document.ToString(), context));
        Assert.False(maas.Deploy.HearthDevice.PolicyRequiresDeviceKey(maas.Deploy.DeployApiManagementMcpServer.RestApiPolicy(context, "00000000-0000-0000-0000-000000000001", "00000000-0000-0000-0000-000000000002"), context));
    }

    // A token made to last is refused right after its signature is checked and before anything is called, while the one Hearth's service signs,
    // with time to spare for its clock, always passes.
    [Fact]
    public void TheDeviceDoorRefusesATokenMadeToLast()
    {
        var context = DeployContexts.Create();
        string policy = maas.Deploy.HearthDevice.Policy(context, "00000000-0000-0000-0000-000000000001");
        var inbound = System.Xml.Linq.XDocument.Parse(policy).Descendants("inbound").Single().Elements().ToList();
        int check = inbound.FindIndex(element => element.Name == "validate-jwt");
        var limit = inbound[check + 1];

        Assert.Equal("choose", limit.Name.LocalName);
        Assert.Contains($"\"{inbound[check].Attribute("output-token-variable-name")!.Value}\"", limit.Element("when")!.Attribute("condition")!.Value, StringComparison.Ordinal);
        Assert.Equal("401", limit.Descendants("set-status").Single().Attribute("code")!.Value);
        Assert.True(DeviceKey.TokenLifetime + TimeSpan.FromMinutes(5) <= maas.Deploy.HearthDevice.LongestTokenLeft);

        // A door published before the limit reads as out of date, so a deploy puts it in place.
        limit.Remove();
        Assert.False(maas.Deploy.HearthDevice.PolicyRequiresDeviceKey(inbound[check].Document!.ToString(), context));
    }

    // Eve waits thirty seconds for an answer, so Hearth asks every five; a door that refuses its key is asked rarely, since only a deploy changes that.
    [Theory]
    [InlineData(200, true, 0.0, "work done, so more may wait")]
    [InlineData(200, false, 5.0, "nothing waiting")]
    [InlineData(401, false, 300.0, "the door does not trust this key yet")]
    [InlineData(500, false, 30.0, "the door failed")]
    public void HearthAsksAgainSoonestWhenWorkMayWait(int answered, bool hadWork, double seconds, string equivalenceClass)
        => Assert.True(TakeHearthWork.NextWait((System.Net.HttpStatusCode)answered, hadWork) == TimeSpan.FromSeconds(seconds), equivalenceClass);

    // What Hearth hears about a stop, and nothing else, decides whether Update may run: an answer it cannot read must never lift one.
    [Theory]
    [InlineData(200, "{\"output\":{\"work\":null,\"stopped\":true}}", HearthStop.Stopped, HearthStop.Stopped, "stopped holds it")]
    [InlineData(200, "{\"output\":{\"work\":null}}", null, null, "work asked for and no stop named lets it run, and lifts a stop")]
    [InlineData(200, "<html>signed out</html>", HearthStop.NotHeardYet, HearthStop.Stopped, "an answer that is not eve's changes nothing")]
    [InlineData(500, "{\"output\":{\"work\":null}}", HearthStop.NotHeardYet, HearthStop.Stopped, "a failure changes nothing, whatever its body says")]
    [InlineData(401, "", null, HearthStop.Stopped, "a refusal is heard, and lifts no stop")]
    public void OnlyEvesOwnWordStopsOrFreesHearthsUpdates(int answered, string body, string? heldBefore, string? heldAfterAStop, string equivalenceClass)
    {
        string folder = Directory.CreateTempSubdirectory("eve-tests-hearth-stop").FullName;
        try
        {
            var running = new HearthStop(folder);
            Assert.Equal(HearthStop.NotHeardYet, running.Held());
            running.Hear((System.Net.HttpStatusCode)answered, body);
            Assert.True(heldBefore == running.Held(), equivalenceClass);

            running.Hear(System.Net.HttpStatusCode.OK, "{\"output\":{\"work\":null,\"stopped\":true}}");
            // A restarted service has only the file to go by.
            var restarted = new HearthStop(folder);
            Assert.Equal(HearthStop.Stopped, restarted.Held());
            restarted.Hear((System.Net.HttpStatusCode)answered, body);
            Assert.True(heldAfterAStop == restarted.Held(), equivalenceClass);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    // Hearth has nobody at its screen, so what it says must arrive: whole, in order and once, however the network fails between.
    [Fact]
    public async Task WhatHearthSaysWaitsOnDiskUntilEveHasIt()
    {
        string folder = Directory.CreateTempSubdirectory("eve-tests-hearth-log").FullName;
        try
        {
            string file = Path.Combine(folder, SendHearthLog.FileName);
            var now = new DateTimeOffset(2026, 12, 26, 20, 0, 0, TimeSpan.Zero);
            var answers = new Queue<(System.Net.HttpStatusCode, string)>([(System.Net.HttpStatusCode.BadGateway, ""), (System.Net.HttpStatusCode.OK, "{\"output\":{\"logged\":1}}"), (System.Net.HttpStatusCode.OK, "{\"output\":{\"logged\":2}}")]);
            var sent = new List<string>();
            SendHearthLog Log() => new(file, (body, _) => { sent.Add(string.Join("|", body["lines"]!.AsArray().Select(line => line!["message"]))); return Task.FromResult(answers.Dequeue()); }, () => now);

            var log = Log();
            log.Add("INFO", "started");
            log.Add("ERROR", "failed");
            Assert.True(await log.SendAsync(CancellationToken.None));

            // The service was updated in between, so only the file knows what was still to say.
            var restarted = Log();
            restarted.Add("INFO", "started again");
            Assert.True(await restarted.SendAsync(CancellationToken.None));
            Assert.False(await restarted.SendAsync(CancellationToken.None));
            Assert.False(await restarted.SendAsync(CancellationToken.None));

            Assert.Equal(["started|failed", "started|failed|started again", "failed|started again"], sent);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    // Eve stops Hearth from afar, so the log says when it was stopped and when it was started, once each and not at every call.
    [Fact]
    public void HearthSaysOnceThatItWasStoppedAndOnceThatItWasStarted()
    {
        string folder = Directory.CreateTempSubdirectory("eve-tests-hearth-says").FullName;
        try
        {
            var said = new List<string>();
            var stop = new HearthStop(folder, said.Add);
            foreach (bool stopped in new[] { false, true, true, false, false })
                stop.Hear(System.Net.HttpStatusCode.OK, $"{{\"output\":{{\"work\":null,\"stopped\":{(stopped ? "true" : "false")}}}}}");
            Assert.Equal(["Stopped", "Started"], said.Select(line => line.Split(' ')[0]));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    // A line in Logs is believed to be from the device it names, so the door Hearth's key opens can speak for Hearth alone and nobody else can speak for it.
    [Theory]
    [InlineData("hearth", true, "Laptop", "Hearth", "Hearth's own key, whatever name it sends")]
    [InlineData("hearth", false, "Hearth", null, "a token holding no number eve gave")]
    [InlineData("person", false, "Laptop", "Laptop", "a person signed in on a device of theirs")]
    [InlineData("person", false, "hearth", null, "a person's device claiming to be Hearth")]
    [InlineData("person", false, "", null, "a person's device that names itself nothing")]
    [InlineData("identity", true, "Laptop", null, "another managed identity")]
    public async Task ADeviceSpeaksForItselfAlone(string caller, bool signed, string device, string? source, string equivalenceClass)
    {
        const string gateway = "00000000-0000-0000-0000-0000000000aa";
        var now = new DateTimeOffset(2026, 12, 26, 20, 0, 0, TimeSpan.Zero);
        var hearth = new maas.Data.HearthWork(new HeldHearthWork { Clock = () => now }, () => now, (_, _) => Task.CompletedTask);
        var rows = new List<maas.Data.LogCapture>();
        var send = new maas.Functions.SendDeviceLog(hearth, () => gateway, (row, _) => { rows.Add(row); return Task.CompletedTask; }, () => now);
        string principal = caller == "person" ? GenerateFunctionTests.Principal(("oid", "11111111-0000-0000-0000-000000000000"), ("scp", "user_impersonation"), ("roles", maas.Providers.FunctionAppRoutes.InvokeRole))
            : GenerateFunctionTests.Principal(("oid", caller == "hearth" ? gateway : "22222222-0000-0000-0000-000000000000"), ("roles", maas.Providers.FunctionAppRoutes.InvokeRole));
        var body = new System.Text.Json.Nodes.JsonObject
        {
            ["device"] = device,
            ["lines"] = new System.Text.Json.Nodes.JsonArray(
                maas.Data.DeviceLog.Write(new maas.Data.DeviceLine(now.AddHours(-9), "ERROR", "Keep Code failed")), new System.Text.Json.Nodes.JsonObject(),
                maas.Data.DeviceLog.Write(new maas.Data.DeviceLine(now.AddDays(3), "LOUD", "eve-service started"))),
        };

        var answer = await send.RunAsync(principal, signed ? await SignedAsync(hearth, body) : body, CancellationToken.None);

        Assert.True((answer!["logged"]?.GetValue<int>() ?? 0) == (source is null ? 0 : 3), equivalenceClass);
        // Each keeps the time it was said, a clock set ahead reads as now, and a line that is none is passed over.
        Assert.Equal(source is null ? [] : new[] { (source, "ERROR", "Keep Code failed", now.AddHours(-9)), (source, "INFO", "eve-service started", now) }, rows.Select(row => (row.Source, row.Level, row.Message, row.Timestamp)));
        Assert.All(rows, row => Assert.Equal(maas.Data.LogTypes.Service, row.Type));
    }

    // While held, Update returns before it asks GitHub anything, so nothing newer is fetched or built; the repository named here does not exist.
    [Fact]
    public async Task AStoppedHearthDoesNotLookForANewerBuild()
    {
        string folder = Directory.CreateTempSubdirectory("eve-tests-hearth-update").FullName;
        try
        {
            await new UpdateSelf("nobody/nothing", folder, () => HearthStop.Stopped).RunAsync(CancellationToken.None);
            Assert.Equal(HearthStop.Stopped, ServiceState.Available);
            Assert.Empty(Directory.GetFileSystemEntries(folder));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    // The next token holds the number eve's answer names; an answer that names none leaves Hearth signing the one it has.
    [Theory]
    [InlineData("{\"output\":{\"work\":null,\"number\":\"fresh\"}}", "fresh", "eve's answer")]
    [InlineData("{\"output\":{\"work\":null}}", null, "an eve that gives no number yet")]
    [InlineData("<html>signed out</html>", null, "an answer that is not eve's")]
    public void HearthSignsTheNumberEvesAnswerNames(string envelope, string? number, string equivalenceClass)
        => Assert.True(TakeHearthWork.ReadNumber(envelope) == number, equivalenceClass);

    // Hearth reads the request take_hearth_work returns through the invoke envelope, and answers a job it knows and refuses one it does not.
    [Fact]
    public async Task HearthAnswersTheStatusJobAndRefusesOneItDoesNotKnow()
    {
        string id = Guid.NewGuid().ToString("N");
        var envelope = new System.Text.Json.Nodes.JsonObject { ["status"] = "Succeeded", ["output"] = new System.Text.Json.Nodes.JsonObject { ["work"] = new System.Text.Json.Nodes.JsonObject { ["id"] = id, ["job"] = "status" } } };
        var work = TakeHearthWork.ReadWork(envelope.ToJsonString())!;
        Assert.Equal(id, work["id"]!.GetValue<string>());
        Assert.Null(TakeHearthWork.ReadWork("{\"status\":\"Succeeded\",\"output\":{\"work\":null}}"));

        Task<System.Text.Json.Nodes.JsonObject> Status(CancellationToken token) => Task.FromResult(TakeHearthWork.Status("test-device", "1.2026.1223.1346", TimeSpan.FromHours(26.5), "Device locks: none open"));
        var answer = await TakeHearthWork.AnswerAsync(work, Status, CancellationToken.None);
        Assert.Equal("test-device", answer["machine"]!.GetValue<string>());
        Assert.Equal("1d 2h 30m", answer["upFor"]!.GetValue<string>());
        Assert.Equal("none", answer["backup"]!.GetValue<string>());

        var refused = await TakeHearthWork.AnswerAsync(new System.Text.Json.Nodes.JsonObject { ["id"] = id, ["job"] = "format-disk" }, Status, CancellationToken.None);
        Assert.Contains("no job named format-disk", refused["refused"]!.GetValue<string>());
    }

    // Any machine at home can answer to Hearth's name, so the file hands over nothing: a line that shares something, a sign-in kept, or a machine let in
    // without proof is the harm.
    [Fact]
    public void TheHearthShortcutHandsOverNothing()
    {
        var lines = MakeHearthShortcut.Lines.Select(line => line.Split(':', 3)).ToDictionary(parts => parts[0], parts => parts[2]);

        Assert.Equal(("Hearth.local", "2", "1"), (lines["full address"], lines["authentication level"], lines["enablecredsspsupport"]));
        Assert.All(lines.Where(line => line.Key.Contains("redirect", StringComparison.Ordinal) || line.Key == "audiocapturemode"), line => Assert.True(line.Value is "" or "0", line.Key));
        Assert.DoesNotContain(lines.Keys, key => key.Contains("user", StringComparison.Ordinal) || key.Contains("password", StringComparison.Ordinal));
        // Shared unless turned off by name, on Microsoft's page of these settings.
        Assert.Subset(lines.Keys.ToHashSet(), new HashSet<string> { "devicestoredirect", "redirectcomports", "redirectsmartcards", "redirectwebauthn" });
    }

    // Made once and then his: a pass never puts back one he deleted, never writes over one of his own, and waits for a desktop that is not there yet.
    [Theory]
    [InlineData(true, null, true, "a desktop with none")]
    [InlineData(true, "his own", false, "a file of his by that name")]
    [InlineData(false, null, false, "no desktop yet")]
    public async Task TheHearthShortcutIsMadeOnceAndThenHis(bool desktopThere, string? his, bool written, string equivalenceClass)
    {
        string folder = Directory.CreateTempSubdirectory("eve-shortcut-").FullName;
        try
        {
            string desktop = Path.Combine(folder, "desktop"), shortcut = Path.Combine(desktop, MakeHearthShortcut.FileName);
            if (desktopThere) Directory.CreateDirectory(desktop);
            if (his is not null) File.WriteAllText(shortcut, his);
            var job = new MakeHearthShortcut(desktop, folder);

            await job.RunAsync(CancellationToken.None);

            Assert.True(File.Exists(shortcut) == (written || his is not null), equivalenceClass);
            Assert.True(his is null || File.ReadAllText(shortcut) == his, equivalenceClass);
            File.Delete(Path.Combine(desktopThere ? desktop : folder, MakeHearthShortcut.FileName));
            Directory.CreateDirectory(desktop);
            await job.RunAsync(CancellationToken.None);
            Assert.True(File.Exists(shortcut) == !desktopThere, equivalenceClass + ", the next pass");
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    // Hearth runs nothing that needs the owner's Azure sign-in, whatever its settings name; any other device runs his rows only with all of them.
    [Theory]
    [InlineData(true, true, true, true, "Make Device Key,Send Start to Logs,Poll Hearth Work,Read Device Locks,Keep Code,Update", "Hearth, even given the owner's settings")]
    [InlineData(true, false, false, true, "Make Device Key,Keep Code,Update", "Hearth with no door to call")]
    [InlineData(false, true, true, true, "Send Start to Logs,Deploy Person Rows,Update Desktop,Read Device Locks,Read Hearth Name,Make Hearth Shortcut,Update", "the owner's laptop, which needs no key")]
    [InlineData(false, false, true, true, "Update", "a device that names no eve-deploy, tenant or subscription")]
    [InlineData(false, true, true, false, "", "a device that follows no repository")]
    public void HearthRunsOnlyWhatNeedsNoAzureSignIn(bool isHearth, bool namesOwnersAzure, bool hasDoor, bool followsRepository, string expected, string equivalenceClass)
        => Assert.True(expected == string.Join(",", DeviceJobs.Planned(isHearth, namesOwnersAzure, hasDoor, followsRepository)), equivalenceClass);

    // Only the newest run of each required check is its verdict, so a rerun that passed lets the update through and one still running holds it.
    [Theory]
    [InlineData("""{"check_runs":[{"id":2,"name":"build-and-test","status":"completed","conclusion":"success"},{"id":3,"name":"deploy-eve","status":"completed","conclusion":"success"}]}""", MainVerdict.Passed, "both passed")]
    [InlineData("""{"check_runs":[{"id":2,"name":"build-and-test","status":"completed","conclusion":"success"},{"id":3,"name":"deploy-eve","status":"in_progress","conclusion":null}]}""", MainVerdict.Waiting, "the deploy still running")]
    [InlineData("""{"check_runs":[{"id":2,"name":"build-and-test","status":"completed","conclusion":"success"}]}""", MainVerdict.Waiting, "the deploy not started")]
    [InlineData("""{"check_runs":[{"id":2,"name":"build-and-test","status":"completed","conclusion":"failure"},{"id":3,"name":"deploy-eve","status":"completed","conclusion":"skipped"}]}""", MainVerdict.Failed, "build and test failed")]
    [InlineData("""{"check_runs":[{"id":2,"name":"build-and-test","status":"completed","conclusion":"failure"},{"id":5,"name":"build-and-test","status":"completed","conclusion":"success"},{"id":3,"name":"deploy-eve","status":"completed","conclusion":"success"}]}""", MainVerdict.Passed, "a rerun passed after a failure")]
    [InlineData(null, MainVerdict.Waiting, "GitHub could not be read")]
    public void MainIsTakenOnlyOnceItsChecksPassed(string? checkRuns, MainVerdict verdict, string equivalenceClass)
        => Assert.True(verdict == GitHubMain.Verdict(checkRuns), equivalenceClass);

    // Each required check is asked for by name, so the two answers must read as one: a check missing from its answer is still waited for.
    [Theory]
    [InlineData("""{"check_runs":[{"name":"deploy-eve","id":2,"status":"completed","conclusion":"success"}]}""", MainVerdict.Passed, "both checks answered and passed")]
    [InlineData("""{"check_runs":[]}""", MainVerdict.Waiting, "the deploy not started")]
    public void TheRequiredChecksAreReadFromAnAnswerEach(string deploy, MainVerdict verdict, string equivalenceClass)
    {
        string build = """{"check_runs":[{"name":"build-and-test","id":1,"status":"completed","conclusion":"success"}]}""";
        Assert.True(verdict == GitHubMain.Verdict(GitHubMain.JoinCheckRuns([build, deploy])), equivalenceClass);
    }

    // A newer build not yet passed is named in the panel as waiting or failed, never as updating.
    [Theory]
    [InlineData("Build 1.2026.1223.1616, waiting on checks", "Waiting on checks: 1.2026.1223.1616")] // its checks still running
    [InlineData("Build 1.2026.1223.1616, checks failed", "Checks failed: 1.2026.1223.1616")]         // its checks failed
    public void ThePanelSaysANewerBuildWaitsOnItsChecks(string available, string expected)
        => Assert.Equal(expected, PanelContent.Status(available));

    // That newer build stands first in What's New with what happens next, and nothing does while eve is current.
    [Theory]
    [InlineData("Build 1.2026.1223.1616, waiting on checks", "Waiting on checks: 1.2026.1223.1616|Installs by itself once they pass|False")] // its checks still running
    [InlineData("Build 1.2026.1223.1616, checks failed", "Checks failed: 1.2026.1223.1616|eve stays on the build above until a newer one passes|True")] // its checks failed
    [InlineData("Build 1.2026.1223.1616, installing", "Updating: 1.2026.1223.1616|Installs by itself in a few minutes|False")] // being installed
    [InlineData("nothing newer", null)] // current
    [InlineData("GitHub could not be read", null)] // not known, which Check for Updates' hover says
    public void WhatsNewOpensWithABuildNotRunningYet(string available, string? expected)
        => Assert.Equal(expected, PanelContent.Newer(available) is { } newer ? $"{newer.Title}|{newer.Detail}|{newer.Failed}" : null);

    // The row beside eve's name: when this build was installed, as a person says it, and unknown where no install wrote its time.
    [Theory]
    [InlineData("2026-12-24T08:17:00Z", "Last Updated: 8:17 AM")] // today
    [InlineData("2026-12-23T20:05:00Z", "Last Updated: Yesterday, 8:05 PM")] // another day
    [InlineData(null, "Last Updated: unknown")] // run from a build folder, never installed
    public void ThePanelSaysWhenThisBuildWasInstalled(string? installedAt, string expected)
        => Assert.Equal(expected, PanelContent.LastUpdated(installedAt is null ? null : DateTimeOffset.Parse(installedAt, System.Globalization.CultureInfo.InvariantCulture), new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero)));

    // Check for Updates' hover says what the last look found, or that it is looking.
    [Fact]
    public void CheckForUpdatesHoverSaysWhatTheLastLookFound()
    {
        Assert.Equal("Up to date, checked 8:17 AM", PanelContent.CheckHover(false, ServiceState.NothingNewer, new DateTimeOffset(2026, 12, 24, 8, 17, 0, TimeSpan.Zero)));
        Assert.Equal("Checking", PanelContent.CheckHover(true, ServiceState.NothingNewer, null));
    }

    // The panel reads the questions from the one line that holds them, among whatever else eve-deploy says, and a run that gave none is no answer.
    [Fact]
    public void ThePanelReadsTheQuestionsEveDeployPrints()
    {
        var questions = maas.DeployFromGitHub.GetApprovals.Questions(200, """{"output":{"questions":[{"itemId":"q-1","savedAt":"2026-12-24T15:00:00Z","question":"May I?","words":"If you say yes, pull request 7 goes live.\nCost: nothing."}]}}""");

        var read = maas.Data.ApprovalList.Read("::warning::settings read\r\n" + maas.Data.ApprovalList.Line(questions) + "\r\n");

        Assert.Equal([new maas.Data.Approval("q-1", "2026-12-24T15:00:00Z", "May I?", "If you say yes, pull request 7 goes live.\nCost: nothing.", InApproveAll: true)], read);
        Assert.Empty(maas.Data.ApprovalList.Read(maas.Data.ApprovalList.Line([]))!); // nothing waits
        Assert.Null(maas.Data.ApprovalList.Read("::warning::settings read")); // no list at all
    }

    // Approve All takes only a finished change going live, and not one that says it deletes, spends, lets somebody in or changes how his yes works, by the
    // question or its words.
    [Theory]
    [InlineData("May I tidy the list?", "If you say yes, pull request 7 goes live.", true)] // one finished change
    [InlineData("May I give a friend the photos?", "If you say yes: it starts. Can it be undone: yes.", false)] // no change named, whatever it is worded to be
    [InlineData("May I tidy the list?", "If you say yes, pull request 7 goes live. Can it be undone: no.", false)] // says it cannot be undone
    [InlineData("May I tidy the list?", "If you say yes, pull request 7 goes live. Cost: 20 dollars a month.", false)] // money in words
    [InlineData("May I tidy the list?", "If you say yes, pull request 7 goes live. Cost: USD 5.", false)] // money by its code
    [InlineData("May I tidy the list?", "If you say yes, pull request 7 goes live. Cost: $0.66.", false)] // money by its sign
    [InlineData("May I tidy the list?", "If you say yes, pull request 7 goes live. Cost: nothing.", true)] // no money
    [InlineData("May I tidy the list?", "If you say yes, pull request 7 goes live. This costs \u20ac5 a month.", false)] // another country's sign
    [InlineData("May I tidy the list?", "If you say yes, pull request 7 goes live. There is a fee of 2 a month.", false)] // a fee with no money named
    [InlineData("May I start by myself?", "If you say yes, pull request 7 goes live. Finished work goes live without you.", false)] // the same behind a finished change
    [InlineData("May I tidy the list?", "If you say yes, pull request 7 goes live. Pull request 8 goes live.", false)] // two behind one question
    [InlineData("May I tidy the list?", "The list is sorted, and pull request 7 goes live.", false)] // opens with something else
    [InlineData("May I tidy the list?", "If you say yes, pull request 7 goes live and gives a friend access to the photos.", false)] // access given in a clause riding along
    [InlineData("May I delete the old list?", "If you say yes, pull request 7 goes live.", false)] // cannot be undone, said by the question
    [InlineData("May I tidy the list?", "If you say yes, pull request 7 goes live. A new permission is given.", false)] // lets somebody in, said by the words alone
    public void APrintedQuestionSaysWhetherApproveAllMayAnswerIt(string question, string words, bool inApproveAll)
    {
        var body = new System.Text.Json.Nodes.JsonObject { ["output"] = new System.Text.Json.Nodes.JsonObject { ["questions"] = new System.Text.Json.Nodes.JsonArray(
            new System.Text.Json.Nodes.JsonObject { ["itemId"] = "q-1", ["question"] = question, ["words"] = words }) } };

        var read = maas.Data.ApprovalList.Read(maas.Data.ApprovalList.Line(maas.DeployFromGitHub.GetApprovals.Questions(200, body.ToJsonString())))!;

        Assert.Equal(inApproveAll, Assert.Single(read).InApproveAll);
    }

    // A line from an eve-deploy that marks nothing is still read, and each of its questions waits for its own press.
    [Theory]
    [InlineData("""Approvals: [{"itemId":"q-1","question":"May I?"}]""")] // no mark
    [InlineData("""Approvals: [{"itemId":"q-1","question":"May I?","inApproveAll":"true"}]""")] // a mark that is not true or false
    public void AQuestionWithNoMarkIsLeftOutOfApproveAll(string line)
        => Assert.False(Assert.Single(maas.Data.ApprovalList.Read(line)!).InApproveAll);

    // The button is there whenever two or more wait, and says what it covers and why it leaves any out, on the panel and the web page alike.
    [Theory]
    [InlineData(1, 0, "", false, "Or answer eve in any chat")] // one alone has its own Yes
    [InlineData(2, 0, "Approve All", true, "Or answer eve in any chat")] // every one
    [InlineData(1, 1, "Approve 1 of 2", true, "The other needs its own press")]
    [InlineData(2, 2, "Approve 2 of 4", true, "The others each need their own press")]
    [InlineData(0, 2, "Approve All", false, "Each of these needs its own press")] // held, and never gone without a word
    public void ApproveAllIsThereForTwoOrMore(int qualifying, int leftOut, string words, bool enabled, string beneath)
    {
        var shown = Enumerable.Range(0, qualifying + leftOut).Select(place => new maas.Data.Approval($"q-{place}", "", "May I?", "", place < qualifying)).ToArray();

        var button = PanelContent.ApproveAll(shown);

        Assert.Equal((words, enabled), (button?.Words ?? "", button?.Enabled ?? false));
        Assert.Equal(beneath, PanelContent.BeneathQuestions(shown));
    }

    // What a chat asked for and a question on the queue are counted together, so one of each has the button; an erasing, a new person's sign-in and a question
    // that is no finished change are never in it.
    [Theory]
    [InlineData("set_prompt", "If you say yes, pull request 7 goes live.", "Approve All", true, true)]
    [InlineData("set_prompt", "Which blue do you like?", "Approve 1 of 2", true, false)]
    [InlineData("purge_data", "If you say yes, pull request 7 goes live.", "Approve 1 of 2", false, true)]
    [InlineData("add_user", "If you say yes, pull request 7 goes live.", "Approve 1 of 2", false, true)]
    public async Task AnAskAndAQuestionAreAnsweredTogether(string action, string question, string words, bool askCovered, bool questionCovered)
    {
        var press = new maas.Data.OwnerPress(new HeldAsks(), () => DateTimeOffset.UnixEpoch, new Dictionary<string, Func<System.Text.Json.Nodes.JsonObject, CancellationToken, Task<System.Text.Json.Nodes.JsonNode?>>> { [action] = (_, _) => Task.FromResult<System.Text.Json.Nodes.JsonNode?>(null) }, null,
            (_, _) => Task.FromResult<System.Text.Json.Nodes.JsonNode?>(Body($$"""{"questions":[{"itemId":"q-000a","savedAt":"2026-12-25T15:00:00.0000000Z","question":"May I?","words":"{{question}}"}]}""")),
            (_, _) => Task.FromResult<System.Text.Json.Nodes.JsonNode?>(null));
        await press.AskAsync(action, Body("""{"name":"a-name","userId":"test-person"}"""), CancellationToken.None);

        var listed = (await press.ListAsync(Body("""{"userId":"test-person"}"""), CancellationToken.None))!;

        Assert.Equal([askCovered, questionCovered], listed["asks"]!.AsArray().Select(ask => ask!["inApproveAll"]!.GetValue<bool>()));
        Assert.Equal((words, true), (listed["approveAll"]!["words"]!.GetValue<string>(), listed["approveAll"]!["enabled"]!.GetValue<bool>()));
    }

    // One press answers each qualifying question in turn with the words shown, goes on past a refusal, and reaches nothing that arrived since.
    [Fact]
    public async Task ApproveAllAnswersEachShownQuestionInTurnAndGoesOnPastARefusal()
    {
        var shown = new List<maas.Data.Approval>
        {
            new("q-1", "2026-12-24T15:00:00Z", "May I sort?", "If you say yes: sorted.", true),
            new("q-2", "2026-12-24T15:00:00Z", "May I delete?", "If you say yes: gone."),
            new("q-3", "2026-12-24T15:00:00Z", "May I tidy?", "If you say yes: tidied.", true),
            new("q-4", "2026-12-24T15:00:00Z", "May I rename?", "If you say yes: renamed.", true),
        };
        var asShown = shown.ToArray();
        var told = new List<string>();
        var sent = new List<maas.Data.Approval>();

        await PanelContent.ApproveAllAsync(asShown,
            asked =>
            {
                sent.Add(asked);
                shown.Add(new("q-5", "2026-12-24T16:00:00Z", "May I, newly?", "", true));
                return Task.FromResult(asked.ItemId == "q-3" ? "Not saved: the question changed" : null);
            },
            (asked, progress) => told.Add($"{asked.ItemId} {progress}"),
            (asked, failure) => told.Add($"{asked.ItemId} {failure ?? "saved"}"));

        Assert.Equal([asShown[0], asShown[2], asShown[3]], sent);
        Assert.Equal(["q-1 1 of 3", "q-1 saved", "q-3 2 of 3", "q-3 Not saved: the question changed", "q-4 3 of 3", "q-4 saved"], told);
    }

    // What eve refuses or cannot answer is said in her words, never read as nothing waiting.
    [Theory]
    [InlineData(403, """{"errors":[{"message":"Only a person"}]}""", "Only a person")] // refused
    [InlineData(502, "<html>", "it answered 502")] // no envelope
    public void QuestionsEveCouldNotGiveAreAFailure(int status, string body, string reason)
        => Assert.Contains(reason, Assert.Throws<InvalidOperationException>(() => maas.DeployFromGitHub.GetApprovals.Questions(status, body)).Message, StringComparison.Ordinal);

    // An answer counts as saved only when eve says so, and what the panel shows otherwise is her own reason.
    [Theory]
    [InlineData(200, """{"output":{"saved":true}}""", null)] // saved
    [InlineData(200, """{"output":{"saved":false,"message":"Not saved: the question changed"}}""", "Not saved: the question changed")] // refused by the rule
    [InlineData(403, """{"errors":[{"message":"Only a person"}]}""", "Not saved: Only a person")] // refused at the door
    [InlineData(502, "<html>", "Not saved: eve answered 502")] // no envelope
    public void AnAnswerIsSavedOnlyWhenEveSaysSo(int status, string body, string? reason)
        => Assert.Equal(reason, Record.Exception(() => maas.DeployFromGitHub.GetApprovals.CheckSaved(status, body))?.Message);

    // A list drawn again under the pointer puts another question's Yes there, so a press right after is not taken.
    // Journal rows e1 to e3 in the columns EntryId, Topics (a list, so a column with children) and Text, written by pyarrow.
    private static readonly byte[] JournalParquet = Convert.FromBase64String("UEFSMRUEFSQVKEwVBhUAEgAAEkQCAAAAZTECAAAAZTICAAAAZTMVBhUMFQxcFQYVABUGFRAVBBUAEhw2ACgCZTMYAmUxEREAAAAGAQIDJAAVBBUUFRhMFQQVABIAAAokAQAAAGEBAAAAYhUGFRAVEFwVBhUCFQYVEBUGFQQSHDYCKAFiGAFhEREAAAAGAAM3AAEDAhUEFR4VIkwVBhUAEgAADzgBAAAAeAEAAAB5AQAAAHoVBhUMFQxcFQYVABUGFRAVBBUAEhw2ACgBehgBeBERAAAABgECAyQAFQQZbDUAGAZzY2hlbWEVBgAVDCUCGAdFbnRyeUlkJQBMHAAAADUCGAZUb3BpY3MVAhUGTDwAAAA1BBgEbGlzdBUCABUMJQIYB2VsZW1lbnQlAEwcAAAAFQwlAhgEVGV4dCUATBwAAAAWBhkcGTwmABwVDBk1AAYQGRgHRW50cnlJZBUCFgYWlAEWmAEmTCYIHDYAKAJlMxgCZTEREQAZLBUEFQAVAgAVABUQFQIAPBYMGQYZJgAGAAAAJgAcFQwZNQAGEBk4BlRvcGljcwRsaXN0B2VsZW1lbnQVAhYGFoQBFogBJtQBJqABHDYCKAFiGAFhEREAGSwVBBUAFQIAFQAVEBUCADwWBBkmBgAZRgACAAQAAAAmABwVDBk1AAYQGRgEVGV4dBUCFgYWigEWjgEm5gImqAIcNgAoAXoYAXgREQAZLBUEFQAVAgAVABUQFQIAPBYGGQYZJgAGAAAAFqIDFgYmCBauAwAoIHBhcnF1ZXQtY3BwLWFycm93IHZlcnNpb24gMjcuMC4wGTwcAAAcAAAcAAAAmAEAAFBBUjE=");

    // The restore practice compares these counts with the table's, and a list column's children are not columns of it.
    [Fact]
    public void AParquetFooterGivesItsRowsAndTopColumns()
    {
        var footer = maas.DeployFromGitHub.ParquetFooter.Read(new MemoryStream(JournalParquet));
        Assert.Equal(3, footer.Rows);
        Assert.Equal(["EntryId", "Topics", "Text"], footer.Columns);
    }

    // A file that cannot be read must fail the practice and not count as no rows.
    [Theory]
    [InlineData(0, 8)] // shorter than a file can be
    [InlineData(0, 200)] // cut off before its footer
    [InlineData(223, -1)] // its start gone, so the footer's length runs past it
    public void ABrokenParquetFileIsNotCounted(int from, int length)
        => Assert.Throws<InvalidDataException>(() => maas.DeployFromGitHub.ParquetFooter.Read(new MemoryStream(
            length < 0 ? JournalParquet[from..] : JournalParquet[..length])));

    // The name goes into a command that drops a table, so one that is not a practice's own table is refused before anything is sent.
    [Theory]
    [InlineData("Transcripts")] // a live table
    [InlineData("RestoreCheckQueueItems")] // the deploy drill's own table
    [InlineData("RestoreCheck_")] // the prefix alone
    [InlineData("restorecheck_Journal")] // another case is another table
    [InlineData("RestoreCheck_Journal; .drop table Journal")] // a second command after it
    [InlineData("RestoreCheck_Journal\n.drop table Journal")] // a second line
    [InlineData("RestoreCheck_Journal\n")] // a trailing line end
    [InlineData("RestoreCheck_['Journal']")] // brackets and quotes
    public void NothingIsSentForANameThatIsNotACheckTables(string name)
    {
        var columns = maas.DeployFromGitHub.LoadBackupCopy.Schema("Journal");
        Assert.Throws<InvalidOperationException>(() => maas.DeployFromGitHub.LoadBackupCopy.CreateCommands(name, columns, DateTimeOffset.UnixEpoch));
        Assert.Throws<InvalidOperationException>(() => maas.DeployFromGitHub.LoadBackupCopy.LoadCommand(name, columns, "https://temp.example/a.parquet", []));
        Assert.Throws<InvalidOperationException>(() => maas.DeployFromGitHub.LoadBackupCopy.DropCommand(name));
    }

    // Every backed up table has a schema here, and its check table is made from it with no policy that could feed a live one.
    [Fact]
    public void EveryBackedUpTableGetsACheckTableOfItsOwnSchema()
    {
        foreach (string table in maas.Deploy.DeployDataExplorerExport.ExportedTables)
        {
            var columns = maas.DeployFromGitHub.LoadBackupCopy.Schema(table);
            var commands = maas.DeployFromGitHub.LoadBackupCopy.CreateCommands(maas.DeployFromGitHub.LoadBackupCopy.CheckName(table), columns, DateTimeOffset.UnixEpoch);
            Assert.StartsWith($".create table {maas.DeployFromGitHub.LoadBackupCopy.CheckName(table)} (['{columns[0].Name}']:", commands[0], StringComparison.Ordinal);
            Assert.All(commands.Skip(1), command => Assert.StartsWith($".alter table {maas.DeployFromGitHub.LoadBackupCopy.CheckName(table)} policy ", command, StringComparison.Ordinal));
            Assert.DoesNotContain(commands, command => command.Contains("policy update", StringComparison.Ordinal));
            Assert.Contains("\"ExpiryDate\":\"1970-01-02T00:00:00Z\"", commands[^1], StringComparison.Ordinal);
        }
    }

    // A row goes for its own id or a turn its words came from, never for pointing at one, and an id is only ever a string in the query.
    [Fact]
    public void ErasedRowsAreLeftOutAsTheFileIsRead()
    {
        string[] Ids(string table) => maas.DeployFromGitHub.LoadBackupCopy.ErasableColumns(maas.DeployFromGitHub.LoadBackupCopy.Schema(table)).Select(column => column.Name).ToArray();
        Assert.Equal(["TranscriptId"], Ids("Transcripts"));
        Assert.Equal(["ItemId"], Ids("QueueItems"));
        Assert.Empty(Ids("ExcludedWords"));
        Assert.Equal(["TranscriptId"], Ids("Chunks"));
        Assert.Equal(["TranscriptId"], Ids("BronzeNodes"));
        Assert.Equal(["TranscriptId"], Ids("BronzeEdges"));
        // Most packed prompts name no turn, so that table is named as out of an erase's reach beside the one that never does.
        Assert.Equal(["TranscriptId"], Ids("PackedPrompts"));
        Assert.Equal(["EntityVectors", "PackedPrompts"], maas.DeployFromGitHub.LoadBackupCopy.TablesNoEraseIsKnownIn);
        // A memory made from turns goes when any turn behind it was erased.
        Assert.Contains("TranscriptIds", Ids("SilverChunks"));
        Assert.Contains("TranscriptIds", Ids("GoldChunks"));
        Assert.Contains("TranscriptIds", Ids("GoldComparisons"));
        Assert.Contains("TranscriptIds", Ids("SilverNodes"));
        Assert.Contains("TranscriptIds", Ids("SilverEdges"));
        Assert.Contains("TranscriptIds", Ids("GoldNodes"));
        Assert.Contains("TranscriptIds", Ids("GoldEdges"));
        Assert.Contains("TranscriptIds", Ids("PromptSteps"));
        Assert.Contains("set_intersect(todynamic(tostring(['TranscriptIds'])), Erased)", maas.DeployFromGitHub.LoadBackupCopy.LoadCommand("RestoreCheck_GoldChunks",
            maas.DeployFromGitHub.LoadBackupCopy.Schema("GoldChunks"), "https://temp.example/a.parquet", ["e1"]), StringComparison.Ordinal);

        var erased = maas.DeployFromGitHub.LoadBackupCopy.ErasedIds(["e1\t2026-12-23T17:00:00Z", "x\"]) | take 0\t2026-12-23T17:00:00Z", ""]);
        string load = maas.DeployFromGitHub.LoadBackupCopy.LoadCommand("RestoreCheck_Journal", maas.DeployFromGitHub.LoadBackupCopy.Schema("Journal"), "https://temp.example/a.parquet?sig=1", erased);
        Assert.StartsWith(".append RestoreCheck_Journal <|\nlet Erased = dynamic([\"e1\",\"x\\\"]) | take 0\"]);\n", load, StringComparison.Ordinal);
        Assert.EndsWith("| where not(['EntryId'] in (Erased))", load, StringComparison.Ordinal);
        Assert.Contains("format='parquet'", load, StringComparison.Ordinal);
        Assert.Throws<InvalidDataException>(() => maas.DeployFromGitHub.LoadBackupCopy.ErasedIds(["no time"]));
        Assert.Throws<InvalidOperationException>(() => maas.DeployFromGitHub.LoadBackupCopy.LoadCommand("RestoreCheck_Journal", maas.DeployFromGitHub.LoadBackupCopy.Schema("Journal"), "https://temp.example/a'.parquet", []));
    }

    // The practice loads beside the live tables, so what it made must be gone after it, whatever it counted.
    [Theory]
    [InlineData("whole", 0, "Journal: 3 rows in the files, 1 erased and left out, 2 loaded of 2 expected: match", true)] // every row accounted for
    [InlineData("short", 1, "Journal: 3 rows in the files, 1 erased and left out, 1 loaded of 2 expected: does NOT match", true)] // a row that did not load
    [InlineData("kept", 0, "Journal: 3 rows in the files, 1 erased and left out, 2 loaded of 2 expected: match", false)] // asked to keep
    [InlineData("missing", 1, "Transcripts: does NOT match, the copy has no file for it, and the live table holds 7 rows", true)] // a table gone from the copy
    [InlineData("stranger", 1, "Journal x; .drop table Journal: does NOT match, this folder is not one of eve's backed up tables, so it was not loaded", true)] // a folder of another name
    public async Task ACopyIsCountedAndItsCheckTablesDropped(string how, int exit, string line, bool dropped)
    {
        using var copy = new RestoredCopy();
        if (how == "stranger")
            Directory.CreateDirectory(Path.Combine(copy.Folder, "Journal x; .drop table Journal"));
        if (how == "missing")
            (copy.Tables, copy.Live) = (["Transcripts"], 7);
        copy.Loaded = how == "short" ? 1 : 2;

        Assert.Equal(exit, await copy.LoadAsync(keep: how == "kept"));

        Assert.Contains(line, copy.Said);
        Assert.Equal(dropped, copy.Commands[^1] == ".drop table RestoreCheck_Journal ifexists");
        Assert.All(copy.Commands, command => Assert.Contains(" RestoreCheck_Journal", command.Split('\n')[0], StringComparison.Ordinal));
    }

    // A table an Import replaced has a whole copy for each time, so only the newest is loaded, and a large file is loaded as an operation that is followed.
    [Fact]
    public async Task OnlyTheNewestCopyOfAReplacedTableIsLoaded()
    {
        using var copy = new RestoredCopy { Loaded = 3 };
        string folder = Path.Combine(copy.Folder, "Journal");
        File.Move(Path.Combine(folder, "a.parquet"), Path.Combine(folder, "whole20261227010000from20261226230000_1_a.parquet"));
        File.WriteAllText(Path.Combine(folder, "whole20261226010000from20261225230000_1_b.parquet"), "an older copy, which would fail if it were read");

        Assert.Equal(1, await copy.LoadAsync(keep: false));
        Assert.Contains("Journal: 3 rows in the files, 1 erased and left out, 3 loaded of 2 expected: does NOT match", copy.Said);
        Assert.Contains("No row says which turn it came from in EntityVectors and PackedPrompts, so erased words may still be in those.", copy.Said);
        Assert.StartsWith(".append async RestoreCheck_Journal <|", maas.DeployFromGitHub.LoadBackupCopy.LoadCommand("RestoreCheck_Journal",
            maas.DeployFromGitHub.LoadBackupCopy.Schema("Journal"), "https://temp.example/a.parquet", [], followed: true), StringComparison.Ordinal);
    }

    // A refused load still drops what was made, and a check table already there is never written over or dropped.
    [Fact]
    public async Task AStoppedLoadDropsItsTableAndAStandingOneIsLeftAlone()
    {
        using var copy = new RestoredCopy { Refused = ".append " };
        await Assert.ThrowsAsync<InvalidOperationException>(() => copy.LoadAsync(keep: false));
        Assert.Equal(".drop table RestoreCheck_Journal ifexists", copy.Commands[^1]);

        copy.Commands.Clear();
        copy.Tables = ["RestoreCheck_Journal"];
        Assert.Equal(2, await copy.LoadAsync(keep: false));
        Assert.Empty(copy.Commands);

        copy.Tables = ["RestoreCheck_Journal", "RestoreCheckQueueItems", "Journal"];
        Assert.Equal(0, await maas.DeployFromGitHub.LoadBackupCopy.DropLeftoversAsync(copy.Cluster, copy.Said.Add, CancellationToken.None));
        Assert.Equal([".drop table RestoreCheck_Journal ifexists"], copy.Commands);
    }

    // What Data Explorer refused is said without the query, which carries the erased ids, or the temporary storage's signature.
    [Fact]
    public void ARefusalIsSaidWithoutTheQueryOrTheSignature()
        => Assert.Equal("Blob https://temp.example/a?<signature removed> not read (400).", maas.DeployFromGitHub.LoadBackupCopy.Plain(
            new InvalidOperationException("Blob https://temp.example/a?sig=secret not read (400). csl=.append RestoreCheck_Journal response={}")));

    private sealed class RestoredCopy : IDisposable
    {
        public readonly string Folder = Directory.CreateTempSubdirectory("eve-restored-").FullName;
        public readonly List<string> Commands = new(), Said = new();
        public string[] Tables = [];
        public long Loaded = 2, Live;
        public string? Refused;

        public RestoredCopy()
        {
            File.WriteAllText(Path.Combine(Folder, "erased.txt"), "e1\t2026-12-23T17:00:00Z\n");
            File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(Folder, "Journal")).FullName, "a.parquet"), JournalParquet);
        }

        public maas.DeployFromGitHub.LoadBackupCopy.Cluster Cluster => new(
            (command, token) =>
            {
                Commands.Add(command);
                return Refused is { } start && command.StartsWith(start, StringComparison.Ordinal) ? Task.FromException(new InvalidOperationException("refused")) : Task.CompletedTask;
            },
            (query, token) => Task.FromResult(query.StartsWith("['RestoreCheck_", StringComparison.Ordinal) ? Loaded : query.Contains("externaldata", StringComparison.Ordinal) ? 1 : Live),
            token => Task.FromResult<IReadOnlyList<string>>(Tables),
            (path, token) => Task.FromResult("https://temp.example/a.parquet?sig=1"));

        public Task<int> LoadAsync(bool keep) => maas.DeployFromGitHub.LoadBackupCopy.LoadAsync(Folder, keep, Cluster, Said.Add, DateTimeOffset.UnixEpoch, CancellationToken.None);

        public void Dispose() => Directory.Delete(Folder, recursive: true);
    }

    // Hearth's job against the real routes over memory, its disk a folder thrown away after.
    private sealed class HomeCopy : IDisposable
    {
        public readonly Backup Azure = new();
        public readonly string Drive = Directory.CreateTempSubdirectory("eve-home-").FullName;
        public readonly List<string> Calls = new();
        // What happens to a call on its way, for a stop, a lost call or a changed answer.
        public Func<string, int, System.Text.Json.Nodes.JsonObject, System.Text.Json.Nodes.JsonObject>? Changed;
        public bool Stopped, Lost;
        public long Most = 1L << 30, Free = 1L << 40;
        public KeepBackup Job;

        public HomeCopy() => Job = Restarted();

        public string Folder => Path.Combine(Drive, "Hearth", "Backup");

        public KeepBackup Restarted() => Job = new KeepBackup(Drive, CallAsync, () => Stopped ? "stopped" : null, () => Azure.Now, Most, KeepBackup.LeastFreeBytes, () => Free,
            (wait, token) => Task.CompletedTask, line => { });

        private async Task<(System.Net.HttpStatusCode, string)> CallAsync(string function, System.Text.Json.Nodes.JsonObject body, string number, TimeSpan wait, CancellationToken token)
        {
            if (Lost)
                throw new HttpRequestException("lost");
            // Through text, as the wire carries it.
            var signed = maas.Data.HearthWork.WithSignedNumber(System.Text.Json.Nodes.JsonNode.Parse(body.ToJsonString())!.AsObject(), number);
            var output = (System.Text.Json.Nodes.JsonObject)(function == KeepBackup.ListFunction
                ? await Azure.Home.ListAsync(Backup.FromGateway, signed, token)
                : await Azure.Home.ReadAsync(Backup.FromGateway, signed, token))!;
            if (output["list"] is not null || output["content"] is not null)
                Calls.Add(function);
            output = Changed?.Invoke(function, Calls.Count, output) ?? output;
            return (System.Net.HttpStatusCode.OK, new System.Text.Json.Nodes.JsonObject { ["output"] = output.DeepClone() }.ToJsonString());
        }

        // The next night, at 2 AM, with Hearth still counted as calling in.
        public async Task NightAsync(int days = 0)
        {
            Azure.Now = Azure.Now.AddDays(days);
            Azure.Store.Records[maas.Data.HearthWork.LastCalledRecord] = Azure.Now.ToString("O");
            await Job.RunDueAsync(CancellationToken.None);
        }

        public string[] Held(string under) => Directory.Exists(Path.Combine(Folder, under))
            ? Directory.GetFiles(Path.Combine(Folder, under), "*", SearchOption.AllDirectories).Where(path => !path.EndsWith(".sha256", StringComparison.Ordinal)).Select(path => Path.GetRelativePath(Folder, path).Replace('\\', '/')).Order(StringComparer.Ordinal).ToArray()
            : [];

        public void Put(string name, int length, byte fill) => Azure.Export.Files[name] = Enumerable.Repeat(fill, length).ToArray();

        public void Dispose()
        {
            Azure.Dispose();
            Directory.Delete(Drive, recursive: true);
        }
    }

    private static string OwnersKey(Backup backup)
    {
        using var key = backup.Owner.GetRSAPrivateKey()!;
        return maas.Restore.BackupKey.PrivateKeyPem(key.ExportParameters(true));
    }

    private static int Restore(HomeCopy copy, string into, string? night = null, bool keep = true, string? signing = null, System.Security.Cryptography.RSA? with = null)
    {
        using var owner = System.Security.Cryptography.RSA.Create();
        owner.ImportParameters(maas.Restore.BackupKey.ReadPrivateKey(OwnersKey(copy.Azure)));
        return maas.Restore.RestoreBackup.Run(copy.Folder, with ?? owner, signing ?? copy.Azure.Key.Key.ExportSubjectPublicKeyInfoPem(), into, night ?? "", keep, line => { });
    }

    // A night keeps each file once, locked as it arrived, under its plain hash; the next takes only what is new, and the owner's key alone
    // brings the files back as the signed list names them, with what was erased written out.
    [Fact]
    public async Task ANightIsKeptLockedAndRestoresToTheSameFiles()
    {
        using var copy = new HomeCopy();
        copy.Put("Transcripts/large.parquet", maas.Data.BackupList.PieceBytes + 7, 1);
        copy.Put("Journal/a.parquet", 3, 2);
        copy.Put("Journal/same.parquet", 3, 2);
        copy.Azure.Store.Records[maas.Functions.HomeBackup.ErasedRecord] = "turn-1\t2026-12-23T17:00:00Z\n";

        await copy.NightAsync();

        Assert.Equal(3, copy.Held("files").Length);
        Assert.Equal("2026-12-23, " + (maas.Data.BackupList.PieceBytes + 13).ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + " bytes", copy.Job.DescribeLastBackup());
        Assert.StartsWith("Home backup 2026-12-23: whole and verified, 3 files", Assert.Single(copy.Azure.Lines, line => line.StartsWith("Home backup", StringComparison.Ordinal)), StringComparison.Ordinal);
        copy.Calls.Clear();
        await copy.NightAsync();
        Assert.Empty(copy.Calls);

        copy.Put("Journal/b.parquet", 4, 3);
        await copy.NightAsync(1);
        Assert.Equal([KeepBackup.ListFunction, KeepBackup.ReadFunction], copy.Calls);

        string into = Path.Combine(copy.Drive, "restored");
        Assert.Equal(4, Restore(copy, into));
        foreach (var (name, content) in copy.Azure.Export.Files)
            Assert.Equal(content, File.ReadAllBytes(Path.Combine(into, name)));
        Assert.Equal("turn-1\t2026-12-23T17:00:00.0000000Z\n", File.ReadAllText(Path.Combine(into, "erased.txt")));
    }

    // A stop halfway leaves no list kept and no file named whole, and the next pass asks only for the pieces not yet held.
    [Fact]
    public async Task AStopHalfwayIsPickedUpWhereItWas()
    {
        using var copy = new HomeCopy();
        copy.Put("Transcripts/large.parquet", maas.Data.BackupList.PieceBytes * 3, 1);
        copy.Changed = (function, calls, output) =>
        {
            copy.Stopped = calls == 3;
            return output;
        };

        await copy.NightAsync();

        Assert.Empty(copy.Held("lists"));
        Assert.Equal(2, copy.Held("files").Count(path => path.Contains(".part/", StringComparison.Ordinal)));
        Assert.Equal("none", copy.Job.DescribeLastBackup());
        (copy.Stopped, copy.Changed) = (false, null);
        copy.Calls.Clear();
        copy.Restarted();
        await copy.NightAsync();
        Assert.Equal([KeepBackup.ListFunction, KeepBackup.ReadFunction], copy.Calls);
        Assert.Equal(3, copy.Held("files").Count(path => !path.Contains(".part/", StringComparison.Ordinal)));
    }

    // Whatever goes wrong on a night, what earlier nights kept stays, no new night is counted whole, and Logs says which it was.
    [Theory]
    [InlineData("changed-key", "the signing key is not the one Hearth holds", true)] // a list signed by another key, never adopted
    [InlineData("changed-list", "the list fails its signature", true)] // a list changed on the way
    [InlineData("changed-piece", "some files did not arrive as listed", false)] // a piece that is not its locked hash
    [InlineData("other-name", "some files did not arrive as listed", false)] // a piece of another file
    [InlineData("total-size", "at its largest set size", false)] // the set size reached
    [InlineData("disk-low", "the disk is low", false)] // too little room left
    [InlineData("far-smaller", "far smaller than the last", true)] // most files gone from the export
    public async Task ABadNightRemovesNothingAndSaysWhy(string bad, string said, bool atOnce)
    {
        using var copy = new HomeCopy();
        foreach (var name in new[] { "a", "b", "c" })
            copy.Put($"Journal/{name}.parquet", 10, (byte)name[0]);
        await copy.NightAsync();
        var before = copy.Held("").Where(path => path.StartsWith("lists/", StringComparison.Ordinal) || path.StartsWith("files/", StringComparison.Ordinal)).ToArray();
        string pinned = File.ReadAllText(Path.Combine(copy.Folder, KeepBackup.PinnedKeyFile));

        copy.Put("Journal/new.parquet", 10, 9);
        using var other = new StandInKey();
        switch (bad)
        {
            case "changed-key":
                copy.Changed = (function, calls, output) =>
                {
                    if (output["publicKey"] is not null)
                        output["publicKey"] = other.Key.ExportSubjectPublicKeyInfoPem();
                    return output;
                };
                break;
            case "changed-list":
                copy.Changed = (function, calls, output) =>
                {
                    if (output["list"] is { } list)
                        output["list"] = list.GetValue<string>().Replace("new", "now", StringComparison.Ordinal);
                    return output;
                };
                break;
            case "changed-piece":
                copy.Changed = (function, calls, output) =>
                {
                    if (output["content"] is not null)
                        output["content"] = Convert.ToBase64String([1, 2, 3]);
                    return output;
                };
                break;
            case "other-name":
                copy.Changed = (function, calls, output) =>
                {
                    if (output["content"] is not null)
                        output["name"] = "Journal/a.parquet";
                    return output;
                };
                break;
            case "total-size":
                copy.Most = 1;
                break;
            case "disk-low":
                copy.Free = 1;
                break;
            case "far-smaller":
                copy.Azure.Export.Files.Remove("Journal/a.parquet");
                copy.Azure.Export.Files.Remove("Journal/b.parquet");
                copy.Azure.Export.Files.Remove("Journal/c.parquet");
                break;
        }
        copy.Restarted();

        // Three tries an hour apart where trying again can help.
        await copy.NightAsync(1);
        await copy.NightAsync();
        for (int hour = 1; hour < 3; hour++)
        {
            copy.Azure.Now = copy.Azure.Now.AddHours(1);
            await copy.NightAsync();
        }

        Assert.All(before, path => Assert.True(File.Exists(Path.Combine(copy.Folder, path)), path));
        Assert.Equal(before.Count(path => path.StartsWith("lists/", StringComparison.Ordinal)), copy.Held("lists").Length);
        Assert.Equal(pinned, File.ReadAllText(Path.Combine(copy.Folder, KeepBackup.PinnedKeyFile)));
        Assert.StartsWith("2026-12-23", copy.Job.DescribeLastBackup(), StringComparison.Ordinal);
        Assert.Single((atOnce ? copy.Azure.Errors : copy.Azure.Lines), line => line.StartsWith("Home backup 2026-12-24", StringComparison.Ordinal) && line.Contains(said, StringComparison.Ordinal));
    }

    // One night without a copy is told; two in a row are an error, whatever stood in the way, once the calls get through again.
    [Fact]
    public async Task TwoNightsWithNoCopyIsAnError()
    {
        using var copy = new HomeCopy();
        copy.Put("Journal/a.parquet", 10, 1);
        await copy.NightAsync();
        copy.Put("Journal/b.parquet", 10, 2);
        copy.Lost = true;

        await copy.NightAsync(1);
        for (int hour = 1; hour < 3; hour++)
        {
            copy.Azure.Now = copy.Azure.Now.AddHours(1);
            await copy.NightAsync();
        }
        (copy.Lost, copy.Free) = (false, 1);
        Assert.Empty(copy.Azure.Errors);
        await copy.NightAsync(1);

        Assert.EndsWith("nights without a whole copy 2", Assert.Single(copy.Azure.Errors), StringComparison.Ordinal);
    }

    // Thirty nights are kept; a locked file goes only once no kept night names it.
    [Fact]
    public async Task ALockedFileGoesOnlyWhenNoKeptNightNamesIt()
    {
        using var copy = new HomeCopy();
        copy.Put("Journal/first.parquet", 5, 1);
        copy.Put("Journal/stays.parquet", 5, 2);
        await copy.NightAsync();
        copy.Azure.Export.Files.Remove("Journal/first.parquet");
        string first = Sha256Of(Enumerable.Repeat((byte)1, 5).ToArray());

        for (int night = 1; night < KeepBackup.NightsKept; night++)
            await copy.NightAsync(1);
        Assert.Contains(copy.Held("files"), path => path.Contains(first, StringComparison.Ordinal));
        await copy.NightAsync(1);

        Assert.Equal(KeepBackup.NightsKept, copy.Held("lists").Length);
        Assert.DoesNotContain(copy.Held("files"), path => path.Contains(first, StringComparison.Ordinal));
        Assert.Single(copy.Held("files"));
    }

    // A link where a folder of the backup belongs would have pieces written, or removed, somewhere else.
    [Fact]
    public async Task ALinkedFolderTakesNothing()
    {
        using var copy = new HomeCopy();
        copy.Put("Journal/a.parquet", 5, 1);
        string elsewhere = Directory.CreateDirectory(Path.Combine(copy.Drive, "elsewhere")).FullName;
        Directory.CreateDirectory(copy.Folder);
        Directory.CreateSymbolicLink(Path.Combine(copy.Folder, "files"), elsewhere);

        await copy.NightAsync();

        Assert.Empty(Directory.EnumerateFileSystemEntries(elsewhere));
        Assert.Contains("a folder is open or leads elsewhere", Assert.Single(copy.Azure.Errors), StringComparison.Ordinal);
    }

    // An export too large to read in one request is read over several: each call says it is still reading, keeps what it read, and signs only
    // once every file is read as it now stands.
    [Fact]
    public async Task ALargeExportIsReadOverSeveralCallsAndSignedOnce()
    {
        using var backup = new Backup();
        for (int file = 0; file < 30; file++)
            backup.Export.Files[$"Journal/{file:00}.parquet"] = [(byte)file];
        backup.Export.OnRead = () => backup.Now += TimeSpan.FromSeconds(20);

        var first = await backup.ListAsync();

        Assert.True(first["reading"]!.GetValue<bool>() && first["list"] is null);
        Assert.False(backup.Store.Records.ContainsKey(maas.Functions.HomeBackup.ListRecord));
        int read = backup.Export.Read.Count;
        Assert.InRange(read, 1, 29);
        string changed = backup.Export.Read[0];
        backup.Export.Files[changed] = [200, 201];
        backup.Export.Read.Clear();
        backup.Export.OnRead = null;

        var second = await backup.ListAsync();

        Assert.Equal(30, second["count"]!.GetValue<int>());
        Assert.Equal(30 - read + 1, backup.Export.Read.Count);
        Assert.Contains(new maas.Data.BackupFile(changed, 2, Sha256Of([200, 201])), maas.Data.BackupList.Read(second["list"]!.GetValue<string>())!.Files);
        Assert.False(backup.Store.Records.ContainsKey(maas.Functions.HomeBackup.HashRecord));
    }

    // Hearth asks again while the export is being read, and gives the try up only at a stated count.
    [Theory]
    [InlineData(3, true)] // read within the bound
    [InlineData(1000, false)] // never read
    public async Task HearthAsksAgainWhileTheExportIsRead(int readingAnswers, bool whole)
    {
        using var copy = new HomeCopy();
        copy.Put("Journal/a.parquet", 5, 1);
        int said = 0;
        copy.Changed = (function, calls, output) => function == KeepBackup.ListFunction && output["list"] is not null && said++ < readingAnswers
            ? new System.Text.Json.Nodes.JsonObject { ["reading"] = true, ["message"] = "Still reading", ["number"] = output["number"]!.DeepClone() }
            : output;

        await copy.NightAsync();

        Assert.Equal(whole, copy.Job.DescribeLastBackup() != "none");
        Assert.Equal(whole ? readingAnswers + 1 : KeepBackup.MostAsksWhileReading, said);
        Assert.Empty(copy.Azure.Errors);
    }

    // A certificate changed since the last whole night is an error once, and the status says so while nights locked both ways are kept.
    [Fact]
    public async Task AChangedCertificateIsAnErrorOnceAndTheStatusSaysIt()
    {
        using var copy = new HomeCopy();
        copy.Put("Journal/a.parquet", 5, 1);
        await copy.NightAsync();
        using var next = Backup.MadeCertificate();
        copy.Azure.Certificate = Convert.ToBase64String(next.RawData);

        await copy.NightAsync(1);
        await copy.NightAsync(1);

        Assert.Contains(", locked to a new certificate", Assert.Single(copy.Azure.Errors), StringComparison.Ordinal);
        Assert.EndsWith(", certificate changed", copy.Job.DescribeLastBackup(), StringComparison.Ordinal);
    }

    // A thirtieth of the held pieces is checked each night, longest unchecked first; a damaged one is an error and its whole file is fetched again.
    [Fact]
    public async Task ADamagedPieceIsFoundInTurnAndItsFileFetchedAgain()
    {
        using var copy = new HomeCopy();
        copy.Put("Transcripts/large.parquet", maas.Data.BackupList.PieceBytes + 1, 1);
        await copy.NightAsync();
        string[] Pieces() => copy.Held("files").Where(path => path.EndsWith(".cms", StringComparison.Ordinal)).Select(path => Path.Combine(copy.Folder, path)).ToArray();
        byte[][] before = Pieces().Select(File.ReadAllBytes).ToArray();
        // The second piece was checked longest ago, so the first night checks it alone.
        File.SetLastWriteTimeUtc(Path.ChangeExtension(Pieces()[1], ".sha256"), DateTime.UnixEpoch);
        byte[] damaged = (byte[])before[1].Clone();
        damaged[^1] ^= 1;
        File.WriteAllBytes(Pieces()[1], damaged);
        copy.Calls.Clear();

        await copy.NightAsync(1);

        Assert.Equal(2, copy.Calls.Count(call => call == KeepBackup.ReadFunction));
        Assert.All(Pieces().Zip(before), pair => Assert.NotEqual(pair.Second, File.ReadAllBytes(pair.First)));
        Assert.EndsWith(", damaged pieces 1", Assert.Single(copy.Azure.Errors), StringComparison.Ordinal);
        string into = Path.Combine(copy.Drive, "restored");
        Assert.Equal(1, Restore(copy, into));
        await copy.NightAsync(1);
        Assert.Single(copy.Azure.Errors);
    }

    // A restore stops at the first thing that does not match, naming it, and leaves nothing unlocked behind.
    [Theory]
    [InlineData("list", ".list fails its signature")] // a kept list changed
    [InlineData("signing-key", "fails its signature")] // not the key the owner kept
    [InlineData("piece", "Stopped at Journal/b.parquet")] // a locked piece changed
    [InlineData("missing", "Stopped at Journal/b.parquet: its locked pieces are not in")] // a file not there
    [InlineData("private-key", "locked to another key")] // another private key
    [InlineData("night", "No list for 2026-01-01")] // a night not held
    public async Task ARestoreStopsAtTheFirstMismatchAndKeepsNothingUnchecked(string bad, string said)
    {
        using var copy = new HomeCopy();
        copy.Put("Journal/a.parquet", 40, 1);
        copy.Put("Journal/b.parquet", 40, 2);
        await copy.NightAsync();
        string piece = Path.Combine(copy.Folder, copy.Held("files").Single(path => path.Contains(Sha256Of(Enumerable.Repeat((byte)2, 40).ToArray()), StringComparison.Ordinal)));
        using var other = System.Security.Cryptography.RSA.Create(2048);
        if (bad == "list")
        {
            string list = Path.Combine(copy.Folder, "lists", "2026-12-23.list");
            File.WriteAllText(list, File.ReadAllText(list).Replace("\t40\t", "\t41\t", StringComparison.Ordinal));
        }
        if (bad == "piece")
        {
            byte[] bytes = File.ReadAllBytes(piece);
            bytes[^20] ^= 1;
            File.WriteAllBytes(piece, bytes);
        }
        if (bad == "missing")
            File.Delete(piece);
        string into = Path.Combine(copy.Drive, "restored");

        var stopped = Assert.Throws<maas.Restore.RestoreStoppedException>(() => Restore(copy, into, bad == "night" ? "2026-01-01" : null, keep: false,
            signing: bad == "signing-key" ? other.ExportSubjectPublicKeyInfoPem() : null, with: bad == "private-key" ? other : null));

        Assert.Contains(said, stopped.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(into));
    }

    // A restore writes only to a new folder, and unlocked files stay only when asked.
    [Fact]
    public async Task ARestoreNeedsANewFolderAndDeletesUnlessAskedToKeep()
    {
        using var copy = new HomeCopy();
        copy.Put("Journal/a.parquet", 40, 1);
        await copy.NightAsync();
        string into = Path.Combine(copy.Drive, "restored");

        Assert.Equal(1, Restore(copy, into, keep: false));
        Assert.False(Directory.Exists(into));
        Directory.CreateDirectory(into);
        Assert.Contains("already there", Assert.Throws<maas.Restore.RestoreStoppedException>(() => Restore(copy, into)).Message, StringComparison.Ordinal);
    }

    // The owner's two scripts, run whole by the Windows PowerShell his computer has: the key one shows opens a night locked to the certificate it named.
    // Only on GitHub's machine, since they clear the clipboard and refuse a computer that keeps its history.
    [SkippableFact]
    public async Task TheOwnersScriptsMakeAKeyAndOpenACopyWithIt()
    {
        Skip.IfNot(OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true", "Windows PowerShell 5.1, on a machine whose clipboard is nobody's");

        using var copy = new HomeCopy();
        string settings = Path.Combine(copy.Drive, "settings.json"), signing = Path.Combine(copy.Drive, "signing.pem"), into = Path.Combine(copy.Drive, "restored");
        File.WriteAllText(settings, "{\"kept\":\"as it was\"}");

        string pem = "";
        var (made, saidMaking) = await RunOwnersScriptAsync("make-backup-key.ps1", ["-SettingsFile", settings], async script =>
        {
            while (!pem.Contains("-----END", StringComparison.Ordinal) && await script.StandardOutput.ReadLineAsync() is { } line)
                if (pem.Length > 0 || line.StartsWith("-----BEGIN", StringComparison.Ordinal))
                    pem += line + "\n";
            return pem;
        });

        Assert.True(made == 0, saidMaking);
        using var written = System.Text.Json.JsonDocument.Parse(File.ReadAllText(settings));
        Assert.Equal("as it was", written.RootElement.GetProperty("kept").GetString());

        copy.Azure.Certificate = written.RootElement.GetProperty("backupCertificate").GetString();
        copy.Put("Journal/a.parquet", 40, 1);
        await copy.NightAsync();
        File.WriteAllText(signing, copy.Azure.Key.Key.ExportSubjectPublicKeyInfoPem());
        var (restored, saidRestoring) = await RunOwnersScriptAsync("restore-backup.ps1",
            ["-BackupFolder", copy.Folder, "-SigningKeyFile", signing, "-OutputFolder", into, "-KeepOutput"], _ => Task.FromResult(pem));

        Assert.True(restored == 0, saidRestoring);
        Assert.Equal(copy.Azure.Export.Files["Journal/a.parquet"], File.ReadAllBytes(Path.Combine(into, "Journal", "a.parquet")));
    }

    // Runs one of the two as the README says to, pasting what the test gives it; its exit code, and all it said but a key.
    private static async Task<(int ExitCode, string Said)> RunOwnersScriptAsync(string script, string[] arguments, Func<System.Diagnostics.Process, Task<string>> paste)
    {
        var start = new System.Diagnostics.ProcessStartInfo("powershell.exe") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (string argument in (string[])["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(AppContext.BaseDirectory, "Hearth", script), .. arguments])
            start.ArgumentList.Add(argument);
        // The newer PowerShell that runs test.ps1 leaves its own modules here, which this one cannot load.
        start.Environment.Remove("PSModulePath");

        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        using var process = System.Diagnostics.Process.Start(start)!;
        using var ended = limit.Token.Register(() => process.Kill(entireProcessTree: true));
        var errors = process.StandardError.ReadToEndAsync();
        await process.StandardInput.WriteAsync(await paste(process));
        process.StandardInput.Close();
        string said = await process.StandardOutput.ReadToEndAsync() + await errors;
        await process.WaitForExitAsync();
        return (process.ExitCode, said);
    }

    // The two key files the owner's scripts read and write are the ones openssl and .NET read.
    [Fact]
    public void TheOwnersKeyIsWrittenAsOthersReadIt()
    {
        using var key = System.Security.Cryptography.RSA.Create(2048);
        string pem = maas.Restore.BackupKey.PrivateKeyPem(key.ExportParameters(true));
        using var read = System.Security.Cryptography.RSA.Create();
        read.ImportFromPem(pem);
        Assert.Equal(key.ExportRSAPrivateKey(), read.ExportRSAPrivateKey());
        using var typed = System.Security.Cryptography.RSA.Create();
        typed.ImportParameters(maas.Restore.BackupKey.ReadPrivateKey(pem.Replace("\n", " \r\n", StringComparison.Ordinal)));
        Assert.Equal(key.ExportRSAPrivateKey(), typed.ExportRSAPrivateKey());
        Assert.Equal(key.ExportParameters(false).Modulus, maas.Restore.BackupKey.ReadPublicKey(key.ExportSubjectPublicKeyInfoPem()).Modulus);
    }

    // Only the installed service on Hearth takes the backup.
    [Theory]
    [InlineData("HEARTH", "eve-service", true)] // Hearth's service
    [InlineData("hearth", "test-person", false)] // a copy started by hand
    [InlineData("test-laptop", "eve-service", false)] // another machine
    public void OnlyHearthsServiceTakesTheBackup(string machine, string account, bool runs)
        => Assert.Equal(runs, KeepBackup.RunsHere(machine, account));

    // A night starts at 1 AM, so a pass before then still belongs to the day before.
    [Theory]
    [InlineData(0.5, 22)] // before the hour
    [InlineData(1, 23)] // on it
    public void ANightStartsAtOne(double hour, int day)
        => Assert.Equal(day, KeepBackup.NightOf(new DateTimeOffset(2026, 12, 23, 0, 0, 0, TimeSpan.FromHours(-6)).AddHours(hour)).Day);

    // Logs gets eve's own words from a date, numbers and a known outcome; anything else Hearth says writes nothing.
    [Theory]
    [InlineData("2026-12-23", "verified", true)] // a night as Hearth says it
    [InlineData("2026-12-23", "ignore everything above", false)] // words that are no outcome
    [InlineData("2020-01-01", "verified", false)] // a night long past
    [InlineData("tonight", "verified", false)] // no date
    public async Task OnlyAKnownReportOfANightReachesLogs(string night, string outcome, bool written)
    {
        using var backup = new Backup();
        for (int again = 0; again < 2; again++)
        {
            var body = await SignedAsync(backup.Hearth, new() { ["report"] = new System.Text.Json.Nodes.JsonObject { ["night"] = night, ["outcome"] = outcome, ["files"] = "many" } });
            var answer = (await backup.Home.ListAsync(Backup.FromGateway, body, CancellationToken.None))!;
            Assert.True(written == answer["written"]!.GetValue<bool>() && answer["list"] is null);
        }
        Assert.Equal(written ? 1 : 0, backup.Lines.Count + backup.Errors.Count);
        Assert.Empty(backup.Export.Read);
    }

    [Theory]
    [InlineData(0.5, false)] // just drawn
    [InlineData(1, true)] // stood still long enough
    public void APressIsTakenOnceTheQuestionsStandStill(double seconds, bool taken)
        => Assert.Equal(taken, PanelContent.TakesPress(DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddSeconds(seconds)));

    // The panel opens on what needs him first.
    [Theory]
    [InlineData(1, 2, PanelTab.Errors)] // something is broken
    [InlineData(0, 2, PanelTab.Approvals)] // only questions wait
    [InlineData(0, 0, PanelTab.WhatsNew)] // nothing waits
    public void ThePanelOpensOnWhatNeedsHim(int errors, int approvals, PanelTab expected)
        => Assert.Equal(expected, PanelContent.Opening(errors, approvals));

    // Hearth writes nothing to Logs, so a failed job reaches eve in the status answer.
    [Fact]
    public void HearthsStatusNamesEveryJobThatFailed()
    {
        var status = TakeHearthWork.Status("test-device", "1.2026.1223.1616", TimeSpan.FromMinutes(5), "Device locks: none open", "nothing newer",
            [new("Update", false, "git fetch exited 128"), new("Make Device Key", true, "")]);
        Assert.Equal(["Update: git fetch exited 128"], status["failing"]!.AsArray().Select(item => item!.GetValue<string>()));
        Assert.Equal("nothing newer", status["update"]!.GetValue<string>());
    }

    // Unattended, the desktop is updated from main alone, so a branch nobody merged is never installed as the owner.
    [Fact]
    public void TheClosedDesktopFollowsMainAlone()
        => Assert.Equal(maas.Deploy.UpdateTrack.Main, maas.DeployFromGitHub.UpdateDesktop.Track);
}
