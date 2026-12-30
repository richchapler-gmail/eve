using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using maas.Data;

namespace maas.Service;

// Hearth's copy of the home backup: once a night the signed list, then the locked pieces it does not hold, kept as they arrived, since Hearth has
// no key that opens them. decision-hearth-s-files-live-in-one-folder-and-not-a-partition
public sealed class KeepBackup(
    string drive,
    Func<string, JsonObject, string, TimeSpan, CancellationToken, Task<(HttpStatusCode Status, string Body)>> call,
    Func<string?> held,
    Func<DateTimeOffset> now,
    long mostBytes,
    long leastFreeBytes,
    Func<long> freeBytes,
    Func<TimeSpan, CancellationToken, Task> delay,
    Action<string> log)
{
    public const string ServiceAccount = "eve-service";
    public const string ListFunction = "list_backup_files";
    public const string ReadFunction = "read_backup_file";
    public const string PinnedKeyFile = "signing-key.pem";
    public const string Lists = "lists";
    public const string LockedFiles = "files";
    public const string NewestList = "newest.list";
    public const string SignatureLine = "signature ";
    public const int NightsKept = 30;
    public const long DefaultMostBytes = 20L * 1024 * 1024 * 1024;
    public const long LeastFreeBytes = 10L * 1024 * 1024 * 1024;
    // 1 AM, inside the hours Windows may restart Hearth, so a restart only delays the night.
    public const int NightHour = 1;
    public const int TriesANight = 3;
    public static readonly TimeSpan TryAgain = TimeSpan.FromHours(1);
    // Signing reads every new file of the export first, so the list is waited for far longer than a piece.
    public static readonly TimeSpan ListWait = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan PieceWait = TimeSpan.FromSeconds(100);
    // A large export is read over several calls: asked again soon, and at most this many times before it counts as a try that failed.
    public static readonly TimeSpan ReadingWait = TimeSpan.FromSeconds(10);
    public const int MostAsksWhileReading = 40;
    // A thirtieth of the held pieces is checked each night, so every one is in about a month.
    public const int NightsToCheckAll = 30;
    public const string UntoldFile = "untold.json";
    private const string HashEnd = ".sha256";
    private static readonly TimeSpan[] CallAgain = [TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2)];
    // A locked piece is its content and a few hundred bytes of envelope.
    private const int MostLockedBytes = BackupList.PieceBytes + 4096;
    private const string Arriving = ".part";

    private static readonly Regex Thumbprint = new("^[0-9A-F]{40}$"), Sha = new("^[0-9a-f]{64}(\\.part)?$"), PieceName = new("^[0-9]+-of-[0-9]+\\.(cms|sha256)(\\.tmp)?$");

    private readonly string _folder = Path.Combine(ClosedFolder.RootOn(drive), "Backup");
    private readonly string _root = ClosedFolder.RootOn(drive);
    private string _number = "";
    private DateTimeOffset _night = DateTimeOffset.MinValue, _next = DateTimeOffset.MinValue, _checkedNight = DateTimeOffset.MinValue;
    private Untold _sending = new();
    private int _tries;
    private bool _finished;
    private JsonObject? _unsent;
    private DateTimeOffset _sendNext = DateTimeOffset.MinValue;

    public string Folder => _folder;

    // Only the installed service on Hearth: a copy somebody starts by hand runs as another account and takes nothing.
    public static bool RunsHere(string machineName, string account)
        => TakeHearthWork.IsHearth(machineName) && string.Equals(account, ServiceAccount, StringComparison.OrdinalIgnoreCase);

    // The latest 1 AM, by Hearth's clock.
    public static DateTimeOffset NightOf(DateTimeOffset at)
    {
        var start = new DateTimeOffset(at.Year, at.Month, at.Day, NightHour, 0, 0, at.Offset);
        return at >= start ? start : start.AddDays(-1);
    }

    // What get_hearth_status says: the last whole backup's night and size, read from what is on the disk.
    public string DescribeLastBackup()
    {
        try
        {
            using var key = PinnedKey();
            if (key is not null && WholeLists().ToList() is [var path, ..] lists && ReadList(path, key) is { } list)
            {
                // Said while kept nights are locked to more than one certificate, since the older ones open only with the older key.
                string newest = Path.Combine(_folder, NewestList);
                bool changed = new[] { lists[^1], newest }.Any(other => ReadList(other, key) is { } each && each.Certificate != list.Certificate);
                return string.Format(CultureInfo.InvariantCulture, "{0:yyyy-MM-dd}, {1:N0} bytes", list.Night, list.Files.Sum(file => file.Size))
                    + (changed ? ", certificate changed" : "");
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or FolderIsOpenException or Ended) { return "unreadable"; }
        return "none";
    }

    // Runs tonight's copy when it is due: nothing while stopped, three tries an hour apart, then one report of how the night went.
    public async Task RunDueAsync(CancellationToken cancellationToken)
    {
        if (held() is not null)
            return;
        DateTimeOffset at = now(), night = NightOf(at);
        if (night != _night)
            (_night, _tries, _finished, _next) = (night, 0, false, DateTimeOffset.MinValue);
        await SendUnsentAsync(cancellationToken);
        if (_finished || at < _next)
            return;
        if (LastWhole() is { } last && last >= night)
        {
            _finished = true;
            return;
        }

        var done = new Tally();
        string outcome = await TakeNightAsync(done, cancellationToken);
        if (held() is not null || outcome == Stopped)
            return;
        _tries++;
        log($"Home backup: {(BackupReport.Said.GetValueOrDefault(outcome) ?? outcome)}, {done.Files} files, {done.Bytes} bytes, {done.Pieces} new pieces");
        bool again = outcome is BackupReport.NoList or BackupReport.Unreachable or BackupReport.PieceMissing or BackupReport.DiskError or BackupReport.StillReading && _tries < TriesANight;
        if (again)
        {
            _next = now() + TryAgain;
            return;
        }
        _finished = true;
        _sendNext = DateTimeOffset.MinValue;
        var untold = ReadUntold();
        _sending = untold;
        _unsent = new JsonObject
        {
            [BackupReport.Night] = (done.Night ?? DateOnly.FromDateTime(at.UtcDateTime)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            [BackupReport.Outcome] = outcome,
            [BackupReport.Files] = done.Files,
            [BackupReport.Bytes] = done.Bytes,
            [BackupReport.Pieces] = done.Pieces,
            [BackupReport.NewCertificate] = untold.Certificate != untold.Told,
            [BackupReport.Damaged] = untold.Damaged,
            [BackupReport.NightsWithout] = outcome is BackupReport.Verified or BackupReport.KeptListDamaged ? 0 : NightsWithout(night),
        };
        await SendUnsentAsync(cancellationToken);
    }

    // Nights since the last whole copy, or since the first try when there has never been one.
    private int NightsWithout(DateTimeOffset night)
    {
        try
        {
            string first = Path.Combine(_folder, "first-tried.txt");
            DateTimeOffset since = LastWhole() ?? (File.Exists(first) ? DateTimeOffset.Parse(File.ReadAllText(first), CultureInfo.InvariantCulture) : night);
            return Math.Max(1, (int)Math.Round((night - NightOf(since)).TotalDays) + (LastWhole() is null ? 1 : 0));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or FormatException) { return 1; }
    }

    private async Task SendUnsentAsync(CancellationToken cancellationToken)
    {
        if (_unsent is null || held() is not null || now() < _sendNext)
            return;
        var (status, output) = await CallAsync(ListFunction, () => new JsonObject { [BackupReport.Field] = _unsent!.DeepClone() }, PieceWait, cancellationToken);
        if (status == HttpStatusCode.OK && output?[BackupReport.Written] is not null)
        {
            _unsent = null;
            var untold = ReadUntold();
            SaveUntold(untold with { Damaged = Math.Max(0, untold.Damaged - _sending.Damaged), Told = _sending.Certificate });
        }
        else
            _sendNext = now() + TryAgain;
    }

    // What has happened that no Logs line has said yet, kept on disk so a restart does not lose it: pieces found damaged, and a change of certificate.
    private sealed record Untold(long Damaged = 0, string Certificate = "", string Told = "");

    private Untold ReadUntold()
    {
        try
        {
            string path = Path.Combine(_folder, UntoldFile);
            RefuseLink(path);
            return File.Exists(path) ? JsonSerializer.Deserialize<Untold>(File.ReadAllText(path)) ?? new() : new();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or FolderIsOpenException) { return new(); }
    }

    private void SaveUntold(Untold untold)
    {
        try { WriteWhole(Path.Combine(_folder, UntoldFile), JsonSerializer.SerializeToUtf8Bytes(untold)); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or FolderIsOpenException) { log($"Home backup: {exception.GetType().Name}"); }
    }

    private void CountDamaged(int pieces)
    {
        if (pieces > 0 && ReadUntold() is var untold)
            SaveUntold(untold with { Damaged = untold.Damaged + pieces });
    }

    // The pieces checked longest ago, read again against the hash kept beside each; one that differs loses that hash, so its file is fetched again.
    private void CheckHeldPieces()
    {
        if (_checkedNight == _night)
            return;
        _checkedNight = _night;
        var hashes = new List<FileInfo>();
        foreach (string under in Directory.GetDirectories(Path.Combine(_folder, LockedFiles)).Where(path => Thumbprint.IsMatch(Path.GetFileName(path))))
        {
            MakeClosed(under);
            foreach (string file in Directory.GetDirectories(under).Where(path => Sha.IsMatch(Path.GetFileName(path)) && !path.EndsWith(Arriving, StringComparison.Ordinal)))
            {
                MakeClosed(file);
                hashes.AddRange(new DirectoryInfo(file).GetFiles("*" + HashEnd));
            }
        }
        int tonight = (hashes.Count + NightsToCheckAll - 1) / NightsToCheckAll;
        foreach (var hash in hashes.OrderBy(each => each.LastWriteTimeUtc).ThenBy(each => each.FullName, StringComparer.Ordinal).Take(tonight))
        {
            string piece = Path.ChangeExtension(hash.FullName, ".cms");
            RefuseLink(hash.FullName);
            if (IsHeld(piece) && string.Equals(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(piece))), File.ReadAllText(hash.FullName), StringComparison.OrdinalIgnoreCase))
                File.SetLastWriteTimeUtc(hash.FullName, now().UtcDateTime);
            else
            {
                CountDamaged(1);
                hash.Delete();
            }
        }
    }

    private const string Stopped = "stopped";

    private sealed class Tally
    {
        public DateOnly? Night;
        public int Files, Pieces;
        public long Bytes;
    }

    private sealed class Ended(string outcome) : Exception(outcome);

    private async Task<string> TakeNightAsync(Tally done, CancellationToken cancellationToken)
    {
        try
        {
            MakeClosed(_folder);
            MakeClosed(Path.Combine(_folder, Lists));
            MakeClosed(Path.Combine(_folder, LockedFiles));
            string first = Path.Combine(_folder, "first-tried.txt");
            if (!File.Exists(first))
                WriteWhole(first, Encoding.UTF8.GetBytes(now().ToString("O", CultureInfo.InvariantCulture)));
            MakeClosed(_folder);
            WriteReadme.InBackup(_folder);
            CheckHeldPieces();

            var (list, kept) = await ListAsync(done, cancellationToken);
            string? baseline = WholeLists().FirstOrDefault();
            using var key = PinnedKey()!;
            var last = baseline is null ? null : ReadList(baseline, key);
            if (last is not null && last.Certificate != list.Certificate && ReadUntold() is var untold && untold.Certificate != list.Certificate)
                SaveUntold(untold with { Certificate = list.Certificate! });
            bool farSmaller = last is not null && IsFarSmaller(last, list);
            WriteWhole(Path.Combine(_folder, NewestList), kept);

            long used = UsedBytes();
            bool missing = false;
            foreach (var file in list.Files.DistinctBy(file => file.Sha256))
            {
                var (whole, added) = await FetchAsync(list.Certificate!, file, used, done, cancellationToken);
                used += added;
                missing |= !whole;
            }
            if (missing)
                return BackupReport.PieceMissing;
            if (farSmaller)
                return BackupReport.FarSmaller;

            string night = Path.Combine(_folder, Lists, list.Night.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".list");
            WriteWhole(night, kept);
            File.SetLastWriteTimeUtc(night, now().UtcDateTime);
            return Prune(key) ? BackupReport.Verified : BackupReport.KeptListDamaged;
        }
        catch (Ended ended) { return ended.Message; }
        catch (FolderIsOpenException) { return BackupReport.FolderOpen; }
        // Anything else ends the night too, so a fault that repeats is retried hourly and told, not asked again every minute.
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            log($"Home backup: {exception.GetType().Name}");
            return BackupReport.DiskError;
        }
    }

    // A list under half of the last one's files or bytes is taken for something gone wrong, since the export is only added to.
    public static bool IsFarSmaller(BackupNight last, BackupNight next)
        => next.Files.Count * 2L < last.Files.Count || next.Files.Sum(file => file.Size) * 2 < last.Files.Sum(file => file.Size);

    // Tonight's list, only once its signature checks against the pinned key and everything in it can be used; the text to keep, signature first.
    private async Task<(BackupNight List, byte[] Kept)> ListAsync(Tally done, CancellationToken cancellationToken)
    {
        HttpStatusCode status;
        JsonObject? output;
        for (int asked = 1; ; asked++)
        {
            (status, output) = await CallAsync(ListFunction, () => new JsonObject(), ListWait, cancellationToken);
            EndIfStopped(status, output);
            if (status != HttpStatusCode.OK)
                throw new Ended(BackupReport.Unreachable);
            if (output?[BackupReport.Reading] is null)
                break;
            if (asked >= MostAsksWhileReading)
                throw new Ended(BackupReport.StillReading);
            await delay(ReadingWait, cancellationToken);
        }
        if (Text(output, "list") is not { } text || Text(output, "signature") is not { } signature || Text(output, "publicKey") is not { } given)
            throw new Ended(BackupReport.NoList);

        using var offered = RSA.Create();
        byte[] signed;
        try
        {
            offered.ImportFromPem(given);
            signed = Convert.FromBase64String(signature);
        }
        catch (Exception exception) when (exception is ArgumentException or CryptographicException or FormatException) { throw new Ended(BackupReport.BadSignature); }

        using var pinned = PinnedKey();
        if (pinned is not null && !pinned.ExportSubjectPublicKeyInfo().SequenceEqual(offered.ExportSubjectPublicKeyInfo()))
            throw new Ended(BackupReport.KeyChanged);
        if (!(pinned ?? offered).VerifyData(Encoding.UTF8.GetBytes(text), signed, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
            throw new Ended(BackupReport.BadSignature);

        var today = DateOnly.FromDateTime(now().UtcDateTime);
        if (BackupList.Read(text) is not { Certificate: { } certificate } list || !Thumbprint.IsMatch(certificate)
            || list.Files.Count == 0 || !list.Files.All(file => IsName(file.Name))
            || Math.Abs(list.Night.DayNumber - today.DayNumber) > 1
            || WholeLists().FirstOrDefault() is { } newest && string.CompareOrdinal(Path.GetFileNameWithoutExtension(newest), list.Night.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) > 0)
            throw new Ended(BackupReport.BadList);

        if (pinned is null)
            WriteWhole(Path.Combine(_folder, PinnedKeyFile), Encoding.ASCII.GetBytes(offered.ExportSubjectPublicKeyInfoPem()));
        (done.Night, done.Files, done.Bytes) = (list.Night, list.Files.Count, list.Files.Sum(file => file.Size));
        return (list, Encoding.UTF8.GetBytes($"{SignatureLine}{signature}\n{text}"));
    }

    // The rule the function app holds names to, checked again here: a table's folder of letters, one slash and one file name.
    public static bool IsName(string name)
        => name.Split('/') is [var folder, var file]
            && folder.Length > 0 && folder.All(char.IsAsciiLetter)
            && file.Length > 0 && !file.Contains("..", StringComparison.Ordinal) && file[0] != '.' && file[^1] != '.'
            && file.All(letter => char.IsAsciiLetterOrDigit(letter) || letter is '.' or '_' or '-');

    // One file's locked pieces, under the certificate that locked them and its plain sha256; named whole only when every piece is there.
    private async Task<(bool Whole, long Added)> FetchAsync(string certificate, BackupFile file, long used, Tally done, CancellationToken cancellationToken)
    {
        string sha = file.Sha256.ToLowerInvariant(), under = Path.Combine(_folder, LockedFiles, certificate), whole = Path.Combine(under, sha), arriving = whole + Arriving;
        int pieces = BackupList.Pieces(file.Size);
        string Piece(string folder, int piece) => Path.Combine(folder, $"{piece}-of-{pieces}.cms");
        MakeClosed(under);
        if (Directory.Exists(whole))
        {
            MakeClosed(whole);
            if (Enumerable.Range(1, pieces).All(piece => IsHeld(Piece(whole, piece)) && IsHeld(HashOf(Piece(whole, piece)))))
                return (true, 0);
            // Locking gives new bytes each time, so a file with a piece gone or damaged is fetched again whole.
            CountDamaged(Enumerable.Range(1, pieces).Count(piece => IsHeld(HashOf(Piece(whole, piece))) && !IsHeld(Piece(whole, piece))));
            Remove(whole);
        }
        MakeClosed(arriving);

        long added = 0;
        for (int piece = 1; piece <= pieces; piece++)
        {
            string path = Piece(arriving, piece);
            if (IsHeld(path) && IsHeld(HashOf(path)))
                continue;
            if (freeBytes() < leastFreeBytes)
                throw new Ended(BackupReport.DiskLow);
            if (used + added + MostLockedBytes > mostBytes)
                throw new Ended(BackupReport.TotalSize);
            if (await PieceAsync(file, sha, piece, pieces, cancellationToken) is not { } locked)
                return (false, added);
            WriteWhole(HashOf(path), Encoding.ASCII.GetBytes(Convert.ToHexString(SHA256.HashData(locked)).ToLowerInvariant()));
            File.SetLastWriteTimeUtc(HashOf(path), now().UtcDateTime);
            WriteWhole(path, locked);
            added += locked.Length;
            done.Pieces++;
        }
        Directory.Move(arriving, whole);
        return (true, added);
    }

    private static string HashOf(string piece) => Path.ChangeExtension(piece, HashEnd);

    // One piece as it arrived, or null when what arrived is not the piece asked for with the hash it names, three times over.
    private async Task<byte[]?> PieceAsync(BackupFile file, string sha, int piece, int pieces, CancellationToken cancellationToken)
    {
        for (int tried = 0; tried < TriesANight; tried++)
        {
            var (status, output) = await CallAsync(ReadFunction, () => new JsonObject { [HearthWork.NameField] = file.Name, [HearthWork.PartField] = piece }, PieceWait, cancellationToken);
            EndIfStopped(status, output);
            if (status != HttpStatusCode.OK)
                throw new Ended(BackupReport.Unreachable);
            // Words and no content are a refusal, which asking again would not change.
            if (Text(output, "content") is not { } content)
                return null;
            if (content.Length > MostLockedBytes * 2 || Text(output, HearthWork.NameField) != file.Name || Number(output, HearthWork.PartField) != piece
                || Number(output, HearthWork.PartsField) != pieces || !string.Equals(Text(output, HearthWork.Sha256Field), sha, StringComparison.OrdinalIgnoreCase))
                continue;
            byte[] locked;
            try { locked = Convert.FromBase64String(content); }
            catch (FormatException) { continue; }
            if (locked.Length <= MostLockedBytes && string.Equals(Convert.ToHexString(SHA256.HashData(locked)), Text(output, "lockedSha256"), StringComparison.OrdinalIgnoreCase))
                return locked;
        }
        return null;
    }

    // One call, the stop read before it: a number not yet signed is signed and the call made once more, and a failure that may pass is waited out.
    private async Task<(HttpStatusCode Status, JsonObject? Output)> CallAsync(string function, Func<JsonObject> body, TimeSpan wait, CancellationToken cancellationToken)
    {
        bool signedAgain = false;
        for (int tried = 0; ; tried++)
        {
            if (held() is not null)
                throw new Ended(Stopped);
            HttpStatusCode status;
            JsonObject? output = null;
            try
            {
                string signed = _number;
                (status, string answer) = await call(function, body(), signed, wait, cancellationToken);
                if (status == HttpStatusCode.OK)
                {
                    output = Output(answer);
                    if (TakeHearthWork.ReadNumber(answer) is { } number)
                        _number = number;
                    if (!signedAgain && _number != signed && IsAskAgain(output))
                    {
                        signedAgain = true;
                        tried--;
                        continue;
                    }
                }
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or InvalidOperationException && !cancellationToken.IsCancellationRequested)
            {
                log($"Home backup: {function} {exception.GetType().Name}");
                status = HttpStatusCode.RequestTimeout;
            }
            bool mayPass = status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests || (int)status >= 500 || status == HttpStatusCode.OK && output is null;
            if (!mayPass || tried >= CallAgain.Length)
                return (status == HttpStatusCode.OK && output is null ? HttpStatusCode.BadGateway : status, output);
            await delay(CallAgain[tried], cancellationToken);
        }
    }

    // The door's answer to a token signed over an old number: words and a number, nothing else.
    private static bool IsAskAgain(JsonObject? output)
        => output?["message"] is not null && output["list"] is null && output["content"] is null && output[HearthWork.StoppedField] is null;

    private static void EndIfStopped(HttpStatusCode status, JsonObject? output)
    {
        if (status == HttpStatusCode.OK && output?[HearthWork.StoppedField] is JsonValue value && value.TryGetValue(out bool stopped) && stopped)
            throw new Ended(Stopped);
    }

    private static JsonObject? Output(string envelope)
    {
        try { return JsonNode.Parse(envelope)?["output"] as JsonObject; }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException) { return null; }
    }

    private static string? Text(JsonObject? output, string field) => output?[field] is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    private static int Number(JsonObject? output, string field) => output?[field] is JsonValue value && value.TryGetValue(out int number) ? number : -1;

    // Older lists go past thirty, then only the locked files no kept list names; false, and nothing removed, when a kept list cannot be read.
    private bool Prune(RSA key)
    {
        var lists = WholeLists().ToList();
        var named = new HashSet<string>(StringComparer.Ordinal);
        foreach (string path in lists.Take(NightsKept).Append(Path.Combine(_folder, NewestList)))
        {
            if (ReadList(path, key) is not { Certificate: { } certificate } list)
                return false;
            named.UnionWith(list.Files.Select(file => $"{certificate}/{file.Sha256.ToLowerInvariant()}"));
        }
        foreach (string old in lists.Skip(NightsKept))
        {
            RefuseLink(old);
            File.Delete(old);
        }
        foreach (string under in Directory.GetDirectories(Path.Combine(_folder, LockedFiles)).Where(path => Thumbprint.IsMatch(Path.GetFileName(path))))
        {
            MakeClosed(under);
            foreach (string file in Directory.GetDirectories(under).Where(path => Sha.IsMatch(Path.GetFileName(path))))
                if (!named.Contains($"{Path.GetFileName(under)}/{Path.GetFileName(file)}"))
                    Remove(file);
            if (!Directory.EnumerateFileSystemEntries(under).Any())
                Directory.Delete(under);
        }
        return true;
    }

    // Only the pieces this wrote, one by one, then the empty folder: never a recursive delete, which a link could lead elsewhere.
    private void Remove(string folder)
    {
        MakeClosed(folder);
        foreach (string piece in Directory.GetFiles(folder).Where(path => PieceName.IsMatch(Path.GetFileName(path))))
        {
            RefuseLink(piece);
            File.Delete(piece);
        }
        if (!Directory.EnumerateFileSystemEntries(folder).Any())
            Directory.Delete(folder);
    }

    // A folder made under Hearth's root and refused if it, or any folder above it up to the root, is open or leads elsewhere.
    private void MakeClosed(string folder)
    {
        for (var step = new DirectoryInfo(folder); step is not null && step.FullName.Length >= _root.Length; step = step.Parent)
            RefuseLink(step.FullName);
        ClosedFolder.Make(_root, folder);
    }

    private static void RefuseLink(string path)
    {
        if (new FileInfo(path).LinkTarget is not null || new DirectoryInfo(path).LinkTarget is not null)
            throw new FolderIsOpenException($"{Path.GetFileName(path)} on Hearth leads to another place, so nothing is kept through it until that is put right.");
    }

    private static bool IsHeld(string path)
    {
        RefuseLink(path);
        return File.Exists(path) && new FileInfo(path).Length > 0;
    }

    // Written beside its place and renamed, so what stands under its name is always whole.
    private static void WriteWhole(string path, byte[] content)
    {
        string temporary = path + ".tmp";
        RefuseLink(temporary);
        RefuseLink(path);
        File.WriteAllBytes(temporary, content);
        File.Move(temporary, path, overwrite: true);
    }

    private long UsedBytes()
        => new DirectoryInfo(_folder).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }).Sum(file => file.Length);

    // Newest night first; a night's name is its date.
    private IEnumerable<string> WholeLists()
    {
        string lists = Path.Combine(_folder, Lists);
        return Directory.Exists(lists)
            ? Directory.GetFiles(lists, "*.list").Where(path => DateOnly.TryParseExact(Path.GetFileNameWithoutExtension(path), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                .OrderDescending(StringComparer.Ordinal).ToArray()
            : [];
    }

    private DateTimeOffset? LastWhole()
    {
        try
        {
            return WholeLists().FirstOrDefault() is { } path ? new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero).ToOffset(now().Offset) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return null; }
    }

    private RSA? PinnedKey()
    {
        string path = Path.Combine(_folder, PinnedKeyFile);
        RefuseLink(path);
        if (!File.Exists(path))
            return null;
        var key = RSA.Create();
        try
        {
            key.ImportFromPem(File.ReadAllText(path));
            return key;
        }
        catch (Exception exception) when (exception is ArgumentException or CryptographicException)
        {
            key.Dispose();
            // A damaged pin is never replaced by whatever arrives next.
            throw new Ended(BackupReport.KeyChanged);
        }
    }

    // A kept list, read only while its signature still checks against the pinned key.
    private static BackupNight? ReadList(string path, RSA key)
    {
        RefuseLink(path);
        if (!File.Exists(path))
            return null;
        string whole = File.ReadAllText(path);
        int end = whole.IndexOf('\n');
        if (end < 0 || !whole.StartsWith(SignatureLine, StringComparison.Ordinal))
            return null;
        string text = whole[(end + 1)..];
        try
        {
            byte[] signature = Convert.FromBase64String(whole[SignatureLine.Length..end]);
            return key.VerifyData(Encoding.UTF8.GetBytes(text), signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1) ? BackupList.Read(text) : null;
        }
        catch (FormatException) { return null; }
    }
}
