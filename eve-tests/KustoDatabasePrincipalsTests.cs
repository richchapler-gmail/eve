using maas.Deploy;

namespace maas.Tests;

// Reads .show database principals back: the report names the role as Database {id} Viewer, so searching for the command's word never finds the grant.
// A probe that reports less than it knows: eve-documentation/DECISIONS.md#decision-a-probe-reports-what-it-saw-and-never-guesses.
public sealed class KustoDatabasePrincipalsTests
{
    private const string ClientId = "11110001-0000-4000-8000-000000000001";
    private const string TenantId = "00000000-0000-0000-0000-000000000001";
    private const string DatabaseId = "11110007-0000-4000-8000-000000000007";

    private const string Response = $$"""
    {
      "Tables": [
        {
          "TableName": "Table_0",
          "Columns": [
            { "ColumnName": "Role", "DataType": "String" },
            { "ColumnName": "PrincipalType", "DataType": "String" },
            { "ColumnName": "PrincipalDisplayName", "DataType": "String" },
            { "ColumnName": "PrincipalObjectId", "DataType": "String" },
            { "ColumnName": "PrincipalFQN", "DataType": "String" },
            { "ColumnName": "Notes", "DataType": "String" }
          ],
          "Rows": [
            ["Cluster AllDatabasesViewer", "Trident Group", "TridentViewers", "", "tridentgroup=TridentViewers;*", "Added during creation"],
            ["Database {{DatabaseId}} Admin", "Trident Group", "TridentAdmins", "", "tridentgroup=TridentAdmins;*", "Added as a group"],
            ["Database {{DatabaseId}} Viewer", "AAD Application", "eveappregistration (app id: {{ClientId}})", "11110006-0000-4000-8000-000000000006", "aadapp={{ClientId}};{{TenantId}}", "eve-interface"],
            ["Database {{DatabaseId}} Ingestor", "AAD Application", "eveappregistration (app id: {{ClientId}})", "11110006-0000-4000-8000-000000000006", "aadapp={{ClientId}};{{TenantId}}", "eve-interface"]
          ]
        }
      ]
    }
    """;

    // ---- a grant made with the plural token is reported under the singular role ------------------

    // Data Explorer answers a grant made as viewers with the role Viewer, so the readback must match both spellings or call a held role missing.
    [Theory]
    [InlineData("viewers")] // A read grant
    [InlineData("ingestors")] // A write grant, a second row for the same principal
    public void AGrantMadeWithThePluralTokenIsFoundUnderTheSingularRoleName(string role)
    {
        var principals = KustoDatabasePrincipals.Parse(Response);

        Assert.NotNull(principals);
        Assert.True(
            KustoDatabasePrincipals.Holds(principals!, ClientId, role),
            $"{role} is held in the response and was not found.");
    }

    // ---- what must not be read as the grant --------------------------------------------------------

    // A cluster-wide role ends in the same word as the database role, but confirming it would report a grant nobody made.
    [Fact]
    public void AClusterWideRoleIsNotReadAsTheDatabaseGrant()
    {
        const string clusterOnly = $$"""
        {"Tables":[{"TableName":"T","Columns":[{"ColumnName":"Role"},{"ColumnName":"PrincipalFQN"}],
        "Rows":[["Cluster AllDatabasesViewer","aadapp={{ClientId}};{{TenantId}}"]]}]}
        """;

        var principals = KustoDatabasePrincipals.Parse(clusterOnly)!;

        Assert.False(KustoDatabasePrincipals.Holds(principals, ClientId, "viewers"));
    }

    // A genuinely absent grant still reports absent, so the probe is not one that says yes to everything.
    [Fact]
    public void AGrantThatIsNotThereIsStillReportedAbsent()
    {
        var principals = KustoDatabasePrincipals.Parse(Response)!;

        Assert.False(KustoDatabasePrincipals.Holds(principals, ClientId, "admins"));
    }

    // A table's admins and a materialized view's admins are reported under their own prefixes, and neither is read as the other.
    [Theory]
    [InlineData("Table Nodes Admin", true, false)] // .show table Nodes principals
    [InlineData("Materialized View mvNodes Admin", false, true)] // .show materialized-view mvNodes principals
    [InlineData("Materialized View evedatabase.mvNodes Admin", false, true)] // the view named with its database, a form the docs do not rule out
    [InlineData("Materialized View Admin", false, true)] // the view left unnamed, since the show is already scoped to it
    [InlineData("Materialized View mvOther Admin", false, false)] // another view's admins are not this view's
    [InlineData("Database evedatabase Admin", false, false)] // a database admin row in the view's answer does not confirm the view grant
    public void ATableAdminAndAViewAdminAreReadOnlyUnderTheirOwnPrefix(string reportedRole, bool onTable, bool onView)
    {
        string response = $$"""
        {"Tables":[{"TableName":"T","Columns":[{"ColumnName":"Role"},{"ColumnName":"PrincipalFQN"}],
        "Rows":[["{{reportedRole}}","aadapp={{ClientId}};{{TenantId}}"]]}]}
        """;

        var principals = KustoDatabasePrincipals.Parse(response)!;

        Assert.Equal(
            (onTable, onView),
            (KustoDatabasePrincipals.HoldsOnTable(principals, ClientId, "Nodes", "admins"), KustoDatabasePrincipals.HoldsOnMaterializedView(principals, ClientId, "mvNodes", "admins")));
    }

    // An Absent read names what it did see, so the deploy log can prove or refute the match instead of only reporting a miss.
    [Fact]
    public void AnAbsentReadSaysWhatItSaw()
    {
        string response = $$"""
        {"Tables":[{"TableName":"T","Columns":[{"ColumnName":"Role"},{"ColumnName":"PrincipalFQN"},{"ColumnName":"PrincipalObjectId"}],
        "Rows":[["Materialized View mvNodes Admin","aaduser=rich@example.com","oid-1"]]}]}
        """;

        Assert.Equal("1 row: Materialized View mvNodes Admin = aaduser=rich@example.com (oid-1)", KustoDatabasePrincipals.Describe(KustoDatabasePrincipals.Parse(response)!));
        Assert.Equal("the read answered with no rows", KustoDatabasePrincipals.Describe([]));
    }

    // ---- an answer we could not read is not an answer of no ----------------------------------------

    // An answer that cannot be read is unknown, never an empty list, or Deploy would call every role missing.
    [Theory]
    [InlineData("   ")] // A blank answer
    [InlineData("not json")] // Text that does not parse
    [InlineData("{\"Tables\":[]}")] // JSON with no table
    [InlineData("{\"Tables\":[{\"Columns\":[{\"ColumnName\":\"Something\"}],\"Rows\":[]}]}")] // A table without the Role and PrincipalFQN columns
    public void AnUnreadableAnswerIsNullRatherThanAnEmptyList(string response)
    {
        Assert.Null(KustoDatabasePrincipals.Parse(response));
    }

    // An empty list is a real answer: the command ran and nobody holds anything.
    [Fact]
    public void ADatabaseWithNoPrincipalsParsesToAnEmptyListRatherThanNull()
    {
        const string empty = """
        {"Tables":[{"TableName":"T","Columns":[{"ColumnName":"Role"},{"ColumnName":"PrincipalFQN"}],"Rows":[]}]}
        """;

        var principals = KustoDatabasePrincipals.Parse(empty);

        Assert.NotNull(principals);
        Assert.Empty(principals!);
    }

    // ---- the manifest cannot name a role the command does not have ---------------------------------

    // A role the vocabulary does not know would report as a permanently missing grant, so this covers every Azure Data Explorer database grant, not one step's.
    [Fact]
    public void EveryDeclaredKustoRoleIsOneTheCommandVocabularyKnows()
    {
        var declared = DeployManifest
            .GrantsFor(DeployAzureDataExplorer.StepId, DeployContexts.Create())
            .Where(grant => grant.Mechanism == GrantMechanisms.Kusto)
            .Select(grant => grant.Role)
            .ToArray();

        Assert.NotEmpty(declared);

        Assert.All(declared, role => Assert.True(
            KustoDatabasePrincipals.IsKnownRole(role),
            $"'{role}' is not a Kusto database role token, so it can be neither granted nor confirmed."));
    }

    // ---- a principal is identified by either of its two ids -----------------------------------------

    // An application has two ids and the caller holds whichever it holds, so matching only the FQN would read the relay's grants as missing for ever.
    [Fact]
    public void APrincipalIsFoundByItsObjectIdAsWellAsItsAppId()
    {
        const string response = """
        {"Tables":[{"TableName":"T","Columns":[{"ColumnName":"Role"},{"ColumnName":"PrincipalObjectId"},{"ColumnName":"PrincipalFQN"}],"Rows":[
        ["Database 11110007 Viewer","11110003-0000-4000-8000-000000000003","aadapp=11110004-0000-4000-8000-000000000004;00000000"]]}]}
        """;

        var principals = KustoDatabasePrincipals.Parse(response);

        Assert.NotNull(principals);

        // Both ids name the same grant, which is the observed behaviour: the command was given the
        // object id and the row came back stored under the app id.
        Assert.True(KustoDatabasePrincipals.Holds(principals!, "11110003-0000-4000-8000-000000000003", "viewers"));
        Assert.True(KustoDatabasePrincipals.Holds(principals!, "11110004-0000-4000-8000-000000000004", "viewers"));

        // Negative controls: matching either id must not decay into matching anything.
        Assert.False(KustoDatabasePrincipals.Holds(principals!, "00000000-0000-0000-0000-000000000000", "viewers"));
        Assert.False(KustoDatabasePrincipals.Holds(principals!, "11110003-0000-4000-8000-000000000003", "ingestors"));
        Assert.False(KustoDatabasePrincipals.Holds(principals!, "", "viewers"));
    }

    // PrincipalObjectId is not required, and null must keep meaning could not be read.
    [Fact]
    public void AResponseWithoutTheObjectIdColumnStillAnswersTheAppIdQuestion()
    {
        const string response = """
        {"Tables":[{"TableName":"T","Columns":[{"ColumnName":"Role"},{"ColumnName":"PrincipalFQN"}],"Rows":[
        ["Database 11110007 Viewer","aadapp=11110004-0000-4000-8000-000000000004;00000000"]]}]}
        """;

        var principals = KustoDatabasePrincipals.Parse(response);

        Assert.NotNull(principals);
        Assert.True(KustoDatabasePrincipals.Holds(principals!, "11110004-0000-4000-8000-000000000004", "viewers"));
        Assert.False(KustoDatabasePrincipals.Holds(principals!, "11110003-0000-4000-8000-000000000003", "viewers"));
    }
}
