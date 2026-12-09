using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using maas.Deploy;

namespace maas.Import;

// The one way a source's file comes down to this machine, for a benchmark set, a lexicon, GeoNames and a contest source alike: into a partial
// file first, so a cut download never stands where a finished one is expected, asking only for the rest after a dropped connection, and saying
// how far it has got every half minute.
public static class FetchFile
{
    // Times a dropped connection or a lost network is tried again before the download fails: the waits double from 5 seconds to a minute and add
    // to about ten minutes, enough to ride out the machine's network going away and coming back; what is already down is kept each time.
    private const int Attempts = 14;

    public static TimeSpan RetryWait(int attempt) => TimeSpan.FromSeconds(Math.Min(60, 5 << Math.Min(attempt - 1, 4)));
    private static readonly TimeSpan ProgressEvery = TimeSpan.FromSeconds(30);

    // The file's bytes once it stands at path. A source with refusals of its own to explain, as Hugging Face's terms, names them in refused.
    public static async Task<long> ToFileAsync(
        HttpClient client,
        string url,
        string path,
        long? expected,
        IDeployStepLog log,
        CancellationToken cancellationToken,
        Action<HttpResponseMessage>? refused = null)
    {
        string name = Path.GetFileName(path);
        string partial = path + ".partial";
        for (int attempt = 1; ; attempt++)
        {
            long have = File.Exists(partial) ? new FileInfo(partial).Length : 0;
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (have > 0)
                request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(have, null);
            try
            {
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                if (have > 0 && response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
                    return Finish(partial, path, name, log);
                refused?.Invoke(response);
                response.EnsureSuccessStatusCode();
                bool resumed = KeepsPartial(have, response.StatusCode);
                long from = resumed ? have : 0;
                long? length = expected ?? (resumed ? response.Content.Headers.ContentRange?.Length : response.Content.Headers.ContentLength);
                await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken))
                await using (var target = new FileStream(partial, resumed ? FileMode.Append : FileMode.Create, FileAccess.Write))
                    await CopyWithProgressAsync(source, target, name, from, length, log, cancellationToken);
                return Finish(partial, path, name, log);
            }
            catch (Exception exception) when (Retries(exception) && attempt < Attempts && !cancellationToken.IsCancellationRequested)
            {
                var wait = RetryWait(attempt);
                log.Detail($"{name}: the connection dropped, {exception.Message.TrimEnd('.')}, trying again in {(int)wait.TotalSeconds}s, try {attempt + 1} of {Attempts}");
                await Task.Delay(wait, cancellationToken);
            }
        }
    }

    // A dropped connection or a server's own failure is tried again; a refusal such as 404 is not, since asking again changes nothing.
    public static bool Retries(Exception exception) => exception switch
    {
        IOException => true,
        HttpRequestException { StatusCode: null } => true,
        HttpRequestException { StatusCode: { } status } => (int)status >= 500,
        _ => false
    };

    // A server that answers a range with 206 sends only the rest, so the partial file is kept; any other answer is the whole file again.
    public static bool KeepsPartial(long have, HttpStatusCode status)
        => have > 0 && status == HttpStatusCode.PartialContent;

    // "perltqa_en_v2.json: 3.2 of 6.5 MB, 49%, elapsed 0:30s", by the status rules.
    public static string ProgressLine(string name, long written, long? length, TimeSpan elapsed)
        => length is > 0
            ? $"{name}: {Megabytes(written)} of {Megabytes(length.Value)} MB, {100 * written / length.Value}%, elapsed {(int)elapsed.TotalMinutes}:{elapsed.Seconds:00}s"
            : $"{name}: {Megabytes(written)} MB, elapsed {(int)elapsed.TotalMinutes}:{elapsed.Seconds:00}s";

    private static string Megabytes(long bytes) => (bytes / (double)(1 << 20)).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);

    private static long Finish(string partial, string path, string name, IDeployStepLog log)
    {
        File.Move(partial, path, overwrite: true);
        long bytes = new FileInfo(path).Length;
        log.Detail($"{name}: {bytes:N0} bytes");
        return bytes;
    }

    private static async Task CopyWithProgressAsync(Stream source, Stream target, string name, long from, long? length, IDeployStepLog log, CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[1 << 20];
        long written = from;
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
                log.Detail(ProgressLine(name, written, length, clock.Elapsed));
            }
        }
    }
}
