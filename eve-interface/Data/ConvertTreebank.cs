using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// The treebank's CoNLL-U lines: each token's word and its type, the fourth column. A multiword token's own line ("don't") has no type; its parts do.
public static class ConvertTreebank
{
    public static IReadOnlyList<PosTagEntry> Rows(IEnumerable<string> lines)
        => LexiconRows.Count(lines
            .Where(line => line.Length > 0 && line[0] != '#')
            .Select(line => line.Split('\t'))
            .Where(columns => columns.Length >= 4 && !columns[0].Contains('-') && !columns[0].Contains('.'))
            .Select(columns => (columns[1], columns[3], 1)));
}
