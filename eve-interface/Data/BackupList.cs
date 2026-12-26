using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace maas.Data;

// One file of a night's backup: its name, its bytes and the SHA-256 of them as hex.
public sealed record BackupFile(string Name, long Size, string Sha256);

// One row that was erased, by id and time and never a word of it, so a restore of an older night can leave it out.
public sealed record BackupErased(string Id, DateTimeOffset At);

// A night's list read back from its text: the night, the thumbprint of the certificate its files are locked to, the files and what was erased.
public sealed record BackupNight(DateOnly Night, string? Certificate, IReadOnlyList<BackupFile> Files, IReadOnlyList<BackupErased> Erased);

// The key a night's list is signed and checked with, over the SHA-256 of the list's text.
public interface IBackupListKey
{
    Task<byte[]> SignAsync(byte[] digest, CancellationToken cancellationToken);

    Task<bool> VerifyAsync(byte[] digest, byte[] signature, CancellationToken cancellationToken);

    // The public half as PEM, which openssl reads.
    Task<string> PublicKeyAsync(CancellationToken cancellationToken);
}

// The one text of a night's list, so the same files always sign the same, and openssl can check the signature over the text as it is.
public static class BackupList
{
    private const string Title = "eve backup list 1";

    // How much of a file is locked at a time, so Hearth knows how many pieces a signed size makes without being told.
    public const int PieceBytes = 256 * 1024;

    public static int Pieces(long size) => (int)Math.Max(1, (size + PieceBytes - 1) / PieceBytes);

    // The signing key's name in an instance's vault, as the deploy makes it and the function app signs with it.
    public static string SigningKeyName(string prefix) => $"{prefix}-backup-signing-key";

    // UTF-8, lines ended by a line feed alone: the title, the night, the certificate if one is named, the count, each file by name as hash, size
    // and name between tabs, then, if any, the count erased and each as time and id.
    public static string Text(DateOnly night, IReadOnlyCollection<BackupFile> files, string? certificate = null, IReadOnlyCollection<BackupErased>? erased = null)
    {
        var text = new StringBuilder()
            .Append(Title).Append('\n')
            .Append("night ").Append(night.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append('\n');
        if (certificate is not null)
        {
            if (certificate.Length == 0 || !certificate.All(char.IsAsciiHexDigit))
                throw new ArgumentException("A certificate is named by its thumbprint.", nameof(certificate));
            text.Append("certificate ").Append(certificate).Append('\n');
        }
        text.Append("files ").Append(files.Count.ToString(CultureInfo.InvariantCulture)).Append('\n');
        string? last = null;
        foreach (var file in files.OrderBy(file => file.Name, StringComparer.Ordinal))
        {
            // A tab or a line break in a name would let one list read as another.
            if (string.IsNullOrEmpty(file.Name) || file.Name.Any(char.IsControl) || file.Name == last)
                throw new ArgumentException("A backup file needs a name of its own, with no control characters.", nameof(files));
            if (file.Size < 0 || file.Sha256.Length != 64 || !file.Sha256.All(char.IsAsciiHexDigit))
                throw new ArgumentException($"{file.Name} needs a size and a SHA-256.", nameof(files));
            text.Append(file.Sha256.ToLowerInvariant()).Append('\t').Append(file.Size.ToString(CultureInfo.InvariantCulture)).Append('\t').Append(file.Name).Append('\n');
            last = file.Name;
        }
        if (erased is { Count: > 0 })
        {
            text.Append("erased ").Append(erased.Count.ToString(CultureInfo.InvariantCulture)).Append('\n');
            foreach (var row in erased)
            {
                if (string.IsNullOrEmpty(row.Id) || row.Id.Any(char.IsControl))
                    throw new ArgumentException("An erased row needs an id with no control characters.", nameof(erased));
                text.Append(row.At.UtcDateTime.ToString("O", CultureInfo.InvariantCulture)).Append('\t').Append(row.Id).Append('\n');
            }
        }
        return text.ToString();
    }

    // The night a list's text says, or null for any text that Text would not have written exactly, so no list reads two ways.
    public static BackupNight? Read(string text)
    {
        try
        {
            var lines = new Queue<string>(text.Split('\n'));
            if (lines.Dequeue() != Title)
                return null;
            var night = DateOnly.ParseExact(After(lines.Dequeue(), "night "), "yyyy-MM-dd", CultureInfo.InvariantCulture);
            string? certificate = lines.Peek().StartsWith("certificate ", StringComparison.Ordinal) ? After(lines.Dequeue(), "certificate ") : null;
            var files = new List<BackupFile>();
            for (int left = int.Parse(After(lines.Dequeue(), "files "), CultureInfo.InvariantCulture); left > 0; left--)
            {
                string[] parts = lines.Dequeue().Split('\t', 3);
                files.Add(new BackupFile(parts[2], long.Parse(parts[1], CultureInfo.InvariantCulture), parts[0]));
            }
            var erased = new List<BackupErased>();
            if (lines.Peek().StartsWith("erased ", StringComparison.Ordinal))
                for (int left = int.Parse(After(lines.Dequeue(), "erased "), CultureInfo.InvariantCulture); left > 0; left--)
                {
                    string[] parts = lines.Dequeue().Split('\t', 2);
                    erased.Add(new BackupErased(parts[1], DateTimeOffset.Parse(parts[0], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)));
                }
            return Text(night, files, certificate, erased) == text ? new BackupNight(night, certificate, files, erased) : null;
        }
        catch (Exception exception) when (exception is FormatException or OverflowException or InvalidOperationException or IndexOutOfRangeException or ArgumentException)
        {
            return null;
        }

        static string After(string line, string start) => line.StartsWith(start, StringComparison.Ordinal) ? line[start.Length..] : throw new FormatException(start);
    }

    private static byte[] Digest(string text) => SHA256.HashData(Encoding.UTF8.GetBytes(text));

    public static Task<byte[]> SignAsync(IBackupListKey key, string text, CancellationToken cancellationToken)
        => key.SignAsync(Digest(text), cancellationToken);

    public static Task<bool> CheckAsync(IBackupListKey key, string text, byte[] signature, CancellationToken cancellationToken)
        => key.VerifyAsync(Digest(text), signature, cancellationToken);
}
