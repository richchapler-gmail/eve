using System.Text.RegularExpressions;
using eve.Deploy;

namespace eve.Tests;

// A tripwire on eve-documentation, which nothing compiles or references, so a stray file or an emptied record leaves no other trace.
public sealed class AgentInstructionsTests
{
    private static readonly string[] TopLevelFiles = ["CHANGELOG.md", "DECISIONS.md", "BACKLOG.md", "REPORTCARD.md", "eveDiagram.drawio", "eve-documentation.csproj"];

    // What Visual Studio and the build leave behind on a machine, not part of the record.
    private static readonly string[] BuildFolders = ["bin", "obj"];

    private static DirectoryInfo DocumentationFolder()
    {
        var documentation = new DirectoryInfo(Path.Combine(RepositoryFolder.FindUpward("eve.slnx")!, "eve-documentation"));
        Assert.True(documentation.Exists, "eve-documentation, the folder CLAUDE.md names as the one record, does not exist.");
        return documentation;
    }

    // Well-named files rather than folders, and one archive for what must be kept but is not read day to day.
    [Fact]
    public void TheDocumentationFolderHoldsItsNamedFilesAndOneArchive()
    {
        var documentation = DocumentationFolder();

        string[] files = documentation.GetFiles().Select(file => file.Name).OrderBy(name => name, StringComparer.Ordinal).ToArray();
        Assert.Equal(TopLevelFiles.OrderBy(name => name, StringComparer.Ordinal).ToArray(), files);

        string[] folders = documentation.GetDirectories().Select(folder => folder.Name).Where(name => !BuildFolders.Contains(name)).ToArray();
        Assert.Equal(["archive"], folders);

        // A kept document is named for what it holds and the month it was written, as CLAUDE.md allows any file kept but not read day to day.
        var archived = new Regex(@"^([A-Z0-9]+(-[A-Z0-9]+)*-\d{4}-\d{2}\.md|[a-z0-9-]+\.drawio)$");
        string[] stray = documentation.GetDirectories("archive")[0].GetFiles()
            .Select(file => file.Name)
            .Where(name => !archived.IsMatch(name))
            .ToArray();
        Assert.True(stray.Length == 0, $"Only dated kept documents and retired diagrams belong in archive/: {string.Join(", ", stray)}");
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
}
