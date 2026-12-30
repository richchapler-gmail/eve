using System.Collections.Generic;

namespace maas.Data;

// LogTypes has its own file so each component that writes a line can link it without pulling in the graph types; the names are the diagram's.
// Every component that writes a line has one, and nothing dispatches on them in a switch, so a new component costs one string and one FilterValues entry.
public static class LogTypes
{
    // THE DESKTOP. What the WinUI app said while it was working.
    public const string Windows = "windows";

    // The value rows carried before the rename, which also covered deploy narration; read, never written. See LogVocabulary.
    public const string WindowsSuperseded = "app";

    // The phone's rows, from before the app was Eve's only channel, kept so Log can still filter them.
    public const string Telephone = "telephone";

    // The functions in the function app write their own lines, so a function that fails before returning is visible and a function's own lines are told apart from the app's.
    public const string Enrich = "enrich";
    public const string Process = "process";

    // What rows written before evefunction_infer became evefunction_process say; read, never written, and mapped by LogVocabulary because a Logs row is evidence.
    public const string ProcessSuperseded = "infer";

    // What Learn's lines say, read from past rows and offered in the filter; nothing writes it while Learn is buried.
    public const string Learn = "learn";

    // Its own Type rather than folded into fnGenerate: fnGenerate rows say a model was called, Complete rows say how a turn was delivered.
    public const string Complete = "complete";

    // ONE LINE PER LAUNCH, and nothing else may use this Type. It exists so the no-INFO rule can admit
    // the start row by who said it without admitting the desktop's whole narration with it.
    public const string Start = "start";

    // ONE LINE PER CONVERSATION: what PrepareConversation warmed and how long each step took, the record its saving is checked against.
    public const string Prepare = "prepare";

    // ONE LINE PER TRANSCRIBED TURN: how long each step of embed_turn took, so its time can be read rather than guessed.
    public const string Transcribe = "transcribe";

    // ONE TEST RUN: its start, its outcome and a row for each failure, so Logs shows what the suite found and why.
    public const string Test = "test";

    // ONE UPDATE PRESSED: what Update pulled, built and installed, or why not, so Logs shows what happened after the button.
    public const string Update = "update";

    // A job of eve-service on a device that failed, written once per new reason, so its whole reason is read in Logs rather than copied from the tray.
    public const string Service = "service";

    // A benchmark or lexicon loaded into Data Explorer or purged from it, step by step, so Logs shows where an import got to and why it stopped.
    public const string Import = "import";

    // Deploy work under its own Type, because a deploy is not a turn, has no channel, and would drown
    // the desktop's own lines.
    public const string Deploy = "deploy";

    // The probes: envelope capture, connection checks, anything that asks Azure a question
    // without changing it.
    public const string Probe = "probe";

    // One run of a scheduled pipeline, named for the member (a verb) rather than the machine, so Master can be added as another value.
    public const string Extract = "extract";

    // The spelling older Extract rows carry; read, never written.
    public const string ExtractSuperseded = "pipeline";

    // The stored value for old scheduled Learn rows, read through LogVocabulary and never written.
    public const string LearnSuperseded = "sleep";

    // A refined turn from the retired three-arm harness; read, never written, and still offered in the filter.
    public const string Verdict = "verdict";

    // A trial's start, finish and every failure of it or its steps, written by evaluate-start-trial and evaluate-run-step in Azure,
    // so a run that fails can be read in Logs.
    public const string Trial = "trial";

    // ONE LINE PER SCHEDULED RUN: the job that ran and its report, which send_event logs in place of a transcript, since developers write no memory.
    public const string Scheduled = "scheduled";

    // What a run says of itself as it works, one line a step, through send_log: its start, its stop and what went wrong, whatever model it runs on.
    public const string Run = "run";

    // Any function in evefunc that failed or refused its caller, written at the HTTP edge every invoke passes through.
    public const string Function = "function";

    // Never written; kept declared because LogVocabulary maps stored rows carrying it to Windows on read.
    public const string App = WindowsSuperseded;

    // Every Type Logs can be filtered by, in the turn's order, kept outside MainWindow so agreement with the stored values can be checked.
    // Superseded spellings are not offered, because selecting the current one matches both through LogVocabulary; all leads as the absence of a filter.
    public const string FilterAll = "all";

    public static readonly IReadOnlyList<string> FilterValues =
    [
        FilterAll,
        Windows,
        Start,
        Prepare,
        Transcribe,
        Telephone,
        Enrich,
        Complete,
        Process,
        Learn,
        Trial,
        Function,
        Test,
        Update,
        Service,
        Import,
        Deploy,
        Probe,
        Extract,
        Scheduled,
        Run,
        Verdict
    ];
}
