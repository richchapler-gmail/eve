using System;
using System.Collections.Generic;
using System.Linq;
using System.Security;

namespace maas.Deploy;

// The web interface, version zero: one page the gateway serves itself under the prefix alone, so it shares an origin with the gateway's sign-in
// and Eve MCP and needs no host, no CORS and no new resource. It signs in through the gateway's own OAuth, as Claude's connector does, and
// reads eve through her MCP tools alone, get_cost first. eve-documentation/DECISIONS.md#decision-a-web-interface-reads-eve-through-mcp-alone
public static class WebInterface
{
    public static string ApiName(DeployContext context) => $"{context.PermanentPrefix}-web-interface";

    // The path is a property of the one API, not its name, so moving it changes that one API; a second API with the same display name is refused.
    public static string Path(DeployContext context) => context.PermanentPrefix;

    // Where the page is served and where the sign-in returns to; the gateway's authorize step lets this address through beside Claude's.
    public static string Url(DeployContext context) => $"{DeployAzureApiManagement.GatewayUrl(context)}/{Path(context)}/";

    // The page as the gateway returns it: the HTML with the deployment's addresses written in, escaped for the policy's XML. A policy reads
    // "{{" as a named value and "@(" as an expression, so the page holds neither.
    // The build that deployed the page, shown in its header, and its What's New, the releases the desktop build carries; both left out of the
    // step's lineage, so a new build alone does not redeploy the gateway.
    public static string PagePolicy(DeployContext context, string build = "", IReadOnlyList<WhatsNewRelease>? whatsNew = null)
        => "<policies><inbound><base /><return-response><set-status code=\"200\" reason=\"OK\" />"
            + "<set-header name=\"Content-Type\" exists-action=\"override\"><value>text/html; charset=utf-8</value></set-header>"
            + "<set-header name=\"Cache-Control\" exists-action=\"override\"><value>no-store</value></set-header>"
            + "<set-body>" + SecurityElement.Escape(Page(EveOAuth.Issuer(context), DeployApiManagementMcpServer.Endpoint(context), Url(context), build, whatsNew)) + "</set-body>"
            + "</return-response></inbound><backend><base /></backend><outbound><base /></outbound><on-error><base /></on-error></policies>";

    // The releases as JSON the page reads, every @ written as its escape so no subject can read to the gateway as an expression.
    public static string WhatsNewJson(IReadOnlyList<WhatsNewRelease>? releases)
        => System.Text.Json.JsonSerializer.Serialize((releases ?? []).Select(release => new { build = release.Build, when = release.When, changes = release.Changes }))
            .Replace("@", "\\u0040", StringComparison.Ordinal);

    // The desktop's Graph page itself, its renderer unchanged, as the web Graph tab's frame: the WebView's message channel stood in for by the
    // frame's, its two libraries from the CDN since a policy cannot carry them, and the whole written as a JSON string the page hands the frame.
    public static string GraphPage()
    {
        static string Resource(string name)
        {
            using var stream = typeof(WebInterface).Assembly.GetManifestResourceStream("eve.Graph." + name)
                ?? throw new InvalidOperationException($"The build carries no eve.Graph.{name}.");
            using var reader = new System.IO.StreamReader(stream);
            return reader.ReadToEnd();
        }
        const string channel = "<script>window.chrome = window.chrome || {}; window.chrome.webview = { addEventListener: function (type, handler) { "
            + "window.addEventListener(\"message\", function (event) { if (event.source === window.parent) handler({ data: event.data }); }); }, "
            + "postMessage: function (message) { window.parent.postMessage({ graph: message }, \"*\"); } };</script>";
        string page = System.Text.RegularExpressions.Regex.Replace(Resource("index.html"), "<meta http-equiv=\"Content-Security-Policy\"[^>]*>", string.Empty);
        return page
            .Replace("<script src=\"render-errors.js\"></script>", channel + "<script>" + Resource("render-errors.js") + "</script>", StringComparison.Ordinal)
            .Replace("<script src=\"vendor/three.min.js\"></script>", "<script src=\"https://cdn.jsdelivr.net/npm/three@0.159.0/build/three.min.js\"></script>", StringComparison.Ordinal)
            .Replace("<script src=\"vendor/3d-force-graph.min.js\"></script>", "<script src=\"https://cdn.jsdelivr.net/npm/3d-force-graph@1.73.4/dist/3d-force-graph.min.js\"></script>", StringComparison.Ordinal)
            .Replace("<script src=\"graph.js\"></script>", "<script>" + Resource("graph.js") + "</script>", StringComparison.Ordinal);
    }

    // Written into the page's script, so a closing tag inside it is broken up and every @ is its escape, as What's New's are.
    public static string GraphPageJson()
        => System.Text.Json.JsonSerializer.Serialize(GraphPage()).Replace("</", "<\\/", StringComparison.Ordinal).Replace("@", "\\u0040", StringComparison.Ordinal);

    public static string Page(string oauth, string mcp, string home, string build = "", IReadOnlyList<WhatsNewRelease>? whatsNew = null)
    {
        string page = Template.Replace("__OAUTH__", oauth, StringComparison.Ordinal)
            .Replace("__MCP__", mcp, StringComparison.Ordinal)
            .Replace("__HOME__", home, StringComparison.Ordinal)
            .Replace("__BUILD__", build.Length == 0 ? "" : "Build: " + build, StringComparison.Ordinal)
            .Replace("__WHATSNEW__", WhatsNewJson(whatsNew), StringComparison.Ordinal)
            .Replace("__GRAPHPAGE__", GraphPageJson(), StringComparison.Ordinal);
        if (page.Contains("{{", StringComparison.Ordinal) || page.Contains("@(", StringComparison.Ordinal) || page.Contains("@{", StringComparison.Ordinal))
            throw new InvalidOperationException("The web interface page holds text the gateway's policy would read as a named value or an expression.");
        return page;
    }

    private const string Template = """
<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>eve</title>
<link rel="icon" type="image/png" href="data:image/png;base64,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">
<style>
  /* The web interface's standard look: every page builds from these classes, and every chart draws through stackedBarChart or pieChart,
     so a new page or chart takes this look without styling of its own. */
  :root { --ink: #e8eef6; --ink-quiet: #9fb3cc; --ink-soft: #b8c8dc; --ground: #0f1b2d; --raised: #162741; --line: #23344d;
          --panel: #fff; --panel-ink: #1b2738; --panel-quiet: #5b6b80; --panel-line: #e3e8ef; --header: 44px; }
  html, body { height: 100%; }
  body { margin: 0; font-family: "Segoe UI", system-ui, sans-serif; background: var(--ground); color: var(--ink); overflow: hidden; }
  header { height: var(--header); box-sizing: border-box; display: flex; align-items: center; justify-content: space-between; padding: 0 16px; border-bottom: 1px solid var(--line); }
  header h1 { margin: 0; font-family: "Segoe Script", "Segoe UI", cursive; font-weight: 400; font-size: 19px; line-height: 1; }
  /* One tight line, as Azure's portal: the name at the left, the build under it; at the right who is signed in over whose memory the turn uses,
     the name pressed for Sign Out. */
  main { height: calc(100% - var(--header)); box-sizing: border-box; padding: 14px 16px; }
  .corner { display: flex; align-items: center; gap: 14px; font-size: 11px; color: var(--ink-quiet); }
  .corner .who { display: flex; flex-direction: column; align-items: flex-end; line-height: 1.2; }
  .corner button.person { font-size: 12px; color: #fff; }
  .corner #acting { font-size: 10px; color: var(--ink-quiet); }
  .corner #acting:hover { color: #fff; }
  .popover.menu { width: auto; padding: 8px 14px; }
  .popover.menu button.link { color: var(--panel-ink); font-size: 13px; }
  /* The side bar: a navigation group holds navigation items, each a page; what is beneath an item is a tab on its page. */
  .shell { display: grid; grid-template-columns: max-content 1fr; gap: 16px; height: 100%; }
  /* As narrow as its words, so a page has the rest of the width. */
  nav { white-space: nowrap; padding: 0 12px; display: flex; flex-direction: column; min-height: 100%; box-sizing: border-box; }
  header .left { display: flex; align-items: center; gap: 12px; }
  header .brand { display: flex; flex-direction: column; line-height: 1.15; }
  header .brand .name { display: flex; align-items: baseline; gap: 10px; }
  header .brand button.build { align-self: flex-start; padding: 0; font-size: 10px; color: var(--ink-quiet); }
  /* A navigation group is larger than the items it holds, so a child never reads bigger than its parent. */
  nav .group { font-size: 13px; font-weight: 600; color: var(--ink-quiet); text-transform: uppercase; letter-spacing: .04em; margin: 12px 0 4px; }
  /* A page with no group, the Dashboard, sits at a group's level and in its type, so the side bar reads as one list of levels. */
  nav a.top { font-size: 13px; font-weight: 600; color: var(--ink-quiet); text-transform: uppercase; letter-spacing: .04em; padding: 4px 0; margin: 4px 0; border-radius: 0; }
  nav a.top:hover { background: transparent; color: var(--ink); }
  nav a.top.current { background: transparent; color: var(--ink); font-weight: 600; }
  nav a { display: block; color: var(--ink); text-decoration: none; padding: 5px 10px; border-radius: 6px; font-size: 12px; }
  nav a:hover { background: var(--raised); }
  nav a.current { background: #23446e; }
  /* A page fills the window below the header and never scrolls past it; a part that can grow, a table, scrolls inside its own panel. */
  /* A page is the desktop's canvas: white and rounded, its page bar at the top, the way every desktop page is laid out. */
  .page { display: flex; flex-direction: column; gap: 10px; height: 100%; min-height: 0; box-sizing: border-box; background: var(--panel); color: var(--panel-ink); border-radius: 8px; padding: 10px; }
  .page[hidden] { display: none; }
  .fill { flex: 1; min-height: 0; }
  .scroll { overflow: auto; }
  /* The page bar: the desktop's light rounded bar of standard buttons, each a glyph and a word, with the page's status at its right. */
  /* Every dropdown carries its header above it, small, so what it narrows is read before what it is set to. */
  label.dropdown { display: inline-flex; flex-direction: column; gap: 1px; } label.dropdown > span { font-size: 10px; color: var(--panel-quiet); padding-left: 2px; }
  .toolbar { display: flex; gap: 6px; align-items: center; background: #f1f3f6; border: 1px solid var(--panel-line); border-radius: 8px; padding: 5px 6px; }
  .toolbar .status { margin-left: auto; color: var(--panel-quiet); font-size: 12px; }
  /* The standard button, as the desktop's: small type and a silver outline on white, whatever bar it sits on. */
  .toolbar button, .toolbar button.quiet, .dialog button.secondary { background: #fff; color: var(--panel-ink); border: 1px solid #c3c9d1; border-radius: 4px; padding: 3px 9px; font-size: 11px; }
  .toolbar button:hover { border-color: #8f98a3; }
  .toolbar button .glyph { margin-right: 5px; color: var(--panel-quiet); }
  button { background: #2f6fb3; color: #fff; border: 0; border-radius: 6px; padding: 6px 12px; font-size: 13px; cursor: pointer; }
  button.quiet { background: transparent; border: 1px solid #3a5272; }
  button.link { background: transparent; border: 0; padding: 0; font-size: 12px; color: #c8d6e8; }
  button.link:hover { text-decoration: underline; }
  select, .toolbar input { background: #fff; color: var(--panel-ink); border: 1px solid #c3c9d1; border-radius: 4px; padding: 3px 4px; font-size: 11px; }
  /* A card: a figure with its label above and its detail below, small enough that a row of them is read at a glance. */
  .cards { display: grid; grid-template-columns: repeat(auto-fit, minmax(190px, 1fr)); gap: 10px; }
  .card { background: #fff; border: 1px solid var(--panel-line); border-radius: 8px; padding: 10px 12px; }
  .card .label { font-size: 11px; color: var(--panel-quiet); text-transform: uppercase; letter-spacing: .04em; }
  .card .value { font-size: 20px; font-weight: 600; margin-top: 2px; }
  .card .split, .card .fresh { font-size: 11px; color: var(--panel-quiet); margin-top: 2px; }
  .note { font-size: 12px; color: var(--panel-quiet); }
  /* A panel: white, rounded, a small title above what it holds. */
  .panel { background: var(--panel); color: var(--panel-ink); border: 1px solid var(--panel-line); border-radius: 8px; padding: 10px 12px; box-sizing: border-box; display: flex; flex-direction: column; min-height: 0; }
  .panel-title { font-size: 11px; color: var(--panel-quiet); margin-bottom: 4px; }
  .panels { display: grid; grid-template-columns: 2fr 1fr; gap: 10px; }
  /* A dashboard: gridstack.js's grid of widgets, which the owner can move and resize, each widget a panel with its title; every dashboard is
     built through addWidgets, so they are all alike. */
  .grid-stack-item-content.panel { inset: 5px; }
  /* A widget reads header, then item title, then date, then bullets, each a step smaller, set here once for every widget and list. */
  .widget .panel-title { display: flex; justify-content: space-between; font-size: 15px; font-weight: 600; color: var(--panel-ink); border-bottom: 1px solid var(--panel-line); padding-bottom: 5px; margin-bottom: 8px; }
  .item-title { font-size: 13px; font-weight: 700; margin-top: 10px; }
  .item-title:first-child { margin-top: 0; }
  .item-date { font-size: 12px; color: var(--panel-quiet); }
  /* Each release is a pill, as the Queue's parents are, so the builds space evenly; its date is smallest, and a dash marks a change only where there are several. */
  .release { cursor: copy; border: 1px solid var(--panel-line); border-radius: 10px; background: #e7ecf3; padding: 5px 10px; margin: 0 0 6px; }
  .release:hover { border-color: #23446e; }
  .release .item-title { margin-top: 0; } .release .item-date { font-size: 8px; }
  .release ul.item-bullets { list-style: none; padding-left: 0; } .release ul.item-bullets li:not(:only-child)::before { content: "- "; }
  .release .copied { font-size: 11px; font-weight: 400; color: #2e7d32; }
  ul.item-bullets { margin: 2px 0 0; padding-left: 16px; font-size: 11px; }
  /* A chart's legend: small and quiet below it, centred, since what it names is already in the chart's colours. */
  .chart { flex: 1; min-height: 0; position: relative; }
  .chart canvas { position: absolute; inset: 0; }
  .swatch { display: inline-block; width: 7px; height: 7px; border-radius: 2px; margin-right: 4px; }
  /* A table: headings that stay while its rows scroll, a row with rows beneath it expanding when pressed and collapsing when pressed again. */
  table.tree { width: 100%; border-collapse: collapse; font-size: 12px; }
  table.tree th { position: sticky; top: 0; background: var(--panel); text-align: left; font-weight: 600; color: var(--panel-quiet); border-bottom: 1px solid var(--panel-line); padding: 5px 8px; }
  table.tree td { padding: 4px 8px; border-bottom: 1px solid #f0f3f7; }
  table.tree .number { text-align: right; }
  table.tree tr.open-able { cursor: pointer; }
  table.tree .chevron { display: inline-block; width: 14px; color: var(--panel-quiet); }
  /* Tabs: what sits beneath a navigation item, a strip of words above the page bar, the open one underlined, as the desktop's are. */
  .tabs { display: flex; gap: 18px; border-bottom: 1px solid var(--panel-line); padding: 0 4px; }
  /* A filter sits at the page bar's right, after its buttons and status, as on the desktop. */
  .toolbar select.filter { margin-left: 6px; }
  .page-part { display: flex; flex-direction: column; gap: 10px; min-height: 0; }
  .page-part[hidden] { display: none; }
  /* Operational's tabs as the desktop drew them: the transcript's turn in its blue box, the drawn graph on its dark ground, and each table's
     footer with its pager at the right. */
  .toolbar .at-right { margin-left: auto; width: 320px; }
  .table-footer { display: flex; align-items: center; gap: 6px; justify-content: flex-end; font-size: 12px; color: var(--panel-quiet); }
  .table-footer .status { margin-right: auto; }
  .table-footer button, .summary-line button.standard, .test-row button { background: #fff; color: var(--panel-ink); border: 1px solid #c3c9d1; border-radius: 4px; padding: 3px 9px; font-size: 11px; }
  .table-footer .switch { display: inline-flex; align-items: center; gap: 4px; font-size: 11px; }
  .summary-line { display: flex; align-items: center; gap: 12px; font-size: 12px; color: #000; }
  .summary-line span { flex: 1; }
  .test-box { background: #f8fafc; border: 1px solid #bfd8ee; border-radius: 6px; padding: 4px 10px; display: flex; flex-direction: column; gap: 4px; font-size: 12px; }
  .test-title { font-weight: 600; color: #111827; }
  .test-row { display: flex; gap: 8px; }
  .test-row input { flex: 1; border: 1px solid #c3c9d1; border-radius: 4px; padding: 3px 6px; font-size: 12px; }
  .test-row button.accent { background: #23446e; color: #fff; border-color: #23446e; }
  .tier-pill { display: inline-block; border-radius: 8px; padding: 0 7px; font-size: 11px; line-height: 16px; color: #000; }
  .tier-Bronze { background: #f1d8c2; } .tier-Silver { background: #e2e5ea; } .tier-Gold { background: #f6e7a8; }
  .turn { position: relative; margin: 2px 3px 14px; padding: 6px 10px 14px; background: #1f4466; border-radius: 6px; }
  .turn .headline { text-align: right; font-size: 14px; line-height: 22px; font-weight: 600; color: #fff; }
  .turn .sections { display: grid; grid-template-columns: 112px minmax(0, 1fr); column-gap: 8px; row-gap: 4px; }
  .turn .label { font-size: 11px; line-height: 15px; color: #d6e2ee; margin-top: 2px; }
  .turn .label.sub { margin-left: 4px; }
  .turn .value { background: #fff; border-radius: 4px; padding: 2px 14px 2px 6px; display: flex; gap: 8px; align-items: flex-start; min-width: 0; cursor: pointer; }
  .turn .value .text { flex: 1; min-width: 0; font-size: 11px; line-height: 15px; color: #000; white-space: pre-wrap; overflow-wrap: anywhere; user-select: text; }
  .turn .value .text.one { max-height: 38px; overflow-y: auto; }
  .turn .value .text.response { color: #0e6b3f; }
  .turn .value .text.packed { color: #374151; }
  .turn .value .text.missing { color: #6b7280; }
  .turn .vector { font-family: Consolas, monospace; font-size: 9px; color: #6b7280; margin-top: 2px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; max-width: 40%; }
  .turn .pills { display: flex; flex-wrap: wrap; gap: 3px 4px; margin: 1px 0; flex: 1; min-width: 0; }
  .turn .stack { display: flex; flex-direction: column; gap: 4px; flex: 1; min-width: 0; }
  .tpill { display: inline-flex; align-items: center; gap: 6px; max-width: 100%; box-sizing: border-box; background: #f2f2f2; border: 1px solid #d0d0d0; border-radius: 9px; padding: 0 7px; font-size: 11px; line-height: 15px; color: #000; white-space: nowrap; }
  .tpill.half { max-width: 50%; }
  .tpill .words { overflow: hidden; text-overflow: ellipsis; min-width: 0; }
  .tpill.kind { background: #fff; padding: 1px 2px 1px 7px; }
  .tpill .kindbox { background: #f2f2f2; border: 1px solid #d0d0d0; border-radius: 7px; padding: 0 5px 1px; font-size: 10px; color: #6b7280; line-height: 13px; }
  .tpill b { font-weight: 600; }
  .spin { width: 12px; height: 12px; border: 2px solid #c7d6e6; border-top-color: #23446e; border-radius: 50%; animation: spin 0.9s linear infinite; flex: none; margin-top: 1px; }
  @keyframes spin { to { transform: rotate(360deg); } }
  .score { display: grid; grid-template-columns: 72px 160px auto minmax(0, 1fr); column-gap: 8px; align-items: center; font-size: 11px; line-height: 15px; }
  .score .bar { height: 9px; background: #f2f2f2; border-radius: 2px; }
  .score .bar span { display: block; height: 100%; background: #1f4466; border-radius: 2px; }
  .score .tpill { max-width: 420px; }
  .score .numbers { white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .score .equation { grid-column: 2 / span 3; font-size: 11px; color: #555; margin-bottom: 4px; user-select: text; }
  .score .equation .total { font-weight: 700; font-size: 12px; color: #000; }
  .timeline { background: #fff; border-radius: 4px; padding: 6px 8px; display: flex; align-items: flex-start; min-width: 0; }
  .timeline .stretch { flex: 1; min-width: 0; display: flex; flex-direction: column; }
  .timeline .lane { position: relative; height: 16px; }
  .timeline .lane .rule { position: absolute; top: 0; bottom: 0; width: 1px; background: #e5e7eb; }
  .timeline .lane .step { position: absolute; top: 1px; height: 14px; }
  .timeline .ticks { position: relative; height: 13px; font-size: 8px; color: dimgray; }
  .timeline .ticks span { position: absolute; top: 1px; white-space: nowrap; }
  .timeline .break { width: 52px; flex: none; display: flex; flex-direction: column; align-items: center; font-size: 9px; color: dimgray; }
  .timeline .legend { align-self: center; display: flex; gap: 10px; border: 1px solid #d0d0d0; border-radius: 4px; padding: 1px 6px 2px; margin-top: 2px; font-size: 9px; color: #000; white-space: nowrap; max-width: 100%; overflow: hidden; }
  .timeline .legend i { display: inline-block; width: 7px; height: 7px; border-radius: 2px; margin-right: 3px; vertical-align: middle; }
  .turn .lanes .label { height: 16px; padding-top: 3px; box-sizing: border-box; margin-top: 0; }
  .turn .footer { display: flex; flex-wrap: wrap; gap: 3px 4px; margin: 6px 0 0 120px; }
  .turn .when { position: absolute; right: -5px; bottom: -5px; background: #fff; border-radius: 8px; }
  .turn .when span { display: inline-block; font-size: 11px; padding: 0 6px 1px; border-radius: 8px; color: #3e6a93; background: rgba(62, 106, 147, 0.12); border: 1px solid rgba(62, 106, 147, 0.55); }
  .press-overlay { position: fixed; inset: 0; background: rgba(15, 27, 45, .35); display: flex; align-items: center; justify-content: center; z-index: 60; }
  .press-overlay div { background: #fff; color: #000; max-width: min(900px, 80vw); max-height: 80vh; overflow: auto; padding: 14px 16px; border-radius: 8px; font-size: 12px; line-height: 17px; white-space: pre-wrap; user-select: text; }
  .graph-page { display: grid; grid-template-columns: minmax(0, 1fr) 320px; gap: 12px; background: #0b1622; border-radius: 8px; padding: 12px; }
  .graph-page.collapsed { grid-template-columns: minmax(0, 1fr) 40px; }
  .graph-stage { position: relative; min-height: 0; }
  .graph-stage iframe { width: 100%; height: 100%; border: 0; display: block; }
  .graph-status { position: absolute; top: 10px; right: 10px; padding: 5px 10px; border-radius: 6px; background: rgba(19, 42, 64, .8); border: 1px solid #3a5878; color: #d6e2ee; font-size: 12px; pointer-events: none; }
  .graph-overlay { position: absolute; inset: 0; background: #0b1622; border-radius: 4px; display: flex; align-items: center; justify-content: center; text-align: center; color: #d6e2ee; font-size: 12px; padding: 24px; }
  .graph-overlay[hidden] { display: none; }
  .graph-overlay .title { font-size: 14px; font-weight: 600; color: #fff; margin-bottom: 8px; }
  .graph-side { background: #132a40; border: 1px solid #3a5878; border-radius: 8px; padding: 14px; color: #d6e2ee; font-size: 12px; overflow-y: auto; display: flex; flex-direction: column; gap: 6px; min-height: 0; }
  .graph-collapse { align-self: flex-end; background: transparent; border: 0; color: #d6e2ee; font-size: 14px; padding: 0 4px; }
  .graph-side-name { display: none; writing-mode: vertical-rl; cursor: pointer; }
  .graph-page.collapsed .graph-side { padding: 8px 6px; }
  .graph-page.collapsed .graph-side-name { display: block; }
  .graph-page.collapsed .graph-side-content { display: none; }
  .graph-search { border: 1px solid #3a5878; border-radius: 6px; padding: 10px; display: flex; flex-direction: column; gap: 10px; }
  .graph-search input { background: #fff; color: #000; border: 1px solid #c3c9d1; border-radius: 4px; padding: 4px 6px; font-size: 12px; }
  .graph-hops { display: flex; justify-content: space-between; align-items: center; }
  .graph-hops input { width: 80px; }
  .graph-search-line { font-size: 11px; }
  .graph-search button { background: #fff; color: var(--panel-ink); border: 1px solid #c3c9d1; border-radius: 4px; padding: 4px 9px; font-size: 12px; }
  .graph-rule { height: 1px; background: rgba(255, 255, 255, .2); margin: 4px 0; }
  .graph-selection .heading { font-weight: 600; color: #fff; margin: 8px 0 2px; overflow-wrap: anywhere; }
  .graph-selection .row-label { font-size: 11px; color: rgba(255, 255, 255, .6); }
  .graph-selection .row-text { color: #fff; overflow-wrap: anywhere; user-select: text; margin-bottom: 4px; white-space: pre-wrap; }
  .graph-selection .note { color: rgba(255, 255, 255, .6); }
  .header-filter { display: flex; align-items: center; gap: 4px; cursor: pointer; font-weight: 600; width: 100%; }
  .header-filter .funnel { color: var(--panel-quiet); font-size: 10px; }
  .header-filter .hf-value { font-weight: 400; color: var(--panel-quiet); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .hf-pop { position: fixed; z-index: 70; background: #fff; border: 1px solid #c3c9d1; border-radius: 6px; padding: 6px; box-shadow: 0 4px 14px rgba(0, 0, 0, .15); }
  .hf-pop input, .hf-pop select { font-size: 12px; padding: 3px 6px; width: 260px; }
  .hf-pop .hf-list { max-height: 360px; overflow-y: auto; display: flex; flex-direction: column; gap: 2px; font-size: 12px; }
  .hf-pop .hf-list label { display: flex; gap: 6px; align-items: center; } .hf-pop .hf-list input { width: auto; }
  .data-table .dim { color: #555; }
  .data-table .mono { font-family: Consolas, monospace; }
  /* A list beside the one row it opens, read as the tool writes it. */
  .split { display: grid; grid-template-columns: minmax(0, 3fr) minmax(0, 2fr); gap: 10px; min-height: 0; }
  .detail-text { white-space: pre-wrap; font-size: 12px; line-height: 1.5; }
  tr.chosen td { background: #e7ecf3; }
  tr.open-row { cursor: pointer; }
  .toolbar [hidden] { display: none; }
  td .row-buttons { display: inline-flex; gap: 4px; }
  td .row-buttons button { background: #fff; color: var(--panel-ink); border: 1px solid #c3c9d1; border-radius: 4px; padding: 2px 8px; font-size: 11px; }
  /* Configure: an instruction a card with its words and who saved it, and a setting a slider with its value and what it does. */
  /* The desktop's standard buttons: 28 high at the body size, 22 high a size down inside a row of content, the accent for a box's one action. */
  .std { height: 28px; padding: 0 8px; font-size: 12px; background: #fff; color: var(--panel-ink); border: 1px solid #c3c9d1; border-radius: 4px; display: inline-flex; align-items: center; gap: 6px; white-space: nowrap; }
  .std.small { height: 22px; padding: 0 6px; font-size: 11px; gap: 4px; }
  .std.accent { background: #23446e; border-color: #23446e; color: #fff; }
  .std:disabled { opacity: .5; }
  /* The desktop's icons themselves, Windows' own icon font, on the machines the owner uses. */
  .mdl { font-family: "Segoe Fluent Icons", "Segoe MDL2 Assets"; font-size: 1em; line-height: 1; }
  /* Metadata as the desktop drew it: Words' table framed beside its filters, Locations' lines of pills, Exclusions' two drop areas of pills. */
  .words-widgets, .sources-widgets { height: 280px; flex: none; }
  .sources-filter { font-size: 11px; padding: 1px 4px; border: 1px solid #c3c9d1; border-radius: 4px; margin-left: 8px; }
  .words-body { display: grid; grid-template-columns: minmax(0, 1fr) 180px; gap: 12px; min-height: 0; }
  .words-frame { border: 1px solid #bfd8ee; border-radius: 4px; display: flex; flex-direction: column; min-height: 0; }
  .words-frame .data-table { flex: 1; }
  .words-pager { display: flex; align-items: center; padding: 4px 8px; border-top: 1px solid #bfd8ee; font-size: 12px; color: #374151; }
  .words-pager span { flex: 1; text-align: center; }
  .words-pane { overflow-y: auto; display: flex; flex-direction: column; gap: 16px; font-size: 12px; }
  .words-pane .pane-title { font-weight: 600; margin-bottom: 4px; }
  .words-pane label { display: flex; gap: 6px; align-items: center; margin: 2px 0; }
  .data-table .word-cell { font-weight: 600; color: #0f4c93; }
  .data-table .unused { opacity: .6; }
  .quiet-line { color: #374151; }
  .location-lines { display: flex; flex-direction: column; gap: 6px; }
  .location-line { display: flex; flex-wrap: wrap; gap: 6px; }
  .location-pill { background: #eef5fc; border: .5px solid #000; border-radius: 11px; padding: 3px 10px; font-size: 11px; color: #0f4c93; cursor: pointer; }
  .location-pill.leaf { cursor: default; }
  .location-pill.chosen { background: #132f4c; color: #fff; }
  .exclusion-add { display: grid; grid-template-columns: 220px 1fr auto; gap: 8px; }
  .exclusion-add input { font-size: 14px; border: 1px solid #c3c9d1; border-radius: 4px; padding: 4px 8px; }
  .exclusion-heading { font-size: 14px; font-weight: 600; color: #0f4c93; }
  .exclusion-heading-row { display: flex; align-items: center; gap: 8px; } .exclusion-heading-row .exclusion-heading { flex: 1; }
  .exclusion-area { border-radius: 6px; padding: 8px; min-height: 48px; display: flex; flex-wrap: wrap; gap: 6px; align-content: flex-start; box-sizing: border-box; }
  .exclusion-area.excluded { background: #fdf2f2; border: 1px solid #e8b4b4; }
  .exclusion-area.proposed { background: #f3f7fb; border: 1px solid #bfd8ee; }
  .exclusion-area.over { outline: 2px solid #23446e; outline-offset: 2px; }
  .exclusion-pill { border-radius: 11px; padding: 2px 9px; font-size: 11px; cursor: grab; user-select: none; }
  .excluded .exclusion-pill { background: #b42318; border: 1px solid #912018; color: #fff; }
  .proposed .exclusion-pill { background: #fff; border: 1px solid #bfd8ee; color: #0f4c93; }
  .exclusion-area .empty { font-size: 12px; color: #6b7280; }
  /* Logs as the desktop drew it: the table filtered from its headings, a run's detail rows indented, and the pressed row whole in the panel under it. */
  .log-detail { background: #f8fafc; border: 1px solid #d0d0d0; border-radius: 4px; max-height: 320px; overflow-y: auto; padding: 10px 12px; display: flex; flex-direction: column; gap: 6px; }
  .log-detail-head { display: flex; gap: 8px; align-items: flex-start; }
  .log-detail-head span { flex: 1; font-size: 14px; font-weight: 600; color: #111827; user-select: text; white-space: pre-wrap; }
  .log-detail-facts { font-size: 12px; color: #6b7280; user-select: text; }
  .log-detail-text { font-size: 12px; font-family: Consolas, monospace; color: #111827; white-space: pre-wrap; user-select: text; }
  .deploy-runs { font-size: 12px; display: flex; flex-direction: column; gap: 2px; } .deploy-runs .dim { color: var(--panel-quiet); }
  .data-table .level-ERROR { color: #b42318; font-weight: 600; } .data-table .level-WARN { color: #8a5a00; }
  /* Benchmarks as the desktop drew them: a blue box per benchmark of darker set cards, each with its badge off its corner; Questions' blue cards in
     three columns, a contested one edged white; Question Sets' table beside its mix and the chosen set's questions. */
  .toolbar .bar-rule { width: 1px; align-self: stretch; background: #c3c9d1; margin: 0 4px; }
  .toolbar .check { display: inline-flex; gap: 4px; align-items: center; font-size: 12px; } .toolbar .check.at-right { margin-left: auto; }
  .bench-group { background: #1f4466; border-radius: 6px; padding: 6px 10px 8px; margin-bottom: 6px; color: #fff; }
  .bench-group > .head { display: flex; gap: 10px; align-items: baseline; cursor: pointer; font-size: 14px; font-weight: 600; }
  .bench-group > .head .reference { font-size: 12px; font-weight: 400; color: #d6e2ee; }
  .set-card { position: relative; margin: 6px 5px 5px 0; background: #2b5580; border: 2px solid transparent; border-radius: 6px; padding: 8px; display: flex; gap: 10px; cursor: pointer; }
  .set-card.selected { border-color: #fff; }
  .set-card .name { font-size: 12px; font-weight: 600; } .set-card .line { font-size: 12px; color: #d6e2ee; margin-left: 10px; }
  .set-card .facts { font-size: 11px; color: #afc4d8; margin-top: 4px; }
  .badge-hang { position: absolute; right: -5px; bottom: -9px; background: #fff; border-radius: 8px; }
  .state-badge { display: inline-block; font-size: 10px; padding: 0 6px 1px; border-radius: 8px; border: 1px solid; white-space: nowrap; }
  .state-badge.done { color: #1b7f4b; background: rgba(27, 127, 75, .12); border-color: rgba(27, 127, 75, .55); }
  .state-badge.partial { color: #8a5a00; background: rgba(237, 161, 0, .14); border-color: rgba(237, 161, 0, .6); }
  .state-badge.none { color: #6b7280; background: rgba(107, 114, 128, .1); border-color: rgba(107, 114, 128, .5); }
  .set-detail { background: #fff; border: 1px solid #d0d0d0; border-radius: 4px; padding: 12px 14px; display: flex; flex-direction: column; gap: 10px; }
  .set-detail .title { font-size: 14px; font-weight: 600; } .set-detail .description { font-size: 12px; color: #374151; }
  .set-detail .facts { display: grid; grid-template-columns: max-content 1fr; gap: 4px 14px; font-size: 12px; } .set-detail .facts span:nth-child(odd) { font-weight: 600; }
  .question-cards { display: grid; grid-template-columns: repeat(3, minmax(0, 1fr)); gap: 6px; margin: 0 12px 8px 0; align-items: stretch; }
  .question-card { background: #1f4466; border: 2px solid #1f4466; border-radius: 4px; padding: 6px 10px; display: flex; flex-direction: column; gap: 6px; color: #fff; }
  .question-card.contested { border-color: #fff; }
  .question-card .lines { cursor: pointer; display: flex; flex-direction: column; gap: 2px; flex: 1; }
  .question-card .question { font-size: 14px; } .question-card .expected { font-size: 12px; color: #c9d6e3; }
  .question-card .footing { font-size: 11px; color: #c9d6e3; cursor: pointer; } .question-card .footing b { color: #fff; }
  .contest-box { background: #eef5fc; border: 1px solid #c8ddef; border-radius: 4px; padding: 7px 10px; display: flex; flex-direction: column; gap: 6px; color: #000; font-size: 12px; }
  .contest-box textarea { min-height: 48px; font: inherit; font-size: 12px; border: 1px solid #c3c9d1; border-radius: 4px; padding: 4px 6px; }
  .contest-box .presses { display: flex; gap: 8px; }
  .set-line { display: flex; gap: 8px; align-items: center; font-size: 12px; }
  .question-sets { display: grid; grid-template-columns: max-content minmax(0, 1fr); gap: 12px; min-height: 0; }
  .question-sets-right { display: flex; flex-direction: column; gap: 8px; min-height: 0; }
  .qs-row { display: grid; grid-auto-flow: column; grid-auto-columns: 84px; grid-template-columns: 86px; gap: 4px; padding: 5px 8px; border-radius: 4px; margin-bottom: 2px; font-size: 13px; color: #1f2937; align-items: center; }
  .qs-row span { text-align: center; } .qs-row span:first-child { text-align: left; font-weight: 600; }
  .qs-row.header { background: #f2f2f2; font-size: 11px; font-weight: 600; } .qs-row.plain { background: #fff; }
  .qs-row.set { background: #e8f1fa; cursor: pointer; } .qs-row.set.chosen { background: #0e2740; color: #fff; }
  .qs-bar { display: grid; grid-template-columns: 170px minmax(40px, 1fr) auto; gap: 8px; align-items: center; font-size: 12px; color: #1f2937; margin-bottom: 4px; }
  .qs-bar .track span { display: block; height: 14px; border-radius: 2px; background: #0e2740; }
  .question-set-detail { border: 1px solid #d0d0d0; border-radius: 6px; padding: 10px 14px; flex: 1; min-height: 0; }
  .question-set-detail .set-title { font-size: 18px; font-weight: 600; color: #0e2740; }
  .question-set-detail .stratum { font-size: 14px; font-weight: 600; color: #1f2937; margin: 10px 0 2px; }
  .question-set-detail .item { font-size: 12px; color: #374151; margin: 1px 0 1px 12px; user-select: text; }
  /* The dashboard's own: the list Add Widget opens, each offer a line with its Add, and the ✕ on a widget's title that takes it off. */
  .widget-picker { background: #fff; border: 1px solid #c3c9d1; border-radius: 6px; padding: 8px 10px; display: flex; flex-direction: column; gap: 6px; max-width: 520px; font-size: 12px; }
  .widget-picker[hidden] { display: none; }
  .widget-offer { display: flex; gap: 10px; align-items: center; justify-content: space-between; }
  .widget-remove { margin-left: 6px; background: transparent; border: 0; color: var(--panel-quiet); font-size: 12px; cursor: pointer; padding: 0 2px; }
  .widget-remove:hover { color: #b42318; }
  .widget-line { font-size: 12px; margin: 2px 0; } .widget-line .dim, .widget-line.dim, .widget-offer .dim { color: #6b7280; }
  /* The Queue: a box per subject that expands and collapses, and the details pane beside the list, the bar between them dragged to size it. */
  .subject-box { margin-bottom: 8px; }
  .subject-head { display: flex; align-items: center; gap: 8px; font-size: 13px; font-weight: 600; color: var(--panel-ink); cursor: pointer; padding: 4px 6px; border-radius: 6px; background: #eef2f7; }
  .subject-head .chevron { width: 10px; color: var(--panel-quiet); } .subject-head .count { font-weight: 400; color: var(--panel-quiet); font-size: 11px; }
  .subject-body { display: flex; flex-direction: column; gap: 4px; padding: 6px 0 0 10px; }
  .queue-row .pill.chosen { outline: 2px solid #23446e; }
  .queue-split { display: grid; grid-template-columns: minmax(0, 1fr); gap: 0; min-height: 0; }
  .splitter { cursor: col-resize; width: 6px; background: transparent; border-left: 1px solid var(--panel-line); margin-left: 4px; }
  .splitter[hidden] { display: none; } .splitter:hover { background: #dbe3ee; }
  .queue-detail { display: flex; flex-direction: column; gap: 8px; font-size: 12px; }
  .queue-detail[hidden] { display: none; }
  .detail-head { display: flex; align-items: flex-start; gap: 8px; } .detail-title { flex: 1; font-size: 14px; font-weight: 600; }
  .detail-field { display: flex; flex-direction: column; gap: 2px; } .detail-field span { font-weight: 600; color: var(--panel-quiet); font-size: 11px; }
  .detail-field input, .detail-field select, .detail-field textarea { font: inherit; font-size: 12px; border: 1px solid #c3c9d1; border-radius: 4px; padding: 4px 6px; }
  .detail-buttons { display: flex; gap: 8px; align-items: center; }
  .detail-section { font-weight: 600; margin-top: 6px; border-top: 1px solid var(--panel-line); padding-top: 6px; }
  .history-row { margin: 2px 0; } .history-row .when { color: var(--panel-quiet); }
  .comment { border: 1px solid var(--panel-line); border-radius: 6px; padding: 6px 8px; margin: 4px 0; color: var(--panel-ink); }
  .comment.approved { border-color: rgba(27, 127, 75, .55); background: rgba(27, 127, 75, .05); }
  .comment-head .when { color: var(--panel-quiet); } .comment-text { white-space: pre-wrap; user-select: text; margin-top: 2px; }
  .queue-list .badge.due { background: #e6f0fa; color: #1f4f80; } .queue-list .badge.late { background: #fbe3e3; color: #9b1c1c; }
  .queue-list .pill.over-into { box-shadow: inset -6px 0 0 #2f6fb4; } .queue-list .subject-head.over { outline: 2px solid #2f6fb4; }
  .comment-box { font: inherit; font-size: 12px; border: 1px solid #c3c9d1; border-radius: 4px; padding: 4px 6px; }
  .std.approve { background: #1b7f4b; border-color: #1b7f4b; color: #fff; }
  /* The side bar is always arrangeable: each item's faint grip drags it, a page's children sit indented under it and move with it. */
  /* Eve's mark sits white at the foot of the side bar, as wide as it, so every page carries her signature. */
  nav .nav-mark { display: block; width: 100%; margin: auto 0 4px; padding-top: 24px; opacity: .9; }
  .nav-tools { margin-top: 14px; display: flex; gap: 10px; } .nav-tools button { font-size: 11px; color: var(--ink-quiet); }
  .nav-section { min-height: 6px; }
  .nav-item { position: relative; } .nav-item.dragging { opacity: .5; }
  .nav-item .grip { position: absolute; left: -12px; top: 5px; font-size: 9px; color: #a9bdd3; opacity: .6; cursor: move; user-select: none; }
  .nav-item:hover > .grip { opacity: 1; color: #fff; }
  /* A group moves by its grip as a page does, and a page inside a group sits as a child does under its page, so every level lines up. */
  nav .group { position: relative; } nav .group > .grip { position: absolute; left: -12px; top: 3px; font-size: 9px; color: #a9bdd3; opacity: .6; cursor: move; user-select: none; } nav .group:hover > .grip { opacity: 1; color: #fff; } nav .group.dragging { opacity: .5; }
  .nav-item.in-group > .grip { left: 2px; top: 6px; opacity: .45; } .nav-item.in-group > a { padding-left: 12px; }
  .nav-child { position: relative; } .nav-child .grip { left: 2px; top: 4px; opacity: .45; } .nav-child:hover .grip { opacity: 1; color: #fff; } .nav-child.dragging { opacity: .5; }
  nav a.child { padding: 3px 10px 3px 12px; font-size: 12px; }
  /* A group or a page with tabs is a box, as the desktop draws them: its name pressed expands or collapses it, its chevron at the right says which,
     its grip at the left moves it; collapsed until opened, and only one open at a time, so the side bar stays one short list. */
  nav .nav-box { position: relative; border: 1px solid rgba(255, 255, 255, .22); border-radius: 6px; margin: 6px 0; padding: 2px 6px 4px; }
  nav .nav-box.open { border-color: rgba(255, 255, 255, .45); }
  nav .nav-box > .grip, nav .nav-box > .group > .grip { position: absolute; left: 2px; top: 9px; font-size: 9px; color: #a9bdd3; opacity: 0; cursor: move; user-select: none; }
  nav .nav-box:hover > .grip, nav .nav-box:hover > .group > .grip { opacity: .8; }
  nav .nav-box .group, nav .nav-box > a.top { display: flex; align-items: center; justify-content: space-between; gap: 16px; margin: 0; padding: 5px 4px 5px 10px; cursor: pointer; }
  nav .chevron { font-family: "Segoe MDL2 Assets", "Segoe Fluent Icons"; font-size: 10px; color: #a9bdd3; }
  /* Settings sits at the foot of the side bar, as an app's settings do, rather than beside who is signed in. */
  nav a.settings-link .mdl { margin-right: 6px; }
  nav [contenteditable="true"] { outline: 1px dashed rgba(255, 255, 255, .35); border-radius: 3px; }
  /* Configure as the desktop drew it: Packing's blue box of six callouts, and Instructions' add box over a card per instruction. */
  .lead { font-size: 12px; color: #000; opacity: .75; }
  .blue-box { background: #1f4466; border-radius: 6px; padding: 6px 8px 8px; display: flex; flex-direction: column; gap: 6px; }
  .blue-box .box-head { display: flex; align-items: center; gap: 8px; }
  .blue-box .box-head .title { flex: 1; font-size: 14px; font-weight: 600; color: #fff; }
  .white-box { background: #fff; border-radius: 5px; padding: 8px 10px; display: flex; flex-direction: column; gap: 8px; }
  .callout { background: #eef5fc; border: 1px solid #c8ddef; border-radius: 4px; padding: 7px 10px; display: flex; align-items: center; gap: 10px; }
  .callout .name { width: 190px; flex: none; font-size: 12px; font-weight: 600; color: #000; }
  .callout input[type=range] { width: 180px; flex: none; }
  .callout .number { width: 36px; flex: none; font-size: 12px; color: #000; }
  .callout .meaning { font-size: 11px; color: #000; opacity: .65; max-width: 560px; }
  .hint-line { font-size: 11px; color: #000; opacity: .65; }
  .body-line { font-size: 12px; color: #000; }
  .add-box { background: #f8fafc; border: 1px solid #bfd8ee; border-radius: 6px; padding: 4px 10px; display: flex; gap: 8px; align-items: flex-start; }
  .add-box input, .instruction-card textarea { flex: 1; font: inherit; font-size: 12px; border: 1px solid #c3c9d1; border-radius: 4px; padding: 4px 6px; }
  .instruction-card { margin: 2px 0; padding: 4px 10px; background: #e8f1fa; border: 1px solid #bfd8ee; border-radius: 6px; display: flex; flex-direction: column; gap: 2px; }
  .instruction-card .row { display: flex; gap: 8px; align-items: flex-start; }
  .instruction-card .text { flex: 1; font-size: 12px; color: #111827; white-space: pre-wrap; user-select: text; }
  .instruction-card .actions { display: flex; gap: 6px; }
  .instruction-card .footer { font-size: 11px; color: #6b7280; white-space: nowrap; }
  .settings input[type=number] { width: 64px; font: inherit; font-size: 12px; border: 1px solid #c3c9d1; border-radius: 4px; padding: 2px 4px; }
  /* Where a page's data comes from sits above it, one short chart, a bar a source. */
  .panel.sources { height: 190px; flex: none; display: flex; flex-direction: column; }
  /* A pill is one thing that can be pressed or dragged: a word, a queue item. */
  .pill-area { display: flex; flex-wrap: wrap; align-content: flex-start; gap: 6px; padding: 4px; }
  .pill-area.over, .pill.over { outline: 2px solid #23446e; outline-offset: 2px; }
  .pill { display: inline-flex; align-items: center; gap: 6px; padding: 3px 10px; border: 1px solid var(--panel-line); border-radius: 999px; background: #f1f3f6; font-size: 12px; cursor: grab; user-select: none; }
  .pill:hover { border-color: #23446e; }
  .pill .quiet { color: var(--panel-quiet); font-size: 11px; }
  /* The queue reads as nested pills, a child under its parent by a step and a line, an item's dependencies named on it. */
  .queue-list { display: flex; flex-direction: column; gap: 4px; }
  .queue-row { border-left: 1px solid var(--panel-line); }
  .queue-row.top { border-left: 0; }
  .queue-row .pill { max-width: 100%; white-space: normal; }
  .queue-row .pill.parent { font-weight: 600; background: #e7ecf3; font-size: 13px; }
  .queue-row:not(.top) .pill:not(.parent) { font-size: 11px; }
  /* What an item's state is shows as small boxes inside its pill, as a noun's parts do on the desktop; one waiting on another sits greyed under it. */
  .pill .badge { display: inline-block; border: 1px solid var(--panel-line); background: #fff; border-radius: 4px; padding: 0 5px; font-size: 10px; font-weight: 400; color: var(--panel-quiet); line-height: 16px; }
  .pill .badge.status { color: #8a5a00; border-color: #e7c873; background: #fff8e1; }
  .pill.pending { opacity: .55; background: #eceff3; }
  /* A dialog over the page, its text boxes and buttons in the page's own light look so every word reads. */
  .dialog-back { position: fixed; inset: 0; background: rgba(10,20,35,.45); z-index: 20; display: flex; align-items: center; justify-content: center; }
  .dialog-back[hidden] { display: none; }
  .dialog { background: #fff; color: var(--panel-ink); border-radius: 10px; padding: 16px 18px; width: min(560px, 92vw); display: flex; flex-direction: column; gap: 10px; box-shadow: 0 10px 40px rgba(0,0,0,.4); }
  .dialog .panel-title { font-size: 15px; font-weight: 600; border-bottom: 1px solid var(--panel-line); padding-bottom: 6px; }
  .dialog label { display: flex; flex-direction: column; gap: 3px; font-size: 12px; color: var(--panel-quiet); }
  .dialog input, .dialog textarea, .dialog select { font: inherit; font-size: 13px; color: var(--panel-ink); background: #fff; border: 1px solid #d5dce5; border-radius: 5px; padding: 6px 8px; }
  .dialog textarea { min-height: 90px; resize: vertical; }
  .dialog .buttons { display: flex; justify-content: flex-end; gap: 8px; }

  /* Locations expand to what they hold and collapse again, one indent a level. */
  .locations details { margin-left: 14px; }
  .locations > details { margin-left: 0; }
  .locations summary { cursor: pointer; padding: 2px 0; font-size: 12px; }
  .locations .leaf { margin-left: 28px; font-size: 12px; padding: 1px 0; }
  .locations .count { color: var(--panel-quiet); font-size: 11px; }
  table.tree input.rate { width: 70px; text-align: right; font: inherit; }
  .tabs button { background: transparent; color: var(--panel-quiet); border: 0; border-bottom: 2px solid transparent; border-radius: 0; padding: 6px 2px; font-size: 13px; }
  .tabs button.current { color: var(--panel-ink); font-weight: 600; border-bottom-color: #23446e; }
  table.tree td.actions { white-space: nowrap; text-align: right; }
  table.tree button.step { background: transparent; color: var(--panel-quiet); border: 1px solid var(--panel-line); padding: 0 6px; font-size: 11px; }
  table.tree textarea { width: 100%; box-sizing: border-box; min-height: 60px; font: inherit; }
  #notes { font-size: 12px; color: var(--panel-quiet); margin: 0; }
  .popover { position: fixed; top: 52px; right: 24px; width: 380px; max-height: 70vh; overflow: auto; z-index: 10; background: #fff; color: var(--panel-ink); border: 1px solid var(--panel-line); border-radius: 8px; padding: 10px 12px; box-shadow: 0 6px 24px rgba(0,0,0,.35); }
  .popover .panel-title button.link { color: var(--panel-quiet); }
  /* A table: AG Grid Community, every table on the web drawn through dataTable, its headings its filters as the desktop's HeaderFilter is. */
  .data-table { height: 100%; }
  /* When the page last read Eve, ghost text at the foot of every page, the same way on each. */
  .updated { display: none; }
  nav #navUpdated { font-size: 10px; color: #fff; text-align: center; margin-bottom: 8px; min-height: 13px; }
</style>
<link rel="stylesheet" href="https://cdn.jsdelivr.net/npm/gridstack@14.1.1/dist/gridstack.min.css">
<script src="https://cdn.jsdelivr.net/npm/chart.js@4.6.3/dist/chart.umd.min.js"></script>
<script src="https://cdn.jsdelivr.net/npm/gridstack@14.1.1/dist/gridstack-all.js"></script>
<script src="https://cdn.jsdelivr.net/npm/ag-grid-community@37.0.0/dist/ag-grid-community.min.js"></script>
</head>
<body>
<header><div class="left"><div class="brand"><div class="name"><h1>eve</h1></div><button class="link build" id="buildLink">__BUILD__</button></div></div><div class="corner"><div class="who"><button class="link person" id="person">Sign In</button><button class="link" id="acting">nothing is captured until you sign in</button></div></div></header>
<div id="personMenu" class="popover menu" hidden><button class="link" id="signOut">Sign Out</button></div>
<div id="actingMenu" class="popover menu" hidden><button class="link" id="actingMe"></button><br><button class="link" id="actingEve">Eve</button></div>
<div id="whatsNewPopover" class="popover" hidden><div class="panel-title"><span>What's New</span><button class="link" id="whatsNewClose">Close</button></div><div id="whatsNewList"></div></div>
<main>
  <div id="signedOut" hidden>
    <p>Sign in with your Microsoft Entra account, from the upper right.</p>
  </div>
  <div id="signedIn" class="shell" hidden>
    <nav id="nav"></nav>
    <section id="page-dashboard" class="page" hidden>
      <div class="toolbar"><button id="dashboardAdd" class="quiet"><span class="mdl">&#xE710;</span> Add Widget</button><span class="status" id="dashboardStatus"></span></div>
      <div class="widget-picker" id="widgetPicker" hidden></div>
      <div class="grid-stack fill" id="dashboard"></div>
      <div class="updated" data-updated></div>
    </section>
    <section id="page-queue" class="page" hidden>
      <div class="toolbar">
        <button id="queueAdd" class="quiet"><span class="mdl">&#xE710;</span> Add</button>
        <span class="status" id="queueStatus"></span>
        <label class="dropdown"><span>Sort</span><select id="queueSort" class="filter"><option value="">priority</option><option value="due">due date</option><option value="changed">last changed</option></select></label>
        <label class="dropdown"><span>Time</span><select id="queueTimeFilter" class="filter"><option value="">all</option><option value="1">today</option><option value="7">last 7 days</option><option value="30">last 30 days</option></select></label>
        <label class="dropdown"><span>Subject</span><select id="queueSubjectFilter" class="filter"></select></label>
      </div>
      <div class="queue-split fill" id="queueSplit"><div class="panel fill scroll"><div id="queueRows" class="queue-list"></div></div><div class="splitter" id="queueSplitter" title="Drag to make the details wider or narrower" hidden></div><div class="panel fill scroll queue-detail" id="queueDetail" hidden></div></div>
      <div class="updated" data-updated></div>
    </section>
    <section id="page-metadata" class="page" hidden>
      <div class="tabs" id="metadataTabs"><button class="current" data-tab="words">Words</button><button data-tab="locations">Locations</button><button data-tab="exclusions">Exclusions</button></div>
      <div class="page-part fill" id="metadataWords">
        <div class="grid-stack words-widgets" id="wordsDashboard"></div>
        <div class="toolbar"><input id="wordsSearch" class="filter at-right" placeholder="Search" title="Every word holding what you typed, in the lexicons chosen"></div>
        <div class="words-body fill">
          <div class="words-frame"><div class="fill" id="wordsTable"></div>
            <div class="words-pager"><button class="std" id="wordsPrevious"><span class="mdl">&#xE76B;</span>Previous</button><span id="wordsStatus"></span><button class="std" id="wordsNext"><span class="mdl">&#xE76C;</span>Next</button></div></div>
          <div class="words-pane" id="wordsPane"></div>
        </div>
      </div>
      <div class="page-part fill scroll" id="metadataLocations" hidden>
        <div class="grid-stack sources-widgets" id="locationsDashboard"></div>
        <div class="body-line quiet-line" id="locationsStatus"></div>
        <div id="locationsTree" class="location-lines"></div>
      </div>
      <div class="page-part fill scroll" id="metadataExclusions" hidden>
        <div class="lead">Words fnParse leaves untagged whatever the lexicons say, so they never become a node or an edge: a shout, a stray letter, anything ridiculous. Found as they come; each row says who excluded it and why, and Include brings it back.</div>
        <div class="exclusion-add"><input id="exclusionsWord" placeholder="A word"><input id="exclusionsReason" placeholder="Why it is out, in plain words"><button class="std accent" id="exclusionsAdd"><span class="mdl">&#xE711;</span>Exclude</button></div>
        <div class="lead" id="metadataStatus"></div>
        <div class="exclusion-heading">Excluded</div>
        <div class="exclusion-area excluded" id="exclusionsExcluded"></div>
        <div class="exclusion-heading-row"><span class="exclusion-heading">Proposed from the build's own lexicons</span><button class="std" id="exclusionsEvery" title="Put every proposed word on the list, each with its reason"><span class="mdl">&#xE711;</span>Exclude every proposed</button></div>
        <div class="exclusion-area proposed" id="exclusionsProposed"></div>
      </div>
      <div class="updated" data-updated></div>
    </section>
    <section id="page-settings" class="page" hidden>
      <div class="tabs" id="configureTabs"><button class="current" data-tab="packing">Packing</button><button data-tab="instructions">Instructions</button></div>
      <div class="page-part fill scroll" id="configurePacking">
        <div class="lead">How Enrich chooses the memories packed into every prompt after your words. Changes apply on the next turn once saved.</div>
        <div class="blue-box"><div class="box-head"><span class="title">Packing</span><button class="std accent" id="packingSave"><span class="mdl">&#xE74E;</span>Save</button></div>
          <div class="white-box"><div id="packingSettings"></div><div class="hint-line" id="packingHistory"></div><div class="body-line" id="packingStatus"></div></div></div>
      </div>
      <div class="page-part fill scroll" id="configureInstructions" hidden>
        <div class="lead" id="instructionsStatus" hidden></div>
        <div class="add-box"><input id="newInstruction" placeholder="A new instruction, said as you would say it to her"><button class="std small accent" id="addInstruction"><span class="mdl">&#xE710;</span>Add</button></div>
        <div id="instructionList"></div>
      </div>
      <div class="updated" data-updated></div>
    </section>
    <section id="page-benchmarks" class="page" hidden>
      <div class="tabs" id="benchmarkTabs"><button class="current" data-tab="sets">Benchmarks</button><button data-tab="questions">Questions</button><button data-tab="questionSets">Question Sets</button></div>
      <div class="page-part fill" id="benchmarkSets">
        <div class="toolbar"><button id="benchmarksRefresh" class="quiet"><span class="mdl">&#xE72C;</span> Refresh</button><span class="bar-rule"></span>
          <button class="quiet" data-step="download_benchmark" disabled><span class="mdl">&#xE896;</span> Download</button><button class="quiet" data-step="import_benchmark" disabled><span class="mdl">&#xE8B5;</span> Import</button><button class="quiet" data-step="stage_benchmark" disabled><span class="mdl">&#xE8F4;</span> Stage</button></div>
        <div class="lead" id="benchmarksStatus">Download a set, then import it into Data Explorer and stage it; select a set to see it in detail below. Oracle is the smallest; start there.</div>
        <div class="scroll" id="benchmarkGroups"></div>
        <div class="set-detail fill scroll" id="benchmarkDetail"></div>
      </div>
      <div class="page-part fill" id="benchmarkQuestions" hidden>
        <div class="toolbar"><button id="questionsRefresh" class="quiet"><span class="mdl">&#xE72C;</span> Refresh</button><label class="dropdown"><span>Flavor</span><select id="questionsFlavor" class="filter"></select></label>
          <label class="check at-right" title="Show the questions in play"><input type="checkbox" id="questionsUncontested" checked>Uncontested</label><label class="check" title="Show the contested questions"><input type="checkbox" id="questionsContested" checked>Contested</label>
          <input id="questionsSearch" class="filter" placeholder="Search" style="width:320px"></div>
        <div class="fill scroll"><div class="question-cards" id="questionCards"></div></div>
        <div class="table-footer"><span class="status" id="questionsStatus"></span><button id="questionsPrevious" class="quiet">‹ Previous</button><button id="questionsNext" class="quiet">Next ›</button></div>
      </div>
      <div class="page-part fill" id="benchmarkQuestionSets" hidden>
        <div class="set-line">Sets of <select id="questionSetsFlavor"></select> version <select id="questionSetsVersion" title="Each version is its own shuffle; an evaluation keeps the questions it drew, and scores are compared within one version"></select>
          <button class="std" id="questionSetsNew" title="Deal the questions into ten new sets with a fresh shuffle, saved as the next version; earlier versions and the evaluations drawn from them stay as they are"><span class="mdl">&#xE8B1;</span>New version</button>
          <button class="std" id="questionSetsRefresh"><span class="mdl">&#xE72C;</span>Refresh</button></div>
        <div class="question-sets fill"><div class="scroll" id="questionSetsTable"></div><div class="question-sets-right"><div id="questionSetsBars"></div><div class="question-set-detail scroll" id="questionSetDetail"></div></div></div>
        <div class="table-footer"><span class="status" id="questionSetsStatus"></span></div>
      </div>
      <div class="updated" data-updated></div>
    </section>
    <section id="page-evaluations" class="page" hidden>
      <div class="tabs" id="evaluationTabs"><button class="current" data-tab="evaluations">Evaluations</button><button data-tab="runs">Runs</button></div>
      <div class="toolbar">
        <button id="evaluationsRefresh" class="quiet"><span class="glyph">↻</span>Refresh</button>
        <span class="status" id="evaluationsStatus"></span>
      </div>
      <div class="split fill">
        <div class="panel fill scroll" id="evaluationsList"></div>
        <div class="panel fill scroll" id="evaluationsDetail"><div class="note">Choose a row to read it.</div></div>
      </div>
      <div class="updated" data-updated></div>
    </section>
    <section id="page-memory" class="page" hidden>
      <div class="page-part fill" id="opTranscripts">
        <div class="toolbar">
          <button id="turnCopy" class="quiet"><span class="glyph">⧉</span>Copy</button>
          <button id="turnRefresh" class="quiet"><span class="glyph">↻</span>Refresh</button>
          <input id="turnSearch" class="filter at-right" placeholder="Search">
        </div>
        <div class="fill scroll" id="turnView"></div>
        <div class="table-footer"><span class="status" id="turnStatus"></span><label class="switch"><input type="checkbox" id="turnAuto" checked>Auto Refresh</label><button id="turnNewer" class="quiet">‹ Newer</button><button id="turnOlder" class="quiet">Older ›</button></div>
      </div>
      <div class="page-part fill graph-page" id="opGraph" hidden>
        <div class="graph-stage"><iframe id="graphFrame" title="Graph"></iframe><div class="graph-status" id="graphStatus">Not read yet.</div>
          <div class="graph-overlay" id="graphOverlay"><div><div class="title" id="graphOverlayTitle">Not read yet</div><div id="graphOverlayDetail">Select Go to read the graph.</div></div></div></div>
        <div class="graph-side" id="graphSide"><button class="graph-collapse" id="graphCollapse" title="Collapse the search">›</button><div class="graph-side-name" id="graphSideName">Search</div>
          <div class="graph-side-content" id="graphSideContent">
            <div class="graph-search"><input id="graphSearch" placeholder="Search"><label class="graph-hops">Hops<input id="graphHops" type="number" min="1" step="1" value="1" title="Hops: how far from the matched nodes to draw. 1 is direct connections, 2 is the neighbourhood. The walk reaches the &quot;user&quot; node but does not cross it, because it touches most of the graph."></label>
              <div class="graph-search-line" id="graphSearchLine" hidden></div><button id="graphGo"><span class="glyph">⌕</span>Go</button></div>
            <div class="graph-rule"></div>
            <div class="graph-selection" id="graphSelection"></div>
          </div></div>
      </div>
      <div class="page-part fill" id="opChunks" hidden>
        <div class="summary-line"><span id="chunksSummary"></span><button id="chunksFold" class="standard" title="Run the hourly fold now: the Bronze chunks written since the last fold join the Silver they match, and at most 3 new Silver chunks are made">Fold chunks</button></div>
        <div class="panel fill" id="chunksTable"></div>
        <div class="table-footer"><span class="status" id="chunksStatus"></span><button id="chunksNewer" class="quiet">‹ Newer</button><button id="chunksOlder" class="quiet">Older ›</button></div>
      </div>
      <div class="page-part fill" id="opCache" hidden>
        <div class="panel fill" id="cacheTable"></div>
        <div class="table-footer"><span class="status" id="cacheStatus"></span><button id="cacheNewer" class="quiet">‹ Newer</button><button id="cacheOlder" class="quiet">Older ›</button></div>
        <div class="test-box"><div class="test-title">Test: check_cache</div><div class="test-row"><input id="cacheCheckText" placeholder="A text, such as a noun or a place"><button id="cacheCheck" class="accent">✓ Check</button></div><div id="cacheCheckResult"></div></div>
      </div>
      <div class="updated" data-updated></div>
    </section>
    <section id="page-logs" class="page" hidden>
      <div class="toolbar">
        <button id="logsCopy" class="quiet"><span class="mdl">&#xE8C8;</span> Copy</button>
        <button id="logsCopyErrors" class="quiet" title="Copy every error in the range, with the Type and search on screen"><span class="mdl">&#xE8C8;</span> Copy Errors</button>
        <button id="logsRefresh" class="quiet"><span class="mdl">&#xE72C;</span> Refresh</button>
      </div>
      <div class="panel fill" id="logsTable"></div>
      <div class="table-footer"><span class="status" id="logsStatus"></span><label class="switch"><input type="checkbox" id="logsAuto" checked>Auto Refresh</label><button id="logsNewer" class="quiet">‹ Newer</button><button id="logsOlder" class="quiet">Older ›</button></div>
      <div class="log-detail"><div class="log-detail-head"><span id="logDetailHeading">Press a row to read it whole here.</span><button class="std small" id="logDetailCopy" disabled title="Copy everything shown here"><span class="mdl">&#xE8C8;</span></button><button class="std small" id="logDetailClose" disabled title="Clear the detail"><span class="mdl">&#xE711;</span></button></div>
        <div class="log-detail-facts" id="logDetailFacts"></div><div class="log-detail-text" id="logDetailText"></div></div>
      <div class="updated" data-updated></div>
    </section>
    <section id="page-deploy" class="page" hidden>
      <div class="toolbar"><button id="deployRefresh" class="quiet"><span class="mdl">&#xE72C;</span> Refresh</button></div>
      <div class="deploy-runs" id="deployRuns"></div>
      <div class="panel fill" id="deployTable"></div>
      <div class="table-footer"><span class="status" id="deployStatus"></span></div>
      <div class="updated" data-updated></div>
    </section>
    <section id="page-cost" class="page" hidden>
      <div class="tabs" id="costTabs"><button class="current" data-tab="spend">Spend</button><button data-tab="prices">Prices</button></div>
      <div class="toolbar">
        <button id="refresh" class="quiet"><span class="glyph">↻</span>Refresh</button>
        <button id="copy" class="quiet"><span class="glyph">⧉</span>Copy</button>
        <span class="status" id="status"></span>
        <label class="dropdown"><span>Range</span><select id="range" class="filter"><option value="MonthToDate" selected>Month-to-Date (MTD)</option><option value="Last30Days">Last 30 Days</option><option value="Last7Days">Last 7 Days</option><option value="Last2Days">Last 2 Days</option></select></label>
      </div>
      <div class="grid-stack fill" id="costSpend"></div>
      <div class="page-part fill" id="costPrices" hidden>
        <div class="panel fill"><div class="panel-title">Input Price per Million Tokens, Over Time</div><div class="chart" id="priceChart"></div></div>
        <div class="panel fill scroll"><table class="tree"><thead><tr><th>Model</th><th class="number">Input</th><th class="number">Cache Write</th><th class="number">Cache Read</th><th class="number">Output</th><th>Since</th><th></th></tr></thead><tbody id="priceRows"></tbody></table></div>
      </div>
      <div class="updated" data-updated></div>
    </section>
  </div>
</main>
<script>
const OAUTH = "__OAUTH__";
const MCP = "__MCP__";
const HOME = "__HOME__";
let session = null;

const $ = id => document.getElementById(id);
const money = value => value === null || value === undefined ? "unknown" : "$" + Number(value).toFixed(2);

function base64Url(bytes) {
  let text = "";
  new Uint8Array(bytes).forEach(b => text += String.fromCharCode(b));
  return btoa(text).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");
}

function randomText() { return base64Url(crypto.getRandomValues(new Uint8Array(32))); }

async function signIn() {
  const verifier = randomText();
  const state = randomText();
  sessionStorage.setItem("verifier", verifier);
  sessionStorage.setItem("state", state);
  const challenge = base64Url(await crypto.subtle.digest("SHA-256", new TextEncoder().encode(verifier)));
  const query = new URLSearchParams({ response_type: "code", client_id: "maas-web-interface", redirect_uri: HOME, code_challenge: challenge, code_challenge_method: "S256", state: state });
  location.href = OAUTH + "/authorize?" + query.toString();
}

async function finishSignIn(params) {
  if (params.get("state") !== sessionStorage.getItem("state")) throw new Error("The sign-in came back with a state this page did not send.");
  const form = new URLSearchParams({ grant_type: "authorization_code", code: params.get("code"), code_verifier: sessionStorage.getItem("verifier") || "", redirect_uri: HOME, client_id: "maas-web-interface" });
  const response = await fetch(OAUTH + "/token", { method: "POST", headers: { "Content-Type": "application/x-www-form-urlencoded" }, body: form.toString() });
  const answer = await response.json();
  if (!answer.access_token) throw new Error("The gateway gave no token: " + (answer.error || response.status));
  keepTokens(answer);
  sessionStorage.removeItem("verifier");
  sessionStorage.removeItem("state");
  history.replaceState(null, "", HOME);
}

// The sign-in is kept in this browser until its token expires, so a new tab or visit skips the sign-in; the refresh token renews it after that.
function keepTokens(answer) {
  localStorage.setItem("maas.token", answer.access_token);
  if (answer.refresh_token) localStorage.setItem("maas.refresh", answer.refresh_token);
}

function claimsOf(text) {
  try {
    const part = (text || "").split(".")[1].replace(/-/g, "+").replace(/_/g, "/");
    return JSON.parse(decodeURIComponent(escape(atob(part))));
  } catch (error) { return {}; }
}

// The kept token while it has a minute left, else none.
function token() {
  const kept = localStorage.getItem("maas.token");
  const expires = claimsOf(kept).exp;
  return kept && (!expires || expires * 1000 > Date.now() + 60000) ? kept : null;
}

async function renewSignIn() {
  const refresh = localStorage.getItem("maas.refresh");
  if (!refresh || token()) return;
  try {
    const form = new URLSearchParams({ grant_type: "refresh_token", refresh_token: refresh, client_id: "maas-web-interface" });
    const answer = await (await fetch(OAUTH + "/token", { method: "POST", headers: { "Content-Type": "application/x-www-form-urlencoded" }, body: form.toString() })).json();
    if (answer.access_token) keepTokens(answer); else localStorage.removeItem("maas.refresh");
  } catch (error) { localStorage.removeItem("maas.refresh"); }
}

// Who the gateway's token says is signed in, read as the desktop's header reads its sign-in: the name, then the address in parentheses.
const tokenClaims = () => claimsOf(token());

function personName() {
  const claims = tokenClaims();
  if (claims.name && claims.email) return `${claims.name} (${claims.email})`;
  return claims.name || claims.email || "Signed In";
}

// Whom the person acts as: themselves, or Eve, to see and empty her queue; kept for this visit.
const actingEve = () => sessionStorage.getItem("maas.actingEve") === "1";
const actingAs = () => "acting as " + (actingEve() ? "Eve" : (tokenClaims().email || "Me"));

function signOut() {
  sessionStorage.clear();
  localStorage.removeItem("maas.token");
  localStorage.removeItem("maas.refresh");
  session = null;
  $("personMenu").hidden = true;
  show();
}

// One JSON-RPC message to Eve MCP; its answer may come as JSON or as a server-sent event, and either is read.
async function rpc(method, params, id) {
  const headers = { "Content-Type": "application/json", "Accept": "application/json, text/event-stream", "Authorization": "Bearer " + token() };
  if (session) headers["Mcp-Session-Id"] = session;
  const message = id === null ? { jsonrpc: "2.0", method: method, params: params } : { jsonrpc: "2.0", id: id, method: method, params: params };
  const response = await fetch(MCP, { method: "POST", headers: headers, body: JSON.stringify(message) });
  if (response.headers.get("Mcp-Session-Id")) session = response.headers.get("Mcp-Session-Id");
  if (response.status === 401 || response.status === 403) { signOut(); throw new Error("Eve MCP refused the sign-in; sign in again."); }
  const text = await response.text();
  if (id === null || !text.trim()) return null;
  let answer = null;
  if (text.trim().startsWith("{")) answer = JSON.parse(text);
  else text.split("\n").filter(line => line.startsWith("data:")).forEach(line => { const data = JSON.parse(line.slice(5)); if (data.id === id) answer = data; });
  if (!answer) throw new Error("Eve MCP gave no answer to " + method + ".");
  if (!answer.jsonrpc && answer.message) throw new Error("Eve MCP refused " + method + ": " + answer.message);
  if (answer.error) throw new Error(answer.error.message || JSON.stringify(answer.error));
  return answer.result;
}

// The gateway answers "Invalid JSON payload" to a request id past 32 bits, such as Date.now(), so ids count up from 2.
let nextRequestId = 2;

// A tool call through the session, begun again once when the gateway answers with no result, as it does for a session it has let go.
async function callRaw(name, args) {
  for (let attempt = 0; attempt < 2; attempt++) {
    if (!session) {
      await rpc("initialize", { protocolVersion: "2025-06-18", capabilities: {}, clientInfo: { name: "maas-web-interface", version: "0" } }, 1);
      await rpc("notifications/initialized", {}, null);
    }
    const result = await rpc("tools/call", { name: name, arguments: args }, nextRequestId++);
    if (result) return result;
    session = null;
  }
  throw new Error(name + " got no answer from Eve MCP; refresh the page and try again.");
}

// A tool whose answer is text, not JSON, such as read_logs.
async function callToolText(name, args) {
  const result = await callRaw(name, args);
  const text = (result.content || []).filter(part => part.type === "text").map(part => part.text).join("");
  if (result.isError) throw new Error(text || name + " failed.");
  try { const value = JSON.parse(text); return value && value.output !== undefined ? value.output : value; } catch (error) { return text; }
}

async function callTool(name, args) {
  const result = await callRaw(name, args);
  const text = (result.content || []).filter(part => part.type === "text").map(part => part.text).join("");
  if (result.isError) throw new Error(text || name + " failed.");
  let value = JSON.parse(text);
  if (value && value.output !== undefined) value = value.output;
  if (typeof value === "string") value = JSON.parse(value);
  return value;
}

// The web interface's bar chart, drawn by Chart.js: stacked series over categories, sized to its panel, each segment rounded and parted from
// the next by a white gap, labelled with its value where it fits and the bar has more than one, the total above each bar, and a small quiet
// legend below; every bar chart draws through it, so the look is set here once.
const VENDOR = { anthropic: "#EB6834", azure: "#2A78D6" };
const CHART_FONT = { family: "Segoe UI, system-ui, sans-serif", size: 10 };
// A day as Dec 9, read in UTC since the dates are UTC days.
const shortDate = day => new Date(String(day).slice(0, 10) + "T00:00:00Z").toLocaleDateString("en-US", { month: "short", day: "numeric", timeZone: "UTC" });

// Writes each segment's value inside it, where it fits and its bar has more than one, and each bar's total above it.
const barLabels = {
  id: "barLabels",
  afterDatasetsDraw(chart, args, options) {
    const { ctx } = chart;
    if (options.horizontal) {
      // A bar a category along the value axis: each wide enough part says its value inside, and the bar's total sits past its end.
      const ends = new Array(chart.data.labels.length).fill(null), sums = new Array(chart.data.labels.length).fill(0);
      ctx.save();
      ctx.font = `${CHART_FONT.size}px ${CHART_FONT.family}`;
      chart.data.datasets.forEach((dataset, datasetIndex) => chart.getDatasetMeta(datasetIndex).data.forEach((element, index) => {
        const value = dataset.data[index];
        if (!value) return;
        sums[index] += value;
        ends[index] = Math.max(ends[index] ?? element.x, element.x);
        if (element.x - element.base >= 44 && element.height >= 14) { ctx.fillStyle = "#fff"; ctx.textAlign = "center"; ctx.fillText(options.format(value), (element.x + element.base) / 2, element.y + 4); }
      }));
      ctx.fillStyle = "#1b2738"; ctx.textAlign = "left";
      chart.getDatasetMeta(0).data.forEach((element, index) => { if (ends[index] !== null) ctx.fillText(options.format(sums[index]), ends[index] + 4, element.y + 4); });
      ctx.restore();
      return;
    }
    const count = chart.data.labels.length;
    const tops = new Array(count).fill(null), totals = new Array(count).fill(0);
    ctx.save();
    ctx.font = `${CHART_FONT.size}px ${CHART_FONT.family}`;
    ctx.textAlign = "center";
    chart.data.datasets.forEach((dataset, datasetIndex) => {
      chart.getDatasetMeta(datasetIndex).data.forEach((element, index) => {
        const value = dataset.data[index];
        if (!value) return;
        totals[index] += value;
        tops[index] = tops[index] === null ? element.y : Math.min(tops[index], element.y);
        const parts = chart.data.datasets.filter(other => other.data[index]).length;
        if (parts > 1 && element.height >= 14 && element.width >= 30) {
          ctx.fillStyle = "#fff";
          ctx.fillText(options.format(value), element.x, element.y + element.height / 2 + 3);
        }
      });
    });
    ctx.fillStyle = "#1b2738";
    chart.getDatasetMeta(0).data.forEach((element, index) => {
      if (tops[index] !== null && element.width >= 14) ctx.fillText(options.format(totals[index]), element.x, tops[index] - 4);
    });
    ctx.restore();
  }
};

function chartIn(element, config) {
  if (element.chart) element.chart.destroy();
  element.innerHTML = "<canvas></canvas>";
  element.chart = new Chart(element.querySelector("canvas"), config);
}

function stackedBarChart(element, categories, series, format, settings) {
  const horizontal = !!(settings && settings.horizontal);
  const valueAxis = { stacked: true, grid: { color: "#eef1f5" }, border: { display: false }, ticks: { font: CHART_FONT, color: "#5b6b80", callback: value => format(value), maxTicksLimit: 5 } };
  const categoryAxis = { stacked: true, grid: { display: false }, ticks: { font: CHART_FONT, color: "#5b6b80" } };
  chartIn(element, {
    type: "bar",
    data: {
      labels: categories,
      datasets: series.map(line => ({ label: line.name, data: line.values.map(value => value || 0), backgroundColor: line.color,
        borderColor: "#fff", borderWidth: 1, borderRadius: 3, borderSkipped: false, maxBarThickness: 64 }))
    },
    options: {
      responsive: true, maintainAspectRatio: false, animation: false,
      indexAxis: horizontal ? "y" : "x",
      layout: { padding: horizontal ? { right: 56 } : { top: 14 } },
      scales: horizontal ? { x: valueAxis, y: categoryAxis } : { x: categoryAxis, y: valueAxis },
      plugins: {
        legend: { position: "bottom", labels: { font: CHART_FONT, color: "#5b6b80", boxWidth: 7, boxHeight: 7, padding: 10 } },
        tooltip: { callbacks: { label: context => `${context.dataset.label}: ${format(context.raw)}` } },
        barLabels: { format: format, horizontal: horizontal }
      }
    },
    plugins: [barLabels]
  });
}

// The web interface's line chart, drawn by Chart.js: each series a stepped line over dates, since a price holds until the next one replaces it,
// with the same small quiet legend below; every chart of a value over time draws through it.
function lineChart(element, series, format) {
  chartIn(element, {
    type: "line",
    data: { datasets: series.map((line, index) => ({ label: line.name, data: line.points, stepped: true, borderColor: PART_COLORS[index % PART_COLORS.length],
      backgroundColor: PART_COLORS[index % PART_COLORS.length], pointRadius: 3, borderWidth: 2 })) },
    options: {
      responsive: true, maintainAspectRatio: false, animation: false, parsing: false,
      scales: {
        x: { type: "linear", grid: { display: false }, ticks: { font: CHART_FONT, color: "#5b6b80", maxTicksLimit: 6, callback: value => shortDate(new Date(value).toISOString()) } },
        y: { beginAtZero: true, grid: { color: "#eef1f5" }, border: { display: false }, ticks: { font: CHART_FONT, color: "#5b6b80", callback: value => format(value), maxTicksLimit: 5 } }
      },
      plugins: {
        legend: { position: "bottom", labels: { font: CHART_FONT, color: "#5b6b80", boxWidth: 7, boxHeight: 7, padding: 10 } },
        tooltip: { callbacks: { label: context => `${context.dataset.label}: ${format(context.raw.y)}` } }
      }
    }
  });
}

// The web interface's pie chart, drawn by Chart.js: each part's share of the whole as a ring around the total, the largest five named beside
// it and the rest together as Other, nothing at zero; every chart of parts of a whole draws through it.
const PART_COLORS = ["#EB6834", "#2A78D6", "#1BAF7A", "#EDA100", "#E87BA4", "#9AA4AF"];

const ringTotal = {
  id: "ringTotal",
  afterDatasetsDraw(chart, args, options) {
    const meta = chart.getDatasetMeta(0).data[0];
    if (!meta) return;
    const { ctx } = chart;
    ctx.save();
    ctx.font = `${CHART_FONT.size}px ${CHART_FONT.family}`;
    ctx.fillStyle = "#1b2738";
    ctx.textAlign = "center";
    ctx.fillText(options.text, meta.x, meta.y + 5);
    ctx.restore();
  }
};

function pieChart(element, parts, format) {
  const sorted = parts.filter(part => part.value > 0).sort((a, b) => b.value - a.value);
  const shown = sorted.length > 6 ? sorted.slice(0, 5).concat([{ name: "Other", value: sorted.slice(5).reduce((total, part) => total + part.value, 0) }]) : sorted;
  const whole = shown.reduce((total, part) => total + part.value, 0);
  chartIn(element, {
    type: "doughnut",
    data: {
      labels: shown.map(part => `${part.name} ${format(part.value)} · ${whole > 0 ? Math.round(100 * part.value / whole) : 0}%`),
      datasets: [{ data: shown.map(part => part.value), backgroundColor: shown.map((_, index) => PART_COLORS[index % PART_COLORS.length]), borderColor: "#fff", borderWidth: 2 }]
    },
    options: {
      responsive: true, maintainAspectRatio: false, animation: false, cutout: "62%",
      plugins: {
        legend: { position: "right", labels: { font: CHART_FONT, color: "#1b2738", boxWidth: 7, boxHeight: 7, padding: 6 } },
        tooltip: { callbacks: { label: context => context.label } },
        ringTotal: { text: format(whole) }
      }
    },
    plugins: [ringTotal]
  });
}

// Each page's foot says when it last read Eve.
function markUpdated(element) {
  const page = element.closest(".page");
  const foot = page && page.querySelector("[data-updated]");
  const text = "Last Updated: " + new Date().toLocaleTimeString([], { hour: "numeric", minute: "2-digit" });
  if (foot) foot.textContent = text;
  // The side bar shows the open page's time under Eve's mark; each page keeps its own for when it is opened again.
  if (page && !page.hidden && $("navUpdated")) $("navUpdated").textContent = text;
}

const escapeText = text => String(text).replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/"/g, "&quot;");
const dollars = value => "$" + value.toFixed(2);

// The last five days of what was read, so each bar is wide enough to read; the range still sets the cards and the per-turn line.
function drawChart(element, days) {
  const recent = days.slice(-5);
  stackedBarChart(element, recent.map(day => shortDate(day.date)), [
    { name: "Anthropic", color: VENDOR.anthropic, values: recent.map(day => day.claude) },
    { name: "Azure", color: VENDOR.azure, values: recent.map(day => day.azure) }
  ], dollars);
}

// A figure with "at least" when it is a floor and how it was reached on hover, as the desktop's tooltips say.
function figure(value, atLeast, how) {
  return `<span title="${escapeText(how || "")}">${atLeast && value !== null ? "at least " : ""}${money(value)}</span>`;
}

function card(label, figures) {
  const atLeast = figures.atLeast || {}, how = figures.how || {};
  return `<div class="card"><div class="label">${label}</div><div class="value">${figure(figures.total, atLeast.total, how.total)}</div>`
    + `<div class="split">Anthropic ${figure(figures.claude, atLeast.claude, how.claude)} · Azure ${figure(figures.azure, atLeast.azure, how.azure)}</div></div>`;
}

function vendorCard(name, source, vendor) {
  const through = vendor.reportedThrough ? `reported through ${shortDate(vendor.reportedThrough)}, later days not billed yet` : "no day reported yet";
  const pulled = vendor.pulledAt ? `last pulled ${new Date(vendor.pulledAt).toLocaleString([], { month: "short", day: "numeric", hour: "numeric", minute: "2-digit" })}` : "never pulled";
  return `<div class="card"><div class="label">${name}</div><div class="value">${money(vendor.total)}</div><div class="fresh">${source}: ${through}, ${pulled}</div></div>`;
}

// Each vendor, then what for, then each day, with a column for every range, each a sum of the days it covers; a call is not listed, being
// more than the page needs. A row with rows beneath it expands when pressed and collapses when pressed again.
const openRows = new Set();
let lastTree = [];

function rangeStart(range) {
  const today = new Date(new Date().toISOString().slice(0, 10) + "T00:00:00Z");
  if (range === "MonthToDate") return today.toISOString().slice(0, 8) + "01";
  const back = { Last30Days: 29, Last7Days: 6, Last2Days: 1 }[range];
  return new Date(today.getTime() - back * 86400000).toISOString().slice(0, 10);
}

function sumSince(node, start) {
  if (node.level === "Day") return node.name >= start ? node.amount : 0;
  return (node.children || []).reduce((total, child) => total + sumSince(child, start), 0);
}

function drawTree() {
  const starts = ["Last2Days", "Last7Days", "Last30Days", "MonthToDate"].map(rangeStart);
  const earliest = starts.reduce((first, start) => start < first ? start : first);
  let rows = "";
  const walk = (node, depth, key) => {
    const children = node.level === "Day" ? [] : (node.children || []);
    if (node.level === "Day" && node.name < earliest) return;
    const has = children.length > 0, open = openRows.has(key);
    rows += `<tr class="${has ? "open-able" : ""}" data-key="${escapeText(key)}"><td style="padding-left:${8 + depth * 18}px"><span class="chevron">${has ? (open ? "▾" : "▸") : ""}</span>${depth === 0 ? "<strong>" + escapeText(node.name) + "</strong>" : escapeText(node.name)}</td>`
      + starts.map(start => `<td class="number">${dollars(sumSince(node, start))}</td>`).join("")
      + `<td class="number">${escapeText(node.projected || "")}</td><td>${escapeText(node.detail || "")}</td></tr>`;
    if (has && open) children.forEach((child, index) => walk(child, depth + 1, key + "|" + index));
  };
  lastTree.forEach((node, index) => walk(node, 0, String(index)));
  $("tree").innerHTML = rows;
  $("tree").querySelectorAll("tr.open-able").forEach(row => row.onclick = () => {
    const key = row.dataset.key;
    if (openRows.has(key)) openRows.delete(key); else openRows.add(key);
    drawTree();
  });
}

let lastCost = null;
let costDashboard = null;

// Spend is a dashboard like every other: the totals, the last five days, cost by resource and the table by vendor, each a widget the owner arranges.
function addCostWidgets() {
  costDashboard = addWidgets($("costSpend"), "maas.cost.fixed", [
    { id: "costTotals", title: "Totals", body: "", position: { x: 0, y: 0, w: 12, h: 2 }, fixed: true },
    { id: "chart", title: "Last 5 Days, As Billed", body: "chart", position: { x: 0, y: 2, w: 8, h: 2 } },
    { id: "paid", title: "Cost by Resource", body: "chart", position: { x: 8, y: 2, w: 4, h: 2 } },
    { id: "costTable", title: "Spend by Vendor", body: "fill scroll", position: { x: 0, y: 4, w: 12, h: 2 } }
  ]);
  $("costTotals").innerHTML = `<div class="cards" id="cards"></div><div id="perTurn" class="note"></div>`;
  $("costTable").innerHTML = `<table class="tree"><thead><tr><th>Vendor, Then What For, Then When</th><th class="number">Last 2d</th><th class="number">Last 7d</th><th class="number">Last 30d</th><th class="number">MTD</th><th class="number">Projected</th><th>Detail</th></tr></thead><tbody id="tree"></tbody></table><ul id="notes"></ul>`;
}

async function loadCost() {
  if (!costDashboard) addCostWidgets();
  $("status").textContent = "Reading get_cost";
  try {
    const range = $("range").value;
    const days = { MonthToDate: new Date().getUTCDate(), Last30Days: 30, Last7Days: 7, Last2Days: 2 }[range];
    const cost = await callTool("get_cost", { days: days, range: range });
    lastCost = cost;
    $("cards").innerHTML = card("Month-to-Date (MTD)", cost.monthToDate) + card("Projected Month", cost.projectedMonth)
      + (cost.vendors ? vendorCard("Anthropic", "Anthropic's cost report", cost.vendors.anthropic) + vendorCard("Azure", "Azure Cost Management", cost.vendors.azure) : "");
    const left = cost.month ? ` | Days Left: ${cost.month.remainingDays} of ${cost.month.daysInMonth}` : "";
    $("perTurn").textContent = `Per Turn: ${cost.perTurn && cost.perTurn.amount !== null ? dollars(cost.perTurn.amount) : "no turns yet"}${left}`;
    drawChart($("chart"), cost.days);
    pieChart($("paid"), (cost.paid || []).map(part => ({ name: part.name, value: part.cost })), dollars);
    lastTree = cost.tree || [];
    drawTree();
    $("notes").innerHTML = (cost.notes || []).map(note => `<li>${escapeText(note)}</li>`).join("");
    $("status").textContent = ""; markUpdated($("status"));
  } catch (error) {
    $("status").textContent = "get_cost failed: " + error.message;
  }
}

// Cost's tabs: Spend, what was billed, and Prices, what each model costs and has cost, read through get_prices and changed through set_prices.
function openCostTab(tab) {
  $("costTabs").querySelectorAll("button").forEach(button => button.classList.toggle("current", button.dataset.tab === tab));
  $("costSpend").hidden = tab !== "spend";
  $("costPrices").hidden = tab !== "prices";
  if (tab === "prices") loadPrices(); else loadCost();
}

const RATE_FIELDS = ["inputPerMillion", "cacheWritePerMillion", "cacheReadPerMillion", "outputPerMillion"];

async function loadPrices() {
  $("status").textContent = "Reading get_prices";
  try {
    const prices = await callTool("get_prices", {});
    const models = prices.models || [];
    lineChart($("priceChart"), models.map(model => {
      const points = model.history.map(price => ({ x: Date.parse(price.effectiveFrom), y: price.inputPerMillion }));
      points.push({ x: Date.now(), y: model.current.inputPerMillion });
      return { name: model.model, points: points };
    }), value => "$" + Number(value).toFixed(2));
    $("priceRows").innerHTML = models.map(model => `<tr data-model="${escapeText(model.model)}"><td>${escapeText(model.model)}</td>`
      + RATE_FIELDS.map(field => `<td class="number"><input class="rate" data-field="${field}" value="${model.current[field]}"></td>`).join("")
      + `<td>${escapeText(model.current.effectiveFrom.slice(0, 10))}</td><td><button class="step" data-save="1">Save</button></td></tr>`).join("");
    $("priceRows").querySelectorAll("button[data-save]").forEach(button => button.onclick = () => savePrice(button.closest("tr")));
    $("status").textContent = ""; markUpdated($("status"));
  } catch (error) {
    $("status").textContent = "get_prices failed: " + error.message;
  }
}

async function savePrice(row) {
  const change = { model: row.dataset.model };
  row.querySelectorAll("input.rate").forEach(input => change[input.dataset.field] = Number(input.value));
  $("status").textContent = "Saving";
  try {
    const answer = await callTool("set_prices", change);
    $("status").textContent = answer.message;
    if (answer.saved) await loadPrices();
  } catch (error) {
    $("status").textContent = "set_prices failed: " + error.message;
  }
}

// What the page shows, as text to paste elsewhere.
async function copyCost() {
  if (!lastCost) return;
  const line = (name, figures) => `${name}: ${money(figures.total)}, Anthropic ${money(figures.claude)}, Azure ${money(figures.azure)}`;
  const text = [line("Month-to-Date (MTD)", lastCost.monthToDate), line("Projected Month", lastCost.projectedMonth), $("perTurn").textContent]
    .concat((lastCost.paid || []).map(part => `${part.name}: ${dollars(part.cost)}`)).join("\n");
  await navigator.clipboard.writeText(text);
  $("status").textContent = "Copied " + new Date().toLocaleTimeString();
}

// The side bar's groups, in the order the work happens, as the desktop's are; a group shows only once one of its pages is on the web.
const GROUPS = ["Prepare", "Test", "Manage"];
// Eve's mark, the robotic hand with a pen in white, kept in the page so it needs no request of its own.
const EVE_MARK_WHITE = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAUAAAAFACAYAAADNkKWqAACLvElEQVR4Xu2dB5hURfb2hRmCoogYwRVzVsyoKCqiYAAxI2LOGBBUzFlRkF3MWcwZA5hlFdOaFbOuGNfsGlbFlTTA9/z6v6/fsby57+3pHup9nrFxpvt23bpVb5185prLw8PDw8PDw8PDw8PDw8PDw8PDw8PDw8PDw8PDw8PDw8PDw8PDw8PDw8PDw8PDw8PDw8PDw8PDw2POQfPmzedq0aJF6VVo1qxZ6f/r6urmuuqqq/acNWvWzOnTp/939uzZs3nl//k9f9f7wHrrrdeG9wwfPnzrTp061S+77LIt/vKXv9S5s8n31dfXl348PDw8GgUtW7YM/F6Iaf755292/vnnbw+hTZs2bTKvgv6fvy+00ELNuQ6kucoqq7T65z//+bB9L9h4443bbrjhhvPxynXtl/JZfjwZenh4FA6kr1atWv1OfhDS3nvvvSwSG1/O38F22223GOQ1ZcqU/7iEZn/fpUuXNry/devWpc9tu+22iyAh/ve///2uoaFh2syZM2fYz993330n830HHHDAirvttlsne8Malx2fh4eHR9mQqmtx9tlnbzF27NgTIChIyRJZ586dW0NgrvQn8DfU4ZtuuumQ9u3bN0MdRgrcY489luZvU6dO/dlKjLw36Fqnn376ZoyjW7du87s3CRnrx6roHh4eHokge55wwgknbHjHHXcMHjdu3EkiKMhK0hhEs+iiizafMGHCKKQ3V4KzgOj4/xVWWOF3XXq//fZbIUpynDFjxhS+jx/ZFcFXX331GuMaM2bM0bxefvnl/d0bZGzcDz8eHh4x0GZxX5sq7H266N+//5Ivv/zyjRCQlcx+/fXXb/n/3XfffSl9ZsUVV2zJ7+x7gyAVF2cHn8WWh0p9ySWX7GodJ1EIkwwB433uueeu4rVHjx7to56bJ0UPDwNUsjBIXWtKcO8XMurQoUPzb7/99p1vvvnmLamfEBPEJnKTqorqColgf0PS2mmnnRaHhMJUYAB5YSNcZpllSgTI5/r27bvYDz/88CGf47si2c8ASVPj4lXSpfDbb7/9wH1wP6+88spN88wzz1zzzjtvM1495hz4uIEEgAxmzpxZIoFOnTq1mD179u8SwpQpU2Z9+eWXM7VhZ82aleCK1Qk8p5AW98D9Yi9bbrnlWk2fPn3Www8//ODyyy+/pR35rFmzGpo3b15fX1//fx4Lg8mTJyMZln7D9f71r3/99M0337w533zzLcb7+Zx9/5QpU36ce+652/fp02fJjz/+eAbEOW3aNOa+efv27ZedOnXqT82aNfv/sTUx4PrudzBefYzv4of/X2SRRVb573//u8eMGTN+a9GixTwHHXTQyq+88sq/3n333SmMQVCYjjBjxoy4YXh41Dbkxdxyyy0XxI7kSiBIEfxNXs9aDL9gY0M4FtzTZZddtpt7v0hhUZKY4vrOOeecnoS0cG2Fx0AskgKRFJHq+EEa4/effPLJM2uuuebcSH58hs9zHaQ5a9/LC0H3ou/54IMPHptvvvmayQzgzg/gd7X4vD08EkF2oDPOOKO7Np3UKalXUq2ef/75q1ER2fBzzz13ous3NqSiCoSqHHLIIaucdtppm7r3m0b9lBq80kortWQ+OET4LuxuHCKotC6JQX54ihmLCJPP8z7rAS4SUuMff/zxv8oEYE0B6667bhvmh58999xzGSsZWnCvOjg9PGoSLGJO93PPPbeXNqFrRxKIUePf//jHPy5v165dyaVYzRuA+7LZGptuumm7v/3tb9u5oSZh9xsHhbTcfPPNA5kLqdbCVltttdBRRx21zpFHHrnmoEGD1uDfa6+9dsn4JvJr27Zts+uvv/4A5lYeXqSzqJ84J0sUdKDdf//9pxKGozkCSyyxRN2oUaP6fvjhhxPsNfjdLrvs8hc7bgtlqOgA8PCoGejkV+xanAQk4z4exnvvvff4WrjRxRdfvI5A4k8//fRZNrbi7aIcFUmh+XrwwQdP11yg2gapkkGSFKST9LvygAK0ke4YD4HYHIKYNl577bXb9R0KudEc4fXeYYcdOtpDDy/2yJEje9fCGvDw+BMUJHvbbbcdgX0qKnbNwkpMqFG6cGOFVIQF+z7yyCPD3nrrrXtROzX+tF7WJJBE+fe//30Ec6FDBelKKWt6db3OvAcVeLXVVmud9Kdr167zBY2L5xd3gGmsJ554YldL1KTjcU2Izl0HfIZnPnny5G/IWNF8S3V//fXX7+SHuVZoTxAUW6m4RA+PRgMSCqEQZCSw8JOSn2CzHSBB5bVWMvMAMrHG+UUWWaQ58XTY3/7zn/98akkC1S+OHNJCoTH6HNLVLbfccpiVkooCJghCbn766afPCHFx75X7dZ+pHB+o3Dx/Samo4T///PMXUaYAOXD22Wef5bgnPguh9e7de1H73RDo999/P4n5v/vuu4cyTp6LTCYWPLumGFrlUeVQ/unJJ5+8sex+aTe/oE310EMPnUl8WZCnNU8oNc0WJFh55ZVbKf7OAoJKIhWlgQKVrfqMak2MXdb75J7S/ARJ2lSZQQJ79913H7D3wzitPZG/8V6RGODQiJsDpEDufcCAAaXAb5EnqXjMMeQfd4giPa666qqtVl999daQop2vsAITHh65QhIaoQ+kTnHql2NUByLBe+6557g2bUo5/oU4R1y72hprrDF3nz59/iCBFAnIxM4VqjW2xY4dO5aix4uQfqWmRgWou3jggQdOI1f5iy++eMXOByos93Deeedty2d0EEKAcfZQqcHKfJEE2LNnzwX5jrjPu5g4ceKtECIHl8YfZTf18Cgb8vguueSS9TgwLHmVC22AO++8c8iQIUPWZrBSi8uFKrEACPbYY49dH68qebDafOWSeBTcIgUjRozYBs8otjgRX97ecK7nSkWyIwZBYTiWhCmlhdeb8V544YU76h7/9a9/Pb/ZZpu1k/lggQUWiJUA5Tw58MADV7LkiTSXVIuQB9qNdbziiisG8DzLXSceHpHQgicOjUWrsJa8YG1IV1999V4MJo3kYgFZuzY+bHuPPvroOXa8RcXOoe650jFxg6S+2XFKEsqCsLmxv8d2xn0rfEaEGwbmDaIMkqbw/BKkffTRR69LjUFdi/cTA8r9BtkBNQ+EzlDAQbY7ArgpDhFX/CEIfIZD0z6/YcOGbelmoXh45AJF+i+88MLNX3zxxWuL8IYCVS3h39dee+1+5ZCgQAFRHC3aSMqsiLM5pUVY9sell17aj4wRjUd195KSe1SxBRey791+++1H4lVWaApS2/jx44dbr3sUCUral7MjzMYmiZFQIVcjkNNI0j0HAN8p1RmPL5/JGkfpPk8cMXmsFw+P0I1FvBcLL2/ycKFNg8dRizqJjUxSKt5F0rTeeeed++xGKULVDZqL999//1E2OA4WqbdSM5PAhny40Dw8/fTTl1jvqEwGmBHsfLoq4xtvvDEmaAxBJCfnCgirE8icExFw8MEHr+KSoMgNuyKHJ+Qn4l9qqaXqgwowZAHfg6dZQeV5mxQ85nBIsuCkh5yKJkDZ5ni98sor99CmiSJB/Q3blbuJypUyXNjKLrJhEU7Cz2KLLVYqV2+RRNqT1OXmzaIq0uMDz+dJJ520EaYHpJ1ffvnlK0lTUlmZK82drQzN81LmCX9HMoQ8bY8QSmCRs833cA+WRJhbqa5RwCFCiiMOLeaC/4ccdf9aR5Ah95CF7IJgUy0Zn/cKe+QKLdxKSYBWauPfF1xwwQ7kmHJTbsqYIAKkUABhJf/+97/fy0PFsoD4rMcS6Yqsln79+v2hzDxIqrrKYWHJfcEFF2zG/WK7C5NarfeYDc//Y+OU/TGMXCQR8l7Gae19Vlq87rrr9l9nnXXm4UCxi4nvchs6JYGkyQ022GBejc0WeyjnUIUAuW/dkydAj1yhzczGxLZUKSkQ2ADkoUOHdnE3bRgIk0BKYlOXs7mk8luDO8Z7woCOO+64DSwBJ8lmUWhKkLOBODnyZqkMbQlMjgJLbsstt1ypHqAIjPAUSaNRkpUIlXuwn2fsqJGKf7TXwAGy6667LrHRRhuVnB9CWB8RqfAWkmwp3IqaTvqfO05LiFH3ECThQ4Jvvvnm3UnXh4dHKmgBK3QBcsk7OyIMNnOE8vIMPMrOo4KdxPkpkDfLWN3KyQRs00vDTlxSaSgoNAVAeqi26gYnaNxBm53fKW1MBEhguryjSQiQGESXLJSxIcnZHQOZI5A+Dg3UWM1DWKpeHJhLSnnxKondSv9JDi+eq6Ty/ffffwUOmCQmBw+PVJCNCjvgjTfeeLAWahZiyQpJYaeeeuomDD5K1dHfFGybxuAum5nGieOABkbKQJD0FmdslyRkNyRxczh38HLzaudPRQSibJb6m0uAKs8VF1QsCTCOAC3ckBOAzZDxu31E4kJRFJfpkhSq9r777rs8JbROOeWUbvb7Zc8MC7PhvTvuuGOp2EISKdzDIxNkpyL/k1iwZ5555lIWXxHe1SBAFiJBYs/ibkIExVijSDeMxAn45bMEf1tpx4W194VtQEJTmK+33357rDsWpZxFjVEQCbgqMJ3eeE9SAsQzGyUBBkESpvsdqOzcG57gsGeiORIUcxgWoL355psvgMqN1B03L9tvv32HuAPRwyMX2A2Ol+/VV1+9pdIkqJxa4ttUdDNMGpTqTukourBJvVPgrrUP4mGFzLF38X47YUH16sLULVRwvnfgwIGrfvbZZy+4NfJQ7fgeVYaO2+CuNMT/4xm2BIbUZE0FYZAkrHJkUqEZr1WB4yCvspXKuPbHH3/81Oeff/4SBG3rBVoESYkKE3LnmewdnG/c71prrTW3HFE8K+bPk59HxaFMCwAJoCJK+ijX4ZAFEFaUBGA9rKiybmwcJDV69Oh9FdMmiODs591CqYDQDwiTTUpZKpGbvRc5MMqdHxEOkqnIQk2V4lIUpdpTgEGEo/AWYhcZbxaThmsy0CFDChxzQVgMc+OWu1Ix1KDwprDDRaE7NoTHq70ejQK78EhQd9W0omGzL+JIUCoXQFVDZePHFiO1sPfGZgxS1aSmiXjC1PYspJIEjFcByozXVuixHlVlvygn94YbbjiIz0KCiiUkcDwrAbpEH3W/hx566GqQNyE2dr7DYjyTmBc8PBoNMvRDEMSOKf2qiAY9YZBUpEbjNuPARZC0EKSSifDcvFicKkiReENd1TRIEioK3LPuV5IUOP744/8wLhfXXHPN3lbCBZT7J3A5LJ2vXCi0xqrL/I7caGoE0hRehOxRfSj1r/CIBipJQ0NDKcdz3LhxY1ZdddW+aqFY9NyhufFdLVu2nHf//fdf8dprr53EdyJVBLXghPCsF3L69OmlIVq1y7ZzxAkycODALadOnTrlxBNPfJC2kLx/+vTpv9KGktaSdXV1f0z/KBDcL5fnu3W/EDb3yjM4/PDDO88///yljJhSy7a55uIzpX8PGzbsWTmHeGa9evXqcMMNN7zctm3bxdXCs8ChM6+/MX7mUC08v/jii5e32267Td966y0Kz9Z021SPJgwIIsreovi75ZdfvsVHH330pGxB5UoQSaAKy0ieBCkTCM2jiAtVCQPZJ2PGjDka761snILUyyTjKgrWI64yU1KHoyCnkFROwnEYY1GVccKgGL8nn3zyQqRASuTrELIFXr19z6PREbQIwxamNhhSk2ru5WFbSgKbxfDjjz9+TBgLk+fm17oQSaLa4tWmc537fQpVKcqelwZSVRUfh+qNXRPiEAm6/UT0/5oL5gZzBZ50mzdcCcgRROYGecdJFngUEbohNh4euUGSArYw7EQ0C7IndBCkXpJwz2cUN1auBzQJFCLDewmVUC5rVMaGKqlYu54KHqQJoC4K8iAH1dyD6HFunHnmmZvzLOLyYEWA9Dd2xxsUGpQ3RN54naksbqV0xk6wOWuGUBpekW6lWbiOkqCiE75PiEdu0GbBSP3ll19O1GbA60nohzqXBcEu1hVXXLElzW74fCWDpjXeLl26/F+t/Ygiq9pMEIlCQio11jCExQpStQWvLdkYWR+2pF4CqLmW2w+knBTCOND8SONWbjQZRu+9996DYZ+lYTyfQdqTYwr1GXsnMYeU17JzkcQc4OERCBYZBAeWXnrpeoJbWZi2pBLtMBVCEWVnExHSgwMSla0ubpPkDYqSEqNnJY4oECrCGOIyK/KGgpnd76Wg6cMPP3wWr9hYi1i6hARx/UmTJo2391WEzVPrQmuI1DwdkJISXXNDr169FrLVc2hvoEMKaZ+wJN5DCTHND4c0hJnVFuwxh0E5vwCPLt3CXMlNm5O2mGqSHdXDQ4uPUkhff/31G2Hl04uCNgkJ94o/i6pyLMmXsB7GVImQnqB827vuuusYcm1VAMIiSX2+JFCtP2snhWDp/nbRRRftbENXRIRZ6yuK0Ag6VzA934uZAttrmC1SJgCeI/ekuExAlWvXTEFZLNblEUcc8YdeIapeExZz6DGHQzF9SH80xKGuXhgB2E3ARmHqopwNIhyaAdH31a2tVzTUvB2jPzUDoyRBq2ZddtlluxUlCUqitqo2VayPPPLINZFu7HK0To2iNnBQsPfOO+/8l6OOOmodqrbYZ6R0vjTPTTZg2Ygl/dHYiOtEeaIhQdbN4MGD15KGwnrDDKADWgHfdky0JGAtK2VSsLGTHh5/8KRZL2jUac/GVXYBCy0pCVLsU1JVJb2q+k5aUirsIoy0LQlSw64oEhQo40/5LhU5kKTTGOqbJCw3CJw2lIwTR1ga4hNEgLLX6fqQa1wpL32W8CrmRi1Un3322StkntH3qLeMJVTIkWbrFIFwU/I85nDYEAMVN2DBJFV1tNA4yUWCYVKKCIeNjmFbi7ZSRChpixAdW+UlKMxCYSWMGZUwzVgVkhPk+da9krWBXZIai660F1R8oTEgR5d9nhTBYMyrrLJKq7ACCkHd3jQXbiEHWm8yJ1H2Vn32pZdeuj6OAF1J1b0uHmZMO0899dRFjTGnHlUEa4yOUnnjoEWGOhwXvGqzMDBcq8tcpbyuIna8kRQGkDQRVEhT94K0Qi2/J5544vwouyDXdu8DAz3qG84FQoO4jm1opEMDsilKvc0DbqtR0L59+9K9IB1SMJXQFbtWFE5kCVH3LglQfYfjCBAJXp3teGbMlVTguMPa2hHt+LAL82zw/mtc1fwMPHKEYqbYkFpI5Rj8tYApz46KKWIJgqQrsM022yxMhWkWJhulEtKg/Q683ArIDVKJXUJHcrAkGOS55foUiMCm5yb+WyimspYgW3EYUSAtI2G5oTVoCqwvgrBVnIJXbIw//PDDhxxIQc9esZ18nnmyThA9izgCtJB0HvRde+2117L6Do8mDJ3mnODqm1sO+QWB+m1xi0keYiQIQiEgQKSGSpCgjOe8QlRSiRV4GwSRITFofE42UIFQEu5D/UsqBZ6n+vjGSeCVBDa3sWPHnoDaadeIxihHiOyKqNRWErR25ltvvfVwxq4qNtiSIVmbAVQOpGZTmbqcpvUeVQ5JX/POO28zLby84t04iSEFcmgJoI7LH3YJ8rDDDludRcxpXykSFPFjAlAh1LC4MTau/qYyWDSLx9OIKmcfvTyNeRKSbHJuqlsSKIbOTYvLG6o1aCVEQqBGjRrVd+TIkb15vrYQK++nnwdzKAJzYw/VIxqINMn55v15rV3rTMl7TjyqBIrz45UOb3kvIOxdXFN5uEkDUG1tugMOOGBFuxgrAW2iF154YTShL4pTC3OO6BCh6rOtHq2eF0nvOwg2Nk+FP4PsbxaUtCJmkI5rmDT4m8au6wUhLk9aElcWSM11vcmU8QqbHwojDBs2bEs9c4qpKtbU5jnjjUZqT9I4KQ04dDnAGYN7OHs0IbDRo4z5WSASocKIGoSnKaQAFC+IGlJpErR2JEKBoh63e19hLSJFRErYt69ZAOGSrUGvDF4xX/AqFZMOa8RxBs07BMl7lfEB2ViiTAKNPy0g8KBWoIIyNgQyd/jB48zvRNRyVKkHSt5VbKR1KF3Pd5hrIrAbglCCvMlP/S1QS5QVEqX6yZAeBJEgGzQLEZcD21fD5toGqfJSh4OcAXGOgiBIKiI8hvxcJBxe+aGvCK9hdlrF0a2wwgq/l5USaXA9N70NTJ48+RuuqX6/7n3o/zkMXCmuHOkoSjoOKlphf7fqqqu2Ilf7iy++eKUIh5kIkHnhHj0BNgGIiDDuY6+yxv88YGO4zjrrrB5Mmew0FmwoTnS1l4xaYCJByjyR/A8xKUc0jzHHQaEsbH7rFIki9TBQ9YR71g9xcPwboz4mAzzgvOIAkAkhCkol1Ks+c9BBB62sniWQBpIgWSW6VlhVGUh1vfXWa+PGHooA//nPfz7M2DCZ0A9YcXySzPImCZkfFKWgOcembOdFITZxzzINRICER3kCbAJg8UBGdNZSyEDe8XbynskJEJRnKxJRahkFS1WcIIkd6q9//WsfFjL2mUo7R1Ab8TgS1hMluQJtVgiue/fuC1AEgrp3aTYhsAUB3H/ba+nwodAE5foZg6Q1SI33Ks4yaAx2LqOWu7tmSNVjTvQZOVaKiKHTnC644ILNXn/99Tsx31AGTPcjqT2Pde0lwCYGVXVBMhOBpN2MUWDBIB3gwbO2GgtJCJQ8wmZl1bhu3brNz3uj6thJZSK+UPeQd8hOGCxBKNMlKkRC5fbJeSYw2CUzBQTnpb7J7qqwG3WIw8NP72SFFcU9Q+6TvF9L4gJryN6HzW7Be6tSVUKQupw3ttpqq4Vw+Nx8880D7b3Je5w1ikAxh0jVXgKscSizAC8lxJMmvS0pRERh5CdvKWlTyjFWriafhTy32GKLUq23KBKUlGg9hGmCX8uBSJ5rqKlQVPUbjZVgcOxVjDNNz900EAFywDHXIh8qunCdJHMkkueV5+BKcdwPGT48N5GfnqGIkWKyp5566ibKs5UqnjeC6vxB/jh/FBZjkabpPNB6VjGKIiRajwpAGQaoDcrvTbIZ0kCbgaKUYYQg6Y1sD66Nd82qLmwksgBIibPqWxBEkJSuv/LKK/eQepdmzOVAm+OWW245TNJBmE1Q940KjA2T781DRXMhAsQrauePOo6MN8kzFwFSKcclQN1f27ZtmwXdg6tek/1CzJ7uP6jjXh6wgd8C38nawHnGq7vW4qRuzdWQIUPWDpKEPWoEWrSoLkpHyltl1GYmZi9IatDvGEuHDh2av/3222OD7HeqAffdd9+9j9qoKY4jFiSMq6++eq9Kk6AIh4KwcctBJEBFbFR9kVeeNswwAlxmmWVayOkRR/oaDwUigp4lhymOnEGDBq0hFdFeU3ZIG5AMEZIBEjdHeUAB3i44fOhBTHpb3ByI/DjMuU6QE8+jRiBV6LPPPnshqRqUFto0bO6gU16ePBYSCedSlYK+R4sPmxlSiPJyw7yLSIJSsWQDKkK9D4PIn/mlkgnLIqx6i72Htddeex7NW179UUQ6NEW3EiCqaNJnr1QyHAtBBKh7IJuDa0bF3nFf9rBljnB88bxkjy4KCksKUr+ZD7zXFLnl+WGSkBcZex9jxmOuOczi7feoAkhNVNxXEhUoDRQpz2bZfvvtOyhTwYXsYMRtJdmIVioiPi2uWbYIFmAM1z0UoWYGwY4XZwPjCDMD2EwMPLMq/JDHs1H85fnnn789nnaNAa8/qrf+HngT/4PmDKlNBGgPNYWjIE1hrkhyTbccFs+Ur0Maq1TVG+Y9qEmS1qx9tbGJnvxqFHqIGN+RuuJsHlmg5H/ZnIIcF1pAqCBRkp8LSSL8nhJFCupFigxblPo9uccvv/zyjXw2b3U/DFYdPOmkkzaKkx50KEAkNIni+bjFFLJAEhnmCIU9gU022aSkdkO4YWq35krkFwatrQEDBiwFcafJwBDBIt1jj9bhVkmiyZrB4lEjkJpCBRapnHmpWYICb9m8tFUMkv6kfpPGxCZRAHOajS3iJratc+fOpWKhUQvYqplF5DfHQSRy2mmnbcpYIeywbAf9nvlRLFu5hC3bKo4mkTDPAemb3r8avw0RQXVWADWVbWzwMZ+FpDnA5EzTuHEQcL2kxK3KPlRyJhLAPktVr6nGKjYeNQTlWVKAgAh2Tvu8VUGRKZtGYStBAcyqARhXODQOGj9ZCIQ44EjhkUTZBRWMSwkmrp9nlZA4aLyMVUsnaqyADmbY7iS1hklpcVARVpwOsrPp2SBFI52SOhZ0nccee2wkHl7ZMGX8p3HR0Ucfva5Ue6mTHLA82yQeZq0Z8pRVGo3xhdlLPTwyQYuW7mEs8rxjzqSaIvkhGWhTuJCUsMsuu/wFdScqAyEJrARLCh82rqgCoqqYQrpd3mW+kkCESzwaHtOweXKJfMcdd+zI9bNI7MoSEQEjzQVVNsb2uOuuuy5BsDOv1F/s169fJ7WQVAA3oNw98Yuoq8QTKg9a60wB6XFNjLgfcmptEyqpvXwf84Q3nbAi/g0R8/1u7J1XXz1CISkDYoJ0ikgVk2RCufOwTS3DNptZ8VdZNrQLrqGNRuNsbY6wTSHjPSSgoqUgq3SVFlJnGTe1DaNI0FZA2WGHHUokKLjpb2nGr1xdpe3FZWZYSRVvKdKivo+WlSIl2RcpHDthwoRRUWE2evbUWOTzOrwA1Wgo9ODOLdK+bMpR9kFPiB4lyLtITqZIJ81GSQoWM168jh071oWpdVK5iKBPYyNKCkk4SBTW8RK0UTRG0sEwuHMw8D15eF2TABKUikiqmEgwTiWGBDExRJkvVDSB58G/6YpG3jFphrwS+B6UvSDbrGt3E5DuIDal73GQ8typM2i9tkGNzN050RqkBzQVx1XEFagBOlAYii1qQMc+1GRlEAFU+/XXX39eSNSSed5FGDxqCGx8OSGs1JBkg6aB1Dq1MgwjHBYnNfwUFJvmO5JCxEBwN6qZVL2gjWDHCWEqJjJv22gYrHRke9KGFX6wUo1bDktlsfg9SzTMwWKh+0fFVdGJIEBQdOjDduyuI0lxsutyTeYScqK2IIdu0HyKADHF8J08H8bMYURAfFh+sq5FPxE+p/XNZxXWRTEExqs6gTb2z2MOghY43tiiVDxtgDfeeGMMZZCiauKx0XSqJyW0LJBqyGfvv//+U8lQYIOESQOaJ6RBNhafY2MWISkHQXNIepbq7iUhsDQQeVoSldRG1R2kOvJ0KVpAEQE80HiMecUJErZ+NEfYDO21JYFLsnZNHfrcXXfddQyfk2OGvrx8V5jXW7ZmNa+Xcw9QD5HP6ruwGTJ++9yRDpNUFvKocUg96N+//5JFkZ9ivSiigFollduFCIYNprS2LMSWFnL0sKniSjHJcYKKqFjBouYtCFb1hpCYw6jCDzJtuAG7aRPzpS7KORaGJFKxTQ2TwwQPNjGGYc4QrRWN44YbbjgoKJXOwtZh5POSPjF96JnZ8RIATsl84hPt90UVq/CocWhB4ZSwFTryhGLEpL4FGdKlhp977rm9KkkogtTzcePGnSTVMEwC0O8x8tOGscg0wSAoBo/nhaMojgTzAKQFaVLBhjFBVsyZ/UliF+VzYQef7hWpzl2LLgFSJCEJASLljRkz5mg+rzqSlgAlCbphTpRkQyOyY/USYRODJAdOddKSsgQax0EqCn0nSKoPq38n9UMFKSulVlporHgl4x61laAIzfj555+/sNknRUN5sjgwtFHzVoctbCkyiojy/UkIz0LzQ+EJVwtgXWy99dYLE/Ljfob/J0+bz0gFVhe9qMBvG84TRYCWeNVvmN+RQUQjJWJB1RwqreTsUaUQ+VH/TBJX3qSjU5xgVxmagxaQNi5xXKijeYS8ZIU2Dc6Cm2666RAeX1AOqDawpFlKRkl9KyJtMAjKpkGqUgVnUFRamFRXSIHxJFF3g8iMw1bzGgQKPZB5gt1Pn2dO9RnWC+E5coIErReZULAB4pGW8wTICRK13l2JEI/y888/f7Udb1Hz7FEwpG4CKlqwyIrIdLCd3fiuoLJA+p1q8qWVKoqAHQPzIzta2IKX9EqxWFs3Lu8DJQja/ISaILHg0Waui1LXIHycQCrNn+aw0nyQyiaHk4V70LA28M7jqYeAdOjo8H744YfP0tpV+IsyWTRXakal8Bm+l+/XoR+1fuR9t0RPyiEHANezRR48agicoCys4cOHb10U+WljUF2FqQlSz0QoLErybsNCGhoDUjH5bkowyYsY5nAQCWIXhBzIdOGzlSB0S7T8m9COokhQz1GhLmkI0M4HDjHGGNYhLk7V1HwrTdKFldis9/jRRx89J8tzsREDgCZUMud4SbCGoJAGwih4kEkT0dNA8Xsq9Bm0QBQHRkygAlrLTeQvApJi1aQpbNMK2rjk5iKRIT1UggQl0TD3PNN11llnHsYU1tc3KySlUdY+SSkrFxAmP4RDUSAhj3JWBDezhvhBOuPVNnQXaXM4UdBBY8i6XrQm0A4I6eIePAnWAOxDoimPvG1ZF0IYpDJESSE6+ckh5TpJWjg2FrTgL7300n6q8hvlcJChnjAVbJrMc1pJKSvknEACTVIVOwu0jsjOyDJOHXTY+DgwyqmYHJXBocKpjBfyU8pcHgeSQqf69OmzKHMYNQ6PKoFUARX9LGJTanHRcEitH10olg41HNVXpa6ybKZKwdqBiFMMU+sFqcpIgoyxqMMmCHoGqKmo7zho8tykkt6zzr0kR9qTxknUSeCm5LmqKal9ZH3oOWQdtwWHImtC1Yw8AdYQ8lwIFlrYKugZlu2hDaRFWQQRFwEWvUwGKlUVJQnqb0hiRYwnCnZOcSJEBaBnRe/evRfNcl+K36NQAtV+bJXrPIFtGc8thS8YZ56OPl1L3ndPgFUOqS2UglJhySyLNwpSbagebBPQLWQjUzBq2lCKxobNT1b5ehBmA7JB05SPYvxFxFsGwY4VssF7y1iDDqYs4J6zPg+FDKn/SFQ2Sxao5uDuu+++lOZcY80jXtMTYI2BjYgUIFtb3iEaLGiCcinbpHSyMGA4dhdlLcESC0UF4nqOWOmADamQjUpJvvoe+nqo6IOIMCtEMDhbIPQsDiykadYN/WBsaFbewMbIuiTbiYKqWmvlPAcIkHklhzhP84JHAZBRXiXN8954Og3V6Dss1Q1iXHnllVsRS+WGFdQ6dtttt048urB6eao0Avbbb78VIAxtokrcu+yCpO1R0FSknTVeUJI81WGymlRkTqCwAvOSdSxpQc634hiFtAV35QTBDOAJsIoh6YMy4gSA5p2lIEmSBcTGthH3FsrDfOmll65n0dWa6hsGq04h3XHPUXZBqXoHHXTQylwTCShNU6ByocOP+Dmq7iigNy1U0YXg76eeeuoi7iHtwSrv+MiRI3ujFYRl3OQBjdfGF+KFJlTr448/fop5ZfzKs05i6sG2SMVrOfU8qgwsKCSSzTfffAH1cUi7SOPA9VCtJAEFneL6Xffu3RfA9leUDbIxISmYUlUsg6j4O5EgB4bGnEWFzAqZQfDAYxeEsOMCj4MgokeCYyxZYko1bxAp35FlHGnhljyjQCpOLbXbBCryYENmeEbMHYceFafpY+2lvyqG1DFVWCmivweLQeXtg5pVqwwTMXFFdZirBjAPkuQOPvjgVbQswpwjIg/6aajEVCVJUMRDqX/Z89J6MqXWU+SCzIgsmTzKuCGYOSxsqggoEsGaLLDn7b333ssqP15QzrX+n/xidaUrsgCFRxlQdDpFK0kLKrK/B2X0w7pzSdo58cQTu7KAqjnguVzIvMA9PvPMM5cy9zzCMNuW3TzHHHPMepU2DYhwaViUdamJQCD9rFKgzCjWQVNJcAC4Xmi0JrKlbEEGCr9269ZtfuVbe/KrYvBAOdEp8ChbU7kb3EI2PNKZmIYgSUfSH4ZiKoAUQcLVButdR6VCPVTRzzA1UpvvuOOO24D7SdImMi9IxcM7SgqZ1NCkqV0qa0/bS9nQ0o6NOWM9qatcY4H16poD0GpQz6WiC2mlZY8KQg8HcmJhZbHNREGb/LvvvnsfG1KQ8VpqFeoR18o77KaaoQ3NK+li2jxhpCJ1DNAQXfdWKUeRtQvjIVU5+KT2ON7Pe8k6UZBzludD+l6lPMFx0Pq10O+SzotHI4EHxKIk9kkSRZYFGQTZusirZGOzeYMWhFQjmhtVWrWrBkjVJyicZZBEYpBKhUEeFTrvZxd3qEklprcuz4/xhIX1WCiXl/qJ5YyZorKNtGVCIe9xUonYo5GhB7XCCiu0ZDHmkfhtoXp3BK9yq1FlrmQXmpOkP0sApPphLE9TN84eJqNHj963HELJAjlH6LmhpRxHgqroggMBB0EWLz9rhEODdZXVK+3h8TsBYpvJ25YkCYH8SuKfghaq8joHDx68Fhswz/zLWoDUVso9qf1nEunPAkIR6dAystLzqGeGJIhKztjiVFONl7WRReKXGv7ll19O5PvyTo3zmIPAYlXPhLykL23siRMn3ko58jC1TgsX21dRTZaqFQqXINib8kthEnISIMmLVKhFWGkStPbHCy64YIc4NV5mF2I9v/rqq9fSZvqo+jJ25WOPPXb9sFxyD49ISAXOkyRUQJIeDB06dGgeJhGI/OioRZ+KShnxqwW6Xw4f5kjZL1mh8AxeqUXIfeadyRMFJH450C655JJd9dzjCj+E9fiNg+aPLBW+q5w6gR5zIKRqvfLKKzdlscOEQXZEyomHLUwtVnkx8/z+WoCCgImpoxpxnN0sKSQJ8WyxCcoGm3dGTxhs4Qf65mrcYSTIOAlnoRq2CDvp89OaIRyHwzSvOfSYA8CCZPGhnqJGsOjyUH8V1oBXMkzyk6cMmyDtC+2mmZMAKRWx1FyyoW1nYzlHyCpSIHCQbVNjpfIQqnBae6Dsj6NGjerLXHoS9EgETkxsf6r4kpf3V46PsEEoHYrqIlddddWelbZVVQvYuAokrkTIBE2FKk2CFgTYhxGUPNkdO3asU93HpGl+ngA9MkEn5SOPPDKMhZoHAUrNwhsIwYZle/B7NVnKO9+4lpDpwaWErZt3//33n8r8KEG/EnNl832j+qMoOJ4OdRQOSErWKhF23nnnbeslQI9EUApP//79lySlKY+KwypyefHFF+/CIKTmWlhCHDNmzNEs3jyIt5ag+x0xYsQ2ZMVUQvpT5gjPncwNzVceJo+kUOGHIUOGrC27sHvvihElFpJSbOpYF/Uduq5qS3pHiEcstEioyJGXCqqFSB1BTvOgODAWPN9NPbi0Bu+mAql2KjBaqTQpfU/79u2bbbfddotVus6iJTNymMMWqUiQQrjqIhfmwOEw4W+0bVh11VVb+YBoj1hokRx44IEr4fxIW9k2CCI/PLrzzz9/qV5cGFC90xq6mxJEgBwUzFGlCFBSuQAB0/woL/NHEijWjzX31ltv3UuDI8bjrhcdnp06dapfe+2153Gv7RIipbEkVXp4REK2P3pTsLDKrS6szxN3xheHVellUdN168MPP5yQh8pdi5C9it7GYVJy0bA2QeIOJ02aNF72tkqEyli1m8OAuo/cs6oRCfZgIIvop59++oziB/o8caOEziDJYkrwmSAesZAtCDWIGC0Vl8xKJirvznWOOOKINWyVEgup3MQbzqmqL1CQcN++fRdjfuLSxYqE7G+8igTjpEEOLlU+DntN6r21AdrUzdO92jmxhTM0XhwpSI9uuSkPj1hI1WDB2Q2ZBSrhhBp91FFHraNT3IViv7DRIP1VMjOhmqDDhuyYLl26tAkqn1RpiFSQBMeNG3dSkPdVMZppNAXem5QIBdThDTbYYN6wdeQxZ6LUlzUPyCtL1P2IESP2HTBgwEXNmjWjyU3rLNefNWtWA7HTdA1bZpllNkXKmzp16h8uJTWvS5cu8990000PLbnkkl1nzpw5va6urtQbYU7C1KlTf2rdunW7Aw44YMXRo0dPwhQxbdq0qpgCpK6GhoaS42HcuHH3L7fccj14TjzjFi1azMM6YaAULnj++ecfqKurq5s5c+bMoMHX19fXDxo06G7+Nn369F9ZX82bN6+PutEZM2b8xvdMmTLlx2233Xa5J5544j//K87xp4/p4GC8s2dXJJLIoylANpUNN9xwPtl8skpINnF91113XSLM+ybV95xzzunJd83JMX+SoOgfEVRSvbGhPGTsbQqN4pmh6uIwQ/VcfPHFS0Ut4kDQs3KRkzq8WBuktmHn23TTTdvxHb6EvEduEAFSdYSFllZFsZAhulevXqUeFiGSQOnXBDwT3T8nlLePghsHV41GexHOSiut1JJiowMGDFiKnsD2+SK5Ku+Wfwf9AN5D0yBUa+YlSbUXVQOiaZbU4bSlwTw8/gSbb4nKmmQxhsF68fiiIEO+eloQwqAk90oG3VYjaoEA7fNUCTNJYmli7GzDKwo92OyOuIo/ChT/8ccfP1b/GFDJcCGPJgYRIA1bdBpnIQmRGM17UJVU2ddCYRbEA0rKrER4RbWjVgjQkk25jhorvSEp4gSL8zQDrRfUbw5QCiUwLi8NznkoGZ/zwgYbbLAA2kiW6/G5adOm/fLpp5/+o3v37su+9dZbU2fNmoUz5E+Xw0DdtWvXhTBsY0yPM4J7VBd4phxkvLq+Dg491NuwH5vexmflfMPhs9JKK23+/vvvP4ITDMdH2F2zXlhvLVu2nLddu3ZLTpo06YOll166nus1ZuiQR42jHClJTXuI92MagmxYqvRCnFs531UNUMtGJLe4nyTqfS1JgC7ktElSakoEGXQNrkMzc6XhJckDV9A8pe/VXByHTSVyqD0aH5HhA2mAXeann376Fydqms8BpLh55plnoQ8++ODvEydO/ATyQ8pzwe856W+++ebXGxoapnLSK4SiVoBkIumjVatWbZOMm3ARSTRIL1lDi6oRCkeZPv3/QlJ23nnnv6y44opLzpo1a1ZzY5jj0KKyw7Bhw57lfay3GTP+f7lDpElUWEKlevfuvd9NN9301aabbnoY740Ki+JvrKXFFlts9bFjx96//fbb93n33XenKXTHo2kjNwJkMboLTbF8UVMoAnvzzTfvGjBgwJ5vv/02xPYn1ZcFCfnR8BoymGeeeRasJfLTXKC2Mx9ffvnlqyeddFK/Fi1a1M+YMePPbP9/hvnmEMF11103CXVN88iBwb3L3FBrcY/wmlRXiA/188wzzzxg6tSpv+21116X2nt1sdZaaw394IMP3jrhhBMehQRtvB4qLKFR//73v2c9+OCDd/Ts2fME4iPj5ocDhTW1/PLLb3nnnXfe8fLLL98/aNCga3/99VdIN9AM4+FRgnJzqbysJjxpVEypd3//+99HcD1UmCDJj4VIlY+kIQ/VCiqlbLzxxm1XXHHFxMHaeLs322yzdnyOCshB9yaHUFTWTGMiSKXkd1T2lvNCCEuDs9ki9HkJuh+uiSpNoQNCZJRRlGQ9WJWZLno2na8pQYePV/NzgIzGBLeKzFSkks1ITiUnPK/2hwXK/5N0/sknnzyzyCKLNA8rcqr4sdtvv/1IBc8mWdCNCTsXkNOhhx66mptfyn2pdiL/dn/0NwsWLdchjIRXysET+oENldcjjzxyTd5fLXGAkvZ0WHJP11577X6ES6lZEWCOkvRt4X2sL8iKa+y///4ruPcrWyJl7NVCIelasPnrpO7Z8JimQBhB4T7e+50RCklZeOGFfy99xKK88sor9wgKYQkC74t6AGxkqrwMGzZsSzZILfT1ZdNJWqGFpI1xU+hHmrgz3hsVMsIc6ifNdYuCGifZTAvImvaSLsmp5l5SgrJSIv9GIg6q1gIJMiePPfbYyCShMS4UT0huNYd127ZtS6Ey1TC/WSFhxR6gOihr+b4aDTpp6c7GAqIkujsYK24H/VsIOl0V8Lr11luXiiukSZhvTLitG0XwQfcYF/YRtDDdeawWBFXrWXfdddvstttundznUU6wvKDUxy222KI9c2AJVxt7/Pjxw7MQoGtqoSYgRMt31KLEpLkhA8Y+CypdY1ph/sI87B4hUC4ujY9kw0sq+cVBthxw0UUX7cyJHBflXw2QhKqWjWGdytK0WVQ6WDXnrjJG3SuZGfvuu+/ye+yxx9J6JkXUaGQ9cF0apZMRYtVtESDrMisBCjrQ7rzzziGKT6wliUlz0aNHj/bck+bN2jzPOOOM7tqT1bzOqgpa8Pvtt98KkCHkl4edRBIOuOGGGw4qdwFXCnJEyEAftpDsHJGYf/bZZ29x+umnb8arfvT/Ur3s4rS2wsYEz5+xaIMhITH+l19++UZLfOXkhcdBBw6OIqui5kmAQN9z1113HcP32DVazdA8oEVB5LKh2ucjzYqDBFs191MtNuQmhbTkqNO7yA2UFzRGKtPw0IKa50hCYXGxkeiZor4UYXj22WevuO22245A+jj11FM3CVoQshFaCahouBLQTTfddMiTTz55oe6DTZVHO4Q4MO/8rLbaaqWyaxpX3gRoSRCTDxJv2vVcaegA7tmz54JUvJbkFzSn1rZerZEEVQubnG6RdYHoczvuuGNHPawk2RCNBS0eHDXcv7s53Hl455137rNj5fNsYhv+of937wnp6tVXX72FRj38W2WmolBU2ANODcZAHT+NU2X5K/UsdPB07ty5cAKU+shr1rVdKUg722STTean8IM851HPRRlJ7LVBgwb9npFV7fdalbAnMZt0zTXXnBsJgYIJFDLQoMMmV5/v3r37Atb2V41EiGrBxsfY76oPuj8WJBLtv//97/e0kVSeKWpRYqeJsn9S347yToQh8UoqIfPNHPMapMqomg6vaWxZHHQUvKVG41dfffWabGO6nySpZ3kDAmTjUhG8aAkQKK6QQ0xmn2oDzxRz1Prrrz+vUkyTPhuFAfF68MEHl5rNg1p0/DQaNFnt2rVrJnuQiEsntk4YpKUwW5l+v9VWWy1EXwl5/aqp+oukPxw1kJ1VffX/hAk98MADp2nzlzN+Pmt/wghF800sG04JAq95LWdR8DypvQjp6nuTkHhRgPjY2H369FmU+7KFDNQEKWsYTBT0/J577rmr3AOvsaHQNHVHFGmneQasHREmziytG18oIgEkUSApEOXPxLunj/5fhQ9AEs8T7+d6LPxqkAQlDSB5UYpe8W+CyJB2nhp3moWYBAonSRpWQrc+ConyQ/hI165d50t6wuvZ4nDADka/lqDnWylIukEidQlQIVoPPvjg6XmPUXPN4UJNQZ5zGkm6SEji32GHHUrmo3IOWwvWS9J9OsdCBLDCCiu0jHNgiARJb1P/1ijPk8iE0unVQoIK6r3xxhsP5qHbaiaSgslwQfpD8k2qhuQJkbRUaffagwcPXkve3CSwUgCbTOp/XhstKUR+b7755t3Y/6w6z795FphP3nvvvQclMSe9dhJIk7nnnnuOY96CnF6VhvYP+ymL5BcE1o3ulTTOapN4qwqS4nr37r0ok/nrr79+G7WYrOdp7733XtYlERd6wITdcN3GIhVBtsmnnnrqIjadNoGyNpZaaql6eUarJYZRNjPugecUJP0FpeUpbQ+gZsn5gvqpZ1EJqdzaQ2m8Tiqgew96DgT5MrYisodkK6OFJr2HGztAWntjn332WS5vAUGd+3iVsIIt38NAKgDVdfFQoqYmkQoULsHC3muvvUokGCUJug+6sSA16OOPP36KvhauBAIoYMD4JK1UC3gu2FXLVWl04Ok+iyZAXR9bMNKICkpY84kC8akZib2ySHOJ4ues978xoD2BEKHeynk/CxE+a3mnnXZaXAehh4m9opILhQ3Sit+aXNSpfv36lTypUROsBU/s18knn7yxJJBKEozInZAUl0ik/kKM1Za/rI3BmKXOWk88BxlSTdAPMYnus9GzIKA7T5tT2LVQa60zx/VOygxxyimndOMaRXYKZC5Zs8RyEmhs57RSUAha//79l1S/5CSCRxbYfioyPTTGPVcVtAAhPwX1ZrF16aHxEOnTsM4665Qi+8OcI9bofNZZZ/WQqpP3yRcGjZeySdaGJjLp0KFDc3qbFLUYs0DPhZAkZe3Y4GzUdQJmo679wgsvjBbJ6LPcPwUrqOyTh6pvy6pxPdYDqh1eaC3+sJRLVRQaOHDgqrYiT5b5SgJJgWRQ8N1JnHl5waaLytFmQ5OKgN1fSIN0+JtjSVAk1LFjxzri0JjwLOQnuOSl9KYw97v1up533nnbyvZRicwREdvrr79+pyVqESDlqvKWiMqB7DgfffTRk4suumipF4yeH+SlghYasxtuY8tEPf3005collNZKNy3Eu2zFq2Q+qb7RAql2ovVBvieOI+rVEK0A67B9fIg5jDoft1slKKhg8g6BstZI0nBWrIHu0wRzHvcs2ky4EYxNhMG8P777z9aLvlZ2JAOhWlgdA2bXBGkSBAUTYJxBEiT72oiQG1SGteLsJFWGKd66yaZM73nkUceGUYPaBVBgJjYCJgE0sYG2vJh4Iknnjj/uuuu2z+vzXL55Zf357pFOENErtwDTenJ3a5E5oTIj3jaPPdeGmifsiZsf+c5ggTlBbz00kv7SfJKM3lxUPgGG1cxSFZqcSESRBUgL7XIBW+JLUwCrCYClEpJaShUFlRWqypyP2lsZXLqECTLc+Bamn88olwvqSpmSYm4UYqY6tmW61m1GoLWaRKSzwIdiJI+iyRBXXvIkCFrFy3dxoH7Zq8SHE8OsTJyKmkKqDi02FFRKYWV1OObFlKnSR/jFFe+Z5hKbL3HFGUtkgRrSQIUGSmEQWEuYJtttlmYeU6jtur9EyZMGIXUB9GIUPFEJjkQbXwZnvRDDjlkFcKGJJ3mVY3E2smo0iNyzttWzPUg19GjR+9bZMaE0hjl/CvSy50UViWmgCwV4Jn3Jpk+p5tCklBJ83LsfnGwCxX7FZPLJgmbXFQD2SKuuuqqPYsiwVoiQJEbjgFLViuvvHIrbGRpVVZLcAqnkUo2YMCApcIIMIh0yEZhHDrFk7TGTAtLgiNHjuztrrmkWTRJkXZ8aaCD4dNPP302y3MrCsyhtAgyZEgAsLbbJgGJ3pzUNqm/qEkVZMDn/7/55pu38LBGkaBUHyQd1RO0amsesATIvEjk1xxVkwosAjzwwANXYt5EMlQCznpAoLpy8BGWYq8ZRIDWYC4SRPLUYSaprxJqI3Zrgqfvvffe4911IMdPVulQUiCSMfeUpyRo1xjqPEkGRTp2skJjos9ykqInNQWkriWXXLJeG6rSIR76PmxQ8mRCPEFGVyWF80ozJYiTh5qXtBoXB8j3Qg6uZ7MxEEaAXbp0aRNWdisOst1tvvnmoQRo0++YL3KmadpkS3ilrUhTDizBsm4YB/FsjOvnn3/+wt5zlgrkIk6EAzzreUlAUid5xUaa5zouAtobSITML4VyowSWmoAkHC2USpOfoO9lHDYgNonnieodXCePk1PGX6rU4A211bClnkvCSmNfKwKuCpyXBMg8kgViJUDK4DM3llCoCHTxxRfv4i70IiW+KAR97+qrr94aDzZrxK5t1WhMenCq9D8bf5lllmmBxFnOfUryo+S/WqIW5c3OE1aK5vlTEUlCSc1BdgcWO4GyedtM0kILlJp0ZI5IlYqKFxQpoZ5kVftciEgJ21ACPlBsHA4CNlRRTqKkkBNEVVNUsBVVkOyOLOMTqbo2QCXiAwKr8chrwSc5pCqNoLhCqg7dcccdg6nabec4aZVrERTtP7mfcgolaE2TGMBYknrXqwXaI3j4sQuyT2oqj9j2FNDNZLWR5AnreaIi8WKLLVaa3DDniE5S/q7afKjS5dyL5kPVYOxC17xBOtx3Y+YDqxQ6di9MGBCRpEARVpqNJbWeLoBIOXKsgKOPPnpdvLrkx0r1UYvKaobWhxu+MXz48K3pcyLtAcgmHRZSo6BxsmbQAsoJ52FcZMBcffXVezV28Y+s0IGA8KEeN3l5+QuFLUiKSuM2VGlssBBFLBRgwO4i6SsIco7wPtWJK4cAFauINxxJVL15JQXykCkNpqKcRcWgJYEkNpwPcjrwfJFSIcawcllBkLeP9DSupRAYQKgSwfGy+RTh1S0azItbqJfMHqoQoeJbdVgqrztPOlCOOeaY9ayJIA2kOmNi4fpJ1fBqhEiQLCIFuVejRvA7JHqj9tJTwOZnVhtELIR02BM8yPYiCRGbRLdu3eanpFI5i0vEogBeKwXqAVMcFlWT71ENwUrPIQuQ78bx4ZKTCgcwj2HmDRv1z9jvvvvuoZBCWHMgS4q1DO7DlVaIf0WyI3bRfY6aJ6RASJCKNPTlyBIXp/WL1F7N+y8prO0dAaTq1wWnOQn9PNRqP300vg8//HCCdUgEkaA9eSjfRUxVVhJkbljoJOxTJsiGK4hoAKI/RnYtljDJoSjoGeLxtDFaEDYGdgjNSqiMT2Eh7rN/6KGHzpQdx51f1UJsauC+WFeuirzEEkvUjRgxYhs2t2vm0P9TqYX5SBsWY8POuH5jahB5wVZHYh0xL1kOh8LByb7zzjuXKss2thczKeQcYaE8/vjjfyXMIWxy7e9Z1J999tkLfE8WNV/i/QknnLCh1B1LDCJcXidOnHirQnL0fXGLW39XC8isr3qONMthfO4YmQdI2o5P4HfMEZW+tWjL8W7WMkTy9v6VDvjKK6/cxDypXQDxer169VooqwdUGgvX4FlwvXLMNtUCkTl56PYwrZo1hZ1MKlu1TFoSWOcIJwySFydvmHNE5ARZ2naVacN89EApMc/mdj1/9sG2b9++GV4xZdIIbmtMhWAkue+0cJs3WRDAyvjw4uLh5t+Ku/T4I8I2LM4h5k0Nm7LmxqrkGHZVHdKgKZEgfa8xKciJWUkS/L2+mgsSm0eOHPkCv2/evHkp/ayWMH369F9btmw579ixY0/Yfffdh8+cObO0mKZOnfqn2+D3s2bNKvXvGDFixL4bbbRRv+WXX37LhoaGqfX19aWij0mg99Mvd+TIkS8hFUyfPv0PHxURMx4qaBx22GH9Z8yYMb1FixYt995776uDvod7+Pnnn79PMoYkaGhomHHIIYfc0NDQ8Ke3Mz7GFgT+Nnv27NJceQRDhGXnkA3NvGUFBzjPat11121z+OGH9+/Tp8/xCyywwNLwYC3uTQvuoVmzZqXMLtIUjz322Ac5nIP2aREIJUBOmSK+sJKYNm3aL61atWo7bty4E7fffvtz+e4gUgJSCdncxFyNHTv2yQ4dOpSaQ9fV1ZWKPibBjBkzfmvRosU8xx9//IYjRox4gZN/xowZf/po0DgIIWnduvXvebGzZs1igTcfNmzYs0m+Oy+4dkzAPTSBJVExaA4hwrADJQ10SAN6uYwdO5Z43AYOaBFIrYL7QGBp3bp1OwLmBw0adFfYvqkY0qpU1QrZ57BdURyBCQxzv7NolaZF1WS831alTgqFQJx66qmbiHSDoOBp7K1R4SLu+/T+cl49ag+sW9nLSEFkPcpZlXRtVjO0Vy+55JJdeTppnUa5Qp3dqt37mwTWe6bMhKhSPbLXkClh6+QltbvwPjkcRIJClH1DIRfuayVtIh7VDxEDxYKTrP9agvbNFVdcMaBRnwTR5yKOtA6BaoR1v1MhRl65MHIRQRLrRjiDYpiSzoXIklMND+puu+3WqRaDgj2qE1qfOKdYWwrKT3pIVyusxsW+ocq2tKiKCgJMMAGfxLcxWbUSChMHidmow5ykQYGuglWVN9poo7Zkw2SNiZQkTTgD16/ow/RokrDrk0K0Co9KekjXCsjN5gG62TmFQmI27mnV/qt08G5REAnaCiVRuYk6bXv06NEeu6Bya5OOT99HDCBN1D35eeQJrd2DDjpoZciP9dZUBBZpXjR+0pxlDSlKDX1Rz549F6QkvWqk1bqYDazBlYXD5ERNrC0KQXYMp22SAgL6nn/84x+X0zrUS38eacGBGVdQwpKgDuZaKJuVBNKejjvuuA1IzpBKXBFYMZuEfwasnNEkg69m2NxEOSuiPE+y4VECSodAVHqS/gb5kXvMtcspjeQxZ8JqDGqEHgSR4J577rnM6aefvhl7L4/al9UAS+bcn1TiisDWuttuu+0WY0KaghQoSVCeXsoexUmCkhIxDVAZJGwutPAoBkkJf+WSengkhYiPtXPfffedvP/++68Q91mrxRCQ35RIEI0LIkSwEAlWtKyWJpf0nmo4FfKCDVs566yzesSpqVZKVL60bSSucdEhC8mP6zVqTJNHzcFKfe+9996DrKlffvnlKyoeqQ9LmMlG5byASDBLjns1QrUWIUMV+I3br7lCDgEqiKgpc1NQidXQhodOy0Huj4kLC5pWb12AacCqGixUOmMpqLqq6555VB20Xgh6Zh3J7CRCYvPbBvdBgEAlHancGWgKHmLuQfUr+/btuxghe8xBxdpw2koiOmEQTZuKWiwQX8XERsXvaZERhsDpzI/KTVX0ZPJoEpCmgOaABmFVWDcraYMNNpiXm2YNhm1+SYmYd1ibLpnWKlyuWWuttUpFeCuqaWnzUwaKiZSOXquTaqGTcvfdd19Ki8zDo0gg8SH9YTPGdhxlvxMBUNRXY0oiAVGNWbbvprBPbQFfScWNYhckkV8T2lQ8T7oPGVy1QIOgcvtRXjoPjzgg+VFGK05SU0A+5if2HjUeow5qyFHS4OjRo/dtaiTIXiX2kVhd5kG1QCsCTSw9E84777xt4x5ercA6Rw4++OBVNJk+kNkjL2gtUYORwHyRX9IYPh3SVDWngEeUGqh4QkDBAWlttbIfoyCbIIkKW2yxRYkEK7pPrdhZS/1L4yC7C+r9+PHjh2+77baLMLkVi0b3aNLQJu3YsWOd1mLaAiQK46LALk2umLCo7oiyaUO4ceu/lqB5o10ue5WitBVdPMqr5aH+7W9/206SYK17nqydgXxgNQOHBL2H16NcqMQ+4WU23TTNvpEkSM8XmihFaSu2CjoVjx555JFhTUVrs3P29ddfv0FDsnKfTyrYYpoSs6OMubUELTJeKY6giUlifPbwSALSJUn5yiINavNjC4MEUavDpEGrHuI5pfWB7IJpJdBqAwKLTAgUN04y77lD7mhyiGkU01ROGOt+RxKk769XiedMKNYurI5j1O/jetSQmilPcFS6pQu7PmlQv/jii9fxdMLCQywRigRBrZMg0Fw02uq0k0sqT1PyPGmBEPSsU6ai7neP3JC1sna5COupbPcNhUHtZk4KkSaxhEsttVRJJY6KkdN33n777Ue++OKL1zaVvYrtPuo5hfYEyQuyk02bNm0uuj/ttttuF6lhUV7f0ViYOnXqT/T/+P777yf16dNng5dffvm/YT1H0kIdsgS3uZJHMIIOoaL6mbC2jz322I0aGhpm1tfXlyStOOi9TzzxxJvPPffcZJmMgppnsQb4/YUXXrjjoYceegu9adL0/1B/Gsqw9e3bd6+vvvpqJqQ7ZcqUwGFq7dIr+7777ru8a9euBzeFvdoswh1cOAECxcixEG+88caBAwYMuAzyoAlK3IKpdtAJjs5cX3zxxSt9+/bd/PXXX5+iLl5ZwfNyGxDJcO07sgWD+WHOwho3hXW041ldccUVe9fX1yf2GEJCaFgdOnRYpmfPnidkec6ffvrpP5566qkbTj311Os/++wzmhuVnq19vqpa3rp162a//PLLLBFamu8Tgb366qs39+rVa68ffvhhdtT6JH4OYWXRRRetGzt27Oj11ltv77TdEasBNFpiHEOHDt1g1KhRr4aNqSIEKBJkETL5119//eBdd931fH5v2+LVKrRAvvjii5d79Oix8aRJk6bbLl5poG5YO+64Y8chQ4ac1NDQwLXqNt1000HudXSw+W5t/x/E0en/Zs6c2VBXV1ffp0+fw3/66adAWxDlyaZMmZLZTgTBpHm+Ai1b+ff777//yHffffdxt27dDgu6Dntmnnnmabb//vuvef7550/MQkYiTooqfP311//s0aPHMVFjFkESmvPoo4/etdpqq21fa3sVAkQwadu2bfPJkydnfr65QlLMvPPO26xTp071r7766i1NxUMsm+APP/zwIX1EbL50UrDw+Nw222yzsJtN8/nnn79Ef2DeoyILgtTlOS0kx84xXf+QwoNsZMSF0VT8/vvvP5U508Ghz5NFwefwnqqsfJLXcjKeVNVE4+X5PvDAA6cFHXJ6rsccc8x6ynhIagsM8iY///zzV9tSW2HECygKMmnSpPFpe+I0FmzLih122KFj1dXftOo4D/bNN9+8WwbXNHFP1QgZnpdeeumS0TltJLqM1ARbE2/466+/fguxWo+cGjQdeuihqy2xxBJ1NuYLIEGKSJsCZD5xyV1zS3riQw89dKbd6JozVQ2xa+Xuu+8eyqZmY+gaFK+gAU9jFPRwx3jPPfcc544vKIMjaaaIhSVdivQiiLBGwpx3mnMOWJovfffdd+9Xs4dY8brMDRWauLeqDVGz5PDaa6/dHnRS1RrYeEy+SCktAQJF6SsWTGX3oyrtEJNIgVaFPAAWLwu7ljNWwjamCAFJG0JTiFXYHGljqE8G5aE019ogFBWQFNgY6y6olaqVXpgL7vuQQw5ZBadbOSXodFAjNavsW1TmiMB8f/LJJ89ovhtjnsKg2D+Cn/fZZ5/lJAxUNaSCsOmpUvH666/fWY2TmxTaYMsuu2zJoJ6FAJHeWIxIge+88859EGqQZCzJwf6NuDEKNxxwwAEr2gfP/EaVTKo22E59BPNSasweKiJGFjrPxvZujoKaWd17773HkzImaZnDYtVVV2317LPPXpG24VWeUM8dTB14YnWQCTocb7zxxoPVBjPr90uCJDyN+VXF8rA1K4Ik7hWVmO9FG8n6/XlDpC4zghrI1wSk+pGWw6ZncsqxrzQGtKBovM6mLccep5P/+uuvP4B7iVN3ePjue6655pq9qQE3cODAVe0iYNNXq1Roi8wCxg8ZMAc61SE/5pY8T2x63HeaoF1J1LvsssvvzXU0H/yO70rS7KooaN0jnWHiYE60llgX/P/TTz99SR57xB6eCCBSh8NIUPPUuXPn1tUkCeowYB9Qob2WDvvfIcM+JwwR7DzgNAu7MaHTh4brLNAsDhALFjynPcZ5iliq3H7cPUoFd1si3nzzzQPHjBlzdJcuXf6vLd3/pFO+J4uUWgTsgXH++edvD7npfrmf/v37Lym1FdCYir+nbf/IXPIZpD0OXJkKeOWwyHLNvCHJSqXvJX0pZxiTB9VfbI56VrBmNIfE6UrqjCPBNdZYY27sbMxnHuPIClskVjn65QgfjQqdMKg7GKU1KdVcaVq9FiAZTui8CiRI3XnyyScvzHIYSCq0c8ecoibz06gP+n8E7G4yqosr/UuSL44g/j1gwIBSYVrNC4sdaSlOOg6CPoPd1F7zwAMPXKkaCJDxcW+qcmztc9ojSi/Ny3EoErzjjjsGx60NOx7G2Fj71K5tVceuaEXoImB7jtCQXYs1rwedJ6zhWob1PN3uLPb27duX5oFxZzkIpB64JoUvv/xyIoR45ZVX7sFzrFQhV0jPbiAkf/o6UMVEm5BnrfHqdy4Bbr755gskMQ+EESAHhCRikWq1EKCkGmrbUR1aB4aeE/P3xhtvjOHe8twX0rhYFyNGjNgmSiWWdx5AgtKCeG5Z1mla6Dv4viZDfoIVYVdeeeVWeL2ySEFFQ5vz0ksv7Se1NU+IKCZMmDCqHK+fPaGD1GlSraQKFpXPrJQvAY/i2muvPY/7jNwNHUaAqIdS+dM+52qXAC2xMU8uAQI5DPMkQPeQPeOMM7pHkSCQxLXeeuu1gbArIQ1CfthpIWq1BKh5yS8IIkJOGIJZufGkHr+iYcnPLoSikPf96AQVGYwcObK3xp43CdqkfxLzt9xyywVdqTZMatA846m08XDl2ADZPEhQHK5cU46VarEBigCZE4U2yVwgFbgoAhQk0VnNJmxdiHwwS1CIlAIh1jaXN2QjPfzwwzuLoJss9MC7du06HzE+TGaa8kBFQJsVyYmJLzrYkgVGH4c8pMAwlZDfjxo1qq+ab+fhKbb9aeebb75mxLDhfJA0n8TTL48s2TFa7ByMhLEgGUOQaZxlup56ytpYyWrwAguS7BqLAO0+U6/sqIPe2nP32muvZfk8zyZvdVgqNtWv0QJYY0Xvv0aHTp5NNtlk/qOOOmodJrdStoYgFY0NN3z48K0rcfpoYTEHVjXKG5aMcEbI3pQF1j4EqA4+bty4kzTmNI4LZXWQ7UF8pTU17LvvvstzzaTxaFyLQ+Thhx8+a/XVV2+tOEA20EorrdQS6cXNvGksVAMBWhKkuHGcxMWzUfwdHmJ9Pi8SVOwr9mJU7kpoXlUDy/I0PWFy85rYNJD0iXEayawSLndIsG3bts2GDh3apdwA2ChATJKQpPqUIwlySDz44IOn6zuRCLLYrKQGE3+mRY9aDSGmKeeu65x22mmbch2uoXVFS0VJLWnWQ1GoFgJ05+TII49cM+7g15rZfvvtO+S1TxVuQ1SAmj/lbaqpethAWXkBi5SKXIj8DjvssNXJo6yU4VUku9pqq7UuepNaz/aJJ57YNW6xQ87uIYAtTU24gcI6spIFY2LuP/jgg8fatWtXKu8m4iLoXIHBghw9QQ6fRx999BwOL7z1jJsf8lw/+uijJxsjFzgMIsBKO0HCwNwoK4k8dGkIYQKAyGm77bZbLOtzt1AesxodVWrvVSU0uUiCVp0qSiLUBuSBoIJXwu7nglOV+2bxVYIENa+DBw9eK4wE7eKHiDiU/vOf/3wqSStPaVWEgKqq+bcZEhAjwcGKG7SYPHnyN6Rv8R6FKUGi2kRIFLw/jS2xaGCSwJlQyTCYOGgf8CxkK47aCzakDcmR62exY+u5ePIzkJhNJy2kDVS3IiLSrTfrhBNO2DBOIioK2qxbb731wjiDdL9xizYLFGZA9Q/sbG4Ii7W9IKFgT3NV2yyqbhwk0S233HKlXOsgKQAvM+uBAht4Svn3Yost9qfOYPosOcCV1CKSQAcIjj+XYLTuVUquiHmOAmtDhISzg/mLssXZrCgV+Egjacs2TeodWlc1ZS9VFZBUJBnlKQnysIlvOvnkkzeW2N9YUMDusGHDtixSCpT0h+eZe3WDu7UJSSVD6qoUgeiAgyDUhwWjuyTBpGl9ej+SHwdJEd7KrIDQGBMZMQrT0XhtiiTpokUc+FnQo0ePUiPyKHuxtLaTTjppo6RrVyYnDjESAviOStjcawosem1QvFR5kqBUOIqcBhFBpYFKwSKjUgyLQml4WRZtGHTCE2ZAqIg8pYLUGsjv3XfffUDSYp5jiII8gTwTSUhWKpe0qqIPboYLkh8/5Bbb75GNK6z6TqUgFV717KyhX+scL7bUyUqNKwg2FZFsnjjtSARJYVft07BQKJEfUjxFIZQH7RECTa7SmfKw5+gau++++1J55fiWC20CCmcWsQl0zyorJKlTpy/kgeSkQraNEZOpMSJ9XnbZZbvJNpREApTqu9NOOy2OPZX1glfY3eAqi1XJ8liay6eeeuqiVVZZpZUCtKViMnbG/f777z9axOGXBRxIHBqMh7Ex1qhSVCL0IUOGrK3vc9V4kSIHLJ5+a6/1iIAmFwNtuWqZ1Gh6c/CVSTZXJcBJCAlSjeOf//znw3mrQSKXxx9//K9sOCuB6JBBAmV+gxwOlYLdNGyUF154YbQagWcB2SnYV3lVlkUUNO95mVu06V966aXrZbO06p4OPoLVk6qQlQJrhvHjbJIkGFURyToxCZWyB7meKzY/VVYvJxRrjoMmd7/99iuRYJYFKk8VPQXixPrGgO7xueeeu6pconchAqQenb13bUYyMOi90Vh2M8WDadyyV+6xxx5L29p5cZA5IUiyX2ihhZrjaOFeeT344INXiZO2o0JvwiAHm8jP2rrcCjAQCocxefFFOsCyQuvmp59++gyPu5wjYTY7SeLcF4HyNtKCtFdCkyT5eqSETp82bdrMde655/bSiZmEDJVrDIFWI/kJLCCkAgrI5pkVE0eASJ5xZFAEJGXo2jQRIiOA8Io8KvCosVRYWhVVa1DteOUHGyn5zIwhyAyg6s5Rr3aekGJ1sLmkoTGRoVNt0p+F3V9k56icV5j2ZL34dn5ldvEOjzKhCeSE4UHFnZxsMk5yvL7EtNWC4ZXFxb2lrYwchjgCJBhbHdOKIDp3Q7nVrrE9UtK+zKURCR2gSQvbUqgBry0SOa9vv/322CRzA3nyfkJaNCCXLCA/wj9UqCFNGmFjQWosoUhZn1MYaQaFZJWDivUFbiyox+l555237dChQx+gIXtdXR39IP7QYHrmzJnT0Zixa/Xr12+d8ePH/4B6RDP3aoUqmYwbN25Yr169TmSc3Af3l3XM+vxjjz123pZbbnkcUsn06dNLhwlNuznVJ06c+FuWJt1pMG3atF9atWpVKlgKXn/99TsmTZr0Qr9+/S7g/xmP+iE3Rl9kfT/PwG1WD2ndeuutg5GI6Ons3veMGTOmtWjRotUFF1ww+vnnn5/M3/93kP3hrUhC3FurVq0yN0avNOjHyxqaMGHCBVtttdVJIrLGeEYe/4NEbanDkpgkXSAZKg8WQzgfq4U8Q3tKUrHjiSeeOF/3lvX0D3OCKOUN28ztt99+ZF4Spwvb95bvOP300zfDUK6mSApvqSZYe2LawrJh92PVQ4qT5mnmKBIyIeHAUKphHlDVHg4FArC5ZpOvApMnRGioK1ddddWeQYtAAZ21QH4W8pLhPVS5qbS9MgQRIEUM+A4bBqPvwVPK+/OszWgzDADhKXyPvU87lkpD+cdJogF4D2ON+wnbwFp/2PxoslUkYeUJ2UKvvvrqvTgo1R+nHNi8b8AhT5N7/p2H7XeOgjYwr/SDIJCWV36UWVCrLncM9CwWSHDixIm3srCzhMgo+JucXgJWbWkrqdwsbhZ5OdJm2NjItVavDkniNh6uGpHWZujC2hpFikobK2eOKwnFJdJiQVJw0GER9ru4OeS62FgJgCcIPw9ynSMRRXC1XmFCm4ek/06dOtWrRHnafFGd5EGpcFqozCP9adM4YBT2YYPU8Rai3hHQrIh/4GagNBZsbCl9VDg0GRvSXdh6sR7loI0qqSbIycb3kdapsJDGCDTPAoXyDBo0aA1XcxBsSp8ycsKAV5j3UJEIiU9jIvaVz9T6Xm1UaAHahdpUXO72hLUNldImoEOaEFzQaW7VErqIaXHKOxwU2e9uZEJI8JYGbYRqsu1ASNwv1azVQpJ7wW7MpicjB+ImY4FXla9yIUIPOoCp+MJnCTC3GR5JwraqAYwZ5yHRFjzPIFOF1uUCCyzQjDhBPsP8UShX88ehzb9pB2ttwUBhUKjA7FVPgB6hsASFSvzhhx9O0EZJKg0q3ALVY5FFFmkuIrDQoqafrG1nKalQ+bX6bjYJCxg7pQJdg65XbdCGpgWCNmMU8VC53JpY3M0KwfN3Gvrwirkh6nrVDKUKYnaRySJIxcdeh+qqFMo00EFAebBqWxseVQxJUjSbv/766w8ggyPJBhbk5CAmMiz+ykprGOyvvfba/SzhAlRpvl99OIRqkvSiIHVXdk8rzcp5o1L6QQcMhwjOtwMOOGBFXlH3XQJQDGoaYqgGiJxQVXmeQZIZ6iyge6Jr03TnL2oesP81FU3No0KwKjFdu37++ecvOLWTSIJqO4mEJ2dIkBEbtc6SGbGClD2ifqL6iwgKZ0jiTa0WyNv417/+tY+7gYMgydcN4rZQAYE0polqA+RFtIEqRAeRk9YFxR3I1y632k61rAmPGgJko1MYI75O2SQ2JhHlY489NpJbDjuB5SEOsv8oHKQW7Tbq+4J9Dsk2SxUWPgNR6KdWHBtx0PphXQTZNuXk4UCkgk0a7cNC34P0zHfV0uHpUUXQIlVvESGOCOXho/eGvZ2whajeLUh7UTGVNvShWqHxo+IxX2oaNadDnnzalQbZh4GtYs58Je3e50LrU9KkJ0CPzNCihAQVgsKCi1OJba06pEmRKddLY8uTVOB+plptOyJAii4wR1kDzJsSNAcqfRX0/PU8aZdAOFY5OcwquivHmSdAj7JgS8jTtQtnRxIjvE5iXq+55pq9rUrLv20V5rB/W9C/A88g5aesxFBNcAt4zukEqDWA5xpyCysYwnrg7+USPwcva5MqRFEmGA+P1BCB4Z2FBJPatyQN4s2kM99WW221UNIvX3zxxetIcbNtTd94440x/L4aSdAT4P+HJDHak2600UalQhVBdl3NmQ6LOO0iClpraoSet6ZQn3ThejQ9NDQ0lBbrnXfe+XldXd3at9xyy8dUeSGLzlZicUElHap+DBw48LaBAweW/oyKOH369NDSOS1atGhB5c999tnn6PXXX38/PsM1pk+f/mvnzp13vueee67eYYcdDvz2229nktY3ZcqUqpnw/wXezvF7hUpKc889d/sxY8ac9+yzz/6Cd3zq1Kl/eE6ow1QPQj1G7W3ZsuW8zZo1+1NXviSgqkzz5s3rx48ff+4333wz1VYA8vCIRZha6tpQ5Lndeeed/6LTOKxZjYWa4qS17yhMROqUPk+up7p/VUtOtuZGbRbmVCcIaijPiz4sBHAzL67tT+uNVqrWXJJVDWaukR67d+++QDVqBx5NCCIcKuKo+GYSEhRsmEfUv8OaVUnVoTjo2LFjT6iGqWWDI3V06dKlDWl7SU0ETQ1SYekTrVL3QY4PxUs+9NBDZzIH5Yb7SIUm/IVDuxbDqDwqDCvdIVHRZ0I/ahQub5qbqG+lroMOOmhlFnEl69BZcnzyyScv1NQ1ltdPGw51bk4NgVEBC9LQVJMxyu53xBFHrEHGRrkB3iLPiy++eJe2bds2S1tn0WMOhIgC9YTuYmGSCNkgCy644O/VwK1h2XaCO+yww1ZXVZI00mA5gAS1+MkbVoxZY5z+mgt69Kr9Yzn3VouQKovjI0wNFTlhQlFqW1xsaRxkJmEN8r21VqPTo8JQJgbFD5555plLpYK43cokZXFKE6YQ1n1LC476fFqs5ao0aSDCfeSRR4bNN998JbKGqCslDepQoLpLHupcLUK1IcniCOuLzfPQXKm/crmhQurKeMUVVwzgufvCpx6x0CIh8Z7NFrcIZdd55ZVXburYsWNdUIkhW5n4vvvuO5nrpnV4lAMRLiWn+vTps6iS7StBgir+gATCPYTZLpsyVAyD9cECDJp31g39mE855ZRueR0Ueu533333UE+AHokgb+XIkSN7c3InISotcMpTUfJK9REtrLFb3fUqKQnaGDKqiTA27rUSJMicNGWCi4II/4EHHjiNeoVB0rcOCbrW5XU4SuqkMfpuu+3WKazCjIfHHyACpGJJUgK0ixYSZCEHVTBG/ZGEqcZSlSRBNqPCTyi3xY2nSb/LAl0/yUHS1ID5ged76623Hq4iGlEByJQ6k9pa7lzI9KFWoY3ZB8ajhqCFcvnll/dPexprk1PUMizhnNNe30EHurzUnTTQONlwYSpZHpB0SbXiNONrKtBhQ/1CSdwutE7oEMh9l+v00DW4DtXCCT0KK7Lg4fEnyAlCXu3f//73EfLGJd2UOnnVcyHoxNd3AFo18h36Sfo95UK2Tcr1WxLMSyWW3VM2z3LSuGoRWgccMgSlB5kb7FwTHpNXqJRIlGDrSkj5Hk0MUlPxnLL50oau6P2ULWdqgkJPtPj5W5s2bebCQZFW4iwXIl1K7J988skbM9Y8pAXdG/f18ccfP5WkQERTAs8f6Q+pTt5d92DR/5OuSHk0FSvIax74frz+eef8eswBUPvIUaNG9VWFlzQLU0GvX3311WuU0U/aevDee+89vtIkCCSdqep0Oc4RNjYHCMG+BJBz/TnJ88tcQoB0vguTvjRHhAY9+uij52Q5ZJMgL2neYw6EsjnUpCitCqdNT3iMDYoOg05qSYKc4JUkDjljjj/++A3C7FVJIGP/eeedty2bNC6MqKlB6ieHJwQUlerGXHP/eeZFK+CewzTouz08EkHtF8nbtFJSUoi8lI8bF4Fv7YI333zzQH1PWuItB1LdrTqcZhNB9NzH0ksvXU8KHs6WSpJ4NYCDZNiwYVvGHXQE2iP95T1HeoY6iLwU6JEJksjIX508efI3ab1zcp6gBu+zzz7LJYnDUqI65EviumyQlQyVkcR2xhlndNfEJdlEmq+FF164ObnSc5rqa+83zJYqe+AyyyzTgsZGec+RWmueffbZW9A32Nv/agQsDPenmpCVgBRuopi7JKlINiUKT7TS8fLyEMZBAbS8j++mkbk2dBj07Mh0+Oyzz17gs1nnrFah+6XcF9JXEPnY8vbcpwLo84IOL1V9TiO9ezQCwsqACyqj1JhAraN0EapoWilQNrCffvrps4MPPngVRfzHwarDVPCwzdIrpRLre9jY6iIWVVuQZ4maj7Qrr++cov6KeCh/xrMNIh4dbOSMf/3112/kfUBoDEOHDu1ie814VCnsIqGM+xJLLFH6wTPGqx222y+30mBBQWZZCFAGbsobMe40EfmSGHjFmfLNN9+8lbfaFAU1Kec9pFNp/GEVZfRM99hjj6Ul/VaKsBsLWhM8Z9oTBOWCW1LkMMx7rApnYs7VYKlaCuF6BEAPZ7nllmtBVdygBTF48OC1Nt5447ZEsusSag+ZxCaVJ5DCSCnKkqak4p/UY+P0TxtnZ++VZHn1hc1bgoiCSKx///5Lal7DSFDOngMPPHClSqvvlQbEg+T1xRdfvEIJK+YmiHj0DNdcc825y63v50LpmkiVSSR1j0aG7XD/r3/963keqIy3YaoTD1bNXIQ0klQ5kBRG5zXGmiWnVVIgEkLYJomDyijhPaT5UaXtbCJBCrzSjInxhnm2LWnnVdqpGiG186abbjqE+SCo2QXrh7Xaq1evheShzaJJhEEH4f33339q2Bg8qgSyE2244YbzkSrGQw1r8qw+GXrAn3/++Ut4JocPH761yI/Xogt8ynaDmk54igJd02xIiB3ivO22245ACsxaj4975bOEmZBlUoQhPQoif54JZbWiSJCDTs9JzdDTZtRUM3QgkMLGXAT19gAKR/nHP/5xuXUw5QEF3JPyhgTKgeQdH1UMSQx4FqPIz4UbTEuMmXJYgQilKNVYJLvJJpuU1PUsgasi8rXXXnsejTkLrPmA6sKMp5LOBu6de2Hjb7PNNgvHSbQiQbJMKi21FgURD8UG1NYyiHi03jEdcIBnMaEkMU0o7zwu1tSjESGS2mCDDeYlPxRSS6MKqJS6VUHxjl500UU7F31bCvClpHs5BIgEtOyyy7awoS5ZIELu1KlT/brrrttG5JpmPsuBnCMY9Gn+JBIMOoD4nUjwmGOOWY/vrXXHiOaZGE/uPcgco4Nqp512WlxaTp7PR9eiLQNRCr7XR5VDJyRSQ1ZbmsAGtOoUsWecxly7KLWY05Vrn3POOT0ZR9YUL0ro53FS2zgzAmsr7XVVWBCxbF27dp1Pyy+u+g3qMMUXKl39Jk+w/iAezBlBkp9MFTjxlOmRN+kr0F4VX4rSfjxyghYKBvQ0hUaTqAAu8JbmNOzfoROdXq0s/nK8eXgD8xifDblYfvnlWyhtL610nRVWokEVVPhSVPUbbVTKRJVzkDQWJG3rXoOIR2tdHQGzHpZRkABAxR2f8VED0KLYYost2svBkdcilvTz7rvvPkANPyoyy86G1MZPHotEqs4FF1ywg5LO096D7Ed5qiwinM6dO7fG1sSYGkPCQhqkQVScXVDPggyZcrWBSkLkR6of3QCDnFn8Dm8wYUCMrQjHjw4e0ukqFQ3hUSZEgHjM8jz57aLEU8swrd3JgsVSjvpJKhvXHjNmzNHcQ9ZYvG+//fYdjTMvSEJFHaWaNU4KdbKrBEmont33338/Cbsk9xU111oP11xzzd6yq1bSmZMWIrLnn3/+6nbt2v1+wLrQc+D6RdwP10SipNCsDhKv/tYAVBqIOnF33nnnEDZMuaejFtg777xzn5wLNg2IrBIaEPFDcrimKWvojJodoca/9957D2Yp9MnpjScVhwDjyTNswUq52223XakJed6exzi1jDlBCpW3Oyg2zj2kLrnkkl113bxtZXlAPZap3qLGRmHpbgA7cVHzLocKJgcVz/CoEUgioEcCC7OcZHBJN6+99trtkJ8rcXBCKmAY4DHmd9ddd93+Uo+zQCqHin2mJXFtcHkQ805ZggRVdGGzzTZrJ3U4DyJIAknFGOdXWWWVVlFzrQ3MmNEMypWsi4JbISeI1BUpgHmkqDm3vVwoPJGnGcWjApBqSpvEW2655TC7YNMWG5D0x6nM0O2itMUDWDRu9oYi9+PIh43p2g5VqADPqyqfpAlvsH2E49TEcqB723TTTUskKKQZa1boUIDk33rrrXujatPZkCBKuD/00ENnlmNeyBuqwjN+/PjhSH8yg7iQRPjRRx89yWfylmQlUVJmX2Pwqm8NQg8NSQpbyksvvXQ9XlUtXKXFRW1U/Y3FxqZBsuQEZhGqzhqkZxehsjH4nTalSt8DwlNwouBBxsBtp9ZVd/T/5F9mOe11jzfccMNBfE9RhmyRYPfu3Rf48ccfP5YkUwkStHNPrizeyiiVXxIUz2TChAmjRIJF2NGSgnvg+wk0lvYSRDoQEiRPpg/rLq1WkASahzPPPHNz5jFJaTWPKoW7iNgckBISg10MYXm32sCTJk0azy2yeWTXg8TkaQ1aWFLR6NVqJUeptLo2fYFXW2211muttdafQlbk/aNgaRZvqxbzU089dRG5vWkLJKSBnWvCMtSrNm8JJQiKVeNvqMRIUCL8sKBp4Yknnjhf12wsEtQcQWyMK0hjkOYBMTHesDVbDrh/ivJiKy3ywPRoJEjNhHAeeOCB0+66665jtPiQWvixp6pIilQwqZFIZZAVGy2KlESAUoOt9BW2SJVnGQS8rVkWtzbKFVdcMUAJ80VCEsxhhx22OuOtVKwgEIHhOCKPmftUEdUo0E6AMmBFEUsUFKuqdRIURqUq32gNd99991A3QD8PsA9Ys5RCCyNhjyYA93TFUXL++edv70qEltxEgFKv2GBx9qMwAkTttd8lz5+IV5vWAlKJW+Q2hU/2SMgH4uSVzAiuWa5Ko1JhUR5ukSCFOxm38nrj7iEPaN6xzw4ZMmRtzB9BNlZB64H3UUig0iSo8UrDcCFC5LlRiSVu3WWFDnsaKFVDgWCPAqFqMVYqY7NSPAE1RItIITQffvjhBBaFqmAQnkI7wiiHiozJQfa3MDUOsqJRkMJgrARDOAtkGWRXS2ILwr5EfrS9dhTkOZXar7QriyBpxSUWMlp0v5VQh4H9HswHIpcwYz7qJfOCmUC23ayxl2lg7W3Y9tzxyXFD/5OHH374rKLIWSYEFdP1To85CEgANpAWSQCCIxBViznIBqgyUWGbWqonKgvTySZjYaF2c12XyHQdahfyftcYjgTgbm4rpVLAlHFvvfXWC/OqH/KWqQ9IZRtaSLrXTrvY8VKSBZOkKKakK7JyTjjhhA2Lkl6CwHyqmg7PUks67H7lHCHsQ82WiiRsHZBqDxplq6RniyTpNASbFFqLijxIuyY8mgDYrFY9RlWlkjQxZkhYSHIsDE5qNgtOEBaYQhG0iGwdv7fffnssiez22opJDJPkSOCXEVokqJg7bISy1VjbJeMk5CfqMTDu9u3bl7zOUQtcUh21FFH9Cf7mlR+q62hToVZTvl7XCpMG7Zwi3YoEK+EhtoT74osvXmvnJ2gOpNbz7FVH0j108oKkPzJqmLuggGd+z/yhgSSR8rNAz4GA9rxSOT1qGMokscD2p8IH2jhIZJ988skzdtHZRUrVGAKiuY5Uba4RFdKizz/++ON/Jc+Yz9n4tXXWWWcevk8kSpkoSlVZtVM5yfY1KFWMzb7CCiu0hDjJKCDyn+vxyk+YCmgN8IyX96qKdphd0DZsP+uss3pIlStqU7vQ9zz77LNXcCApXjCItPU75oy5+c9//vMp18vTQ8zhgbeVBlZ8T5DXV79Ta4IiDgwkZELDKKXFGsozW8ijxiHvYZRqwuKlhwcxhhAeGwVJif/X7Ut6Q0pTYdEo1UqqM/UH5bVVOAxFCHDAsKEJjlZmiq2KHAad7rov7EpWoguCVGz7qve5GxJylq0tDNrUI0aM2EbXKSKcI+xe9HukeRFPWFktgZAa21Ih8OIpILX8sssu280ejhYaE8+XnOe0wftJoHGccsop3cLG4eGRGFRxvuOOOwZLFZUnTZKjbH9xxnUFEZ966qmb8OXy2kqK23PPPZdhU6y00kotRTgiFkht1113XYITnVdUZl7dPifaYBS4ZLNkqTxtiVCEzhwwprB+tUBjPffcc3sRfmLV1EpA83v11VfvpY0fdMhZiQgiwg7M+MJaKySBPPXMNzZUJGNX+tOBiQlC3fnytkWq0CxB+dtvv30HG9/q4ZEKru3QbnIRDdLRxIkTb1XntqjNosX59NNPX0K1EzUpglDZqFRGxqlgvwecdNJJG5GuF3RtPNb8nU0lexOvxMrdc889x6mYZpJNHCZdIZWysWnKowmMcjgIjVGqym0kj3Qclq6o33NYYIvj/rOo7tZhxaGkw8uF1HNS0fiuvGv8yYaMGUXPKmvRDo8qgjZ2Y8UwSQ21gbc4HUaPHr2v7DhJ7UiSyAghYYqDbHg2PkySlDYMG5yNo1dJnfZ6WvRIi+VKgUD3RgkuipCirlspygWkI+kWdZBrVEodtlKnsi9AnCOHArM0ZNdBlsYux3txcG277baLhD1TPRO89jhh3DTLcmFJWJ0Dg9aWR40gTMJwkSQbIC9YG5uKGIA0agwLFQJjEyA9WkeIsgIsRB5hBMvv2XwQ8corr1yqnKK4RsI+kML4zjj1PA6WEHAQKRsjjFgUj8lYrrrqqj0tkVYCul8CoEeNGtU3TCpziZxMIGsCSDpWJMew79DBTWUdVdxOs2aSQKmbqqMYV6TDowbAJuLkRIqAcPhBfeR3btaDVf+KBnF/2OkIrrYnuRLf4xa3VB+qrARJUiIVnDCqJBK1CURO2H3kOZZ3mli0vCQwpXZxPWyVyssN8zAq1IPnhXOi0j1HrDo7cuTI3sx1WPknETZYY4015tYzDAtQF+Q5R41WvKELSWLYBvlcOSXcgqCxol1EEb1HjYAwEfolHHnkkWsGlQXCWM3vcSbwPspK2VtjkYctxjwhgr700kv7WYlQalgYEUrNwl4EkbsEIgKk+grXSqKOSeKR91hhNvRBzosABd0Xz4EMCxFLlNdVZPjMM89catXUoqEKPnwPYTqMNSw8xZIHxVhthaGgZyBzhhxRUaE3BK3n3cbBStUcSBTvlT3ZowaBOgh5EZvnboygcA2Lnj17LkgHLZcMoxZ7OQhS0ceNG3cSG1z5xFHEI5VWpdHt9bSRVNkmCQFKUtH9SwI8/fTTN8ubAIFIkPhCea1BmEpsUWkStIQrD7yIMAiy13Xr1m1+NA4RoT3Q9G/KqTHn3Ld771rPvXv3LrVwyBuScDl89dyTzL9HlUIkMGjQoDXkMY1aNFI5rX0Mb94ee+yxNIUQrB1EvTyKiIiX+i0gleIsUCweCxW119rhGDs/Rx999LpKpRO0iBWjlpQAmatKEaAlQcrX40DQd4d5Hm0gurzajeEcQSom00WSaxDsgbTXXnsty7PiGeq5If2RgWLjNV3Y3h5h2kBWyDSCPZYKSFZ69ahBaNMfe+yx6ydV+ywgF3czEbt39tlnbzF06NAuYYszTyj3WJsHCYIQFUt8QeEy7hg0FyK+pATIppBzQkRvszOybra4Q0g2TaQlpeSFSSKSipgrsmm4djnxd2lh7YKHHnroalGSoNIjQf/+/ZeUJCkbnnqyBFXh0f1ThID7S/IMk0LCASFQ6pvinR41DtnBlKqVdcEoINWNsYIMb7755oG86sRM6mlOC65rq9GgnmPvO+6440oOCUlP8gjjJbXebI2LYGcb3hAFbWx6+zJebUrIn8+VK2nJyygJSK/umKilCAlDAGHzK3tg27Ztm1G7McuBVw5YG7LfDR48eK0oErRSYt++fUtNogDSH46PII1ClcU5/PK+N+0L0vjUG9qHuzQBiACVUpaVAC1kdHZDSCivTiMkKnEwdUURocJRLAhTUAcz3SPkxHuCpCbdT9h88HuRH4VKpepzLYgXKcFtwB6UBpd1vtXCcv31158X7ymhHrQYiJtXPW+eAU4EFShIGk9ZLnT48KpSUVGkLZLZfffdl4Lk5fwJemaSxshPtgU0yoUOIWySOui85NdEoA3B4sr71ASQhBvlT/K8iEe19OxrXlB8nw1wJq2O0lNIvNQKpHy7lUSkKkIOVoWW+uOGZ0iSsbGE+++//wrcO9+hz8URHe9FxVPhBBL7+TebmTHjaeRVP1J5s8AePKQVqgBFpUjQVt+hCbmK4oap71qjSoEMCv9RoQraITCP5cZfWmhe2CNWMvVoAihCArRg46P2UNiAkASmLC5kIMyYrzCbLAjaXDgP1JnOnuh6L/1bkYwhI1eKII9VdefUoInPKQskCCqBpVeCqPn3gw8+eDr3lDZ9Sh5Q1xNq7X1KK3SlbRsIzvfqAMw7UyIM7oFAOmIScgnSGmT2oBJMHmYHV5vh/3E44TRrit7eP3QRm9MAGc2cOXMushratGmzCOFvzZo1i6yDlwbTpk37pVWrVm3xAJ5++ulPQhYzZswoLaTZs2eTh7vgzJkzZzVv3rwZmDZtWsPTTz/9MxuX9wVBalFDQwMOizTDKW0gvjcJ9F48rbvvvvsBM2bMmNqiRYvWH3300RsDBw68TdfQ+yDUjz76aPr48ePPra+vbzlz5swGvefLL7/8YN999x2d5HtdhJkK3PtQjjPz5s6LnnPQtbkO+bLPP//8mM6dO+/Me2bNmtXQvHnz38uCVQIUnH3sscd+DHv2Qc9Oc8P9XXzxxf0PPPDA6xl7ixYtSpV0ysGMGTN+4zrvvPPOuA033HCHyZMnlwqcJl0/HjUAnWjDhg3bEkktTlVLA6k6FAAlJksVMnRi01Qo6HpU02DqXCMzqiVNuO20yvaWBTY8JAxR9fg0d9qEZGgEeb4FGeltSXz9Litk73Tbc5ItQyc5fvg314/KxgDY18j+UZ51lgIFWWDtqXq+SaQtPT9iOi+//PL+fHdeqq+cVxTcwGQTFG/o0cSgBZSXLUiLCA8wU2XDFkjR4vuw16jhEAQsL7IbL/a/k7dkj6H23YUXXrjjUkst9YfCpWzwIgpQqviomhfFGcD1Pvc1TwSVfaJh0d/+9rft8Lq7RKQ+KlGxgiJ0QjxwWCWJCc0LSvfjO/HCa66iHGUar4raosXkMR6R6BtvvDGGNcb3pDVPeNQQFD5im+2UCxWcpMw9HlibekZf3zBbjaRGyBDVE0KT5EJIix0XkiUxbdQFrIbpZh4rHRpBFo7akdq5UeUaDheFnkS1iQQ2/m711VdvTciHPKDlrockUNAy38tzpeEU44oL8MaJkldvXx3+2HgV2xl34Hk0IRCrFxRHpfizpCqyFhINxJkeOQqAsjPCriUpUH08JDlip1IYhRtfR3gNDdoZuzazhVSYKImiWiAHRVRQM/fKD+EwIhdJUUGqq+b0lltuOYz7jCpxJsJB+lHwcREVlINg1wRlwOKyLawzh8ILXDNpDKcFn9GaJcWNij5R5OvRBKENx4mHXeXGG288mNOYaieuZyxJtQ4+89xzz13FdRXqQG+OoKwMC8XPDR8+fGumWfYtUt14nyQFxXq5Kjulj8iVJZSF+1B8nFCu3a0IyJ4VJO0Q+kIIyHXXXbc/z8OSHoDw4p6HlbhRh2UqCDsQ9PfFF1+8zqqWSQ/AcmBtghDwiiuuWKrULSePC3m9wcUXX7yLilkkNeXYdDnywLVWizCneFQ5gqQOFgLd2JA4LBkq+yNI4tDiI46NW9aioreHJbEgSLpTy0kRIKdy2GfDMiQAifN0oiOC36qoSqFrTPuOxmBBzB/FT8l4GDBgwFJBc5RWIhdk38IBJekqLCxJBIAqSMtS1dRLSizlwpKtSFDSaxAJWijTJc4porUL8bG+qYjEdZpiuItHDqCW3v3333+q+nEItlqyiiXwN/rHQjAiQMgoCQFyDTqrWQkQlSzus3GgbwWeRnmaBXmTi1aRIRXbXc5+/4477tiR6sZxjZXyhGIZXS+yhciAtgFIV5I48xxHGESC2DFpM6kKOFF2OT1D1inXDSNBkR/FL3QYeOLzCESQ15GKKngd5dSwUG6xMi0IawBkTsi4HrboZa9CSuEzsgFCHlkIUCqVuxEY/1FHHbWOCqQKSb29aaBruiCNjjFgm7PzwViDsmjygqR3rnfaaadtyriiSEXPjybxerZ5V1qJgsiKkme0HoXkopwjupc777xzCNd1bcYicbzdquase/TwCEVU3BlVPog5k6oEiKCnrBEnq9RPbeww1ZnFSlVmvIA2do5eIFyzHDuUSmTZDUGWCi0zKY4QZi/MIhkqfMLaklBtiVnj+xS75krRlSQWzQOB6jx0nlHYver5EbDMmIsk6CCoeg2qKhW4md8wO531yCssyDp0UOMx56ioaqW99x5NAJyyqoBswSZnkxDPxUJ+5JFHhvF3Tlg+Q+csd4GL1GRfUgN0GzuYl/QjqMGRvS6Br4yXfGFKeuX1mLje+PHjh7uN35H03JqFlYbCZGirGXe/kqwowlDpcVp1liIOcUU1VP2GNUSjJnt4cs9qMuXDXDzKgpt7akHhygUXXPBPVUpoak6cnyvR4b3lb3gfFQMIJkyYMAqyKEf6C4NiD4NsRTh/IC21zUziMEGaYOw0BSKeTJkVAt+jn8YgERfqr8Er9rCBAweuGqUSaw54tsp9TuKFzgvSHKi4owIJIEhylU2PEmBUcuGAYxzq4ZLkeXp4pIJUk7jqHgq8JYiVmC88tdYOo5MZtRQ1tVz1NwlstWurimL7snYn/Vtpbdp8CtWgr4r9PmVVVFK9jYJCiKwZgt9R+CFJrT6rehKgLptlpe5P34NaS8aGvLdBKrElRg4n9Qn2Dg+PwsHiCzqZo2xq9m/kpxKCYQNVKwEF02J3UmqWCDnIXmSlVf1dfUEqKR1FgXsKquD9+uuv3/nyyy/fSJOpNAvCxt9h58WkIJW+Us9I38P4UYnDnCPuOsxi0/XwKAQ2ml+nMuEOqMhPPvnkhZz2eeV5JoGIAg8hcXjctEhNr0gRSD6ErvCqidHfRZaQIIU0KyUZuZDTBzujlfZQdbGLjRkz5mj7UIOkIqVKhqmLumf6wej73crgRUKmC1oDLLzwws05jLxH16MmIc8pjbLxINuNI+ml6Coluj4xjEyiVCaRGul2EIcd2wUXXLDD4Ycf3tnazkQM2qBF2C+DECbpAQiZyj9dunRpowUiZ4FLcG6vFRCmNupeySenWAXfVfRzspA3m0wj7H320PLwqCnIjkMZoj333HMZus25hRpQK4vIT5Xq+/XXX7+x1VZbLaTeE9r411xzzd5WynE9yfQfsZsPEmH8lciesAHoAnFwNAanlJitsgLCgr+VlidAjHTbI0g7ilgsgarJVmOQIPnnpA1GEbaHR+EIs7PIHhNlhwmSNDbZZJP5qX5CuEaY5FOulKXPo/4yQXJyADYV30sIhbuxLRHaStFCniqgSDrsXr/55pu3unbtOh99QuQcEBSQbZ0FYXbaa6+9dj96CROTyfgJYOdQsFKuCwhfoUuU55IkWO5zSQr7XEiHK3yRe3gEwRKYWwDUQlVJgrx3Us1U1l1gw1J9mZzZV1555aaggFxJiEk3jgUER96x0tb4PsiA90TZtlSNhffhSVUwLuOHuPl9VklQTqCgz+MJZQ4I1aFghHquCGol4Kq4biAxqj7vOeWUU7pREcVVMRkDtlhlzkQVJ5BKTAtLXaeSJCiVWO0Gwkjew6MwQFDk3LI58aayKPk39j02qtvYx8YThhGi+3vZDIkdxGZIHq2VAiAMbHBpiAdC0aQoR5bgaFulJAwiSPoCcw19nrnIQoDcixufSOI+9wlJYW+DtGSnFHSwuFK2vKQ2+JdK1kiMcphYwrIHiRw5zAOEbr/Lhc3EgFDVbD7NcygXmrexY8eeoHqUPvTFo1CIxEhji1vABBmzkVDV7IYSbEXloI0cpkLTHAfVjeBpV4pJ0vQHAtS1RWDjxo07KYlhX5KH8mv1eQg6KQEGOXsogYVti+o6UYULoiQdN3yH4hLMe1CD9CTSGhInFWt4XkmyKZTK2Bge4ttvv/1ISDBMavXwyAVSs8joCDLKg7DfIyng9MDhseGGG87nqspx+ZpBuaHk22LApy6hJUM2YVgKWpAESGpeOQRI1kQYAdoiry45UL2G+n2kFrrzEVXUVOB5QJg2pZBwFRwzHEC6p7RhOpKyVXeR7wt7PtapQr4131luw/g00HdREZs14tVhj0KgunJ4HMnciNtUqkgSFJzL58nFpSSWzclNEsCqgg12QxIfhlSGl5a4PLuBlJZmswtcFfiee+45LokKLAnz5JNP3tiqwMQ1ugQYpN4CkvcJtRk0aNAa9kFxP2GNjYJUUFcq4/7dfiHlEBG2UlRaPOYKq4mKv9PzIOC6sUiQ2EfCZESEHh65QaoZmRtJ1b0gFTVIRXrooYfOJKSDwbokqHL3QYuaTeeqjNi7aLq0yy67/EXZGgIkiEqo75DkhPqZRALU2FXMVZ9fYIEFmunzEKk9HEg/I5i6X79+nXi1xKXagUmrE9ugcoCkR1MqW25LtRvzsMdB4twPNj4VF4jy/ms+zj///O2Zj0qqw/quJZdcstRMK8lh6uGRGDrhaTZebupakHRIFRkNJu3ilUc5SE2DEOmEJpshm9p+D2okNjyKIoSp70DFGrh/vMgqLcUrDZxctQ0SphbdyiuvXLKjBUl7SRA0F5gQSA9DRdX3FlWAQc4GJEFKVckLHTQuZZXwSkkwxqawnjRqbRao6AWFNjwBeuQOkQsZFOUSoCAvJOXstWht7xK8n9iyKKbADwVa+V2Utw9pysb3CXyO/hsU3FQhV5vj+8ILL4y241KBA7d95JVXXrkH15TkidTDe5AssenxHXiF7QOwoUJJyJ1xWakQqZHxU32GeUCq1FiLqNune5azBOmK3yHBxtkm9WyYH8gSD7sOkCzElhRqI6C5TzLPHh6JIfuU7Ex5qDdS0wibseodm50YL9dbKdUST7Di2gQ3rlCqplRoC9d+pk1LUDBB0kGb7sMPP5wgNT3OYWPJPE1ohkvc3CPSKbUG3TEVkSmjsCL7XR988MFjqiCTFC75PPbYYyOLJkGtDZXC8gTokTu0mekoJxtP1nQondgEOxOrxrWRGiBD9STRta0aJZVMqk4UwSgdTNJUlIdQG4aqIxAOdkle9ZN0MtN6IRm/W1KfjAw8w3IoWCQJYUkDBXjbA41wHO6bHOik9x0HisZqzeRhn3TnBIfPiy++eC0OsbTPwMMjMUQmhJ9oEdqmSUk3qDbcGmusUVJ/ZUBXpemg+DUg9Ywy7xCHCBA1mpL9Bx100Mq8qtKLIDKMkt6iCmi6amkecB04vXv3XhTvsN3cWQ+YJFCLUr0XAiG0yKrfzEk50pSCs4HiLUFcFEEaaK3IUeMLoXoUBgVDAxr+3H333UPtYrUVmKNOeoVo9OzZc0HFkuHBY5PwtyRSAt5XbU4I0d00ZFJQudmNO1T6XViBTRuk7Upn5UJ2R21S0v4uvPDCHRmryE4HShHkJzVX88//Q7pDhw7tIg+qKsUkCYBOAj1fCJ8cYnnd49paJoHu49577z2e8ZdL2B4eiWArOtOKEumF1ySLFmjhdu/efQF9YY8ePdpLTYq7Dp+nZLoIEDKGOIgDdOvjYdcj2JkEerdGXmMByZUxKWDZStNx954Xdt9996XcLJ2oTJRyYAOm8aKrh3Q5JC8CpUWmGl6lsbl6eJSFIHUSLyvqKL1YqU3HZg1Si1n4SIsiQK5FoC0J9gqTidvolgCRYCx5RtXNe+21124npIOAZCbAqng27jAsBtH+Pil0YGA6oOmPDZ1RteWk5oMkUDyizfHlc8To8WzI2dbYJREXTR4KkwHY6my2SpJ7ck0D3Bu2RcivCBOFh0csZONR+ImLdu3aNYOoeKWgAbFrlF5SG0OkPj4jG2D//v2XZKHr70FAbUPSI+pfBm+yQMKkR9sjw1WtafPJmMh2ULHNMHAPSTzAQPMhNdvGUUrq0SGQdvNHISijhfnGq+6Ov7FIQ0TLgcdhwP0gzSW1Cypek88qHrNo8vbwSISk0hFEhxSmGEA5NFCjiXODqNxQG1s+nyZLljhpQs5GUhvIKMgD7b4H0kU6Wn311Vvzav9NvULeD5FIgtpoo43auoSoVD0L66wRkELLUf9cuCmHxAsyv3RKcx9cUGhQpWGlbpEgSGL71bog9Y1x52Wr9PBoVGgh77DDDh3VJ0TFSC0ZQh5qng25EDpDQVM5YPKUqKKACkdbUG1m61TBtgaZu6Wl9N42bdqUCqkmlXrC4DYq+vHHHz/Gtkhv30Z9mAmguUD6x/n13nvvPShpMOx+ZTsm/Y+v8JKfR01CgctuiIUkKnJ58eDajUAwMr+D8LhpGezxJCeV/uJg+/raf9uYRGViEKSsTSjyRpXGISNJlFf+XwUFdH/US2QTp61nKNKECGyxA2x7ZMrY0vgqllrtkEecohL0WUaNV41Je7+aU+JQuScf7uLRJGElKUpoEdfHD7m1umG9h02AF1DpWnEEVy5kt6P+HWlX1vZJHBrFTPkOFSAVcfJ7xamJBFVFJk1Wjas2E7fH3NiFoF4ntQQVfcW8oAKrmkf7zK644ooBOvzKiU/08KhqqNadCza3HB94/0jVYoO4HtSikvAlhaiJkMaDLZOCCowFW6LGw6scOvyd9yn7g6wTSoLJYx1Ezva+9G8q8my++eYLbLPNNgvb3FvGUstSkaToFVdcsSWZMMwxc4Kpgfvl/2W/9OTnMUdAIRq8uoHLbHjCOQ488MCVomxHcnqEOT/SQNIakqkN66Cajcgv6HoiQTUekvret2/fxXi/lQLDxonnG7Ub4rQPvyk5AdxnzP0SMmPv15Ofh4cDVCi6pPFKfjFeUDqoBYXTqIJKljAUERVBxBoC2RxIhlGZDSqmiiRjVThq+okA8YBaFZfv4j7ovaL7syYAFaltakDKc0N09P+e/NKhVBzRo+mCDTF79uy5fvvtN25yNv9Zd91199QdE2c4fPjwC6ZPn/5by5Yt56mrq6tfa621+tsZmT59+q/NmjVrjibdsmXL1N5TxsDn+HzUTDdv3rz+d5cxg509u+QJnjVrVgME2apVq1IzohdeeOGa+vr6VmPGjLn0vPPOe9Fcc7YIYObMmU32oc6a9f+ncU643yLhCbCJAxJxoU3D6+OPP/7jeuutt5d9zx133PESRDhz5syGbt267d2hQ4c19fdp06b9on/X19e3rquraxk3hXV1dZRh53rT497rYtq0aQ18tm3btouTI/v555+/t+eee16h9yENWUIIut+mjDntfvOGJ8A5ENo0vEqdEvhdv379LtD/d+vW7bpevXqt19DQ0NC2bdv5hwwZMjZMOkRKNOT4ew3D77//fgZ1Evv16/c3/h5Gmg0NDVNnzZr1B8bu1KnTop988snTt91229nnnnvuY7/++utsvMSME+JrypKeh4dHI0ClsYIS//fee+9l6azGKwVSXYcG8Wk4KeTMUAofcX68N6yMl2yRW2+99cLcshwXZJ2oJBh2rqKKEXh4eHj8CYSNqOSV602l6CqZHPoZOHDgqiJE8pqJWZMnGM+sArfd7A79P8HK5OMGhaoop9XDw8Oj0aDsibDQElLwCIAmiFnBu7I5ktzP32mcBFEqU4P/5/dqK+lWn0naFc7Dw8PDw8PDw8PDw8PDw8PDw8PDw8PDw8PDw8PDw8PDw8PDw8PDw8PDw8PDw8PDw8PDw8PDw8PDw8PDw8OjaeD/AVeLFIWkd1p+AAAAAElFTkSuQmCC";
const PAGES = [
  { group: "", name: "Dashboard", id: "dashboard", load: loadDashboard },
  { group: "", name: "Memory", id: "memory", load: loadOperational, open: child => openOperationalTab(child || "transcripts"),
    children: [["transcripts", "Transcripts"], ["graph", "Graph"], ["chunks", "Chunks"], ["cache", "Cache"]] },
  { group: "", name: "Queue", id: "queue", load: loadQueue, open: child => { queueState = child || "todo"; loadQueue(); },
    children: [["todo", "To Do"], ["pending", "Pending"], ["done", "Done"]] },
  { group: "Manage", name: "Cost", id: "cost", load: loadCost },
  { group: "Footer", name: "Settings", id: "settings", load: loadConfigure },
  { group: "Manage", name: "Logs", id: "logs", load: loadLogs },
  { group: "Manage", name: "Deploy", id: "deploy", load: loadDeploy },
  { group: "Prepare", name: "Metadata", id: "metadata", load: loadMetadata },
  { group: "Test", name: "Evaluations", id: "evaluations", load: loadEvaluations },
  { group: "Test", name: "Benchmarks", id: "benchmarks", load: loadBenchmarks }
];

// The page eve opens on, its first panel Cost's last five days, more panels joining it as pages land.
// What's New, the releases of the build that deployed this page, newest first, each under its build and when it was made.
const WHATS_NEW = __WHATSNEW__;

// A release pressed is copied whole, its build, when and changes, so it can be pasted into a chat.
const releaseText = release => `Build ${release.build}, ${release.when}\n${release.changes.map(change => "- " + change.replace(/^• /, "")).join("\n")}`;

function whatsNewHtml() {
  return WHATS_NEW.length === 0 ? "<div class=\"item-date\">Nothing listed for this build.</div>"
    : WHATS_NEW.map((release, index) => `<div class="release" data-release="${index}" title="Press to copy"><div class="item-title">Build ${escapeText(release.build)} <span class="copied"></span></div><div class="item-date">${escapeText(release.when)}</div><ul class="item-bullets">${release.changes.map(change => `<li>${escapeText(change.replace(/^• /, ""))}</li>`).join("")}</ul></div>`).join("");
}

function showWhatsNew(element) {
  element.innerHTML = whatsNewHtml();
  element.querySelectorAll(".release").forEach(block => block.onclick = async () => {
    const mark = block.querySelector(".copied");
    try { await navigator.clipboard.writeText(releaseText(WHATS_NEW[Number(block.dataset.release)])); mark.textContent = "Copied"; }
    catch (error) { mark.textContent = "Could not copy"; }
    setTimeout(() => { mark.textContent = ""; }, 1500);
  });
}

function drawWhatsNew() { showWhatsNew($("whatsNew")); }

// The web interface's one table, AG Grid Community: columns sorted and filtered from their headings, sized to its panel, in the one look;
// every table of rows on the web draws through it.
const TABLE_THEME = typeof agGrid === "undefined" ? undefined : agGrid.themeQuartz.withParams({ fontFamily: CHART_FONT.family, fontSize: 12, headerFontSize: 12, rowHeight: 28, headerHeight: 30, spacing: 4, borderColor: "#e3e8ef", headerBackgroundColor: "#f1f3f6", accentColor: "#23446e" });

function dataTable(element, columns, rows, options) {
  if (element.table) { element.table.setGridOption("rowData", rows); return element.table; }
  element.classList.add("data-table");
  element.table = agGrid.createGrid(element, {
    theme: TABLE_THEME,
    columnDefs: columns.map(column => Object.assign({ filter: true, sortable: true, resizable: true }, column)),
    rowData: rows,
    defaultColDef: { flex: 1, minWidth: 80 },
    // Pages as many rows as the table's height holds, so a long read never runs past the fold.
    pagination: true,
    paginationAutoPageSize: true,
    animateRows: false,
    ...(options || {})
  });
  return element.table;
}

// Every dashboard is gridstack.js's grid, its widgets panels with a title and a body, placed where the owner last left them in this browser.
let dashboard = null;

function addWidgets(element, key, widgets) {
  let saved = {};
  try { saved = JSON.parse(localStorage.getItem(key) || "{}"); } catch (error) { saved = {}; }
  const rows = 6;
  const grid = GridStack.init({ column: 12, cellHeight: Math.max(60, Math.floor(element.clientHeight / rows)), margin: 0, float: false }, element);
  grid.removeAll();
  widgets.forEach(widget => {
    const position = saved[widget.id] || widget.position;
    // gridstack writes a widget's content as text, so the widget's markup is set on its content element after it is placed.
    // A widget of cards or pills is locked to its height, so it never shrinks its contents into a scroll.
    const fixed = widget.fixed ? { noResize: true, minH: widget.position.h, maxH: widget.position.h } : {};
    const placed = saved[widget.id] ? { x: position.x, y: position.y } : { autoPosition: true };
    const item = grid.addWidget({ id: widget.id, ...placed, w: position.w, h: widget.fixed ? widget.position.h : position.h, ...fixed });
    const content = item.querySelector(".grid-stack-item-content");
    content.classList.add("panel", "widget");
    content.innerHTML = `<div class="panel-title"><span>${escapeText(widget.title)}</span><span id="${widget.id}Status"></span>${widget.remove ? `<button class="widget-remove" title="Take ${escapeText(widget.title)} off the dashboard">✕</button>` : ""}</div><div class="${widget.body}" id="${widget.id}"></div>`;
    if (widget.remove) content.querySelector(".widget-remove").onclick = () => widget.remove(widget.id);
  });
  grid.off("change");
  grid.on("change", () => {
    const positions = {};
    grid.getGridItems().forEach(item => { const node = item.gridstackNode; positions[node.id] = { x: node.x, y: node.y, w: node.w, h: node.h }; });
    try { localStorage.setItem(key, JSON.stringify(positions)); } catch (error) { }
    widgets.forEach(widget => { const body = $(widget.id); if (body && body.chart) body.chart.resize(); });
  });
  return grid;
}

// Metadata as the desktop drew it. Words: the Sources chart over the words, a page of fifty from get_words with its columns as the desktop's, the
// Word, Tag and Appears in headings sorting it, each row's Exclude, and the Type and Lexicon filters laid open beside it. Locations: GeoNames'
// pill over its places, a line of pills a level, continents, then the countries of the one pressed, then its regions. Exclusions: the excluded
// and the proposed as pills in two drop areas, pressed or dragged across through set_excluded_words.
let metadataTab = "words";

function openMetadataTab(tab) {
  metadataTab = tab;
  $("metadataTabs").querySelectorAll("button").forEach(button => button.classList.toggle("current", button.dataset.tab === tab));
  $("metadataWords").hidden = tab !== "words";
  $("metadataExclusions").hidden = tab !== "exclusions";
  $("metadataLocations").hidden = tab !== "locations";
  loadMetadata();
}

function loadMetadata() {
  if (metadataTab === "words") return loadWords();
  if (metadataTab === "locations") return loadLocations();
  return loadExclusions();
}

let wordsPage = 0, wordsPages = 1, wordsSort = "Word", wordsDescending = false, wordsSourcesDrawn = false;
const wordsTypes = new Set(), wordsLexicons = new Set();
const WORD_TYPES = [["NOUN", "noun"], ["PROPN", "name"], ["VERB", "verb"], ["AUX", "helper verb"], ["ADJ", "adjective"], ["ADV", "adverb"], ["PRON", "pronoun"],
  ["DET", "determiner"], ["ADP", "preposition"], ["CCONJ,SCONJ", "conjunction"], ["PART", "particle"], ["NUM", "number"], ["INTJ", "interjection"], ["X,SYM", "other"]];
const LEXICONS = ["Treebank", "WordNet", "Wiktionary", "Brown"];

// Sources: one widget wherever it is placed, every source a bar, the lexicons' words by part and GeoNames' names by level, stacked on one legend,
// its filter choosing words, locations or both, set per place and kept in this browser.
const SOURCE_KINDS = { all: "all", words: "Words", locations: "Locations" };

function sourcesWidget(id, kind, extra) {
  return Object.assign({ id: id, title: "Sources", about: "What each source holds: the lexicons' words by part and GeoNames' names by level", body: "chart", position: { x: 0, y: 0, w: 12, h: 6 }, sourcesKind: kind }, extra || {});
}

async function drawSources(id, fallback, given) {
  const status = $(id + "Status");
  let kind = fallback;
  try { kind = localStorage.getItem("maas.sources." + id) || fallback; } catch (error) { kind = fallback; }
  if (status && !status.querySelector("select")) {
    status.innerHTML = `<label class="dropdown"><span>Source</span><select class="sources-filter">${Object.entries(SOURCE_KINDS).map(([value, label]) => `<option value="${value}"${value === kind ? " selected" : ""}>${label}</option>`).join("")}</select></label>`;
    status.querySelector("select").onchange = event => { try { localStorage.setItem("maas.sources." + id, event.target.value); } catch (error) { /* kept for this visit */ } drawSources(id, fallback, given); };
  }
  const bars = [];
  if (kind !== "locations") {
    const sources = (given && given.sources) || (await callTool("get_words", { page: 0, sources: true })).sources || [];
    sources.forEach(source => bars.push({ name: source.source, parts: source.parts }));
  }
  if (kind !== "words") {
    const levels = (given && given.levels) || (await callTool("list_locations", {})).levels || [];
    if (levels.length) bars.push({ name: "GeoNames", parts: Object.fromEntries(levels.map(level => [level.level, level.names])) });
  }
  const labels = [...new Set(bars.flatMap(bar => Object.keys(bar.parts)))];
  const totals = label => bars.reduce((sum, bar) => sum + (bar.parts[label] || 0), 0);
  labels.sort((a, b) => totals(b) - totals(a));
  stackedBarChart($(id), bars.map(bar => bar.name), labels.map((label, index) => ({ name: label, color: PART_COLORS[index % PART_COLORS.length],
    values: bars.map(bar => bar.parts[label] || 0) })), value => Math.round(value).toLocaleString(), { horizontal: true });
}

function drawWordsPane() {
  const list = (title, items, chosen) => `<div><div class="pane-title">${title}</div>${items.map(([value, label]) =>
    `<label><input type="checkbox" data-pane="${title}" value="${escapeText(value)}"${chosen.has(value) ? " checked" : ""}>${escapeText(label)}</label>`).join("")}</div>`;
  $("wordsPane").innerHTML = list("Type", WORD_TYPES, wordsTypes) + list("Lexicon", LEXICONS.map(name => [name, name]), wordsLexicons);
  $("wordsPane").querySelectorAll("input").forEach(box => box.onchange = () => {
    const chosen = box.dataset.pane === "Type" ? wordsTypes : wordsLexicons;
    if (box.checked) chosen.add(box.value); else chosen.delete(box.value);
    wordsPage = 0; loadWords();
  });
}

function wordsHeading(title, column) {
  const glyph = wordsSort === column ? (wordsDescending ? " ▼" : " ▲") : "";
  return class { init() { this.element = document.createElement("div"); this.element.className = "header-filter"; this.element.textContent = title + glyph;
    this.element.onclick = () => { if (wordsSort === column) wordsDescending = !wordsDescending; else { wordsSort = column; wordsDescending = false; } wordsPage = 0; loadWords(); }; }
    getGui() { return this.element; } refresh() { return false; } };
}

let wordsDashboard = null;

async function loadWords() {
  if (!wordsDashboard) wordsDashboard = addWidgets($("wordsDashboard"), "maas.words", [sourcesWidget("wordsSources", "words")]);
  if (!$("wordsPane").innerHTML) drawWordsPane();
  $("wordsStatus").textContent = "Reading get_words";
  const args = { search: $("wordsSearch").value.trim(), page: wordsPage, sources: !wordsSourcesDrawn, sort: wordsSort, descending: wordsDescending };
  if (wordsTypes.size) args.parts = [...wordsTypes];
  if (wordsLexicons.size) args.lexicons = [...wordsLexicons];
  try {
    const answer = await callTool("get_words", args);
    wordsPages = answer.pages || 1;
    if (answer.sources) drawSources("wordsSources", "words", { sources: answer.sources });
    const table = $("wordsTable");
    if (table.table) { table.table.destroy(); table.table = null; table.innerHTML = ""; }
    dataTable(table, [
      { field: "word", width: 140, flex: 0, cellClass: "word-cell", tooltipField: "why", headerComponent: wordsHeading("Word", "Word") },
      { field: "tagName", width: 90, flex: 0, headerComponent: wordsHeading("Tag", "Tag") },
      { field: "role", headerName: "In the graph", width: 140, flex: 0, cellClass: "dim" },
      { field: "appearsIn", width: 80, flex: 0, headerTooltip: "How many of the four lexicons hold the word; press to sort by it", headerComponent: wordsHeading("Appears in", "Lexicons") },
      { field: "treebankNames", headerName: "Treebank", width: 100, flex: 0 },
      { field: "wordNetNames", headerName: "WordNet", width: 100, flex: 0 },
      { field: "wiktionaryNames", headerName: "Wiktionary", width: 100, flex: 0 },
      { field: "brownNames", headerName: "Brown", width: 100, flex: 0 },
      { field: "word", headerName: "", flex: 1, cellRenderer: cell => { const button = document.createElement("button"); button.className = "std small";
        button.title = "Put this word on the exclusion list, so it never becomes a node or an edge"; button.innerHTML = '<span class="mdl">&#xE711;</span>Exclude';
        button.onclick = () => setExclusions([cell.value], true, "Excluded from Words"); return button; } }
    ], answer.words || [], { pagination: false, defaultColDef: { sortable: false, filter: false, resizable: true }, rowClassRules: { unused: params => params.data && params.data.used === false } });
    $("wordsStatus").textContent = `Page ${(wordsPage + 1).toLocaleString()} of ${wordsPages.toLocaleString()}: ${(answer.total || 0).toLocaleString()} words`;
    $("wordsPrevious").disabled = wordsPage === 0; $("wordsNext").disabled = wordsPage + 1 >= wordsPages;
    markUpdated($("wordsStatus"));
  } catch (error) { $("wordsStatus").textContent = "get_words failed: " + error.message; }
}

function countPlaces(locations) { return locations.reduce((sum, location) => sum + 1 + countPlaces(location.holds || []), 0); }

function showLocationLevel(places, level) {
  const host = $("locationsTree");
  while (host.children.length > level) host.lastChild.remove();
  if (!places.length) return;
  const line = document.createElement("div");
  line.className = "location-line";
  line.style.marginLeft = level * 16 + "px";
  places.forEach(place => {
    const pill = document.createElement("span");
    const holds = place.holds || [];
    pill.className = "location-pill" + (holds.length ? "" : " leaf");
    pill.textContent = holds.length ? place.name + " ›" : place.name;
    if (holds.length) pill.onclick = () => { line.querySelectorAll(".chosen").forEach(other => other.classList.remove("chosen")); pill.classList.add("chosen"); showLocationLevel(holds, level + 1); };
    line.appendChild(pill);
  });
  host.appendChild(line);
}

let locationsDashboard = null;

async function loadLocations() {
  $("locationsStatus").textContent = "Reading list_locations";
  try {
    const answer = await callTool("list_locations", {});
    const locations = answer.locations || [], levels = answer.levels || [];
    if (!locationsDashboard) locationsDashboard = addWidgets($("locationsDashboard"), "maas.locations.sources", [sourcesWidget("locationsSources", "locations")]);
    drawSources("locationsSources", "locations", { levels: levels });
    $("locationsTree").innerHTML = "";
    const count = countPlaces(locations);
    $("locationsStatus").textContent = count ? `${count.toLocaleString()} places GeoNames holds; press a place for what it holds.` : "GeoNames is not imported; Import it on Sources, and every place it holds is listed here.";
    showLocationLevel(locations, 0);
    markUpdated($("locationsStatus"));
  } catch (error) { $("locationsStatus").textContent = "The places could not be read: " + error.message; }
}

let exclusionsShown = { excluded: [], proposed: [] };

function exclusionPills(element, words, excluded) {
  element.innerHTML = words.length ? words.map(word => `<span class="exclusion-pill" draggable="true" data-word="${escapeText(word.word)}" title="${escapeText(
    excluded ? `${word.by ? "Excluded by " + word.by : "Excluded"}${word.at ? " " + stamp(word.at) : ""}${word.because ? ": " + word.because : ""}` : word.because || "")}">${escapeText(word.word)}</span>`).join("")
    : `<span class="empty">${excluded ? "Drag a proposed word here, or press it, to exclude it." : "Nothing proposed."}</span>`;
  element.querySelectorAll(".exclusion-pill").forEach(pill => {
    const word = words.find(each => each.word === pill.dataset.word);
    pill.onclick = () => setExclusions([pill.dataset.word], !excluded, excluded ? null : word && word.because);
    pill.ondragstart = event => event.dataTransfer.setData("text/plain", JSON.stringify({ word: pill.dataset.word, excluded: excluded, because: word && word.because }));
  });
  element.ondragover = event => { event.preventDefault(); element.classList.add("over"); };
  element.ondragleave = () => element.classList.remove("over");
  element.ondrop = event => {
    event.preventDefault(); element.classList.remove("over");
    let dragged = null;
    try { dragged = JSON.parse(event.dataTransfer.getData("text/plain")); } catch (error) { return; }
    if (dragged && dragged.excluded !== excluded) setExclusions([dragged.word], excluded, excluded ? dragged.because : null);
  };
}

function drawExclusions(answer) {
  exclusionsShown = { excluded: answer.excluded || [], proposed: answer.proposed || [] };
  exclusionPills($("exclusionsExcluded"), exclusionsShown.excluded, true);
  exclusionPills($("exclusionsProposed"), exclusionsShown.proposed, false);
}

async function loadExclusions() {
  $("metadataStatus").textContent = "Reading get_excluded_words";
  try { drawExclusions(await callTool("get_excluded_words", {})); $("metadataStatus").textContent = ""; markUpdated($("metadataStatus")); }
  catch (error) { $("metadataStatus").textContent = "get_excluded_words failed: " + error.message; }
}

async function setExclusions(words, excluded, because) {
  if (!words.length) { $("metadataStatus").textContent = excluded ? "Type a word to exclude." : "Choose a word to bring back."; return; }
  $("metadataStatus").textContent = "Saving";
  const change = { words: words, excluded: excluded };
  if (because) change.because = because;
  try {
    const answer = await callTool("set_excluded_words", change);
    if (answer.saved === false) { $("metadataStatus").textContent = answer.message; return; }
    drawExclusions(answer);
    $("metadataStatus").textContent = answer.message;
    markUpdated($("metadataStatus"));
  } catch (error) { $("metadataStatus").textContent = "set_excluded_words failed: " + error.message; }
}


// Configure as the desktop drew it: Packing, Enrich's six settings each a callout with its slider, through get_enrich_settings and
// set_enrich_settings, and Instructions, a card per instruction in force with Edit and Delete under an add box, through get_instructions and
// set_instruction; each change a new version as the desktop saved it.
let configureTab = "packing";

function openConfigureTab(tab) {
  configureTab = tab;
  $("configureTabs").querySelectorAll("button").forEach(button => button.classList.toggle("current", button.dataset.tab === tab));
  $("configurePacking").hidden = tab !== "packing";
  $("configureInstructions").hidden = tab !== "instructions";
  loadConfigure();
}

function loadConfigure() { return configureTab === "packing" ? loadEnrichSettings() : loadInstructions(); }

const savedStamp = iso => stamp(iso);
let instructionsShown = [], instructionEditing = null;

function drawInstructions() {
  $("instructionList").innerHTML = instructionsShown.map(instruction => {
    const editing = instruction.id === instructionEditing;
    return `<div class="instruction-card" data-id="${escapeText(instruction.id)}"><div class="row">`
      + (editing ? `<textarea rows="2">${escapeText(instruction.text)}</textarea>` : `<div class="text">${escapeText(instruction.text)}</div>`)
      + `<div class="actions">${editing ? `<button class="std small accent" data-save><span class="mdl">&#xE74E;</span>Save</button><button class="std small" data-cancel><span class="mdl">&#xE711;</span>Cancel</button>`
        : `<button class="std small" data-delete><span class="mdl">&#xE74D;</span>Delete</button><button class="std small" data-edit><span class="mdl">&#xE70F;</span>Edit</button>`}</div></div>`
      + `<div class="footer">Saved ${escapeText(savedStamp(instruction.savedAt))} by ${escapeText(instruction.savedBy || "unknown")}</div></div>`;
  }).join("");
  $("instructionList").querySelectorAll(".instruction-card").forEach(card => {
    const id = card.dataset.id;
    const press = (name, action) => { const button = card.querySelector(`[data-${name}]`); if (button) button.onclick = action; };
    press("delete", () => saveInstruction({ id: id, retired: true }));
    press("edit", () => { instructionEditing = id; drawInstructions(); });
    press("cancel", () => { instructionEditing = null; drawInstructions(); });
    press("save", () => saveInstruction({ id: id, text: card.querySelector("textarea").value }));
  });
}

function instructionsLine(text) { $("instructionsStatus").hidden = !text; $("instructionsStatus").textContent = text || ""; }

async function loadInstructions() {
  instructionsLine("Reading get_instructions");
  try { instructionsShown = (await callTool("get_instructions", {})).instructions || []; drawInstructions(); instructionsLine(""); markUpdated($("instructionList")); }
  catch (error) { instructionsLine("get_instructions failed: " + error.message); }
}

async function saveInstruction(change) {
  instructionsLine("Saving");
  try {
    const answer = await callTool("set_instruction", change);
    if (answer.saved === false) { instructionsLine(answer.message); return; }
    instructionEditing = null;
    instructionsShown = answer.instructions || [];
    drawInstructions();
    instructionsLine("");
    markUpdated($("instructionList"));
  } catch (error) { instructionsLine("set_instruction failed: " + error.message); }
}

let enrichSettings = [];
const settingShown = (setting, value) => setting.percent ? Math.round(value * 100) + "%" : setting.step >= 1 ? String(Math.round(value)) : String(Math.round(value * 100) / 100);

function drawEnrichSettings(answer) {
  enrichSettings = answer.settings || [];
  $("packingSettings").innerHTML = enrichSettings.map(setting => `<div class="callout"><span class="name">${escapeText(setting.name)}</span>`
    + `<input type="range" min="${setting.least}" max="${setting.most}" step="${setting.step}" value="${setting.value}" data-key="${escapeText(setting.key)}">`
    + `<span class="number" data-number="${escapeText(setting.key)}">${escapeText(settingShown(setting, setting.value))}</span>`
    + `<span class="meaning">${escapeText(setting.meaning)}</span></div>`).join("");
  $("packingSettings").style.display = "flex"; $("packingSettings").style.flexDirection = "column"; $("packingSettings").style.gap = "8px";
  $("packingSettings").querySelectorAll("input[type=range]").forEach(slider => slider.oninput = () => {
    const setting = enrichSettings.find(each => each.key === slider.dataset.key);
    $("packingSettings").querySelector(`[data-number="${slider.dataset.key}"]`).textContent = settingShown(setting, Number(slider.value));
  });
  $("packingHistory").textContent = "Last saved: " + enrichSettings.map(setting => setting.savedAt
    ? `${setting.historyName} ${savedStamp(setting.savedAt)} by ${setting.source || "nobody named"}` : `${setting.historyName} not saved, its default in force`).join(" · ");
}

async function loadEnrichSettings() {
  $("packingStatus").textContent = "Reading get_enrich_settings";
  try { drawEnrichSettings(await callTool("get_enrich_settings", {})); $("packingStatus").textContent = ""; markUpdated($("packingStatus")); }
  catch (error) { $("packingStatus").textContent = "get_enrich_settings failed: " + error.message; }
}

async function saveEnrichSettings() {
  const change = {};
  $("packingSettings").querySelectorAll("input[type=range]").forEach(slider => {
    const setting = enrichSettings.find(each => each.key === slider.dataset.key);
    if (setting && Math.abs(Number(slider.value) - setting.value) > 0.0001) change[setting.key] = Number(slider.value);
  });
  if (!Object.keys(change).length) { $("packingStatus").textContent = "Nothing changed."; return; }
  $("packingStatus").textContent = "Appending…";
  try {
    const answer = await callTool("set_enrich_settings", change);
    drawEnrichSettings(answer);
    $("packingStatus").textContent = answer.saved === false ? answer.message : "Saved. The next turn on every channel packs with it.";
    markUpdated($("packingStatus"));
  } catch (error) { $("packingStatus").textContent = "The recall settings could not be saved: " + error.message; }
}

// Benchmarks as the desktop drew them, through list_benchmarks, get_questions, get_question_sets, set_contest and add_question_set_version: the sets
// as cards in a box per benchmark, checked for Download, Import and Stage and pressed for their detail; a set's questions as cards in three
// columns, each pressed open to its contest; and the question sets, their table, the benchmark's mix and the chosen set's questions.
let benchmarkTab = "sets", benchmarkList = [], benchmarkSelected = "oracle", benchmarkChecked = new Set(), benchmarkOpen = new Set();
let questionsPage = 0, questionsPages = 1, questionsOpen = null, questionsShown = [], questionSetChosen = 1, questionSetsAnswer = null;

function openBenchmarkTab(tab) {
  benchmarkTab = tab;
  $("benchmarkTabs").querySelectorAll("button").forEach(button => button.classList.toggle("current", button.dataset.tab === tab));
  $("benchmarkSets").hidden = tab !== "sets";
  $("benchmarkQuestions").hidden = tab !== "questions";
  $("benchmarkQuestionSets").hidden = tab !== "questionSets";
  loadBenchmarks();
}

async function loadBenchmarks() {
  if (!benchmarkList.length || benchmarkTab === "sets") {
    try { benchmarkList = (await callTool("list_benchmarks", {})).benchmarks || []; }
    catch (error) { $("benchmarksStatus").textContent = "list_benchmarks failed: " + error.message; return; }
    const loaded = benchmarkList.filter(set => set.loaded > 0);
    ["questionsFlavor", "questionSetsFlavor"].forEach(id => {
      const chosen = $(id).value;
      $(id).innerHTML = (loaded.length ? loaded : benchmarkList).map(set => `<option value="${escapeText(set.id)}">${escapeText(set.title)}</option>`).join("");
      if (chosen) $(id).value = chosen;
    });
  }
  if (benchmarkTab === "sets") return drawBenchmarkSets();
  if (benchmarkTab === "questions") return loadQuestions();
  return loadQuestionSets();
}

// Where a set stands, said once on its badge: staged and ready to play, imported, or not yet in Data Explorer.
function setBadge(set) {
  if (set.staged > 0) return `<span class="state-badge done">STAGED</span>`;
  if (set.loaded > 0) return `<span class="state-badge ${set.loaded >= set.published ? "done" : "partial"}">IMPORTED</span>`;
  return `<span class="state-badge none">NOT IMPORTED</span>`;
}

function drawBenchmarkSets() {
  const count = value => Number(value || 0).toLocaleString();
  const groups = [...new Set(benchmarkList.map(set => set.benchmark))];
  $("benchmarkGroups").innerHTML = groups.map(group => {
    const sets = benchmarkList.filter(set => set.benchmark === group);
    const open = !benchmarkOpen.has("closed:" + group);
    return `<div class="bench-group"><div class="head" data-group="${escapeText(group)}"><span>${open ? "▾" : "▸"} ${escapeText(group)}</span><span class="reference">${sets.length} ${sets.length === 1 ? "set" : "sets"}</span></div>`
      + (open ? sets.map(set => `<div class="set-card${set.id === benchmarkSelected ? " selected" : ""}" data-set="${escapeText(set.id)}" title="${escapeText(set.description)}">`
        + `<input type="checkbox" data-check="${escapeText(set.id)}"${benchmarkChecked.has(set.id) ? " checked" : ""}>`
        + `<div><div><span class="name">${escapeText(set.title)}</span><span class="line">${count(set.loaded)} of ${count(set.published)} questions loaded${set.staged ? `, ${count(set.staged)} staged` : ""}</span></div>`
        + `<div class="facts">${set.revision ? "Revision " + escapeText(set.revision) : "Not imported"}</div></div><span class="badge-hang">${setBadge(set)}</span></div>`).join("") : "")
      + `</div>`;
  }).join("");
  $("benchmarkGroups").querySelectorAll(".bench-group > .head").forEach(head => head.onclick = () => {
    const key = "closed:" + head.dataset.group;
    if (benchmarkOpen.has(key)) benchmarkOpen.delete(key); else benchmarkOpen.add(key);
    drawBenchmarkSets();
  });
  $("benchmarkGroups").querySelectorAll(".set-card").forEach(card => card.onclick = event => {
    if (event.target.matches("input")) return;
    benchmarkSelected = card.dataset.set; drawBenchmarkSets();
  });
  $("benchmarkGroups").querySelectorAll("input[data-check]").forEach(box => box.onchange = () => {
    if (box.checked) benchmarkChecked.add(box.dataset.check); else benchmarkChecked.delete(box.dataset.check);
    document.querySelectorAll("#benchmarkSets [data-step]").forEach(button => button.disabled = !benchmarkChecked.size);
  });
  document.querySelectorAll("#benchmarkSets [data-step]").forEach(button => button.disabled = !benchmarkChecked.size);
  const set = benchmarkList.find(each => each.id === benchmarkSelected);
  $("benchmarkDetail").innerHTML = set ? `<div class="title">${escapeText(set.title)}</div><div class="description">${escapeText(set.description)}</div>`
    + `<div class="facts"><span>Published</span><span>${count(set.published)} questions</span><span>Loaded</span><span>${count(set.loaded)}</span>`
    + `<span>Revision</span><span>${escapeText(set.revision || "none")}</span><span>Staged</span><span>${count(set.staged)} ready to play</span></div>` : "";
  markUpdated($("benchmarkGroups"));
}

async function runBenchmarkStep(tool) {
  for (const set of [...benchmarkChecked]) {
    $("benchmarksStatus").textContent = `${tool}: ${set}`;
    try { $("benchmarksStatus").textContent = (await callToolText(tool, { set: set })).split("\n")[0]; }
    catch (error) { $("benchmarksStatus").textContent = `${tool} failed: ` + error.message; return; }
  }
}

function drawQuestionCards() {
  $("questionCards").innerHTML = questionsShown.map(question => {
    const open = questionsOpen === question.id;
    return `<div class="question-card${question.contested ? " contested" : ""}" data-id="${escapeText(question.id)}"><div class="lines"><div class="question">${escapeText(question.question)}</div>`
      + `<div class="expected">Expected: ${escapeText(question.answer)}</div></div>`
      + (open ? `<div class="contest-box"><div class="standing">${escapeText(question.standing)}</div><textarea placeholder="Why the expected answer is wrong, in plain words"></textarea>`
        + `<div class="presses"><button class="std" data-contest="true"${question.contested ? " disabled" : ""} title="Contest: set this question aside from every draw"><span class="mdl">&#xE7BA;</span>Contest</button>`
        + `<button class="std" data-contest="false"${question.contested ? "" : " disabled"} title="Withdraw the contest: bring this question back into every draw"><span class="mdl">&#xE7A7;</span>Withdraw</button></div></div>` : "")
      + `<div class="footing">${question.contested ? "<b>Contested · </b>" : ""}${escapeText(question.id)} · ${escapeText(question.type)}</div></div>`;
  }).join("");
  $("questionCards").querySelectorAll(".question-card").forEach(card => {
    const toggle = () => { questionsOpen = questionsOpen === card.dataset.id ? null : card.dataset.id; drawQuestionCards(); };
    card.querySelector(".lines").onclick = toggle;
    card.querySelector(".footing").onclick = toggle;
    card.querySelectorAll("[data-contest]").forEach(button => button.onclick = async () => {
      const contested = button.dataset.contest === "true", because = card.querySelector("textarea").value.trim();
      card.querySelectorAll("[data-contest]").forEach(each => each.disabled = true);
      try {
        const answer = await callTool("set_contest", { questionId: card.dataset.id, contested: contested, because: because });
        if (answer.saved === false) { card.querySelector(".standing").textContent = answer.message; drawQuestionCardsLater(); return; }
        await loadQuestions(true);
      } catch (error) { card.querySelector(".standing").textContent = "The contest could not be written: " + error.message; }
    });
  });
}

function drawQuestionCardsLater() { setTimeout(() => $("questionCards").querySelectorAll(".question-card").forEach(card => {
  const question = questionsShown.find(each => each.id === card.dataset.id);
  card.querySelectorAll("[data-contest]").forEach(button => button.disabled = (button.dataset.contest === "true") === question.contested);
}), 0); }

async function loadQuestions(keep) {
  $("questionsStatus").textContent = "Reading get_questions";
  try {
    const answer = await callTool("get_questions", { flavor: $("questionsFlavor").value || "oracle", search: $("questionsSearch").value.trim(), page: questionsPage,
      uncontested: $("questionsUncontested").checked, contested: $("questionsContested").checked });
    if (answer.message) { $("questionsStatus").textContent = answer.message; return; }
    questionsPages = answer.pages || 1;
    questionsShown = answer.questions || [];
    if (!keep) questionsOpen = null;
    drawQuestionCards();
    $("questionsStatus").textContent = `${answer.countLine} | Page ${(questionsPage + 1).toLocaleString()} of ${questionsPages.toLocaleString()}`;
    $("questionsPrevious").disabled = questionsPage === 0; $("questionsNext").disabled = questionsPage + 1 >= questionsPages;
    markUpdated($("questionsStatus"));
  } catch (error) { $("questionsStatus").textContent = "get_questions failed: " + error.message; }
}

function drawQuestionSets() {
  const answer = questionSetsAnswer, strata = answer.strata || [];
  const row = (cls, first, cells, set) => `<div class="qs-row ${cls}"${set ? ` data-set="${set}"` : ""}><span>${escapeText(first)}</span>${cells.map(cell => `<span>${escapeText(cell)}</span>`).join("")}</div>`;
  const sum = pick => strata.reduce((total, stratum) => total + pick(stratum), 0);
  $("questionSetsTable").innerHTML = row("header", "Set", strata.map(stratum => stratum.stratum).concat("total"))
    + row("plain", "Benchmark", strata.map(stratum => String(stratum.benchmark)).concat(String(sum(stratum => stratum.benchmark))))
    + row("plain", "Share", strata.map(stratum => (stratum.share * 100).toFixed(1) + "%").concat("100%"))
    + row("plain", "Left over", strata.map(stratum => String(stratum.leftOut)).concat(String(sum(stratum => stratum.leftOut))))
    + Array.from({ length: 10 }, (_, index) => row("set" + (index + 1 === questionSetChosen ? " chosen" : ""), `Set ${index + 1}`,
      strata.map(stratum => String(stratum.perSet[index])).concat(String(sum(stratum => stratum.perSet[index]))), index + 1)).join("");
  $("questionSetsTable").querySelectorAll("[data-set]").forEach(element => element.onclick = () => { questionSetChosen = Number(element.dataset.set); drawQuestionSets(); });
  const widest = Math.max(0, ...strata.map(stratum => stratum.share));
  $("questionSetsBars").innerHTML = strata.map(stratum => `<div class="qs-bar"><span>${escapeText(stratum.stratum)}</span><div class="track"><span style="width:${widest ? Math.max(1, stratum.share / widest * 100) : 0}%"></span></div>`
    + `<span>${stratum.benchmark} · ${(stratum.share * 100).toFixed(1)}% · ${stratum.perSet[0]} per set</span></div>`).join("");
  const inSet = (answer.sets || [])[questionSetChosen - 1] || [];
  $("questionSetDetail").innerHTML = inSet.length ? `<div class="set-title">Set ${questionSetChosen}</div>` + strata.map(stratum => {
    const questions = inSet.filter(question => question.stratum === stratum.stratum);
    return questions.length ? `<div class="stratum">${escapeText(stratum.stratum)} (${questions.length})</div>` + questions.map(question =>
      `<div class="item">• ${escapeText(question.question)}${stratum.stratum === answer.abstention ? ` (${escapeText(question.type)})` : ""}</div>`).join("") : "";
  }).join("") : "";
}

async function loadQuestionSets() {
  $("questionSetsStatus").textContent = "Reading get_question_sets";
  try {
    const args = { flavor: $("questionSetsFlavor").value || "oracle" };
    if ($("questionSetsVersion").value) args.version = $("questionSetsVersion").value;
    const answer = await callTool("get_question_sets", args);
    if (answer.message) { $("questionSetsStatus").textContent = answer.message; return; }
    questionSetsAnswer = answer;
    $("questionSetsVersion").innerHTML = (answer.versions || []).map(version => `<option${version === answer.version ? " selected" : ""}>${escapeText(version)}</option>`).join("");
    if (!(answer.strata || []).length) { $("questionSetsTable").innerHTML = $("questionSetsBars").innerHTML = $("questionSetDetail").innerHTML = ""; $("questionSetsStatus").textContent = "This set is not loaded; import it on Benchmarks."; return; }
    drawQuestionSets();
    $("questionSetsStatus").textContent = `${answer.total} (read ${new Date().toLocaleTimeString([], { hour: "numeric", minute: "2-digit", second: "2-digit" })}).`;
    markUpdated($("questionSetsStatus"));
  } catch (error) { $("questionSetsStatus").textContent = "Unable to read the questions from Data Explorer. " + error.message; }
}

async function newQuestionSetVersion() {
  $("questionSetsNew").disabled = true;
  try {
    const answer = await callTool("add_question_set_version", {});
    $("questionSetsVersion").innerHTML = `<option selected>${escapeText(answer.version)}</option>`;
    await loadQuestionSets();
  } catch (error) { $("questionSetsStatus").textContent = "No new version was saved: " + error.message; }
  finally { $("questionSetsNew").disabled = false; }
}

// Evaluations: every evaluation a row with Run, through list_evaluations and run_evaluation, and the newest runs a row each, a run opened through
// read_run; the tools' own lines are read into the rows and a run is shown as read_run writes it.
let evaluationTab = "evaluations";

function openEvaluationTab(tab) {
  evaluationTab = tab;
  $("evaluationTabs").querySelectorAll("button").forEach(button => button.classList.toggle("current", button.dataset.tab === tab));
  $("evaluationsDetail").innerHTML = `<div class="note">Choose a row to read it.</div>`;
  loadEvaluations();
}

function loadEvaluations() { return evaluationTab === "runs" ? loadRuns() : loadEvaluationList(); }

async function loadEvaluationList() {
  $("evaluationsStatus").textContent = "Reading list_evaluations";
  try {
    const lines = (await callToolText("list_evaluations", {})).split("\n").filter(line => line.trim());
    const rows = lines.map(line => { const at = line.indexOf(": "); const head = line.slice(0, at).split(" "); return { id: head[0], version: head[1] || "", about: line.slice(at + 2) }; });
    $("evaluationsList").innerHTML = `<table class="tree"><thead><tr><th>Evaluation</th><th>Version</th><th>What It Is</th><th></th></tr></thead><tbody>`
      + rows.map(row => `<tr class="open-row" data-id="${escapeText(row.id)}"><td>${escapeText(row.id)}</td><td>${escapeText(row.version)}</td><td>${escapeText(row.about)}</td>
        <td class="actions"><span class="row-buttons"><button data-run="${escapeText(row.id)}">Run</button></span></td></tr>`).join("") + "</tbody></table>";
    $("evaluationsList").querySelectorAll("tr.open-row").forEach(row => row.onclick = () => openEvaluation(row));
    $("evaluationsList").querySelectorAll("button[data-run]").forEach(button => button.onclick = event => { event.stopPropagation(); runEvaluation(button.dataset.run); });
    $("evaluationsStatus").textContent = `${rows.length} evaluations`;
    markUpdated($("evaluationsStatus"));
  } catch (error) { $("evaluationsStatus").textContent = "list_evaluations failed: " + error.message; }
}

function chooseRow(row) { row.parentElement.querySelectorAll("tr.chosen").forEach(each => each.classList.remove("chosen")); row.classList.add("chosen"); }

async function openEvaluation(row) {
  chooseRow(row);
  $("evaluationsDetail").innerHTML = `<div class="note">Reading ${escapeText(row.dataset.id)}</div>`;
  try { $("evaluationsDetail").innerHTML = `<div class="detail-text">${escapeText(await callToolText("list_evaluations", { id: row.dataset.id }))}</div>`; }
  catch (error) { $("evaluationsDetail").innerHTML = `<div class="note">list_evaluations failed: ${escapeText(error.message)}</div>`; }
}

async function runEvaluation(id) {
  $("evaluationsStatus").textContent = `Starting ${id}`;
  try {
    const timeZone = Intl.DateTimeFormat().resolvedOptions().timeZone;
    $("evaluationsStatus").textContent = (await callToolText("run_evaluation", { evaluationId: id, timeZone: timeZone })).split("\n")[0];
  } catch (error) { $("evaluationsStatus").textContent = "run_evaluation failed: " + error.message; }
}

async function loadRuns() {
  $("evaluationsStatus").textContent = "Reading read_run";
  try {
    const lines = (await callToolText("read_run", {})).split("\n").filter(line => line.trim());
    const rows = lines.map(line => { const at = line.indexOf(": "); const rest = line.slice(at + 2); const parts = rest.split(", "); return { id: line.slice(0, at), evaluation: parts[0], status: parts[1] || "", detail: parts.slice(2).join(", ") }; });
    $("evaluationsList").innerHTML = `<table class="tree"><thead><tr><th>Run</th><th>Evaluation</th><th>Status</th><th>When</th></tr></thead><tbody>`
      + rows.map(row => `<tr class="open-row" data-id="${escapeText(row.id)}"><td>${escapeText(row.id)}</td><td>${escapeText(row.evaluation)}</td><td>${escapeText(row.status)}</td><td>${escapeText(row.detail)}</td></tr>`).join("")
      + "</tbody></table>";
    $("evaluationsList").querySelectorAll("tr.open-row").forEach(row => row.onclick = () => openRun(row));
    $("evaluationsStatus").textContent = `${rows.length} newest runs`;
    markUpdated($("evaluationsStatus"));
  } catch (error) { $("evaluationsStatus").textContent = "read_run failed: " + error.message; }
}

async function openRun(row) {
  chooseRow(row);
  $("evaluationsDetail").innerHTML = `<div class="note">Reading ${escapeText(row.dataset.id)}</div>`;
  try { $("evaluationsDetail").innerHTML = `<div class="detail-text">${escapeText(await callToolText("read_run", { runId: row.dataset.id }))}</div>`; }
  catch (error) { $("evaluationsDetail").innerHTML = `<div class="note">read_run failed: ${escapeText(error.message)}</div>`; }
}

// Operational: what memory holds, each tab drawn as the desktop drew it. Transcripts shows one turn whole through get_transcript_turn; Graph
// draws the desktop's own graph page in a frame, fed by get_graph_drawing, and reads a pressed node or edge through get_graph_selection;
// Chunks and Cache are tables filtered from their headings and paged from their footers.
let operationalTab = "transcripts";
const GRAPH_PAGE = __GRAPHPAGE__;

function openOperationalTab(tab) {
  operationalTab = tab;
  $("opTranscripts").hidden = tab !== "transcripts";
  $("opGraph").hidden = tab !== "graph";
  $("opChunks").hidden = tab !== "chunks";
  $("opCache").hidden = tab !== "cache";
  loadOperational();
}

function loadOperational() {
  if (operationalTab === "transcripts") return loadTurn();
  if (operationalTab === "graph") return openGraph();
  if (operationalTab === "chunks") return loadChunks();
  return loadCache();
}

// A box pressed shows its whole text over the page, as the desktop's boxes did; pressed again, or anywhere, it goes.
function showWhole(text) {
  if (!text) return;
  const back = document.createElement("div");
  back.className = "press-overlay";
  back.innerHTML = `<div>${escapeText(text)}</div>`;
  back.onclick = () => back.remove();
  document.body.appendChild(back);
}

const boldMarkdown = text => escapeText(text).replace(/\*\*([^*]+)\*\*/g, "<b>$1</b>");
const turnWhen = iso => new Date(iso).toLocaleString("en-US", { month: "long", day: "numeric", year: "numeric", hour: "numeric", minute: "2-digit" }).replace(" at ", " ");
const textPill = (text, half) => `<span class="tpill${half ? " half" : ""}" title="${escapeText(text)}"><span class="words">${escapeText(text)}</span></span>`;
const kindPill = (words, kind, tip, bold, half) => `<span class="tpill kind${half ? " half" : ""}" title="${escapeText(tip || "")}"><span class="words">${bold ? `<b>${escapeText(words)}</b>` : escapeText(words)}</span><span class="kindbox">${escapeText(kind)}</span></span>`;

// One labelled section: its label at the left on the blue, its white box at the right, the whole of it shown when the box is pressed.
function turnSection(label, sub, inner, whole) {
  return `<div class="label${sub ? " sub" : ""}">${escapeText(label)}</div><div class="value" data-whole="${escapeText(whole || "")}">${inner}</div>`;
}

function turnSide(side, label, response) {
  const entities = side.entities.length
    ? `<div class="pills">${side.entities.map(entity => kindPill(entity.entity, entity.kind, entity.tip, true)).join("")}</div>`
    : `<div class="text missing">No nouns or locations found</div>`;
  const summary = (side.summarySpinning ? `<div class="spin"></div>` : "") + (side.summaryFacts.length
    ? `<div class="pills">${side.summaryFacts.map(fact => textPill(fact, true)).join("")}</div>`
    : `<div class="text one${turnSummaryWritten ? "" : " missing"}">${escapeText(side.summary)}</div>`);
  const chunks = (side.chunksSpinning ? `<div class="spin"></div>` : "") + (side.chunks.length
    ? `<div class="pills">${side.chunks.map(chunk => kindPill(chunk.chunk, chunk.kind, chunk.tip, false, true)).join("")}</div>`
    : `<div class="text one ${side.chunksTextWritten ? "packed" : "missing"}">${escapeText(side.chunksText)}</div>${side.chunksVector ? `<div class="vector" title="Its vector's first numbers, or pending until it is made">${escapeText(side.chunksVector)}</div>` : ""}`);
  return turnSection(label, false, `<div class="text one${response ? " response" : ""}">${escapeText(side.text)}</div>${side.vector ? `<div class="vector" title="Its vector's first numbers, or pending until it is made">${escapeText(side.vector)}</div>` : ""}`, side.text)
    + turnSection("└ Words and Locations", true, entities, side.entities.map(entity => entity.line).join("\n") || "No nouns or locations found")
    + turnSection("└ Summary", true, summary, side.summary)
    + turnSection(side.chunksLabel, true, chunks, side.chunks.map(chunk => `${chunk.kind}  ${chunk.chunk}`).join("\n") || side.chunksText);
}

function turnScores(why) {
  return why.scores.map(score => {
    const equation = score.equation ? `<div class="equation">${score.equation.labelled
      ? `<b>Words (W) </b>${escapeText(score.equation.words)}<b>  |  Meaning (M) </b>${escapeText(score.equation.meaning)}<b>  |  Score (S) </b>${escapeText(score.equation.formula)}`
      : escapeText(score.equation.words)}<span class="total">${escapeText(score.equation.score)}</span></div>` : "";
    const tier = score.tier ? `<span class="kindbox tier-${escapeText(score.tier)}">${escapeText(score.tier)}</span>` : "";
    return `<div class="score"><span>${escapeText(score.name)}</span><div class="bar"><span style="width:${score.share * 100}%"></span></div>`
      + `<span class="tpill kind"><span class="words">${escapeText(score.pulled)}</span><span class="kindbox">${escapeText(score.kind)}</span>${tier}</span>`
      + `<span class="numbers">${escapeText(score.numbers)}</span>${equation}</div>`;
  }).join("");
}

// The turn's clock as the desktop's chart drew it: each stretch at its own scale with the time between cut out, the lanes with Real-Time above
// Async and the clock between them, each step in its colour where it ran, and under each stretch the legend of its steps in the order they ran.
function turnTimeline(timeline) {
  if (!timeline.rows.some(row => row.steps.length)) return `<div class="timeline"><span class="text missing">nothing timed</span></div>`;
  const clock = (iso, ms) => { const at = new Date(new Date(iso).getTime() + ms); return String(at.getMinutes()).padStart(2, "0") + ":" + String(at.getSeconds()).padStart(2, "0"); };
  const parts = timeline.stretches.map((stretch, index) => {
    const length = Math.max(1, stretch.toMs - stretch.fromMs);
    const rules = stretch.ticks.map(ms => `<span class="rule" style="left:${ms / length * 100}%"></span>`).join("");
    const lanes = timeline.rows.map((row, rowIndex) => {
      let at = 0;
      const steps = row.steps.filter(step => step.startMs >= stretch.fromMs && step.startMs < stretch.toMs).map(step => {
        const startsAt = Math.max(at, step.startMs - stretch.fromMs);
        at = startsAt + step.ms;
        return `<span class="step" style="left:${startsAt / length * 100}%;width:${step.ms / length * 100}%;background:${step.color}" title="${escapeText(step.name + " " + step.seconds)}"></span>`;
      }).join("");
      const ticks = rowIndex === 1 ? `<div class="ticks">${stretch.ticks.map(ms => `<span style="left:min(calc(${ms / length * 100}% - 12px), calc(100% - 24px))">${clock(stretch.start, ms)}</span>`).join("")}</div>` : "";
      return ticks + `<div class="lane">${rules}${steps}</div>`;
    }).join("");
    const legend = timeline.rows.flatMap(row => row.steps).filter(step => step.startMs >= stretch.fromMs && step.startMs < stretch.toMs)
      .sort((a, b) => a.startMs - b.startMs).map(step => `<span><i style="background:${step.color}"></i>${escapeText(step.name + " " + step.seconds)}</span>`).join("");
    const cut = index > 0 ? `<div class="break"><svg width="52" height="45"><line x1="26" y1="2" x2="18" y2="43" stroke="#9ca3af" stroke-width="1.5"/><line x1="33" y1="2" x2="25" y2="43" stroke="#9ca3af" stroke-width="1.5"/></svg>${escapeText(stretch.cut)}</div>` : "";
    return cut + `<div class="stretch">${lanes}<div class="legend">${legend}</div></div>`;
  }).join("");
  return `<div class="timeline">${parts}</div>`;
}

let turnPage = 0, turnMore = false, turnShown = null, turnSummaryWritten = false, turnTimer = null;

// Into Memory's Transcripts by default, or into any widget that shows a turn.
function drawTurn(turn, host) {
  const into = host || $("turnView");
  if (!host) turnShown = turn;
  if (!turn) { into.innerHTML = `<div class="note">No turns recorded${!host && $("turnSearch").value.trim() ? " that hold that" : ""}.</div>`; return; }
  turnSummaryWritten = turn.summaryWritten;
  const packed = turn.packed;
  const packedInner = `<div class="stack">${packed.instructions.length ? `<div class="pills">${packed.instructions.map(text => textPill(text, true)).join("")}</div>` : ""}`
    + `${packed.memories.length ? `<div class="pills">${packed.memories.map(memory => kindPill(memory.chunk, memory.kind, memory.tip)).join("")}</div>` : ""}`
    + `${packed.text.trim() ? `<div class="text ${packed.has ? "packed" : "missing"}">${boldMarkdown(packed.text)}</div>` : ""}</div>`;
  const why = turn.why;
  const whyInner = `<div class="stack"><div class="text ${why.written ? "packed" : "missing"}">${escapeText(why.brief)}</div>${turnScores(why)}</div>`;
  const lanes = `<div class="lanes" style="padding-top:6px">${turn.timeline.rows.map((row, index) => `<div class="label"${index === 1 ? ' style="margin-top:13px"' : ""}>${escapeText(row.title)}</div>`).join("")}</div>`;
  into.innerHTML = `<div class="turn">${turn.headline ? `<div class="headline" title="From the prompt being complete to the answer reaching the person">${escapeText(turn.headline)}</div>` : ""}`
    + `<div class="sections">${turnSide(turn.prompt, "Prompt", false)}`
    + turnSection("Packed Prompt", false, packedInner, packed.text)
    + turnSection("└ Why", true, whyInner, why.brief + (why.scores.length ? "\n\n" + why.scores.map(score => `${score.name}  ${score.tier ? score.tier + " " : ""}${score.kind}: ${score.pulled}  ${score.numbers}`).join("\n") : ""))
    + turnSide(turn.response, "Response", true)
    + lanes + turnTimeline(turn.timeline) + `</div>`
    + (turn.footer.length ? `<div class="footer">${turn.footer.map(part => `<span class="tpill"><b>${escapeText(part.header)}</b>: ${escapeText(part.value)}</span>`).join("")}</div>` : "")
    + `<div class="when" title="When this turn was said"><span>◷ ${escapeText(turnWhen(turn.timestamp))}</span></div></div>`;
  into.querySelectorAll(".value").forEach(box => box.onclick = () => { if (!String(window.getSelection())) showWhole(box.dataset.whole); });
}

async function loadTurn(quiet) {
  if (!quiet) $("turnStatus").textContent = "Reading get_transcript_turn";
  try {
    const answer = await callTool("get_transcript_turn", { page: turnPage, search: $("turnSearch").value.trim() });
    if (answer.message) { $("turnStatus").textContent = answer.message; return; }
    turnMore = !!answer.more;
    drawTurn(answer.turn);
    $("turnStatus").textContent = (answer.turn ? `Turn ${(turnPage + 1).toLocaleString()}` : "No rows") + ($("turnSearch").value.trim() ? ` | Search: ${$("turnSearch").value.trim()}` : "");
    $("turnNewer").disabled = turnPage === 0; $("turnOlder").disabled = !turnMore;
    markUpdated($("turnStatus"));
  } catch (error) { $("turnStatus").textContent = "get_transcript_turn failed: " + error.message; }
  // Only the newest turn refreshes itself, every 20 seconds while the tab is open, since refreshing an older one would move it under the reader.
  clearTimeout(turnTimer);
  turnTimer = setTimeout(() => { if ($("turnAuto").checked && turnPage === 0 && !$("opTranscripts").hidden && !$("page-memory").hidden) loadTurn(true); }, 20000);
}

// The graph: the desktop's page in a frame, its messages passed through, the snapshot sent once the page says it is ready.
let graphReady = false, graphWaiting = null, graphRead = false;

function graphOverlay(title, detail) {
  $("graphOverlay").hidden = !title;
  $("graphOverlayTitle").textContent = title || "";
  $("graphOverlayDetail").textContent = detail || "";
}

function sendGraph(answer) {
  if (!graphReady) { graphWaiting = answer; return; }
  $("graphFrame").contentWindow.postMessage(answer.snapshot, "*");
  $("graphFrame").contentWindow.postMessage(answer.filter, "*");
}

window.addEventListener("message", event => {
  if (event.source !== $("graphFrame").contentWindow || !event.data || !event.data.graph) return;
  const message = event.data.graph;
  if (message.kind === "ready") { graphReady = true; if (graphWaiting) { sendGraph(graphWaiting); graphWaiting = null; } }
  else if (message.kind === "rendered") graphOverlay("");
  else if (message.kind === "nodeSelected") readGraphSelection({ node: message.id });
  else if (message.kind === "edgeSelected") readGraphSelection({ edge: message.id });
  else if (message.kind === "renderFailed") graphOverlay("Could not draw the graph", message.message || "Graph rendering failed without an error message.");
});

function openGraph() {
  if (!$("graphFrame").srcdoc) $("graphFrame").srcdoc = GRAPH_PAGE;
  let collapsed = false;
  try { collapsed = localStorage.getItem("maas.graph.collapsed") === "true"; } catch (error) { collapsed = false; }
  $("opGraph").classList.toggle("collapsed", collapsed);
  if (!graphRead) loadGraph();
}

async function loadGraph() {
  graphRead = true;
  $("graphGo").disabled = true;
  graphOverlay("Reading", "Reading the current nodes and edges.");
  try {
    const answer = await callTool("get_graph_drawing", { search: $("graphSearch").value.trim(), hops: Math.max(1, Number($("graphHops").value) || 1) });
    if (answer.message) { graphOverlay("Could not read the graph", answer.message); return; }
    $("graphStatus").textContent = answer.status;
    $("graphSearchLine").hidden = !answer.searchLine;
    $("graphSearchLine").textContent = answer.searchLine;
    if (answer.overlay) { graphOverlay(answer.overlay.title, answer.overlay.detail); return; }
    graphOverlay("Drawing", "Drawing the nodes and edges.");
    sendGraph(answer);
  } catch (error) { graphOverlay("Could not read the graph", "get_graph_drawing failed: " + error.message); }
  finally { $("graphGo").disabled = false; }
}

async function readGraphSelection(pressed) {
  const box = $("graphSelection");
  if (!pressed.node && !pressed.edge) { box.innerHTML = ""; return; }
  box.innerHTML = `<div class="heading">Selection</div><div class="heading">${escapeText(pressed.node || pressed.edge)}</div><div class="row-label">Status</div><div class="row-text">Reading transcript turns...</div>`;
  try {
    const detail = await callTool("get_graph_selection", pressed);
    if (detail.message) { box.innerHTML = `<div class="heading">Selection</div><div class="note">${escapeText(detail.message)}</div>`; return; }
    box.innerHTML = `<div class="heading">Selection</div><div class="heading">${escapeText(detail.title)}</div>` + detail.rows.map(row => row.label === null || row.label === undefined
      ? `<div class="heading">${escapeText(row.text)}</div>` : `<div class="row-label">${escapeText(row.label)}</div><div class="row-text">${escapeText(row.text)}</div>`).join("");
  } catch (error) { box.innerHTML = `<div class="heading">Could not read graph details</div><div class="row-label">Reason</div><div class="row-text">${escapeText(error.message)}</div>`; }
}

// A heading that filters its column, the standard HeaderFilter: its title, a funnel, and what it is set to; pressed, it opens a list or a search.
function headerFilter(spec) {
  return class {
    init() {
      this.element = document.createElement("div");
      this.element.className = "header-filter";
      this.draw = () => { const value = spec.value(); this.element.innerHTML = `<span>${escapeText(spec.title)}</span><span class="funnel">⏷</span>${value ? `<span class="hf-value">${escapeText(value)}</span>` : ""}`; };
      this.draw();
      this.element.onclick = event => { event.stopPropagation(); openHeaderFilter(this.element, spec, this.draw); };
    }
    getGui() { return this.element; }
    refresh() { this.draw(); return true; }
  };
}

function openHeaderFilter(anchor, spec, redraw) {
  document.querySelectorAll(".hf-pop").forEach(pop => pop.remove());
  const pop = document.createElement("div");
  pop.className = "hf-pop";
  const place = anchor.getBoundingClientRect();
  pop.style.left = place.left + "px"; pop.style.top = place.bottom + 4 + "px";
  if (spec.multi) {
    // Several at once, a check box a value; none checked, or all, is every row.
    const chosen = new Set(spec.chosen());
    pop.innerHTML = `<div class="hf-list">${spec.multi().map(choice => `<label><input type="checkbox" value="${escapeText(choice)}"${chosen.has(choice) ? " checked" : ""}>${escapeText(choice)}</label>`).join("")}</div>`;
    pop.querySelectorAll("input").forEach(box => box.onchange = () => { if (box.checked) chosen.add(box.value); else chosen.delete(box.value); spec.apply([...chosen]); redraw(); });
    document.body.appendChild(pop);
  } else {
    pop.innerHTML = spec.choices ? `<select>${spec.choices.map(choice => `<option${choice === (spec.value() || spec.choices[0]) ? " selected" : ""}>${escapeText(choice)}</option>`).join("")}</select>`
      : `<input placeholder="Search" value="${escapeText(spec.value())}">`;
    const field = pop.firstChild;
    const apply = () => { spec.apply(field.value.trim()); pop.remove(); redraw(); };
    if (spec.choices) field.onchange = apply; else field.onkeydown = event => { if (event.key === "Enter") apply(); if (event.key === "Escape") pop.remove(); };
    document.body.appendChild(pop);
    field.focus();
  }
  setTimeout(() => document.addEventListener("click", function close(event) { if (!pop.contains(event.target)) { pop.remove(); document.removeEventListener("click", close); } }), 0);
}

const stamp = iso => { if (!iso) return ""; const at = new Date(iso), two = n => String(n).padStart(2, "0"); return `${at.getFullYear()}-${two(at.getMonth() + 1)}-${two(at.getDate())} ${two(at.getHours())}:${two(at.getMinutes())}`; };
let chunksPage = 0, chunksMore = false, chunksTier = "", chunksSearch = "";

async function loadChunks() {
  $("chunksStatus").textContent = "Reading get_chunks";
  try {
    const answer = await callTool("get_chunks", { page: chunksPage, search: chunksSearch, tier: chunksTier || "All" });
    if (answer.message) { $("chunksStatus").textContent = answer.message; return; }
    chunksMore = !!answer.more;
    dataTable($("chunksTable"), [
      { field: "Tier", width: 90, flex: 0, headerComponent: headerFilter({ title: "Tier", choices: ["All", "Bronze", "Silver", "Gold"], value: () => chunksTier, apply: value => { chunksTier = value === "All" ? "" : value; chunksPage = 0; loadChunks(); } }),
        cellRenderer: cell => `<span class="tier-pill tier-${escapeText(cell.value)}">${escapeText(cell.value)}</span>` },
      { field: "Who", width: 160, flex: 0, headerTooltip: "Whose words the chunk reads: the person, eve, or both for a turn's summary", tooltipField: "Who" },
      { field: "Kind", width: 90, flex: 0, cellClass: "dim" },
      { field: "Chunk", flex: 1, tooltipField: "Chunk", headerComponent: headerFilter({ title: "Chunk", value: () => chunksSearch, apply: value => { chunksSearch = value; chunksPage = 0; loadChunks(); } }) },
      { field: "Folded", width: 60, flex: 0, headerTooltip: "How many Bronze chunks this one stands for; a Bronze chunk is one", valueFormatter: cell => Number(cell.value || 0).toLocaleString() },
      { field: "LastTurn", headerName: "Last Turn", width: 140, flex: 0, cellClass: "dim", headerTooltip: "When the newest turn behind it happened", valueFormatter: cell => stamp(cell.value) },
      { field: "Turns", width: 50, flex: 0, cellClass: "dim", headerTooltip: "How many turns it came from", valueFormatter: cell => Number(cell.value || 0).toLocaleString() }
    ], answer.rows || [], { pagination: false, defaultColDef: { sortable: false, filter: false, resizable: true } });
    const rows = (answer.rows || []).length;
    $("chunksStatus").textContent = [rows ? `Rows ${chunksPage * 50 + 1}–${chunksPage * 50 + rows}` : "No rows",
      ["Bronze", "Silver", "Gold"].map(tier => `${tier} ${Number((answer.tiers || {})[tier] || 0).toLocaleString()}`).join(" | "),
      chunksSearch ? `Search: ${chunksSearch}` : ""].filter(Boolean).join(" | ");
    $("chunksNewer").disabled = chunksPage === 0; $("chunksOlder").disabled = !chunksMore;
    markUpdated($("chunksStatus"));
  } catch (error) { $("chunksStatus").textContent = "get_chunks failed: " + error.message; }
}

async function foldChunks() {
  $("chunksFold").disabled = true;
  $("chunksSummary").textContent = "Folding chunks";
  try { $("chunksSummary").textContent = (await callTool("start_chunk_fold", {})).message; }
  catch (error) { $("chunksSummary").textContent = "Folding chunks failed: " + error.message; }
  finally { $("chunksFold").disabled = false; }
}

let cachePage = 0, cacheMore = false, cacheSearch = "";

function age(iso) {
  const minutes = Math.max(0, Math.round((Date.now() - new Date(iso).getTime()) / 60000));
  const parts = [[Math.floor(minutes / 1440), "day"], [Math.floor(minutes / 60) % 24, "hour"], [minutes % 60, "minute"]].filter(([count]) => count > 0).slice(0, 2);
  return parts.length ? parts.map(([count, unit]) => `${count} ${unit}${count === 1 ? "" : "s"}`).join(" ") : "just now";
}

async function loadCache() {
  $("cacheStatus").textContent = "Reading get_cache";
  try {
    const answer = await callTool("get_cache", { page: cachePage, search: cacheSearch });
    if (answer.message) { $("cacheStatus").textContent = answer.message; return; }
    cacheMore = !!answer.more;
    const rows = answer.rows || [];
    dataTable($("cacheTable"), [
      { field: "Text", flex: 1, tooltipField: "Text", headerComponent: headerFilter({ title: "Text", value: () => cacheSearch, apply: value => { cacheSearch = value; cachePage = 0; loadCache(); } }) },
      { field: "Created", width: 150, flex: 0, cellClass: "dim", valueFormatter: cell => cell.value ? stamp(cell.value) : "unknown time" },
      { field: "Start", headerName: "Vector", width: 260, flex: 0, cellClass: "dim mono", valueFormatter: cell => cell.value ? cell.value + " …" : "" }
    ], rows, { pagination: false, defaultColDef: { sortable: false, filter: false, resizable: true } });
    const texts = Number(answer.texts || 0), dimensions = rows.length ? Number(rows[0].Dimensions || 0) : 0;
    $("cacheStatus").textContent = [rows.length ? `Rows ${cachePage * 50 + 1}–${cachePage * 50 + rows.length}` : "No rows",
      texts ? `${texts.toLocaleString()} texts, ${dimensions.toLocaleString()} dimensions each` : "Empty",
      texts && answer.newest ? `Newest ${age(answer.newest)}` : "", cacheSearch ? `Search: ${cacheSearch}` : ""].filter(Boolean).join(" | ");
    $("cacheNewer").disabled = cachePage === 0; $("cacheOlder").disabled = !cacheMore;
    markUpdated($("cacheStatus"));
  } catch (error) { $("cacheStatus").textContent = "get_cache failed: " + error.message; }
}

async function checkCache() {
  const text = $("cacheCheckText").value.trim();
  if (!text) { $("cacheCheckResult").textContent = "Write a text first."; return; }
  $("cacheCheck").disabled = true;
  try { $("cacheCheckResult").textContent = (await callTool("get_cache", { check: text })).message; }
  catch (error) { $("cacheCheckResult").textContent = "check_cache failed. " + error.message; }
  finally { $("cacheCheck").disabled = false; }
}

// Logs as the desktop drew it, through get_logs: a page of rows newest first, repeats collapsed with their count and window, the Time heading
// choosing the range, Type and Level each choosing several, Message searching; a row pressed is read whole in the panel under the table; Newer
// and Older page by the oldest row read, and the newest page refreshes itself.
let logsRange = "Last Hour", logsTypes = [], logsLevels = [], logsSearch = "", logsCursors = [], logsOldest = null, logsMore = false, logsChoices = { types: [], levels: [] }, logsTimer = null, logsRows = [];

const logClock = iso => { const at = new Date(iso), two = n => String(n).padStart(2, "0"); return `${at.getFullYear()}-${two(at.getMonth() + 1)}-${two(at.getDate())} ${two(at.getHours())}:${two(at.getMinutes())}:${two(at.getSeconds())}`; };
const logWhen = row => row.count > 1 ? (logClock(row.from).slice(0, 10) === logClock(row.to).slice(0, 10) ? `${logClock(row.from)}–${logClock(row.to).slice(11)}` : `${logClock(row.from)} to ${logClock(row.to)}`) : logClock(row.to);
const logMessage = row => (row.isDetail ? "    " : "") + row.message + (row.count > 1 ? `   [x${row.count}]` : "");
const logLine = row => [logWhen(row), row.type, row.source, row.level, logMessage(row)].join("\t") + (row.detail ? "\n" + row.detail : "");

function logArgs(extra) {
  return Object.assign({ range: logsRange, types: logsTypes.join(","), levels: logsLevels.join(","), search: logsSearch, offsetMinutes: -new Date().getTimezoneOffset() }, extra || {});
}

function showLogDetail(row) {
  $("logDetailHeading").textContent = row ? logMessage(row).trim() : "Press a row to read it whole here.";
  $("logDetailFacts").textContent = row ? [logWhen(row), row.type, row.source && "from " + row.source, row.level, row.activity, row.outcome, row.logId].filter(Boolean).join(" · ") : "";
  $("logDetailText").textContent = row ? row.detail : "";
  $("logDetailCopy").disabled = $("logDetailClose").disabled = !row;
  $("logDetailCopy").onclick = () => row && navigator.clipboard.writeText([logMessage(row).trim(), $("logDetailFacts").textContent, row.detail].filter(Boolean).join("\n"));
}

async function loadLogs(quiet) {
  if (!quiet) $("logsStatus").textContent = "Reading get_logs";
  try {
    const answer = await callTool("get_logs", logArgs(logsCursors.length ? { before: logsCursors[logsCursors.length - 1] } : {}));
    logsRows = answer.rows || [];
    logsOldest = answer.oldest; logsMore = !!answer.more;
    logsChoices = { types: answer.types || [], levels: answer.levels || [] };
    const table = $("logsTable");
    if (table.table) { table.table.destroy(); table.table = null; table.innerHTML = ""; }
    dataTable(table, [
      { field: "to", width: 160, flex: 0, cellClass: "dim", wrapText: true, autoHeight: true, valueGetter: params => logWhen(params.data),
        headerComponent: headerFilter({ title: "Time", always: true, choices: answer.ranges || ["Last Hour", "Today", "Everything"], value: () => logsRange, apply: value => { logsRange = value; logsCursors = []; loadLogs(); } }) },
      { field: "type", width: 80, flex: 0, cellClass: "dim", headerComponent: headerFilter({ title: "Type", multi: () => logsChoices.types, value: () => logsTypes.join(", "), chosen: () => logsTypes, apply: value => { logsTypes = value; logsCursors = []; loadLogs(); } }) },
      { field: "source", headerName: "From", width: 60, flex: 0, cellClass: "dim", tooltipField: "source" },
      { field: "level", width: 70, flex: 0, cellClassRules: { "level-ERROR": params => params.value === "ERROR", "level-WARN": params => params.value === "WARN" },
        headerComponent: headerFilter({ title: "Level", multi: () => logsChoices.levels, value: () => logsLevels.join(", "), chosen: () => logsLevels, apply: value => { logsLevels = value; logsCursors = []; loadLogs(); } }) },
      { field: "message", flex: 4, valueGetter: params => logMessage(params.data), tooltipValueGetter: params => params.data.message,
        headerComponent: headerFilter({ title: "Message", value: () => logsSearch, apply: value => { logsSearch = value; logsCursors = []; loadLogs(); } }) }
    ], logsRows, { pagination: false, defaultColDef: { sortable: false, filter: false, resizable: true }, rowSelection: { mode: "singleRow", checkboxes: false, enableClickSelection: true },
      onRowClicked: event => showLogDetail(event.data) });
    $("logsStatus").textContent = [logsRows.length ? `Rows ${logsRows.length.toLocaleString()}` : "No rows", logsRange,
      logsSearch ? `Search: ${logsSearch}` : "", `Last updated ${new Date().toLocaleTimeString([], { hour: "numeric", minute: "2-digit", second: "2-digit" })}`].filter(Boolean).join(" | ");
    $("logsNewer").disabled = !logsCursors.length; $("logsOlder").disabled = !logsMore;
    markUpdated($("logsStatus"));
  } catch (error) { $("logsStatus").textContent = "get_logs failed: " + error.message; }
  // The newest page reads itself again every 20 seconds while Logs is open, since the table writes on its own clock.
  clearTimeout(logsTimer);
  logsTimer = setTimeout(() => { if ($("logsAuto").checked && !logsCursors.length && !$("page-logs").hidden) loadLogs(true); }, 20000);
}

// Deploy as it stands, read from Logs alone, so whoever ran it, GitHub, eve-service or the desktop, it is watched in one place: the newest run of each
// deployer today, then each step's latest outcome today, failures first.
const DEPLOY_STEP = /^Deploy step (\S+) (.*)$/;
const deployOutcome = row => row.level === "ERROR" || /^failed/.test(DEPLOY_STEP.exec(row.message)[2]) ? "Failed" : /^not run/.test(DEPLOY_STEP.exec(row.message)[2]) ? "Unchanged" : "Done";
let deployTimer = null;

async function loadDeploy(quiet) {
  if (!quiet) $("deployStatus").textContent = "Reading get_logs";
  const read = search => callTool("get_logs", { range: "Today", types: "deploy", search: search, offsetMinutes: -new Date().getTimezoneOffset() });
  try {
    const [steps, github, desktop] = await Promise.all([read("Deploy step"), read("rows done"), read("Deploy All finished")]);
    const latest = new Map();
    (steps.rows || []).filter(row => DEPLOY_STEP.test(row.message)).forEach(row => { const step = DEPLOY_STEP.exec(row.message)[1]; if (!latest.has(step)) latest.set(step, row); });
    const rows = [...latest.entries()].map(([step, row]) => ({ step: step, outcome: deployOutcome(row), when: row.to, source: row.source, message: DEPLOY_STEP.exec(row.message)[2], level: row.level }))
      .sort((one, other) => (one.outcome === "Failed" ? 0 : 1) - (other.outcome === "Failed" ? 0 : 1) || other.when.localeCompare(one.when));
    const run = (name, answer) => { const row = (answer.rows || [])[0]; return `<div><b>${name}</b> <span class="dim">${row ? escapeText(logWhen(row)) : ""}</span> ${row ? escapeText(row.message) : "No run today"}</div>`; };
    $("deployRuns").innerHTML = run("GitHub", github) + run("Desktop", desktop);
    dataTable($("deployTable"), [
      { field: "step", headerName: "Step", flex: 2 },
      { field: "outcome", headerName: "Outcome", width: 100, flex: 0, cellClassRules: { "level-ERROR": params => params.value === "Failed" } },
      { field: "when", headerName: "Time", width: 160, flex: 0, cellClass: "dim", valueGetter: params => logClock(params.data.when) },
      { field: "source", headerName: "From", width: 120, flex: 0, cellClass: "dim" },
      { field: "message", headerName: "Message", flex: 4, tooltipField: "message" }
    ], rows, { pagination: false });
    const failed = rows.filter(row => row.outcome === "Failed").length;
    $("deployStatus").textContent = [`Steps ${rows.length}`, failed ? `${failed} failed` : "", `Last updated ${new Date().toLocaleTimeString([], { hour: "numeric", minute: "2-digit", second: "2-digit" })}`].filter(Boolean).join(" | ");
    markUpdated($("deployStatus"));
  } catch (error) { $("deployStatus").textContent = "get_logs failed: " + error.message; }
  // A deploy writes as it goes, so the page reads itself again every 30 seconds while it is open.
  clearTimeout(deployTimer);
  deployTimer = setTimeout(() => { if (!$("page-deploy").hidden) loadDeploy(true); }, 30000);
}

async function copyLogs(errorsOnly) {
  const button = errorsOnly ? $("logsCopyErrors") : $("logsCopy");
  try {
    const rows = errorsOnly ? ((await callTool("get_logs", logArgs({ levels: "ERROR" }))).rows || []) : logsRows;
    await navigator.clipboard.writeText([...rows].reverse().map(logLine).join("\n"));
    button.title = `Copied ${rows.length.toLocaleString()} rows`;
    $("logsStatus").textContent = `Copied ${rows.length.toLocaleString()} rows`;
  } catch (error) { $("logsStatus").textContent = "Copy failed: " + error.message; }
}

// The dashboard: widgets chosen from every page, each placed where the owner last left it; Add Widget lists those not on it yet, and a widget's ✕
// takes it off. Which are on it, and where, are kept in this browser.
const DASHBOARD_WIDGETS = [
  { id: "dashboardCost", title: "Cost, Last 5 Days, As Billed", about: "Each day's spend by vendor, from Cost", body: "chart", position: { w: 8, h: 6 },
    draw: async () => drawChart($("dashboardCost"), (await callTool("get_cost", { days: 5 })).days) },
  { id: "whatsNew", title: "What's New", about: "The latest releases", body: "fill scroll", position: { w: 4, h: 6 }, draw: async () => drawWhatsNew() },
  { id: "dashboardQueue", title: "Queue", about: "The open items, Eve's and the owner's, most important first", body: "fill scroll", position: { w: 6, h: 4 },
    draw: async () => {
      const answer = await callTool("get_queue_items", {});
      queueYou = answer.you || queueYou;
      const items = (answer.items || []).filter(item => item.status === "Open" || item.status === "Waiting").slice(0, 40);
      $("dashboardQueue").innerHTML = `<div class="pill-area">${items.map(item => `<span class="pill${item.status === "Waiting" ? " pending" : ""}" title="${escapeText(item.description || "")}">${escapeText(item.title)} `
        + `<span class="badge">${escapeText(item.subject || "No Subject")}</span><span class="badge">${escapeText(queueOwnerName(item.owner))}</span></span>`).join("") || "Nothing open."}</div>`;
      $("dashboardQueue").querySelectorAll(".pill").forEach(pill => pill.onclick = () => { location.hash = "#queue"; });
    } },
  { id: "dashboardErrors", title: "Errors, Last Hour", about: "Every error Logs holds from the last hour", body: "fill scroll", position: { w: 6, h: 4 },
    draw: async () => {
      const rows = (await callTool("get_logs", { range: "Last Hour", levels: "ERROR", offsetMinutes: -new Date().getTimezoneOffset() })).rows || [];
      $("dashboardErrors").innerHTML = rows.length ? rows.map(row => `<div class="widget-line"><span class="dim">${escapeText(logWhen(row))}</span> ${escapeText(row.type)} · ${escapeText(logMessage(row))}</div>`).join("") : `<div class="note">No errors in the last hour.</div>`;
    } },
  { id: "dashboardTurn", title: "Latest Turn", about: "The newest turn recorded for you, whole, as Memory's Transcripts draws it", body: "fill scroll", position: { w: 12, h: 6 },
    draw: async () => drawTurn((await callTool("get_transcript_turn", { page: 0 })).turn, $("dashboardTurn")) },
  sourcesWidget("dashboardSources", "all", { position: { w: 8, h: 3 }, draw: async () => drawSources("dashboardSources", "all") }),
  { id: "dashboardChunks", title: "Chunks", about: "How many chunks each tier holds, from Chunks", body: "pill-area", position: { w: 4, h: 2 },
    draw: async () => {
      const tiers = (await callTool("get_chunks", { page: 0 })).tiers || {};
      $("dashboardChunks").innerHTML = ["Bronze", "Silver", "Gold"].map(tier => `<span class="tier-pill tier-${tier}">${tier} ${Number(tiers[tier] || 0).toLocaleString()}</span>`).join(" ");
    } },
  { id: "dashboardBenchmarks", title: "Benchmarks", about: "Each set and where it stands, from Benchmarks", body: "fill scroll", position: { w: 6, h: 4 },
    draw: async () => {
      const sets = (await callTool("list_benchmarks", {})).benchmarks || [];
      $("dashboardBenchmarks").innerHTML = sets.map(set => `<div class="widget-line">${setBadge(set)} ${escapeText(set.title)} <span class="dim">${Number(set.loaded || 0).toLocaleString()} of ${Number(set.published || 0).toLocaleString()} loaded</span></div>`).join("");
    } }
];
const DASHBOARD_DEFAULT = ["dashboardCost", "whatsNew"];

function dashboardChosen() {
  try { const chosen = JSON.parse(localStorage.getItem("maas.dashboard.widgets") || "null"); if (Array.isArray(chosen)) return chosen.filter(id => DASHBOARD_WIDGETS.some(widget => widget.id === id)); }
  catch (error) { /* the default stands */ }
  return [...DASHBOARD_DEFAULT];
}

function saveDashboardChosen(chosen) { try { localStorage.setItem("maas.dashboard.widgets", JSON.stringify(chosen)); } catch (error) { /* kept for this visit */ } }

function changeDashboard(chosen) {
  saveDashboardChosen(chosen);
  dashboard = null;
  $("widgetPicker").hidden = true;
  loadDashboard();
}

function drawWidgetPicker() {
  const chosen = dashboardChosen();
  const offered = DASHBOARD_WIDGETS.filter(widget => !chosen.includes(widget.id));
  $("widgetPicker").innerHTML = offered.length ? offered.map(widget => `<div class="widget-offer"><div><b>${escapeText(widget.title)}</b><div class="dim">${escapeText(widget.about)}</div></div>`
    + `<button class="std small accent" data-add="${widget.id}"><span class="mdl">&#xE710;</span>Add</button></div>`).join("") : `<div class="note">Every widget is on the dashboard.</div>`;
  $("widgetPicker").querySelectorAll("[data-add]").forEach(button => button.onclick = () => changeDashboard(dashboardChosen().concat(button.dataset.add)));
}

async function loadDashboard() {
  const chosen = dashboardChosen();
  const widgets = chosen.map(id => DASHBOARD_WIDGETS.find(widget => widget.id === id))
    .map(widget => Object.assign({}, widget, { remove: id => changeDashboard(dashboardChosen().filter(each => each !== id)) }));
  if (!dashboard) dashboard = addWidgets($("dashboard"), "maas.dashboard", widgets);
  await Promise.all(widgets.map(async widget => {
    const status = $(widget.id + "Status");
    try { await widget.draw(); if (status) status.textContent = ""; }
    catch (error) { if (status) status.textContent = "Not read: " + error.message; }
  }));
  markUpdated($("dashboard"));
}

// The Queue: each open item of the chosen owner and subject, most important first, through get_queue_items, in a box per subject that expands and
// collapses; an item pressed opens in the details pane at the right, whose width is dragged by the bar between them, its fields saved and its
// history read there; dragged onto another, an item takes that one's position and parent; a child sits under its parent, indented.
let queueAll = [], queueDone = [], queueItems = [], queueOpen = null, queueYou = "";
// The Queue as a protocol's own page: its states, To Do, Pending and Done, are its children in the side bar, and whose queue shows is whom the
// person is acting as in the header, themselves or Eve, so each empties their own.
const queueMe = () => (tokenClaims().email || tokenClaims().name || "Me").split("@")[0];
const queueOwnerName = owner => owner === "Eve" ? "Eve" : owner === queueYou || owner === "Owner" ? queueMe() : owner;
const queueWho = savedBy => !savedBy || savedBy.toLowerCase() === "eve" ? "Eve" : savedBy === queueYou ? queueMe() : savedBy;
let queueState = "todo";

// A subject reads as resources are named, lowercase and hyphenated, so an older "Web Interface" and a newer "web-interface" are one box.
const NO_SUBJECT = "no-subject";
const queueSubjectName = text => (text || "").toLowerCase().split(/[\s_-]+/).filter(Boolean).join("-");
const queueSubjectOf = item => queueSubjectName(item.subject) || NO_SUBJECT;
const queueStored = (key, fallback) => { try { return JSON.parse(localStorage.getItem(key) || "null") ?? fallback; } catch (error) { return fallback; } };
const queueStore = (key, value) => { try { localStorage.setItem(key, JSON.stringify(value)); } catch (error) { /* kept for this visit */ } };

// Where an item is drawn: under the first open item it waits on, else under its parent, else at the top of its subject.
function queueParentOf(item, ids) {
  const blocker = (item.waitsOn || []).find(id => ids.has(id));
  if (blocker) return blocker;
  return item.parentId && ids.has(item.parentId) ? item.parentId : "";
}

// One subject's items in reading order: each with no parent among them, by position, then its children beneath it, to any depth.
// The order within each parent, as Sort is set: by priority as the queue stands, by the day due with undated items last, or newest change first.
const queueOrder = () => {
  const sort = $("queueSort").value;
  if (sort === "due") return (a, b) => (a.due || "9999").localeCompare(b.due || "9999") || a.priority - b.priority;
  if (sort === "changed") return (a, b) => b.savedAt.localeCompare(a.savedAt);
  return (a, b) => a.priority - b.priority;
};

function queueTree(items) {
  const ids = new Set(items.map(item => item.itemId));
  const ordered = [];
  const walk = (parentId, depth) => items.filter(item => queueParentOf(item, ids) === parentId).sort(queueOrder())
    .forEach(item => { ordered.push({ item: item, depth: depth }); walk(item.itemId, depth + 1); });
  walk("", 0);
  return ordered;
}

function drawQueueFilter() {
  const subjects = [...new Set(queueAll.map(queueSubjectOf))].sort((a, b) => a === NO_SUBJECT ? 1 : b === NO_SUBJECT ? -1 : a.localeCompare(b));
  const chosen = $("queueSubjectFilter").value;
  $("queueSubjectFilter").innerHTML = `<option value="">all</option>` + subjects.map(subject => `<option>${escapeText(subject)}</option>`).join("");
  $("queueSubjectFilter").value = subjects.includes(chosen) ? chosen : "";
}

function drawQueue() {
  const all = new Set(queueAll.map(item => item.itemId));
  const parents = new Set(queueAll.map(item => queueParentOf(item, all)).filter(Boolean));
  const collapsed = new Set(queueStored("maas.queue.collapsed", []));
  const badge = (text, kind, title) => `<span class="badge${kind ? " " + kind : ""}"${title ? ` title="${escapeText(title)}"` : ""}>${escapeText(text)}</span>`;
  const subjects = [...new Set(queueItems.map(queueSubjectOf))].sort((a, b) => a === NO_SUBJECT ? 1 : b === NO_SUBJECT ? -1 : a.localeCompare(b));
  $("queueRows").innerHTML = subjects.map(subject => {
    const items = queueItems.filter(item => queueSubjectOf(item) === subject);
    const open = !collapsed.has(subject);
    const rows = open ? queueTree(items).map(({ item, depth }) => {
      const pending = (item.waitsOn || []).some(id => all.has(id));
      const late = item.due && item.due < new Date().toISOString().slice(0, 10) && item.status !== "Done";
      const dueBadge = item.due ? badge("Due " + new Date(item.due + "T12:00").toLocaleDateString([], { month: "short", day: "numeric" }), late ? "late" : "due", "Due " + item.due) : "";
      const badges = [dueBadge, badge(queueOwnerName(item.owner), "", "Owner"), item.status !== "Open" ? badge(item.status, "status", item.waitingOn) : "", pending ? badge("Pending Dependency", "", "") : "",
        item.savedAt ? badge(new Date(item.savedAt).toLocaleDateString([], { month: "short", day: "numeric" }), "", "Last changed " + new Date(item.savedAt).toLocaleString()) : ""].join("");
      return `<div class="queue-row${depth === 0 ? " top" : ""}" style="margin-left:${depth * 22}px; padding-left:${depth ? 8 : 0}px"><span class="pill${parents.has(item.itemId) ? " parent" : ""}${pending ? " pending" : ""}${item.itemId === queueOpen ? " chosen" : ""}" draggable="true" data-id="${escapeText(item.itemId)}" title="${escapeText(item.description || "")}">${escapeText(item.title)} ${badges}</span></div>`;
    }).join("") : "";
    return `<div class="subject-box"><div class="subject-head" data-subject="${escapeText(subject)}"><span class="chevron">${open ? "▾" : "▸"}</span>${escapeText(subject)}</div>${open ? `<div class="subject-body">${rows}</div>` : ""}</div>`;
  }).join("") || "Nothing open.";
  $("queueRows").querySelectorAll(".subject-head").forEach(head => head.onclick = () => {
    const now = new Set(queueStored("maas.queue.collapsed", []));
    if (now.has(head.dataset.subject)) now.delete(head.dataset.subject); else now.add(head.dataset.subject);
    queueStore("maas.queue.collapsed", [...now]);
    drawQueue();
  });
  $("queueRows").querySelectorAll(".pill[data-id]").forEach(pill => {
    pill.onclick = () => openQueueDetail(pill.dataset.id);
    pill.ondragstart = event => event.dataTransfer.setData("text/plain", pill.dataset.id);
    pill.ondragend = () => $("queueRows").querySelectorAll(".over").forEach(each => each.classList.remove("over"));
    const into = event => event.offsetX > pill.clientWidth * .6;
    pill.ondragover = event => { event.preventDefault(); pill.classList.toggle("over", !into(event)); pill.classList.toggle("over-into", into(event)); };
    pill.ondragleave = () => pill.classList.remove("over", "over-into");
    pill.ondrop = event => { event.preventDefault(); pill.classList.remove("over", "over-into"); dropQueueItem(event.dataTransfer.getData("text/plain"), pill.dataset.id, into(event)); };
  });
  $("queueRows").querySelectorAll(".subject-head").forEach(head => {
    head.ondragover = event => { event.preventDefault(); head.classList.add("over"); };
    head.ondragleave = () => head.classList.remove("over");
    head.ondrop = event => { event.preventDefault(); head.classList.remove("over"); dropQueueOnSubject(event.dataTransfer.getData("text/plain"), head.dataset.subject); };
  });
}

function showQueueDetail() {
  $("queueDetail").hidden = $("queueSplitter").hidden = false;
  $("queueSplit").style.gridTemplateColumns = `minmax(0, 1fr) 6px ${queueStored("maas.queue.detailWidth", 420)}px`;
}

function showQueueEmpty() {
  showQueueDetail();
  $("queueDetail").innerHTML = `<div class="dim">Press an item to see it here, or Add one.</div>`;
}

// An item pressed shows in the details pane: its fields, saved as one new row, and its history, every row it has had, newest first.
async function openQueueDetail(itemId) {
  const item = queueAll.concat(queueDone).find(each => each.itemId === itemId);
  if (!item) return;
  queueOpen = itemId;
  drawQueue();
  showQueueDetail();
  const field = (label, inner) => `<label class="detail-field"><span>${label}</span>${inner}</label>`;
  $("queueDetail").innerHTML = `<div class="detail-head"><span class="detail-title">${escapeText(item.title)}</span><button class="std small" id="queueDetailClose" title="Close the details"><span class="mdl">&#xE711;</span></button></div>`
    + field("Title", `<input id="queueTitle" value="${escapeText(item.title)}">`)
    + field("Subject", `<input id="queueSubject" value="${escapeText(item.subject || "")}" placeholder="Lowercase and hyphenated, such as web-interface">`)
    + field("Owner", `<select id="queueOwner"><option value="Eve"${item.owner === "Eve" ? " selected" : ""}>Eve</option><option value="${escapeText(queueYou || "Owner")}"${item.owner !== "Eve" ? " selected" : ""}>${escapeText(queueMe())}</option></select>`)
    + field("Due", `<input id="queueDue" type="date" value="${escapeText(item.due || "")}">`)
    + field("Status", `<select id="queueStatusPick">${["Open", "Waiting", "Done", "Dropped"].map(status => `<option${status === item.status ? " selected" : ""}>${status}</option>`).join("")}</select>`)
    + field("Waiting On", `<input id="queueWaitingOn" value="${escapeText(item.waitingOn || "")}" placeholder="Why it waits and on whom">`)
    + field("Description", `<textarea id="queueDescription" rows="5">${escapeText(item.description || "")}</textarea>`)
    + `<div class="detail-buttons"><button class="std accent" id="queueSave"><span class="mdl">&#xE74E;</span>Save</button><span class="dim" id="queueDetailStatus"></span></div>`
    + `<div class="detail-section">Comments</div><div id="queueComments" class="dim">Reading its comments</div>`
    + `<textarea id="queueComment" class="comment-box" rows="3" placeholder="A comment, or why you approve it"></textarea>`
    + `<div class="detail-buttons"><button class="std" id="queueCommentSave"><span class="mdl">&#xE8BD;</span>Comment</button>`
    + `<button class="std approve" id="queueApprove" title="Approve it: marked Done, with your comment as the reason"><span class="mdl">&#xE73E;</span>Approve</button></div>`
    + `<div class="detail-section">History</div><div id="queueHistory" class="dim">Reading its history</div>`;
  $("queueDetailClose").onclick = () => { queueOpen = null; showQueueEmpty(); drawQueue(); };
  $("queueSave").onclick = () => saveQueueItem({ itemId: itemId, title: $("queueTitle").value.trim(), subject: $("queueSubject").value.trim(), owner: $("queueOwner").value, due: $("queueDue").value,
    description: $("queueDescription").value, status: $("queueStatusPick").value, waitingOn: $("queueWaitingOn").value }, true);
  $("queueCommentSave").onclick = () => { const comment = $("queueComment").value.trim(); if (comment) saveQueueItem({ itemId: itemId, comment: comment }, true); };
  $("queueApprove").onclick = () => saveQueueItem({ itemId: itemId, status: "Done", comment: "Approved" + ($("queueComment").value.trim() ? ": " + $("queueComment").value.trim() : "") }, true);
  try {
    const history = ((await callTool("get_queue_items", { itemId: itemId })).history || []).slice().reverse();
    if (queueOpen !== itemId) return;
    const comments = history.filter(row => row.comment);
    $("queueComments").innerHTML = comments.map(row => `<div class="comment${row.comment.startsWith("Approved") ? " approved" : ""}"><div class="comment-head">`
      + `${row.comment.startsWith("Approved") ? `<span class="state-badge done">APPROVED</span> ` : ""}<b>${escapeText(queueWho(row.savedBy))}</b> <span class="when">${escapeText(new Date(row.savedAt).toLocaleString())}</span></div>`
      + `<div class="comment-text">${escapeText(row.comment.replace(/^Approved:? ?/, "") || (row.comment.startsWith("Approved") ? "" : row.comment))}</div></div>`).join("") || "No comments yet.";
    $("queueHistory").innerHTML = history.map((row, index) => {
      const before = history[index + 1];
      const changed = before ? ["title", "subject", "owner", "due", "status", "waitingOn", "description", "priority", "parentId"].filter(key => JSON.stringify(row[key]) !== JSON.stringify(before[key])) : [];
      return `<div class="history-row"><span class="when">${escapeText(new Date(row.savedAt).toLocaleString())}</span> ${escapeText(queueWho(row.savedBy))} ${before ? (changed.length ? "changed " + changed.join(", ") : row.comment ? "commented" : "saved unchanged") : "added it"}`
        + `${changed.includes("status") ? ` to ${escapeText(row.status)}` : ""}${changed.includes("owner") ? `, passed to ${escapeText(queueOwnerName(row.owner))}` : ""}</div>`;
    }).join("") || "No history.";
  } catch (error) { $("queueHistory").textContent = "get_queue_items failed: " + error.message; }
}

// An item dropped on the left of another takes the position just before it, under the same parent; dropped on its right end it becomes the
// last of that one's children. Either way it takes the target's subject, and only the moved item gets a new row.
function dropQueueItem(movedId, targetId, into) {
  if (!movedId || movedId === targetId) return;
  const ids = new Set(queueAll.map(item => item.itemId));
  const parentOf = item => item.parentId && ids.has(item.parentId) ? item.parentId : "";
  const target = queueAll.find(item => item.itemId === targetId);
  const moved = queueAll.find(item => item.itemId === movedId);
  if (!target || !moved) return;
  for (let parent = into ? targetId : parentOf(target); parent; parent = parentOf(queueAll.find(item => item.itemId === parent)))
    if (parent === movedId) return;
  const change = { itemId: movedId };
  const newParent = into ? targetId : parentOf(target);
  if (into) {
    const children = queueAll.filter(item => parentOf(item) === targetId && item.itemId !== movedId);
    change.priority = children.reduce((highest, item) => Math.max(highest, item.priority), target.priority) + 1;
  } else {
    const siblings = queueAll.filter(item => parentOf(item) === parentOf(target) && item.itemId !== movedId).sort((a, b) => a.priority - b.priority);
    const index = siblings.indexOf(target);
    const before = index > 0 ? siblings[index - 1].priority : target.priority - 1;
    change.priority = (before + target.priority) / 2;
  }
  if (parentOf(moved) !== newParent) change.parentId = newParent;
  if (queueSubjectOf(moved) !== queueSubjectOf(target)) change.subject = target.subject;
  saveQueueItem(change);
}

// An item dropped on a subject's heading moves to that subject, at its top level and last.
function dropQueueOnSubject(movedId, subject) {
  const moved = queueAll.find(item => item.itemId === movedId);
  if (!moved || subject === NO_SUBJECT) return;
  const last = queueAll.reduce((highest, item) => Math.max(highest, item.priority), 0);
  const change = { itemId: movedId, priority: last + 1 };
  if (moved.parentId) change.parentId = "";
  if (queueSubjectOf(moved) !== subject) change.subject = subject;
  saveQueueItem(change);
}

async function saveQueueItem(change, fromDetail) {
  const line = fromDetail ? $("queueDetailStatus") : $("queueStatus");
  line.textContent = "Saving";
  try {
    const answer = await callTool("set_queue_item", change);
    line.textContent = answer.saved ? "Saved " + new Date().toLocaleTimeString() : answer.message;
    await loadQueue();
    if (answer.saved && fromDetail) openQueueDetail(change.itemId || (answer.item && answer.item.itemId));
  } catch (error) {
    line.textContent = "set_queue_item failed: " + error.message;
  }
}

function showQueueFiltered() {
  const subject = $("queueSubjectFilter").value;
  // To Do is what is open, Pending what waits, Done what was finished or dropped, newest first, so the emptied queue can be read back.
  const pool = queueState === "done" ? queueDone : queueAll.filter(item => queueState === "pending" ? item.status === "Waiting" : item.status !== "Waiting");
  // Time narrows to what changed in the last day, week or month, by when each item was last saved.
  const days = Number($("queueTimeFilter").value || 0);
  const since = days ? Date.now() - days * 86400000 : 0;
  queueItems = pool.filter(item => (!subject || queueSubjectOf(item) === subject) && (!since || new Date(item.savedAt).getTime() >= since)
    && (actingEve() ? item.owner === "Eve" : item.owner !== "Eve"));
  drawQueue();
}

async function loadQueue() {
  if (!queueOpen && !$("queueNew")) showQueueEmpty();
  $("queueStatus").textContent = "Reading get_queue_items";
  try {
    const answer = await callTool("get_queue_items", {});
    queueYou = answer.you || "";
    queueAll = (answer.items || []).filter(item => item.status !== "Done" && item.status !== "Dropped");
    queueDone = (answer.items || []).filter(item => item.status === "Done" || item.status === "Dropped").sort((a, b) => b.savedAt.localeCompare(a.savedAt));
    drawQueueFilter();
    showQueueFiltered();
    if (queueOpen && !queueAll.concat(queueDone).some(item => item.itemId === queueOpen)) queueOpen = null;
    if (!queueOpen && !$("queueNew")) showQueueEmpty();
    $("queueStatus").textContent = ""; markUpdated($("queueStatus"));
  } catch (error) {
    $("queueStatus").textContent = "get_queue_items failed: " + error.message;
  }
}

// A new item is written in the details pane, its subject the one chosen at the bar if any, its owner whom the person is acting as.
function addQueueItem() {
  queueOpen = null;
  drawQueue();
  showQueueDetail();
  const chosen = $("queueSubjectFilter").value;
  const field = (label, inner) => `<label class="detail-field"><span>${label}</span>${inner}</label>`;
  $("queueDetail").innerHTML = `<div class="detail-head" id="queueNew"><span class="detail-title">New Item</span><button class="std small" id="queueDetailClose" title="Close without adding"><span class="mdl">&#xE711;</span></button></div>`
    + field("Title", `<input id="queueTitle" placeholder="What the item is">`)
    + field("Subject", `<input id="queueSubject" value="${escapeText(chosen && chosen !== NO_SUBJECT ? chosen : "")}" placeholder="Lowercase and hyphenated, such as web-interface">`)
    + field("Owner", `<select id="queueOwner"><option value="Eve"${actingEve() ? " selected" : ""}>Eve</option><option value="${escapeText(queueYou || "Owner")}"${actingEve() ? "" : " selected"}>${escapeText(queueMe())}</option></select>`)
    + field("Due", `<input id="queueDue" type="date">`)
    + field("Description", `<textarea id="queueDescription" rows="5"></textarea>`)
    + `<div class="detail-buttons"><button class="std accent" id="queueSave"><span class="mdl">&#xE710;</span>Add</button><span class="dim" id="queueDetailStatus"></span></div>`;
  $("queueTitle").focus();
  $("queueDetailClose").onclick = showQueueEmpty;
  $("queueSave").onclick = () => {
    const title = $("queueTitle").value.trim(), subject = $("queueSubject").value.trim();
    if (!title || !subject) { $("queueDetailStatus").textContent = "A title and a two-word subject are needed"; return; }
    const last = queueAll.reduce((highest, item) => Math.max(highest, item.priority), 0);
    saveQueueItem({ title: title, subject: subject, owner: $("queueOwner").value, due: $("queueDue").value, description: $("queueDescription").value, priority: last + 1 }, true);
  };
}

// The bar between the list and the details pane, dragged to make the pane wider or narrower; the width is kept in this browser.
function dragQueueSplitter(event) {
  event.preventDefault();
  const right = $("queueSplit").getBoundingClientRect().right;
  const move = moved => { const width = Math.max(260, Math.min(right - moved.clientX, $("queueSplit").clientWidth - 260)); queueStore("maas.queue.detailWidth", Math.round(width)); showQueueDetail(); };
  const stop = () => { document.removeEventListener("mousemove", move); document.removeEventListener("mouseup", stop); };
  document.addEventListener("mousemove", move);
  document.addEventListener("mouseup", stop);
}

// The side bar as the owner arranges it, always: an item or group dragged by its grip to another place, a name double-pressed to rename it,
// groups added; kept in this browser. The Dashboard stays first, and a page the arrangement does not name joins its own group.
function navArrangement() {
  let saved = null;
  try { saved = JSON.parse(localStorage.getItem("maas.nav") || "null"); } catch (error) { saved = null; }
  const visible = PAGES.filter(page => page.group !== "Footer");
  const arrangement = saved && Array.isArray(saved.sections) ? saved : { sections: [{ name: "", items: visible.filter(page => page.group === "").map(page => page.id) }]
    .concat(GROUPS.map(group => ({ name: group, items: visible.filter(page => page.group === group).map(page => page.id) }))), names: {} };
  const placed = new Set(arrangement.sections.flatMap(section => section.items));
  arrangement.sections.forEach(section => section.items = section.items.filter(id => visible.some(page => page.id === id) && id !== "dashboard"));
  visible.filter(page => !placed.has(page.id) && page.id !== "dashboard").forEach(page => {
    const home = arrangement.sections.find(section => section.name === page.group) || arrangement.sections[0];
    home.items.push(page.id);
  });
  if (!arrangement.sections.length || arrangement.sections[0].name !== "") arrangement.sections.unshift({ name: "", items: [] });
  arrangement.names = arrangement.names || {};
  return arrangement;
}

function saveNavArrangement(arrangement) { try { localStorage.setItem("maas.nav", JSON.stringify(arrangement)); } catch (error) { /* kept for this visit */ } }
const navName = (arrangement, id) => arrangement.names[id] || PAGES.find(page => page.id === id).name;
const navPlace = () => { const [id, child] = location.hash.slice(1).split("/"); return { id: id, child: child || "" }; };

// Which group or page with tabs is open: the one holding the page shown, until another is pressed open or this one pressed shut.
let navOpen = "";
const navKeyOf = (arrangement, id) => {
  const page = PAGES.find(each => each.id === id);
  if (page && page.children) return "page:" + id;
  const index = arrangement.sections.findIndex(section => section.name && section.items.includes(id));
  return index < 0 ? "" : "group:" + arrangement.sections[index].name;
};

function drawNav(current) {
  const arrangement = navArrangement();
  const place = navPlace();
  const childOrder = page => {
    const kept = (arrangement.children || {})[page.id] || [];
    const known = (page.children || []).map(([id]) => id);
    return kept.filter(id => known.includes(id)).concat(known.filter(id => !kept.includes(id))).map(id => page.children.find(([each]) => each === id));
  };
  const children = page => childOrder(page).map(([id, name], index) => {
    const on = page.id === current.id && (place.child === id || (!place.child && index === 0));
    return `<div class="nav-child" data-child="${id}"><span class="grip" draggable="true" title="Drag to move">⋮⋮</span><a href="#${page.id}/${id}" class="child${on ? " current" : ""}" draggable="false">${escapeText(name)}</a></div>`;
  }).join("");
  const item = (id, top) => {
    const page = PAGES.find(each => each.id === id);
    const open = navOpen === "page:" + id;
    const chevron = page.children ? `<span class="chevron">${open ? "&#xE70E;" : "&#xE70D;"}</span>` : "";
    return `<div class="nav-item${top ? "" : " in-group"}${page.children ? " nav-box" + (open ? " open" : "") : ""}" data-page="${id}"><span class="grip" draggable="true" title="Drag to move">⋮⋮</span><a href="#${id}" draggable="false" data-name="${id}" data-open="page:${id}" class="${top ? "top" : ""}${id === current.id && !page.children ? " current" : ""}"><span>${escapeText(navName(arrangement, id))}</span>${chevron}</a>${page.children && open ? children(page) : ""}</div>`;
  };
  $("nav").innerHTML = `<a href="#dashboard" class="top pinned${current.id === "dashboard" ? " current" : ""}">${escapeText(navName(arrangement, "dashboard"))}</a>`
    + arrangement.sections.map((section, index) =>
      (section.name ? `<div class="nav-box${navOpen === "group:" + section.name ? " open" : ""}" data-box="${index}"><div class="group" data-section="${index}" data-open="group:${escapeText(section.name)}"><span class="grip" draggable="true" title="Drag to move">⋮⋮</span><span class="group-name" title="Double-press to rename">${escapeText(section.name)}</span><span class="chevron">${navOpen === "group:" + section.name ? "&#xE70E;" : "&#xE70D;"}</span></div>` : "")
      + `<div class="nav-section" data-section="${index}"${section.name && navOpen !== "group:" + section.name ? " hidden" : ""}>${section.items.map(id => item(id, section.name === "")).join("")}</div>`
      + (section.name ? `</div>` : "")).join("")
    + `<div class="nav-tools"><button class="link" id="navAddGroup">+ Group</button><button class="link" id="navReset">Reset</button></div>`
    + `<img class="nav-mark" src="${EVE_MARK_WHITE}" alt="Eve"><div id="navUpdated">${escapeText((document.querySelector(".page:not([hidden]) [data-updated]") || {}).textContent || "")}</div>`
    + `<a href="#settings" class="settings-link${current.id === "settings" ? " current" : ""}"><span class="mdl">&#xE713;</span>Settings</a>`;
  const collect = () => {
    const next = { sections: [], names: arrangement.names, children: {} };
    $("nav").querySelectorAll(".nav-item").forEach(element => {
      const kids = [...element.querySelectorAll(".nav-child")].map(child => child.dataset.child);
      if (kids.length) next.children[element.dataset.page] = kids;
    });
    $("nav").querySelectorAll(".nav-section").forEach(sectionElement => {
      const index = Number(sectionElement.dataset.section);
      const head = $("nav").querySelector(`.group[data-section="${index}"]`);
      next.sections.push({ name: head ? head.querySelector(".group-name").textContent.trim() : "", items: [...sectionElement.querySelectorAll(".nav-item")].map(element => element.dataset.page) });
    });
    return next;
  };
  const rename = (element, done) => {
    element.contentEditable = "true"; element.focus();
    document.getSelection().selectAllChildren(element);
    element.onkeydown = event => { if (event.key === "Enter") { event.preventDefault(); element.blur(); } if (event.key === "Escape") drawNav(current); };
    element.onblur = () => { element.contentEditable = "false"; done(element.textContent.trim()); };
  };
  $("nav").querySelectorAll("a[data-name], a.pinned").forEach(link => link.ondblclick = event => {
    event.preventDefault();
    const id = link.dataset.name || "dashboard";
    rename(link, name => { const next = collect(); if (name) next.names[id] = name; saveNavArrangement(next); drawNav(current); });
  });
  $("nav").querySelectorAll(".group-name").forEach(name => name.ondblclick = () => rename(name, () => { saveNavArrangement(collect()); drawNav(current); }));
  const toggle = key => { navOpen = navOpen === key ? "" : key; drawNav(current); };
  $("nav").querySelectorAll(".group").forEach(head => head.onclick = event => { if (!event.target.matches(".grip, [contenteditable='true']")) toggle(head.dataset.open); });
  // A page with tabs pressed opens as it is shown; pressed again while open, it collapses and the page stays.
  $("nav").querySelectorAll(".nav-box > a[data-open]").forEach(link => link.onclick = event => { if (navOpen === link.dataset.open) { event.preventDefault(); toggle(link.dataset.open); } });
  let dragged = null;
  $("nav").querySelectorAll(".group").forEach(head => {
    const grip = head.querySelector(".grip");
    const box = head.parentNode;
    grip.ondragstart = event => { event.stopPropagation(); dragged = box; box.classList.add("dragging"); event.dataTransfer.setDragImage(box, 0, 0); };
    grip.ondragend = () => { box.classList.remove("dragging"); dragged = null; saveNavArrangement(collect()); drawNav(current); };
    box.ondragover = event => {
      if (!dragged || dragged === box || !dragged.dataset.box) return;
      event.preventDefault();
      box.parentNode.insertBefore(dragged, box);
    };
  });
  $("nav").querySelectorAll(".nav-child").forEach(element => {
    const grip = element.querySelector(".grip");
    grip.ondragstart = event => { event.stopPropagation(); dragged = element; element.classList.add("dragging"); event.dataTransfer.setDragImage(element, 0, 0); };
    grip.ondragend = () => { element.classList.remove("dragging"); dragged = null; saveNavArrangement(collect()); drawNav(current); };
    element.ondragover = event => { event.preventDefault(); event.stopPropagation(); if (dragged && dragged !== element && dragged.classList.contains("nav-child") && dragged.parentNode === element.parentNode) element.parentNode.insertBefore(dragged, element); };
  });
  $("nav").querySelectorAll(".nav-item").forEach(element => {
    const grip = element.querySelector(":scope > .grip");
    grip.ondragstart = event => { dragged = element; element.classList.add("dragging"); event.dataTransfer.setDragImage(element, 0, 0); };
    grip.ondragend = () => { element.classList.remove("dragging"); dragged = null; saveNavArrangement(collect()); drawNav(current); };
    element.ondragover = event => { event.preventDefault(); if (dragged && dragged !== element && dragged.classList.contains("nav-item")) element.parentNode.insertBefore(dragged, element); };
  });
  $("nav").querySelectorAll(".nav-section").forEach(section => section.ondragover = event => { event.preventDefault(); if (dragged && dragged.classList.contains("nav-item") && !section.contains(dragged)) section.appendChild(dragged); });
  $("navAddGroup").onclick = () => { const next = collect(); next.sections.push({ name: "New Group", items: [] }); saveNavArrangement(next); drawNav(current); };
  $("navReset").onclick = () => { try { localStorage.removeItem("maas.nav"); } catch (error) { /* nothing kept */ } drawNav(current); };
}

function openPage() {
  const place = navPlace();
  const current = PAGES.find(page => page.id === place.id) || PAGES[0];
  PAGES.forEach(page => $("page-" + page.id).hidden = page !== current);
  navOpen = navKeyOf(navArrangement(), current.id);
  drawNav(current);
  if (current.open) current.open(place.child); else current.load();
}

function show() {
  const signedIn = !!token();
  $("signedOut").hidden = signedIn;
  $("signedIn").hidden = !signedIn;
  $("person").textContent = signedIn ? personName() : "Sign In";
  $("acting").textContent = signedIn ? actingAs() : "nothing is captured until you sign in";
  $("buildLink").hidden = !"__BUILD__".length;
  if (signedIn) openPage();
}

window.addEventListener("hashchange", () => { if (token()) openPage(); });

$("acting").onclick = () => { if (!token()) return; $("actingMe").textContent = tokenClaims().email || "Me"; $("actingMenu").hidden = !$("actingMenu").hidden; };
const chooseActing = eve => {
  sessionStorage.setItem("maas.actingEve", eve ? "1" : "0");
  $("actingMenu").hidden = true;
  $("acting").textContent = actingAs();
  if (location.hash.startsWith("#queue")) { queueOpen = null; showQueueEmpty(); showQueueFiltered(); }
};
$("actingMe").onclick = () => chooseActing(false);
$("actingEve").onclick = () => chooseActing(true);
$("person").onclick = () => { if (token()) $("personMenu").hidden = !$("personMenu").hidden; else signIn(); };
$("signOut").onclick = signOut;
$("refresh").onclick = loadCost;
$("range").onchange = loadCost;
$("logsRefresh").onclick = () => loadLogs();
$("deployRefresh").onclick = () => loadDeploy();
$("dashboardAdd").onclick = () => { $("widgetPicker").hidden = !$("widgetPicker").hidden; if (!$("widgetPicker").hidden) drawWidgetPicker(); };
$("logsCopy").onclick = () => copyLogs(false);
$("logsCopyErrors").onclick = () => copyLogs(true);
$("logsNewer").onclick = () => { if (logsCursors.length) { logsCursors.pop(); loadLogs(); } };
$("logsOlder").onclick = () => { if (logsMore && logsOldest) { logsCursors.push(logsOldest); loadLogs(); } };
$("logsAuto").onchange = () => { if ($("logsAuto").checked) loadLogs(); };
$("logDetailClose").onclick = () => showLogDetail(null);
$("turnRefresh").onclick = () => loadTurn();
$("turnNewer").onclick = () => { if (turnPage > 0) { turnPage--; loadTurn(); } };
$("turnOlder").onclick = () => { if (turnMore) { turnPage++; loadTurn(); } };
$("turnSearch").onchange = () => { turnPage = 0; loadTurn(); };
$("turnAuto").onchange = () => { if ($("turnAuto").checked) loadTurn(); };
$("turnCopy").onclick = () => { if (turnShown) navigator.clipboard.writeText(`${turnWhen(turnShown.timestamp)}\t${turnShown.prompt.text}\t${turnShown.response.text}`); };
$("graphGo").onclick = loadGraph;
$("graphSearch").onkeydown = event => { if (event.key === "Enter") loadGraph(); };
$("graphCollapse").onclick = $("graphSideName").onclick = () => {
  const collapsed = $("opGraph").classList.toggle("collapsed");
  try { localStorage.setItem("maas.graph.collapsed", String(collapsed)); } catch (error) { /* the choice lasts the visit */ }
};
$("chunksFold").onclick = foldChunks;
$("chunksNewer").onclick = () => { if (chunksPage > 0) { chunksPage--; loadChunks(); } };
$("chunksOlder").onclick = () => { if (chunksMore) { chunksPage++; loadChunks(); } };
$("cacheNewer").onclick = () => { if (cachePage > 0) { cachePage--; loadCache(); } };
$("cacheOlder").onclick = () => { if (cacheMore) { cachePage++; loadCache(); } };
$("cacheCheck").onclick = checkCache;
$("cacheCheckText").onkeydown = event => { if (event.key === "Enter") checkCache(); };
$("evaluationTabs").querySelectorAll("button").forEach(button => button.onclick = () => openEvaluationTab(button.dataset.tab));
$("evaluationsRefresh").onclick = loadEvaluations;
$("benchmarkTabs").querySelectorAll("button").forEach(button => button.onclick = () => openBenchmarkTab(button.dataset.tab));
$("benchmarksRefresh").onclick = () => { benchmarkList = []; loadBenchmarks(); };
document.querySelectorAll("#benchmarkSets [data-step]").forEach(button => button.onclick = () => runBenchmarkStep(button.dataset.step));
$("questionsRefresh").onclick = () => loadQuestions();
$("questionsFlavor").onchange = () => { questionsPage = 0; loadQuestions(); };
$("questionsSearch").onchange = () => { questionsPage = 0; loadQuestions(); };
$("questionsUncontested").onchange = $("questionsContested").onchange = () => { questionsPage = 0; loadQuestions(); };
$("questionsPrevious").onclick = () => { if (questionsPage > 0) { questionsPage--; loadQuestions(); } };
$("questionsNext").onclick = () => { if (questionsPage + 1 < questionsPages) { questionsPage++; loadQuestions(); } };
$("questionSetsFlavor").onchange = () => { $("questionSetsVersion").innerHTML = ""; loadQuestionSets(); };
$("questionSetsVersion").onchange = () => loadQuestionSets();
$("questionSetsRefresh").onclick = () => loadQuestionSets();
$("questionSetsNew").onclick = newQuestionSetVersion;
$("configureTabs").querySelectorAll("button").forEach(button => button.onclick = () => openConfigureTab(button.dataset.tab));
$("addInstruction").onclick = () => { const text = $("newInstruction").value.trim(); if (!text) return; $("newInstruction").value = ""; saveInstruction({ text: text }); };
$("newInstruction").onkeydown = event => { if (event.key === "Enter") $("addInstruction").click(); };
$("packingSave").onclick = saveEnrichSettings;
$("metadataTabs").querySelectorAll("button").forEach(button => button.onclick = () => openMetadataTab(button.dataset.tab));
$("wordsPrevious").onclick = () => { if (wordsPage > 0) { wordsPage--; loadWords(); } };
$("wordsNext").onclick = () => { if (wordsPage + 1 < wordsPages) { wordsPage++; loadWords(); } };
$("wordsSearch").onchange = () => { wordsPage = 0; loadWords(); };
$("exclusionsAdd").onclick = () => { const word = $("exclusionsWord").value.trim(), reason = $("exclusionsReason").value.trim(); $("exclusionsWord").value = ""; $("exclusionsReason").value = ""; setExclusions(word ? [word] : [], true, reason); };
$("exclusionsEvery").onclick = async () => {
  const proposed = exclusionsShown.proposed;
  for (const reason of [...new Set(proposed.map(word => word.because || ""))]) await setExclusions(proposed.filter(word => (word.because || "") === reason).map(word => word.word), true, reason);
};
$("buildLink").onclick = () => { showWhatsNew($("whatsNewList")); $("whatsNewPopover").hidden = false; };
$("whatsNewClose").onclick = () => { $("whatsNewPopover").hidden = true; };
$("costTabs").querySelectorAll("button").forEach(button => button.onclick = () => openCostTab(button.dataset.tab));
$("queueSubjectFilter").onchange = showQueueFiltered;
$("queueTimeFilter").onchange = showQueueFiltered;
$("queueSort").onchange = showQueueFiltered;
$("queueSplitter").onmousedown = dragQueueSplitter;
$("queueAdd").onclick = addQueueItem;
$("copy").onclick = copyCost;

(async () => {
  const params = new URLSearchParams(location.search);
  if (params.get("code")) {
    try { await finishSignIn(params); }
    catch (error) { document.body.insertAdjacentHTML("afterbegin", `<p style="padding:16px">${error.message}</p>`); }
  }
  else await renewSignIn();
  show();
})();
</script>
</body>
</html>
""";
}
