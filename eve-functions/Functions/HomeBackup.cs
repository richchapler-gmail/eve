using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// One file of the export as the store lists it; Stamp changes whenever its bytes do.
public sealed record ExportedFile(string Name, long Size, string Stamp);

// The export container and no other, read as the function app's own identity.
public interface IBackupSource
{
    Task<IReadOnlyList<ExportedFile>> ListAsync(CancellationToken cancellationToken);

    // Null when the file is gone.
    Task<byte[]?> ReadAsync(string name, CancellationToken cancellationToken);
}

// The home backup as Hearth takes it: the night's signed list of the export's files, then each file locked to the owner's public certificate,
// which only the owner's private key opens. Nothing is ever handed out unlocked.
public sealed class HomeBackup
{
    public const string ListFunctionName = "list_backup_files";
    public const string ReadFunctionName = "read_backup_file";
    public const string CertificateSetting = "MAAS_BACKUP_CERTIFICATE";
    public const string GatewaySetting = "MAAS_GATEWAY_PRINCIPAL_ID";
    public const string ReportField = BackupReport.Field;
    // Kept beside what else is kept about Hearth: the list last signed, and what has been erased, a line each of id, tab and time.
    public const string ListRecord = "backup-list";
    public const string ErasedRecord = "backup-erased";
    // Hashes already worked out for a list not yet signed, so reading a large export goes on from where the last call stopped.
    public const string HashRecord = "backup-hashes";
    // Azure's load balancer ends an HTTP request at 230 seconds, so reading stops well short of that and goes on at the next call.
    public static readonly TimeSpan HashingBudget = TimeSpan.FromSeconds(90);
    // Each piece is a locked message of its own, since locking the same bytes twice gives different ones.
    public const int PieceBytes = BackupList.PieceBytes;
    // A file can near a hundred megabytes, and the app has two gigabytes for everything it does.
    private const int ReadsAtOnce = 4;
    private const string Aes256 = "2.16.840.1.101.3.4.1.42";

    private readonly HearthWork _hearth;
    private readonly IHearthWorkStore _store;
    private readonly IBackupSource _export;
    private readonly IBackupListKey _key;
    private readonly Func<string?> _certificate;
    private readonly Func<DateTimeOffset> _now;
    private readonly Func<string?> _gateway;
    private readonly Action<string>? _log;
    private readonly Action<string>? _error;
    private Kept? _checked;
    // The file last read, already found to be what was signed: its pieces are asked for one after another, and a large one is hundreds.
    private OpenFile? _open;
    private readonly HashSet<string> _told = new(StringComparer.Ordinal);

    public HomeBackup(HearthWork hearth, IHearthWorkStore store, IBackupSource export, IBackupListKey key, Func<string?> certificate, Func<string?> gateway, Func<DateTimeOffset> now, Action<string>? log = null, Action<string>? error = null)
    {
        _hearth = hearth;
        _store = store;
        _export = export;
        _key = key;
        _certificate = certificate;
        _gateway = gateway;
        _now = now;
        _log = log;
        _error = error;
    }

    private sealed record OpenFile(BackupFile File, byte[] Content);

    private sealed record Kept(string Record, string Text, byte[] Signature, BackupNight Night, IReadOnlyDictionary<string, string> Stamps);

    // A table's folder of letters, one slash and one file name, so a name can never reach another folder here or on Hearth's disk.
    public static bool IsBackupName(string? name)
        => name?.Split('/') is [var folder, var file]
            && folder.Length > 0 && folder.All(char.IsAsciiLetter)
            && file.Length > 0 && !file.Contains("..", StringComparison.Ordinal) && file[0] != '.' && file[^1] != '.'
            && file.All(letter => char.IsAsciiLetterOrDigit(letter) || letter is '.' or '_' or '-');

    // One piece as CMS enveloped data, AES-256, which openssl cms -decrypt opens with the private key.
    public static byte[] Lock(byte[] content, X509Certificate2 certificate)
    {
        var envelope = new EnvelopedCms(new ContentInfo(content), new AlgorithmIdentifier(new Oid(Aes256)));
        envelope.Encrypt(new CmsRecipient(certificate));
        return envelope.Encode();
    }

    // Null for no setting, and for anything but a public RSA certificate, so nothing is ever locked to a key that cannot be told.
    private X509Certificate2? Certificate()
    {
        if (_certificate() is not { Length: > 0 } text)
            return null;
        try
        {
            var certificate = new X509Certificate2(Convert.FromBase64String(text));
            using var key = certificate.GetRSAPublicKey();
            if (key is not null && !certificate.HasPrivateKey)
                return certificate;
            certificate.Dispose();
            return null;
        }
        catch (Exception exception) when (exception is FormatException or CryptographicException)
        {
            return null;
        }
    }

    // Both routes answer the gateway's own identity alone, and say nothing else to any other caller.
    private JsonObject? Refused(string? principal)
        => CheckCaller.IsIdentity(principal, _gateway(), maas.Providers.FunctionAppRoutes.InvokeRole) ? null
            : new JsonObject { ["message"] = "This answers Hearth's device route alone" };

    private const string NoCertificate = "There is no backup certificate, so no file is given";

    // Private, run by Hearth's service: tonight's list, made and signed on the first call of the day and again when the certificate or what was
    // erased has changed.
    public async Task<JsonNode?> ListAsync(string? principal, JsonObject body, CancellationToken cancellationToken)
    {
        if (Refused(principal) is { } other)
            return other;
        var (refusal, number) = await _hearth.AdmitAsync(body, cancellationToken).ConfigureAwait(false);
        if (refusal is not null)
            return refusal;
        if (body[ReportField] is JsonObject report)
            return WriteReport(report, number);
        using var certificate = Certificate();
        if (certificate is null)
            return Said(NoCertificate, number);

        var erased = await ErasedAsync(cancellationToken).ConfigureAwait(false);
        var night = DateOnly.FromDateTime(_now().UtcDateTime);
        var held = await HeldAsync(cancellationToken).ConfigureAwait(false);
        var leftOut = 0;
        if (held is null || held.Night.Night != night || held.Night.Certificate != certificate.Thumbprint || !held.Night.Erased.SequenceEqual(erased))
        {
            // Nothing yet signs a purge, so a change to what was erased is nobody's word: either way it would alter what a restore brings back.
            if (held is not null && !held.Night.Erased.SequenceEqual(erased))
            {
                _error?.Invoke($"Backup list not signed: {ErasedRecord} is not what the last signed list holds, {held.Night.Erased.Count} then and {erased.Count} now");
                return Said("What was erased has changed with no signed purge, so no list is signed", number);
            }

            var listed = await _export.ListAsync(cancellationToken).ConfigureAwait(false);
            var named = listed.Where(file => IsBackupName(file.Name)).ToList();
            var (hashed, waiting) = await HashAsync(named, held, cancellationToken).ConfigureAwait(false);
            if (waiting > 0)
                return new JsonObject
                {
                    [BackupReport.Reading] = true,
                    ["message"] = $"Still reading the export, {hashed.Count} of {named.Count} files; ask {ListFunctionName} again",
                    [HearthWork.NumberField] = number,
                };
            leftOut = listed.Count - hashed.Count;
            if (hashed.Count == 0)
                return Said("The export holds no file, so no list is signed", number);
            string text = BackupList.Text(night, hashed.Select(each => each.File).ToArray(), certificate.Thumbprint, erased);
            byte[] signature = await BackupList.SignAsync(_key, text, cancellationToken).ConfigureAwait(false);
            if (!await BackupList.CheckAsync(_key, text, signature, cancellationToken).ConfigureAwait(false))
                throw new InvalidOperationException("The night's list does not check against the signing key, so it is not kept.");
            var stamps = new JsonObject();
            foreach (var (file, stamp) in hashed)
                stamps[file.Name] = stamp;
            string record = new JsonObject { ["list"] = text, ["signature"] = Convert.ToBase64String(signature), ["stamps"] = stamps }.ToJsonString();
            await _store.WriteRecordAsync(ListRecord, record, cancellationToken).ConfigureAwait(false);
            held = new Kept(record, text, signature, BackupList.Read(text)!, hashed.ToDictionary(each => each.File.Name, each => each.Stamp, StringComparer.Ordinal));
            _checked = held;
            _log?.Invoke($"Backup list signed: {hashed.Count} files, {hashed.Sum(each => each.File.Size):N0} bytes, {leftOut} left out");

            // Making a list takes long enough for a stop to arrive meanwhile.
            if ((await _hearth.AdmitAsync(body, cancellationToken).ConfigureAwait(false)).Refusal is { } stopped)
                return stopped;
        }

        var answer = new JsonObject
        {
            ["night"] = held.Night.Night.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["count"] = held.Night.Files.Count,
            ["list"] = held.Text,
            ["signature"] = Convert.ToBase64String(held.Signature),
            ["publicKey"] = await _key.PublicKeyAsync(cancellationToken).ConfigureAwait(false),
            ["certificate"] = held.Night.Certificate,
            [HearthWork.NumberField] = number,
        };
        if (leftOut > 0)
            answer["leftOut"] = leftOut;
        return answer;
    }

    // Hearth's line about its night, written in the app's own words from a date, numbers and a known outcome, so nothing Hearth sends is quoted in Logs.
    private JsonObject WriteReport(JsonObject report, string number)
    {
        T? Given<T>(string field) => report[field] is JsonValue value && value.TryGetValue(out T? given) ? given : default;
        string outcome = Given<string>(BackupReport.Outcome) ?? "";
        if (!DateOnly.TryParseExact(Given<string>(BackupReport.Night), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var night)
            || Math.Abs(night.DayNumber - DateOnly.FromDateTime(_now().UtcDateTime).DayNumber) > 2
            || !BackupReport.Said.TryGetValue(outcome, out string? said))
            return Answer(false);
        // Once a night for each outcome, so a caller that repeats itself does not fill Logs.
        lock (_told)
            if (!_told.Add($"{night:yyyy-MM-dd} {outcome} {Given<bool>(BackupReport.NewCertificate)} {Given<long>(BackupReport.Damaged) > 0}"))
                return Answer(true);

        long files = Math.Max(0, Given<long>(BackupReport.Files)), bytes = Math.Max(0, Given<long>(BackupReport.Bytes)), pieces = Math.Max(0, Given<long>(BackupReport.Pieces));
        long without = Math.Max(0, Given<long>(BackupReport.NightsWithout));
        bool newCertificate = Given<bool>(BackupReport.NewCertificate);
        long damaged = Math.Max(0, Given<long>(BackupReport.Damaged));
        string line = string.Format(CultureInfo.InvariantCulture, "Home backup {0:yyyy-MM-dd}: {1}, {2} files, {3:N0} bytes, {4} new pieces", night, said, files, bytes, pieces)
            + (newCertificate ? ", locked to a new certificate" : "")
            + (damaged > 0 ? string.Format(CultureInfo.InvariantCulture, ", damaged pieces {0}", damaged) : "")
            + (without > 0 ? string.Format(CultureInfo.InvariantCulture, ", nights without a whole copy {0}", without) : "");
        if (without >= 2 || newCertificate || damaged > 0 || BackupReport.AlwaysAnError.Contains(outcome))
            _error?.Invoke(line);
        else
            _log?.Invoke(line);
        return Answer(true);

        JsonObject Answer(bool written) => new() { [BackupReport.Written] = written, [HearthWork.NumberField] = number };
    }

    // Private, run by Hearth's service: one locked piece of one file on the signed list.
    public async Task<JsonNode?> ReadAsync(string? principal, JsonObject body, CancellationToken cancellationToken)
    {
        if (Refused(principal) is { } other)
            return other;
        var (refusal, number) = await _hearth.AdmitAsync(body, cancellationToken).ConfigureAwait(false);
        if (refusal is not null)
            return refusal;
        using var certificate = Certificate();
        if (certificate is null)
            return Said(NoCertificate, number);

        string? name = (body[HearthWork.NameField] as JsonValue)?.TryGetValue(out string? given) == true ? given : null;
        if (!IsBackupName(name))
            return Said("That is no backup file's name", number);
        if (await HeldAsync(cancellationToken).ConfigureAwait(false) is not { } held)
            return Said($"No signed list is held; ask {ListFunctionName}", number);
        if (held.Night.Certificate != certificate.Thumbprint)
            return Said($"The certificate has changed since the list was signed; ask {ListFunctionName}", number);
        if (held.Night.Files.FirstOrDefault(each => each.Name == name) is not { } file)
            return Said($"{name} is not on the signed list", number);
        var open = _open;
        if (open?.File != file)
        {
            if (await _export.ReadAsync(file.Name, cancellationToken).ConfigureAwait(false) is not { } read)
                return Said($"{name} is no longer in the export", number);
            if (read.LongLength != file.Size || Hash(read) != file.Sha256)
                return Said($"{name} has changed since the list was signed", number);
            _open = open = new OpenFile(file, read);
        }
        byte[] content = open.Content;

        int pieces = BackupList.Pieces(content.LongLength);
        int piece = (body[HearthWork.PartField] as JsonValue)?.TryGetValue(out int asked) == true ? asked : 1;
        if (piece < 1 || piece > pieces)
            return Said($"{HearthWork.PartField} counts from 1 to {pieces}", number);
        int from = (piece - 1) * PieceBytes;
        byte[] locked = Lock(content.AsSpan(from, Math.Min(PieceBytes, content.Length - from)).ToArray(), certificate);
        return new JsonObject
        {
            [HearthWork.NameField] = file.Name,
            [HearthWork.PartField] = piece,
            [HearthWork.PartsField] = pieces,
            ["size"] = file.Size,
            [HearthWork.Sha256Field] = file.Sha256,
            ["lockedSha256"] = Hash(locked),
            ["content"] = Convert.ToBase64String(locked),
            [HearthWork.NumberField] = number,
        };
    }

    private static JsonObject Said(string message, string number) => new() { ["message"] = message, [HearthWork.NumberField] = number };

    private static string Hash(byte[] content) => Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();

    // A file whose stamp and size are what they were when last read keeps its hash, so only what is new is read, and only until the budget is spent;
    // what was read by then is kept for the next call. Waiting counts the files not reached.
    private async Task<(IReadOnlyList<(BackupFile File, string Stamp)> Hashed, int Waiting)> HashAsync(IReadOnlyList<ExportedFile> listed, Kept? held, CancellationToken cancellationToken)
    {
        var (cached, cache) = await CachedAsync(cancellationToken).ConfigureAwait(false);
        foreach (var file in held?.Night.Files ?? [])
            if (held!.Stamps.GetValueOrDefault(file.Name) is { } stamp)
                cached[file.Name] = (file, stamp);
        var found = new ConcurrentDictionary<string, (BackupFile File, string Stamp)>(StringComparer.Ordinal);
        var until = _now() + HashingBudget;
        int started = 0, waiting = 0;
        using var gate = new SemaphoreSlim(ReadsAtOnce);
        bool whole = false;
        try
        {
            await Task.WhenAll(listed.Select(async file =>
            {
                if (cached.TryGetValue(file.Name, out var before) && before.File.Size == file.Size && before.Stamp == file.Stamp)
                {
                    found[file.Name] = before;
                    return;
                }
                await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    // The first read is always made, so every call gets further than the one before.
                    if (Interlocked.Increment(ref started) > 1 && _now() >= until)
                        Interlocked.Increment(ref waiting);
                    else if (await _export.ReadAsync(file.Name, cancellationToken).ConfigureAwait(false) is { } content)
                        found[file.Name] = (new BackupFile(file.Name, content.LongLength, Hash(content)), file.Stamp);
                }
                finally
                {
                    gate.Release();
                }
            })).ConfigureAwait(false);
            whole = waiting == 0;
        }
        finally
        {
            if (!whole)
            {
                var kept = new JsonObject();
                foreach (var (name, (file, stamp)) in found)
                    kept[name] = new JsonArray(file.Size, stamp, file.Sha256);
                await _store.WriteRecordAsync(HashRecord, kept.ToJsonString(), CancellationToken.None).ConfigureAwait(false);
            }
            else if (cache)
                await _store.DeleteRecordAsync(HashRecord, cancellationToken).ConfigureAwait(false);
        }
        return (listed.Where(file => found.ContainsKey(file.Name)).Select(file => found[file.Name]).ToList(), waiting);
    }

    // What an earlier call read towards a list; a record that cannot be read is only work to do again.
    private async Task<(Dictionary<string, (BackupFile File, string Stamp)> Hashes, bool Kept)> CachedAsync(CancellationToken cancellationToken)
    {
        var hashes = new Dictionary<string, (BackupFile File, string Stamp)>(StringComparer.Ordinal);
        if (await _store.ReadRecordAsync(HashRecord, cancellationToken).ConfigureAwait(false) is not { } record)
            return (hashes, false);
        try
        {
            foreach (var (name, value) in JsonNode.Parse(record)!.AsObject())
                if (value!.AsArray() is [var size, var stamp, var sha] && sha!.GetValue<string>() is { Length: 64 } hash && hash.All(char.IsAsciiHexDigit))
                    hashes[name] = (new BackupFile(name, size!.GetValue<long>(), hash), stamp!.GetValue<string>());
        }
        catch (Exception exception) when (exception is JsonException or FormatException or NullReferenceException or InvalidOperationException)
        {
            hashes.Clear();
        }
        return (hashes, true);
    }

    // The list last signed, only while its signature still checks; one changed where it is kept counts as none.
    private async Task<Kept?> HeldAsync(CancellationToken cancellationToken)
    {
        if (await _store.ReadRecordAsync(ListRecord, cancellationToken).ConfigureAwait(false) is not { } record)
            return null;
        if (_checked is { } known && known.Record == record)
            return known;
        try
        {
            var kept = JsonNode.Parse(record)!;
            string text = kept["list"]!.GetValue<string>();
            byte[] signature = Convert.FromBase64String(kept["signature"]!.GetValue<string>());
            var stamps = kept["stamps"]!.AsObject().ToDictionary(each => each.Key, each => each.Value!.GetValue<string>(), StringComparer.Ordinal);
            if (BackupList.Read(text) is not { } night || !await BackupList.CheckAsync(_key, text, signature, cancellationToken).ConfigureAwait(false))
            {
                _log?.Invoke("The kept backup list fails its signature, so it is not used");
                return null;
            }
            return _checked = new Kept(record, text, signature, night, stamps);
        }
        catch (Exception exception) when (exception is JsonException or FormatException or NullReferenceException or InvalidOperationException)
        {
            _log?.Invoke("The kept backup list cannot be read, so it is not used");
            return null;
        }
    }

    // A line that cannot be read stops the list, since one signed without it would bring those words back on a restore.
    private async Task<IReadOnlyList<BackupErased>> ErasedAsync(CancellationToken cancellationToken)
        => (await _store.ReadRecordAsync(ErasedRecord, cancellationToken).ConfigureAwait(false) ?? "")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.TrimEnd('\r').Split('\t') is [var id, var at] && id.Length > 0
                ? new BackupErased(id, DateTimeOffset.Parse(at, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal))
                : throw new InvalidOperationException($"{ErasedRecord} holds a line that is not an id and a time."))
            .ToList();
}
