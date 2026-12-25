using System.Globalization;

namespace maas.Service;

// The label on a shelf of Hearth's: what is on it, which copy is the one that counts, where the live one and the backup are, and when it was last kept.
// decision-every-shelf-on-hearth-says-its-master-its-live-copy-and-its-backup
public static class ShelfLabel
{
    public const string FileName = "About This Shelf.txt";

    public static void Write(string shelf, string holds, string master, string live, string backup, DateTimeOffset kept)
        => File.WriteAllLines(Path.Combine(shelf, FileName),
            [$"Holds: {holds}", $"Master: {master}", $"Live copy: {live}", $"Backup: {backup}", $"Last kept: {kept.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} UTC"]);
}
