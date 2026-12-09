namespace maas.Data;

// Azure Data Explorer authenticates every cluster against this one resource, so no cluster's own URI is needed for a token.
// Its own file so eve-functions and eve-tests can link it without the desktop's Kusto stores, which hold an HttpClient and a credential.
public static class DataExplorerScopes
{
    public const string Kusto = "https://api.kusto.windows.net/.default";
}
