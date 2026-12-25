using System.Diagnostics;
using System.Globalization;

namespace maas.Service;

// eve's own repository on Hearth's shelf, every branch and tag of it, kept even when GitHub loses one: nothing is pruned, and where a branch's history was
// rewritten its old end is kept under a name of its own. Nobody works in it. decision-every-shelf-on-hearth-says-its-master-its-live-copy-and-its-backup
public sealed class KeepCode(string shelf, string name, string source, Func<DateTimeOffset> now, Func<string?>? held = null) : IServiceJob
{
    // A pass comes every five minutes, and an hour's work is little enough to be behind by.
    public static readonly TimeSpan Every = TimeSpan.FromHours(1);
    public static readonly TimeSpan MostTime = TimeSpan.FromMinutes(20);
    public const string Replaced = "refs/replaced/";

    private DateTimeOffset _next = DateTimeOffset.MinValue;

    public static KeepCode Of(string repository, string drive, Func<string?>? held)
        => new(Path.Combine(drive, "Hearth", "Code"), repository.Split('/')[^1], $"https://github.com/{repository}.git", () => DateTimeOffset.UtcNow, held);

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
            if (!File.Exists(Path.Combine(kept, "HEAD")))
            {
                Directory.CreateDirectory(kept);
                await GitAsync(["init", "--bare", "--quiet", "--initial-branch=main"], kept, stop.Token);
            }
            var before = await EndsAsync(kept, stop.Token);
            // The old ends are named before GitHub's are taken, so a fetch cut short loses none.
            string stamp = now().UtcDateTime.ToString("yyyyMMddTHHmmssZ", CultureInfo.InvariantCulture);
            await GitAsync(["fetch", "--quiet", "--no-tags", "--no-write-fetch-head", source, "+refs/heads/*:refs/arriving/*", "+refs/tags/*:refs/tags/*"], kept, stop.Token);
            foreach (var (branch, arriving) in await RefsAsync(kept, "refs/arriving/", stop.Token))
            {
                if (before.TryGetValue(branch, out string? old) && old != arriving && !await IsAncestorAsync(old, arriving, kept, stop.Token))
                    await GitAsync(["update-ref", $"{Replaced}{branch}/{stamp}", old], kept, stop.Token);
                if (old != arriving)
                    await GitAsync(["update-ref", $"refs/heads/{branch}", arriving], kept, stop.Token);
                await GitAsync(["update-ref", "-d", $"refs/arriving/{branch}"], kept, stop.Token);
            }
            ShelfLabel.Write(shelf, "Code, one folder a repository, each with its whole history. Nobody works in here.", "Hearth", "GitHub, where the work is done", "none yet", now());
            _next = now() + Every;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException($"keeping {name} took over {MostTime.TotalMinutes:0} minutes");
        }
    }

    private static Task<IReadOnlyDictionary<string, string>> EndsAsync(string kept, CancellationToken cancellationToken) => RefsAsync(kept, "refs/heads/", cancellationToken);

    private static async Task<IReadOnlyDictionary<string, string>> RefsAsync(string kept, string under, CancellationToken cancellationToken)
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
