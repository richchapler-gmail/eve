using System.Text.RegularExpressions;
using maas.Data;
using maas.Deploy;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace maas.DeployFromGitHub;

// eve's own code read into cards, one for each type, each function in it and each function Data Explorer holds, with no model: the sentence is the comment
// that already stands above it. decision-the-code-index-is-made-from-the-code-at-every-deploy
public static class IndexCode
{
    private const int MostSaid = 300;
    private static readonly string[] Folders = ["eve-interface", "eve-functions", "eve-deploy", "eve-service"];
    private static readonly Regex KustoFunction = new(@"^\.create-or-alter function (?:with \((?<with>.*)\) )?(?<name>\w+)\s*\(", RegexOptions.Multiline | RegexOptions.CultureInvariant);
    private static readonly Regex Docstring = new("docstring = \"(?<said>(?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.CultureInvariant);

    private static readonly HashSet<string> DotNets = new[] { typeof(object), typeof(Enumerable), typeof(HashSet<>), typeof(System.Text.Json.JsonDocument), typeof(HttpClient), typeof(Regex), typeof(System.Diagnostics.Process), typeof(Uri), typeof(System.Xml.Linq.XElement) }
        .SelectMany(type => type.Assembly.GetExportedTypes()).SelectMany(type => type.GetMembers()).Select(member => member.Name).ToHashSet(StringComparer.Ordinal);

    // Written straight to the table and not through Event Hub: it is one replacing of the whole, as a schema command is, and nothing a person said is in it.
    public static async Task<string> RunAsync(DataExplorerClient client, string root, string commit)
    {
        var cards = Cards(Files(root).Select(path => (Path.GetRelativePath(root, path).Replace('\\', '/'), File.ReadAllText(path))));
        await client.ExecuteAsync($"Code index: {cards.Count} cards", CodeTable.ReplaceCommand(cards, commit, DateTimeOffset.UtcNow), CancellationToken.None);
        return $"Code index: {cards.Count} cards, {cards.Sum(card => card.Calls.Count)} calls between them";
    }

    private static IEnumerable<string> Files(string root)
        => Folders.Select(folder => Path.Combine(root, folder)).Where(Directory.Exists).SelectMany(folder => Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            .Where(path => Path.GetExtension(path) is ".cs" or ".kql" && !Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"))
            .Order(StringComparer.Ordinal);

    public static IReadOnlyList<CodeCard> Cards(IEnumerable<(string Path, string Text)> files)
    {
        var cards = new List<(CodeCard Card, string Type, SyntaxNode? Body)>();
        foreach (var (path, text) in files)
        {
            if (path.EndsWith(".kql", StringComparison.Ordinal))
                cards.AddRange(KustoFunctions(path, text).Select(card => (card, "", (SyntaxNode?)null)));
            else
                foreach (var type in CSharpSyntaxTree.ParseText(text).GetRoot().DescendantNodes().OfType<BaseTypeDeclarationSyntax>())
                {
                    cards.Add((Card(type.Identifier.Text, Kind(type), path, type), type.Identifier.Text, null));
                    if (type is TypeDeclarationSyntax holder)
                        cards.AddRange(holder.Members.OfType<MethodDeclarationSyntax>().Select(method => (Card($"{type.Identifier.Text}.{method.Identifier.Text}", "function", path, method), type.Identifier.Text, (SyntaxNode?)method)));
                }
        }

        var names = cards.Select(each => each.Card.Name).ToHashSet(StringComparer.Ordinal);
        // A call on a value says no type, so it is joined only where one type alone has a function of that name
        // and .NET has none.
        var alone = names.Where(name => name.Contains('.', StringComparison.Ordinal)).GroupBy(name => name[(name.IndexOf('.', StringComparison.Ordinal) + 1)..], StringComparer.Ordinal)
            .Where(group => group.Count() == 1 && !DotNets.Contains(group.Key)).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        return cards.Select(each => each.Body is null ? each.Card : each.Card with
        {
            Calls = Called(each.Body).Select(call => Joined(call, each.Type, names, alone)).OfType<string>().Where(name => name != each.Card.Name).Distinct(StringComparer.Ordinal).ToList(),
        }).ToList();
    }

    // Every name a function uses that could be another's, called or handed on.
    private static IEnumerable<(string On, string Name)> Called(SyntaxNode body)
        => body.DescendantNodes().OfType<SimpleNameSyntax>().Select(name => name.Parent is MemberAccessExpressionSyntax access && access.Name == name
            ? (access.Expression is SimpleNameSyntax on ? on.Identifier.Text : access.Expression is MemberAccessExpressionSyntax { Name: var last } ? last.Identifier.Text : "?", name.Identifier.Text)
            : ("", name.Identifier.Text));

    private static string? Joined((string On, string Name) call, string type, HashSet<string> names, Dictionary<string, string> alone)
    {
        if (names.Contains($"{call.On}.{call.Name}"))
            return $"{call.On}.{call.Name}";
        if (call.On.Length == 0)
            return names.Contains($"{type}.{call.Name}") ? $"{type}.{call.Name}" : null;
        // On a type of eve's own that has no such function, it is a constant or a property, and never another type's function of that name.
        return names.Contains(call.On) ? null : alone.GetValueOrDefault(call.Name);
    }

    private static CodeCard Card(string name, string kind, string path, SyntaxNode node)
    {
        var lines = node.SyntaxTree.GetLineSpan(node.Span);
        return new CodeCard(name, kind, path, lines.StartLinePosition.Line + 1, lines.EndLinePosition.Line + 1, Said(node), []);
    }

    private static string Kind(BaseTypeDeclarationSyntax type) => type switch
    {
        RecordDeclarationSyntax => "record",
        InterfaceDeclarationSyntax => "interface",
        EnumDeclarationSyntax => "enum",
        _ => "class",
    };

    // The comment directly above, up to the first empty line, since one farther up is about something else.
    private static string Said(SyntaxNode node)
    {
        var lines = new List<string>();
        int ends = 0;
        foreach (var trivia in node.GetLeadingTrivia().Reverse())
        {
            if (trivia.IsKind(SyntaxKind.SingleLineCommentTrivia))
                (lines, ends) = ([trivia.ToString().TrimStart('/').Trim(), .. lines], 0);
            else if (trivia.IsKind(SyntaxKind.EndOfLineTrivia) && ++ends > 1)
                break;
        }
        return Cut(string.Join(' ', lines));
    }

    private static IEnumerable<CodeCard> KustoFunctions(string path, string text)
    {
        var found = KustoFunction.Matches(text);
        int Line(int at) => text.AsSpan(0, at).Count('\n') + 1;
        foreach (Match function in found)
        {
            int next = text.IndexOf("\n.", function.Index + 1, StringComparison.Ordinal);
            yield return new CodeCard(function.Groups["name"].Value, "Data Explorer function", path, Line(function.Index), Line(next < 0 ? text.Length : next),
                Cut(Docstring.Match(function.Groups["with"].Value).Groups["said"].Value.Replace("\\\"", "\"", StringComparison.Ordinal)), []);
        }
    }

    private static string Cut(string said) => said.Length <= MostSaid ? said : said[..MostSaid].TrimEnd() + "…";
}
