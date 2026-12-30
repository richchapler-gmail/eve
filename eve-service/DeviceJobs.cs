namespace maas.Service;

// Which jobs a device runs, decided apart from hosting so it is tested on its own. Hearth runs nothing that needs the owner's Azure sign-in,
// since owning Hearth must give nothing in Azure; any other device runs the owner's rows when it names eve-deploy, his tenant and subscription.
// `decision-a-device-runs-only-a-main-commit-whose-build-and-deploy-passed`
public static class DeviceJobs
{
    public const string SendStart = "Send Start to Logs";
    public const string DeployPersonRows = "Deploy Person Rows";
    public const string UpdateDesktop = "Update Desktop";
    public const string ReadDeviceLocks = "Read Device Locks";
    public const string ReadHearthName = "Read Hearth Name";
    public const string MakeHearthShortcut = "Make Hearth Shortcut";
    public const string MakeDeviceKey = "Make Device Key";
    public const string PollHearthWork = "Poll Hearth Work";
    public const string KeepCode = "Keep Code";
    public const string Update = "Update";

    // In the order a pass runs them, Update last, since an update ends the running copy once the new one is built.
    public static IReadOnlyList<string> Planned(bool isHearth, bool namesOwnersAzure, bool hasDeviceDoor, bool followsRepository)
    {
        var jobs = new List<string>();
        if (isHearth)
        {
            jobs.Add(MakeDeviceKey);
            // What it logs goes out by the same door as its work, so with no door there is neither.
            if (hasDeviceDoor)
                jobs.AddRange([SendStart, PollHearthWork, ReadDeviceLocks]);
            if (followsRepository)
                jobs.Add(KeepCode);
        }
        else if (namesOwnersAzure && followsRepository)
            jobs.AddRange([SendStart, DeployPersonRows, UpdateDesktop, ReadDeviceLocks, ReadHearthName, MakeHearthShortcut]);
        if (followsRepository)
            jobs.Add(Update);
        return jobs;
    }
}
