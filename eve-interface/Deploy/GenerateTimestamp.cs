using System;
using System.Globalization;


namespace maas.Deploy;

// The deployment timestamp is pure .NET and identifies a run; it names nothing in Azure or on disk.
// Its consumers are the deployment state file and the row saying which deployment a held value came from.
public static class GenerateTimestamp
{
    // To the second, because an identical image tag creates no new revision; in UTC, because local time is not monotonic.
    public const string Format = "yyyyMMddHHmmss";

    public static string Generate() => DateTime.UtcNow.ToString(Format, CultureInfo.InvariantCulture);
}
