using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;


namespace maas.Deploy;

// Reads .show database principals back: a grant is made with a plural token but reported as Database {id} Viewer, so columns are read by name.
// The response is JSON, so splitting on lines or commas can never find the role and principal together.
public static class KustoDatabasePrincipals
{
    // The command token, and the word the report uses for the role it grants.
    private static readonly Dictionary<string, string> Reported = new(StringComparer.OrdinalIgnoreCase)
    {
        ["admins"] = "Admin",
        ["users"] = "User",
        ["viewers"] = "Viewer",
        ["unrestrictedviewers"] = "UnrestrictedViewer",
        ["ingestors"] = "Ingestor",
        ["monitors"] = "Monitor"
    };

    public sealed record Principal(string Role, string Fqn, string ObjectId);

    // Null rather than an empty list: eve-documentation/DECISIONS.md#decision-a-failed-read-is-not-an-empty-result.
    public static IReadOnlyList<Principal>? Parse(string? response)
    {
        if (string.IsNullOrWhiteSpace(response))
            return null;

        try
        {
            using var document = JsonDocument.Parse(response!);

            var table = document.RootElement.GetProperty("Tables")[0];
            var columns = table.GetProperty("Columns");

            int role = -1;
            int fqn = -1;
            int objectId = -1;

            for (int index = 0; index < columns.GetArrayLength(); index++)
            {
                string? name = columns[index].GetProperty("ColumnName").GetString();

                if (string.Equals(name, "Role", StringComparison.OrdinalIgnoreCase)) role = index;
                else if (string.Equals(name, "PrincipalFQN", StringComparison.OrdinalIgnoreCase)) fqn = index;
                else if (string.Equals(name, "PrincipalObjectId", StringComparison.OrdinalIgnoreCase)) objectId = index;
            }

            // PrincipalObjectId is optional, since a response without it can still answer the app-id question.
            if (role < 0 || fqn < 0)
                return null;

            var principals = new List<Principal>();

            foreach (var row in table.GetProperty("Rows").EnumerateArray())
            {
                principals.Add(new Principal(
                    row[role].GetString() ?? string.Empty,
                    row[fqn].GetString() ?? string.Empty,
                    objectId < 0 ? string.Empty : row[objectId].GetString() ?? string.Empty));
            }

            return principals;
        }
        catch
        {
            return null;
        }
    }

    // Database-scoped only, matching either the app id in PrincipalFQN or the object id, because callers hold whichever their principal came from.
    // Resolving one to the other would need a Graph call, and an identifier matching neither is not this principal.
    public static bool Holds(IReadOnlyList<Principal> principals, string identifier, string role)
    {
        if (string.IsNullOrWhiteSpace(identifier))
            return false;

        if (!Reported.TryGetValue(role, out string? reported))
            return false;

        foreach (var principal in principals)
        {
            if (!principal.Role.StartsWith("Database ", StringComparison.OrdinalIgnoreCase))
                continue;

            if (!principal.Role.EndsWith($" {reported}", StringComparison.OrdinalIgnoreCase))
                continue;

            if (principal.Fqn.Contains($"aadapp={identifier}", StringComparison.OrdinalIgnoreCase))
                return true;

            if (string.Equals(principal.ObjectId, identifier, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    // Table-scoped, for the grants that are not database-wide: the role reads `Table T Admin` where a database grant
    // reads `Database {id} Admin`, so the prefix is the only thing that tells them apart and is matched exactly.
    public static bool HoldsOnTable(IReadOnlyList<Principal> principals, string identifier, string table, string role)
        => !string.IsNullOrWhiteSpace(table) && HoldsExactly(principals, identifier, role, reported => $"Table {table} {reported}");

    // The docs show `Materialized View V Admin`, but the deployed read has not matched it yet, so any view-scoped form counts and a Database row never does.
    // eve-documentation/DECISIONS.md#platform-a-materialized-view-admin-reads-back-from-its-own-show
    public static bool HoldsOnMaterializedView(IReadOnlyList<Principal> principals, string identifier, string view, string role)
    {
        if (string.IsNullOrWhiteSpace(view) || string.IsNullOrWhiteSpace(identifier) || !Reported.TryGetValue(role, out string? reported))
            return false;

        foreach (var principal in principals)
        {
            string text = principal.Role.Trim();
            bool viewScoped = text.StartsWith("Materialized View", StringComparison.OrdinalIgnoreCase) || text.StartsWith("MaterializedView", StringComparison.OrdinalIgnoreCase);
            bool namesAnotherView = viewScoped && !text.Contains(view, StringComparison.OrdinalIgnoreCase)
                && !text.Equals($"Materialized View {reported}", StringComparison.OrdinalIgnoreCase)
                && !text.Equals($"MaterializedView {reported}", StringComparison.OrdinalIgnoreCase);
            if (!viewScoped || namesAnotherView || !text.EndsWith($" {reported}", StringComparison.OrdinalIgnoreCase))
                continue;

            if (principal.Fqn.Contains($"aadapp={identifier}", StringComparison.OrdinalIgnoreCase)
                || string.Equals(principal.ObjectId, identifier, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    // What a read saw, for the deploy log, so an Absent says which roles and principals were there instead of only that the one wanted was not.
    public static string Describe(IReadOnlyList<Principal> principals)
        => principals.Count == 0
            ? "the read answered with no rows"
            : $"{LogDetail.Plural(principals.Count, "row")}: " + string.Join("; ", principals.Take(12).Select(principal => $"{principal.Role} = {principal.Fqn}" + (principal.ObjectId.Length > 0 ? $" ({principal.ObjectId})" : string.Empty)));

    private static bool HoldsExactly(IReadOnlyList<Principal> principals, string identifier, string role, Func<string, string> roleText)
    {
        if (string.IsNullOrWhiteSpace(identifier))
            return false;

        if (!Reported.TryGetValue(role, out string? reported))
            return false;

        foreach (var principal in principals)
        {
            if (!principal.Role.Equals(roleText(reported), StringComparison.OrdinalIgnoreCase))
                continue;

            if (principal.Fqn.Contains($"aadapp={identifier}", StringComparison.OrdinalIgnoreCase))
                return true;

            if (string.Equals(principal.ObjectId, identifier, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    // True when the manifest names a role the command vocabulary does not have, which would grant
    // nothing and confirm nothing.
    public static bool IsKnownRole(string role) => Reported.ContainsKey(role);
}
