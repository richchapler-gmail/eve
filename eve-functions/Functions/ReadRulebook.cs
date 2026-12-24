using System;
using System.IO;

namespace maas.Functions;

// Private: a manager's rulebook as the repository holds it, built into the function app, so a run here and any other reads the same page.
public static class ReadRulebook
{
    public static string Read(string name)
    {
        using var stream = typeof(ReadRulebook).Assembly.GetManifestResourceStream($"maas.rulebook.{name}.md")
            ?? throw new InvalidOperationException($"The function app was built without the rulebook {name}.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
