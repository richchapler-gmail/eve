using System.Text.Json;
using maas;
using maas.Deploy;
using maas.DeployFromGitHub;

// all runs Deploy All headless against the instance GitHub deploys; web-interface writes the page's policy for the workflow to put to the gateway.
// Both run the same code the desktop's Deploy All runs. eve-documentation/DECISIONS.md#decision-github-deploys-a-second-instance-beside-the-desktops
if (args is ["all", string runFolder])
    return await DeployAll.RunAsync(runFolder == "none" ? null : runFolder);
// person runs only the rows a person must run, signed in as whoever the Azure CLI is signed in as; eve-service runs it on the owner's device.
if (args is ["person", string personFolder])
    return await DeployAll.RunAsync(personFolder == "none" ? null : personFolder, asPerson: true);
// test-report writes GitHub's test run on main, and the governance audits, to Logs as Type test.
if (args is ["test-report", string resultsFolder])
    return await TestReport.RunAsync(resultsFolder);
if (args is ["names"])
    return await DeployAll.CheckNamesAsync();
if (args is ["health"])
    return await DeployAll.CheckHealthAsync();
if (args is ["copy-data", string fromPrefix])
    return await CopyData.RunAsync(fromPrefix, null);
if (args is ["copy-data", string deltaPrefix, string since])
    return await CopyData.RunAsync(deltaPrefix, DateTime.Parse(since, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal));

return args switch
{
    ["web-interface", string folder] => WriteWebInterfacePage(folder),
    _ => Usage()
};

// The page's policy, as the gateway's ARM resource takes it, and that resource's id, with the build and What's New the desktop would show.
static int WriteWebInterfacePage(string folder)
{
    string subscription = Environment.GetEnvironmentVariable("AZURE_SUBSCRIPTION_ID") is { Length: > 0 } value
        ? value
        : throw new InvalidOperationException("AZURE_SUBSCRIPTION_ID is not set.");
    var naming = DeployNaming.ReadFromAppSettings(out string? settingsPath);
    string root = Path.GetDirectoryName(settingsPath) ?? throw new InvalidOperationException("No appsettings.json was found above " + AppContext.BaseDirectory + ".");

    // Only the prefix and the subscription reach this page's policy and its id; the rest are the desktop's fallbacks, unused here.
    var context = new DeployContext(string.Empty, subscription, string.Empty, naming.AzureRegion ?? "westus3", naming.AppRegistrationPrefix ?? "appregistration",
        naming.FoundryAccountPrefix ?? "foundry", naming.FoundryProjectName ?? "proj-default", naming.PermanentPrefix ?? "eve");

    string build = DesktopPackage.SourceVersion(root);
    var whatsNew = BuildNumber.WhatsNew(GitLog(root));
    string policy = WebInterface.PagePolicy(context, build, whatsNew);
    string resourceId = $"{DeployAzureApiManagement.ServiceResourceId(context)}/apis/{WebInterface.ApiName(context)}/operations/{WebInterface.ApiName(context)}-page/policies/policy";

    Directory.CreateDirectory(folder);
    File.WriteAllText(Path.Combine(folder, "web-interface-policy.json"), JsonSerializer.Serialize(new { properties = new { format = "rawxml", value = policy } }));
    File.WriteAllText(Path.Combine(folder, "web-interface-policy.id"), resourceId);
    // The id carries the subscription, which a public run's log must not show, so only the API is named.
    Console.WriteLine($"Web interface page for build {build}, {whatsNew.Count} release(s) in What's New, {policy.Length:N0} characters, for {WebInterface.ApiName(context)}");
    return 0;
}

// The two marked logs eve-interface.csproj's WriteWhatsNew target asks git for, so What's New reads the same on the web as on the desktop.
static string GitLog(string root)
{
    static string Run(string root, string arguments)
    {
        var start = new System.Diagnostics.ProcessStartInfo("git", arguments)
        {
            WorkingDirectory = Path.Combine(root, "eve-interface"),
            RedirectStandardOutput = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8
        };
        using var git = System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException("git could not be started.");
        string output = git.StandardOutput.ReadToEnd();
        git.WaitForExit();
        return git.ExitCode == 0 ? output : throw new InvalidOperationException($"git {arguments} exited {git.ExitCode}.");
    }

    return Run(root, "log --no-merges -n 11 --format=@M%x09%H%x09%cI --unified=0 -p -- Package.appxmanifest")
        + "\n" + Run(root, "log --no-merges -n 150 --format=@C%x09%H%x09%s");
}

static int Usage()
{
    Console.Error.WriteLine("eve-deploy web-interface <folder>");
    Console.Error.WriteLine("eve-deploy all <folder or none>");
    Console.Error.WriteLine("eve-deploy person <folder or none>");
    Console.Error.WriteLine("eve-deploy names");
    Console.Error.WriteLine("eve-deploy health");
    Console.Error.WriteLine("eve-deploy copy-data <prefix to copy from> [rows taken in after, UTC]");
    return 2;
}
