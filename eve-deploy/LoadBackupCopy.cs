using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using maas.Data;
using maas.Deploy;

namespace maas.DeployFromGitHub;

// The practice restore's last step, run by the owner on his computer: what restore-backup.ps1 unlocked is loaded into temporary tables beside the
// live ones, every erased row left out, the rows counted and the tables dropped. Nothing is put in place of a live table.
public static class LoadBackupCopy
{
    // Every table this command makes, fills or drops starts so, and nothing else is ever sent; the deploy's own restore drill has no underscore,
    // so neither drops the other's table.
    public const string Prefix = DeployDataExplorerExport.RestoreCheckPrefix + "_";

    // The check tables' rows go after a day, and the table itself soon after, should a run die before dropping them.
    public const int KeptDays = 1;

    public static string CheckName(string table) => Guard(Prefix + DeployDataExplorerExport.FolderName(table));

    public static string Guard(string name)
        => name is not null && Regex.IsMatch(name, $@"\A{Prefix}[A-Za-z][A-Za-z0-9]*\z") && DataExplorerTables.Tables().All(table => table.Name != name)
            ? name
            : throw new InvalidOperationException($"{name} is not a check table's name, so nothing is sent for it.");

    public sealed record Column(string Name, string Type);

    public static IReadOnlyList<Column> Columns(IEnumerable<string> declared)
        => declared.Select(each =>
        {
            var parts = each.Split(':', 2, StringSplitOptions.TrimEntries);
            return parts.Length == 2 && Regex.IsMatch(parts[0], @"\A[A-Za-z_][A-Za-z0-9_]*\z") && Regex.IsMatch(parts[1], @"\A[a-z]+\z")
                ? new Column(parts[0], parts[1])
                : throw new InvalidOperationException($"{each} is not a column of this repository's schema.");
        }).ToArray();

    // The one schema, the same Deploy All, or an Import for the tables it makes itself, makes the live tables from.
    public static IReadOnlyList<Column> Schema(string table) => Columns(table switch
    {
        EveTables.Questions => LongMemEvalPublication.ExpectedQuestionsSchema.Split(','),
        EveTables.Conversations => LongMemEvalPublication.ExpectedTurnsSchema.Split(','),
        EveTables.QuestionSetVersions => QuestionSetVersionTable.Schema.Split(','),
        _ => DataExplorerTables.Tables().Single(each => each.Name == table).Columns
    });

    private static string Declaration(IEnumerable<Column> columns) => string.Join(", ", columns.Select(column => $"['{column.Name}']:{column.Type}"));

    // The table alone: no update policy, mapping or row rule is copied, so nothing in a check table reaches a live one.
    public static IReadOnlyList<string> CreateCommands(string name, IReadOnlyList<Column> columns, DateTimeOffset now)
    {
        Guard(name);
        string expires = now.UtcDateTime.AddDays(KeptDays).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        return
        [
            $".create table {name} ({Declaration(columns)})",
            $".alter table {name} policy retention '{{\"SoftDeletePeriod\":\"{KeptDays}.00:00:00\",\"Recoverability\":\"Disabled\"}}'",
            $".alter table {name} policy caching hot = {KeptDays}d",
            $".alter table {name} policy auto_delete @'{{\"ExpiryDate\":\"{expires}\",\"DeleteIfNotEmpty\":true}}'"
        ];
    }

    // The columns that say whose row this is: its own id, and the turns and chunks its words came from. A pointer to another row, such as the turn
    // before, is not one, or a row nobody erased would go with it; nor is the person it belongs to.
    public static IReadOnlyList<Column> ErasableColumns(IReadOnlyList<Column> columns)
        => columns.Where((column, at) => (at == 0 && column.Name != "UserId" && column.Name.EndsWith("Id", StringComparison.Ordinal))
            || column.Name is "TranscriptId" or "TranscriptIds" or "SilverId").ToArray();

    // What a purge empties and no id tells apart, PackedPrompts among them since most of its rows name no turn, so what was erased cannot be left out of these as they load.
    public static IReadOnlyList<string> TablesNoEraseIsKnownIn { get; } = DeployDataExplorerExport.ExportedTables
        .Where(table => maas.Purge.PurgeRecordedData.PurgeableTables.Contains(table) && (table == EveTables.PackedPrompts || ErasableColumns(Schema(table)).Count == 0)).Order(StringComparer.Ordinal).ToArray();

    private static string Read(IReadOnlyList<Column> columns, string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || address.IndexOfAny(['\'', '"', '\\', ' ', '\r', '\n']) >= 0)
            throw new InvalidOperationException("The temporary storage's address cannot be put in a query.");
        string mapping = JsonSerializer.Serialize(columns.Select(column => new { Column = column.Name, Properties = new { Path = "$." + column.Name } }));
        return $"externaldata({Declaration(columns)}) [h@'{address}'] with (format='parquet', ingestionMapping='{mapping}')";
    }

    // True for a row that was erased, never null, so neither it nor its opposite silently drops a row. A list comes back from Parquet as its text or
    // as a list, so it is read as text first; as it came, a text list would match nothing and let an erased row through.
    private static string IsErased(IReadOnlyList<Column> columns) => string.Join(" or ", ErasableColumns(columns).Select(column => column.Type == "dynamic"
        ? $"coalesce(array_length(set_intersect(todynamic(tostring(['{column.Name}'])), Erased)), 0) > 0"
        : $"['{column.Name}'] in (Erased)"));

    private static string Source(IReadOnlyList<Column> columns, string address, IReadOnlyList<string> erased, bool theErased)
    {
        string read = Read(columns, address);
        if (erased.Count == 0 || ErasableColumns(columns).Count == 0)
            return theErased ? $"{read} | where false" : read;
        string ids = string.Join(",", erased.Select(KustoText.Quote));
        return $"let Erased = dynamic([{ids}]);\n{read}\n| where {(theErased ? IsErased(columns) : $"not({IsErased(columns)})")}";
    }

    // Erased rows are left out as the file is read, so their words are never written into a table.
    public static string LoadCommand(string name, IReadOnlyList<Column> columns, string address, IReadOnlyList<string> erased, bool followed = false)
        => $".append {(followed ? "async " : "")}{Guard(name)} <|\n{Source(columns, address, erased, theErased: false)}";

    public static string ErasedCountQuery(IReadOnlyList<Column> columns, string address, IReadOnlyList<string> erased)
        => Source(columns, address, erased, theErased: true) + "\n| count";

    // A file larger than this is loaded as an operation that is followed, since a request waits a hundred seconds and sent again would load it twice.
    public const long MostBytesAtOnce = 4 * 1024 * 1024;

    public static string CountQuery(string table) => $"['{table}'] | count";

    public static string DropCommand(string name) => $".drop table {Guard(name)} ifexists";

    public const string TablesCommand = ".show tables | project TableName";

    // erased.txt as restore-backup.ps1 writes it: an id and a time a line.
    public static IReadOnlyList<string> ErasedIds(IEnumerable<string> lines)
        => lines.Where(line => line.Length > 0).Select(line => line.Split('\t') is [{ Length: > 0 } id, _]
            ? id
            : throw new InvalidDataException("erased.txt holds a line that is not an id and a time, so nothing is loaded.")).Distinct(StringComparer.Ordinal).ToArray();

    public sealed record Count(string Table, long InFiles, long Erased, long Loaded, string? Problem)
    {
        public long Expected => InFiles - Erased;

        public bool Matches => Problem is null && Loaded == Expected;

        public string Line => Problem is not null
            ? $"{Table}: does NOT match, {Problem}"
            : string.Create(CultureInfo.InvariantCulture, $"{Table}: {InFiles:N0} rows in the files, {Erased:N0} erased and left out, {Loaded:N0} loaded of {Expected:N0} expected: {(Matches ? "match" : "does NOT match")}");
    }

    // How this reaches Data Explorer: a command, a query answering its first number or names, and a file put where the cluster can read it.
    public sealed record Cluster(
        Func<string, CancellationToken, Task> Command,
        Func<string, CancellationToken, Task<long>> Number,
        Func<CancellationToken, Task<IReadOnlyList<string>>> Tables,
        Func<string, CancellationToken, Task<string>> Upload);

    // Loads every table of the folder and counts it; the tables this run made are dropped at the end, also when it stops, unless kept.
    public static async Task<int> LoadAsync(string folder, bool keep, Cluster cluster, Action<string> say, DateTimeOffset now, CancellationToken cancellationToken)
    {
        string erasedFile = Path.Combine(folder, "erased.txt");
        if (!File.Exists(erasedFile))
        {
            say($"There is no erased.txt in {folder}, so it is not a folder restore-backup.ps1 kept. Nothing was loaded.");
            return 2;
        }
        var erased = ErasedIds(File.ReadAllLines(erasedFile));
        var tables = DeployDataExplorerExport.ExportedTables;
        var existing = (await cluster.Tables(cancellationToken)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var standing = tables.Select(CheckName).Where(existing.Contains).ToArray();
        if (standing.Length > 0)
        {
            say($"Check tables from before are still there: {string.Join(", ", standing)}. Run drop-backup-copy first. Nothing was loaded.");
            return 2;
        }

        var made = new List<string>();
        var counts = new List<Count>();
        try
        {
            foreach (string directory in Directory.GetDirectories(folder).Select(path => Path.GetFileName(path)!).Order(StringComparer.Ordinal))
                if (!tables.Any(table => DeployDataExplorerExport.FolderName(table) == directory))
                    counts.Add(new Count(directory, 0, 0, 0, "this folder is not one of eve's backed up tables, so it was not loaded"));

            foreach (string table in tables)
            {
                string directory = Path.Combine(folder, DeployDataExplorerExport.FolderName(table));
                string[] files = Directory.Exists(directory) ? WholeTableCopy.NewestFiles(Directory.GetFiles(directory).Order(StringComparer.Ordinal).ToArray()).ToArray() : [];
                Count count;
                if (files.Length == 0)
                {
                    long live = existing.Contains(table) ? await cluster.Number(CountQuery(table), cancellationToken) : 0;
                    count = new Count(table, 0, 0, 0, live == 0 ? null : string.Create(CultureInfo.InvariantCulture, $"the copy has no file for it, and the live table holds {live:N0} rows"));
                }
                else
                {
                    var columns = Schema(table);
                    var footers = new List<(string Path, ParquetFooter Footer)>();
                    string? problem = null;
                    foreach (string path in files)
                    {
                        try
                        {
                            using var stream = File.OpenRead(path);
                            var footer = ParquetFooter.Read(stream);
                            // A column that is not matched by name would load as empty, and an empty id would let an erased row through.
                            if (footer.Columns.Except(columns.Select(column => column.Name), StringComparer.Ordinal).Any() || ErasableColumns(columns).Prepend(columns[0]).Select(column => column.Name).Except(footer.Columns, StringComparer.Ordinal).Any())
                                problem = $"{Path.GetFileName(path)} has other columns than this table, so none of it was loaded";
                            footers.Add((path, footer));
                        }
                        catch (InvalidDataException exception)
                        {
                            problem = $"{Path.GetFileName(path)} cannot be counted: {exception.Message.TrimEnd('.')}";
                        }
                    }

                    string name = CheckName(table);
                    long inFiles = footers.Sum(file => file.Footer.Rows), left = 0, loaded = 0;
                    if (problem is null)
                    {
                        say($"{table}: loading {files.Length} files");
                        var create = CreateCommands(name, columns, now);
                        await cluster.Command(create[0], cancellationToken);
                        made.Add(name);
                        foreach (string command in create.Skip(1))
                            await cluster.Command(command, cancellationToken);
                        foreach (var (path, footer) in footers.Where(file => file.Footer.Rows > 0))
                        {
                            string address = await cluster.Upload(path, cancellationToken);
                            if (erased.Count > 0 && ErasableColumns(columns).Count > 0)
                                left += await cluster.Number(ErasedCountQuery(columns, address, erased), cancellationToken);
                            await cluster.Command(LoadCommand(name, columns, address, erased, new FileInfo(path).Length > MostBytesAtOnce), cancellationToken);
                        }
                        loaded = await cluster.Number(CountQuery(name), cancellationToken);
                    }
                    count = new Count(table, inFiles, left, loaded, problem);
                }
                counts.Add(count);
            }
        }
        finally
        {
            if (keep && made.Count > 0)
                say($"Kept as asked: {string.Join(", ", made)}. They go by themselves after {KeptDays} day, or run drop-backup-copy.");
            else
                await DropAsync(made, cluster, say);
        }

        say("");
        say("The rows are counted from the Parquet files themselves, since the night's signed list names files and not rows.");
        foreach (var count in counts)
            say(count.Line);
        if (erased.Count > 0)
            say($"No row says which turn it came from in {string.Join(" and ", TablesNoEraseIsKnownIn)}, so erased words may still be in those.");
        bool matches = counts.All(count => count.Matches);
        say(matches
            ? "The copy matches: every row that was not erased loaded. No live table was changed."
            : "The copy does NOT match. No live table was changed.");
        return matches ? 0 : 1;
    }

    // Leftovers of an earlier run, by the prefix alone.
    public static async Task<int> DropLeftoversAsync(Cluster cluster, Action<string> say, CancellationToken cancellationToken)
    {
        var left = (await cluster.Tables(cancellationToken)).Where(name => name.StartsWith(Prefix, StringComparison.Ordinal)).ToArray();
        if (left.Length == 0)
            say("No check tables are left.");
        return await DropAsync(left, cluster, say) ? 0 : 1;
    }

    // Every one is tried, and also after a stop was asked, so one that fails leaves no other behind.
    private static async Task<bool> DropAsync(IReadOnlyList<string> names, Cluster cluster, Action<string> say)
    {
        bool all = true;
        foreach (string name in names)
        {
            try
            {
                await cluster.Command(DropCommand(name), CancellationToken.None);
                say($"Dropped {name}");
            }
            catch (Exception exception)
            {
                all = false;
                say($"{name} was not dropped: {Plain(exception)}");
            }
        }
        return all;
    }

    // Data Explorer's reason without the query after it, which carries every erased id and a signed address.
    public static string Plain(Exception exception)
    {
        string message = exception.Message;
        int query = message.IndexOf(" csl=", StringComparison.Ordinal);
        return BulkIngestCommands.RemoveSignatures(query < 0 ? message : message[..query]).ReplaceLineEndings(" ");
    }

    // The command: the owner's own sign-in and the live eve's database, found as Deploy All finds them.
    public static async Task<int> RunAsync(string? folder, bool keep)
    {
        if (folder is not null && !Directory.Exists(folder))
        {
            Console.WriteLine($"{folder} is not there.");
            return 2;
        }
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, pressed) =>
        {
            pressed.Cancel = true;
            stop.Cancel();
        };
        try
        {
            var local = DeployNaming.Locate("appsettings.local.json") is { } path ? JsonDocument.Parse(File.ReadAllText(path)) : null;
            string Setting(string variable, string property) => Environment.GetEnvironmentVariable(variable) is { Length: > 0 } set ? set
                : local is not null && local.RootElement.TryGetProperty(property, out var value) && value.GetString() is { Length: > 0 } held ? held
                : throw new InvalidOperationException($"appsettings.local.json in eve's folder names no {property}.");

            string tenant = Setting("AZURE_TENANT_ID", "tenantId");
            var credential = DeployAll.Credential(tenant);
            var (context, _) = await DeployAll.ContextAsync(credential, tenant, Setting("AZURE_SUBSCRIPTION_ID", "subscriptionId"));
            var found = await DataExplorerDatabase.LocateAsync(credential, context, stop.Token)
                ?? throw new InvalidOperationException("The Data Explorer database could not be found.");
            var kusto = new DataExplorerClient(found.QueryUri, found.DatabaseName, credential, DeployProbe.SilentLog);
            var ingestion = new DataExplorerClient(BulkIngestCommands.IngestionEndpoint(found.QueryUri), found.DatabaseName, credential, DeployProbe.SilentLog);
            var cluster = new Cluster(
                (command, cancellation) => command.StartsWith(".append async ", StringComparison.Ordinal)
                    ? FollowDataExplorerOperation.RunAsync(kusto.ShowAsync, "a large file", command, _ => { }, cancellation)
                    : kusto.ExecuteAsync("the backup copy check", command, cancellation),
                async (query, cancellation) => long.Parse(KustoTable.Read(await kusto.QueryAsync(query, cancellation)).First().Raw("Count"), CultureInfo.InvariantCulture),
                async cancellation => KustoTable.Read(await kusto.ShowAsync(TablesCommand, cancellation)).Select(row => row.Text("TableName") ?? "").ToArray(),
                async (file, cancellation) =>
                {
                    await using var stream = File.OpenRead(file);
                    return await UploadToIngestionStorage.UploadAsync(await ingestion.ShowAsync(BulkIngestCommands.IngestionResourcesCommand, cancellation),
                        stream, stream.Length, Path.GetFileName(file), $"restorecheck-{Guid.NewGuid():N}.parquet", _ => { }, cancellation);
                });

            Console.WriteLine($"Database {found.DatabaseName}");
            return folder is null
                ? await DropLeftoversAsync(cluster, Console.WriteLine, stop.Token)
                : await LoadAsync(folder, keep, cluster, Console.WriteLine, DateTimeOffset.UtcNow, stop.Token);
        }
        catch (Exception exception)
        {
            Console.WriteLine($"STOPPED: {Plain(exception)}");
            return 1;
        }
    }
}
