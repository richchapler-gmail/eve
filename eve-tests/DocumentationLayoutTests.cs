using maas.Deploy;

namespace maas.Tests;

// A tripwire on eve-documentation, which nothing compiles or references, so a stray file or an emptied record leaves no other trace.
public sealed class DocumentationLayoutTests
{
    private static readonly string[] TopLevelFiles = ["CHANGELOG.md", "BACKLOG.md", "REPORTCARD.md", "eveDiagram.drawio", "eve-documentation.csproj"];

    // What Visual Studio and the build leave behind on a machine, not part of the record.
    private static readonly string[] BuildFolders = ["bin", "obj"];

    private static DirectoryInfo DocumentationFolder()
    {
        var documentation = new DirectoryInfo(Path.Combine(RepositoryFolder.FindUpward("eve.slnx")!, "eve-documentation"));
        Assert.True(documentation.Exists, "eve-documentation, the folder CLAUDE.md names as the one record, does not exist.");
        return documentation;
    }

    // Well-named files rather than folders; the history before this repository is the private archive's, so no folder holds it here.
    [Fact]
    public void TheDocumentationFolderHoldsItsNamedFilesAndNoFolders()
    {
        var documentation = DocumentationFolder();

        string[] files = documentation.GetFiles().Select(file => file.Name).OrderBy(name => name, StringComparer.Ordinal).ToArray();
        Assert.Equal(TopLevelFiles.OrderBy(name => name, StringComparer.Ordinal).ToArray(), files);

        string[] folders = documentation.GetDirectories().Select(folder => folder.Name).Where(name => !BuildFolders.Contains(name)).ToArray();
        Assert.Empty(folders);
    }

    // An empty record reads as a round that was done and not written up rather than as a file nobody finished.
    [Fact]
    public void EveryDocumentHasSomethingInIt()
    {
        var documentation = DocumentationFolder();
        string[] empty = documentation.GetFiles("*", SearchOption.AllDirectories)
            .Where(file => !BuildFolders.Any(folder => Path.GetRelativePath(documentation.FullName, file.FullName).StartsWith(folder + Path.DirectorySeparatorChar)))
            .Where(file => file.Length == 0)
            .Select(file => file.Name)
            .ToArray();

        Assert.True(empty.Length == 0, "These documents are empty: " + string.Join(", ", empty));
    }

    // The Documentation page opens each tab with a summary of its file so the owner need not read the wall below, and a tab naming a file
    // that has moved would answer 404 on the web; each tab is read from the page the gateway serves.
    [Fact]
    public void EveryDocumentationTabNamesAFileThatExistsAndOpensWithASummary()
    {
        string repository = RepositoryFolder.FindUpward("eve.slnx")!;
        var tabs = System.Text.RegularExpressions.Regex.Matches(WebInterface.Page("o", "m", "h"), """\["([^"]+)", "([^"]+\.md)"(?:, "([^"]*)")?\]""");

        Assert.True(tabs.Count >= 11, $"The Documentation page lists {tabs.Count} tabs.");
        foreach (System.Text.RegularExpressions.Match tab in tabs)
        {
            Assert.True(File.Exists(Path.Combine(repository, tab.Groups[2].Value)), $"{tab.Groups[1].Value} reads {tab.Groups[2].Value}, which is not in the repository.");
            Assert.True(tab.Groups[3].Value.Length >= 40, $"{tab.Groups[1].Value} has no summary above its file.");
        }
    }

    // draw.io refuses a diagram with anything before <mxfile, a byte order mark among them, as "Invalid file data", and one with two pages of one
    // id as "Duplicate page ID"; the mark was there from 2026-11-27 and three duplicated pages from 1.2026.1201.1415, both until 1.2026.1201.1805.
    [Fact]
    public void TheDiagramOpensInDrawIo()
    {
        string path = Path.Combine(DocumentationFolder().FullName, "eveDiagram.drawio");
        Assert.Equal("<mxfile", System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(path).Take(7).ToArray()));
        var pageIds = System.Xml.Linq.XDocument.Load(path).Root!.Elements("diagram").Select(page => (string?)page.Attribute("id")).ToArray();
        Assert.Equal(pageIds.Distinct().Count(), pageIds.Length);
    }

    // Git compares lines, so boxes sharing one put every two branches that touch the diagram in conflict, and leveling leaves those for a run that may have
    // ended: decision-the-diagram-keeps-a-line-for-each-box
    [Fact]
    public void TheDiagramKeepsALineForEachBox()
    {
        var boxes = System.Xml.Linq.XDocument.Load(Path.Combine(DocumentationFolder().FullName, "eveDiagram.drawio"), System.Xml.Linq.LoadOptions.SetLineInfo)
            .Descendants("mxCell").ToArray();
        string[] shared = boxes.GroupBy(box => ((System.Xml.IXmlLineInfo)box).LineNumber).Where(line => line.Count() > 1)
            .Select(line => $"line {line.Key}: {string.Join(", ", line.Take(3).Select(box => (string?)box.Attribute("id")))}").ToArray();

        Assert.NotEmpty(boxes);
        Assert.True(shared.Length == 0, "Put a line break before each <mxCell; these share one: " + string.Join("; ", shared));
    }
}
