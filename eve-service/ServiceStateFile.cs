using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace maas.Service;

// One job's outcome as the state file holds it, apart from the service's JobResult so the desktop reads it without the service's code.
public sealed record ServiceJobState(string Name, bool Succeeded, string Detail);

// What the service's last pass did, written beside it every pass and read by the desktop, which reports it to Logs through its own sign-in,
// since the service's own rows go through eve-deploy's sign-in and a service whose sign-in fails was otherwise never seen.
public static class ServiceStateFile
{
    public const string FileName = "service-state.json";

    public static string Write(string build, DateTimeOffset passAt, IEnumerable<ServiceJobState> jobs)
        => new JsonObject
        {
            ["build"] = string.IsNullOrWhiteSpace(build) ? "unknown" : build.Trim(),
            ["passAt"] = passAt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            ["jobs"] = new JsonArray(jobs.Select(job => (JsonNode)new JsonObject { ["name"] = job.Name, ["succeeded"] = job.Succeeded, ["detail"] = job.Detail }).ToArray())
        }.ToJsonString(new JsonSerializerOptions { WriteIndented = true });

    // Null when the file is missing, empty or not what Write wrote, so a half-written file is read as no news rather than as a failure.
    public static (string Build, DateTimeOffset PassAt, IReadOnlyList<ServiceJobState> Jobs)? Read(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            if (JsonNode.Parse(json) is not JsonObject root
                || root["build"]?.GetValue<string>() is not { } build
                || !DateTimeOffset.TryParse(root["passAt"]?.GetValue<string>(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var passAt)
                || root["jobs"] is not JsonArray jobs)
                return null;
            return (build, passAt, jobs.OfType<JsonObject>()
                .Select(job => new ServiceJobState(job["name"]?.GetValue<string>() ?? "", job["succeeded"]?.GetValue<bool>() ?? false, job["detail"]?.GetValue<string>() ?? ""))
                .ToList());
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    // The Logs row by the status standard: what failed, one part each, or that every job ran; the pass's time is the row's own.
    public static string Summary(string build, IReadOnlyList<ServiceJobState> jobs)
    {
        var failed = jobs.Where(job => !job.Succeeded).ToList();
        string jobsPart = failed.Count == 0
            ? (jobs.Count == 0 ? "Jobs: none" : $"{string.Join(", ", jobs.Select(job => job.Name))}: done")
            : string.Join(" | ", failed.Select(job => $"{job.Name}: failed, {Plain(job.Detail)}"));
        return $"eve-service: build {build} | {jobsPart}";
    }

    // What a report repeats on every pass the jobs go the same way: the build and each job's outcome, not the pass's time.
    public static string Fingerprint(string build, IReadOnlyList<ServiceJobState> jobs)
        => build + "\n" + string.Join("\n", jobs.Select(job => $"{job.Name}\t{job.Succeeded}\t{job.Detail}"));

    private static string Plain(string detail)
    {
        string line = (detail ?? "").Split('\n')[0].Trim().Replace(":", " -", StringComparison.Ordinal).Replace(";", ",", StringComparison.Ordinal).TrimEnd('.');
        return line.Length <= 300 ? line : line[..300];
    }
}
