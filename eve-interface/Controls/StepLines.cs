using System;
using System.Collections.Generic;
using System.Linq;

namespace maas.Controls;

// A running list of steps as StepsBox shows it and copies it: the newest first, so the latest is where the eye lands.
public static class StepLines
{
    public static string NewestFirst(IEnumerable<string>? lines) => lines is null ? string.Empty : string.Join(Environment.NewLine, lines.Reverse());
}
