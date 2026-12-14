using System.Text.Json;
using maas.Deploy;

namespace maas.Tests;

// The Anthropic key: declared once, supplied by a person, read from one place; the deploy's claims and the function's source of the key are asserted separately.
// No network: the step is driven against recorded ARM bodies, because a live vault cannot be put into those states on demand.
public sealed class AnthropicKeyTests
{
    private static DeployContext Context() => DeployContexts.Create();

    // The instance GitHub deploys gets the desktop's keys under its own names, and a key the desktop lacks is not asked of it.
    [Theory]
    [InlineData(null, null, true)] // the desktop holds none, so there is nothing to copy
    [InlineData("k", null, false)] // the instance holds none yet
    [InlineData("k", "k", true)] // copied
    [InlineData("k2", "k", false)] // the desktop's key was replaced since
    public void TheGitHubDeployInstanceHoldsTheDesktopsKeys(string? source, string? target, bool matches)
    {
        static System.Text.Json.Nodes.JsonObject? Secret(string? value) => value is null ? null : new() { ["value"] = value };

        Assert.Equal(matches, DeployGitHubDeployAnthropicKeys.Matches(Secret(source), Secret(target)));
        var first = DeployGitHubDeployAnthropicKeys.Keys(Context() with { PermanentPrefix = "maas", GitHubDeployPrefix = "eve" })[0];
        Assert.Equal(("maas-anthropic-key", "eve-anthropic-key"), (first.From, first.To));
    }

    // An ARM secret body in the shape the control plane sends; it has no value field and no route would add one.
    private static string ArmBody(bool? enabled = true, long? exp = null)
    {
        var attributes = new List<string> { "\"created\": 1790387439", "\"updated\": 1790387439" };

        if (enabled is { } isEnabled)
            attributes.Add($"\"enabled\": {(isEnabled ? "true" : "false")}");

        if (exp is { } expires)
            attributes.Add($"\"exp\": {expires}");

        return $$"""
        {
          "id": "/subscriptions/s/resourceGroups/eve/providers/Microsoft.KeyVault/vaults/evekv/secrets/eve-anthropic-key",
          "name": "eve-anthropic-key",
          "location": "westus3",
          "type": "Microsoft.KeyVault/vaults/secrets",
          "properties": {
            "attributes": { {{string.Join(", ", attributes)}} },
            "secretUri": "https://evekv.vault.azure.net/secrets/eve-anthropic-key"
          }
        }
        """;
    }

    // ---- the declaration ------------------------------------------------------------------

    // The name is composed from the prefix so it cannot drift: the step, the manifest and the function app's setting name one secret under any prefix.
    [Fact]
    public void The_secret_name_the_step_uses_is_the_one_the_manifest_declares()
    {
        Assert.Equal("eve-anthropic-key", DeployManifest.Resource(DeployAnthropicKey.ResourceId, Context()).Name);
        Assert.Equal(DeployManifest.Resource(DeployAnthropicKey.ResourceId, Context()).Name, Step().ExpectedName(Context()));
        Assert.Equal("maas-anthropic-key", DeployAnthropicKey.SecretNameFor("maas"));
    }

    // ---- reading the attributes -----------------------------------------------------------

    // Absent reads as enabled, which is Key Vault's behaviour: comparing null against true would fail every ordinarily created secret.
    [Fact]
    public void A_secret_that_says_nothing_about_being_enabled_reads_as_enabled()
    {
        Assert.Equal("true", DeployAnthropicKey.Observe(ArmBody(enabled: null))["properties.attributes.enabled"]);
    }

    // Case is not part of the answer: ReadPath hands back a JSON true as True and the comparison is case-insensitive.
    [Theory]
    [InlineData(true, "true")] // an enabled secret
    [InlineData(false, "false")] // a disabled secret
    public void A_secret_is_read_as_enabled_exactly_when_it_says_it_is(bool enabled, string expected)
    {
        Assert.Equal(expected, DeployAnthropicKey.Observe(ArmBody(enabled))["properties.attributes.enabled"], ignoreCase: true);
    }

    // A DISABLED SECRET IS THE FAILURE THIS GUARD EXISTS FOR. It is present, it is listed, and its
    // expiry is in the future, so every cheap existence check passes and the read is refused anyway.
    [Fact]
    public void A_disabled_secret_does_not_match_what_the_manifest_declares()
    {
        var settings = DeployManifest.SettingsFor(DeployAnthropicKey.ResourceId, Context());

        Assert.Equal(
            PermanentResourceOutcome.PresentAndCorrect,
            PermanentResourceCheck.Evaluate(DeployAnthropicKey.Observe(ArmBody(enabled: true)), settings).Outcome);

        Assert.NotEqual(
            PermanentResourceOutcome.PresentAndCorrect,
            PermanentResourceCheck.Evaluate(DeployAnthropicKey.Observe(ArmBody(enabled: false)), settings).Outcome);
    }

    // Unix seconds, not milliseconds: a factor-of-a-thousand misread puts the expiry fifty thousand years out and the warning never fires.
    [Fact]
    public void The_expiry_is_read_as_unix_seconds()
    {
        // The value the live secret carries; it lands just after midnight UTC because the expiry was set as a local date.
        var expiry = DeployAnthropicKey.ReadExpiry(ArmBody(exp: 1830307732));

        Assert.NotNull(expiry);
        Assert.Equal(new DateTime(2028, 1, 1, 2, 48, 52, DateTimeKind.Utc), expiry!.Value.UtcDateTime);

        Assert.True(expiry.Value.Year < 2100);
    }

    // No expiry is a real answer and not a fault, since Key Vault leaves exp unset by default; what it costs is the warning.
    [Fact]
    public void A_secret_with_no_expiry_reports_that_rather_than_a_date()
    {
        Assert.Null(DeployAnthropicKey.ReadExpiry(ArmBody()));

        string described = DeployAnthropicKey.DescribeExpiry(null, DateTimeOffset.UtcNow);

        Assert.Contains("no expiry", described, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("warn", described, StringComparison.OrdinalIgnoreCase);
    }

    // A key saved with no expiry date must never read as expired or expiring, or Deploy would ask for a new key that is not needed.
    [Fact]
    public void A_secret_with_no_expiry_is_neither_expired_nor_expiring()
    {
        var now = DateTimeOffset.UtcNow;

        Assert.False(DeployAnthropicKey.IsExpired(null, now));
        Assert.False(DeployAnthropicKey.ExpiresSoon(null, now));
    }

    // ---- the window -----------------------------------------------------------------------

    // The boundary, driven: fourteen days is inside the window, fifteen is outside, and the moment of expiry is expired rather than expiring.
    [Theory]
    [InlineData(-1, true, false)]    // past: expired
    [InlineData(0, true, false)]     // this instant: expired, not expiring
    [InlineData(1, false, true)]     // inside the warning window
    [InlineData(14, false, true)]    // the edge, inside
    [InlineData(15, false, false)]   // the edge, outside
    public void Expiry_is_refined_against_the_clock_rather_than_against_a_date(double days, bool expired, bool soon)
    {
        var now = new DateTimeOffset(2026, 9, 26, 12, 0, 0, TimeSpan.Zero);
        var expiry = now.AddDays(days);

        Assert.Equal(expired, DeployAnthropicKey.IsExpired(expiry, now));
        Assert.Equal(soon, DeployAnthropicKey.ExpiresSoon(expiry, now));
    }

    // THE DATE AND THE DISTANCE, because a warning that requires arithmetic against today is a
    // warning read wrong at a glance.
    [Fact]
    public void An_expiry_is_described_with_both_the_date_and_how_far_away_it_is()
    {
        var now = new DateTimeOffset(2026, 9, 26, 12, 0, 0, TimeSpan.Zero);

        string soon = DeployAnthropicKey.DescribeExpiry(now.AddDays(9), now);

        Assert.Contains("2026-10-05", soon, StringComparison.Ordinal);
        Assert.Contains("9 days", soon, StringComparison.Ordinal);
        Assert.Contains("replace it", soon, StringComparison.OrdinalIgnoreCase);

        string gone = DeployAnthropicKey.DescribeExpiry(now.AddDays(-3), now);

        Assert.Contains("expired", gone, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("2026-09-23", gone, StringComparison.Ordinal);

        string far = DeployAnthropicKey.DescribeExpiry(now.AddDays(400), now);

        Assert.Contains("400 days", far, StringComparison.Ordinal);
        Assert.DoesNotContain("replace it", far, StringComparison.OrdinalIgnoreCase);
    }

    // ROUNDED UP, so a key with eleven hours on it never reads "in 0 days" - which is the one answer
    // that is false about a key that still works.
    [Fact]
    public void A_key_with_hours_left_is_never_described_as_having_no_days_left()
    {
        var now = new DateTimeOffset(2026, 9, 26, 12, 0, 0, TimeSpan.Zero);

        string described = DeployAnthropicKey.DescribeExpiry(now.AddHours(11), now);

        Assert.Contains("1 day", described, StringComparison.Ordinal);
        Assert.DoesNotContain("0 days", described, StringComparison.Ordinal);
    }

    // ---- a missing key is a person's turn --------------------------------------------------

    private static DeployAnthropicKey Step() => new(_ => null!, () => Context().KeyVaultName, () => Context().PermanentPrefix);

    // The click path names both products, because where the key comes from and where it goes are in different consoles.
    [Fact]
    public void The_instruction_names_where_the_key_comes_from_and_where_it_goes()
    {
        string instruction = Step().ManualInstruction!;

        Assert.Contains("platform.claude.com", instruction, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("API keys", instruction, StringComparison.OrdinalIgnoreCase);

        Assert.Contains("portal.azure.com", instruction, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("evekv", instruction, StringComparison.Ordinal);
        Assert.Contains("Secrets", instruction, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(DeployAnthropicKey.SecretNameFor(Context().PermanentPrefix), instruction, StringComparison.Ordinal);
    }

    // ---- the admin key the costs pipeline reads ----------------------------------------------------

    // Declared beside the API key, under its own name, which the step's constant and the pipeline's read must both carry.
    [Fact]
    public void The_admin_key_is_declared_as_its_own_secret_and_the_pipeline_reads_that_name()
    {
        var context = Context();
        var resource = DeployManifest.Resource(DeployAnthropicAdminKey.ResourceId, context);

        Assert.Equal(("Microsoft.KeyVault/vaults/secrets", "eve-anthropic-admin-key"), (resource.Type, resource.Name));
        Assert.Equal(DeployAnthropicAdminKey.SecretNameFor(context.PermanentPrefix), resource.Name);
        Assert.Equal($"https://evekv.vault.azure.net/secrets/{resource.Name}?api-version=7.4", DeployDataFactoryCostsPipeline.AdminKeySecretUrl(context));
    }

    // The admin key's attributes are judged as the API key's are: expired first, then disabled, and a key near expiry still works.
    [Theory]
    [InlineData(true, 400.0, false, false)] // enabled and far from expiry: usable
    [InlineData(true, 9.0, false, true)] // inside the warning window: usable, with a warning
    [InlineData(true, -1.0, true, false)] // expired: the cost report refuses it
    [InlineData(false, 400.0, true, false)] // disabled: refused like a missing key
    public void An_admin_key_is_judged_by_its_attributes(bool enabled, double daysToExpiry, bool faulted, bool soon)
    {
        var now = new DateTimeOffset(2026, 10, 19, 12, 0, 0, TimeSpan.Zero);
        long expiry = now.AddDays(daysToExpiry).ToUnixTimeSeconds();

        var verdict = DeployAnthropicAdminKey.Judge(ArmBody(enabled, expiry), Context(), now);

        Assert.Equal((faulted, soon), (verdict.Fault is not null, verdict.ExpiresSoon));
    }

    // A key copied from the instance being replaced keeps its expiry, so the new vault's own row reads the copy as the old one read the original.
    [Fact]
    public void ACopiedKeyKeepsItsValueContentTypeAndExpiry()
    {
        var source = System.Text.Json.Nodes.JsonNode.Parse("""{ "value": "k", "contentType": "text/plain", "attributes": { "exp": 1800000000, "enabled": true }, "id": "x" }""")!.AsObject();

        Assert.Equal("""{"value":"k","contentType":"text/plain","attributes":{"exp":1800000000}}""", KeyVaultSecretCopy.Body(source).ToJsonString());
    }

    // The instance a new one replaces is read from appsettings.json's copyFrom by its names as they are, since an older instance follows an older rule.
    [Theory]
    [InlineData("""{ "copyFrom": { "permanentPrefix": "maas", "keyVault": "maasvault", "database": "maasdatabase" } }""", "maas", "maasvault")] // a named instance
    [InlineData("""{ "copyFrom": { "keyVault": "maasvault" } }""", null, null)]                                                                  // no prefix names nothing
    [InlineData("""{ }""", null, null)]                                                                                                          // no copyFrom at all
    public void TheInstanceToCopyFromIsReadAsDeclared(string settings, string? prefix, string? vault)
    {
        var from = DeployContextBuilder.CopyFromSettings(System.Text.Json.Nodes.JsonNode.Parse(settings)!.AsObject());

        Assert.Equal((prefix, vault), (from?.Prefix, from?.KeyVault));
    }
}
