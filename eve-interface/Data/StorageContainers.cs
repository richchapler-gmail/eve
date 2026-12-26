namespace maas.Data;

// The name of a container in the function app's storage account, as the deploy makes it and the app opens it, so the two never differ.
// decision-test-copies-share-one-storage-account
public static class StorageContainers
{
    // The prefix of an instance that shares another's account, written by the deploy; unset where the account is its own.
    public const string PrefixSetting = "MAAS_CONTAINER_PREFIX";

    // Data Explorer's hourly Parquet copy, written by the cluster and read by the home backup.
    public const string Export = "export";

    public static string Named(string name, string? prefix) => string.IsNullOrWhiteSpace(prefix) ? name : $"{prefix.Trim()}-{name}";
}
