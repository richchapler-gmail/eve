using Azure.Identity;
using maas;
using maas.Data;
using maas.Deploy;
using maas.DeployFromGitHub;

// A sign-in on the owner's device that is missing or expired says so in the words the tray looks for, so he is offered Sign In, not a terminal.
const string SignInNeeded = "Sign In needed";
try
{
    return await RunAsync(args);
}
catch (AuthenticationFailedException exception) when (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") is null)
{
    Console.Error.WriteLine($"{SignInNeeded}: {exception.Message.Split('\n')[0].Trim()}");
    return 3;
}
// Off GitHub the caller is eve-service, whose panel shows the last line, so a crash ends in its reason rather than a stack and an exit code.
catch (Exception exception) when (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") is null)
{
    Console.WriteLine(exception);
    Console.Error.WriteLine(exception.Message.ReplaceLineEndings(" ").Trim());
    return 1;
}

static async Task<int> RunAsync(string[] args)
{
    // all runs Deploy All headless against the instance GitHub deploys; web-interface writes the page's policy for the workflow to put to the gateway.
    // Both run the same code the desktop's Deploy All runs. decision-github-deploys-a-second-instance-beside-the-desktops
    if (args is ["all", string runFolder])
        return await DeployAll.RunAsync(runFolder == "none" ? null : runFolder);
    // person runs only the rows a person must run, signed in as the owner on his device; eve-service runs it there.
    if (args is ["person", string personFolder])
        return await DeployAll.RunAsync(personFolder == "none" ? null : personFolder, asPerson: true);
    // test-report writes GitHub's test run on main, and the governance audits, to Logs as Type test.
    if (args is ["test-report", string resultsFolder])
        return await TestReport.RunAsync(resultsFolder);
    // pull-requests writes the open pull requests and each one's build and test to Logs as Type test, for In Flight.
    if (args is ["pull-requests", string listPath])
        return await PullRequestReport.RunAsync(listPath);
    // proposed-changes reads the changes the worker wrote out of Logs, a file each; apply-change puts one into the checkout named, with no sign-in at all.
    if (args is ["proposed-changes", string proposedFolder])
        return await ProposedChanges.ReadAsync(proposedFolder);
    // approved-changes writes what the owner approved by his own press, a line each, for the workflow put approved live; line-info writes what became of them.
    if (args is ["approved-changes", string approvedPath])
        return await ApprovedChangesList.WriteAsync(approvedPath);
    if (args is ["line-info", string lineInformation])
        return await SendServiceRow.RunAsync(lineInformation, "INFO", LogTypes.Deploy);
    if (args is ["apply-change", string changePath, string checkout])
        return ProposedChanges.Apply(changePath, checkout);
    // service-failure writes one eve-service job's failure to Logs as Type service, run by the service on the device it failed on.
    if (args is ["service-failure", string failure])
        return await SendServiceRow.RunAsync(failure);
    // line-failure writes why finished changes stopped going live to Logs as Type deploy, run by the workflow level branches.
    if (args is ["line-failure", string lineFailure])
        return await SendServiceRow.RunAsync(lineFailure, "ERROR", LogTypes.Deploy);
    // service-info writes one INFO row of Type service, the service's start or an update it finished, so a device whose jobs never fail is still
    // seen; service-started is the same, kept for a service whose swap could not replace this program.
    if (args is ["service-info" or "service-started", string information])
        return await SendServiceRow.RunAsync(information, "INFO");
    // sign-in opens the browser sign-in the person rows and service-failure then use silently; the tray's Sign In runs it.
    if (args is ["sign-in"])
    {
        await maas.Azure.PersonSignIn.SignInAsync(DeployAll.Required("AZURE_TENANT_ID"), CancellationToken.None);
        return 0;
    }
    // update-desktop installs main's newer desktop build from the clone beside eve-installed; eve-service runs it while the desktop is closed.
    if (args is ["update-desktop"])
        return await UpdateDesktop.RunAsync();
    // approvals prints the yes-or-no questions waiting on the owner, asked for as himself; eve-service's panel runs it as it opens.
    if (args is ["approvals"])
        return await GetApprovals.RunAsync();
    // answer-approval sends the owner's press of Yes or No on one of them, as himself.
    if (args is ["answer-approval", string answer])
        return await GetApprovals.AnswerAsync(answer);
    if (args is ["names"])
        return await DeployAll.CheckNamesAsync();
    if (args is ["health"])
        return await DeployAll.CheckHealthAsync();
    // load-decisions copied DECISIONS.md into the Decisions table; the file is retired, and the command waits on the owner's word to go.
    if (args is ["load-decisions", string decisionsPath])
        return await LoadDecisions.RunAsync(decisionsPath);
    if (args is ["copy-data", string fromPrefix])
        return await CopyData.RunAsync(fromPrefix, null);
    if (args is ["copy-data", string deltaPrefix, string since])
        return await CopyData.RunAsync(deltaPrefix, DateTime.Parse(since, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal));
    // load-backup-copy loads what restore-backup.ps1 unlocked into temporary tables, counts them and drops them; the owner runs it by hand.
    if (args is ["load-backup-copy", string restored])
        return await LoadBackupCopy.RunAsync(restored, keep: false);
    if (args is ["load-backup-copy", string kept, "--keep"])
        return await LoadBackupCopy.RunAsync(kept, keep: true);
    if (args is ["drop-backup-copy"])
        return await LoadBackupCopy.RunAsync(null, keep: false);

    return Usage();
}

static int Usage()
{
    Console.Error.WriteLine("eve-deploy all <folder or none>");
    Console.Error.WriteLine("eve-deploy person <folder or none>");
    Console.Error.WriteLine("eve-deploy sign-in");
    Console.Error.WriteLine("eve-deploy service-failure \"<job> failed: <reason>\"");
    Console.Error.WriteLine("eve-deploy line-failure \"<reason>\"");
    Console.Error.WriteLine("eve-deploy service-info \"eve-service started: <detail>\"");
    Console.Error.WriteLine("eve-deploy pull-requests <list as json>");
    Console.Error.WriteLine("eve-deploy proposed-changes <folder>");
    Console.Error.WriteLine("eve-deploy approved-changes <file>");
    Console.Error.WriteLine("eve-deploy line-info \"<what happened>\"");
    Console.Error.WriteLine("eve-deploy apply-change <change as json> <checkout>");
    Console.Error.WriteLine("eve-deploy update-desktop");
    Console.Error.WriteLine("eve-deploy approvals");
    Console.Error.WriteLine("eve-deploy answer-approval <answer as json>");
    Console.Error.WriteLine("eve-deploy names");
    Console.Error.WriteLine("eve-deploy health");
    Console.Error.WriteLine("eve-deploy load-backup-copy <folder restore-backup.ps1 kept> [--keep]");
    Console.Error.WriteLine("eve-deploy drop-backup-copy");
    Console.Error.WriteLine("eve-deploy load-decisions <path to DECISIONS.md>");
    Console.Error.WriteLine("eve-deploy copy-data <prefix to copy from> [rows taken in after, UTC]");
    return 2;
}
