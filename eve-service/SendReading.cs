namespace maas.Service;

// One reading of the device sent to eve's Logs, Type service, so eve reads it through read_logs without a person at its screen; sent when it
// changes and once a day, since an unchanged reading is not news, and taken no more often than every so long, since some are slow.
public sealed class SendReading(string name, Func<CancellationToken, Task<string>> read, TimeSpan every, Func<string, CancellationToken, Task> send, Func<DateTimeOffset> now) : IServiceJob
{
    private string? _lastMessage;
    private DateTimeOffset? _lastSent;
    private DateTimeOffset? _lastRead;

    public string Name => name;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        if (_lastRead is { } last && now() - last < every)
            return;
        string message = await read(cancellationToken);
        if (IsDue(_lastMessage, message, _lastSent, now()))
        {
            await send(message, cancellationToken);
            _lastMessage = message;
            _lastSent = now();
        }
        _lastRead = now();
    }

    public static bool IsDue(string? lastMessage, string message, DateTimeOffset? lastSent, DateTimeOffset now)
        => lastMessage != message || lastSent is null || now - lastSent.Value >= TimeSpan.FromDays(1);
}
