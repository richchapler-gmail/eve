using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace maas.Data;

// Which finished changes one press may say yes to together, by the words of their questions alone; the web page and the panel by the clock both ask here.
public static class ApproveAllRules
{
    private const RegexOptions Plain = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex Careful = new(@"\bsign(?:s|ed|ing)?[- ]?ins?\b|\bpermissions?\b|\broles?\b|\bdelet|\berase|\bpurge|\bgateway\b|\bsecurity\b|\bsecrets?\b|\bkey vault\b", Plain);
    // The one opening of a finished change's question, so its words begin with what a yes does.
    private static readonly Regex OpensGoingLive = new(@"^If you say yes, pull request #?[1-9][0-9]{0,5} goes live\b", RegexOptions.CultureInvariant);
    private static readonly Regex LetsSomebodyIn = new(@"\baccess\b|\blet(?:s|ting)?\b[^.\r\n]{0,40}\bin\b|\bshar(?:e|es|ed|ing)\b|\binvit(?:e|es|ed|ing)\b|\brights\b", Plain);

    public static bool IsCareful(string words) => Careful.IsMatch(words);
    // Approve All, on the web page and the panel alike, says yes only to a finished change going live, whose words open by saying so; any
    // other question, or one that lets somebody in, waits for its own press.
    public static bool IsInApproveAll(string question, string words)
        => OpensGoingLive.IsMatch(words) && ApprovedChanges.Named(words).Count == 1 && !IsCareful($"{question}\n{words}") && !LetsSomebodyIn.IsMatch($"{question}\n{words}");
}
