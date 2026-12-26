namespace maas.Service;

// A few plain lines for whoever opens one of Hearth's folders: what is in it, which copy counts and where the backup is.
// decision-every-shelf-on-hearth-says-its-master-its-live-copy-and-its-backup
public static class WriteReadme
{
    public const string FileName = "README.md";
    // The file README.md took the place of, removed wherever it still stands.
    public const string ReplacedFileName = "About This Shelf.txt";

    public static void InMemory(string folder) => Write(folder,
        "The memory files, one for each subject.",
        "The book is in Book, other notes are in Notes and older copies are in Earlier Versions, all beside this folder.",
        "These copies, on Hearth, are the ones that count.",
        "There is no backup yet.");

    public static void InCode(string folder) => Write(folder,
        "Code, one folder for each repository, with its whole history. Nobody works in here.",
        "This copy, on Hearth, is the one that counts; the work is done on GitHub.",
        "There is no backup yet.");

    public static void InBackup(string folder) => Write(folder,
        "The home backup of eve's memory, every file locked. Hearth cannot open any of it; only the owner's key does.",
        "The live copy is in Azure and counts while it is there; this is the copy to restore from.",
        "To restore, copy this whole folder away and follow tools/hearth/README.md in eve's repository.");

    // Left alone when it already says this, so arranging the folders twice changes nothing.
    private static void Write(string folder, params string[] lines)
    {
        string path = Path.Combine(folder, FileName), text = string.Join("\n\n", lines) + "\n";
        if (!File.Exists(path) || File.ReadAllText(path) != text)
            File.WriteAllText(path, text);
    }
}
