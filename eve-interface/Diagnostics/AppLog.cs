using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using maas.Data;

namespace maas.Diagnostics;

// Narration starts before a sink exists, so attaching a sink replays everything said so far.
public interface IAppLogSink
{
    Task WriteAsync(IReadOnlyList<LogEntry> entries, CancellationToken cancellationToken);

    // Named in the footer when a send fails, so the warning names the sink actually attached.
    string Destination => "the log sink";
}

public sealed class AppLog
{
    private readonly StringBuilder _sb = new();
    private readonly List<LogEntry> _entries = new();
    private readonly List<LogEntry> _pending = new();
    private readonly object _sinkGate = new();
    private readonly SemaphoreSlim _drainGate = new(1, 1);
    private IAppLogSink? _sink;
    private bool _draining;

    public event EventHandler<LogEntry>? EntryAdded;

    // Raised rather than logged: a sink failure logged through the sink would queue a row about the failed write, which fails again.
    public event EventHandler<Exception>? SinkFailed;

    // Raised when a write succeeds after a failure, so a warning about the failure can go when its cause has.
    public event EventHandler? SinkRecovered;

    public int PendingCount { get { lock (_sinkGate) { return _pending.Count; } } }

    // What a health line is built from: see eve-documentation/DECISIONS.md#decision-what-a-log-row-must-and-must-not-say
    // for why silence is not evidence of anything and an unconfirmed write is.
    private DateTimeOffset? _lastConfirmedWrite;
    private DateTimeOffset? _oldestUnconfirmed;

    // When a batch was last confirmed written. Null means none has been owed yet this run, which is
    // the ordinary state: INFO is not written, so a healthy process can owe nothing for hours.
    public DateTimeOffset? LastConfirmedWrite { get { lock (_sinkGate) { return _lastConfirmedWrite; } } }

    // When the oldest line still waiting to be written was queued. Null when nothing is waiting.
    // This, not the clock since the last row, is what says a write was attempted and not confirmed.
    public DateTimeOffset? OldestUnconfirmed { get { lock (_sinkGate) { return _oldestUnconfirmed; } } }

    // The last send failure, kept so a health line can name it after the event has been raised.
    public Exception? LastSinkFailure { get { lock (_sinkGate) { return _lastSinkFailure; } } }

    private Exception? _lastSinkFailure;

    // The one sentence every channel says about its own log sink, built from this instance's facts.
    public LogSinkHealth Health(DateTimeOffset now)
        => LogSinkHealth.Of(
            hasSink: HasSink,
            lastConfirmedWrite: LastConfirmedWrite,
            oldestUnconfirmed: OldestUnconfirmed,
            lastFailure: LastSinkFailure,
            now: now);

    public bool HasSink { get { lock (_sinkGate) { return _sink is not null; } } }

    public string SinkDestination { get { lock (_sinkGate) { return _sink?.Destination ?? "no log sink"; } } }

    // Which component is narrating, stamped on every line this instance writes.
    // Settable rather than constructor-injected because narration starts before anything has decided what this process is.
    public string Component { get; set; } = maas.Data.LogTypes.Windows;

    // What a line came from, as a turn's Source names it: this computer's name on the desktop, a service's own name on a server.
    // Static because it is the process's identity; a request or a call that names its own source overrides it through From.
    public static string HostSource { get; set; } = Environment.MachineName;

    private static readonly AsyncLocal<string?> _source = new();

    // A blank source leaves the one in force, so a request that names none is still filed under whoever is answering it.
    public static IDisposable From(string? source) => new SourceScope(source);

    public static string CurrentSource => _source.Value ?? HostSource;

    private sealed class SourceScope : IDisposable
    {
        private readonly string? _previous;

        public SourceScope(string? source)
        {
            _previous = _source.Value;
            if (!string.IsNullOrWhiteSpace(source))
                _source.Value = source.Trim();
        }

        public void Dispose() => _source.Value = _previous;
    }

    // Ambient rather than passed, and AsyncLocal because two turns can be in flight at once and a field would stamp one with the other's id.
    private static readonly AsyncLocal<(string Channel, string TurnId)> _turn = new();

    // Disposing restores the previous ambient value, so a nested scope does not clear the outer turn when it ends.
    public static IDisposable Turn(string channel, string turnId) => new TurnScope(channel, turnId);

    private sealed class TurnScope : IDisposable
    {
        private readonly (string Channel, string TurnId) _previous;

        public TurnScope(string channel, string turnId)
        {
            _previous = _turn.Value;
            _turn.Value = (channel ?? string.Empty, turnId ?? string.Empty);
        }

        public void Dispose() => _turn.Value = _previous;
    }

    // A scope rather than an edit at every call site: what makes deploy and probe lines theirs is where they are logged from.
    // The explicit overload still wins, because a line relayed verbatim from a function keeps that function's Type.
    private static readonly AsyncLocal<string?> _as = new();

    public static IDisposable As(string type) => new ComponentScope(type);

    private sealed class ComponentScope : IDisposable
    {
        private readonly string? _previous;

        public ComponentScope(string type)
        {
            _previous = _as.Value;
            _as.Value = string.IsNullOrWhiteSpace(type) ? null : type;
        }

        public void Dispose() => _as.Value = _previous;
    }

    // Info always reaches the screen and the in-memory buffer; whether it reaches the Logs table depends on
    // who is speaking (LogLevels.NarratedTypes). See Append.
    public void Info(string message) => Append(LogLevels.Info, message, _as.Value ?? Component);

    // Something needs the owner, but nothing failed.
    public void Warn(string message) => Append(LogLevels.Warn, message, _as.Value ?? Component);
    public void Error(string message) => Append(LogLevels.Error, message, _as.Value ?? Component);

    // For lines that are not this component's own voice: a deploy step, a probe, or a line relayed verbatim from a function.
    public void Info(string message, string type) => Append(LogLevels.Info, message, type);
    public void Warn(string message, string type) => Append(LogLevels.Warn, message, type);
    public void Error(string message, string type) => Append(LogLevels.Error, message, type);

    // Batched rather than one row per sentence. Narration arrives in bursts - a deploy step emits
    // dozens of lines in a second - and a command per line would be a round trip per line.
    public const int MaxBatch = 100;

    public void StreamTo(IAppLogSink sink)
    {
        lock (_sinkGate)
        {
            _sink = sink;
        }

        Kick();
    }

    private void Append(string level, string message, string type)
    {
        var turn = _turn.Value;
        var entry = new LogEntry(
            DateTimeOffset.UtcNow,
            Guid.NewGuid().ToString("N"),
            level,
            message,
            string.IsNullOrWhiteSpace(type) ? Component : type,
            Activity: string.Empty,
            Outcome: string.Empty,
            Channel: turn.Channel ?? string.Empty,
            TurnId: turn.TurnId ?? string.Empty,
            Source: CurrentSource);
        var line = entry.ToString();
        lock (_sb)
        {
            _entries.Add(entry);
            _sb.AppendLine("------------------------------------------------------------");
            _sb.AppendLine(line);
        }

        // The one seam where INFO stops, so the rule is not respelled at every call site; the narrated types are
        // written because their narration is the only durable record of a run. See LogLevels.NarratedTypes.
        if (LogLevels.IsWritten(level, entry.Type))
        {
            lock (_sinkGate)
            {
                _pending.Add(entry);
                _oldestUnconfirmed ??= entry.Timestamp;
            }
        }

        EntryAdded?.Invoke(this, entry);
        Kick();
    }

    // Fire and forget, because narration must never be something the UI thread waits on: a slow
    // sink should make the Logs tab late, not hang the app.
    private void Kick()
    {
        lock (_sinkGate)
        {
            if (_sink is null || _draining || _pending.Count == 0)
                return;

            _draining = true;
        }

        _ = Task.Run(() => DrainAsync(CancellationToken.None));
    }

    // Left pending on failure and not retried in a loop; the next line logged kicks the drain again.
    // One drain at a time is enforced by a semaphore, because the _draining flag cannot stop a caller awaiting this method directly.
    public async Task DrainAsync(CancellationToken cancellationToken = default)
    {
        await _drainGate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            while (true)
            {
                IAppLogSink? sink;
                List<LogEntry> batch;

                lock (_sinkGate)
                {
                    sink = _sink;

                    if (sink is null || _pending.Count == 0)
                        return;

                    batch = _pending.GetRange(0, Math.Min(MaxBatch, _pending.Count));
                }

                try
                {
                    await sink.WriteAsync(batch, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    lock (_sinkGate)
                    {
                        _lastSinkFailure = ex;
                    }

                    SinkFailed?.Invoke(this, ex);
                    return;
                }

                bool recovered;
                lock (_sinkGate)
                {
                    recovered = _lastSinkFailure is not null;
                    _pending.RemoveRange(0, Math.Min(batch.Count, _pending.Count));

                    // Confirmed means the sink returned without throwing, which is the only
                    // confirmation there is; the row's arrival in the table is read, not pushed.
                    _lastConfirmedWrite = DateTimeOffset.Now;
                    _lastSinkFailure = null;
                    _oldestUnconfirmed = _pending.Count == 0 ? null : _pending[0].Timestamp;
                }

                if (recovered)
                    SinkRecovered?.Invoke(this, EventArgs.Empty);
            }
        }
        finally
        {
            lock (_sinkGate)
            {
                _draining = false;
            }

            _drainGate.Release();
        }
    }

    public IReadOnlyList<LogEntry> GetEntries()
    {
        lock (_sb)
        {
            return _entries.ToArray();
        }
    }

    public override string ToString()
    {
        lock (_sb)
        {
            return _sb.ToString();
        }
    }
}

// Type is on the record so one tab can show every kind of row; Activity is what orders the details of one run.
public sealed record LogEntry(
    DateTimeOffset Timestamp,
    string LogId,
    string Level,
    string Message,
    string Type = maas.Data.LogTypes.Windows,
    string Activity = "",
    string Outcome = "",
    // Empty on a line that belongs to no turn, which is a statement rather than an absence; a guessed TurnId would misfile the line.
    string Channel = "",
    string TurnId = "",
    // The row's per-Type payload as the table holds it: raw JSON, formatted only where it is shown.
    // Empty means the row carried none, which for a narration line is the truth rather than a gap.
    string Detail = "",
    // What wrote the line, as AppLog.CurrentSource named it; empty on rows written before Logs had the column.
    string Source = "")
{
    public override string ToString() => $"[{Timestamp:O}] {Level} {Message}";
}
