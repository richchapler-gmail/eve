using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace maas.Data;

// The jobs run_hearth_job may ask of Hearth, each by name with inputs of its own, checked before Hearth is asked and again by Hearth, which trusts no
// request. A new job is a line here and its work in eve-service's RunHearthJob, never a command from a chat.
public static class HearthJobs
{
    public const string ListFolder = "list_folder";
    public const string ReadDiskRoom = "read_disk_room";
    public const string ReadSyncApps = "read_sync_apps";
    public const string ReadEventErrors = "read_event_errors";
    public const string RestartService = "restart_service";

    public const string FolderField = "folder";
    public const string LogField = "log";
    public const string CountField = "count";

    public const int MostEvents = 50;
    public const int EventsWhenLeftOut = 10;
    private const int MostSteps = 12;

    // The inputs each job takes, and no other.
    private static readonly Dictionary<string, string[]> Inputs = new(StringComparer.Ordinal)
    {
        [ListFolder] = [FolderField],
        [ReadDiskRoom] = [],
        [ReadSyncApps] = [],
        [ReadEventErrors] = [LogField, CountField],
        [RestartService] = [],
    };

    public static IReadOnlyList<string> Names { get; } = [ListFolder, ReadDiskRoom, ReadSyncApps, ReadEventErrors, RestartService];

    // eve's own folders in C:\Hearth. The others there hold the owner's files, and looking in those is a permission of its own.
    public static IReadOnlyList<string> Folders { get; } = ["Backup", "Code", "Eve"];

    // Security is left out, since it says who signed in and when.
    public static IReadOnlyList<string> Logs { get; } = ["System", "Application"];

    public static bool IsJob(string? name) => name is not null && Inputs.ContainsKey(name);

    // The request Hearth is handed, made only of what this job takes, or a refusal in words the asker can act on.
    public static JsonObject Request(JsonObject body)
    {
        string job = MemoryFileRules.Text(body, HearthWork.JobField);
        if (!IsJob(job))
            throw new ArgumentException($"{HearthWork.JobField} is one of {string.Join(", ", Names)}.");
        foreach (string field in new[] { FolderField, LogField, CountField })
            if (body[field] is not null && !Inputs[job].Contains(field, StringComparer.Ordinal))
                throw new ArgumentException($"{job} takes no {field}.");

        var request = new JsonObject { [HearthWork.JobField] = job };
        if (job == ListFolder)
            request[FolderField] = string.Join('/', Steps(MemoryFileRules.Text(body, FolderField)));
        if (job == ReadEventErrors)
        {
            string log = MemoryFileRules.Text(body, LogField);
            request[LogField] = log.Length == 0 ? Logs[0] : Logs.Contains(log, StringComparer.Ordinal) ? log : throw new ArgumentException($"{LogField} is one of {string.Join(", ", Logs)}.");
            request[CountField] = body[CountField] is null ? EventsWhenLeftOut
                : body[CountField] is JsonValue value && value.TryGetValue(out int count) && count is >= 1 and <= MostEvents ? count
                : throw new ArgumentException($"{CountField} is a whole number from 1 to {MostEvents}.");
        }
        return request;
    }

    // What Logs says was asked, from the checked request and never from the caller's own words.
    public static string Describe(JsonObject request)
        => request[FolderField]?.ToString() is { } folder ? folder.Length == 0 ? "the top folder" : folder
            : request[LogField] is { } log ? $"{log}, the last {request[CountField]}"
            : "no inputs";

    // A folder's steps below C:\Hearth; none for the top one. No step can climb, name a drive, a stream or a device, or be read by Windows as another name.
    private static string[] Steps(string folder)
    {
        if (folder.Length == 0)
            return [];
        string[] steps = folder.Split('/', '\\');
        if (!Folders.Contains(steps[0], StringComparer.Ordinal))
            throw new ArgumentException($"{FolderField} begins with one of {string.Join(", ", Folders)}, or is left out for the top folder's names.");
        if (steps.Length > MostSteps || !steps.All(IsStep))
            throw new ArgumentException($"{FolderField} is plain folder names parted by a slash, such as Eve/Memory.");
        return steps;
    }

    private static bool IsStep(string step)
        => step.Length is > 0 and <= 100 && step[0] != ' ' && step[^1] is not (' ' or '.') && step.All(letter => char.IsLetterOrDigit(letter) || letter is ' ' or '-' or '_' or '.');
}
