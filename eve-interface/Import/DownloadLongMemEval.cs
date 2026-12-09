using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

using maas.Deploy;

namespace maas.Import;

// What Hugging Face serves for one LongMemEval file: the commit it names and the size of the file behind its redirect.
public sealed record LongMemEvalServed(string? Revision, long? Bytes);

// One benchmark set's file, downloaded from Hugging Face, or LoCoMo's from GitHub, into the chosen folder with a record of the revision it was served at.
// It downloads only when the copy there is not the one served now. eve-documentation/DECISIONS.md#decision-longmemeval-is-downloaded-and-imported-at-the-top-of-questions
public static class DownloadLongMemEval
{
    private static readonly TimeSpan HeaderTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ProgressEvery = TimeSpan.FromSeconds(30);

    // Read without following the redirect to the file store, where the commit and the stored size are named.
    public static async Task<LongMemEvalServed> ReadServedAsync(LongMemEvalFlavor flavor, CancellationToken cancellationToken)
    {
        // BEAM is read at a fixed commit, which is its revision; it has no one file to ask the size of.
        if (flavor.Benchmark == BEAMConversion.Benchmark)
            return new LongMemEvalServed(BEAMConversion.Commit, null);

        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
        using var client = new HttpClient(handler) { Timeout = HeaderTimeout };
        string url = LongMemEvalPublication.FileUrl(flavor);
        using var request = new HttpRequestMessage(HttpMethod.Head, url);
        using var response = await client.SendAsync(request, cancellationToken);
        ThrowUnlessServed(response, url);

        string? revision = Header(response, "X-Repo-Commit") ?? response.Headers.ETag?.Tag?.Trim('"');
        long? bytes = long.TryParse(Header(response, "X-Linked-Size"), out long linked) ? linked
            : response.IsSuccessStatusCode ? response.Content.Headers.ContentLength
            : null;
        return new LongMemEvalServed(revision, bytes);
    }

    // The record of the copy in the folder, whether it was fetched now or was already current.
    public static async Task<(LongMemEvalLocalFile Record, bool Downloaded)> RunAsync(LongMemEvalFlavor flavor, string folder, IDeployStepLog log, CancellationToken cancellationToken)
    {
        string path = LongMemEvalLocalFiles.FilePath(folder, flavor);
        string partial = path + ".partial";
        try
        {
            log.Step($"Reading which revision of {flavor.FileName} its source serves");
            var served = await ReadServedAsync(flavor, cancellationToken);
            log.Detail($"{flavor.Name}: revision {served.Revision ?? "(not named)"}, {(served.Bytes is > 0 ? $"{served.Bytes:N0} bytes" : "size not named")}");

            var record = LongMemEvalLocalFiles.ReadRecordFrom(path);
            long? bytes = File.Exists(path) ? new FileInfo(path).Length : null;
            string? reason = LongMemEvalLocalFiles.DownloadNeeded(served.Revision, served.Bytes, record, bytes);
            if (reason is null && (flavor.CompanionUrl is null || File.Exists(BenchmarkConversion.CompanionPath(flavor, path))))
            {
                log.Success($"{path} is already revision {record!.Revision}, {record.Questions} questions; not downloaded again.");
                return (record, false);
            }
            reason ??= $"its second file, {flavor.CompanionFileName}, is not in the folder";

            log.Detail($"Downloading because {reason}");
            Directory.CreateDirectory(folder);
            long written = await FetchAsync(flavor, partial, served.Bytes, log, cancellationToken);
            if (served.Bytes is > 0 && written != served.Bytes)
                throw new InvalidDataException($"{flavor.FileName} arrived as {written:N0} bytes, and Hugging Face said {served.Bytes:N0}.");

            if (flavor.CompanionUrl is { } companion)
            {
                log.Detail($"Downloading its second file, {flavor.CompanionFileName}");
                using var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
                await using var source = await client.GetStreamAsync(companion, cancellationToken);
                await using var target = File.Create(BenchmarkConversion.CompanionPath(flavor, path));
                await source.CopyToAsync(target, cancellationToken);
            }

            log.Detail($"Counting the questions in {flavor.FileName}");
            // A converted set's count is its questions after the rewrite, which is what the import loads and checks against.
            // A set read through Data Explorer is counted on import, and its record says 0 until then.
            int questions;
            int? counted = flavor.IsConverted ? await BenchmarkConversion.CountAsync(flavor, partial, cancellationToken) : null;
            if (flavor.IsConverted && counted is null)
                questions = 0;
            else if (counted is { } converted)
                questions = converted;
            else
                await using (var read = File.OpenRead(partial))
                    questions = await LongMemEvalLocalFiles.CountQuestionsAsync(read, cancellationToken);
            if (questions <= 0 && !(flavor.IsConverted && counted is null))
                throw new InvalidDataException($"{flavor.FileName} holds no questions.");

            File.Move(partial, path, overwrite: true);
            var kept = new LongMemEvalLocalFile(served.Revision ?? "unknown", written, questions, DateTimeOffset.UtcNow);
            await File.WriteAllTextAsync(LongMemEvalLocalFiles.RecordPath(path), LongMemEvalLocalFiles.WriteRecord(kept), cancellationToken);

            log.Success($"{flavor.Name}: {questions} questions, {written:N0} bytes, revision {kept.Revision}, in {path}");
            return (kept, true);
        }
        finally
        {
            TryDelete(partial);
        }
    }

    // A scale's conversations, each its chat and its questions as the repository serves them, gathered into one array in conversation order.
    private static async Task<long> FetchBEAMAsync(LongMemEvalFlavor flavor, string partial, IDeployStepLog log, CancellationToken cancellationToken)
    {
        string scale = BEAMConversion.Scales[flavor.Id];
        int count = BEAMConversion.Conversations[scale];
        using var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        await using (var target = File.Create(partial))
        await using (var writer = new System.Text.Json.Utf8JsonWriter(target))
        {
            writer.WriteStartArray();
            for (int conversation = 1; conversation <= count; conversation++)
            {
                log.Detail($"{flavor.Title}: conversation {conversation} of {count}");
                string chat = await client.GetStringAsync(BEAMConversion.FileUrl(scale, conversation, BEAMConversion.ChatFile), cancellationToken);
                string questions = await client.GetStringAsync(BEAMConversion.FileUrl(scale, conversation, BEAMConversion.QuestionsFile), cancellationToken);
                writer.WriteStartObject();
                writer.WriteNumber("conversation", conversation);
                writer.WritePropertyName("chat");
                writer.WriteRawValue(chat);
                writer.WritePropertyName("probing_questions");
                writer.WriteRawValue(questions);
                writer.WriteEndObject();
                await writer.FlushAsync(cancellationToken);
            }
            writer.WriteEndArray();
        }
        return new FileInfo(partial).Length;
    }

    // Written to a partial file first, so an interrupted download never stands where a finished one is expected.
    private static async Task<long> FetchAsync(LongMemEvalFlavor flavor, string partial, long? expected, IDeployStepLog log, CancellationToken cancellationToken)
    {
        if (flavor.Benchmark == BEAMConversion.Benchmark)
            return await FetchBEAMAsync(flavor, partial, log, cancellationToken);

        using var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        string url = LongMemEvalPublication.FileUrl(flavor);
        using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        ThrowUnlessServed(response, url);
        response.EnsureSuccessStatusCode();

        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var target = File.Create(partial);
        byte[] buffer = new byte[1 << 20];
        long written = 0;
        var clock = Stopwatch.StartNew();
        var lastReported = TimeSpan.Zero;

        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
        {
            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            written += read;
            if (clock.Elapsed - lastReported >= ProgressEvery)
            {
                lastReported = clock.Elapsed;
                string share = expected is > 0 ? $" of {expected:N0} ({100.0 * written / expected.Value:0}%)" : string.Empty;
                log.Detail($"{flavor.FileName}: {written:N0} bytes{share} after {clock.Elapsed.TotalMinutes:0.0} min");
            }
        }

        log.Detail($"{flavor.FileName}: {written:N0} bytes in {clock.Elapsed.TotalMinutes:0.0} min");
        return written;
    }

    private static void ThrowUnlessServed(HttpResponseMessage response, string url)
    {
        if (response.IsSuccessStatusCode || (int)response.StatusCode is >= 300 and < 400)
            return;

        throw new InvalidOperationException(response.StatusCode switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                $"Hugging Face refused {url} ({(int)response.StatusCode}). The dataset may require its terms to be accepted at {LongMemEvalPublication.SourcePage} while signed in; MaaS sends no Hugging Face token.",
            HttpStatusCode.NotFound => $"Hugging Face has no file at {url} (404); the release may have renamed it.",
            _ => $"Hugging Face answered {(int)response.StatusCode} for {url}."
        });
    }

    private static string? Header(HttpResponseMessage response, string name)
        => response.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
