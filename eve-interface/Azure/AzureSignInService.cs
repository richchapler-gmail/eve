using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using Azure.Identity;
using Azure.Identity.Broker;
using maas.Deploy;
using Windows.Storage;

namespace maas.Azure;

public sealed class AzureAuthService
{
    // Not AZURE_CLIENT_ID, which Azure.Identity reads as the client to sign in as; this one only names the function app's API.
    public const string FunctionAppClientIdVariable = "MAAS_FUNCTION_APP_CLIENT_ID";

    private readonly string[] _managementScopes = ["https://management.azure.com/.default"];
    private readonly Dictionary<string, SignInOnceCredential> _interactiveCredentials = new(StringComparer.OrdinalIgnoreCase);

    // Every call the desktop makes is made as the signed-in person, through the Azure CLI public client, which the
    // application registration pre-authorizes for its scope: eve-documentation/DECISIONS.md#decision-callers-sign-in-as-themselves.
    private const string FoundryInteractiveClientId = ApplicationApiExposure.DesktopSignInClientId;
    private const string FoundryScope = "https://ai.azure.com/.default";
    private const string FoundryTokenCacheName = "eve-foundry";

    // The person's credential, null until someone has signed in; nothing in the desktop signs in as an application.
    public TokenCredential? Credential { get; private set; }
    public TokenCredential? FoundryCredential { get; private set; }
    public AccessToken? LastToken { get; private set; }
    public AccessToken? LastFoundryToken { get; private set; }
    // The application registration's client id: the API the desktop asks your token for, not an identity it signs in as.
    public string? ApiClientId { get; private set; }
    public string? TenantId { get; private set; }
    public string? FoundryTenantId { get; private set; }
    public string? FoundrySignedInUser { get; private set; }

    // Role assignments need the principal object id rather than the UPN. Entra carries it as
    // the first segment of the home account id, formatted as {objectId}.{tenantId}.
    public string? SignedInObjectId { get; private set; }
    public AppSettingsConfig AppSettings { get; private set; } = AppSettingsConfig.Default;
    public LocalAuthConfig? LocalConfig { get; private set; }

    public async Task AuthenticateAsync(
        Action<string>? statusCallback = null,
        CancellationToken cancellationToken = default,
        bool allowInteractive = false)
    {
        AppSettings = LoadAppSettingsConfig();
        var config = LoadLocalAuthConfig();
        LocalConfig = config;
        TenantId = GetSetting("AZURE_TENANT_ID") ?? config?.TenantId;
        ApiClientId = GetSetting(FunctionAppClientIdVariable) ?? config?.ClientId;

        await AuthenticateFoundryAsync(config, statusCallback, cancellationToken, allowInteractive);

        // One credential for everything: Data Explorer, the Event Hub, the function app and Foundry all see the person.
        // Wrapped once, so every client shares one gate and a sign-in the first call needs is asked for once, not once per client.
        Credential = FoundryCredential is null ? null : CachingTokenCredential.Wrap(FoundryCredential);
        LastToken = null;

        if (Credential is null)
        {
            statusCallback?.Invoke("Nobody is signed in yet, so the read paths, the log sink and the functions stay off. Run a Deploy row to sign in.");
            return;
        }

        if (string.IsNullOrWhiteSpace(ApiClientId))
            statusCallback?.Invoke("No application registration is recorded yet, so the functions cannot be called. Deploy the Azure Application Registration step.");

        statusCallback?.Invoke($"Signed in as {FoundrySignedInUser ?? "unknown"}; every call is made as you. TenantId={FoundryTenantId}");

        // Force token acquisition now so later Azure calls don't fail unexpectedly.
        LastToken = await Credential.GetTokenAsync(new TokenRequestContext(_managementScopes), cancellationToken);
    }

    // Interactive Entra sign-in, with the record cached on disk so the prompt is a one-time cost.
    private async Task AuthenticateFoundryAsync(
        LocalAuthConfig? config,
        Action<string>? statusCallback,
        CancellationToken cancellationToken,
        bool allowInteractive)
    {
        string? foundryTenantId =
            GetSetting("MAAS_FOUNDRY_TENANT_ID") ??
            config?.FoundryTenantId ??
            config?.TenantId ??
            TenantId;

        AuthenticationRecord? authenticationRecord = string.IsNullOrWhiteSpace(foundryTenantId)
            ? null
            : LoadAuthenticationRecord(TenantRecordPath(foundryTenantId));

        switch (StartupAuthenticationPolicy.Decide(foundryTenantId, authenticationRecord is not null, allowInteractive))
        {
            case StartupAuthenticationAction.MissingTenant:
                FoundryTenantId = null;
                FoundryCredential = null;
                statusCallback?.Invoke("No tenant is configured. Set tenantId or foundryTenantId in appsettings.json before signing in.");
                return;

            case StartupAuthenticationAction.DeferSignIn:
                FoundryTenantId = foundryTenantId;
                FoundryCredential = null;
                statusCallback?.Invoke("No saved user sign-in is available. Run a Deploy row to sign in when you are ready.");
                return;
        }

        FoundryTenantId = foundryTenantId;

        // The same credential the deploy and every call use, so one sign-in serves them all.
        var credential = UserCredentialFor(foundryTenantId!);
        FoundryCredential = credential;

        var context = new TokenRequestContext([FoundryScope]);
        bool saved = credential.Record is not null;

        try
        {
            if (credential.Record is null)
            {
                statusCallback?.Invoke($"Sign-in required for tenant {foundryTenantId}.");
                await credential.SignInAsync(context, cancellationToken);
            }

            LastFoundryToken = await credential.GetTokenAsync(context, cancellationToken);
        }
        catch (AuthenticationFailedException)
        {
            // A saved sign-in that no longer works is asked for again once, rather than left for a Deploy row to find.
            if (!allowInteractive || !saved || !await SignInAgainAsync(credential, context, statusCallback, cancellationToken))
            {
                SignInLapsed(statusCallback);
                return;
            }
        }

        FoundrySignedInUser = credential.Record?.Username;
        SignedInObjectId = credential.Record is { } signedIn ? ExtractObjectId(signedIn) : null;

        statusCallback?.Invoke($"Foundry calls use interactive Entra sign-in. User={FoundrySignedInUser ?? "unknown"}; TenantId={foundryTenantId}");
    }

    // No sign-in to act as, and why, so the header offers Sign In.
    private void SignInLapsed(Action<string>? statusCallback)
    {
        FoundryCredential = null;
        FoundrySignedInUser = null;
        SignedInObjectId = null;
        LastFoundryToken = null;
        statusCallback?.Invoke("The saved sign-in is no longer valid. Run a Deploy row to sign in again.");
    }

    // One prompt for a saved sign-in that has lapsed; true when it worked and the token is read.
    private async Task<bool> SignInAgainAsync(SignInOnceCredential credential, TokenRequestContext context, Action<string>? statusCallback, CancellationToken cancellationToken)
    {
        try
        {
            statusCallback?.Invoke("Sign-in expired: signing in again");
            await credential.SignInAsync(context, cancellationToken);
            LastFoundryToken = await credential.GetTokenAsync(context, cancellationToken);
            return true;
        }
        catch (AuthenticationFailedException)
        {
            return false;
        }
    }

    // Interactive user credential for a tenant, so deploy steps act as the signed-in person; the same instance startup uses.
    public async Task<TokenCredential> GetInteractiveCredentialAsync(string tenantId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(tenantId))
            throw new InvalidOperationException("A tenant is required for interactive sign-in.");

        var credential = UserCredentialFor(tenantId);
        await credential.GetTokenAsync(new TokenRequestContext(_managementScopes), cancellationToken);
        return credential;
    }

    // One credential per tenant for the life of the app, carrying the saved record, so every caller shares one sign-in.
    private SignInOnceCredential UserCredentialFor(string tenantId)
    {
        tenantId = tenantId.Trim();

        if (_interactiveCredentials.TryGetValue(tenantId, out var existing))
            return existing;

        string recordPath = TenantRecordPath(tenantId);
        var record = LoadAuthenticationRecord(recordPath);

        // Never prompts by itself; SignInOnceCredential decides when the one prompt happens, and falls back to the browser once if the broker fails.
        bool broker = !SignsInByBrowser(tenantId);
        var inner = new InteractiveBrowserCredential(SignInOptions(tenantId, record, disableAutomaticAuthentication: true, broker));
        var fallback = broker ? new InteractiveBrowserCredential(SignInOptions(tenantId, record, disableAutomaticAuthentication: true, broker: false)) : null;
        var credential = new SignInOnceCredential(inner, saved => SaveAuthenticationRecord(recordPath, saved), fallback, () => LocalSetting.Write(BrowserSignInSettingName(tenantId), "true")).WithRecord(record);

        _interactiveCredentials[tenantId] = credential;
        return credential;
    }

    private static string? ExtractObjectId(AuthenticationRecord record)
    {
        string? homeAccountId = record.HomeAccountId;
        if (string.IsNullOrWhiteSpace(homeAccountId))
            return null;

        int separator = homeAccountId.IndexOf('.');
        return separator > 0 ? homeAccountId[..separator] : homeAccountId;
    }

    // The signed-in user, for callers that must never prompt: null rather than a browser prompt, because a probe runs on tab load.
    // DisableAutomaticAuthentication makes that hold; without a usable record it throws AuthenticationRequiredException, which the probe reports as unconfirmed.
    public TokenCredential? TryGetSilentUserCredential(string? tenantId)
    {
        if (string.IsNullOrWhiteSpace(tenantId))
            return null;

        tenantId = tenantId.Trim();

        // Already warm, because a deploy ran in this session.
        if (_interactiveCredentials.TryGetValue(tenantId, out var cached))
            return cached;

        var record = LoadAuthenticationRecord(TenantRecordPath(tenantId));

        // No record means nobody has ever signed in for this tenant on this machine. There is no
        // silent path to invent, so the caller falls back to whatever else it has.
        if (record == null)
            return null;

        return new InteractiveBrowserCredential(SignInOptions(tenantId, record, disableAutomaticAuthentication: true, broker: !SignsInByBrowser(tenantId)));
    }

    // Set when the broker failed for a tenant, so its saved sign-in is read back from the browser's cache it was made in.
    private static string BrowserSignInSettingName(string tenantId) => $"MAAS_SIGN_IN_BY_BROWSER_{tenantId}";

    private static bool SignsInByBrowser(string tenantId)
        => string.Equals(LocalSetting.Read(BrowserSignInSettingName(tenantId)), "true", StringComparison.OrdinalIgnoreCase);

    // The window sign-in prompts are parented to, set by MainWindow once it has a handle; zero until then.
    public Func<IntPtr> SignInWindow { get; set; } = () => IntPtr.Zero;

    // Through the Windows account broker when asked and the window is known, so a prompt is Windows' own dialog over the app; otherwise a browser tab.
    // Not the default Windows account: that can be a different tenant's work account, and the saved record already names who signed in.
    private InteractiveBrowserCredentialOptions SignInOptions(string tenantId, AuthenticationRecord? record, bool disableAutomaticAuthentication, bool broker)
    {
        IntPtr window = broker ? SignInWindow() : IntPtr.Zero;

        InteractiveBrowserCredentialOptions options = window == IntPtr.Zero
            ? new InteractiveBrowserCredentialOptions()
            : new InteractiveBrowserCredentialBrokerOptions(window) { UseDefaultBrokerAccount = false };

        options.TenantId = tenantId;
        options.ClientId = FoundryInteractiveClientId;
        options.TokenCachePersistenceOptions = new TokenCachePersistenceOptions { Name = FoundryTokenCacheName };
        options.AuthenticationRecord = record;
        options.DisableAutomaticAuthentication = disableAutomaticAuthentication;
        return options;
    }

    private static string GetAuthenticationRecordPath(string fileName)
    {
        string directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "eve");

        Directory.CreateDirectory(directory);
        return Path.Combine(directory, fileName);
    }

    private static AuthenticationRecord? LoadAuthenticationRecord(string path)
    {
        try
        {
            if (!File.Exists(path))
                return null;

            using var stream = File.OpenRead(path);
            return AuthenticationRecord.Deserialize(stream);
        }
        catch
        {
            return null;
        }
    }

    private static void SaveAuthenticationRecord(string path, AuthenticationRecord record)
    {
        using var stream = File.Create(path);
        record.Serialize(stream);
    }

    // Forgets who signed in, so the next start asks again; the token cache is left, since without a record nothing reads it silently.
    public void ForgetSignIn()
    {
        if (!string.IsNullOrWhiteSpace(FoundryTenantId))
        {
            string path = TenantRecordPath(FoundryTenantId);
            if (File.Exists(path))
                File.Delete(path);
        }

        Credential = null;
        FoundryCredential = null;
        FoundrySignedInUser = null;
    }

    // One record per tenant, shared by startup, Deploy and the silent probes, so whoever signs in once is who every path finds.
    private static string TenantRecordPath(string tenantId)
        => GetAuthenticationRecordPath($"azure-auth-record-{tenantId.Trim()}.json");

    // Re-reads appsettings.json and eve-deploy.result.json from disk, so the app sees a deployment that just ran.
    public void ReloadConfig()
    {
        AppSettings = LoadAppSettingsConfig();
        LocalConfig = LoadLocalAuthConfig();
    }

    private static string? GetSetting(string name)
    {
        if (LocalSetting.Read(name) is { } localValue && !string.IsNullOrWhiteSpace(localValue))
            return localValue;

        return Environment.GetEnvironmentVariable(name);
    }

    // The tracked file with appsettings.local.json laid over it, so a prefix declared locally names the deployment.
    private static AppSettingsConfig LoadAppSettingsConfig()
    {
        var layered = DeclaredSettings.LoadLayered(DeclaredSettings.FindPath());
        if (layered.Problem is not null || layered.Root.Count == 0)
            return LoadJsonConfig<AppSettingsConfig>("appsettings.json") ?? AppSettingsConfig.Default;

        return layered.Root.Deserialize<AppSettingsConfig>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? AppSettingsConfig.Default;
    }

    // Reads the declared and discovered sections as one view: eve-documentation/DECISIONS.md#decision-one-key-one-home-in-the-deploy-state-file.
    private static LocalAuthConfig? LoadLocalAuthConfig()
    {
        var snapshot = DeployState.Load();
        var flat = snapshot.Flatten(out var conflicts);

        if (conflicts.Count > 0)
        {
            // A key in both homes means a writer put it in the wrong one; the declared copy cannot be regenerated so it is kept, and the conflict is surfaced.
            Debug.WriteLine($"{DeployState.FileName} and {DeclaredSettings.FileName} both have {LogDetail.Plural(conflicts.Count, "key")}, and the declared value was used: {string.Join(", ", conflicts)}");
        }

        return flat.Count == 0
            ? null
            : JsonSerializer.Deserialize<LocalAuthConfig>(flat, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });
    }

    private static T? LoadJsonConfig<T>(string fileName)
        where T : class
    {
        if (RepositoryFolder.FindUpward(fileName) is not { } folder)
            return null;

        using var stream = File.OpenRead(Path.Combine(folder, fileName));
        return JsonSerializer.Deserialize<T>(stream, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        });
    }

    public sealed record AppSettingsConfig(
        string? AzureRegion,
        string? AppRegistrationPrefix,
        string? FoundryAccountPrefix,
        string? FoundryProjectName,
        FoundryModelDeploymentConfig[]? FoundryModelDeployments,

        // The prefix every resource is named from, read from appsettings.json like every other prefix.
        string? PermanentPrefix)
    {
        public static AppSettingsConfig Default { get; } = new(
            "westus3",
            "appregistration",
            "foundry",
            "proj-default",
            [],
            "eve");
    }

    public sealed record FoundryModelDeploymentConfig(
        string? Name,
        string? ModelFormat,
        string? ModelName,
        string? ModelVersion,
        string? SkuName,
        int? Capacity);

    // Only what something actually reads; a property nothing consumes would read as a supported input.
    public sealed record LocalAuthConfig(
        string? TenantId,
        string? ClientId,
        string? DataExplorerTranscriptsTable,
        string? FoundryTenantId,

        // Which subscription eve runs in, declared like the tenant beside it rather than sliced out of foundryAccountId, which is a by-product of the last deployment.
        string? SubscriptionId,

        string? FoundryAccountId,
        string? FoundryAccountName,
        string? FoundryProjectName,
        string? FoundryHost,
        string? AppUserId,

        // Declared rather than composed, because a storage account name is unique across all of Azure and no name the engine picks can be guaranteed available.
        // See eve-documentation/DECISIONS.md#decision-the-storage-account-is-created-under-the-declared-name.
        string? StorageAccountName,

        string? CallHandlerId,

        // Values the user typed into a Deploy page field. Kept apart from the values a deployment
        // captured so an edit can outrank them, and so a deployment can clear the edit it replaces.
        Dictionary<string, string>? Overrides);
}
