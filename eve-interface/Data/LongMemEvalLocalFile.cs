using System;
using System.Collections.Generic;
using System.Buffers;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace maas.Data;

// What a download row recorded beside a LongMemEval file on this machine: the revision it was served at, its size and its question count.
public sealed record LongMemEvalLocalFile(string Revision, long Bytes, int Questions, DateTimeOffset DownloadedAt);

// The LongMemEval files kept on this machine: where they live, the record beside each, and whether the one served now is already here.
// eve-documentation/DECISIONS.md#decision-longmemeval-is-downloaded-and-imported-at-the-top-of-questions
public static class LongMemEvalLocalFiles
{
    // In the temp folder, because Windows redirects a packaged app's AppData\Local writes into the package where nobody finds them, and temp it does not;
    // named for what it holds, every source MaaS downloads: the benchmarks' sets, the lexicons and GeoNames, each under its own name.
    public static string DefaultFolder => Path.Combine(Path.GetTempPath(), "maas-downloads");

    // The default before it was named for everything it holds; moved once to the new name, so nothing already downloaded is fetched again.
    public static string FormerDefaultFolder => Path.Combine(Path.GetTempPath(), "LongMemEval");

    public static string DefaultFolderMovingTheFormer()
    {
        string folder = DefaultFolder;
        try
        {
            if (!Directory.Exists(folder) && Directory.Exists(FormerDefaultFolder))
                Directory.Move(FormerDefaultFolder, folder);
        }
        catch (IOException)
        {
            // A file held open keeps the former folder where it is; the new one starts empty and Download fills it.
        }
        catch (UnauthorizedAccessException)
        {
        }
        return folder;
    }

    public static string FilePath(string folder, LongMemEvalFlavor flavor) => Path.Combine(folder, flavor.FileName);

    // Beside the file rather than inside it, so the benchmark's own file stays byte for byte as it was served.
    // Every file a set's download leaves in the folder: its file and record, and its companion's where it has one.
    public static IReadOnlyList<string> SetFiles(string folder, LongMemEvalFlavor flavor)
    {
        string path = FilePath(folder, flavor);
        var files = new List<string> { path, RecordPath(path) };
        if (flavor.CompanionFileName is { } companion)
        {
            string companionPath = Path.Combine(folder, companion);
            files.Add(companionPath);
            files.Add(RecordPath(companionPath));
        }
        return files;
    }

    public static string RecordPath(string filePath) => Path.ChangeExtension(filePath, ".download.json");

    // Counts the elements of the file's top-level array without holding the file, so an M file of gigabytes is counted in a buffer's worth of memory.
    public static async Task<int> CountQuestionsAsync(Stream stream, CancellationToken cancellationToken)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(1 << 20);
        try
        {
            var state = new JsonReaderState();
            int count = 0, held = 0;
            bool final = false;

            while (!final)
            {
                int read = await stream.ReadAsync(buffer.AsMemory(held, buffer.Length - held), cancellationToken);
                final = read == 0;
                int length = held + read;

                int consumed = CountIn(buffer.AsSpan(0, length), final, ref state, ref count);
                held = length - consumed;

                // A single token larger than the buffer, such as one long turn, needs a bigger buffer to finish.
                if (held == buffer.Length)
                {
                    byte[] larger = ArrayPool<byte>.Shared.Rent(buffer.Length * 2);
                    Array.Copy(buffer, larger, held);
                    ArrayPool<byte>.Shared.Return(buffer);
                    buffer = larger;
                }
                else if (held > 0)
                {
                    Array.Copy(buffer, consumed, buffer, 0, held);
                }
            }

            return count;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static int CountIn(ReadOnlySpan<byte> data, bool final, ref JsonReaderState state, ref int count)
    {
        var reader = new Utf8JsonReader(data, final, state);
        while (reader.Read())
        {
            if (reader.CurrentDepth == 1 && reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
                count++;
            else if (reader.CurrentDepth == 0 && reader.TokenType is JsonTokenType.StartObject)
                throw new InvalidDataException("A LongMemEval file is one array of questions, and this one starts with an object.");
        }
        state = reader.CurrentState;
        return (int)reader.BytesConsumed;
    }
}
