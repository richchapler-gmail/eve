using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using global::Azure.Core;
using global::Azure.Identity;

namespace maas.Azure;

// The person's one browser sign-in on this device, its record in %LOCALAPPDATA%\eve and its tokens in the "eve-foundry" cache, read by the desktop
// and by eve-deploy for the service: eve-documentation/DECISIONS.md#decision-the-desktop-writes-its-sign-in-where-the-service-reads-it.
public static class PersonSignIn
{
    public const string TokenCacheName = "eve-foundry";
    private static readonly string[] ManagementScopes = ["https://management.azure.com/.default"];

    // Through the browser alone, as the Azure CLI public client the application registration pre-authorizes:
    // eve-documentation/DECISIONS.md#decision-callers-sign-in-as-themselves, #platform-the-windows-account-broker-cannot-always-add-an-account.
    public static InteractiveBrowserCredentialOptions Options(string tenantId, AuthenticationRecord? record, bool disableAutomaticAuthentication) => new()
    {
        TenantId = tenantId.Trim(),
        ClientId = maas.Deploy.ApplicationApiExposure.DesktopSignInClientId,
        TokenCachePersistenceOptions = new TokenCachePersistenceOptions { Name = TokenCacheName },
        AuthenticationRecord = record,
        DisableAutomaticAuthentication = disableAutomaticAuthentication,
    };

    // One record per tenant, so whoever signs in once is who every path finds.
    public static string RecordPath(string tenantId)
    {
        string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "eve");
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, $"azure-auth-record-{tenantId.Trim()}.json");
    }

    public static AuthenticationRecord? LoadRecord(string path)
    {
        try
        {
            if (!File.Exists(path))
                return null;
            using var stream = File.OpenRead(path);
            return AuthenticationRecord.Deserialize(stream);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static void SaveRecord(string path, AuthenticationRecord record)
    {
        using var stream = File.Create(path);
        record.Serialize(stream);
    }

    // Never prompts: null when nobody has signed in here, and AuthenticationRequiredException, an unavailable credential, once the sign-in has expired.
    public static TokenCredential? Silent(string tenantId)
        => LoadRecord(RecordPath(tenantId)) is { } record
            ? new InteractiveBrowserCredential(Options(tenantId, record, disableAutomaticAuthentication: true))
            : null;

    // Opens the browser sign-in and keeps who signed in, for the tray's Sign In.
    public static async Task<AuthenticationRecord> SignInAsync(string tenantId, CancellationToken cancellationToken)
    {
        var credential = new InteractiveBrowserCredential(Options(tenantId, record: null, disableAutomaticAuthentication: false));
        var record = await credential.AuthenticateAsync(new TokenRequestContext(ManagementScopes), cancellationToken).ConfigureAwait(false);
        SaveRecord(RecordPath(tenantId), record);
        return record;
    }
}
