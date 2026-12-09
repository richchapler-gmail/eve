using maas.Azure;
using maas.Deploy;
using Azure.Core;
using Azure.Identity;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace maas.Tests;

public sealed class StartupAuthenticationPolicyTests
{
    // With nothing deployed there is no error to report, and a caller that may not ask waits to sign in rather than opening a prompt.
    [Fact]
    public void BareMetalStartupWithNoDeployStateDefersSignInWithoutAnError()
    {
        var deployState = DeployState.LoadFrom(null);
        var action = StartupAuthenticationPolicy.Decide("tenant", hasAuthenticationRecord: false, allowInteractive: false);

        Assert.Null(deployState.Problem);
        Assert.Empty(deployState.Discovered);
        Assert.Equal(StartupAuthenticationAction.DeferSignIn, action);
    }

    // With no tenant set, startup does not try to sign in, since there is nowhere to sign in to.
    [Fact]
    public void StartupWithoutATenantDoesNotAttemptSignIn()
    {
        Assert.Equal(
            StartupAuthenticationAction.MissingTenant,
            StartupAuthenticationPolicy.Decide(null, hasAuthenticationRecord: false, allowInteractive: false));
    }

    // Signing in on request with no saved account opens the browser, so the person is asked rather than refused.
    [Fact]
    public void ExplicitAuthenticationOpensTheBrowserWhenNoRecordExists()
    {
        Assert.Equal(
            StartupAuthenticationAction.OpenBrowser,
            StartupAuthenticationPolicy.Decide("tenant", hasAuthenticationRecord: false, allowInteractive: true));
    }

    // Confirm and Deploy sign the person in once when no one is cached, so Deploy runs as a person and not as the app.
    [Fact]
    public async Task ConfirmAndDeployAcquireAUserCredentialWhenNoUserIsCached()
    {
        var signedInUser = new object();
        int browserSignIns = 0;

        object result = await DeploymentUserCredentialPolicy.GetForActionAsync<object>(
            _ =>
            {
                browserSignIns++;
                return Task.FromResult(signedInUser);
            },
            CancellationToken.None);

        Assert.Same(signedInUser, result);
        Assert.Equal(1, browserSignIns);
    }

    // Probes require a signed-in person and refuse without one, so a readback never quietly runs with the app's own rights.
    [Fact]
    public void AzureAndGraphProbesNeverFallBackToTheApplicationCredential()
    {
        var cachedUser = new object();
        object result = DeploymentUserCredentialPolicy.RequireUserCredential<object>(
            () => cachedUser,
            "A signed-in user is required.");

        Assert.Same(cachedUser, result);
        Assert.Throws<InvalidOperationException>(() =>
            DeploymentUserCredentialPolicy.RequireUserCredential<object>(
                () => null,
                "A signed-in user is required."));
    }
}

public sealed class EveAccessTests
{
    // Nobody signed out sees a page, since nothing runs until someone has signed in.
    [Fact]
    public void SignedOutSeesNothing()
        => Assert.Equal(EveAccessLevel.None, EveAccess.For(false, "alex@contoso.com", Admins));

    private static readonly string[] Admins = ["alex@contoso.com"];

    // An administrator sees Build, Test and Deploy, whatever case Entra kept their names in.
    [Fact]
    public void AnAdministratorSeesEveryPage()
        => Assert.Equal(EveAccessLevel.Administrator, EveAccess.For(true, "Alex@Contoso.com", Admins));

    // Anyone else let in, as Sam would be, is signed in and sees no page.
    [Fact]
    public void AnyoneElseSignedInIsNoAdministrator()
        => Assert.Equal(EveAccessLevel.SignedIn, EveAccess.For(true, "sam@contoso.com", Admins));

    // The tracked files name no administrator; only a local settings file does.
    [Fact]
    public void NoAdministratorIsDeclaredUnderTests()
        => Assert.Empty(EveAccess.Administrators());

    // A clone with no administrator list opens every page to whoever signed in on it, so eve never loads to nothing.
    [Fact]
    public void WithNoListTheSignedInPersonIsAdministrator()
        => Assert.Equal(EveAccessLevel.Administrator, EveAccess.For(true, "sam@contoso.com", []));

    // A sign-in that names nobody is not an administrator.
    [Fact]
    public void ANamelessSignInIsNoAdministrator()
        => Assert.Equal(EveAccessLevel.SignedIn, EveAccess.For(true, null, Admins));

    // A broker that cannot hold the account hands the one sign-in to the browser, says so once, and the browser's record is the one saved.
    [Fact]
    public async Task ABrokerThatFailsFallsBackToTheBrowserOnce()
    {
        var browserRecord = await RecordFor("someone@contoso.example");
        var broker = new FakeSignIn(null);
        var browser = new FakeSignIn(browserRecord);
        AuthenticationRecord? saved = null;
        int fellBack = 0;

        var credential = new SignInOnceCredential(broker, record => saved = record, browser, () => fellBack++);
        await credential.SignInAsync(new TokenRequestContext(["scope"]), CancellationToken.None);
        await credential.SignInAsync(new TokenRequestContext(["scope"]), CancellationToken.None);

        Assert.Equal(1, broker.Prompts);
        Assert.Equal(2, browser.Prompts);
        Assert.Equal(1, fellBack);
        Assert.Same(browserRecord, saved);
    }

    // With no fallback, as for a tenant already on the browser, a failed prompt is the caller's to handle.
    [Fact]
    public async Task ASignInWithNoFallbackLetsTheFailureThrough()
    {
        var credential = new SignInOnceCredential(new FakeSignIn(null), _ => { });
        await Assert.ThrowsAsync<AuthenticationFailedException>(() => credential.SignInAsync(new TokenRequestContext(["scope"]), CancellationToken.None));
    }

    private static Task<AuthenticationRecord> RecordFor(string username)
        => AuthenticationRecord.DeserializeAsync(new MemoryStream(Encoding.UTF8.GetBytes(
            $$"""{"username":"{{username}}","authority":"login.microsoftonline.com","homeAccountId":"object.tenant","tenantId":"tenant","clientId":"client","version":"1.0"}""")));

    // A prompt that answers with a record, or fails as the broker does when Windows cannot hold the account.
    private sealed class FakeSignIn(AuthenticationRecord? record) : InteractiveBrowserCredential
    {
        public int Prompts { get; private set; }

        public override Task<AuthenticationRecord> AuthenticateAsync(TokenRequestContext requestContext, CancellationToken cancellationToken = default)
        {
            Prompts++;
            return record is null
                ? Task.FromException<AuthenticationRecord>(new AuthenticationFailedException("AADSTS50197: could not find the user"))
                : Task.FromResult(record);
        }
    }
}
