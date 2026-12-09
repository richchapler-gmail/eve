using System;
using System.Collections.Generic;
using System.Text;


namespace maas.Deploy;

// Divides a KQL script into control commands, separate from the step so a test can call it without a deploy step or Kusto client.
internal static class KustoScriptSplitter
{
    // A command begins at a line starting with '.' and continues to the next; comment lines are not sent.
    // Both rules are suspended inside a string literal, so a multi-line docstring is not cut in half.
    internal static IReadOnlyList<string> Split(string script)
    {
        var commands = new List<string>();
        var current = new StringBuilder();
        var literal = new LiteralScanner();

        foreach (string rawLine in script.Split('\n'))
        {
            string line = rawLine.TrimEnd('\r');
            string trimmed = line.TrimStart();

            // A line only means anything structurally when the previous line closed every literal
            // it opened. Inside one, the line is text that belongs to the command already building.
            bool insideLiteral = literal.InsideLiteral;

            if (!insideLiteral && trimmed.StartsWith("//", StringComparison.Ordinal))
                continue;

            bool startsCommand = !insideLiteral && trimmed.StartsWith('.');

            if (startsCommand)
            {
                Flush(commands, current);
                current.Clear();
            }

            // Anything before the first command is preamble, so it is dropped rather than prepended
            // to the first command.
            if (startsCommand || current.Length > 0)
                current.AppendLine(line);

            literal.Consume(line);
        }

        Flush(commands, current);
        return commands;
    }

    // Position-carrying rather than a pure function, because the question is about the line before.
    private sealed class LiteralScanner
    {
        private char quote;
        private bool verbatim;

        internal bool InsideLiteral => quote != '\0';

        internal void Consume(string line)
        {
            for (int index = 0; index < line.Length; index++)
            {
                char character = line[index];

                if (InsideLiteral)
                {
                    if (!verbatim && character == '\\')
                    {
                        // A backslash consumes whatever follows, including a quote.
                        index++;
                        continue;
                    }

                    if (character != quote)
                        continue;

                    // In a verbatim literal a doubled quote is an escaped quote, not the end.
                    if (verbatim && index + 1 < line.Length && line[index + 1] == quote)
                    {
                        index++;
                        continue;
                    }

                    quote = '\0';
                    verbatim = false;
                    continue;
                }

                // Outside a literal, `//` runs to the end of the line and cannot open one.
                if (character == '/' && index + 1 < line.Length && line[index + 1] == '/')
                    return;

                if (character == '@' && index + 1 < line.Length && (line[index + 1] == '"' || line[index + 1] == '\''))
                {
                    verbatim = true;
                    quote = line[index + 1];
                    index++;
                    continue;
                }

                if (character is '"' or '\'')
                    quote = character;
            }

            // An open literal carries to the next line, so one unterminated quote is a single loud failure naming the command that owns it.
        }
    }

    private static void Flush(List<string> commands, StringBuilder current)
    {
        string command = current.ToString().Trim();

        if (command.Length > 0)
            commands.Add(command);
    }

}
