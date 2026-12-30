using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Service;

// Hearth's side of Eve Remote, decided apart from hosting so it is tested on its own: Hearth calls out for eve's oldest request and answers it,
// so nothing on Hearth listens. `decision-a-device-proves-itself-with-a-token-signed-by-its-tpm-key`
public static class TakeHearthWork
{
    public static readonly TimeSpan PollWait = TimeSpan.FromSeconds(5);

    // Refused at the door means the gateway does not yet trust this key, which changes only at a deploy, so asking every five seconds is noise.
    public static readonly TimeSpan RefusedWait = TimeSpan.FromMinutes(5);

    public static readonly TimeSpan FailedWait = TimeSpan.FromSeconds(30);

    // Only Hearth calls out for work, so the owner's laptop, which runs the same service, never polls a door that would refuse it.
    public static bool IsHearth(string machineName) => string.Equals(machineName, HearthWork.DeviceName, StringComparison.OrdinalIgnoreCase);

    // How long to wait after one call: at once again after work, since more may wait; long after a refusal; a while after a failure.
    public static TimeSpan NextWait(HttpStatusCode? answered, bool hadWork)
        => answered switch
        {
            HttpStatusCode.OK => hadWork ? TimeSpan.Zero : PollWait,
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => RefusedWait,
            _ => FailedWait,
        };

    // The request in take_hearth_work's invoke envelope, or null when none waits or the envelope is not one.
    public static JsonObject? ReadWork(string envelope)
    {
        try { return JsonNode.Parse(envelope)?["output"]?[HearthWork.WorkField] as JsonObject; }
        catch (System.Text.Json.JsonException) { return null; }
    }

    // The number eve gives in an answer for the next token to hold, or null when the answer names none.
    public static string? ReadNumber(string envelope)
    {
        try { return (JsonNode.Parse(envelope)?["output"] as JsonObject)?[HearthWork.NumberField]?.GetValue<string>() is { Length: > 0 } number ? number : null; }
        catch (Exception exception) when (exception is System.Text.Json.JsonException or InvalidOperationException) { return null; }
    }

    // What Hearth says to one request: the status job's reading, a change gathered, or a refusal naming the job it does not know, so eve hears why.
    public static async Task<JsonNode> AnswerAsync(JsonObject work, Func<CancellationToken, Task<JsonObject>> status, CancellationToken cancellationToken,
        Func<int, string, CancellationToken, Task<string>>? gather = null, KeepMemoryFiles? files = null, RunHearthJob? jobs = null, ShowPhotos? photos = null)
    {
        string? job = work[HearthWork.JobField]?.GetValue<string>();
        if (job == HearthWork.StatusJob)
            return await status(cancellationToken);
        if (files is not null && job is HearthWork.ListMemoryFilesJob or HearthWork.ReadMemoryFileJob or HearthWork.WriteMemoryFileJob)
        {
            try { return files!.Answer(job, work); }
            // A refusal is in our own words; a fault names its kind alone, since its message can hold a path on Hearth.
            catch (Exception exception) when (exception is ArgumentException or FolderIsOpenException) { return new JsonObject { [HearthWork.FailedField] = exception.Message }; }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException) { return new JsonObject { [HearthWork.FailedField] = $"Hearth could not reach its memory files: {exception.GetType().Name}" }; }
        }
        if (jobs is not null && HearthJobs.IsJob(job))
        {
            try { return jobs.Answer(work); }
            // A fault names its kind alone, as above.
            catch (ArgumentException exception) { return new JsonObject { [HearthWork.FailedField] = exception.Message }; }
            catch (Exception exception) when (exception is not OperationCanceledException) { return new JsonObject { [HearthWork.FailedField] = $"Hearth could not do {job}: {exception.GetType().Name}" }; }
        }
        if (photos is not null && HearthPhotos.IsJob(job))
        {
            try { return SealedAnswer.Seal(photos.Answer(job!, work), MemoryFileRules.Text(work, SealedAnswer.KeyField)); }
            // A fault names its kind alone, as above.
            catch (ArgumentException exception) { return new JsonObject { [HearthWork.FailedField] = exception.Message }; }
            catch (Exception exception) when (exception is not OperationCanceledException) { return new JsonObject { [HearthWork.FailedField] = $"Hearth could not do {job}: {exception.GetType().Name}" }; }
        }
        if (job != HearthWork.GatherChangeJob || gather is null)
            return new JsonObject { ["refused"] = $"Hearth has no job named {job ?? "(none)"}; it knows {HearthWork.StatusJob}, {HearthWork.GatherChangeJob}, the memory files' three, {HearthPhotos.ListFunctionName}, {HearthPhotos.GetFunctionName} and {string.Join(", ", HearthJobs.Names)}" };
        // Said to eve rather than thrown, since eve would otherwise only see that no answer came.
        try { return new JsonObject { [HearthWork.GatheredField] = await gather(work[HearthWork.PullField]?.GetValue<int>() ?? 0, work[HearthWork.CommitField]?.GetValue<string>() ?? "", cancellationToken) }; }
        catch (Exception exception) when (exception is not OperationCanceledException) { return new JsonObject { [HearthWork.FailedField] = exception.Message }; }
    }

    // The status job: which machine, which build and what update it sees, how long since it started, its locks read now, and every job whose
    // last pass failed with why.
    public static JsonObject Status(string machineName, string build, TimeSpan upFor, string locks, string update = "", IEnumerable<JobResult>? lastPass = null) => new()
    {
        ["machine"] = machineName,
        ["build"] = build,
        ["update"] = update,
        ["upFor"] = $"{(int)upFor.TotalDays}d {upFor.Hours}h {upFor.Minutes}m",
        ["locks"] = locks,
        ["backup"] = ServiceState.Backup,
        ["failing"] = new JsonArray((lastPass ?? Enumerable.Empty<JobResult>()).Where(job => !job.Succeeded).Select(job => (JsonNode?)JsonValue.Create($"{job.Name}: {job.Detail}")).ToArray()),
    };
}
