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
    // Money does not come back: any cost not said to be nothing, and any word or sign of money.
    private static readonly Regex SpendsMoney = new(@"\bcosts?\b(?!:? nothing\b)|\bspend(?:s|ing)?\b|\bpa(?:y|ys|ying|id|yments?)\b|\bfees?\b|\bcharg(?:e|es|ed|ing)\b|\bpric(?:e|es|ed|ing)\b|\bbill(?:s|ed|ing)?\b"
        + @"|\bcents?\b|\bdollars?\b|\beuros?\b|\bpounds?\b|\byen\b|\b(?:USD|EUR|GBP)\b|[$\u20ac\u00a3\u00a5]", Plain);
    // What would let eve go on without him, or changes how his yes or her rules work, told by its speaking of a press, a yes, an approval or being asked.
    private static readonly Regex ChangesHisYes = new(@"\b(?:without|no|your|fewer|any|one|a|every|each)\b[^.\r\n]{0,25}\bpress(?:es|ing)?\b|\bwithout (?:you|your|asking)\b|\byour (?:own |standing )?yes(?:es)?\b|\bapprov(?:e|es|ed|al|als|ing)\b|\bask(?:s|ed|ing)? you\b"
        + @"|\b(?:by (?:my|it)self|on (?:my|its) own)\b|\b(?:my|your|the|eve's) instructions?\b|\brules\b", Plain);
    private static readonly Regex LetsSomebodyIn = new(@"\baccess\b|\blet(?:s|ting)?\b[^.\r\n]{0,40}\bin\b|\bshar(?:e|es|ed|ing)\b|\binvit(?:e|es|ed|ing)\b|\brights\b", Plain);

    public static bool IsCareful(string words) => Careful.IsMatch(words);
    // Only a finished change going live, whose words open by saying so, and never one that cannot be undone, spends money, lets somebody in or changes how his
    // yes works. Any other question keeps its own press, since no list of words can hold what a model may write.
    // decision-approve-all-is-always-there-and-covers-finished-changes
    public static bool IsInApproveAll(string question, string words)
    {
        string whole = $"{question}\n{words}";
        return OpensGoingLive.IsMatch(words) && ApprovedChanges.Named(words).Count == 1
            && !IsCareful(whole) && !LetsSomebodyIn.IsMatch(whole) && !SpendsMoney.IsMatch(whole) && !ChangesHisYes.IsMatch(whole);
    }
    // The same of what a chat asked for, by what it would run.
    public static bool IsInApproveAll(string action, bool canBeUndone) => canBeUndone && action != AddUser.FunctionName;
}
