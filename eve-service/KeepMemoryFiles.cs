using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json.Nodes;
using maas.Data;

namespace maas.Service;

// The memory files as Hearth holds them, the copy that counts: each by its plain name, every earlier version beside it, and none ever deleted here.
// decision-the-memory-files-on-hearth-are-the-ones-that-count
public sealed class KeepMemoryFiles(string folder, Func<DateTimeOffset> now)
{
    // Beneath the one folder everything kept on Hearth is under. decision-hearth-s-files-live-in-one-folder-and-not-a-partition
    public static string FolderOn(string drive) => Path.Combine(drive, "Hearth", "Eve", "Memory");

    // Parts that never became a whole file are let go after a day.
    public static readonly TimeSpan PartsKept = TimeSpan.FromDays(1);

    private string Versions(string name) => Path.Combine(folder, "versions", name);
    private string Parts(string name) => Path.Combine(folder, "parts", name);

    // One of the three jobs, answered; what cannot be done is thrown in words the asker can act on.
    public JsonObject Answer(string job, JsonObject work) => job switch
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
        if (Directory.Exists(folder))
            foreach (string path in Directory.GetFiles(folder, "*.md").Where(path => MemoryFileRules.IsName(Path.GetFileName(path))).Order(StringComparer.Ordinal))
            {
                string name = Path.GetFileName(path);
                var versions = VersionFiles(name).Select(version => (JsonNode?)JsonValue.Create(Path.GetFileNameWithoutExtension(version))).ToArray();
                files.Add(new JsonObject
                {
                    [HearthWork.NameField] = name,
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
        string path = version.Length == 0 ? Path.Combine(folder, name)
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
        MakeFolder();
        string path = Path.Combine(folder, name), standing = File.Exists(path) ? ShaOf(File.ReadAllBytes(path)) : "";
        if (standing == sha)
            return new JsonObject { [HearthWork.NameField] = name, ["saved"] = true, ["unchanged"] = true, [HearthWork.Sha256Field] = sha };
        if (standing != replaces)
            throw new ArgumentException(standing.Length == 0
                ? $"Hearth holds no {name}, so leave {HearthWork.ReplacesField} out to make it."
                : $"{name} is not the file you read: it stands at sha256 {standing}. Read it again, put your change in, and send that as {HearthWork.ReplacesField}.");

        string waiting = Path.Combine(Parts(name), sha);
        ForgetOldParts(name);
        Directory.CreateDirectory(waiting);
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

        string next = Path.Combine(waiting, "whole");
        File.WriteAllBytes(next, whole);
        if (standing.Length > 0)
        {
            Directory.CreateDirectory(Versions(name));
            File.Copy(path, Path.Combine(Versions(name), $"{now().UtcDateTime:yyyyMMddTHHmmssfff}Z-{standing[..12]}.md"), overwrite: false);
        }
        File.Move(next, path, overwrite: true);
        ShelfLabel.Write(folder, "The memory files, each with every earlier version in versions.", "Hearth, this one", "the chats that keep a copy, Claude the first", "none yet", now());
        Directory.Delete(waiting, recursive: true);
        return new JsonObject { [HearthWork.NameField] = name, ["saved"] = true, ["bytes"] = whole.Length, [HearthWork.Sha256Field] = sha, ["earlierVersionsInAll"] = VersionFiles(name).Count };
    }

    private List<string> VersionFiles(string name)
        => Directory.Exists(Versions(name)) ? Directory.GetFiles(Versions(name), "*.md").Order(StringComparer.Ordinal).ToList() : [];

    private void ForgetOldParts(string name)
    {
        if (!Directory.Exists(Parts(name)))
            return;
        foreach (string left in Directory.GetDirectories(Parts(name)).Where(each => now().UtcDateTime - Directory.GetLastWriteTimeUtc(each) > PartsKept))
            Directory.Delete(left, recursive: true);
    }

    // Any account on Hearth can read what stands at the drive's root, and these files are private, so their folder is opened to the service's own
    // account and the machine's administrators alone.
    private void MakeFolder()
    {
        if (Directory.Exists(folder))
            return;
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(folder);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(folder)!);
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        using var own = WindowsIdentity.GetCurrent();
        foreach (var who in new[] { own.User!, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null) })
            security.AddAccessRule(new FileSystemAccessRule(who, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(folder).Create(security);
    }

    private static string ShaOf(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}
