using System;
using System.IO;

namespace maas.Deploy;

// What Deploy All publishes, as one fingerprint, so a build knows whether Azure already runs it: eve-documentation/DECISIONS.md#decision-github-and-eve-service-deploy-and-the-desktop-does-not
internal static class DeploySource
{
    private const string SolutionFileName = "eve.slnx";

    // The function app with every file it links, and eve-interface/Deploy, which holds every template, schema, pipeline and the steps that publish them.
    public static string Fingerprint(string root)
        => SourceFingerprint.ShortOfProject(Path.Combine(root, "eve-functions", "eve-functions.csproj"), SourceFingerprint.BuildOutputDirectories)
           + "-" + SourceFingerprint.Short(Path.Combine(root, "eve-interface", "Deploy"), SourceFingerprint.BuildOutputDirectories);

    // Null outside the repository or when the source cannot be read, so no deploy is started on a guess.
    public static string? Fingerprint()
    {
        string? root = RepositoryFolder.FindUpward(SolutionFileName);
        if (root is null)
            return null;
        try
        {
            return Fingerprint(root);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or System.Xml.XmlException)
        {
            return null;
        }
    }

    // A deploy is due when the source differs from the last one deployed whole; never deployed counts as differing.
    public static bool IsDue(string? current, string? lastDeployed)
        => current is not null && !string.Equals(current, lastDeployed, StringComparison.Ordinal);
}
