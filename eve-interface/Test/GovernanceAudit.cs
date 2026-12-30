using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace maas.Test;

// One finding: the category it breaks, where, and what was found, shortened so a secret found is never written whole into Logs.
public sealed record GovernanceFinding(string Category, string Where, string What);

// One category's verdict for a Run: clean, or its findings, each a row of Logs, so what eve holds herself to beyond working code is checked every
// time. decision-every-run-audits-governance-beside-the-tests
public sealed record GovernanceResult(string Category, int FilesRead, IReadOnlyList<GovernanceFinding> Findings)
{
    private const int FindingsNamed = 10;

    public bool Clean => Findings.Count == 0;

    public string Line
        => Clean ? $"{Category}: clean in {FilesRead:N0} files"
            : $"{Category}: {Findings.Count} found: " + string.Join(", ", Findings.Take(FindingsNamed).Select(finding => $"{finding.Where} {finding.What}"))
              + (Findings.Count > FindingsNamed ? $", and {Findings.Count - FindingsNamed} more" : string.Empty);
}

// The repository read for what should never be in a tracked file: a person's details, a secret, a quote of who said what, unfit language.
// Private values are read from appsettings.local.json, so the audit knows them without their being written anywhere else.
public static class GovernanceAudit
{
    public const string Privacy = "Privacy";
    public const string Secrets = "Secrets";
    public const string Attribution = "Attribution";
    public const string Language = "Language";

    public static readonly IReadOnlyList<string> Categories = [Privacy, Secrets, Attribution, Language];

    // Third-party data whose words are not ours: a corpus lexicon holds strangers' addresses as words.
    private static readonly string[] SkippedFolders = ["eve-interface/Import/PosLexicon/"];

    // Addresses that are placeholders by convention, or a service's own; the last three are endings nobody can own, kept for made-up names.
    private static readonly string[] PlaceholderDomains = ["example.com", "example.org", "example.net", "contoso.com", "contoso.onmicrosoft.com", "anthropic.com", "users.noreply.github.com", "example", "invalid", "test"];

    private static readonly Regex Email = new(@"\b[A-Za-z0-9._%+-]+@([A-Za-z0-9.-]+\.[A-Za-z]{2,})\b", RegexOptions.Compiled);

    private static readonly (string Name, Regex Pattern)[] SecretPatterns =
    [
        ("Anthropic key", new(@"sk-ant-[A-Za-z0-9_-]{20,}", RegexOptions.Compiled)),
        ("storage key", new(@"AccountKey=[A-Za-z0-9+/=]{40,}", RegexOptions.Compiled)),
        ("shared access key", new(@"SharedAccessKey=[A-Za-z0-9+/=]{30,}", RegexOptions.Compiled)),
        ("private key", new(@"-----BEGIN [A-Z ]*PRIVATE KEY-----", RegexOptions.Compiled)),
        ("GitHub token", new(@"\bgh[pousr]_[A-Za-z0-9]{30,}", RegexOptions.Compiled)),
        ("Slack token", new(@"\bxox[abprs]-[A-Za-z0-9-]{10,}", RegexOptions.Compiled)),
        ("Google key", new(@"\bAIza[0-9A-Za-z_-]{35}\b", RegexOptions.Compiled)),
    ];

    // A test's stand-in says it is one, so a line that names itself fake is not a leak.
    private static readonly Regex StandIn = new(@"fake|dummy|placeholder|not-a-real|example|0000000000", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex DatedQuote = new(@"\b(?:[Tt]he owner|Rich),? 20\d\d-\d\d-\d\d\b", RegexOptions.Compiled);

    // A line that holds this is an example the audit is shown on, not a finding.
    public const string FixtureMark = "audit-fixture";

    private static readonly Regex Profanity = new(@"\b(?:fuck|shit|bitch|asshole|bastard|damn)\w*", RegexOptions.Compiled | RegexOptions.IgnoreCase); // audit-fixture

    // Every value in the local settings file that names a person or their Azure: ids, addresses and names, at least four characters long.
    public static IReadOnlyList<string> PrivateValues(JsonObject local)
    {
        var values = new List<string>();
        void Collect(JsonNode? node)
        {
            switch (node)
            {
                case JsonValue value when value.TryGetValue(out string? text) && text is { Length: >= 4 }:
                    values.Add(text.Trim());
                    break;
                case JsonArray array:
                    foreach (var item in array)
                        Collect(item);
                    break;
                case JsonObject child:
                    foreach (var pair in child)
                        Collect(pair.Value);
                    break;
            }
        }
        foreach (string key in new[] { "tenantId", "subscriptionId", "foundryTenantId", "administrators", "eveUsers", "apiManagementPublisherName", "apiManagementPublisherEmail" })
            Collect(local[key]);
        return values.Where(value => !value.All(character => character is '0' or '-')).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static bool IsLicense(string path) => System.IO.Path.GetFileNameWithoutExtension(path.Replace('\\', '/')).Equals("LICENSE", StringComparison.OrdinalIgnoreCase);

    public static bool IsSkipped(string path) => SkippedFolders.Any(folder => path.Replace('\\', '/').StartsWith(folder, StringComparison.OrdinalIgnoreCase));

    // One file's findings in every category; a private value is matched without regard to case and named only by its kind.
    public static IReadOnlyList<GovernanceFinding> Scan(string path, string text, IReadOnlyList<string> privateValues)
    {
        var findings = new List<GovernanceFinding>();
        string[] lines = (text ?? string.Empty).Split('\n');
        for (int index = 0; index < lines.Length; index++)
        {
            string line = lines[index];
            string where = $"{path}:{index + 1}";
            // The audit's own patterns and the cases that feed it carry what it looks for on purpose, and say so.
            if (line.Contains(FixtureMark, StringComparison.Ordinal))
                continue;

            // A license names its copyright holder by law, and the owner has agreed his name stands there.
            bool copyright = IsLicense(path) && line.TrimStart().StartsWith("Copyright", StringComparison.OrdinalIgnoreCase);
            foreach (string value in privateValues)
                if (!copyright && line.Contains(value, StringComparison.OrdinalIgnoreCase))
                    findings.Add(new(Privacy, where, "a value from appsettings.local.json"));

            foreach (Match match in Email.Matches(line))
                if (!PlaceholderDomains.Any(domain => $".{match.Groups[1].Value}".EndsWith($".{domain}", StringComparison.OrdinalIgnoreCase)))
                    findings.Add(new(Privacy, where, $"an address at {match.Groups[1].Value}"));

            if (!StandIn.IsMatch(line))
                foreach (var (name, pattern) in SecretPatterns)
                    if (pattern.IsMatch(line))
                        findings.Add(new(Secrets, where, $"a {name}"));

            if (DatedQuote.IsMatch(line))
                findings.Add(new(Attribution, where, "who said it when"));

            if (Profanity.Match(line) is { Success: true } word)
                findings.Add(new(Language, where, $"\"{word.Value[..1]}…\""));
        }
        return findings;
    }

    // Every tracked file read once, binary files and the skipped folders left out, and each category's verdict returned in a fixed order.
    public static IReadOnlyList<GovernanceResult> Audit(string root, IEnumerable<string> trackedFiles, IReadOnlyList<string> privateValues)
    {
        var findings = new List<GovernanceFinding>();
        int read = 0;
        foreach (string relative in trackedFiles.Where(file => file.Length > 0 && !IsSkipped(file)))
        {
            string full = Path.Combine(root, relative);
            try
            {
                var info = new FileInfo(full);
                if (!info.Exists || info.Length > 4_000_000)
                    continue;
                string text = File.ReadAllText(full);
                if (text.Contains('\0'))
                    continue;
                read++;
                findings.AddRange(Scan(relative, text, privateValues));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
        return Categories.Select(category => new GovernanceResult(category, read, findings.Where(finding => finding.Category == category).ToArray())).ToArray();
    }
}
