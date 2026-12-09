using System;
using maas.Deploy;
using Windows.Storage;

namespace maas.Azure;

// Where a resolved configuration value came from; every lookup reports its winner rather than collapsing the chain.
public enum ConfigurationOrigin
{
    Missing,
    UserProfile,
    EnvironmentVariable,
    LocalConfigFile,
    AppSettings,
    HardcodedConstant,
    RuntimeResolved,
    CodeDefault
}

public sealed record ConfigurationValue(string? Value, ConfigurationOrigin Origin)
{
    public bool HasValue => !string.IsNullOrWhiteSpace(Value);

    public string SourceLabel => Origin switch
    {
        ConfigurationOrigin.UserProfile => "Windows user profile",
        ConfigurationOrigin.EnvironmentVariable => "environment variable",
        // Declared values live in appsettings.json and discovered values in eve-deploy.result.json; the label names whichever the origin means.
        ConfigurationOrigin.LocalConfigFile => $"{DeclaredSettings.FileName} or {maas.Deploy.DeployState.FileName}",
        ConfigurationOrigin.AppSettings => "appsettings.json",
        ConfigurationOrigin.HardcodedConstant => "hardcoded constant",
        ConfigurationOrigin.RuntimeResolved => "runtime-resolved",
        ConfigurationOrigin.CodeDefault => "code default",
        _ => "not configured"
    };

    public static ConfigurationValue Missing { get; } = new(null, ConfigurationOrigin.Missing);

    public static ConfigurationValue Runtime(string? value) =>
        string.IsNullOrWhiteSpace(value) ? Missing : new(value, ConfigurationOrigin.RuntimeResolved);
}

// Single accessor for every configuration read the Deploy page surfaces, mirroring the app's startup precedence.
public sealed class ConfigurationInspector
{
    private readonly AzureAuthService _authService;

    public ConfigurationInspector(AzureAuthService authService)
    {
        _authService = authService;
    }

    // Identity settings: Windows user profile, then environment, then the local config file, as in AzureAuthService.GetSetting.
    public ConfigurationValue ResolveIdentity(string key, Func<AzureAuthService.LocalAuthConfig, string?> fromLocalConfig)
    {
        string? profileValue = ReadUserProfile(key);
        if (!string.IsNullOrWhiteSpace(profileValue))
            return new ConfigurationValue(profileValue, ConfigurationOrigin.UserProfile);

        string? environmentValue = Environment.GetEnvironmentVariable(key);
        if (!string.IsNullOrWhiteSpace(environmentValue))
            return new ConfigurationValue(environmentValue, ConfigurationOrigin.EnvironmentVariable);

        var localConfig = _authService.LocalConfig;
        string? localValue = localConfig == null ? null : fromLocalConfig(localConfig);
        if (!string.IsNullOrWhiteSpace(localValue))
            return new ConfigurationValue(localValue, ConfigurationOrigin.LocalConfigFile);

        return ConfigurationValue.Missing;
    }

    // Service settings: environment variable, then the local config file, then any
    // hardcoded default baked into the null-coalescing chain at the call site.
    public ConfigurationValue Resolve(string key, Func<AzureAuthService.LocalAuthConfig, string?> fromLocalConfig, string? codeDefault = null)
    {
        string? environmentValue = Environment.GetEnvironmentVariable(key);
        if (!string.IsNullOrWhiteSpace(environmentValue))
            return new ConfigurationValue(environmentValue, ConfigurationOrigin.EnvironmentVariable);

        var localConfig = _authService.LocalConfig;
        string? localValue = localConfig == null ? null : fromLocalConfig(localConfig);
        if (!string.IsNullOrWhiteSpace(localValue))
            return new ConfigurationValue(localValue, ConfigurationOrigin.LocalConfigFile);

        if (!string.IsNullOrWhiteSpace(codeDefault))
            return new ConfigurationValue(codeDefault, ConfigurationOrigin.CodeDefault);

        return ConfigurationValue.Missing;
    }

    private static string? ReadUserProfile(string key)
    {
        try
        {
            return LocalSetting.Read(key);
        }
        catch
        {
            return null;
        }
    }
}
