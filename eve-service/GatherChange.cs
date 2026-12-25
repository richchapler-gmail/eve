using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace maas.Service;

// What a reader of one change needs, picked from the code without a model: every member it changed with its old and new lines marked, whole what those
// members use, and only the lines that use them. Names are matched as written, not compiled, so a call through an interface may be missed.
public static class GatherChange
{
    public const int MostCharacters = maas.Data.HearthWork.MostCharactersGathered;
    // A longer member is shown around its changed lines, and named, so one long method does not push out what matters beside it.
    public const int MostCharactersAMember = 5_000;
    // What is used is shown shorter than what changed: its opening says what it does, and it can be asked for.
    public const int MostCharactersUsed = 6_000;
    // A name more members share than this says nothing about which one is meant.
    public const int MostSharingAName = 3;
    // A name asked of something unknown by more members than this is the language's own, such as Contains, and not the member here that shares it.
    public const int MostUsingAName = 40;
    // Past a few, who uses a member reads the same each time, so the rest are counted.
    public const int MostUsersShown = 8;
    private const int MostNamedLeftOut = 60;
    private const int LinesAround = 6;
    private const string Heading = "diff --git ";

    // A part of the diff that names no file, such as a binary's, goes by its own heading and holds its whole text.
    // Added holds a line's number as the file now stands; Removed holds the old lines that stood before the line of that number.
    public sealed record FileChange(string Path, IReadOnlySet<int> Added, IReadOnlyDictionary<int, IReadOnlyList<string>> Removed, string Text);

    // Members counts what is shown of each kind; LeftOut names what did not fit, so a reader knows what to ask for.
    public sealed record Gathered(string Text, int Changed, int Used, int Users, IReadOnlyList<string> LeftOut);

    private sealed record Member(string Path, string Type, string Name, int First, int Last, MemberDeclarationSyntax Syntax)
    {
        public string Title => string.Create(CultureInfo.InvariantCulture, $"{Path}:{First}-{Last} {Type}.{Name}");
    }

    private sealed record Index(ILookup<string, Member> ByName, IReadOnlyDictionary<string, int> Counts, CancellationToken Stop)
    {
        public int UsedBy(string name) => Counts.GetValueOrDefault(name);
    }

    // diff is git's own, of the change against where it left main; files are the repository's C# as the change leaves it, by path. stop is asked in every
    // loop, since a stranger's change of very many small members could otherwise keep Hearth from hearing a Stop.
    public static Gathered Gather(string diff, IReadOnlyDictionary<string, string> files, int mostCharacters = MostCharacters, CancellationToken stop = default)
    {
        var changes = ReadDiff(diff, stop);
        var lines = files.ToDictionary(file => file.Key, file => file.Value.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'), StringComparer.Ordinal);
        var members = files.Where(file => !IsTest(file.Key)).OrderBy(file => file.Key, StringComparer.Ordinal).SelectMany(file => MembersOf(file.Key, file.Value, stop)).ToList();
        var index = new Index(members.ToLookup(member => member.Name, StringComparer.Ordinal), members
            .SelectMany(member => Going(stop, member).Syntax.DescendantNodes().OfType<SimpleNameSyntax>().Select(name => name.Identifier.Text).Distinct())
            .GroupBy(name => name, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal), stop);

        var parts = new List<(string Kind, string Name, string Text)>();
        var changed = new List<(Member Member, FileChange Change)>();
        foreach (var change in changes)
        {
            stop.ThrowIfCancellationRequested();
            if (IsTest(change.Path))
            {
                parts.Add(("named", change.Path, string.Create(CultureInfo.InvariantCulture, $"{change.Path}: {change.Added.Count} lines added, not shown\n")));
                continue;
            }
            if (IsRecord(change.Path))
            {
                parts.Add(("named", change.Path, string.Create(CultureInfo.InvariantCulture, $"{change.Path}: a written record, {change.Added.Count} lines added, not shown\n")));
                continue;
            }
            if (!files.ContainsKey(change.Path))
            {
                parts.Add(("changed", change.Path, $"{change.Path}\n{change.Text}"));
                continue;
            }
            var touched = members.Where(member => member.Path == change.Path && Touches(Going(stop, member), change)).ToList();
            changed.AddRange(touched.Select(member => (member, change)));
            parts.AddRange(touched.Select(member => ("changed", member.Title, $"{member.Title}\n{Marked(Going(stop, member), change, lines[change.Path])}")));
            if (Outside(change, touched, lines[change.Path], stop) is { Length: > 0 } outside)
                parts.Add(("changed", change.Path, $"{change.Path}, outside any member\n{outside}"));
        }

        // What the new lines use comes first, then what belongs to a type the change is about, then what few members use, since a helper everybody uses says
        // least about this change. The last are the first left out.
        var types = changed.Select(pair => (pair.Member.Path, pair.Member.Type)).ToHashSet();
        var shown = changed.Select(pair => pair.Member).ToHashSet();
        foreach (bool onAddedLines in new[] { true, false })
        {
            var used = changed.SelectMany(pair => Uses(pair.Member, onAddedLines ? pair.Change.Added : null).SelectMany(use => Resolve(use.Type, use.Name, pair.Member, index))).Distinct().Where(shown.Add);
            parts.AddRange(used.OrderBy(member => types.Contains((member.Path, member.Type)) ? 0 : 1).ThenBy(member => index.UsedBy(member.Name)).Select(member => (onAddedLines ? "used" : "beside", member.Title, $"{member.Title}\n{Whole(member, lines[member.Path])}")));
        }

        var names = changed.Select(pair => pair.Member).ToHashSet();
        var asked = new Dictionary<Member, int>();
        foreach (var member in members.Where(member => !names.Contains(member)))
        {
            var uses = UsesOf(member, names, index);
            var fresh = uses.Where(use => asked.GetValueOrDefault(use.Of) < MostUsersShown).ToList();
            foreach (var of in uses.Select(use => use.Of).Distinct())
                asked[of] = asked.GetValueOrDefault(of) + 1;
            if (fresh.Count > 0)
                parts.Add(("user", member.Title, $"{member.Title}\n{Around(fresh.Select(use => use.Line), member, lines[member.Path])}"));
        }
        foreach (var (of, count) in asked.Where(pair => pair.Value > MostUsersShown))
            parts.Add(("user", of.Title, string.Create(CultureInfo.InvariantCulture, $"{of.Type}.{of.Name} is used by {count} members in all, the first {MostUsersShown} shown\n")));

        return Fit(parts, mostCharacters);
    }

    // What fits, in the order it matters: the change, what its new lines use, who uses it, then the rest of what it uses.
    private static Gathered Fit(List<(string Kind, string Name, string Text)> parts, int mostCharacters)
    {
        var text = new StringBuilder();
        var leftOut = new List<string>();
        int ofTheChange = 0;
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (kind, heading) in new[]
        {
            ("changed", "WHAT CHANGED, each member as it now stands; + is a new line and - an old one"), ("named", "CHANGED AND NOT SHOWN, tests and written records, by name"),
            ("used", "WHAT THE NEW LINES USE, unchanged"), ("user", "WHO USES THE CHANGED MEMBERS, only the lines that do"),
            ("beside", "WHAT ELSE THE CHANGED MEMBERS USE, unchanged, the closest to the change first"),
        })
        {
            text.Append("== ").Append(heading).Append('\n');
            foreach (var part in parts.Where(part => part.Kind == kind))
            {
                if (text.Length + part.Text.Length > mostCharacters)
                {
                    leftOut.Add(part.Name);
                    ofTheChange += kind is "changed" or "named" ? 1 : 0;
                    continue;
                }
                text.Append(part.Text).Append('\n');
                counts[kind] = counts.GetValueOrDefault(kind) + 1;
            }
        }
        // Every part of the change itself is named, and it comes first; a change whose names alone are too long would be cut short on its way, so it is refused.
        if (leftOut.Count > 0)
            text.Append(CultureInfo.InvariantCulture, $"== LEFT OUT, {leftOut.Count} too many to show: all {ofTheChange} the change touched, then the first {MostNamedLeftOut} of the rest\n").AppendJoin('\n', leftOut.Take(ofTheChange + MostNamedLeftOut)).Append('\n');
        if (text.Length > MostCharacters * 2)
            throw new InvalidOperationException("the change touches too much to name it all");
        return new Gathered(text.ToString(), counts.GetValueOrDefault("changed"), counts.GetValueOrDefault("used") + counts.GetValueOrDefault("beside"), counts.GetValueOrDefault("user"), leftOut);
    }

    // git's unified diff, by file. A deleted file has no lines left to stand among, so only its text says what went.
    public static IReadOnlyList<FileChange> ReadDiff(string diff, CancellationToken stop = default)
    {
        var changes = new List<FileChange>();
        foreach (string section in Regex.Split(diff.Replace("\r\n", "\n", StringComparison.Ordinal), $"^(?={Heading})", RegexOptions.Multiline).Where(section => section.StartsWith(Heading, StringComparison.Ordinal)))
        {
            stop.ThrowIfCancellationRequested();
            var added = new HashSet<int>();
            var removed = new Dictionary<int, IReadOnlyList<string>>();
            var body = new StringBuilder();
            string path = "";
            int at = 0, oldLeft = 0, newLeft = 0;
            var waiting = new List<string>();
            void Settle()
            {
                if (waiting.Count > 0)
                    removed[at] = [.. removed.GetValueOrDefault(at, []), .. waiting];
                waiting.Clear();
            }
            foreach (string line in section.Split('\n'))
            {
                // Counted by the hunk's own lengths, so a removed line that itself opens with -- is never read as a file's name.
                if (oldLeft > 0 || newLeft > 0)
                {
                    body.Append(line).Append('\n');
                    if (line.StartsWith('-')) { waiting.Add(line[1..]); oldLeft--; }
                    else if (line.StartsWith('+')) { Settle(); added.Add(at++); newLeft--; }
                    else if (!line.StartsWith('\\')) { Settle(); at++; oldLeft--; newLeft--; }
                    continue;
                }
                Settle();
                if (Regex.Match(line, @"^@@ -\d+(?:,(\d+))? \+(\d+)(?:,(\d+))? @@") is { Success: true } hunk)
                {
                    int Of(int group, int otherwise) => hunk.Groups[group].Success ? int.Parse(hunk.Groups[group].Value, CultureInfo.InvariantCulture) : otherwise;
                    oldLeft = Of(1, 1);
                    newLeft = Of(3, 1);
                    // A hunk that adds nothing names the line before it.
                    at = Of(2, 1) + (newLeft == 0 ? 1 : 0);
                    body.Append(line).Append('\n');
                }
                else if (line.StartsWith("--- a/", StringComparison.Ordinal) || line.StartsWith("+++ b/", StringComparison.Ordinal))
                    path = line[6..].TrimEnd('\t');
                // What a file may do, or that it is a link, is part of the change.
                else if (Regex.IsMatch(line, "^(old|new|new file|deleted file) mode "))
                    body.Append(line).Append('\n');
            }
            Settle();
            // git names no file on a line of its own for a binary, a change of mode or a name it puts in quotation marks, and none may be left out in silence.
            changes.Add(path.Length > 0 ? new FileChange(path, added, removed, body.ToString()) : new FileChange(section.Split('\n')[0], added, removed, section[(section.IndexOf('\n', StringComparison.Ordinal) + 1)..]));
        }
        return changes;
    }

    // Only the C#: the project's own file can run commands in GitHub's build.
    private static bool IsTest(string path) => path.StartsWith("eve-tests/", StringComparison.Ordinal) && path.EndsWith(".cs", StringComparison.Ordinal);

    private static T Going<T>(CancellationToken stop, T item)
    {
        stop.ThrowIfCancellationRequested();
        return item;
    }

    // The record of the work, which runs nowhere: a README, and what eve-documentation holds in words and drawings. Any other .md may give orders to whoever
    // works beside it, so it is shown. A part known by its heading is never a record.
    private static bool IsRecord(string path) => !path.StartsWith(Heading, StringComparison.Ordinal) && !path.EndsWith("CLAUDE.md", StringComparison.Ordinal)
        && (Path.GetFileName(path) == "README.md" || path.StartsWith("eve-documentation/", StringComparison.Ordinal) && Path.GetExtension(path) is (".md" or ".drawio"));

    private static IEnumerable<Member> MembersOf(string path, string text, CancellationToken stop)
    {
        var root = CSharpSyntaxTree.ParseText(text, cancellationToken: stop).GetRoot(stop);
        foreach (var member in root.DescendantNodes().OfType<MemberDeclarationSyntax>().Where(member => member is not (BaseNamespaceDeclarationSyntax or TypeDeclarationSyntax { Members.Count: > 0 })))
        {
            stop.ThrowIfCancellationRequested();
            string type = member.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault()?.Identifier.Text ?? "";
            var span = member.SyntaxTree.GetLineSpan(member.FullSpan);
            int first = span.StartLinePosition.Line + 1, last = member.GetLocation().GetLineSpan().EndLinePosition.Line + 1;
            foreach (string name in NamesOf(member))
                yield return new Member(path, type, name, first, last, member);
        }
    }

    private static IEnumerable<string> NamesOf(MemberDeclarationSyntax member) => member switch
    {
        MethodDeclarationSyntax method => [method.Identifier.Text],
        PropertyDeclarationSyntax property => [property.Identifier.Text],
        ConstructorDeclarationSyntax constructor => [constructor.Identifier.Text],
        BaseFieldDeclarationSyntax field => field.Declaration.Variables.Select(variable => variable.Identifier.Text).Take(1),
        BaseTypeDeclarationSyntax type => [type.Identifier.Text],
        DelegateDeclarationSyntax type => [type.Identifier.Text],
        GlobalStatementSyntax => ["(top level)"],
        _ => [member.Kind().ToString()],
    };

    private static bool Touches(Member member, FileChange change)
        => change.Added.Any(line => line >= member.First && line <= member.Last) || change.Removed.Keys.Any(line => line > member.First && line <= member.Last);

    // The names a member uses, each with the type it is asked of where one is written. On the lines given alone, when any are.
    private static IEnumerable<(string? Type, string Name)> Uses(Member member, IReadOnlySet<int>? on)
        => member.Syntax.DescendantNodes().OfType<SimpleNameSyntax>().Where(name => on is null || on.Contains(LineOf(name))).Select(Use).Distinct();

    private static (string? Type, string Name) Use(SimpleNameSyntax name)
        => (name.Parent is MemberAccessExpressionSyntax access && access.Name == name ? access.Expression switch
        {
            SimpleNameSyntax type => type.Identifier.Text,
            MemberAccessExpressionSyntax type => type.Name.Identifier.Text,
            _ => "",
        } : name.Parent is MemberBindingExpressionSyntax ? "" : null, name.Identifier.Text);

    private static int LineOf(SyntaxNode node) => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

    // Which members a name may mean: the named type's, or this type's own when it stands alone, or whichever few in the repository are called that.
    private static IEnumerable<Member> Resolve(string? type, string name, Member from, Index index)
    {
        var called = Going(index.Stop, index).ByName[name].ToList();
        if (called.Count == 0)
            return [];
        if (type is null && called.Where(member => member.Type == from.Type).ToList() is { Count: > 0 } own)
            return own;
        if (type is { Length: > 0 } && called.Where(member => member.Type == type).ToList() is { Count: > 0 } theirs)
            return theirs;
        // A name standing alone that this type does not hold is a type's, a parameter's or a local's; only the first is worth following.
        if (type is null)
            return called.Where(member => member.Syntax is BaseTypeDeclarationSyntax or ConstructorDeclarationSyntax or DelegateDeclarationSyntax).Take(MostSharingAName);
        return called.Count <= MostSharingAName && index.UsedBy(name) <= MostUsingAName ? called : [];
    }

    private static List<(Member Of, int Line)> UsesOf(Member member, HashSet<Member> changed, Index index)
        => member.Syntax.DescendantNodes().OfType<SimpleNameSyntax>().SelectMany(name => Use(name) is var use ? Resolve(use.Type, use.Name, member, index).Where(changed.Contains).Select(of => (of, LineOf(name))) : [])
            .Distinct().ToList();

    private static string Whole(Member member, string[] lines) => string.Join("\n", lines[(member.First - 1)..member.Last]).Trim('\n') is var text && text.Length <= MostCharactersUsed
        ? text + "\n" : string.Create(CultureInfo.InvariantCulture, $"{text[..MostCharactersUsed]}\n(cut at {MostCharactersUsed:N0} of {text.Length:N0} characters)\n");

    private static string Marked(Member member, FileChange change, string[] lines)
    {
        int length = lines[(member.First - 1)..member.Last].Sum(line => line.Length + 1);
        var keep = length <= MostCharactersAMember ? null : Near(change.Added.Concat(change.Removed.Keys).Where(line => line >= member.First && line <= member.Last), member, LinesAround);
        return Written(member.First, member.Last, keep, change, lines);
    }

    private static string Around(IEnumerable<int> at, Member member, string[] lines) => Written(member.First, member.Last, Near(at, member, 1), null, lines);

    // A member is always known by its first line of code, whichever of its lines are shown.
    private static HashSet<int> Near(IEnumerable<int> at, Member member, int around)
        => at.SelectMany(line => Enumerable.Range(line - around, (2 * around) + 1)).Append(LineOf(member.Syntax)).Where(line => line >= member.First && line <= member.Last).ToHashSet();

    private static string Written(int first, int last, HashSet<int>? keep, FileChange? change, string[] lines)
    {
        var text = new StringBuilder();
        bool gap = false;
        for (int line = first; line <= last; line++)
        {
            if (change?.Removed.GetValueOrDefault(line) is { } old && (line > first || change.Added.Contains(line)))
                foreach (string was in old)
                    text.Append("- ").Append(was).Append('\n');
            if (keep is not null && !keep.Contains(line))
            {
                if (!gap)
                    text.Append("  ...\n");
                gap = true;
                continue;
            }
            gap = false;
            text.Append(change is null ? "" : change.Added.Contains(line) ? "+ " : "  ").Append(lines[line - 1]).Append('\n');
        }
        return text.ToString();
    }

    // Usings, a type's own line and what was taken out between members: only the lines themselves.
    private static string Outside(FileChange change, List<Member> touched, string[] lines, CancellationToken stop)
    {
        bool Inside(int line) => touched.Any(member => line >= member.First && line <= member.Last);
        var text = new StringBuilder();
        foreach (int line in change.Added.Concat(change.Removed.Keys).Distinct().Order())
        {
            stop.ThrowIfCancellationRequested();
            if (change.Removed.GetValueOrDefault(line) is { } old && !touched.Any(member => (line > member.First || change.Added.Contains(line)) && line >= member.First && line <= member.Last))
                foreach (string was in old)
                    text.Append("- ").Append(was).Append('\n');
            if (change.Added.Contains(line) && !Inside(line) && line <= lines.Length && lines[line - 1].Trim().Length > 0)
                text.Append("+ ").Append(lines[line - 1]).Append('\n');
        }
        return text.ToString();
    }
}
