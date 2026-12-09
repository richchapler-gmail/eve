using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace maas.Data;

// A set's instances file read a question at a time and cut into chunks small enough to upload and ingest on their own, so a set of any size is
// loaded a chunk at a time and its questions are playable as each chunk lands.
public static class BenchmarkChunks
{
    // One chunk: its number, the questions it holds, and its instances as a JSON array, the form the set's ingestion reads.
    public sealed record Chunk(int Number, IReadOnlyList<string> QuestionIds, string Json);

    // A question already loaded is skipped, so a stopped import resumes; a chunk closes at maxQuestions or before it would pass maxChars.
    public static async IAsyncEnumerable<Chunk> SplitAsync(Stream instances, IReadOnlySet<string> loaded, int maxQuestions, long maxChars,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var ids = new List<string>();
        var json = new StringBuilder("[");
        int number = 0;
        await foreach (var instance in JsonSerializer.DeserializeAsyncEnumerable<JsonElement>(instances, cancellationToken: cancellationToken))
        {
            string id = instance.ValueKind == JsonValueKind.Object && instance.TryGetProperty("question_id", out var questionId) ? questionId.ToString() : string.Empty;
            if (loaded.Contains(id))
                continue;
            string raw = instance.GetRawText();
            if (ids.Count > 0 && (ids.Count >= maxQuestions || json.Length + raw.Length > maxChars))
            {
                yield return new Chunk(++number, ids.ToArray(), json.Append(']').ToString());
                ids.Clear();
                json.Clear().Append('[');
            }
            if (ids.Count > 0)
                json.Append(',');
            json.Append(raw);
            ids.Add(id);
        }
        if (ids.Count > 0)
            yield return new Chunk(++number, ids.ToArray(), json.Append(']').ToString());
    }
}
