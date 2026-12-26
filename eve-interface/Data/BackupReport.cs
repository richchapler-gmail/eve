using System;
using System.Collections.Generic;

namespace maas.Data;

// What Hearth says of its night on list_backup_files, one copy of the names for Hearth and the function app, which writes the Logs line.
public static class BackupReport
{
    public const string Field = "report";
    // In the answer to a report, true when the line went to Logs or already had.
    public const string Written = "written";
    public const string Night = "night";
    public const string Outcome = "outcome";
    public const string Files = "files";
    public const string Bytes = "bytes";
    public const string Pieces = "pieces";
    public const string NightsWithout = "nightsWithout";
    public const string NewCertificate = "newCertificate";
    public const string Damaged = "damaged";
    // On list_backup_files' answer while the export is still being read, so Hearth asks again rather than counting a failure.
    public const string Reading = "reading";

    public const string Verified = "verified";
    public const string NoList = "no-list";
    public const string Unreachable = "unreachable";
    public const string BadSignature = "bad-signature";
    public const string BadList = "bad-list";
    public const string KeyChanged = "key-changed";
    public const string FarSmaller = "far-smaller";
    public const string TotalSize = "total-size";
    public const string DiskLow = "disk-low";
    public const string FolderOpen = "folder-open";
    public const string PieceMissing = "piece-missing";
    public const string DiskError = "disk-error";
    public const string KeptListDamaged = "kept-list-damaged";
    public const string StillReading = "still-reading";

    public static readonly IReadOnlyDictionary<string, string> Said = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Verified] = "whole and verified",
        [NoList] = "not taken, no signed list was given",
        [Unreachable] = "not taken, the calls did not get through",
        [BadSignature] = "refused, the list fails its signature",
        [BadList] = "refused, the list cannot be used",
        [KeyChanged] = "refused, the signing key is not the one Hearth holds",
        [FarSmaller] = "nothing removed, the list is far smaller than the last",
        [TotalSize] = "stopped, the backup is at its largest set size",
        [DiskLow] = "stopped, the disk is low",
        [FolderOpen] = "not taken, a folder is open or leads elsewhere",
        [PieceMissing] = "not whole, some files did not arrive as listed",
        [DiskError] = "not taken, Hearth could not finish writing it",
        [KeptListDamaged] = "whole, nothing removed, an earlier list is damaged",
        [StillReading] = "not taken yet, the export was still being read",
    };

    // These say something is wrong at once; the rest are an error only after two nights with no whole copy.
    public static readonly IReadOnlySet<string> AlwaysAnError = new HashSet<string>(StringComparer.Ordinal) { BadSignature, KeyChanged, FarSmaller, FolderOpen, KeptListDamaged };
}
