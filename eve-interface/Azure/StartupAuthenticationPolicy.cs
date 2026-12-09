namespace maas.Azure;

public enum StartupAuthenticationAction
{
    MissingTenant,
    DeferSignIn,
    UseCachedRecord,
    OpenBrowser
}

public static class StartupAuthenticationPolicy
{
    public static StartupAuthenticationAction Decide(string? tenantId, bool hasAuthenticationRecord, bool allowInteractive)
    {
        if (string.IsNullOrWhiteSpace(tenantId))
            return StartupAuthenticationAction.MissingTenant;

        if (hasAuthenticationRecord)
            return StartupAuthenticationAction.UseCachedRecord;

        return allowInteractive
            ? StartupAuthenticationAction.OpenBrowser
            : StartupAuthenticationAction.DeferSignIn;
    }
}
