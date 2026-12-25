using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using maas.Diagnostics;


namespace maas.Deploy;

// The managed identity GitHub signs in as to run the steps that have moved off the desktop, trusting only this repository's main branch, so no
// password is stored. Its roles are the Role Assignment GitHub Deploy rows'. decision-deploy-all-moves-to-github-one-step-at-a-time
// Run for a test copy it makes the copy's own, which trusts the test environment and never main, in the live eve's group, where the copy may not
// write it and so cannot add a trust of its own. decision-each-test-copy-signs-in-as-itself
public sealed class DeployGitHubDeployIdentity : IDeployStep
{
    public const string StepId = "github-deploy-identity";
    public const string TestCopyStepId = "test-deploy-own-identity";
    public const string CredentialName = "main";
    public const string TestCredentialName = "test";
    public const string Issuer = "https://token.actions.githubusercontent.com";

    private static string TemplateResource(DeployContext context) => context.SharesParents ? "eve.Deploy.test-copy-identity.json" : "eve.Deploy.github-deploy-identity.json";
    private const string ApiVersion = "2023-01-31";

    private readonly Func<string, TokenCredential> _credentialFactory;
    private readonly Func<string?> _repository;
    private static readonly HttpClient GitHub = CreateGitHubClient();
    private static string? _subject;

    // repository reads owner/name from the clone, so no account name is written into a tracked file.
    public DeployGitHubDeployIdentity(Func<string, TokenCredential> credentialFactory, Func<string?>? repository = null)
    {
        _credentialFactory = credentialFactory;
        _repository = repository ?? RepositoryOfClone;
    }

    public string Id => StepId;

    public string? DeployResultKey => "gitHubDeployIdentity";

    public string? ExpectedName(DeployContext context) => IdentityName(context);

    public TimeSpan ProbeTimeout => TimeSpan.FromSeconds(60);

    public static string IdentityName(DeployContext context) => $"{context.PermanentPrefix}{AzureResourceCodes.ManagedIdentity}";

    public static string IdentityResourceId(DeployContext context) => DeployManifest.ArmIdFor(StepId, context);

    // How GitHub names the repository's main branch in the token it hands Azure: each name followed by its immutable id.
    // platform-github-names-a-repository-by-its-ids-in-a-token
    public static string Subject(string repository, long ownerId, long repositoryId)
    {
        string[] parts = repository.Split('/');
        return $"repo:{parts[0]}@{ownerId}/{parts[1]}@{repositoryId}:ref:refs/heads/main";
    }

    // The test environment a dated branch deploys through, named the same way, so no branch name needs trusting.
    public static string TestSubject(string mainSubject) => mainSubject.Replace(":ref:refs/heads/main", ":environment:test", StringComparison.Ordinal);

    // The ids from GitHub's public description of the repository, {"id":…,"owner":{"id":…}}.
    public static string SubjectFromRepositoryJson(string repository, string json)
    {
        using var document = JsonDocument.Parse(json);
        return Subject(repository, document.RootElement.GetProperty("owner").GetProperty("id").GetInt64(), document.RootElement.GetProperty("id").GetInt64());
    }

    private static HttpClient CreateGitHubClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("maas-deploy");
        return client;
    }

    // Kept on disk for a day, since each person run is a new process and GitHub allows sixty unsigned reads an hour from one address.
    // platform-github-allows-sixty-unsigned-api-reads-an-hour
    public static readonly TimeSpan SubjectKeptFor = TimeSpan.FromDays(1);

    // GitHub's own run is told the ids, so a deploy never waits on an unsigned read an address shared with strangers may be refused.
    public static string? SubjectOnGitHub(string repository, Func<string, string?> variable)
        => string.Equals(variable("GITHUB_REPOSITORY"), repository, StringComparison.OrdinalIgnoreCase)
           && long.TryParse(variable("GITHUB_REPOSITORY_OWNER_ID"), out long ownerId) && long.TryParse(variable("GITHUB_REPOSITORY_ID"), out long repositoryId)
            ? Subject(variable("GITHUB_REPOSITORY")!, ownerId, repositoryId)
            : null;

    public static async Task<string> SubjectOfAsync(string repository, CancellationToken cancellationToken)
    {
        if (_subject is { } known)
            return known;
        if (SubjectOnGitHub(repository, Environment.GetEnvironmentVariable) is { } told)
            return _subject = told;
        string path = SubjectFilePath(repository);
        string? kept = File.Exists(path) ? File.ReadAllText(path) : null;
        DateTime written = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
        if (KeptSubject(kept, repository, written, DateTime.UtcNow, requireFresh: true) is { } fresh)
            return _subject = fresh;
        try
        {
            string json = await GitHub.GetStringAsync($"https://api.github.com/repos/{repository}", cancellationToken);
            _subject = SubjectFromRepositoryJson(repository, json);
        }
        catch (HttpRequestException) when (KeptSubject(kept, repository, written, DateTime.UtcNow, requireFresh: false) is not null)
        {
            return _subject = KeptSubject(kept, repository, written, DateTime.UtcNow, requireFresh: false)!;
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, _subject);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
        return _subject;
    }

    public static string SubjectFilePath(string repository)
        => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "eve", $"github-subject-{repository.Replace('/', '-')}.txt");

    // The kept subject when it names this repository's main branch, and when fresh is asked, was written within SubjectKeptFor; null otherwise.
    public static string? KeptSubject(string? text, string repository, DateTime writtenUtc, DateTime nowUtc, bool requireFresh)
    {
        string subject = text?.Trim() ?? string.Empty;
        string[] parts = repository.Split('/');
        if (parts.Length != 2
            || !subject.StartsWith($"repo:{parts[0]}@", StringComparison.OrdinalIgnoreCase)
            || !subject.Contains($"/{parts[1]}@", StringComparison.OrdinalIgnoreCase)
            || !subject.EndsWith(":ref:refs/heads/main", StringComparison.Ordinal))
            return null;
        return requireFresh && nowUtc - writtenUtc >= SubjectKeptFor ? null : subject;
    }

    // owner/name from a GitHub remote's address, https or ssh; null for any other host.
    public static string? RepositoryFromRemote(string? url)
        => url is null ? null
            : Regex.Match(url.Trim(), @"github\.com[:/](?<repository>[^/\s]+/[^/\s]+?)(\.git)?/?$", RegexOptions.CultureInvariant) is { Success: true } match
                ? match.Groups["repository"].Value
                : null;

    // origin's address in the clone's own git config, read as text so no git process is needed.
    public static string? RemoteInConfig(string config)
    {
        bool inOrigin = false;
        foreach (string raw in config.Split('\n'))
        {
            string line = raw.Trim();
            if (line.StartsWith('['))
                inOrigin = line.Equals("[remote \"origin\"]", StringComparison.Ordinal);
            else if (inOrigin && line.StartsWith("url", StringComparison.Ordinal) && line.IndexOf('=') is int at and > 0)
                return line[(at + 1)..].Trim();
        }
        return null;
    }

    public static string? RepositoryOfClone()
        => RepositoryFolder.FindUpward(Path.Combine(".git", "config")) is { } root
            ? RepositoryFromRemote(RemoteInConfig(File.ReadAllText(Path.Combine(root, ".git", "config"))))
            : null;

    public static Dictionary<string, string> TemplateParameters(DeployContext context, string subject)
    {
        var parameters = new Dictionary<string, string>
        {
            ["identityName"] = IdentityName(context),
            ["location"] = context.Location,
            ["testSubject"] = TestSubject(subject)
        };
        if (!context.SharesParents)
            parameters["subject"] = subject;
        return parameters;
    }

    // Who the identity must trust and nobody else, of any kind, or somebody outside signs in as it after the try that added them has ended: the test
    // environment, and for the live eve's main too. decision-the-live-deploy-identity-trusts-only-who-is-declared
    private static IReadOnlyList<string> Declared(DeployContext context, string mainSubject)
        => [.. (context.SharesParents ? new[] { TestSubject(mainSubject) } : [mainSubject, TestSubject(mainSubject)]).Select(subject => $"{subject} from {Issuer}")];

    public static bool TrustsAsDeclared(DeployContext context, string credentialsJson, string mainSubject)
        => EveryTrust(credentialsJson).Order(StringComparer.Ordinal).SequenceEqual(Declared(context, mainSubject).Order(StringComparer.Ordinal));

    // Names each trust that does not belong first, since that is the one to act on.
    public static string NotAsDeclared(DeployContext context, string credentialsJson, string mainSubject)
    {
        var held = EveryTrust(credentialsJson);
        var declared = Declared(context, mainSubject);
        string[] strangers = [.. held.Where(trust => !declared.Contains(trust))];
        string[] missing = [.. declared.Where(trust => !held.Contains(trust))];
        return string.Join("; ", new[]
        {
            strangers.Length > 0 ? $"{IdentityName(context)} trusts {string.Join(", ", strangers)}, which is not declared: delete it and find who added it" : null,
            missing.Length > 0 ? $"{IdentityName(context)} does not trust {string.Join(", ", missing)}" : null
        }.Where(part => part is not null));
    }

    // Every credential the identity holds, by who it trusts and which issuer says so, since the same subject from another issuer is somebody else, and
    // one that matches by an expression has no subject to read.
    public static IReadOnlyList<string> EveryTrust(string listJson)
    {
        try
        {
            using var document = JsonDocument.Parse(listJson);
            return document.RootElement.TryGetProperty("value", out var credentials) && credentials.ValueKind == JsonValueKind.Array
                ? [.. credentials.EnumerateArray().Select(credential =>
                {
                    string Text(string name) => credential.TryGetProperty("properties", out var properties) && properties.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                        ? value.GetString()! : "no one subject";
                    return $"{Text("subject")} from {Text("issuer")}";
                }), .. NextPage(document.RootElement)]
                : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    // A list Azure cuts short names a next page, and whoever stands on it would go unread, so the page itself counts as a trust nobody declared.
    private static IEnumerable<string> NextPage(JsonElement list)
        => list.TryGetProperty("nextLink", out var next) && next.ValueKind != JsonValueKind.Null ? ["whoever is on a further page of the list, which was not read"] : [];

    private static string Listed(string credentialsJson) => EveryTrust(credentialsJson) is { Count: > 0 } every ? string.Join(", ", every) : "nothing";

    private static string Trusted(DeployContext context) => context.SharesParents ? "test alone" : "main and test";

    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => DeployProbe.GuardAsync(async () =>
        {
            context.Validate();
            var evidence = new List<string>();
            if (_repository() is not { } repository)
                return DeployStepPresence.Unknown("this clone's origin is not a GitHub repository").Showing("no github.com remote named origin in .git/config");

            var credential = _credentialFactory(context.TenantId);
            using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromSeconds(30), cancellationToken);

            string identityUri = $"{DeployArm.BaseUri}{IdentityResourceId(context)}?api-version={ApiVersion}";
            using var identity = await http.GetAsync(identityUri, cancellationToken);
            evidence.Add($"GET {IdentityName(context)} -> {(int)identity.StatusCode}");
            if (identity.StatusCode == HttpStatusCode.NotFound)
                return DeployStepPresence.Missing(IdentityName(context)).Showing([.. evidence]);
            if (!identity.IsSuccessStatusCode)
                return DeployStepPresence.Unknown($"{IdentityName(context)} could not be read: {(int)identity.StatusCode}").Showing([.. evidence]);
            string identityBody = await identity.Content.ReadAsStringAsync(cancellationToken);
            string? clientId = ClientIdIn(identityBody);
            var settings = DeployManifest.SettingsFor(StepId, context);
            var observed = DeployAzureDataExplorer.ObserveCluster(identityBody, settings);
            var verdict = PermanentResourceCheck.Evaluate(observed, settings);
            evidence.AddRange(PermanentResourceCheck.Explain(observed, settings));
            if (verdict.Outcome != PermanentResourceOutcome.PresentAndCorrect)
                return DeployStepPresence.Differs($"{IdentityName(context)}: {verdict.Describe()}").Showing([.. evidence]);

            string subject = await SubjectOfAsync(repository, cancellationToken);
            using var credentialsResponse = await http.GetAsync(CredentialsUri(context), cancellationToken);
            evidence.Add($"GET federatedIdentityCredentials -> {(int)credentialsResponse.StatusCode}");
            string credentials = credentialsResponse.IsSuccessStatusCode ? await credentialsResponse.Content.ReadAsStringAsync(cancellationToken) : "{}";
            evidence.Add($"trusts {Listed(credentials)}");
            if (EveryTrust(credentials).Count == 0)
                return DeployStepPresence.Missing($"{IdentityName(context)} trusts no GitHub branch").Showing([.. evidence]);
            if (!TrustsAsDeclared(context, credentials, subject))
                return DeployStepPresence.Differs(NotAsDeclared(context, credentials, subject)).Showing([.. evidence]);

            return DeployStepPresence.Exists($"{IdentityName(context)} trusts {repository} {Trusted(context)}, client id {clientId}").Showing([.. evidence]);
        });

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();

        try
        {
            if (_repository() is not { } repository)
            {
                log.Error("This clone's origin is not a GitHub repository, so there is no branch for the identity to trust.");
                return DeployStepResult.Failed("no github.com remote named origin");
            }

            var credential = _credentialFactory(context.TenantId);
            using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromMinutes(2), cancellationToken);
            string subject = await SubjectOfAsync(repository, cancellationToken);

            // Trusted under any credential's name is enough: Azure refuses a second credential with the same subject, so the template would fail.
            using (var existing = await http.GetAsync(CredentialsUri(context), cancellationToken))
            {
                if (existing.IsSuccessStatusCode && TrustsAsDeclared(context, await existing.Content.ReadAsStringAsync(cancellationToken), subject))
                {
                    using var found = await http.GetAsync($"{DeployArm.BaseUri}{IdentityResourceId(context)}?api-version={ApiVersion}", cancellationToken);
                    string matched = $"{IdentityName(context)} already trusts {repository} {Trusted(context)}, client id {ClientIdIn(await found.Content.ReadAsStringAsync(cancellationToken))}";
                    log.Success(matched);
                    return DeployStepResult.SkippedAsAlreadyMatched(matched);
                }
            }

            var body = ArmTemplateDeployment.Body(ArmTemplateDeployment.ReadEmbedded(TemplateResource(context)), TemplateParameters(context, subject));
            await (context.SharesParents
                ? ArmTemplateDeployment.DeployUnderParentsAsync(http, context, IdentityName(context), body, TimeSpan.FromMinutes(5), log, cancellationToken)
                : ArmTemplateDeployment.DeployAsync(http, context, IdentityName(context), body, TimeSpan.FromMinutes(5), log, cancellationToken));

            // The template adds its own trusts and takes no other away, so they are read again and one nobody declared fails the row.
            using var after = await http.GetAsync(CredentialsUri(context), cancellationToken);
            string held = after.IsSuccessStatusCode ? await after.Content.ReadAsStringAsync(cancellationToken) : "{}";
            if (!TrustsAsDeclared(context, held, subject))
            {
                string wrong = NotAsDeclared(context, held, subject);
                log.Error(wrong);
                return DeployStepResult.Failed(wrong);
            }

            using var identity = await http.GetAsync($"{DeployArm.BaseUri}{IdentityResourceId(context)}?api-version={ApiVersion}", cancellationToken);
            string? clientId = ClientIdIn(await identity.Content.ReadAsStringAsync(cancellationToken));

            // GitHub cannot be reached from here, so its secret is the owner's to set; eve-deploy/README.md says where.
            string summary = context.SharesParents
                ? $"{IdentityName(context)} trusts {repository} test alone, client id {clientId}; nothing signs in as it yet"
                : $"{IdentityName(context)} trusts {repository} main and test; set the GitHub secret AZURE_CLIENT_ID to {clientId}";
            log.Success(summary);
            return DeployStepResult.Ok(summary, new Dictionary<string, string>
            {
                ["Name"] = IdentityName(context),
                ["Client ID"] = clientId ?? "unread",
                ["Trusts"] = context.SharesParents ? TestSubject(subject) : subject
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            log.Error($"{IdentityName(context)} was cancelled.");
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex) when (!FailureChain.IsConnectionFailure(ex))
        {
            log.Error($"{IdentityName(context)} failed: {FailureChain.Describe(ex)}");
            return DeployStepResult.Failed(FailureChain.Describe(ex));
        }
    }

    public static string? ClientIdIn(string body) => PropertyIn(body, "clientId");

    public static string? PrincipalIdIn(string body) => PropertyIn(body, "principalId");

    public static string CredentialsUri(DeployContext context)
        => $"{DeployArm.BaseUri}{IdentityResourceId(context)}/federatedIdentityCredentials?api-version={ApiVersion}";

    private static string? PropertyIn(string body, string name)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.TryGetProperty("properties", out var properties) && properties.TryGetProperty(name, out var value)
                ? value.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
