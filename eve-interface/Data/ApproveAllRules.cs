using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace maas.Data;

// Which of the things waiting one press may say yes to together, by the words of a question alone; the web page and the panel by the clock both ask here.
public static class ApproveAllRules
{
    private const RegexOptions Plain = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex Careful = new(@"\bsign(?:s|ed|ing)?[- ]?ins?\b|\bpermissions?\b|\broles?\b|\bdelet|\berase|\bpurge|\bgateway\b|\bsecurity\b|\bsecrets?\b|\bkey vault\b|\b(?:can['\u2019]?t|cannot|can not|never) be (?:undone|taken back)\b|\bcan it be undone:? no\b|\bin your name\b", Plain);
    // The one opening of a finished change's question, so its words begin with what a yes does.
    private static readonly Regex OpensGoingLive = new(@"^If you say yes, pull request #?[1-9][0-9]{0,5} goes live\b", RegexOptions.CultureInvariant);
    // Any other question has to say what a yes does and that it can be undone, since "these go" is an erasing no list of words would catch.
    private static readonly Regex SaysWhatAYesDoes = new(@"\bif you say yes\b", Plain);
    private static readonly Regex SaysItCanBeUndone = new(@"\bcan it be undone:? yes\b|\b(?:it|this) can be undone\b", Plain);
    private static readonly Regex SpendsMoney = new(@"\bspend(?:s|ing)?\b|\bcents?\b|\$\s?[0-9.]*[1-9]", Plain);
    // What would let eve go on without him, or changes how his yes or her rules work, told by its speaking of a press, a yes, an approval or being asked.
    private static readonly Regex ChangesHisYes = new(@"\b(?:without|no|your|fewer|any|one|a|every|each)\b[^.\r\n]{0,25}\bpress(?:es|ing)?\b|\bwithout (?:you|your|asking)\b|\byour (?:own |standing )?yes(?:es)?\b|\bapprov(?:e|es|ed|al|als|ing)\b|\bask(?:s|ed|ing)? you\b"
        + @"|\b(?:by (?:my|it)self|on (?:my|its) own)\b|\b(?:my|your|the|eve's) instructions?\b|\brules\b", Plain);
    private static readonly Regex LetsSomebodyIn = new(@"\baccess\b|\blet(?:s|ting)?\b[^.\r\n]{0,40}\bin\b|\bshar(?:e|es|ed|ing)\b|\binvit(?:e|es|ed|ing)\b|\brights\b", Plain);

    public static bool IsCareful(string words) => Careful.IsMatch(words);
    // Left for a press of its own: what cannot be undone, money, who may get in, what changes how his yes works, two changes behind one question, and a
    // question that does not say enough to tell. decision-approve-all-covers-every-question-but-those-worth-their-own-press
    public static bool IsInApproveAll(string question, string words)
    {
        string whole = $"{question}\n{words}";
        bool told = OpensGoingLive.IsMatch(words) || (SaysWhatAYesDoes.IsMatch(words) && SaysItCanBeUndone.IsMatch(words) && !SpendsMoney.IsMatch(whole));
        return told && ApprovedChanges.Named(words).Count < 2 && !IsCareful(whole) && !LetsSomebodyIn.IsMatch(whole) && !ChangesHisYes.IsMatch(whole);
    }
    // The same of what a chat asked for, by what it would run.
    public static bool IsInApproveAll(string action, bool canBeUndone) => canBeUndone && action != AddUser.FunctionName;
}
