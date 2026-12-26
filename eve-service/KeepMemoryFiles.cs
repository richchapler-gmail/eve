using System.Security.Cryptography;
using System.Text.Json.Nodes;
using maas.Data;

namespace maas.Service;

// The memory files as Hearth holds them, the copy that counts: each by its plain name, in a folder that says what it is, and every earlier version kept.
// decision-the-memory-files-on-hearth-are-the-ones-that-count
public sealed class KeepMemoryFiles(string root, string partsFolder, Func<DateTimeOffset> now)
{
    public const string Memory = "Memory", Book = "Book", Notes = "Notes", EarlierVersions = "Earlier Versions";
    private static readonly string[] FileFolders = [Memory, Book, Notes];
    private static readonly HashSet<string> MemoryNames = new(
        "active awakening boxes budget companies concepts diagnostics dissertation health incoming memories music optimization outgoing passes people pets sessions study tending"
            .Split(' ').Select(subject => subject + ".md"), StringComparer.OrdinalIgnoreCase);
    // A leftover trial file, deleted only while it still holds exactly the trial's words.
    private const string TrialName = "made-up-try.md", TrialSha = "a4ed5b9318a04907bc0a15e218d837a8a086b8e43050247b71a7d96c0f41aa1e";
    private const string Saving = ".saving";

    // Parts wait in the service's own install folder, so that what is under Hearth's folder is only whole files.
    public static KeepMemoryFiles On(string drive, string installFolder) => new(ClosedFolder.RootOn(drive), Path.Combine(installFolder, "parts"), () => DateTimeOffset.UtcNow);

    public static string FolderOf(string name)
        => name.StartsWith("book-", StringComparison.OrdinalIgnoreCase) ? Book : MemoryNames.Contains(name) ? Memory : Notes;

    // Parts that never became a whole file are let go after a day.
    public static readonly TimeSpan PartsKept = TimeSpan.FromDays(1);

    private string At(string folder) => Path.Combine(root, "Eve", folder);
    private string Home(string name) => Path.Combine(At(FolderOf(name)), name);
    private string Versions(string name) => Path.Combine(At(EarlierVersions), name);
    private string Parts(string name) => Path.Combine(partsFolder, name);
    private string? WhyOpen() => FileFolders.Append(EarlierVersions).Select(folder => ClosedFolder.WhyOpen(root, At(folder))).FirstOrDefault(why => why is not null);

    // Puts what stands in the old layout where it belongs; every step is one rename or removal, so a stop halfway is finished by the next run.
    // Returns why something is not as it should be, for the status answer, or null.
    public string? Arrange()
    {
        var left = new List<string>();
        try
        {
            string code = Path.Combine(root, "Code");
            if (ClosedFolder.WhyOpen(root, code) is { } codeOpen)
                left.Add(codeOpen);
            else if (Directory.Exists(code))
            {
                WriteReadme.InCode(code);
                File.Delete(Path.Combine(code, WriteReadme.ReplacedFileName));
            }
            if (WhyOpen() is { } open)
                return open;
            string memory = At(Memory);
            if (!Directory.Exists(memory))
                return left.Count == 0 ? null : string.Join("; ", left);
            MakeFolders();
            foreach (string folder in FileFolders)
                foreach (string unfinished in Directory.GetFiles(At(folder), "*.md.*" + Saving))
                    File.Delete(unfinished);
            string trial = Path.Combine(memory, TrialName);
            if (File.Exists(trial) && ShaOf(File.ReadAllBytes(trial)) == TrialSha)
                File.Delete(trial);
            foreach (string path in Directory.GetFiles(memory, "*.md"))
            {
                string name = Path.GetFileName(path);
                if (name != WriteReadme.FileName && FolderOf(name) != Memory)
                    Move(path, Home(name), $"{name} is still in {Memory}", () => File.Move(path, Home(name)), left);
            }
            string old = Path.Combine(memory, "versions"), parts = Path.Combine(memory, "parts");
            if (LeadsAway(old) is { } oldAway)
                left.Add(oldAway);
            else if (Directory.Exists(old))
            {
                foreach (string path in Directory.GetDirectories(old))
                {
                    if (IsLink(path))
                    {
                        left.Add($"The earlier versions of {Path.GetFileName(path)} in {Memory} lead to another place, so they are left alone.");
                        continue;
                    }
                    Move(path, Versions(Path.GetFileName(path)), $"The earlier versions of {Path.GetFileName(path)} are still in {Memory}", () => Directory.Move(path, Versions(Path.GetFileName(path))), left);
                }
                if (!Directory.EnumerateFileSystemEntries(old).Any())
                    Directory.Delete(old);
            }
            if (LeadsAway(parts) is { } partsAway)
                left.Add(partsAway);
            else if (Directory.Exists(parts))
                Directory.Delete(parts, recursive: true);
            WriteReadme.InMemory(memory);
            File.Delete(Path.Combine(memory, WriteReadme.ReplacedFileName));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or FolderIsOpenException)
        {
            left.Add($"Hearth could not arrange its memory folders: {exception.GetType().Name}");
        }
        return left.Count == 0 ? null : string.Join("; ", left);
    }

    // A link here would have the move or the removal reach what it leads to, outside Hearth's folder.
    private string? LeadsAway(string folder)
        => !IsLink(folder) ? ClosedFolder.WhyOpen(root, folder) : $"The folder {Path.GetFileName(folder)} in {Memory} leads to another place, so it is left alone.";

    private static bool IsLink(string path) => new FileInfo(path).LinkTarget is not null || new DirectoryInfo(path).LinkTarget is not null;

    private static void Move(string from, string to, string stays, Action move, List<string> left)
    {
        if (Path.Exists(to))
        {
            left.Add($"{stays}, since one is already where it goes");
            return;
        }
        try { move(); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { left.Add($"{stays}: {exception.GetType().Name}"); }
    }

    private void MakeFolders()
    {
        foreach (string folder in FileFolders.Append(EarlierVersions))
            ClosedFolder.Make(root, At(folder));
    }

    // One of the three jobs, answered; what cannot be done is thrown in words the asker can act on.
    public JsonObject Answer(string job, JsonObject work)
    {
        if (WhyOpen() is { } why)
            throw new FolderIsOpenException(why);
        Arrange();
        return Do(job, work);
    }

    // A file or its versions that could not be moved yet must not be given a second copy where it belongs.
    private void RefuseUnmoved(string name)
    {
        string memory = At(Memory);
        bool file = FolderOf(name) != Memory && !File.Exists(Home(name)) && File.Exists(Path.Combine(memory, name));
        if (file || !Directory.Exists(Versions(name)) && Directory.Exists(Path.Combine(memory, "versions", name)))
            throw new ArgumentException($"{name} is still waiting to be moved on Hearth; ask again shortly, and {HearthWork.GetStatusFunctionName} says why if it stays.");
    }

    private JsonObject Do(string job, JsonObject work) => job switch
    {
        HearthWork.ListMemoryFilesJob => List(),
        HearthWork.ReadMemoryFileJob => Read(MemoryFileRules.Name(work), MemoryFileRules.Text(work, HearthWork.VersionField), MemoryFileRules.Number(work, HearthWork.PartField, 1)),
        HearthWork.WriteMemoryFileJob => Write(MemoryFileRules.Name(work), work[HearthWork.TextField]?.GetValue<string>() ?? "", MemoryFileRules.Number(work, HearthWork.PartField, 1),
            MemoryFileRules.Number(work, HearthWork.PartsField, 1), MemoryFileRules.Sha(work, HearthWork.Sha256Field), MemoryFileRules.Text(work, HearthWork.ReplacesField)),
        _ => throw new ArgumentException($"{job} is no job of the memory files."),
    };

    private JsonObject List()
    {
        var files = new JsonArray();
        var held = FileFolders.Where(folder => Directory.Exists(At(folder)))
            .SelectMany(folder => Directory.GetFiles(At(folder), "*.md").Select(path => (Folder: folder, Path: path, Name: Path.GetFileName(path))))
            .Where(each => MemoryFileRules.IsName(each.Name) && FolderOf(each.Name) == each.Folder)
            .OrderBy(each => each.Name, StringComparer.Ordinal);
        foreach (var (folder, path, name) in held)
        {
            var versions = VersionFiles(name).Select(version => (JsonNode?)JsonValue.Create(Path.GetFileNameWithoutExtension(version))).ToArray();
            files.Add(new JsonObject
            {
                [HearthWork.NameField] = name,
                ["folder"] = folder,
                ["bytes"] = new FileInfo(path).Length,
                [HearthWork.Sha256Field] = ShaOf(File.ReadAllBytes(path)),
                ["savedAt"] = new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero).ToString("yyyy-MM-ddTHH:mm:ssZ"),
                ["earlierVersions"] = new JsonArray(versions.TakeLast(10).ToArray()),
                ["earlierVersionsInAll"] = versions.Length,
            });
        }
        return new JsonObject { ["files"] = files };
    }

    private JsonObject Read(string name, string version, int part)
    {
        RefuseUnmoved(name);
        string path = version.Length == 0 ? Home(name)
            : VersionFiles(name).FirstOrDefault(each => Path.GetFileNameWithoutExtension(each) == version)
                ?? throw new ArgumentException($"{name} has no earlier version named {version}; {HearthWork.ListMemoryFilesFunctionName} names them.");
        if (!File.Exists(path))
            throw new ArgumentException($"Hearth holds no {name}; {HearthWork.ListMemoryFilesFunctionName} names what it holds.");
        byte[] bytes = File.ReadAllBytes(path);
        var parts = MemoryFileRules.Split(MemoryFileRules.Encoding.GetString(bytes), MemoryFileRules.MostCharactersRead);
        if (part > parts.Count)
            throw new ArgumentException($"{name} has {parts.Count} parts and no part {part}.");
        return new JsonObject
        {
            [HearthWork.NameField] = name, [HearthWork.PartField] = part, [HearthWork.PartsField] = parts.Count,
            ["bytes"] = bytes.Length, [HearthWork.Sha256Field] = ShaOf(bytes), [HearthWork.TextField] = parts[part - 1],
        };
    }

    // A file is put in place only whole: every part here, and all of them together the sha256 the writer gave. replaces is the sha256 of the file the writer
    // read, so of two writers the later one is told rather than losing the earlier one's words.
    private JsonObject Write(string name, string text, int part, int parts, string sha, string replaces)
    {
        MemoryFileRules.CheckPart(text, part, parts);
        RefuseUnmoved(name);
        MakeFolders();
        string path = Home(name), standing = File.Exists(path) ? ShaOf(File.ReadAllBytes(path)) : "";
        if (standing == sha)
            return new JsonObject { [HearthWork.NameField] = name, ["saved"] = true, ["unchanged"] = true, [HearthWork.Sha256Field] = sha };
        if (standing != replaces)
            throw new ArgumentException(standing.Length == 0
                ? $"Hearth holds no {name}, so leave {HearthWork.ReplacesField} out to make it."
                : $"{name} is not the file you read: it stands at sha256 {standing}. Read it again, put your change in, and send that as {HearthWork.ReplacesField}.");

        string waiting = Path.Combine(Parts(name), sha);
        ForgetOldParts(name);
        ClosedFolder.Make(partsFolder, waiting);
        File.WriteAllText(Path.Combine(waiting, $"{part}"), text, MemoryFileRules.Encoding);
        int here = Enumerable.Range(1, parts).Count(each => File.Exists(Path.Combine(waiting, $"{each}")));
        if (here < parts)
            return new JsonObject { [HearthWork.NameField] = name, ["saved"] = false, ["partsHere"] = here, [HearthWork.PartsField] = parts };

        byte[] whole = Enumerable.Range(1, parts).SelectMany(each => File.ReadAllBytes(Path.Combine(waiting, $"{each}"))).ToArray();
        if (ShaOf(whole) is var found && found != sha)
        {
            Directory.Delete(waiting, recursive: true);
            throw new ArgumentException($"The {parts} parts together are sha256 {found}, not {sha}, so nothing was saved. Send every part again.");
        }

        // Written beside the file it replaces, so the move is one rename on one volume and the file takes that folder's rights.
        string next = $"{path}.{Guid.NewGuid():N}{Saving}";
        try
        {
            File.WriteAllBytes(next, whole);
            if (standing.Length > 0)
            {
                ClosedFolder.Make(root, Versions(name));
                File.Copy(path, Path.Combine(Versions(name), $"{now().UtcDateTime:yyyyMMddTHHmmssfff}Z-{standing[..12]}.md"), overwrite: false);
            }
            File.Move(next, path, overwrite: true);
        }
        finally { File.Delete(next); }
        WriteReadme.InMemory(At(Memory));
        Directory.Delete(waiting, recursive: true);
        return new JsonObject { [HearthWork.NameField] = name, ["saved"] = true, ["bytes"] = whole.Length, [HearthWork.Sha256Field] = sha, ["earlierVersionsInAll"] = VersionFiles(name).Count };
    }

    // A link among the versions is never read, since it would hand out a file from outside Hearth's folder as an earlier version.
    private List<string> VersionFiles(string name)
        => Directory.Exists(Versions(name)) && !IsLink(Versions(name)) ? Directory.GetFiles(Versions(name), "*.md").Where(path => !IsLink(path)).Order(StringComparer.Ordinal).ToList() : [];

    private void ForgetOldParts(string name)
    {
        if (!Directory.Exists(Parts(name)))
            return;
        foreach (string left in Directory.GetDirectories(Parts(name)).Where(each => now().UtcDateTime - Directory.GetLastWriteTimeUtc(each) > PartsKept))
            Directory.Delete(left, recursive: true);
    }

    private static string ShaOf(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}
