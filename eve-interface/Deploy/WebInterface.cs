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
  /* The build under eve and acting as under the name share one bottom line. */
  header { height: var(--header); box-sizing: border-box; display: flex; align-items: flex-end; justify-content: space-between; padding: 0 16px 5px; border-bottom: 1px solid var(--line); }
  header h1 { margin: 0; font-family: "Segoe Script", "Segoe UI", cursive; font-weight: 400; font-size: 19px; line-height: 1; }
  header .name { display: flex; align-items: center; gap: 6px; }
  /* One tight line, as Azure's portal: the name at the left, the build under it; at the right who is signed in over whose memory the turn uses,
     the name pressed for Sign Out. */
  main { height: calc(100% - var(--header)); box-sizing: border-box; padding: 14px 16px; }
  .corner { display: flex; align-items: flex-end; gap: 14px; font-size: 11px; color: var(--ink-quiet); }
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
  header .left { display: flex; align-items: flex-end; gap: 12px; }
  header .brand { display: flex; flex-direction: column; line-height: 1.15; }
  header .brand .name { display: flex; align-items: baseline; gap: 10px; }
  header .brand button.build { align-self: flex-start; padding: 0; font-size: 10px; line-height: 1.2; color: var(--ink-quiet); }
  /* A navigation group is larger than the items it holds, so a child never reads bigger than its parent. */
  nav .group { font-size: 13px; font-weight: 600; color: var(--ink-quiet); text-transform: uppercase; letter-spacing: .04em; margin: 12px 0 4px; }
  /* A page with no group, the Dashboard, sits at a group's level and in its type, so the side bar reads as one list of levels. */
  nav a.top { font-size: 13px; font-weight: 600; color: var(--ink-quiet); text-transform: uppercase; letter-spacing: .04em; padding: 4px 0; margin: 4px 0; border-radius: 0; }
  nav a.top:hover { background: transparent; color: var(--ink); }
  nav a.top.current { background: transparent; color: var(--ink); font-weight: 600; }
  nav a { display: block; color: var(--ink); text-decoration: none; padding: 5px 10px; border-radius: 6px; font-size: 11px; }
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
  /* The build at the left and when at the right of one row, both on its bottom. */
  .release .release-head { display: flex; justify-content: space-between; align-items: flex-end; gap: 8px; }
  .release .item-title { margin-top: 0; font-size: 12px; font-weight: 600; } .release .item-date { font-size: 8px; padding-bottom: 2px; white-space: nowrap; }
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
  .page-part[hidden], #page-logs [hidden] { display: none; }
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
  .evaluation-json { width: 100%; box-sizing: border-box; min-height: 360px; font-family: Consolas, monospace; font-size: 12px; border: 1px solid #c3c9d1; border-radius: 4px; padding: 6px 8px; }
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
  /* Logs' views press like a cassette recorder's keys: one down at a time, pressing another lets it up. */
  .toolbar .cassette { display: inline-flex; } .toolbar .cassette button { border-radius: 0; margin: 0; } .toolbar .cassette button + button { border-left: 0; }
  .toolbar .cassette button:first-child { border-radius: 4px 0 0 4px; } .toolbar .cassette button:last-child { border-radius: 0 4px 4px 0; }
  .toolbar .cassette button.down { background: #2f6fb3; color: #fff; border-color: #2f6fb3; }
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
  /* An evaluation is a benchmark's blue box and its runs are set cards, as the desktop drew both; a run's account opens inside its card. */
  .evaluation-box > .head .evaluation-buttons { margin-left: auto; display: inline-flex; gap: 4px; } .evaluation-box > .head button { font-size: 11px; padding: 1px 8px; }
  .run-card { flex-direction: column; } .run-card .run-body { min-width: 0; }
  .run-detail { margin-top: 6px; white-space: pre-wrap; font-size: 11px; color: #e8eef5; background: #24486e; border-radius: 4px; padding: 6px 8px; cursor: text; }
  .run-none { font-size: 11px; color: #afc4d8; margin: 4px 0 2px 4px; }
  .state-badge.failed { color: #9b1c1c; background: rgba(155, 28, 28, .1); border-color: rgba(155, 28, 28, .5); }
  .state-badge.running { color: #1f4f80; background: rgba(31, 79, 128, .1); border-color: rgba(31, 79, 128, .5); }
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
  .subject-head .chevron { margin-left: auto; font-family: "Segoe MDL2 Assets", "Segoe Fluent Icons"; font-size: 10px; color: var(--panel-quiet); padding: 2px 4px; }
  .subject-head .subject-title:hover { text-decoration: underline; } .subject-head.chosen { outline: 2px solid var(--navy, #1b2a44); }
  .detail-pair { display: grid; grid-template-columns: 1fr 1fr; gap: 10px; } .subject-head .count { font-weight: 400; color: var(--panel-quiet); font-size: 11px; }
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
  .queue-node { position: relative; display: flex; align-items: center; gap: 4px; } .subject-box.queue-node { display: block; }
  .queue-node .grip { font-size: 9px; color: var(--panel-quiet); opacity: 0; cursor: move; user-select: none; } .queue-node:hover > .grip, .subject-head:hover > .grip { opacity: .8; }
  .queue-node.dragging { opacity: .5; } .head-badges { display: inline-flex; gap: 4px; font-weight: 400; }
  .drop-before { box-shadow: inset 0 3px 0 #2f6fb4; } .drop-after { box-shadow: inset 0 -3px 0 #2f6fb4; } .drop-into { outline: 2px solid #2f6fb4; }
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
  nav a.child { padding: 3px 10px 3px 12px; font-size: 11px; }
  /* A group or a page with tabs is a box, as the desktop draws them: its name pressed expands or collapses it, its chevron at the right says which,
     its grip at the left moves it; collapsed until opened, and only one open at a time, so the side bar stays one short list. */
  nav .nav-box { position: relative; border: 1px solid rgba(255, 255, 255, .22); border-radius: 6px; margin: 6px 0; padding: 2px 6px 4px; }
  nav .nav-box.open { border-color: rgba(255, 255, 255, .45); }
  nav .nav-box > .grip, nav .nav-box > .group > .grip { position: absolute; left: 2px; top: 9px; font-size: 9px; color: #a9bdd3; opacity: 0; cursor: move; user-select: none; }
  nav .nav-box:hover > .grip, nav .nav-box:hover > .group > .grip { opacity: .8; }
  nav .nav-box .group, nav .nav-box > a.top { display: flex; align-items: center; justify-content: space-between; gap: 16px; margin: 0; padding: 5px 4px 5px 10px; cursor: pointer; }
  nav .chevron { font-family: "Segoe MDL2 Assets", "Segoe Fluent Icons"; font-size: 10px; color: #a9bdd3; }
  /* Settings sits at the foot of the side bar, as an app's settings do, rather than beside who is signed in. */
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
  .callout .model { width: 190px; flex: none; font-size: 12px; color: #000; }
  #summaryModels { display: flex; flex-direction: column; gap: 8px; margin-top: 12px; }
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
        <div class="toolbar"><label class="dropdown"><span>Lexicon</span><select id="lexiconChoice" class="filter"></select></label>
          <button class="quiet" data-lexicon-step="download_lexicon" title="Download the lexicon from its published source and convert it"><span class="mdl">&#xE896;</span> Download</button><button class="quiet" data-lexicon-step="stage_lexicon" title="Load the downloaded rows into Data Explorer beside its table"><span class="mdl">&#xE8F4;</span> Stage</button><button class="quiet" data-lexicon-step="import_lexicon" title="Replace the lexicon's words with the staged rows"><span class="mdl">&#xE8B5;</span> Import</button><span class="status" id="lexiconStatus"></span>
          <input id="wordsSearch" class="filter at-right" placeholder="Search" title="Every word holding what you typed, in the lexicons chosen"></div>
        <div class="words-body fill">
          <div class="words-frame"><div class="fill" id="wordsTable"></div>
            <div class="words-pager"><button class="std" id="wordsPrevious"><span class="mdl">&#xE76B;</span>Previous</button><span id="wordsStatus"></span><button class="std" id="wordsNext"><span class="mdl">&#xE76C;</span>Next</button></div></div>
          <div class="words-pane" id="wordsPane"></div>
        </div>
      </div>
      <div class="page-part fill scroll" id="metadataLocations" hidden>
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
      <div class="tabs" id="configureTabs"><button class="current" data-tab="packing">Packing</button><button data-tab="instructions">Instructions</button><button data-tab="purge">Purge</button></div>
      <div class="page-part fill scroll" id="configurePurge" hidden>
        <div class="lead">Empties recorded rows through purge_data, one kind at a time. The tables, functions and what a deploy seeds all stay. This cannot be undone.</div>
        <div class="blue-box"><div class="box-head"><span class="title">Purge</span><button class="std accent" id="purgeRun"><span class="mdl">&#xE74D;</span>Purge</button></div>
          <div class="white-box"><div id="purgeKinds"></div>
            <label class="dropdown"><span>Whose</span><select id="purgeWhose" class="filter"><option value="me">Mine</option><option value="others">Everyone's but mine</option><option value="trials">Every trial user's</option><option value="everyone">Everyone's</option></select></label>
            <div class="body-line" id="purgeStatus"></div></div></div>
      </div>
      <div class="page-part fill scroll" id="configurePacking">
        <div class="lead">How Enrich chooses the memories packed into every prompt after your words. Changes apply on the next turn once saved.</div>
        <div class="blue-box"><div class="box-head"><span class="title">Packing</span><button class="std accent" id="packingSave"><span class="mdl">&#xE74E;</span>Save</button></div>
          <div class="white-box"><div id="packingSettings"></div><div class="hint-line" id="packingHistory"></div><div id="summaryModels"></div><div class="hint-line" id="summaryModelsChosenIn"></div><div class="body-line" id="packingStatus"></div></div></div>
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
      <div class="toolbar">
        <button id="evaluationsRefresh" class="quiet"><span class="glyph">↻</span>Refresh</button>
        <button id="evaluationsNew" class="quiet" title="Write a new evaluation, starting from the one chosen or from a Smoke Test"><span class="glyph">＋</span>New</button>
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
        <span class="cassette" id="logsViews"><button data-view="all" class="down">All</button><button data-view="deploy">Deploy</button><button data-view="test">Tests</button><button data-view="update">Updates</button><button data-view="errors">Errors</button></span>
        <button id="logsCopy" class="quiet"><span class="mdl">&#xE8C8;</span> Copy</button>
        <button id="logsCopyErrors" class="quiet" title="Copy every error in the range, with the Type and search on screen"><span class="mdl">&#xE8C8;</span> Copy Errors</button>
        <button id="logsRefresh" class="quiet"><span class="mdl">&#xE72C;</span> Refresh</button>
      </div>
      <div class="deploy-runs" id="deployRuns" data-view-only="deploy" hidden></div>
      <div class="panel fill" id="deployTable" data-view-only="deploy" hidden></div>
      <div class="table-footer" data-view-only="deploy" hidden><span class="status" id="deployStatus"></span></div>
      <div class="panel fill" id="logsTable" data-view-not="deploy"></div>
      <div class="table-footer" data-view-not="deploy"><span class="status" id="logsStatus"></span><label class="switch"><input type="checkbox" id="logsAuto" checked>Auto Refresh</label><button id="logsNewer" class="quiet">‹ Newer</button><button id="logsOlder" class="quiet">Older ›</button></div>
      <div class="log-detail" data-view-not="deploy"><div class="log-detail-head"><span id="logDetailHeading">Press a row to read it whole here.</span><button class="std small" id="logDetailCopy" disabled title="Copy everything shown here"><span class="mdl">&#xE8C8;</span></button><button class="std small" id="logDetailClose" disabled title="Clear the detail"><span class="mdl">&#xE711;</span></button></div>
        <div class="log-detail-facts" id="logDetailFacts"></div><div class="log-detail-text" id="logDetailText"></div></div>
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
    let result;
    // The gateway answers "Resource not found" now and then while the function app warms or a deploy replaces the server; one more try a
    // moment later finds it.
    try { result = await rpc("tools/call", { name: name, arguments: args }, nextRequestId++); }
    catch (error) {
      if (attempt > 0 || !/Resource not found/.test(error.message)) throw error;
      await new Promise(resolve => setTimeout(resolve, 2000));
      continue;
    }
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

// The side bar's groups, in the order the work happens; a group shows only once one of its pages is on the web.
const GROUPS = ["Evaluate", "Manage"];
// Eve's mark, the robotic hand with a pen in white, kept in the page so it needs no request of its own.
const EVE_MARK_WHITE = "data:image/png;base64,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";
const PAGES = [
  { group: "", name: "Dashboard", id: "dashboard", load: loadDashboard },
  { group: "", name: "Memory", id: "memory", load: loadOperational, open: child => openOperationalTab(child || "transcripts"),
    children: [["transcripts", "Transcripts"], ["graph", "Graph"], ["chunks", "Chunks"], ["cache", "Cache"]] },
  { group: "", name: "Queue", id: "queue", load: loadQueue, open: child => { queueState = child || "todo"; loadQueue(); },
    children: [["todo", "To Do"], ["pending", "Pending"], ["done", "Done"]] },
  { group: "Manage", name: "Settings", id: "settings", load: loadConfigure },
  { group: "Manage", name: "Cost", id: "cost", load: loadCost },
  { group: "Manage", name: "Logs", id: "logs", load: () => refreshLogs() },
  { group: "Evaluate", name: "Evaluations", id: "evaluations", load: loadEvaluations },
  { group: "Evaluate", name: "Benchmarks", id: "benchmarks", load: loadBenchmarks },
  { group: "Evaluate", name: "Metadata", id: "metadata", load: loadMetadata }
];

// The page eve opens on, its first panel Cost's last five days, more panels joining it as pages land.
// What's New, the releases of the build that deployed this page, newest first, each under its build and when it was made.
const WHATS_NEW = __WHATSNEW__;

// A release pressed is copied whole, its build, when and changes, so it can be pasted into a chat.
const releaseText = release => `Build ${release.build}, ${release.when}\n${release.changes.map(change => "- " + change.replace(/^• /, "")).join("\n")}`;

function whatsNewHtml(from, to) {
  return WHATS_NEW.length === 0 ? "<div class=\"item-date\">Nothing listed for this build.</div>"
    : WHATS_NEW.map((release, index) => [release, index]).slice(from, to).map(([release, index]) => `<div class="release" data-release="${index}" title="Press to copy"><div class="release-head"><div class="item-title">Build ${escapeText(release.build)} <span class="copied"></span></div><div class="item-date">${escapeText(release.when)}</div></div><ul class="item-bullets">${release.changes.map(change => `<li>${escapeText(change.replace(/^• /, ""))}</li>`).join("")}</ul></div>`).join("");
}

// Five releases a page, as the desktop shows them, with Newer and Older under them.
const WHATS_NEW_PAGE = 5;
function showWhatsNew(element, page) {
  const pages = Math.max(1, Math.ceil(WHATS_NEW.length / WHATS_NEW_PAGE));
  page = Math.min(Math.max(page || 0, 0), pages - 1);
  element.innerHTML = whatsNewHtml(page * WHATS_NEW_PAGE, (page + 1) * WHATS_NEW_PAGE)
    + (pages > 1 ? `<div class="table-footer"><span class="status">Page ${page + 1} of ${pages}</span><button class="quiet" data-page="${page - 1}"${page === 0 ? " disabled" : ""}>‹ Newer</button><button class="quiet" data-page="${page + 1}"${page === pages - 1 ? " disabled" : ""}>Older ›</button></div>` : "");
  element.querySelectorAll("[data-page]").forEach(button => button.onclick = () => showWhatsNew(element, Number(button.dataset.page)));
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

// Metadata as the desktop drew it. Words: a page of fifty from get_words with its columns as the desktop's, the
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

let wordsPage = 0, wordsPages = 1, wordsSort = "Word", wordsDescending = false;
const wordsTypes = new Set(), wordsLexicons = new Set();
const WORD_TYPES = [["NOUN", "noun"], ["PROPN", "name"], ["VERB", "verb"], ["AUX", "helper verb"], ["ADJ", "adjective"], ["ADV", "adverb"], ["PRON", "pronoun"],
  ["DET", "determiner"], ["ADP", "preposition"], ["CCONJ,SCONJ", "conjunction"], ["PART", "particle"], ["NUM", "number"], ["INTJ", "interjection"], ["X,SYM", "other"]];
const LEXICONS = ["Treebank", "WordNet", "Wiktionary", "Brown"];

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

async function loadWords() {
  if (!$("wordsPane").innerHTML) drawWordsPane();
  $("wordsStatus").textContent = "Reading get_words";
  const args = { search: $("wordsSearch").value.trim(), page: wordsPage, sort: wordsSort, descending: wordsDescending };
  if (wordsTypes.size) args.parts = [...wordsTypes];
  if (wordsLexicons.size) args.lexicons = [...wordsLexicons];
  try {
    const answer = await callTool("get_words", args);
    wordsPages = answer.pages || 1;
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

async function loadLocations() {
  $("locationsStatus").textContent = "Reading list_locations";
  try {
    const answer = await callTool("list_locations", {});
    const locations = answer.locations || [];
    $("locationsTree").innerHTML = "";
    const count = countPlaces(locations);
    $("locationsStatus").textContent = count ? `${count.toLocaleString()} places GeoNames holds; press a place for what it holds.` : "GeoNames is not imported; once it is, every place it holds is listed here.";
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
  $("configurePurge").hidden = tab !== "purge";
  loadConfigure();
}

// Purge: the kinds ticked, emptied for whom Whose names, one purge_data call each; for one person Transcripts goes last, since their other rows are
// found through them, and for everyone first. Costs are everyone's, so they are offered only for everyone. The first press arms it, the second runs it.
const PURGE_KINDS = [["transcripts", "Transcripts", "every past turn: what was said and what it ran on"], ["graph", "Graph", "the nouns, links and places taken from past turns"],
  ["logs", "Logs", "the record of what went wrong"], ["costs", "Costs", "what each turn cost, everyone's only"]];
let purgeArmed = false;

function drawPurge() {
  const everyone = $("purgeWhose").value === "everyone";
  $("purgeKinds").innerHTML = PURGE_KINDS.map(([kind, name, about]) => `<label class="check"><input type="checkbox" data-purge="${kind}"${kind === "costs" && !everyone ? " disabled" : ""}>${name}<span class="dim"> · ${about}</span></label>`).join("<br>");
  $("purgeKinds").querySelectorAll("input").forEach(box => box.onchange = disarmPurge);
  disarmPurge();
}

function disarmPurge() { purgeArmed = false; $("purgeRun").innerHTML = `<span class="mdl">&#xE74D;</span>Purge`; }

async function runPurge() {
  const kinds = [...$("purgeKinds").querySelectorAll("input:checked")].map(box => box.dataset.purge);
  if (!kinds.length) { $("purgeStatus").textContent = "Tick what to empty"; return; }
  const whose = $("purgeWhose").value;
  if (!purgeArmed) { purgeArmed = true; $("purgeRun").innerHTML = `<span class="mdl">&#xE74D;</span>Press again to purge`; $("purgeStatus").textContent = `Purge ${kinds.join(", ")} for ${$("purgeWhose").selectedOptions[0].text}: this cannot be undone`; return; }
  disarmPurge();
  const scope = whose === "everyone" ? { everyone: true } : whose === "trials" ? { userIdStartsWith: "tr-" } : whose === "others" ? { exceptUserId: (await callTool("get_queue_items", {})).you || "" } : {};
  if (whose === "others" && !scope.exceptUserId) { $("purgeStatus").textContent = "Purge: your id could not be read, nothing emptied"; return; }
  const order = whose === "everyone" ? PURGE_KINDS.map(([kind]) => kind) : ["graph", "logs", "costs", "transcripts"];
  const said = [];
  for (const kind of order.filter(kind => kinds.includes(kind))) {
    $("purgeStatus").textContent = `Purging ${kind}`;
    try {
      const answer = await callTool("purge_data", Object.assign({ kind: kind }, scope));
      said.push(`${kind}: ${(answer.failures || []).length ? (answer.failures || []).join(", ") : (answer.sent || []).length + " emptied"}`);
    } catch (error) { said.push(`${kind}: ${error.message}`); }
  }
  $("purgeStatus").textContent = said.join(" | ");
}

function loadConfigure() { return configureTab === "packing" ? loadEnrichSettings() : configureTab === "purge" ? drawPurge() : loadInstructions(); }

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
  // The models summaries run on, to read beside the packing: chosen in the repository, not here.
  $("summaryModels").innerHTML = (answer.models || []).map(model => `<div class="callout"><span class="name">${escapeText(model.job)} Model</span>`
    + `<span class="model">${escapeText(model.model)}</span><span class="meaning">${escapeText(model.meaning)}</span></div>`).join("");
  $("summaryModelsChosenIn").textContent = (answer.models || []).length ? answer.modelsChosenIn || "" : "";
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

// A lexicon's Download, Stage and Import, each one tool that starts the work and answers at once; Logs under import shows how far it has got.
async function runLexiconStep(tool) {
  const lexicon = $("lexiconChoice").value;
  $("lexiconStatus").textContent = `${tool}: ${lexicon}`;
  try { $("lexiconStatus").textContent = (await callToolText(tool, { lexicon: lexicon })).split("\n")[0]; }
  catch (error) { $("lexiconStatus").textContent = `${tool} failed: ` + error.message; }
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

// Evaluations as the desktop drew them: a blue box per evaluation, newest first, ten a page, holding a card per run with its status badge off its
// corner, each collapsed until pressed and then showing read_run's account of it; Run starts one, Edit opens its JSON at the right.
let evaluationRows = [], evaluationRuns = [], evaluationPage = 0;
const evaluationClosed = new Set(), runOpen = new Map();
const EVALUATIONS_PER_PAGE = 10;

async function loadEvaluations() {
  $("evaluationsStatus").textContent = "Reading list_evaluations, read_run";
  try {
    const [evaluations, runs] = await Promise.all([callToolText("list_evaluations", {}), callToolText("read_run", {})]);
    evaluationRows = String(evaluations).split("\n").filter(line => line.trim()).map(line => {
      const at = line.indexOf(": "); const head = line.slice(0, at).split(" "); const about = line.slice(at + 2).split(", ");
      return { id: head[0], version: head[1] || "", name: about[0], facts: about.slice(1).join(", ") };
    });
    evaluationRuns = String(runs).split("\n").filter(line => line.trim()).map(line => {
      const at = line.indexOf(": "); const parts = line.slice(at + 2).split(", ");
      return { id: line.slice(0, at), evaluation: (parts[0] || "").split(" ")[0], version: (parts[0] || "").split(" ")[1] || "", status: parts[1] || "", passes: parts[2] || "",
        started: (parts[3] || "").replace(/^started /, ""), ended: (parts[4] || "").replace(/^ended /, "") };
    });
    drawEvaluations();
    $("evaluationsStatus").textContent = `${evaluationRows.length} evaluations | ${evaluationRuns.length} runs`;
    markUpdated($("evaluationsStatus"));
  } catch (error) { $("evaluationsStatus").textContent = "list_evaluations failed: " + error.message; }
}

function runBadge(status) {
  const kind = status === "succeeded" ? "done" : status === "failed" ? "failed" : status === "cancelled" ? "none" : "running";
  return `<span class="state-badge ${kind}">${escapeText((status || "unknown").toUpperCase())}</span>`;
}

function drawEvaluations() {
  const pages = Math.max(1, Math.ceil(evaluationRows.length / EVALUATIONS_PER_PAGE));
  evaluationPage = Math.min(evaluationPage, pages - 1);
  const shown = evaluationRows.slice(evaluationPage * EVALUATIONS_PER_PAGE, (evaluationPage + 1) * EVALUATIONS_PER_PAGE);
  $("evaluationsList").innerHTML = (shown.length === 0 ? `<div class="note">No evaluations yet; New writes one.</div>` : shown.map(evaluation => {
    const runs = evaluationRuns.filter(run => run.evaluation === evaluation.id);
    const open = !evaluationClosed.has(evaluation.id);
    return `<div class="bench-group evaluation-box"><div class="head" data-evaluation="${escapeText(evaluation.id)}"><span>${open ? "▾" : "▸"} ${escapeText(evaluation.name)}</span>`
      + `<span class="reference">${escapeText(evaluation.id)} ${escapeText(evaluation.version)} | ${escapeText(evaluation.facts)}</span>`
      + `<span class="evaluation-buttons"><button data-edit="${escapeText(evaluation.id)}">Edit</button><button data-run="${escapeText(evaluation.id)}">Run</button></span></div>`
      + (open ? (runs.length === 0 ? `<div class="facts run-none">No runs yet</div>` : runs.map(run => {
        const detail = runOpen.get(run.id);
        return `<div class="set-card run-card${detail !== undefined ? " selected" : ""}" data-run-card="${escapeText(run.id)}"><div class="run-body">`
          + `<div><span class="name">${detail !== undefined ? "▾" : "▸"} ${escapeText(run.id)}</span><span class="line">${escapeText(run.passes)}</span></div>`
          + `<div class="facts">${escapeText(run.started)}${run.ended ? " to " + escapeText(run.ended) : ""}</div>`
          + (detail !== undefined ? `<div class="run-detail">${escapeText(detail || "Reading read_run")}</div>` : "")
          + `</div><span class="badge-hang">${runBadge(run.status)}</span></div>`;
      }).join("")) : "") + `</div>`;
  }).join(""))
    + (pages > 1 ? `<div class="table-footer"><span class="status">Page ${evaluationPage + 1} of ${pages}</span><button class="quiet" data-evaluation-page="${evaluationPage - 1}"${evaluationPage === 0 ? " disabled" : ""}>‹ Newer</button><button class="quiet" data-evaluation-page="${evaluationPage + 1}"${evaluationPage === pages - 1 ? " disabled" : ""}>Older ›</button></div>` : "");
  const list = $("evaluationsList");
  list.querySelectorAll(".evaluation-box > .head").forEach(head => head.onclick = () => {
    const id = head.dataset.evaluation; evaluationClosed.has(id) ? evaluationClosed.delete(id) : evaluationClosed.add(id); drawEvaluations();
  });
  list.querySelectorAll("button[data-run]").forEach(button => button.onclick = event => { event.stopPropagation(); runEvaluation(button.dataset.run); });
  list.querySelectorAll("button[data-edit]").forEach(button => button.onclick = event => { event.stopPropagation(); openEvaluation(button.dataset.edit); });
  list.querySelectorAll("[data-run-card]").forEach(card => card.onclick = () => toggleRun(card.dataset.runCard));
  list.querySelectorAll(".run-detail").forEach(detail => detail.onclick = event => event.stopPropagation());
  list.querySelectorAll("[data-evaluation-page]").forEach(button => button.onclick = () => { evaluationPage = Number(button.dataset.evaluationPage); drawEvaluations(); });
}

async function toggleRun(runId) {
  if (runOpen.has(runId)) { runOpen.delete(runId); drawEvaluations(); return; }
  runOpen.set(runId, ""); drawEvaluations();
  try { runOpen.set(runId, String(await callToolText("read_run", { runId: runId }))); }
  catch (error) { runOpen.set(runId, "read_run failed: " + error.message); }
  if (runOpen.has(runId)) drawEvaluations();
}

// An evaluation is read and written as create_evaluation takes it: its JSON, edited in place and saved as a new version, or copied without its id
// as a new evaluation; the tool checks it as the desktop's editor did and its refusal is shown as it gave it.
const NEW_EVALUATION = { name: "Oracle Smoke Test", description: "One question from LongMemEval Oracle.", category: "longConversation", model: "Sonnet", runs: 1,
  benchmark: { name: "LongMemEval", flavor: "oracle", size: "smokeTest", pauseSeconds: 5 }, trials: ["persistent"], judgeModel: "Opus" };
let evaluationChosenJson = "";

function drawEvaluationEditor(json, saving) {
  $("evaluationsDetail").innerHTML = `<div class="note">${saving}</div><textarea id="evaluationJson" class="evaluation-json" spellcheck="false">${escapeText(json)}</textarea>`
    + `<div class="toolbar"><button class="std accent" id="evaluationSave"><span class="glyph">✓</span>Save</button><span class="status" id="evaluationSaveStatus"></span></div>`;
  $("evaluationSave").onclick = saveEvaluation;
}

async function openEvaluation(id) {
  $("evaluationsDetail").innerHTML = `<div class="note">Reading ${escapeText(id)}</div>`;
  try {
    const written = await callToolText("list_evaluations", { id: id });
    evaluationChosenJson = typeof written === "string" ? written : JSON.stringify(written, null, 2);
    drawEvaluationEditor(evaluationChosenJson, "Change it and Save to keep a new version of this evaluation.");
  } catch (error) { $("evaluationsDetail").innerHTML = `<div class="note">list_evaluations failed: ${escapeText(error.message)}</div>`; }
}

function newEvaluation() {
  let start = NEW_EVALUATION;
  try { if (evaluationChosenJson) { start = JSON.parse(evaluationChosenJson); delete start.id; if (start.benchmark) delete start.benchmark.questionIds; } } catch (error) { start = NEW_EVALUATION; }
  drawEvaluationEditor(JSON.stringify(start, null, 2), "A new evaluation: with no question ids, a benchmark's questions are drawn at random from its staged set.");
}

async function saveEvaluation() {
  $("evaluationSaveStatus").textContent = "Saving";
  try {
    const said = (await callToolText("create_evaluation", { evaluation: $("evaluationJson").value })).split("\n")[0];
    $("evaluationSaveStatus").textContent = said;
    await loadEvaluations();
  } catch (error) { $("evaluationSaveStatus").textContent = "create_evaluation failed: " + error.message; }
}

async function runEvaluation(id) {
  $("evaluationsStatus").textContent = `Starting ${id}`;
  try {
    const timeZone = Intl.DateTimeFormat().resolvedOptions().timeZone;
    $("evaluationsStatus").textContent = (await callToolText("run_evaluation", { evaluationId: id, timeZone: timeZone })).split("\n")[0];
    setTimeout(loadEvaluations, 3000);
  } catch (error) { $("evaluationsStatus").textContent = "run_evaluation failed: " + error.message; }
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
  logsTimer = setTimeout(() => { if ($("logsAuto").checked && !logsCursors.length && !$("page-logs").hidden && logsView !== "deploy") loadLogs(true); }, 20000);
}

// Each view is Logs narrowed to what the owner looks at, Deploy the steps' latest outcomes; a heading's filter still narrows further.
let logsView = "all";
function setLogsView(view) {
  logsView = view;
  document.querySelectorAll("#logsViews button").forEach(button => button.classList.toggle("down", button.dataset.view === view));
  document.querySelectorAll("#page-logs [data-view-only]").forEach(element => element.hidden = element.dataset.viewOnly !== view);
  document.querySelectorAll("#page-logs [data-view-not]").forEach(element => element.hidden = element.dataset.viewNot === view);
  if (view === "deploy") { loadDeploy(); return; }
  logsTypes = ["test", "update"].includes(view) ? [view] : [];
  logsLevels = view === "errors" ? ["ERROR"] : [];
  logsCursors = [];
  loadLogs();
}
const refreshLogs = () => logsView === "deploy" ? loadDeploy() : loadLogs();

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
  deployTimer = setTimeout(() => { if (!$("page-logs").hidden && logsView === "deploy") loadDeploy(true); }, 30000);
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
  { id: "dashboardCost", title: "Cost Summary", about: "Each of the last five days' spend by vendor, as billed, from Cost", body: "chart", position: { w: 8, h: 6 },
    draw: async () => drawChart($("dashboardCost"), (await callTool("get_cost", { days: 5 })).days) },
  { id: "whatsNew", title: "What's New", about: "The latest releases", body: "fill scroll", position: { w: 4, h: 6 }, draw: async () => drawWhatsNew() },
  { id: "dashboardQueue", title: "Queue", about: "The open items of whom you are acting as, drawn as the Queue page draws them", body: "fill scroll", position: { w: 6, h: 4 },
    draw: async () => {
      const answer = await callTool("get_queue_items", {});
      queueYou = answer.you || queueYou;
      queueAll = (answer.items || []).filter(item => item.status !== "Done" && item.status !== "Dropped");
      const items = queueAll.filter(item => actingEve() ? item.owner === "Eve" : item.owner !== "Eve");
      const openOnPage = id => { queueOpenAfterLoad = id; location.hash = "#queue/todo"; };
      drawQueueTree($("dashboardQueue"), items, { open: openOnPage, add: () => { location.hash = "#queue/todo"; }, drag: false });
    } },
  { id: "dashboardErrors", title: "Errors", about: "Every error Logs holds over the range chosen", body: "fill scroll", position: { w: 6, h: 4 },
    draw: async () => {
      const status = $("dashboardErrorsStatus");
      let range = "Last 24 Hours";
      try { range = localStorage.getItem("maas.dashboard.errorsRange") || range; } catch (error) { /* the default */ }
      if (status && !status.querySelector("select")) {
        status.innerHTML = `<label class="dropdown"><span>Range</span><select>${["Last Hour", "Last 24 Hours", "Today", "Last 7 Days", "Last 30 Days"].map(choice => `<option${choice === range ? " selected" : ""}>${choice}</option>`).join("")}</select></label>`;
        status.querySelector("select").onchange = event => { try { localStorage.setItem("maas.dashboard.errorsRange", event.target.value); } catch (error) { /* kept for this visit */ } DASHBOARD_WIDGETS.find(widget => widget.id === "dashboardErrors").draw(); };
      }
      const rows = (await callTool("get_logs", { range: range, levels: "ERROR", offsetMinutes: -new Date().getTimezoneOffset() })).rows || [];
      $("dashboardErrors").innerHTML = rows.length ? rows.map(row => `<div class="widget-line"><span class="dim">${escapeText(logWhen(row))}</span> ${escapeText(row.type)} · ${escapeText(logMessage(row))}</div>`).join("") : `<div class="note">No errors in the ${escapeText(range.toLowerCase())}.</div>`;
    } },
  { id: "dashboardTurn", title: "Latest Turn", about: "The newest turn recorded for you, whole, as Memory's Transcripts draws it", body: "fill scroll", position: { w: 12, h: 6 },
    draw: async () => drawTurn((await callTool("get_transcript_turn", { page: 0 })).turn, $("dashboardTurn")) },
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
  const widgets = chosen.map(id => DASHBOARD_WIDGETS.find(widget => widget.id === id)).filter(Boolean)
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
// An item pressed in the Dashboard's Queue widget, opened once the Queue page has read the queue.
let queueOpenAfterLoad = null;

// A subject reads as resources are named, lowercase and hyphenated, so an older "Web Interface" and a newer "web-interface" are one box.
const NO_SUBJECT = "no-subject";
const queueSubjectName = text => (text || "").toLowerCase().split(/[\s_-]+/).filter(Boolean).join("-");
const queueSubjectOf = item => queueSubjectName(item.subject) || NO_SUBJECT;
// Every box is an item: a subject's box is the item whose title reads as the subject, drawn as its heading, pressed open as any item is,
// and made the first time it is pressed when no such item exists yet; its heading shows the title, never the subject.
const queueSubjectItem = subject => queueAll.concat(queueDone).find(item => !item.parentId && queueSubjectOf(item) === subject && queueSubjectName(item.title) === subject);
const queuePretty = subject => subject.split("-").map(word => word ? word[0].toUpperCase() + word.slice(1) : word).join(" ");
const queueStored = (key, fallback) => { try { return JSON.parse(localStorage.getItem(key) || "null") ?? fallback; } catch (error) { return fallback; } };
const queueStore = (key, value) => { try { localStorage.setItem(key, JSON.stringify(value)); } catch (error) { /* kept for this visit */ } };

// The order within each parent, as Sort is set: by priority as the queue stands, by the day due with undated items last, or newest change first.
const queueOrder = () => {
  const sort = $("queueSort").value;
  if (sort === "due") return (a, b) => (a.due || "9999").localeCompare(b.due || "9999") || a.priority - b.priority;
  if (sort === "changed") return (a, b) => b.savedAt.localeCompare(a.savedAt);
  return (a, b) => a.priority - b.priority;
};

function drawQueueFilter() {
  const subjects = [...new Set(queueAll.map(queueSubjectOf))].sort((a, b) => a === NO_SUBJECT ? 1 : b === NO_SUBJECT ? -1 : a.localeCompare(b));
  const chosen = $("queueSubjectFilter").value;
  $("queueSubjectFilter").innerHTML = `<option value="">all</option>` + subjects.map(subject => `<option>${escapeText(subject)}</option>`).join("");
  $("queueSubjectFilter").value = subjects.includes(chosen) ? chosen : "";
}

// The Queue as one tree of items: an item hangs under its parent, else under the first open item it waits on, else under its subject's item;
// a subject with no item yet is drawn as one, made the first time it is pressed or dropped on. An item with children is a box that expands
// and collapses from its chevron; every row has the waffle as its handle, dropped on the top of a row to go before it, the bottom to go after,
// the middle to go under it.
function queueParent(item, byId) {
  if (item.parentId && byId.has(item.parentId)) return item.parentId;
  const blocker = (item.waitsOn || []).find(id => byId.has(id));
  if (blocker) return blocker;
  const subject = queueSubjectOf(item);
  if (subject === NO_SUBJECT) return "";
  const own = queueSubjectItem(subject);
  if (own === item) return "";
  return own && byId.has(own.itemId) ? own.itemId : "subject:" + subject;
}

function queueNodes(items) {
  items = items || queueItems;
  const byId = new Map(items.map(item => [item.itemId, item]));
  const nodes = items.map(item => ({ id: item.itemId, item: item, parent: queueParent(item, byId) }));
  [...new Set(nodes.map(node => node.parent).filter(parent => parent.startsWith("subject:")))].forEach(id =>
    nodes.push({ id: id, item: null, subject: id.slice(8), parent: "" }));
  return nodes;
}

function queueSorted(nodes) {
  const order = queueOrder();
  const rank = node => node.item || { priority: Number.MAX_SAFE_INTEGER, due: "", savedAt: "" };
  return nodes.sort((a, b) => order(rank(a), rank(b)) || (a.subject || "").localeCompare(b.subject || ""));
}

function drawQueue() { drawQueueTree($("queueRows"), queueItems, { open: id => openQueueDetail(id), add: subject => addQueueItem({ title: queuePretty(subject), subject: subject }), drag: true }); }

// The one drawing of the queue's tree, on the Queue page and in the Dashboard's Queue widget alike; the page drags and opens in its pane,
// the widget opens the page.
function drawQueueTree(container, items, options) {
  const nodes = queueNodes(items);
  const all = new Set(queueAll.map(item => item.itemId));
  const collapsed = new Set(queueStored("maas.queue.collapsed", []));
  const badge = (text, kind, title) => `<span class="badge${kind ? " " + kind : ""}"${title ? ` title="${escapeText(title)}"` : ""}>${escapeText(text)}</span>`;
  const badgesOf = item => {
    const pending = (item.waitsOn || []).some(id => all.has(id));
    const late = item.due && item.due < new Date().toISOString().slice(0, 10) && item.status !== "Done";
    const dueBadge = item.due ? badge("Due " + new Date(item.due + "T12:00").toLocaleDateString([], { month: "short", day: "numeric" }), late ? "late" : "due", "Due " + item.due) : "";
    return [dueBadge, badge(queueOwnerName(item.owner), "", "Owner"), item.status !== "Open" ? badge(item.status, "status", item.waitingOn) : "", pending ? badge("Pending Dependency", "", "") : "",
      item.savedAt ? badge(new Date(item.savedAt).toLocaleDateString([], { month: "short", day: "numeric" }), "", "Last changed " + new Date(item.savedAt).toLocaleString()) : ""].join("");
  };
  const draw = node => {
    const children = queueSorted(nodes.filter(child => child.parent === node.id));
    const title = node.item ? node.item.title : queuePretty(node.subject);
    const chosen = node.item && node.item.itemId === queueOpen ? " chosen" : "";
    const grip = options.drag ? `<span class="grip" draggable="true" title="Drag to move">⋮⋮</span>` : "";
    if (!children.length)
      return `<div class="queue-node" data-node="${escapeText(node.id)}">${grip}<span class="pill${chosen}" data-open="${escapeText(node.id)}" title="${escapeText(node.item ? node.item.description || "" : "Press to make this an item")}">${escapeText(title)} ${node.item ? badgesOf(node.item) : ""}</span></div>`;
    const open = !collapsed.has(node.id) && !(node.subject && collapsed.has(node.subject));
    return `<div class="subject-box queue-node" data-node="${escapeText(node.id)}"><div class="subject-head${chosen}" data-open="${escapeText(node.id)}" title="${escapeText(node.item ? node.item.description || "" : "Press to make this subject an item")}">${grip}`
      + `<span class="subject-title">${escapeText(title)}</span>${node.item ? `<span class="head-badges">${badgesOf(node.item)}</span>` : ""}<span class="chevron" data-toggle="${escapeText(node.id)}" title="${open ? "Collapse" : "Expand"}">${open ? "&#xE70E;" : "&#xE70D;"}</span></div>`
      + (open ? `<div class="subject-body">${children.map(draw).join("")}</div>` : "") + `</div>`;
  };
  container.innerHTML = queueSorted(nodes.filter(node => !node.parent)).map(draw).join("") || "Nothing open.";
  container.querySelectorAll("[data-toggle]").forEach(chevron => chevron.onclick = event => {
    event.stopPropagation();
    const now = new Set(queueStored("maas.queue.collapsed", []));
    const id = chevron.dataset.toggle, subject = id.startsWith("subject:") ? id.slice(8) : "";
    if (now.has(id) || now.has(subject)) { now.delete(id); now.delete(subject); } else now.add(id);
    queueStore("maas.queue.collapsed", [...now]);
    drawQueueTree(container, items, options);
  });
  container.querySelectorAll("[data-open]").forEach(row => row.onclick = () => {
    const id = row.dataset.open;
    if (id.startsWith("subject:")) options.add(id.slice(8)); else options.open(id);
  });
  if (!options.drag) return;
  container.querySelectorAll(".queue-node").forEach(element => {
    const row = element.querySelector(":scope > .subject-head, :scope > .pill");
    const grip = element.querySelector(":scope > .grip, :scope > .subject-head > .grip");
    grip.ondragstart = event => { event.stopPropagation(); event.dataTransfer.setData("text/plain", element.dataset.node); element.classList.add("dragging"); };
    grip.ondragend = () => { element.classList.remove("dragging"); container.querySelectorAll(".drop-before, .drop-after, .drop-into").forEach(each => each.classList.remove("drop-before", "drop-after", "drop-into")); };
    const zone = event => { const box = row.getBoundingClientRect(); const at = (event.clientY - box.top) / box.height; return at < .3 ? "before" : at > .7 ? "after" : "into"; };
    row.ondragover = event => { event.preventDefault(); event.stopPropagation(); row.classList.remove("drop-before", "drop-after", "drop-into"); row.classList.add("drop-" + zone(event)); };
    row.ondragleave = () => row.classList.remove("drop-before", "drop-after", "drop-into");
    row.ondrop = event => { event.preventDefault(); event.stopPropagation(); row.classList.remove("drop-before", "drop-after", "drop-into");
      dropQueueNode(event.dataTransfer.getData("text/plain"), element.dataset.node, zone(event)); };
  });
}

// A dropped row moves before or after another, as its sibling under the same parent, or into it, as its last child; only the moved item gets a
// new row. A subject drawn without an item becomes one first; an item can never go under itself or its own children.
async function dropQueueNode(movedId, targetId, zone) {
  if (!movedId || movedId === targetId) return;
  const nodes = queueNodes();
  const node = id => nodes.find(each => each.id === id);
  const target = node(targetId);
  if (!target || !node(movedId)) return;
  const newParent = zone === "into" ? targetId : target.parent;
  for (let parent = newParent; parent; parent = (node(parent) || {}).parent) if (parent === movedId) return;
  const materialize = async id => {
    if (!id.startsWith("subject:")) return id;
    const subject = id.slice(8);
    const answer = await callTool("set_queue_item", { title: queuePretty(subject), subject: subject, owner: actingEve() ? "Eve" : (queueYou || "Owner"),
      priority: queueAll.reduce((highest, item) => Math.max(highest, item.priority), 0) + 1 });
    return answer.item && answer.item.itemId || "";
  };
  const movedItemId = await materialize(movedId);
  const parentItemId = newParent ? await materialize(newParent) : "";
  if (!movedItemId) return;
  const siblings = queueSorted(nodes.filter(each => each.parent === newParent && each.id !== movedId)).map(each => each.item).filter(Boolean);
  let priority;
  if (zone === "into") priority = siblings.reduce((highest, item) => Math.max(highest, item.priority), target.item ? target.item.priority : 0) + 1;
  else {
    const index = siblings.findIndex(item => item.itemId === targetId);
    const here = target.item ? target.item.priority : 0;
    const neighbour = zone === "before" ? (index > 0 ? siblings[index - 1].priority : here - 2) : (index >= 0 && index + 1 < siblings.length ? siblings[index + 1].priority : here + 2);
    priority = (here + neighbour) / 2;
  }
  saveQueueItem({ itemId: movedItemId, priority: priority, parentId: parentItemId });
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
    + `<div class="detail-pair">` + field("Due", `<input id="queueDue" type="date" value="${escapeText(item.due || "")}">`)
    + field("Owner", `<select id="queueOwner"><option value="Eve"${item.owner === "Eve" ? " selected" : ""}>Eve</option><option value="${escapeText(queueYou || "Owner")}"${item.owner !== "Eve" ? " selected" : ""}>${escapeText(queueMe())}</option></select>`) + `</div>`
    + field("Status", `<select id="queueStatusPick">${["Open", "Waiting", "Done", "Dropped"].map(status => `<option${status === item.status ? " selected" : ""}>${status}</option>`).join("")}</select>`)
    + `<div id="queueWaitingField">` + field("Waiting On", `<input id="queueWaitingOn" value="${escapeText(item.waitingOn || "")}" placeholder="Why it waits and on whom">`) + `</div>`
    + field("Description", `<textarea id="queueDescription" rows="5">${escapeText(item.description || "")}</textarea>`)
    + `<div class="detail-buttons"><button class="std accent" id="queueSave"><span class="mdl">&#xE74E;</span>Save</button><span class="dim" id="queueDetailStatus"></span></div>`
    + `<div class="detail-section">Comments</div>`
    + `<textarea id="queueComment" class="comment-box" rows="3" placeholder="A new comment, or why you approve or drop it"></textarea>`
    + `<div class="detail-buttons"><button class="std" id="queueCommentSave"><span class="mdl">&#xE8BD;</span>Comment</button>`
    + `<button class="std approve" id="queueApprove" title="Approve it: marked Done, with your comment as the reason"><span class="mdl">&#xE73E;</span>Approve</button></div>`
    + `<div id="queueComments" class="dim">Reading its comments</div>`
    + `<div class="detail-section">History</div><div id="queueHistory" class="dim">Reading its history</div>`;
  $("queueDetailClose").onclick = () => { queueOpen = null; showQueueEmpty(); drawQueue(); };
  followTitleWithSubject(item.title);
  // Waiting On is asked only while the item waits; dropping it asks why, and the reason is kept as its comment.
  const showWaiting = () => { $("queueWaitingField").hidden = $("queueStatusPick").value !== "Waiting";
    $("queueComment").placeholder = $("queueStatusPick").value === "Dropped" ? "Why it was dropped" : "A new comment, or why you approve or drop it"; };
  $("queueStatusPick").onchange = showWaiting; showWaiting();
  $("queueSave").onclick = () => {
    const status = $("queueStatusPick").value, why = $("queueComment").value.trim();
    const change = { itemId: itemId, title: $("queueTitle").value.trim(), subject: $("queueSubject").value.trim() || queueSubjectName($("queueTitle").value), owner: $("queueOwner").value, due: $("queueDue").value,
      description: $("queueDescription").value, status: status, waitingOn: status === "Waiting" ? $("queueWaitingOn").value : "" };
    if (status === "Dropped" && item.status !== "Dropped" && why) change.comment = "Dropped: " + why;
    saveQueueItem(change, true);
  };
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
    if (queueOpenAfterLoad) { const id = queueOpenAfterLoad; queueOpenAfterLoad = null; openQueueDetail(id); }
    if (!queueOpen && !$("queueNew")) showQueueEmpty();
    $("queueStatus").textContent = ""; markUpdated($("queueStatus"));
  } catch (error) {
    $("queueStatus").textContent = "get_queue_items failed: " + error.message;
  }
}

// A new item is written in the details pane, its subject the one chosen at the bar if any, its owner whom the person is acting as.
// The subject follows the title, lowercase and hyphenated, until the person types a subject of their own; an existing item's subject follows
// only while it still reads as its title did.
function followTitleWithSubject(originalTitle) {
  let own = !!$("queueSubject").value && $("queueSubject").value !== queueSubjectName(originalTitle || "");
  $("queueSubject").oninput = () => { own = $("queueSubject").value.trim().length > 0; };
  $("queueSubject").onblur = () => { if (!$("queueSubject").value.trim()) { own = false; $("queueSubject").value = queueSubjectName($("queueTitle").value); } };
  $("queueTitle").addEventListener("input", () => { if (!own) $("queueSubject").value = queueSubjectName($("queueTitle").value); });
}

function addQueueItem(prefill) {
  queueOpen = null;
  drawQueue();
  showQueueDetail();
  const chosen = prefill ? prefill.subject : $("queueSubjectFilter").value;
  const field = (label, inner) => `<label class="detail-field"><span>${label}</span>${inner}</label>`;
  $("queueDetail").innerHTML = `<div class="detail-head" id="queueNew"><span class="detail-title">New Item</span><button class="std small" id="queueDetailClose" title="Close without adding"><span class="mdl">&#xE711;</span></button></div>`
    + field("Title", `<input id="queueTitle" placeholder="What the item is" value="${escapeText(prefill ? prefill.title : "")}">`)
    + field("Subject", `<input id="queueSubject" value="${escapeText(chosen && chosen !== NO_SUBJECT ? chosen : "")}" placeholder="Lowercase and hyphenated, such as web-interface">`)
    + `<div class="detail-pair">` + field("Due", `<input id="queueDue" type="date">`)
    + field("Owner", `<select id="queueOwner"><option value="Eve"${actingEve() ? " selected" : ""}>Eve</option><option value="${escapeText(queueYou || "Owner")}"${actingEve() ? "" : " selected"}>${escapeText(queueMe())}</option></select>`) + `</div>`
    + field("Description", `<textarea id="queueDescription" rows="5"></textarea>`)
    + `<div class="detail-buttons"><button class="std accent" id="queueSave"><span class="mdl">&#xE710;</span>Add</button><span class="dim" id="queueDetailStatus"></span></div>`;
  $("queueTitle").focus();
  followTitleWithSubject(prefill ? prefill.title : "");
  $("queueDetailClose").onclick = showQueueEmpty;
  $("queueSave").onclick = () => {
    const title = $("queueTitle").value.trim(), subject = $("queueSubject").value.trim() || queueSubjectName(title);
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
  const visible = PAGES;
  const arrangement = saved && Array.isArray(saved.sections) ? saved : { sections: [{ name: "", items: visible.filter(page => page.group === "").map(page => page.id) }]
    .concat(GROUPS.map(group => ({ name: group, items: visible.filter(page => page.group === group).map(page => page.id) }))), names: {} };
  // Prepare and Test, groups before 1.2026.1215, are one group now, Evaluate, wherever a browser kept them.
  const merged = arrangement.sections.filter(section => ["Prepare", "Test"].includes(section.name));
  if (merged.length) {
    let evaluate = arrangement.sections.find(section => section.name === "Evaluate");
    if (!evaluate) { evaluate = { name: "Evaluate", items: [] }; arrangement.sections.splice(arrangement.sections.indexOf(merged[0]), 0, evaluate); }
    merged.forEach(section => evaluate.items.push(...section.items));
    arrangement.sections = arrangement.sections.filter(section => !merged.includes(section));
  }
  // Settings leads Manage; a browser that kept its own order before 1.2026.1215.7 has it moved there once.
  let settingsLed = false;
  try { settingsLed = localStorage.getItem("maas.nav.settingsFirst") === "1"; localStorage.setItem("maas.nav.settingsFirst", "1"); } catch (error) { settingsLed = true; }
  if (!settingsLed) arrangement.sections.forEach(section => { const at = section.items.indexOf("settings"); if (at > 0) { section.items.splice(at, 1); section.items.unshift("settings"); } });
  if (!settingsLed && saved) saveNavArrangement(arrangement);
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
    + `<img class="nav-mark" src="${EVE_MARK_WHITE}" alt="Eve"><div id="navUpdated">${escapeText((document.querySelector(".page:not([hidden]) [data-updated]") || {}).textContent || "")}</div>`;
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
$("logsRefresh").onclick = refreshLogs;
document.querySelectorAll("#logsViews button").forEach(button => button.onclick = () => setLogsView(button.dataset.view));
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
$("evaluationsRefresh").onclick = loadEvaluations;
$("benchmarkTabs").querySelectorAll("button").forEach(button => button.onclick = () => openBenchmarkTab(button.dataset.tab));
$("evaluationsNew").onclick = () => newEvaluation();
$("purgeRun").onclick = runPurge;
$("purgeWhose").onchange = drawPurge;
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
$("lexiconChoice").innerHTML = LEXICONS.map(name => `<option value="${name}">${name}</option>`).join("");
document.querySelectorAll("[data-lexicon-step]").forEach(button => button.onclick = () => runLexiconStep(button.dataset.lexiconStep));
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
$("queueAdd").onclick = () => addQueueItem();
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
