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

// The key a night's list is signed and checked with, over the SHA-256 of the list's text.
public interface IBackupListKey
{
    Task<byte[]> SignAsync(byte[] digest, CancellationToken cancellationToken);

    Task<bool> VerifyAsync(byte[] digest, byte[] signature, CancellationToken cancellationToken);
}

// The one text of a night's list, so the same files always sign the same, and openssl can check the signature over the text as it is.
public static class BackupList
{
    // UTF-8, lines ended by a line feed alone: the title, the night, the count, then each file by name as hash, size and name between tabs.
    public static string Text(DateOnly night, IReadOnlyCollection<BackupFile> files)
    {
        var text = new StringBuilder()
            .Append("eve backup list 1\n")
            .Append("night ").Append(night.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append('\n')
            .Append("files ").Append(files.Count.ToString(CultureInfo.InvariantCulture)).Append('\n');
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
        return text.ToString();
    }

    private static byte[] Digest(string text) => SHA256.HashData(Encoding.UTF8.GetBytes(text));

    public static Task<byte[]> SignAsync(IBackupListKey key, string text, CancellationToken cancellationToken)
        => key.SignAsync(Digest(text), cancellationToken);

    public static Task<bool> CheckAsync(IBackupListKey key, string text, byte[] signature, CancellationToken cancellationToken)
        => key.VerifyAsync(Digest(text), signature, cancellationToken);
}
