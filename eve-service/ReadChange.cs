using System.Diagnostics;
using System.Formats.Tar;
using System.Text;
using System.Text.RegularExpressions;

namespace maas.Service;

// One pull request's change and the code it leaves, read from a clone Hearth keeps, for GatherChange to pick from. Anybody may open a pull request, so
// its files are only ever read into memory: none is written to this device, built or run.
public sealed class ReadChange(string clone, string source)
{
    // One gathering at most, clone and all, so a slow or enormous one never holds up the next question for Hearth.
    public static readonly TimeSpan MostTime = TimeSpan.FromSeconds(40);
    public const long MostBytesAFile = 2_000_000;
    public const long MostBytes = 20_000_000;
    public const int MostCharactersOfDiff = 8_000_000;
    // One name for whichever change was read last, so the clone keeps none of them.
    private const string Read = "refs/gathered";
    // Outranks a change's own .gitattributes, which could leave a file out of the archive, rewrite its lines, start a filter or hide C# as binary. The
    // forbidding line stays last, since git reads it first and a change may give "diff" a further meaning. `platform-git-archive-obeys-the-attributes-of-the-commit-it-reads`
    private const string Attributes = "*.cs diff\n* -export-ignore -export-subst -filter -ident -working-tree-encoding -text\n";

    // Hearth's own repository, which the asker cannot name.
    public static ReadChange Of(string repository, string installFolder) => new(Path.Combine(installFolder, "changes.git"), $"https://github.com/{repository}.git");

    public async Task<string> GatherAsync(int pull, string commit, CancellationToken cancellationToken)
    {
        if (pull <= 0 || !Regex.IsMatch(commit, "^[0-9a-f]{40}\\z"))
            throw new ArgumentException("A change is named by its number and its whole commit.");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stop.CancelAfter(MostTime);
        try
        {
            if (!Directory.Exists(clone))
                await GitAsync(["init", "--bare", "--quiet", clone], Path.GetDirectoryName(clone)!, stop.Token);
            Directory.CreateDirectory(Path.Combine(clone, "info"));
            await File.WriteAllTextAsync(Path.Combine(clone, "info", "attributes"), Attributes, stop.Token);
            await GitAsync(["fetch", "--quiet", "--no-tags", source, "+refs/heads/main:refs/heads/main", $"+refs/pull/{pull}/head:{Read}"], clone, stop.Token);
            // The commit asked about, and only as part of that pull request, so what is read is what the verdict will name.
            await GitAsync(["merge-base", "--is-ancestor", commit, Read], clone, stop.Token);
            string left = (await GitAsync(["merge-base", "refs/heads/main", commit], clone, stop.Token)).Trim();
            string diff = await GitAsync(["diff", "--no-color", "--no-ext-diff", "--no-textconv", "--no-renames", left, commit], clone, stop.Token);
            return GatherChange.Gather(diff, await FilesAsync(commit, stop.Token), stop: stop.Token).Text;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException($"it took over {MostTime.TotalSeconds:0} seconds");
        }
    }

    // The C# at one commit, from git's own archive as it streams by.
    private async Task<IReadOnlyDictionary<string, string>> FilesAsync(string commit, CancellationToken cancellationToken)
    {
        using var git = Start(["archive", "--format=tar", commit, "--", ":(glob)**/*.cs"], clone);
        try
        {
            var error = git.StandardError.ReadToEndAsync(cancellationToken);
            var files = new Dictionary<string, string>(StringComparer.Ordinal);
            long left = MostBytes;
            await using (var tar = new TarReader(git.StandardOutput.BaseStream, leaveOpen: true))
                while (await tar.GetNextEntryAsync(copyData: false, cancellationToken) is { } entry)
                {
                    if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile) || entry.DataStream is null || entry.Length > MostBytesAFile)
                        continue;
                    if ((left -= entry.Length) < 0)
                        throw new InvalidOperationException($"the code is over {MostBytes / 1_000_000} MB");
                    // Left open, since .NET 8's reader looks at the last entry's stream again before it moves on.
                    using var reader = new StreamReader(entry.DataStream, Encoding.UTF8, leaveOpen: true);
                    files[entry.Name] = await reader.ReadToEndAsync(cancellationToken);
                }
            await git.StandardOutput.BaseStream.CopyToAsync(Stream.Null, cancellationToken);
            await git.WaitForExitAsync(cancellationToken);
            return git.ExitCode == 0 ? files : throw new InvalidOperationException($"git archive exited {git.ExitCode}: {Last(await error)}");
        }
        finally { End(git); }
    }

    private static async Task<string> GitAsync(IReadOnlyList<string> arguments, string folder, CancellationToken cancellationToken)
    {
        using var git = Start(arguments, folder);
        try
        {
            var error = git.StandardError.ReadToEndAsync(cancellationToken);
            var output = new StringBuilder();
            var piece = new char[81_920];
            for (int read; (read = await git.StandardOutput.ReadAsync(piece, cancellationToken)) > 0;)
                if (output.Append(piece, 0, read).Length > MostCharactersOfDiff)
                    throw new InvalidOperationException($"git {arguments[0]} said more than {MostCharactersOfDiff:N0} characters");
            await git.WaitForExitAsync(cancellationToken);
            return git.ExitCode == 0 ? output.ToString() : throw new InvalidOperationException($"git {arguments[0]} exited {git.ExitCode}: {Last(await error)}");
        }
        finally { End(git); }
    }

    private static Process Start(IReadOnlyList<string> arguments, string folder)
    {
        var start = new ProcessStartInfo("git", arguments)
        {
            WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8,
        };
        // Nobody is there to be asked for a password.
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        return Process.Start(start) ?? throw new InvalidOperationException("git could not be started");
    }

    // A git left running past its time would hold the clone's lock against the next one.
    private static void End(Process git)
    {
        try { if (!git.HasExited) git.Kill(entireProcessTree: true); }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    private static string Last(string error) => error.Trim().Split('\n').LastOrDefault() ?? "";
}
