using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Text.Json.Nodes;
using maas.Data;

namespace maas.Service;

// Hearth's side of run_hearth_job: each named job, checked again here, none of them changing a file. The owner's synced folders are never looked in.
// decision-nothing-of-eves-changes-his-photos-videos-or-files
public sealed class RunHearthJob(string root, TimeSpan upFor, Func<string, int, IReadOnlyList<JsonObject>>? readEvents = null)
{
    public const string RestartingField = "restarting";
    public const int MostEntries = 300;
    private const int MostCounted = 100_000;
    private const int MostWordsAnEvent = 1_000;
    private static readonly TimeSpan CountingTime = TimeSpan.FromSeconds(10);

    // One just started is not ended again, so a restart asked for twice, or handed over twice, happens once.
    public static readonly TimeSpan LeastUp = TimeSpan.FromMinutes(10);

    private static readonly EnumerationOptions NoLinks = new() { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
    private static readonly EnumerationOptions NoLinksBelow = new() { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint, RecurseSubdirectories = true };

    private readonly long _started = Stopwatch.GetTimestamp();

    public static RunHearthJob On(string drive) => new(ClosedFolder.RootOn(drive), TimeSpan.Zero);

    public JsonObject Answer(JsonObject work)
    {
        var request = HearthJobs.Request(work);
        return request[HearthWork.JobField]!.GetValue<string>() switch
        {
            HearthJobs.ListFolder => ListFolder(request[HearthJobs.FolderField]!.GetValue<string>()),
            HearthJobs.ReadDiskRoom => ReadDiskRoom(),
            HearthJobs.ReadSyncApps => ReadSyncApps(Process.GetProcesses().Select(Named)),
            HearthJobs.ReadEventErrors => ReadEventErrors(request[HearthJobs.LogField]!.GetValue<string>(), request[HearthJobs.CountField]!.GetValue<int>()),
            _ => Restart(),
        };
    }

    public static bool AsksRestart(JsonNode answer) => answer is JsonObject said && said[RestartingField] is JsonValue value && value.TryGetValue(out bool restarting) && restarting;

    private JsonObject ListFolder(string folder)
    {
        var at = new DirectoryInfo(root);
        foreach (string step in folder.Split('/', StringSplitOptions.RemoveEmptyEntries).Prepend(""))
        {
            at = step.Length == 0 ? at : new DirectoryInfo(Path.Combine(at.FullName, step));
            if (!at.Exists)
                throw new ArgumentException($"Hearth has no folder {(folder.Length == 0 ? "of its own yet" : folder)}.");
            if (at.LinkTarget is not null)
                throw new ArgumentException($"The folder {at.Name} on Hearth leads to another place, so it is not looked in.");
        }

        var clock = Stopwatch.StartNew();
        var entries = at.EnumerateFileSystemInfos("*", NoLinks).OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var listed = new JsonArray();
        foreach (var entry in entries.Take(MostEntries))
        {
            var said = new JsonObject { ["name"] = entry.Name, ["kind"] = entry is DirectoryInfo ? "folder" : "file" };
            // At the top, only eve's own folders are looked in; the rest are named and no more.
            if (folder.Length > 0 || HearthJobs.Folders.Contains(entry.Name, StringComparer.Ordinal))
            {
                said["changed"] = entry.LastWriteTimeUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
                if (entry is FileInfo file)
                    said["bytes"] = file.Length;
                else
                    Count((DirectoryInfo)entry, said, clock);
            }
            listed.Add(said);
        }
        return new JsonObject { [HearthJobs.FolderField] = folder, ["entries"] = listed, ["leftOut"] = Math.Max(0, entries.Count - MostEntries) };
    }

    // What a folder holds in all; past the time or the number allowed, what was counted so far and that there is more.
    private static void Count(DirectoryInfo folder, JsonObject said, Stopwatch clock)
    {
        long bytes = 0;
        int files = 0;
        bool whole = true;
        foreach (var file in folder.EnumerateFiles("*", NoLinksBelow))
        {
            if (files >= MostCounted || clock.Elapsed > CountingTime)
            {
                whole = false;
                break;
            }
            // One removed between its name and its size counts for nothing.
            try { bytes += file.Length; files++; }
            catch (FileNotFoundException) { }
        }
        said["files"] = files;
        said["bytes"] = bytes;
        if (!whole)
            said["countedWhole"] = false;
    }

    private static JsonObject ReadDiskRoom()
        => new()
        {
            ["disks"] = new JsonArray(DriveInfo.GetDrives().Where(drive => drive.DriveType == DriveType.Fixed && drive.IsReady)
                .Select(drive => (JsonNode)new JsonObject { ["disk"] = drive.Name, ["bytes"] = drive.TotalSize, ["freeBytes"] = drive.TotalFreeSpace }).ToArray()),
        };

    // Only whether each app runs, from the names of what runs. Whether it has finished is in the owner's own folders, which this account does not read.
    public static JsonObject ReadSyncApps(IEnumerable<string> running)
    {
        var names = running.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        JsonNode App(string app) => new JsonObject { ["app"] = app, ["running"] = names.Any(name => name.StartsWith(app, StringComparison.OrdinalIgnoreCase)) };
        return new JsonObject
        {
            ["apps"] = new JsonArray(App("iCloud"), App("OneDrive")),
            ["finished"] = "not known: that needs a look in the owner's own folders, which this job may not take",
        };
    }

    private static string Named(Process process)
    {
        using (process)
            try { return process.ProcessName; }
            catch (InvalidOperationException) { return ""; }
    }

    private JsonObject ReadEventErrors(string log, int count)
        => new() { [HearthJobs.LogField] = log, ["errors"] = new JsonArray((readEvents ?? ReadWindowsEvents)(log, count).Select(found => (JsonNode)found).ToArray()) };

    // Windows' own log, newest first, critical and error alone.
    private static IReadOnlyList<JsonObject> ReadWindowsEvents(string log, int count)
    {
        if (!OperatingSystem.IsWindows())
            throw new InvalidOperationException("only Windows keeps this log");
        var found = new List<JsonObject>();
        using var reader = new EventLogReader(new EventLogQuery(log, PathType.LogName, "*[System[(Level=1 or Level=2)]]") { ReverseDirection = true });
        while (found.Count < count && reader.ReadEvent() is { } one)
            using (one)
                found.Add(new JsonObject
                {
                    ["at"] = one.TimeCreated?.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                    ["source"] = one.ProviderName,
                    ["id"] = one.Id,
                    ["words"] = Words(one),
                });
        return found;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static string Words(EventRecord one)
    {
        string? words;
        // An event whose program is gone has no words left to read, and is told all the same.
        try { words = one.FormatDescription(); }
        catch (EventLogException) { words = null; }
        words = string.IsNullOrWhiteSpace(words) ? "no words kept for it" : words.Trim();
        return words.Length <= MostWordsAnEvent ? words : words[..MostWordsAnEvent] + " (cut)";
    }

    // Said first and done by the caller once eve has heard it, since a service that has ended can say nothing.
    private JsonObject Restart()
        => upFor + Stopwatch.GetElapsedTime(_started) is var up && up < LeastUp
            ? throw new ArgumentException($"eve's service started {up.TotalMinutes:0} minutes ago, so it is not restarted again within {LeastUp.TotalMinutes:0}.")
            : new JsonObject { [RestartingField] = true, ["back"] = "within five minutes, when Windows next looks for it" };
}
