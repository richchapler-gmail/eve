using System;
using System.Collections.Generic;
using System.Linq;

namespace maas;

// Storage as a protocol: Hearth's eight folders and the naming rules, written once here so the sorter files by the very rules the Storage page
// shows, never a second copy kept for the page.
public static class StorageLayout
{
    public sealed record StorageFolder(string Name, string Holds, string SortedBy);

    public sealed record StorageRule(string AppliesTo, string Rule, string Example);

    public const string Root = "Hearth";

    public static readonly IReadOnlyList<StorageFolder> Folders =
    [
        new("Inbox", "Everything as it arrives, never renamed here, and sorted from here every night", "One directory per source: OneDrive, iCloud, Scans, Old Backups"),
        new("Documents", "Letters, bills, statements, policies, records and forms", "Area, then who it came from: Home, Money, Health, Legal, Cars, School, Work"),
        new("Photos", "Pictures and videos together", "Year, then month"),
        new("Keepsakes", "The children's drawings, cards and school work", "Child, then year"),
        new("Family History", "The family tree, its records and old pictures of the generations before", "Family, then person"),
        new("Writing", "Books, papers and the dissertation", "Work, then version"),
        new("Eve", "Eve's own backups and working files", "What they are for"),
        new("Archive", "Extra shots of a burst, old versions and anything nobody is sure of", "Where it would have gone"),
    ];

    public static readonly IReadOnlyList<StorageRule> Rules =
    [
        new("Every File", "Nothing is ever deleted: a file that is not wanted goes to Archive", ""),
        new("Every File", "Every file keeps a record of what it was first called and where it was, so any move can be undone and any file found by asking", ""),
        new("Every File", "The same file twice is kept once", ""),
        new("Every Name", "The word a person would look for comes first, and the rest follows in the order they would narrow it", "Acme Water Bill 202612.pdf"),
        new("Every Name", "A date is in the name when the file is about a moment, such as a bill, a statement, a lease or a letter: the date that matters, never the file's own", "Cedar House Lease 20261231.pdf"),
        new("Every Name", "A date is always last and never first: year, month, day, hour and minute with nothing between them, only as exact as is known", "Acme Bank Letter 20261223.pdf"),
        new("Every Name", "A date that is worked out rather than known says about before it", "Sam Drawing - Red Barn about 2011.jpg"),
        new("Every Name", "Plain words, and only letters, digits, spaces, dots and hyphens", ""),
        new("Every Name", "A hyphen with a space either side comes before what tells two alike apart", "Lake Shore - Sunset.jpg"),
        new("Folders", "Plain or plural nouns in Title Case, one spelling for each person", "Family History"),
        new("Documents", "Who it came from, then its number if it has one, then what the document is, then its date when one matters", "Acme Insurance 12-345-678 Declarations.pdf"),
        new("Photos", "Who is in it, then where or what; a part not known is left out, never guessed", "Alex - Lake Shore.jpg"),
        new("Photos", "The date is inside every photo, so the name has it only when it tells two apart or the day is the point", "Alex and Sam - First Birthday 20261001.jpg"),
        new("Photos", "Who, where, when and what is going on are written inside the photo, so they go wherever the photo goes", ""),
        new("Photos", "The date is the one the camera wrote inside the photo, never the file's own date, which copying can reset", ""),
        new("Photos", "A date that is plainly wrong is corrected only as far as the picture proves, and the old date is kept", ""),
        new("Keepsakes", "The child, the kind, what it shows, then the year", "Sam Drawing - Purple Horse 2011.jpg"),
    ];

    // Written into the page's script as the Storage page's data, every @ and closing tag escaped as What's New's are.
    public static string Json()
        => System.Text.Json.JsonSerializer.Serialize(new
            {
                root = Root,
                folders = Folders.Select(folder => new { name = folder.Name, holds = folder.Holds, sortedBy = folder.SortedBy }),
                rules = Rules.Select(rule => new { appliesTo = rule.AppliesTo, rule = rule.Rule, example = rule.Example }),
            })
            .Replace("</", "<\\/", StringComparison.Ordinal).Replace("@", "\\u0040", StringComparison.Ordinal);
}
