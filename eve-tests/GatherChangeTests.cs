using System.Diagnostics;
using System.Text.Json.Nodes;
using maas.Data;
using maas.Service;

namespace maas.Tests;

// What Hearth picks from a change for a reader who pays by the word: missing the line a danger stands on makes the reading worthless, and sending
// everything makes it cost what it did before.
public sealed class GatherChangeTests
{
    private const string Door = """
        namespace A;
        public sealed class Door
        {
            // Lets one in.
            public string Open(string who)
            {
                Check(who);
                return Shelf.Copy(who);
            }

            private void Check(string who) { }

            public int Unrelated() => 7;
        }
        """;

    private const string Shelf = """
        namespace A;
        public static class Shelf
        {
            public static string Copy(string words) => words + "UNCHECKED";
            public static string Other(string words) => "NEVER USED";
        }
        """;

    private const string Caller = """
        namespace A;
        public sealed class Caller
        {
            public string Ask(Door door)
            {
                int first = 1;
                int second = 2;
                int third = 3;
                return door.Open("someone");
            }
        }
        """;

    private const string Diff = """
        diff --git a/src/Door.cs b/src/Door.cs
        --- a/src/Door.cs
        +++ b/src/Door.cs
        @@ -6,2 +6,3 @@ public sealed class Door
             {
        -        CheckOld(who);
        +        Check(who);
                 return Shelf.Copy(who);
        diff --git a/eve-tests/DoorTests.cs b/eve-tests/DoorTests.cs
        --- a/eve-tests/DoorTests.cs
        +++ b/eve-tests/DoorTests.cs
        @@ -1,0 +2,1 @@
        +THE TEST'S OWN WORDS
        diff --git a/build.yml b/build.yml
        --- a/build.yml
        +++ b/build.yml
        @@ -1 +1 @@
        -run: old
        +run: new
        """;

    private static readonly Dictionary<string, string> Files = new() { ["src/Door.cs"] = Door, ["src/Shelf.cs"] = Shelf, ["src/Caller.cs"] = Caller };

    // A danger can stand on a line the change never touched, in what the changed member goes on to call, as one did in QueueTable.Freed.
    [Fact]
    public void WhatAChangedMemberUsesIsShownWhole()
    {
        var gathered = GatherChange.Gather(Diff, Files);

        Assert.Contains("words + \"UNCHECKED\"", gathered.Text, StringComparison.Ordinal);
        Assert.Contains("private void Check", gathered.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("NEVER USED", gathered.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Unrelated", gathered.Text, StringComparison.Ordinal);
    }

    // The old line stands beside the new one inside its member, so nothing is sent twice and what was taken away is still seen.
    [Fact]
    public void AChangedMemberShowsItsOldAndNewLines()
    {
        string text = GatherChange.Gather(Diff, Files).Text;

        Assert.Contains("-         CheckOld(who);\n+         Check(who);\n          return Shelf.Copy(who);", text, StringComparison.Ordinal);
        Assert.Contains("src/Door.cs:4-9 Door.Open", text, StringComparison.Ordinal);
    }

    // Who calls it is where somebody comes in, and the line that does says it; the rest of that member is not paid for.
    [Fact]
    public void WhoUsesAChangedMemberIsShownByItsLines()
    {
        string text = GatherChange.Gather(Diff, Files).Text;

        Assert.Contains("return door.Open(\"someone\");", text, StringComparison.Ordinal);
        Assert.DoesNotContain("int first", text, StringComparison.Ordinal);
    }

    // What is not C# is shown as its own change, and a test by its name alone.
    [Fact]
    public void OtherFilesAreShownByTheirChangeAndTestsByName()
    {
        string text = GatherChange.Gather(Diff, Files).Text;

        Assert.Contains("-run: old\n+run: new", text, StringComparison.Ordinal);
        Assert.Contains("eve-tests/DoorTests.cs: 1 lines added, not shown", text, StringComparison.Ordinal);
        Assert.DoesNotContain("THE TEST'S OWN WORDS", text, StringComparison.Ordinal);
    }

    // With no room for all of it the change itself is kept, and what was left out is named, so a reader never takes it for the whole.
    [Fact]
    public void WhatDoesNotFitIsNamed()
    {
        var gathered = GatherChange.Gather(Diff, Files, mostCharacters: 650);

        Assert.Contains("+         Check(who);", gathered.Text, StringComparison.Ordinal);
        Assert.Contains(gathered.LeftOut, name => name.Contains("Shelf.Copy", StringComparison.Ordinal));
        Assert.Contains("Shelf.Copy", gathered.Text[gathered.Text.IndexOf("== LEFT OUT", StringComparison.Ordinal)..], StringComparison.Ordinal);
    }

    // A removed line that opens with -- looks like a file's heading, and read as one it would hide every change after it.
    [Theory]
    [InlineData("-- a/evil.cs", "a removed line that reads as a heading")]
    [InlineData("@@ -1 +1 @@", "a removed line that reads as a hunk")]
    public void AChangesOwnWordsNeverMisleadTheReadingOfIt(string line, string equivalenceClass)
    {
        var change = Assert.Single(GatherChange.ReadDiff($"diff --git a/x.sql b/x.sql\n--- a/x.sql\n+++ b/x.sql\n@@ -1,1 +1,1 @@\n-{line}\n+kept\n"));

        Assert.True(change.Path == "x.sql" && change.Added.SetEquals([1]) && change.Removed[1].SequenceEqual([line]), equivalenceClass);
    }

    // The clone is read at the commit asked about and only as part of that pull request, and nothing in it is written out as files.
    [Fact]
    public async Task HearthReadsOneChangeFromItsClone()
    {
        string folder = Directory.CreateTempSubdirectory("gather-change-").FullName;
        try
        {
            string source = Path.Combine(folder, "source"), clone = Path.Combine(folder, "changes.git");
            Directory.CreateDirectory(Path.Combine(source, "src"));
            string Git(params string[] arguments)
            {
                using var git = Process.Start(new ProcessStartInfo("git", ["-c", "user.name=test", "-c", "user.email=test@example.com", "-c", "commit.gpgsign=false", "-c", "core.autocrlf=false", .. arguments]) { WorkingDirectory = source, RedirectStandardOutput = true, UseShellExecute = false })!;
                string output = git.StandardOutput.ReadToEnd().Trim();
                git.WaitForExit();
                return git.ExitCode == 0 ? output : throw new InvalidOperationException($"git {arguments[0]} exited {git.ExitCode}");
            }
            void Save(string text) { File.WriteAllText(Path.Combine(source, "src", "Door.cs"), text); File.WriteAllText(Path.Combine(source, "src", "Shelf.cs"), Shelf); Git("add", "."); Git("commit", "-qm", "a change"); }
            Git("init", "-q", "-b", "main");
            Save(Door.Replace("Check(who);", "CheckOld(who);", StringComparison.Ordinal));
            string main = Git("rev-parse", "HEAD");
            Git("checkout", "-qb", "work");
            Save(Door);
            string commit = Git("rev-parse", "HEAD");
            Git("update-ref", "refs/pull/7/head", commit);
            Git("checkout", "-q", "--orphan", "elsewhere");
            Save("class Elsewhere { }");
            string elsewhere = Git("rev-parse", "HEAD");
            var read = new ReadChange(clone, source);

            string text = await read.GatherAsync(7, commit, CancellationToken.None);
            Assert.Contains("+         Check(who);", text, StringComparison.Ordinal);
            Assert.Contains("UNCHECKED", text, StringComparison.Ordinal);
            Assert.Empty(Directory.EnumerateFiles(clone, "*.cs", SearchOption.AllDirectories));
            // Its own branch's commit is not another pull request's.
            await Assert.ThrowsAsync<InvalidOperationException>(() => read.GatherAsync(7, elsewhere, CancellationToken.None));
            foreach (var (pull, named) in new[] { (0, commit), (7, "main"), (7, "--output=x"), (7, commit + "\n") })
                await Assert.ThrowsAsync<ArgumentException>(() => read.GatherAsync(pull, named, CancellationToken.None));
            Assert.NotEqual(main, commit);
        }
        finally
        {
            // git marks its objects read only, and Windows will not delete such a file.
            foreach (string file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(folder, recursive: true);
        }
    }

    // A change Hearth cannot gather is said in her answer, since she writes nothing to Logs and silence would read as Hearth being off.
    [Fact]
    public async Task HearthSaysWhyAChangeWasNotGathered()
    {
        var work = new JsonObject { [HearthWork.JobField] = HearthWork.GatherChangeJob, [HearthWork.PullField] = 7, [HearthWork.CommitField] = "abc" };
        static Task<JsonObject> Status(CancellationToken token) => Task.FromResult(new JsonObject());

        var gathered = await TakeHearthWork.AnswerAsync(work, Status, CancellationToken.None, (pull, commit, _) => Task.FromResult($"{pull} {commit}"));
        var failed = await TakeHearthWork.AnswerAsync(work, Status, CancellationToken.None, (_, _, _) => throw new InvalidOperationException("no such pull request"));

        Assert.Equal("7 abc", gathered[HearthWork.GatheredField]!.GetValue<string>());
        Assert.Equal("no such pull request", failed[HearthWork.FailedField]!.GetValue<string>());
    }
}
