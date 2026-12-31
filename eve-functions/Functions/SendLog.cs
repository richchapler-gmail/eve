using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// MCP tool: send_log, one line in Logs about what a run is doing as it does it, whatever model it runs on, so it is seen at work and a silent one is known.
// The line goes through the records hub, as every Logs write does. decision-a-run-says-what-it-does-in-logs
public sealed class SendLog
{
    public const int MostMessage = 2_000;
    public const int MostRun = 60;
    // A run logs a line a step, and none takes two hundred steps an hour, so more is a loop; counted in this process alone, which is enough to end one.
    public const int MostAnHour = 240;

    private readonly Func<LogCapture, CancellationToken, Task> _write;
    private readonly Func<DateTimeOffset> _now;
    private readonly Queue<DateTimeOffset> _written = new();

    public SendLog(Func<LogCapture, CancellationToken, Task> write, Func<DateTimeOffset>? now = null)
    {
        _write = write ?? throw new ArgumentNullException(nameof(write));
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    public async Task<JsonNode?> RunAsync(JsonObject body, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);
        string run = Text(body, "run"), message = Text(body, "message"), level = Text(body, "level").ToUpperInvariant(), item = Text(body, "itemId");
        if (run.Length is 0 or > MostRun || run.Any(char.IsControl))
            return Refused($"run is the name of what is running, such as Scheduled Eve, on one line of at most {MostRun} characters.");
        if (message.Length == 0)
            return Refused("message says what is happening, in one plain sentence.");
        if (level.Length > 0 && !Levels.Contains(level, StringComparer.Ordinal))
            return Refused($"level is one of {string.Join(", ", Levels)}.");
        if (!MayWrite())
            return Refused($"{MostAnHour} lines were written in the last hour, which is a loop and not a run; stop and find out why.");
        // The item is in the message, where a search of Logs finds it and release_quiet_work reads it as a sign of life.
        string about = item.Length == 0 || message.Contains(item, StringComparison.Ordinal) ? "" : $" ({JsonKinds.Truncate(item, MostRun)})";
        var row = new LogCapture(Guid.NewGuid().ToString("N"), _now(), LogTypes.Run, run, string.Empty, level.Length == 0 ? LogLevels.Info : level, string.Empty, string.Empty,
            JsonKinds.Truncate(message, MostMessage) + about, string.Empty, 0, string.Empty, string.Empty, "eve-functions");
        await _write(row, cancellationToken).ConfigureAwait(false);
        return new JsonObject { ["logged"] = true, ["logId"] = row.LogId };
    }

    private bool MayWrite()
    {
        lock (_written)
        {
            while (_written.TryPeek(out var first) && _now() - first >= TimeSpan.FromHours(1))
                _written.Dequeue();
            if (_written.Count >= MostAnHour)
                return false;
            _written.Enqueue(_now());
            return true;
        }
    }

    public static IReadOnlyList<string> Levels { get; } = [LogLevels.Info, LogLevels.Warn, LogLevels.Error];

    private static JsonObject Refused(string why) => new() { ["logged"] = false, ["message"] = "Not logged: " + why };

    private static string Text(JsonObject body, string name) => body[name]?.ToString().Trim() ?? "";
}
