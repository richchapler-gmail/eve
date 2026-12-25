using System.Diagnostics;
using System.Globalization;

namespace maas.Service;

// eve's own repository on Hearth's shelf, every branch and tag of it, kept even when GitHub loses one: nothing is pruned, and where a branch was
// rewritten or a tag moved, its old end is kept under a name of its own. Nobody works in it. decision-every-shelf-on-hearth-says-its-master-its-live-copy-and-its-backup
public sealed class KeepCode(string root, string shelf, string name, string source, Func<DateTimeOffset> now, Func<string?>? held = null) : IServiceJob
{
    // A pass comes every five minutes, and an hour's work is little enough to be behind by.
    public static readonly TimeSpan Every = TimeSpan.FromHours(1);
    public static readonly TimeSpan MostTime = TimeSpan.FromMinutes(20);
    public const string Replaced = "refs/replaced/";
    private const string Arriving = "refs/arriving/", Tags = "tags";
    private static readonly string[] Kinds = ["heads", Tags];

    private DateTimeOffset _next = DateTimeOffset.MinValue;

    public static KeepCode Of(string repository, string drive, Func<string?>? held)
        => new(ClosedFolder.RootOn(drive), Path.Combine(ClosedFolder.RootOn(drive), "Code"), repository.Split('/')[^1], $"https://github.com/{repository}.git", () => DateTimeOffset.UtcNow, held);

    public string Name => DeviceJobs.KeepCode;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        if (now() < _next || held?.Invoke() is not null)
            return;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stop.CancelAfter(MostTime);
        string kept = Path.Combine(shelf, name);
        try
        {
            // Every pass, before git runs in it: git runs what a repository's hooks folder holds, as this service's account.
            ClosedFolder.Make(root, kept);
            if (!File.Exists(Path.Combine(kept, "HEAD")))
                await GitAsync(["init", "--bare", "--quiet", "--initial-branch=main"], kept, stop.Token);
            // What a pass cut short had fetched is put away first, since GitHub may have dropped it since.
            await PutAwayAsync(kept, stop.Token);
            await GitAsync(["fetch", "--quiet", "--no-tags", "--no-write-fetch-head", source, .. Kinds.Select(kind => $"+refs/{kind}/*:{Arriving}{kind}/*")], kept, stop.Token);
            await PutAwayAsync(kept, stop.Token);
            ShelfLabel.Write(shelf, "Code, one folder a repository, each with its whole history. Nobody works in here.", "Hearth", "GitHub, where the work is done", "none yet", now());
            _next = now() + Every;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException($"keeping {name} took over {MostTime.TotalMinutes:0} minutes");
        }
    }

    // Each branch and tag that arrived, put in its place. The old end goes under a name of its own before anything is written over it: a rewritten branch's, a
    // moved tag's, and that of a name now in the way, since git cannot hold both a and a/b.
    private async Task PutAwayAsync(string kept, CancellationToken cancellationToken)
    {
        string stamp = now().UtcDateTime.ToString("yyyyMMddTHHmmssZ", CultureInfo.InvariantCulture);
        foreach (string kind in Kinds)
        {
            var held = await RefsAsync(kept, $"refs/{kind}/", cancellationToken);
            Task SetAsideAsync(string named) => GitAsync(["update-ref", $"{Replaced}{kind}/{named}/{stamp}-{held[named][..12]}", held[named]], kept, cancellationToken);
            foreach (var (named, arriving) in await RefsAsync(kept, $"{Arriving}{kind}/", cancellationToken))
            {
                foreach (string clash in held.Keys.Where(each => each.StartsWith(named + "/", StringComparison.Ordinal) || named.StartsWith(each + "/", StringComparison.Ordinal)).ToList())
                {
                    await SetAsideAsync(clash);
                    await GitAsync(["update-ref", "-d", $"refs/{kind}/{clash}"], kept, cancellationToken);
                    held.Remove(clash);
                }
                held.TryGetValue(named, out string? old);
                if (old is not null && old != arriving && (kind == Tags || !await IsAncestorAsync(old, arriving, kept, cancellationToken)))
                    await SetAsideAsync(named);
                if (old != arriving)
                    await GitAsync(["update-ref", $"refs/{kind}/{named}", arriving], kept, cancellationToken);
                await GitAsync(["update-ref", "-d", $"{Arriving}{kind}/{named}"], kept, cancellationToken);
            }
        }
    }

    private static async Task<Dictionary<string, string>> RefsAsync(string kept, string under, CancellationToken cancellationToken)
        => (await GitAsync(["for-each-ref", "--format=%(objectname) %(refname)", under], kept, cancellationToken)).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.TrimEnd('\r').Split(' ', 2)).ToDictionary(parts => parts[1][under.Length..], parts => parts[0], StringComparer.Ordinal);

    private static async Task<bool> IsAncestorAsync(string old, string newer, string kept, CancellationToken cancellationToken)
        => (await GitAsync(["merge-base", old, newer], kept, cancellationToken, mayFail: true)).Trim() == old;

    private static async Task<string> GitAsync(IReadOnlyList<string> arguments, string folder, CancellationToken cancellationToken, bool mayFail = false)
    {
        var start = new ProcessStartInfo("git", arguments) { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        // Nobody is there to be asked for a password.
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        using var git = Process.Start(start) ?? throw new InvalidOperationException("git could not be started");
        try
        {
            var error = git.StandardError.ReadToEndAsync(cancellationToken);
            string output = await git.StandardOutput.ReadToEndAsync(cancellationToken);
            await git.WaitForExitAsync(cancellationToken);
            return git.ExitCode == 0 || mayFail ? output : throw new InvalidOperationException($"git {arguments[0]} exited {git.ExitCode}: {(await error).Trim().Split('\n')[^1]}");
        }
        finally
        {
            try { if (!git.HasExited) git.Kill(entireProcessTree: true); }
            catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
    }
}
