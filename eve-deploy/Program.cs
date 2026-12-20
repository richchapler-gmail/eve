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
// service-failure writes one eve-service job's failure to Logs as Type service, run by the service on the device it failed on.
if (args is ["service-failure", string failure])
    return await SendServiceFailure.RunAsync(failure);
if (args is ["names"])
    return await DeployAll.CheckNamesAsync();
if (args is ["health"])
    return await DeployAll.CheckHealthAsync();
if (args is ["copy-data", string fromPrefix])
    return await CopyData.RunAsync(fromPrefix, null);
if (args is ["copy-data", string deltaPrefix, string since])
    return await CopyData.RunAsync(deltaPrefix, DateTime.Parse(since, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal));

return Usage();

static int Usage()
{
    Console.Error.WriteLine("eve-deploy all <folder or none>");
    Console.Error.WriteLine("eve-deploy person <folder or none>");
    Console.Error.WriteLine("eve-deploy service-failure \"<job> failed: <reason>\"");
    Console.Error.WriteLine("eve-deploy names");
    Console.Error.WriteLine("eve-deploy health");
    Console.Error.WriteLine("eve-deploy copy-data <prefix to copy from> [rows taken in after, UTC]");
    return 2;
}
