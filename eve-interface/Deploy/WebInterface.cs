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
            + "<set-body>" + SecurityElement.Escape(Page(EveOAuth.Issuer(context), DeployApiManagementMcpServer.Endpoint(context), Url(context), build, whatsNew,
                Environment.GetEnvironmentVariable("GITHUB_REPOSITORY") ?? string.Empty, DeployApiManagementMcpServer.ToolNamePrefix(context))) + "</set-body>"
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

    // The repository whose diagram the Diagrams page draws, as GitHub's deploy names it; empty when deployed from elsewhere, and the page says so.
    // eve-documentation/DECISIONS.md#decision-the-diagram-is-read-from-github-not-packaged
    public static string DiagramUrl(string repository)
        => repository.Length == 0 ? string.Empty : $"https://raw.githubusercontent.com/{repository}/main/eve-documentation/eveDiagram.drawio";

    // Where the Documentation page reads the repository's Markdown, CLAUDE.md, the records and every README, as committed on main, so nothing
    // of it is packaged. eve-documentation/DECISIONS.md#decision-the-diagram-is-read-from-github-not-packaged
    public static string DocumentationUrl(string repository)
        => repository.Length == 0 ? string.Empty : $"https://raw.githubusercontent.com/{repository}/main/";

    public static string Page(string oauth, string mcp, string home, string build = "", IReadOnlyList<WhatsNewRelease>? whatsNew = null, string repository = "", string toolNamePrefix = "")
    {
        string page = Template.Replace("__OAUTH__", oauth, StringComparison.Ordinal)
            .Replace("__MCP__", mcp, StringComparison.Ordinal)
            .Replace("__TOOLPREFIX__", toolNamePrefix, StringComparison.Ordinal)
            .Replace("__HOME__", home, StringComparison.Ordinal)
            .Replace("__BUILD__", build, StringComparison.Ordinal)
            .Replace("__WHATSNEW__", WhatsNewJson(whatsNew), StringComparison.Ordinal)
            .Replace("__GRAPHPAGE__", GraphPageJson(), StringComparison.Ordinal)
            .Replace("__DIAGRAM__", DiagramUrl(repository), StringComparison.Ordinal)
            .Replace("__DOCUMENTATION__", DocumentationUrl(repository), StringComparison.Ordinal)
            .Replace("__FONTSIZES__", FontScale.CssSizes(), StringComparison.Ordinal)
            .Replace("__MAGNIFICATIONS__", FontScale.MagnificationsJson(), StringComparison.Ordinal);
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
  /* Colours are four roles, Background, Surface, Foreground and Selected; Colours on Manage's Interface page picks Dark or Light, which turns
     Background, Surface and Foreground and the ink on each together, and every page draws from the roles rather than naming a colour itself. */
  :root { --background: #0f1b2d; --surface: #1a2a42; --field: #223551; --tint: #1f3049; --chosen: #2c4468; --surface-ink: #e8eef6; --surface-quiet: #9fb3cc; --response-ink: #8fe0b0; color-scheme: dark; --link: #8fbfff; --code-ink: #e0a060; --selected: #23446e; --button: #2f6fb3; --ink-strong: #fff; --nav-line: rgba(255, 255, 255, .22); --nav-line-open: rgba(255, 255, 255, .45); --grip: #a9bdd3; --nav-line-edit: rgba(255, 255, 255, .35);
          --ink: #e8eef6; --ink-quiet: #9fb3cc; --ink-soft: #b8c8dc; --ground: var(--background); --raised: #162741; --line: #23344d;
          --panel: var(--surface); --accent: var(--selected); --control-line: #3d5578; --panel-ink: var(--surface-ink); --panel-quiet: var(--surface-quiet); --panel-line: #2c4062; --control-ink: var(--surface-ink); --header: 56px;
          /* Every font is one of five sizes, each a multiple of the Zoom slider's setting, so one slider resizes every page. */
          --magnification: 1; __FONTSIZES__
          /* Each thing on a page takes its role's size and never names one of the five itself, so a role is resized in one place. */
          --font-page-heading: var(--font-extra-large); --font-panel-heading: var(--font-large); --font-body: var(--font-medium); --font-label: var(--font-small);
          --font-caption: var(--font-extra-small); --font-pill: var(--font-medium); --font-pill-inside-pill: var(--font-extra-small);
          --font-control: var(--font-medium); --font-compact-control: var(--font-small); --font-table: var(--font-medium); --font-code: var(--font-medium);
          /* Every rounded corner, pill, box and button alike, is this one radius, so they go from square to round together. */
          --corner-radius: 6px; --footer: 28px;
          /* A badge inside a pill sits this far from the pill's top, bottom and right edge alike, on every pill. */
          --pill-inset: 3px; --drop-mark: #2f6fb4;
          /* Every box, control and pill on a panel is outlined by this one thin line in the Foreground colour, so outlines change together. */
          --foreground: #c8d6e8; --outline-weight: .5px; --outline: var(--outline-weight) solid var(--foreground);
          /* Every gap between elements is one of three, small the default, each a multiple of Spacing: Tight 0.75, Normal 1, Roomy 1.25. */
          --spacing: 1; --gap-small: calc(4px * var(--spacing)); --gap-medium: calc(8px * var(--spacing)); --gap-large: calc(16px * var(--spacing)); }
  :root[data-colours="light"] { --background: #eef2f7; --ink-strong: #000; --ink: #1b2738; --ink-quiet: #5b6b80; --ink-soft: #3a5878; --raised: #dde5ef; --line: #c8d3e0;
          --nav-line: rgba(0, 0, 0, .2); --nav-line-open: rgba(0, 0, 0, .4); --grip: #5b6b80; --nav-line-edit: rgba(0, 0, 0, .35);
          --surface: #fff; --field: #fff; --tint: #f1f3f6; --chosen: #e7ecf3; --surface-ink: #1b2738; --surface-quiet: #5b6b80; --response-ink: #0e6b3f; color-scheme: light; --link: #0f4c93; --code-ink: #8a4b00;
          --control-line: #c3c9d1; --panel-line: #e3e8ef; --foreground: #000; }
  /* On a light Background, Selected keeps its white words and Eve's mark is drawn dark. */
  :root[data-colours="light"] #nav a.current:not(.top) { color: #fff; } :root[data-colours="light"] #nav .nav-mark { filter: invert(1); }
  html, body { height: 100%; }
  /* hidden always hides, whatever display a class gives, so one tab's boxes never show on another. */
  [hidden] { display: none !important; }
  body { margin: 0; font-family: "Segoe UI", system-ui, sans-serif; background: var(--ground); color: var(--ink); overflow: hidden; }
  /* The build under eve and acting as under the name share one bottom line. */
  header { height: var(--header); box-sizing: border-box; display: flex; align-items: flex-end; justify-content: space-between; padding: 0 var(--gap-large) var(--gap-small); border-bottom: 1px solid var(--line); }
  header h1 { margin: 0; font-family: "Segoe Script", "Segoe UI", cursive; font-weight: 400; font-size: var(--font-page-heading); line-height: 1; }
  header .name { display: flex; align-items: center; gap: var(--gap-small); }
  /* One tight line, as Azure's portal: the name at the left, the build under it; at the right who is signed in over whose memory the turn uses,
     the name pressed for Sign Out. */
  main { height: calc(100% - var(--header) - var(--footer)); box-sizing: border-box; padding: var(--gap-large) var(--gap-large); }
  .corner { display: flex; align-items: flex-end; gap: var(--gap-large); font-size: var(--font-label); color: var(--ink-quiet); }
  .corner .who { display: flex; flex-direction: column; align-items: flex-end; line-height: 1.2; }
  .corner button.person { font-size: var(--font-control); color: var(--ink-strong); }
  .corner #acting { font-size: var(--font-caption); color: var(--ink-quiet); }
  .corner #acting:hover { color: var(--ink-strong); }
  /* The page's foot holds Zoom at its centre, out of the way of who is signed in. */
  footer.page-foot { height: var(--footer); box-sizing: border-box; display: flex; align-items: center; justify-content: center; border-top: 1px solid var(--line); }
  footer.page-foot label { display: flex; align-items: center; gap: var(--gap-medium); font-size: var(--font-label); color: var(--ink-quiet); }
  footer.page-foot input.magnification { width: 96px; margin: 0; accent-color: var(--button); cursor: pointer; }
  .popover.menu { width: auto; padding: var(--gap-medium) var(--gap-large); }
  .popover.menu button.link { color: var(--panel-ink); font-size: var(--font-control); }
  /* The side bar: a navigation group holds navigation items, each a page; what is beneath an item is a tab on its page. */
  .shell { display: grid; grid-template-columns: max-content 1fr; gap: var(--gap-large); height: 100%; }
  /* As narrow as its words, so a page has the rest of the width. */
  #nav { white-space: nowrap; padding: 0 var(--gap-medium); display: flex; flex-direction: column; min-height: 100%; box-sizing: border-box; }
  /* A side bar taller than the window scrolls rather than squeezing its boxes into one another. */
  #nav > * { flex-shrink: 0; }
  header .left { display: flex; align-items: flex-end; gap: var(--gap-medium); }
  header .brand { display: flex; flex-direction: column; line-height: 1.15; }
  header .brand .name { display: flex; align-items: baseline; gap: var(--gap-medium); }
  header .brand button.build { align-self: flex-start; padding: 0; font-size: var(--font-caption); line-height: 1.2; color: var(--ink-quiet); }
  /* A navigation group is larger than the items it holds, so a child never reads bigger than its parent. */
  #nav .group { font-size: var(--font-panel-heading); font-weight: 400; color: var(--ink); text-transform: uppercase; letter-spacing: .04em; margin: var(--gap-medium) 0 var(--gap-small); }
  /* A page with no group, the Dashboard, sits at a group's level and in its type, so the side bar reads as one list of levels. */
  #nav a.top { font-size: var(--font-panel-heading); font-weight: 400; color: var(--ink); text-transform: uppercase; letter-spacing: .04em; padding: var(--gap-small) 0; margin: var(--gap-small) 0; border-radius: 0; }
  #nav a.top:hover { background: transparent; color: var(--ink); }
  #nav a.top.current { background: transparent; color: var(--ink); font-weight: 400; }
  #nav a { display: block; color: var(--ink); text-decoration: none; padding: var(--gap-small) var(--gap-medium); border-radius: var(--corner-radius); font-size: var(--font-body); }
  #nav a:hover { background: var(--raised); }
  #nav a.current { background: var(--accent); }
  /* A page fills the window below the header and never scrolls past it; a part that can grow, a table, scrolls inside its own panel. */
  /* A page is the desktop's canvas: Surface and rounded, its page bar at the top, the way every desktop page is laid out. */
  .page { display: flex; flex-direction: column; gap: var(--gap-medium); height: 100%; min-height: 0; box-sizing: border-box; background: var(--panel); color: var(--panel-ink); border-radius: var(--corner-radius); padding: var(--gap-medium); }
  .page[hidden] { display: none; }
  /* A page is never wider than the shell gives it, so a wide child, a diagram or a table, scrolls inside it instead of stretching it. */
  .shell > .page { min-width: 0; }
  .fill { flex: 1; min-height: 0; }
  .scroll { overflow: auto; }
  /* The page bar: the desktop's light rounded bar of standard buttons, each a glyph and a word, with the page's status at its right. */
  /* The Filter Primitive, drawn by filterPrimitive alone: its name beside its control on the bar's one line, so it lines up with the buttons
     next to it. A dropdown that chooses rather than narrows takes the same look. */
  label.filter, label.dropdown { display: inline-flex; align-items: center; gap: var(--gap-small); } label.filter > span, label.dropdown > span { font-size: var(--font-body); color: var(--panel-quiet); }
  /* A toolbar wraps onto a second line rather than run past its box: the Queue page's filters ran off a window 1343 pixels wide. */
  .toolbar { display: flex; flex-wrap: wrap; gap: var(--gap-small); align-items: center; background: var(--tint); border: var(--outline); border-radius: var(--corner-radius); padding: var(--gap-small) var(--gap-small); }
  .toolbar .status { margin-left: auto; color: var(--panel-quiet); font-size: var(--font-body); }
  /* The standard button, as the desktop's: small type and the one outline on a field, whatever bar it sits on, its icon centred on its words. */
  .toolbar button:hover { border-color: #8f98a3; }
  .toolbar button .glyph { color: var(--panel-quiet); }
  button { background: var(--button); color: #fff; border: 0; border-radius: var(--corner-radius); padding: var(--gap-small) var(--gap-medium); font-size: var(--font-control); cursor: pointer; }
  button.link { background: transparent; border: 0; padding: 0; font-size: var(--font-control); color: #c8d6e8; }
  button.link:hover { text-decoration: underline; }
  select, .toolbar input { background: var(--field); color: var(--control-ink); border: var(--outline); border-radius: var(--corner-radius); padding: 3px var(--gap-small); font-size: var(--font-compact-control); }
  /* A card: a figure with its label above and its detail below, small enough that a row of them is read at a glance. */
  .cards { display: grid; grid-template-columns: repeat(auto-fit, minmax(190px, 1fr)); gap: var(--gap-medium); }
  .card { background: var(--field); border: var(--outline); border-radius: var(--corner-radius); padding: var(--gap-medium) var(--gap-medium); }
  .card .label { font-size: var(--font-label); color: var(--panel-quiet); text-transform: uppercase; letter-spacing: .04em; }
  .card .value { font-size: var(--font-page-heading); font-weight: 400; margin-top: 2px; }
  .card .split, .card .fresh { font-size: var(--font-label); color: var(--panel-quiet); margin-top: 2px; }
  .note { font-size: var(--font-body); color: var(--panel-quiet); }
  /* A panel: Surface, rounded, a small title above what it holds. */
  .panel { background: var(--panel); color: var(--panel-ink); border: var(--outline); border-radius: var(--corner-radius); padding: var(--gap-medium) var(--gap-medium); box-sizing: border-box; display: flex; flex-direction: column; min-height: 0; }
  .panel-title { font-size: var(--font-label); color: var(--panel-quiet); margin-bottom: var(--gap-small); }
  .panels { display: grid; grid-template-columns: 2fr 1fr; gap: var(--gap-medium); }
  /* A dashboard: gridstack.js's grid of widgets, which the owner can move and resize, each widget a panel with its title; every dashboard is
     built through addWidgets, so they are all alike. */
  /* A grid taller than its page scrolls inside its own box, so a widget never runs past the page's foot or under Add Widget. */
  .grid-stack.fill { overflow-y: auto; overflow-x: hidden; }
  /* A widget's heading is the largest text in it and bold, a step above what it holds, set here once for every widget. */
  .widget .panel-title { display: flex; justify-content: space-between; font-size: var(--font-panel-heading); font-weight: 700; color: var(--panel-ink); border-bottom: 1px solid var(--panel-line); padding-bottom: var(--gap-small); margin-bottom: var(--gap-medium); }
  .item-title { font-size: var(--font-body); font-weight: 400; margin-top: var(--gap-medium); }
  .item-title:first-child { margin-top: 0; }
  .item-date { font-size: var(--font-body); color: var(--panel-quiet); }
  /* Each release is a pill, as the Queue's parents are, so the builds space evenly; its date is smallest, and a dash marks a change only where there are several. */
  .release { cursor: copy; border: var(--outline); border-radius: var(--corner-radius); background: var(--chosen); padding: var(--gap-small) var(--gap-medium); margin: 0 0 var(--gap-small); }
  .release:hover { border-color: var(--accent); }
  /* The build at the left and when at the right of one row, both on its bottom. */
  .release .release-head { display: flex; flex-wrap: wrap; justify-content: space-between; align-items: flex-end; gap: 0 var(--gap-medium); }
  .release .item-title { margin-top: 0; font-size: var(--font-body); font-weight: 400; } .release .item-date { font-size: var(--font-caption); padding-bottom: 2px; white-space: nowrap; }
  .release ul.item-bullets { list-style: none; padding-left: 0; } .release ul.item-bullets li:not(:only-child)::before { content: "- "; }
  .release .copied { font-size: var(--font-label); font-weight: 400; color: #2e7d32; }
  ul.item-bullets { margin: 2px 0 0; padding-left: 16px; font-size: var(--font-label); }
  /* A chart's legend: small and quiet below it, centred, since what it names is already in the chart's colours. */
  .chart { flex: 1; min-height: 0; position: relative; }
  .chart canvas { position: absolute; inset: 0; }
  .activity-chart { height: 220px; flex: none; margin-bottom: var(--gap-medium); }
  .colour-swatch { display: inline-block; width: 28px; height: 14px; vertical-align: middle; margin-right: var(--gap-medium); border: var(--outline); border-radius: var(--corner-radius); }
  #interfaceView .panel, .activity-jobs { margin-bottom: var(--gap-medium); } .activity-jobs { flex: none; max-height: 40%; overflow: auto; }
  .swatch { display: inline-block; width: 7px; height: 7px; border-radius: var(--corner-radius); margin-right: var(--gap-small); }
  /* A table: headings that stay while its rows scroll, a row with rows beneath it expanding when pressed and collapsing when pressed again. */
  table.tree { width: 100%; border-collapse: collapse; font-size: var(--font-table); }
  table.tree th { position: sticky; top: 0; background: var(--panel); text-align: left; font-weight: 400; color: var(--panel-quiet); border-bottom: 1px solid var(--panel-line); padding: var(--gap-small) var(--gap-medium); }
  table.tree td { padding: var(--gap-small) var(--gap-medium); border-bottom: 1px solid var(--panel-line); }
  table.tree .number { text-align: right; }
  table.tree tr.open-able { cursor: pointer; }
  table.tree .chevron { display: inline-block; width: 14px; color: var(--panel-quiet); }
  /* Tabs: what sits beneath a navigation item, a strip of words above the page bar, the open one underlined, as the desktop's are. */
  .tabs { display: flex; gap: var(--gap-large); border-bottom: 1px solid var(--panel-line); padding: 0 var(--gap-small); }
  /* A filter sits at the page bar's right, after its buttons and status, as on the desktop. */
  .filter-control, .hf-pop input.filter-control, .hf-pop select.filter-control { background: var(--field); color: var(--control-ink); border: var(--outline); border-radius: var(--corner-radius); padding: 3px var(--gap-small); font-size: var(--font-compact-control); }
  select.filter-control { max-width: 16em; text-overflow: ellipsis; } input.filter-control { width: 260px; } .toolbar label.filter.at-right, .toolbar button.at-right { width: auto; }
  .page-part { display: flex; flex-direction: column; gap: var(--gap-medium); min-height: 0; }
  .page-part[hidden], #page-logs [hidden] { display: none; }
  /* Operational's tabs as the desktop drew them: the transcript's turn in its blue box, the drawn graph on its dark ground, and each table's
     footer with its pager at the right. */
  .toolbar .at-right { margin-left: auto; width: 320px; }
  .table-footer { display: flex; align-items: center; gap: var(--gap-small); justify-content: flex-end; font-size: var(--font-body); color: var(--panel-quiet); }
  .table-footer .status { margin-right: auto; }
  .table-footer .switch { display: inline-flex; align-items: center; gap: var(--gap-small); font-size: var(--font-label); }
  .summary-line { display: flex; align-items: center; gap: var(--gap-medium); font-size: var(--font-body); color: var(--panel-ink); }
  .summary-line span { flex: 1; }
  .test-box { background: var(--tint); border: var(--outline); border-radius: var(--corner-radius); padding: var(--gap-small) var(--gap-medium); display: flex; flex-direction: column; gap: var(--gap-small); font-size: var(--font-body); }
  .test-title { font-weight: 400; color: var(--panel-ink); }
  .test-row { display: flex; gap: var(--gap-medium); }
  .test-result { white-space: pre-line; }
  .test-row input { flex: 1; border: var(--outline); border-radius: var(--corner-radius); padding: 3px var(--gap-small); font-size: var(--font-control); }
  /* The Pill, eve's first Primitive: .pill alone gives every pill its shape, size and type, one legible size on every page. What a pill is for
     is a variant class beside it, tpill, location-pill, exclusion-pill, subject-head, badge or kindbox, setting colour and behaviour only. A pill
     inside a pill is the same class nested, a size smaller. Width is its one parameter: pill-fit as wide as its words, or pill-full filling its row. */
  .pill { display: inline-flex; align-items: center; gap: var(--gap-small); box-sizing: border-box; max-width: 100%; padding: 3px var(--gap-medium); border: var(--outline); border-radius: var(--corner-radius); background: var(--tint); color: var(--panel-ink); font-size: var(--font-pill); font-weight: 400; line-height: 1.3; }
  .pill .pill { gap: var(--gap-small); padding: 0 var(--gap-small); background: var(--field); color: var(--panel-quiet); font-size: var(--font-pill-inside-pill); line-height: 1.45; cursor: inherit; }
  .pill-fit { display: inline-flex; width: auto; } .pill-full { display: flex; width: 100%; } .pill-full > .badge:first-of-type { margin-left: auto; }
  .pill .pill-text { display: flex; flex-direction: column; flex: 1; min-width: 0; } .pill .status-line { font-size: var(--font-caption); color: var(--panel-quiet); }
  .status-line .in-flight-time.late { color: #b42318; } .active-heading { font-size: var(--font-page-heading); color: var(--panel-ink); margin: var(--gap-medium) 0 var(--gap-small); }
  .pill[draggable="true"] { cursor: grab; user-select: none; } .pill[data-open]:hover, .pill[draggable="true"]:hover { border-color: var(--accent); }
  .tier-pills { display: flex; flex-wrap: wrap; gap: var(--gap-medium); flex: 0 0 auto; margin-bottom: var(--gap-medium); }
  /* :where keeps a page's pill below .pill .pill, so the pill inside a pill is the same small size on every page. */
  :where(.tier-pills) .pill { font-size: var(--font-page-heading); color: #000; cursor: pointer; } .tier-pills .pill.chosen { outline: 2px solid var(--accent); outline-offset: 1px; }
  .chunk-table { display: flex; flex-direction: column; } .chunk-table[hidden] { display: none; }
  .tier-Transcripts { background: #fdf3d0; } .tier-Bronze { background: #f1d8c2; } .tier-Silver { background: #e2e5ea; } .tier-Gold { background: #f6e7a8; }
  .turn { position: relative; margin: 2px 3px var(--gap-large); padding: var(--gap-small) var(--gap-medium) var(--gap-large); background: #1f4466; border-radius: var(--corner-radius); }
  .turn .headline { text-align: right; font-size: var(--font-panel-heading); line-height: 1.375; font-weight: 400; color: #fff; }
  .turn .sections { display: grid; grid-template-columns: 112px minmax(0, 1fr); column-gap: var(--gap-medium); row-gap: var(--gap-small); }
  .turn .label { font-size: var(--font-label); line-height: 1.15; color: #d6e2ee; margin-top: 2px; }
  .turn .label.sub { margin-left: var(--gap-small); }
  :where(.turn, .turn-why) .pill { font-size: var(--font-label); }
  .turn-why { display: flex; flex-direction: column; gap: var(--gap-medium); font-size: var(--font-label); }
  .tpill[data-why] { cursor: pointer; }
  .turn .value { background: var(--field); border-radius: var(--corner-radius); padding: 2px var(--gap-large) 2px var(--gap-small); display: flex; gap: var(--gap-medium); align-items: flex-start; min-width: 0; cursor: pointer; }
  .turn .value .text { flex: 1; min-width: 0; font-size: var(--font-label); line-height: 1.15; color: var(--panel-ink); white-space: pre-wrap; overflow-wrap: anywhere; user-select: text; }
  .turn .value .text.one { max-height: 38px; overflow-y: auto; }
  .turn .value .text.response { color: var(--response-ink); }
  .turn .value .text.packed { color: var(--panel-quiet); }
  .turn .value .text.missing { color: var(--panel-quiet); }
  .turn .vector { font-family: Consolas, monospace; font-size: var(--font-caption); color: var(--panel-quiet); margin-top: 2px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; max-width: 40%; }
  .turn .pills { display: flex; flex-wrap: wrap; gap: var(--gap-small); margin: 1px 0; flex: 1; min-width: 0; }
  .turn .stack { display: flex; flex-direction: column; gap: var(--gap-small); flex: 1; min-width: 0; }
  .tpill { background: var(--tint); color: var(--panel-ink); white-space: nowrap; }
  .tpill.half { max-width: 50%; }
  .tpill .words { overflow: hidden; text-overflow: ellipsis; min-width: 0; }
  .tpill.kind { background: var(--field); padding: var(--pill-inset) var(--pill-inset) var(--pill-inset) 10px; }
  .pill .kindbox { background: var(--tint); color: var(--panel-quiet); }
  /* A tier's badge keeps its tier's own colour, not the tint every other badge takes. */
  .pill .pill.tier-Bronze { background: #f1d8c2; } .pill .pill.tier-Silver { background: #e2e5ea; } .pill .pill.tier-Gold { background: #f6e7a8; }
  .pill .pill:is(.tier-Bronze, .tier-Silver, .tier-Gold) { color: #1b2738; }
  .tpill b { font-weight: 400; }
  .tpill[data-copy] { cursor: copy; } .tpill.copied { background: #d9f0dc; border-color: #2e7d32; }
  /* Packed Prompt's parts in a pastel by what each is, named by the legend above them, so an instruction never reads as a memory. */
  .tpill.packed-instruction, .packed-legend .packed-instruction { background: #dbe8f7; } .tpill.packed-chunk, .packed-legend .packed-chunk { background: #dcefdc; }
  .tpill.packed-conversation, .packed-legend .packed-conversation { background: #ece0f5; } .tpill.packed-prompt, .packed-legend .packed-prompt { background: #fdf3d0; }
  .packed-legend { display: flex; flex-wrap: wrap; gap: var(--gap-medium); font-size: var(--font-caption); color: var(--panel-quiet); }
  .packed-legend i { display: inline-block; width: 10px; height: 10px; border: var(--outline); border-radius: var(--corner-radius); margin-right: var(--gap-small); vertical-align: -1px; }
  .spin { width: 12px; height: 12px; border: 2px solid #c7d6e6; border-top-color: var(--accent); border-radius: 50%; animation: spin 0.9s linear infinite; flex: none; margin-top: 1px; }
  @keyframes spin { to { transform: rotate(360deg); } }
  .score { display: grid; grid-template-columns: 72px 160px auto minmax(0, 1fr); column-gap: var(--gap-medium); align-items: center; font-size: var(--font-label); line-height: 1.15; }
  .score .bar { height: 9px; background: var(--tint); border-radius: var(--corner-radius); }
  .score .bar span { display: block; height: 100%; background: var(--button); border-radius: var(--corner-radius); }
  .score .tpill { max-width: 420px; }
  .score .numbers { white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .score .equation { grid-column: 2 / span 3; font-size: var(--font-label); color: var(--panel-quiet); margin-bottom: var(--gap-small); user-select: text; }
  .score .equation .total { font-weight: 400; font-size: var(--font-body); color: var(--panel-ink); }
  .timeline { background: var(--field); border-radius: var(--corner-radius); padding: var(--gap-small) var(--gap-medium); display: flex; align-items: flex-start; min-width: 0; }
  .timeline .stretch { flex: 1; min-width: 0; display: flex; flex-direction: column; }
  .timeline .lane { position: relative; height: 16px; }
  .timeline .lane .rule { position: absolute; top: 0; bottom: 0; width: 1px; background: var(--panel-line); }
  .timeline .lane .step { position: absolute; top: 1px; height: 14px; }
  .timeline .ticks { position: relative; height: 13px; font-size: var(--font-caption); color: var(--panel-quiet); }
  .timeline .ticks span { position: absolute; top: 1px; white-space: nowrap; }
  .timeline .break { width: 52px; flex: none; display: flex; flex-direction: column; align-items: center; font-size: var(--font-caption); color: var(--panel-quiet); }
  .timeline .legend { align-self: center; display: flex; gap: var(--gap-medium); border: var(--outline); border-radius: var(--corner-radius); padding: 1px var(--gap-small) 2px; margin-top: 2px; font-size: var(--font-caption); color: var(--panel-ink); white-space: nowrap; max-width: 100%; overflow: hidden; }
  .timeline .legend i { display: inline-block; width: 7px; height: 7px; border-radius: var(--corner-radius); margin-right: 3px; vertical-align: middle; }
  .turn .lanes .label { height: 16px; padding-top: 3px; box-sizing: border-box; margin-top: 0; }
  .turn .footer { display: flex; flex-wrap: wrap; gap: var(--gap-small); margin: var(--gap-small) 0 0 120px; }
  .turn .when { position: absolute; right: -5px; bottom: -5px; background: var(--field); border-radius: var(--corner-radius); }
  .turn .when span { display: inline-block; font-size: var(--font-label); padding: 0 var(--gap-small) 1px; border-radius: var(--corner-radius); color: var(--panel-quiet); border: 1px solid var(--panel-line); }
  .graph-page { display: grid; grid-template-columns: minmax(0, 1fr) 320px; gap: var(--gap-medium); background: #0b1622; border-radius: var(--corner-radius); padding: var(--gap-medium); }
  .graph-page.collapsed { grid-template-columns: minmax(0, 1fr) 40px; }
  .graph-stage { position: relative; min-height: 0; }
  .graph-stage iframe { width: 100%; height: 100%; border: 0; display: block; }
  .graph-status { position: absolute; top: 10px; right: 10px; padding: var(--gap-small) var(--gap-medium); border-radius: var(--corner-radius); background: rgba(19, 42, 64, .8); border: 1px solid #3a5878; color: #d6e2ee; font-size: var(--font-body); pointer-events: none; }
  .graph-overlay { position: absolute; inset: 0; background: #0b1622; border-radius: var(--corner-radius); display: flex; align-items: center; justify-content: center; text-align: center; color: #d6e2ee; font-size: var(--font-body); padding: 24px; }
  .graph-overlay[hidden] { display: none; }
  .graph-overlay .title { font-size: var(--font-panel-heading); font-weight: 400; color: #fff; margin-bottom: var(--gap-medium); }
  .graph-side { background: #132a40; border: 1px solid #3a5878; border-radius: var(--corner-radius); padding: var(--gap-large); color: #d6e2ee; font-size: var(--font-body); overflow-y: auto; display: flex; flex-direction: column; gap: var(--gap-small); min-height: 0; }
  .graph-collapse { align-self: flex-end; background: transparent; border: 0; color: #d6e2ee; font-size: var(--font-panel-heading); padding: 0 var(--gap-small); }
  .graph-side-name { display: none; writing-mode: vertical-rl; cursor: pointer; }
  .graph-page.collapsed .graph-side { padding: var(--gap-medium) var(--gap-small); }
  .graph-page.collapsed .graph-side-name { display: block; }
  .graph-page.collapsed .graph-side-content { display: none; }
  .graph-search { border: 1px solid #3a5878; border-radius: var(--corner-radius); padding: var(--gap-medium); display: flex; flex-direction: column; gap: var(--gap-medium); }
  .graph-search input { background: var(--field); color: var(--control-ink); border: var(--outline); border-radius: var(--corner-radius); padding: var(--gap-small) var(--gap-small); font-size: var(--font-control); }
  .graph-hops { display: flex; justify-content: space-between; align-items: center; }
  .graph-hops input { width: 80px; }
  .graph-search-line { font-size: var(--font-label); }
  .graph-search button { background: var(--field); color: var(--control-ink); border: var(--outline); border-radius: var(--corner-radius); padding: var(--gap-small) var(--gap-medium); font-size: var(--font-control); }
  .graph-side-content { display: flex; flex-direction: column; gap: var(--gap-small); flex: 1; min-height: 0; }
  .graph-frequent { display: flex; flex-direction: column; flex: 1; min-height: 160px; }
  .graph-frequent .panel-title { color: rgba(255, 255, 255, .6); }
  .graph-rule { height: 1px; background: rgba(255, 255, 255, .2); margin: var(--gap-small) 0; }
  .graph-selection .heading { font-weight: 400; color: #fff; margin: var(--gap-medium) 0 2px; overflow-wrap: anywhere; }
  .graph-selection .row-label { font-size: var(--font-label); color: rgba(255, 255, 255, .6); }
  .graph-selection .row-text { color: #fff; overflow-wrap: anywhere; user-select: text; margin-bottom: var(--gap-small); white-space: pre-wrap; }
  .graph-selection .note { color: rgba(255, 255, 255, .6); }
  .header-filter { display: flex; align-items: center; gap: var(--gap-small); cursor: pointer; font-weight: 400; width: 100%; }
  .header-filter .funnel { color: var(--panel-quiet); font-size: var(--font-caption); }
  .header-filter .hf-value { font-weight: 400; color: var(--panel-quiet); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .hf-pop { position: fixed; z-index: 70; background: var(--field); border: var(--outline); border-radius: var(--corner-radius); padding: var(--gap-small); box-shadow: 0 4px 14px rgba(0, 0, 0, .15); }
  .hf-pop input.filter-control, .hf-pop select.filter-control { width: 260px; max-width: none; }
  .hf-pop .hf-list { max-height: 360px; overflow-y: auto; display: flex; flex-direction: column; gap: var(--gap-small); font-size: var(--font-body); }
  .hf-pop .hf-list label { display: flex; gap: var(--gap-small); align-items: center; } .hf-pop .hf-list input { width: auto; }
  .node-menu .hf-option { font-size: var(--font-control); padding: 3px var(--gap-medium); cursor: pointer; border-radius: var(--corner-radius); } .node-menu .hf-option:hover { background: var(--chosen); }
  .data-table .dim { color: var(--panel-quiet); }
  .data-table .link-cell { color: var(--button); cursor: pointer; }
  .data-table .mono { font-family: Consolas, monospace; }
  /* A list beside the one row it opens, read as the tool writes it. */
  .split { display: grid; grid-template-columns: minmax(0, 3fr) minmax(0, 2fr); gap: var(--gap-medium); min-height: 0; }
  .detail-text { white-space: pre-wrap; font-size: var(--font-body); line-height: 1.5; }
  .evaluation-json { width: 100%; box-sizing: border-box; min-height: 360px; font-family: Consolas, monospace; font-size: var(--font-code); border: var(--outline); border-radius: var(--corner-radius); padding: var(--gap-small) var(--gap-medium); }
  tr.chosen td { background: var(--chosen); }
  tr.open-row { cursor: pointer; }
  .toolbar [hidden] { display: none; }
  td .row-buttons { display: inline-flex; gap: var(--gap-small); }
  td .row-buttons button { background: var(--field); color: var(--control-ink); border: var(--outline); border-radius: var(--corner-radius); padding: 2px var(--gap-medium); font-size: var(--font-compact-control); }
  /* Configure: an instruction a card with its words and who saved it, and a setting a slider with its value and what it does. */
  /* The desktop's standard buttons: 28 high at the body size, 22 high a size down inside a row of content, the accent for a box's one action. */
  .std { height: 28px; padding: 0 var(--gap-medium); font-size: var(--font-control); background: var(--field); color: var(--control-ink); border: var(--outline); border-radius: var(--corner-radius); display: inline-flex; align-items: center; gap: var(--gap-small); white-space: nowrap; }
  .std.small { height: 22px; padding: 0 var(--gap-small); font-size: var(--font-compact-control); gap: var(--gap-small); }
  .std.accent { background: var(--accent); border-color: var(--accent); color: #fff; }
  .std:disabled { opacity: .5; }
  /* The desktop's icons themselves, Windows' own icon font, on the machines the owner uses. */
  .mdl { font-family: "Segoe Fluent Icons", "Segoe MDL2 Assets"; font-size: 1em; line-height: 1; }
  /* Metadata as the desktop drew it: Words' table framed beside its filters, Locations' lines of pills, Exclusions' two drop areas of pills. */
  .sources-filter { font-size: var(--font-compact-control); padding: 1px var(--gap-small); border: var(--outline); border-radius: var(--corner-radius); margin-left: var(--gap-medium); }
  .words-body { display: grid; grid-template-columns: minmax(0, 1fr) 180px; gap: var(--gap-medium); min-height: 0; }
  .words-frame { border: var(--outline); border-radius: var(--corner-radius); display: flex; flex-direction: column; min-height: 0; }
  .words-frame .data-table { flex: 1; }
  /* The Rules page: each rule a line of its own, its name in light blue, large enough to read without glasses. */
  .rules { padding: var(--gap-medium) var(--gap-large); font-size: var(--font-panel-heading); line-height: 1.55; }
  .rules .rule-heading { margin: var(--gap-large) 0 var(--gap-small); color: var(--panel-ink); } .rules .rule-heading.level-1 { font-size: var(--font-page-heading); } .rules .rule-heading.level-2 { font-size: var(--font-panel-heading); } .rules .rule-heading.level-3 { font-size: var(--font-body); }
  .rules .rule { margin: var(--gap-small) 0; padding-left: 14px; border-left: 3px solid var(--panel-line); } .rules .rule.sub { margin-left: 22px; }
  .nightly-card { margin: 0 0 var(--gap-medium); display: flex; flex-direction: column; gap: var(--gap-small); font-size: var(--font-body); background: var(--selected); color: #fff; border: 0; border-radius: var(--corner-radius); padding: var(--gap-medium); }
  .nightly-name { font-size: var(--font-panel-heading); } .nightly-quiet { color: #c9d7e8; font-size: var(--font-label); } .nightly-step { margin-left: 18px; } .nightly-result { background: #b42318; color: #fff; border-radius: var(--corner-radius); padding: 0 var(--gap-small); font-size: var(--font-label); }
  .nightly-card.failing { outline: 3px solid #f97066; } .nightly-error { color: #fff; background: #b42318; border-radius: var(--corner-radius); padding: var(--gap-small) var(--gap-medium); font-size: var(--font-body); }
  .description-view { padding: var(--gap-small) var(--gap-small); font-size: var(--font-body); line-height: 1.45; cursor: text; min-height: 40px; border: var(--outline); border-radius: var(--corner-radius); }
  /* Each document's summary, read before the wall of text below it. */
  .rules .summary { margin: 0 0 var(--gap-large); padding: var(--gap-medium); background: var(--tint); border-left: 3px solid var(--link); color: var(--panel-ink); }
  .rules .rule-name { color: var(--link); } .rules code { font-size: var(--font-code); color: var(--code-ink); } .rules .match { background: #fff1a8; }
  .reading { padding: 24px; font-size: var(--font-body); color: var(--panel-quiet); }
  .words-pager { display: flex; align-items: center; padding: var(--gap-small) var(--gap-medium); border-top: 1px solid var(--panel-line); font-size: var(--font-body); color: var(--panel-quiet); }
  .words-pager span { flex: 1; text-align: center; }
  .words-pane { overflow-y: auto; display: flex; flex-direction: column; gap: var(--gap-large); font-size: var(--font-body); }
  .words-pane .pane-title { font-weight: 400; margin-bottom: var(--gap-small); }
  .words-pane label { display: flex; gap: var(--gap-small); align-items: center; margin: 2px 0; }
  .data-table .word-cell { font-weight: 400; color: var(--link); }
  .data-table .unused { opacity: .6; }
  .quiet-line { color: var(--panel-quiet); }
  .location-lines { display: flex; flex-direction: column; gap: var(--gap-small); }
  .location-line { display: flex; flex-wrap: wrap; gap: var(--gap-small); }
  .location-pill { background: #eef5fc; color: #0f4c93; cursor: pointer; }
  .location-pill.leaf { cursor: default; }
  .location-pill.chosen { background: var(--selected); color: #fff; }
  .exclusion-add { display: grid; grid-template-columns: 220px 1fr auto; gap: var(--gap-medium); }
  .exclusion-add input { font-size: var(--font-panel-heading); border: var(--outline); border-radius: var(--corner-radius); padding: var(--gap-small) var(--gap-medium); }
  .exclusion-heading { font-size: var(--font-panel-heading); font-weight: 400; color: var(--link); }
  .exclusion-heading-row { display: flex; align-items: center; gap: var(--gap-medium); } .exclusion-heading-row .exclusion-heading { flex: 1; }
  .exclusion-area { border-radius: var(--corner-radius); padding: var(--gap-medium); min-height: 48px; display: flex; flex-wrap: wrap; gap: var(--gap-small); align-content: flex-start; box-sizing: border-box; }
  .exclusion-area.excluded { background: #fdf2f2; border: 1px solid #e8b4b4; }
  .exclusion-area.proposed { background: #f3f7fb; border: var(--outline); }
  .exclusion-area.over { outline: 2px solid var(--accent); outline-offset: 2px; }
  .exclusion-pill { cursor: grab; user-select: none; }
  .excluded .exclusion-pill { background: #b42318; border: 1px solid #912018; color: #fff; }
  .proposed .exclusion-pill { background: #fff; border: var(--outline); color: #0f4c93; }
  .exclusion-area .empty { font-size: var(--font-body); color: var(--panel-quiet); }
  /* Logs as the desktop drew it: the table filtered from its headings, a run's detail rows indented, and the pressed row whole in the panel under it. */
  .log-detail { background: var(--tint); border: var(--outline); border-radius: var(--corner-radius); max-height: 320px; overflow-y: auto; padding: var(--gap-medium) var(--gap-medium); display: flex; flex-direction: column; gap: var(--gap-small); }
  .log-detail-head { display: flex; gap: var(--gap-medium); align-items: flex-start; }
  .log-detail-head span { flex: 1; font-size: var(--font-panel-heading); font-weight: 400; color: var(--panel-ink); user-select: text; white-space: pre-wrap; }
  .log-detail-facts { font-size: var(--font-body); color: var(--panel-quiet); user-select: text; }
  .log-detail-text { font-size: var(--font-code); font-family: Consolas, monospace; color: var(--panel-ink); white-space: pre-wrap; user-select: text; }
  /* Logs' views press like a cassette recorder's keys: one down at a time, pressing another lets it up. */
  .toolbar .cassette { display: inline-flex; } .toolbar .cassette button { border-radius: 0; margin: 0; } .toolbar .cassette button + button { border-left: 0; }
  .toolbar .cassette button:first-child { border-radius: var(--corner-radius) 0 0 var(--corner-radius); } .toolbar .cassette button:last-child { border-radius: 0 var(--corner-radius) var(--corner-radius) 0; }
  /* A key held down is Selected, as the open page in the side bar is, so what is chosen reads alike on every page. */
  .toolbar .cassette button.down { background: var(--selected); color: #fff; border-color: var(--selected); }
  .deploy-runs { font-size: var(--font-body); display: flex; flex-direction: column; gap: var(--gap-small); } .deploy-runs .dim { color: var(--panel-quiet); }
  .data-table .level-ERROR { color: #b42318; font-weight: 400; } .data-table .level-WARN { color: #8a5a00; }
  /* Benchmarks as the desktop drew them: a blue box per benchmark of darker set cards, each with its badge off its corner; Questions' blue cards in
     three columns, a contested one edged white; Question Sets' table beside its mix and the chosen set's questions. */
  .toolbar .bar-rule { width: 1px; align-self: stretch; background: var(--control-line); margin: 0 var(--gap-small); }
  .toolbar .check { display: inline-flex; gap: var(--gap-small); align-items: center; font-size: var(--font-body); } .toolbar .check.at-right { margin-left: auto; }
  .bench-group { background: #1f4466; border-radius: var(--corner-radius); padding: var(--gap-small) var(--gap-medium) var(--gap-medium); margin-bottom: var(--gap-small); color: #fff; }
  .bench-group > .head { display: flex; gap: var(--gap-medium); align-items: baseline; cursor: pointer; font-size: var(--font-panel-heading); font-weight: 400; }
  .bench-group > .head .reference { font-size: var(--font-body); font-weight: 400; color: #d6e2ee; }
  .set-card { position: relative; margin: var(--gap-small) var(--gap-small) var(--gap-small) 0; background: #2b5580; border: 2px solid transparent; border-radius: var(--corner-radius); padding: var(--gap-medium); display: flex; gap: var(--gap-medium); cursor: pointer; }
  .set-card.selected { border-color: #fff; }
  .set-card .name { font-size: var(--font-body); font-weight: 400; } .set-card .line { font-size: var(--font-body); color: #d6e2ee; margin-left: 10px; }
  .set-card .facts { font-size: var(--font-label); color: #afc4d8; margin-top: var(--gap-small); }
  .badge-hang { position: absolute; right: -5px; bottom: -9px; background: var(--field); border-radius: var(--corner-radius); }
  /* An evaluation is a benchmark's blue box and its runs are set cards, as the desktop drew both; a run's account opens inside its card. */
  .evaluation-box > .head .evaluation-buttons { margin-left: auto; display: inline-flex; gap: var(--gap-small); }
  .evaluation-box > .head button.icon { width: 24px; height: 24px; padding: 0; font-size: var(--font-control); line-height: 1.6; text-align: center; }
  .run-card { flex-direction: column; } .run-card .run-body { min-width: 0; width: 100%; }
  .run-card .run-title { display: flex; align-items: center; gap: var(--gap-medium); } .run-card .run-title .state-badge { background: var(--field); }
  .evaluation-box .head .evaluation-score { margin-left: auto; font-weight: 400; } .evaluation-box .head .evaluation-trend { margin-left: auto; color: #cfe0f5; }
  .evaluation-box .head .evaluation-trend + .evaluation-score { margin-left: var(--gap-medium); } .evaluation-box > .head .evaluation-score + .evaluation-buttons { margin-left: 12px; }
  .run-card .run-score { margin-left: auto; font-size: var(--font-body); font-weight: 400; } .run-card .run-title .state-badge { margin-left: var(--gap-medium); }
  .run-card .run-foot { display: flex; align-items: center; gap: var(--gap-medium); } .run-card .run-foot button { margin-left: auto; }
  .question-box { margin-bottom: var(--gap-medium); border: var(--outline); } .question-box > .head { cursor: default; } .question-box > .head .state-badge { margin-left: auto; background: var(--field); }
  /* A question's answer as a chat: what was sent on the right, the reply on the left, each pressed to expand. */
  .answer-card { display: flex; flex-direction: column; gap: var(--gap-medium); margin: var(--gap-medium) 0; }
  .answer-card .bubble { max-width: 80%; border-radius: var(--corner-radius); padding: var(--gap-medium) var(--gap-medium); cursor: pointer; font-size: var(--font-panel-heading); line-height: 1.5; }
  .answer-card .bubble.sent { align-self: flex-end; background: var(--chosen); color: var(--panel-ink); }
  .answer-card .bubble.reply { align-self: flex-start; background: var(--field); color: var(--panel-ink); border: var(--outline); }
  .answer-card .who { font-size: var(--font-body); color: var(--panel-quiet); margin-bottom: 2px; } .answer-card .who .memory { margin-left: var(--gap-small); }
  .answer-card .thumbs { float: right; } .answer-card .thumb { background: none; border: 1px solid transparent; border-radius: var(--corner-radius); font-size: var(--font-panel-heading); padding: 0 var(--gap-small); opacity: .35; cursor: pointer; }
  .answer-card .thumb:hover { opacity: .8; } .answer-card .thumb.on { opacity: 1; border-color: #8fc3ff; }
  .answer-card .said { white-space: pre-wrap; user-select: text; }
  .answer-card .said.collapsed { max-height: 4.5em; overflow: hidden; -webkit-mask-image: linear-gradient(#000 60%, transparent); }
  .answer-card .more { border-top: 1px solid var(--panel-line); margin-top: var(--gap-medium); padding-top: var(--gap-small); }
  .answer-card .named { font-size: var(--font-body); line-height: 1.5; margin-bottom: var(--gap-small); white-space: pre-wrap; } .answer-card .named b { margin-right: var(--gap-small); }
  .answer-card .criteria { display: grid; grid-template-columns: max-content 1fr; gap: var(--gap-small) var(--gap-medium); font-size: var(--font-body); margin: var(--gap-small) 0; }
  #evaluationsDetail[hidden] { display: none; }
  .run-none { font-size: var(--font-label); color: #afc4d8; margin: var(--gap-small) 0 2px var(--gap-small); }
  .state-badge.failed { color: #9b1c1c; background: rgba(155, 28, 28, .1); border-color: rgba(155, 28, 28, .5); }
  .state-badge.running { color: #1f4f80; background: rgba(143, 195, 255, .12); border-color: rgba(143, 195, 255, .6); }
  .state-badge { display: inline-block; font-size: var(--font-caption); padding: 0 var(--gap-small) 1px; border-radius: var(--corner-radius); border: 1px solid; white-space: nowrap; }
  .state-badge.done { color: #1b7f4b; background: rgba(27, 127, 75, .12); border-color: rgba(27, 127, 75, .55); }
  .state-badge.partial { color: #8a5a00; background: rgba(237, 161, 0, .14); border-color: rgba(237, 161, 0, .6); }
  .state-badge.none { color: var(--panel-quiet); background: rgba(200, 214, 232, .1); border-color: rgba(200, 214, 232, .5); }
  .set-detail { background: var(--field); border: var(--outline); border-radius: var(--corner-radius); padding: var(--gap-medium) var(--gap-large); display: flex; flex-direction: column; gap: var(--gap-medium); }
  .set-detail .title { font-size: var(--font-panel-heading); font-weight: 400; } .set-detail .description { font-size: var(--font-body); color: var(--panel-quiet); }
  .set-detail .facts { display: grid; grid-template-columns: max-content 1fr; gap: var(--gap-small) var(--gap-large); font-size: var(--font-body); } .set-detail .facts span:nth-child(odd) { font-weight: 400; }
  .question-cards { display: grid; grid-template-columns: repeat(3, minmax(0, 1fr)); gap: var(--gap-small); margin: 0 var(--gap-medium) var(--gap-medium) 0; align-items: stretch; }
  .question-card { background: #1f4466; border: 2px solid #1f4466; border-radius: var(--corner-radius); padding: var(--gap-small) var(--gap-medium); display: flex; flex-direction: column; gap: var(--gap-small); color: #fff; }
  .question-card.contested { border-color: #fff; }
  .question-card .lines { cursor: pointer; display: flex; flex-direction: column; gap: var(--gap-small); flex: 1; }
  .question-card .question { font-size: var(--font-panel-heading); } .question-card .expected { font-size: var(--font-body); color: #c9d6e3; }
  .question-card .footing { font-size: var(--font-label); color: #c9d6e3; cursor: pointer; } .question-card .footing b { color: #fff; }
  .contest-box { background: #eef5fc; border: 1px solid #c8ddef; border-radius: var(--corner-radius); padding: var(--gap-medium) var(--gap-medium); display: flex; flex-direction: column; gap: var(--gap-small); color: #000; font-size: var(--font-body); }
  .contest-box textarea { min-height: 48px; font: inherit; font-size: var(--font-control); border: var(--outline); border-radius: var(--corner-radius); padding: var(--gap-small) var(--gap-small); }
  .contest-box .presses { display: flex; gap: var(--gap-medium); }
  .set-line { display: flex; gap: var(--gap-medium); align-items: center; font-size: var(--font-body); }
  .question-sets { display: grid; grid-template-columns: max-content minmax(0, 1fr); gap: var(--gap-medium); min-height: 0; }
  .question-sets-right { display: flex; flex-direction: column; gap: var(--gap-medium); min-height: 0; }
  .qs-row { display: grid; grid-auto-flow: column; grid-auto-columns: 84px; grid-template-columns: 86px; gap: var(--gap-small); padding: var(--gap-small) var(--gap-medium); border-radius: var(--corner-radius); margin-bottom: 2px; font-size: var(--font-body); color: #1f2937; align-items: center; }
  .qs-row span { text-align: center; } .qs-row span:first-child { text-align: left; font-weight: 400; }
  .qs-row.header { background: var(--tint); font-size: var(--font-label); font-weight: 400; } .qs-row.plain { background: var(--field); }
  .qs-row.set { background: #e8f1fa; cursor: pointer; } .qs-row.set.chosen { background: var(--selected); color: #fff; }
  .qs-bar { display: grid; grid-template-columns: 170px minmax(40px, 1fr) auto; gap: var(--gap-medium); align-items: center; font-size: var(--font-body); color: var(--panel-ink); margin-bottom: var(--gap-small); }
  .qs-bar .track span { display: block; height: 14px; border-radius: var(--corner-radius); background: #0e2740; }
  .question-set-detail { border: var(--outline); border-radius: var(--corner-radius); padding: var(--gap-medium) var(--gap-large); flex: 1; min-height: 0; }
  .question-set-detail .set-title { font-size: var(--font-panel-heading); font-weight: 400; color: var(--panel-ink); }
  .question-set-detail .stratum { font-size: var(--font-panel-heading); font-weight: 400; color: var(--panel-ink); margin: var(--gap-medium) 0 2px; }
  .question-set-detail .item { font-size: var(--font-body); color: var(--panel-quiet); margin: 1px 0 1px 12px; user-select: text; }
  /* The dashboard's own: the list Add Widget opens, each offer a line with its Add, and the ✕ on a widget's title that takes it off. */
  /* Add Widget is one big button floating in the dashboard's bottom right, its picker above it, so the grid has the page's whole height. */
  #page-dashboard { position: relative; }
  .dashboard-add { position: absolute; right: 18px; bottom: 18px; z-index: 30; display: flex; align-items: center; gap: var(--gap-medium); }
  .dashboard-add .status { color: var(--panel-quiet); font-size: var(--font-body); }
  .dashboard-add button.std { height: auto; padding: var(--gap-medium) var(--gap-large); font-size: var(--font-panel-heading); box-shadow: 0 6px 18px rgba(0, 0, 0, .25); }
  .widget-picker { position: absolute; bottom: 72px; right: 18px; z-index: 30; box-shadow: 0 6px 18px rgba(0, 0, 0, .25); background: var(--field); border-radius: var(--corner-radius); padding: var(--gap-medium) var(--gap-medium); display: flex; flex-direction: column; gap: var(--gap-small); max-width: 520px; font-size: var(--font-body); }
  .widget-picker[hidden] { display: none; }
  .widget-offer { display: flex; gap: var(--gap-medium); align-items: center; justify-content: space-between; }
  .widget-remove { margin-left: var(--gap-small); background: transparent; border: 0; color: var(--panel-quiet); font-size: var(--font-control); cursor: pointer; padding: 0 2px; }
  .widget-remove:hover { color: #b42318; }
  .widget-line { font-size: var(--font-body); margin: 2px 0; } .widget-line .dim, .widget-line.dim, .widget-offer .dim { color: var(--panel-quiet); }
  /* The Queue: a box per subject that expands and collapses, and the details pane beside the list, the bar between them dragged to size it. */
  .subject-head { display: flex; gap: var(--gap-medium); cursor: pointer; }
  .subject-head .chevron { margin-left: auto; font-family: "Segoe MDL2 Assets", "Segoe Fluent Icons"; font-size: var(--font-caption); color: var(--panel-quiet); padding: 2px var(--gap-small); }
  .subject-head .subject-title:hover { text-decoration: underline; } .subject-head.top .subject-title { font-size: var(--font-panel-heading); } .subject-head.chosen, .pill-full.chosen { background: var(--selected); border-color: var(--selected); }
  .detail-pair { display: grid; grid-template-columns: 1fr 1fr; gap: var(--gap-medium); } .subject-head .count { font-weight: 400; color: var(--panel-quiet); font-size: var(--font-label); }
  .subject-body { display: flex; flex-direction: column; gap: var(--gap-small); padding: var(--gap-small) 0 0 10px; }
  .queue-split { display: grid; grid-template-columns: minmax(0, 1fr); gap: 0; min-height: 0; }
  .splitter { cursor: col-resize; width: 6px; background: transparent; border-left: 1px solid var(--panel-line); margin-left: var(--gap-small); }
  .splitter[hidden] { display: none; } .splitter:hover { background: #dbe3ee; }
  .queue-detail { display: flex; flex-direction: column; gap: var(--gap-medium); font-size: var(--font-body); }
  .queue-detail[hidden] { display: none; }
  .detail-head { display: flex; align-items: flex-start; gap: var(--gap-medium); } .detail-title { flex: 1; font-size: var(--font-panel-heading); font-weight: 400; } input.detail-title { font-size: var(--font-body); min-width: 0; }
  .detail-field { display: flex; flex-direction: column; gap: var(--gap-small); } .detail-field span { font-weight: 400; color: var(--panel-quiet); font-size: var(--font-label); }
  .detail-field input, .detail-field select, .detail-field textarea { font: inherit; font-size: var(--font-control); border: var(--outline); border-radius: var(--corner-radius); padding: var(--gap-small) var(--gap-small); }
  .detail-buttons { display: flex; gap: var(--gap-medium); align-items: center; }
  .detail-section { font-weight: 400; margin-top: var(--gap-small); border-top: 1px solid var(--panel-line); padding-top: var(--gap-small); }
  .history-row { margin: 2px 0; } .history-row .when { color: var(--panel-quiet); }
  .timeline { display: flex; flex-direction: column; gap: var(--gap-small); } .timeline input[type=range] { width: 100%; }
  .timeline-at { border: var(--outline); border-radius: var(--corner-radius); padding: var(--gap-small) var(--gap-medium); } .timeline-at .when { color: var(--panel-quiet); }
  .queue-as-of { display: inline-flex; align-items: center; gap: var(--gap-small); } .queue-as-of input { width: 160px; }
  .timeline-at .changed { font-weight: 600; } .timeline-at .comment-text { margin-top: var(--gap-small); }
  .comment { border: var(--outline); border-radius: var(--corner-radius); padding: var(--gap-small) var(--gap-medium); margin: var(--gap-small) 0; color: var(--panel-ink); }
  .comment.completed { border-color: rgba(27, 127, 75, .55); background: rgba(27, 127, 75, .05); }
  .comment-head .when { color: var(--panel-quiet); } .comment-text { white-space: pre-wrap; user-select: text; margin-top: 2px; }
  .queue-list .badge.due { background: #e6f0fa; color: #1f4f80; } .queue-list .badge.late { background: #fbe3e3; color: #9b1c1c; } .badge.approved { background: #e3f4e6; color: #1e6b2e; }
  .queue-node { position: relative; display: flex; align-items: center; gap: var(--gap-small); } .subject-box.queue-node { display: block; }
  .queue-node .grip { font-size: var(--font-caption); color: var(--panel-quiet); opacity: 0; cursor: move; user-select: none; } .queue-node:hover > .grip, .subject-head:hover > .grip { opacity: .8; }
  /* A pill's grip sits outside it, so a pill starts where a box's heading starts under the same parent. */
  .queue-node > .grip { position: absolute; left: -10px; }
  .queue-node.dragging { opacity: .5; } #queueRows { min-height: 100%; } .queue-list.drop-top { outline: 1px dashed #000; outline-offset: -1px; } .head-badges { display: inline-flex; gap: var(--gap-small); font-weight: 400; margin-left: auto; }
  .drop-before { box-shadow: inset 0 3px 0 var(--drop-mark); } .drop-after { box-shadow: inset 0 -3px 0 var(--drop-mark); } .drop-into { outline: 2px solid var(--drop-mark); }
  /* An open group ends in an empty dashed pill to drop a last child on, shown only while a row is dragged. */
  /* An open group's last gap, a line only while a row is dragged and marked where it would land, as the line between two rows is. */
  .queue-drop-line { display: none; height: 3px; } #queueRows:has(.dragging) .queue-drop-line { display: block; }
  .queue-drop-line.drop-line-over { background: var(--drop-mark); }
  .comment-box { font: inherit; font-size: var(--font-body); border: var(--outline); border-radius: var(--corner-radius); padding: var(--gap-small) var(--gap-small); }
  .std.complete { background: #1b7f4b; border-color: #1b7f4b; color: #fff; }
  /* The side bar is always arrangeable: each item's faint grip drags it, a page's children sit indented under it and move with it. */
  /* Eve's mark sits white at the foot of the side bar, as wide as it, so every page carries her signature. */
  /* The mark is sized by itself rather than by the side bar, so the side bar is as wide as its words and no wider. */
  #nav .nav-mark { display: block; width: 120px; max-width: 100%; margin: auto auto var(--gap-small); padding-top: 24px; opacity: .9; }
  .nav-tools { margin-top: var(--gap-large); display: flex; gap: var(--gap-medium); } .nav-tools button { font-size: var(--font-compact-control); color: var(--ink-quiet); }
  .nav-section { min-height: 6px; }
  .nav-item { position: relative; } .nav-item.dragging { opacity: .5; }
  .nav-item .grip { position: absolute; left: -12px; top: 5px; font-size: var(--font-caption); color: var(--grip); opacity: .6; cursor: move; user-select: none; }
  .nav-item:hover > .grip { opacity: 1; color: var(--ink-strong); }
  /* A group moves by its grip as a page does, and a page inside a group sits as a child does under its page, so every level lines up. */
  #nav .group { position: relative; } #nav .group > .grip { position: absolute; left: -12px; top: 3px; font-size: var(--font-caption); color: var(--grip); opacity: .6; cursor: move; user-select: none; } #nav .group:hover > .grip { opacity: 1; color: var(--ink-strong); } #nav .group.dragging { opacity: .5; }
  /* A page in a group, and a tab under its page, start a step in from the group's name, past their grip. */
  .nav-item.in-group > .grip { left: 2px; top: 6px; opacity: .45; } #nav .nav-item.in-group > a { padding-left: 26px; }
  .nav-child { position: relative; } .nav-child .grip { left: 2px; top: 4px; opacity: .45; } .nav-child:hover .grip { opacity: 1; color: var(--ink-strong); } .nav-child.dragging { opacity: .5; }
  #nav a.child { padding: 3px var(--gap-medium) 3px 26px; font-size: var(--font-body); }
  /* A group or a page with tabs is a box, as the desktop draws them: its name pressed expands or collapses it, its chevron at the right says which,
     its grip at the left moves it; collapsed until opened, and only one open at a time, so the side bar stays one short list. */
  #nav .nav-box { position: relative; border: 1px solid var(--nav-line); border-radius: var(--corner-radius); margin: var(--gap-small) 0; padding: 2px var(--gap-small) var(--gap-small); }
  #nav .nav-box.open { border-color: var(--nav-line-open); }
  #nav .nav-box > .grip, #nav .nav-box > .group > .grip { position: absolute; left: 2px; top: 9px; font-size: var(--font-caption); color: #a9bdd3; opacity: 0; cursor: move; user-select: none; }
  #nav .nav-box:hover > .grip, #nav .nav-box:hover > .group > .grip { opacity: .8; }
  /* A grip stands one gap from its word at every level, so a group's name starts past its grip as a child's does. */
  #nav .nav-box .group, #nav .nav-box > a.top { display: flex; align-items: center; justify-content: space-between; gap: var(--gap-large); margin: 0; padding: var(--gap-small) var(--gap-small) var(--gap-small) 18px; cursor: pointer; }
  #nav .chevron { font-family: "Segoe MDL2 Assets", "Segoe Fluent Icons"; font-size: var(--font-caption); color: #a9bdd3; }
  /* Settings sits at the foot of the side bar, as an app's settings do, rather than beside who is signed in. */
  #nav [contenteditable="true"] { outline: 1px dashed var(--nav-line-edit); border-radius: var(--corner-radius); }
  /* Configure as the desktop drew it: Packing's blue box of six callouts, and Instructions' add box over a card per instruction. */
  .lead { font-size: var(--font-body); color: var(--panel-quiet); }
  .blue-box { background: #1f4466; border-radius: var(--corner-radius); padding: var(--gap-small) var(--gap-medium) var(--gap-medium); display: flex; flex-direction: column; gap: var(--gap-small); }
  .blue-box .box-head { display: flex; align-items: center; gap: var(--gap-medium); }
  .blue-box .box-head .title { flex: 1; font-size: var(--font-panel-heading); font-weight: 400; color: #fff; }
  .white-box { background: var(--field); border-radius: var(--corner-radius); padding: var(--gap-medium) var(--gap-medium); display: flex; flex-direction: column; gap: var(--gap-medium); }
  .callout { background: #eef5fc; border: 1px solid #c8ddef; border-radius: var(--corner-radius); padding: var(--gap-medium) var(--gap-medium); display: flex; align-items: center; gap: var(--gap-medium); }
  .callout .name { width: 190px; flex: none; font-size: var(--font-body); font-weight: 400; color: #000; }
  .callout input[type=range] { width: 180px; flex: none; }
  .callout .number { width: 36px; flex: none; font-size: var(--font-body); color: #000; }
  .callout .meaning { font-size: var(--font-label); color: #000; opacity: .65; max-width: 560px; }
  .callout .model { width: 190px; flex: none; font-size: var(--font-body); color: #000; }
  #summaryModels { display: flex; flex-direction: column; gap: var(--gap-medium); margin-top: var(--gap-medium); }
  .hint-line { font-size: var(--font-label); color: var(--panel-ink); opacity: .65; }
  .body-line { font-size: var(--font-body); color: var(--panel-ink); }
  .add-box { background: var(--tint); border: var(--outline); border-radius: var(--corner-radius); padding: var(--gap-small) var(--gap-medium); display: flex; gap: var(--gap-medium); align-items: flex-start; }
  .add-box input, .instruction-card textarea { flex: 1; font: inherit; font-size: var(--font-control); border: var(--outline); border-radius: var(--corner-radius); padding: var(--gap-small) var(--gap-small); }
  .instruction-card { margin: 2px 0; padding: var(--gap-small) var(--gap-medium); background: #e8f1fa; border: var(--outline); border-radius: var(--corner-radius); display: flex; flex-direction: column; gap: var(--gap-small); }
  .instruction-card .row { display: flex; gap: var(--gap-medium); align-items: flex-start; }
  .instruction-card .text { flex: 1; font-size: var(--font-body); color: var(--panel-ink); white-space: pre-wrap; user-select: text; }
  .instruction-card .actions { display: flex; gap: var(--gap-small); }
  .instruction-card .footer { font-size: var(--font-label); color: var(--panel-quiet); white-space: nowrap; }
  .settings input[type=number] { width: 64px; font: inherit; font-size: var(--font-control); border: var(--outline); border-radius: var(--corner-radius); padding: 2px var(--gap-small); }
  /* Where a page's data comes from sits above it, one short chart, a bar a source. */
  .panel.sources { height: 190px; flex: none; display: flex; flex-direction: column; }
  /* A pill is one thing that can be pressed or dragged: a word, a queue item. */
  .pill-area { display: flex; flex-wrap: wrap; align-content: flex-start; gap: var(--gap-small); padding: var(--gap-small); }
  .pill-area.over, .pill.over { outline: 2px solid var(--accent); outline-offset: 2px; }
  .pill .quiet { color: var(--panel-quiet); font-size: var(--font-label); }
  /* The queue reads as nested pills, a child under its parent by a step and a line, an item's dependencies named on it. */
  .queue-list { display: flex; flex-direction: column; gap: var(--gap-small); }
  .queue-row { border-left: 1px solid var(--panel-line); }
  .queue-row.top { border-left: 0; }
  .queue-row .pill { max-width: 100%; white-space: normal; }
  .queue-row .pill.parent { font-weight: 400; background: var(--chosen); }
  /* What an item's state is shows as small boxes inside its pill, as a noun's parts do on the desktop; one waiting on another sits greyed under it. */
  .pill:has(> .badge:last-child), .subject-head:has(> .head-badges:last-child) { padding-right: var(--pill-inset); }
  .pill .badge.status { color: #8a5a00; border-color: #e7c873; background: #fff8e1; }
  .pill.pending { opacity: .55; background: var(--tint); }
  /* A dialog over the page, its text boxes and buttons in the page's own light look so every word reads. */
  .dialog-back { position: fixed; inset: 0; background: rgba(10,20,35,.45); z-index: 20; display: flex; align-items: center; justify-content: center; }
  .dialog-back[hidden] { display: none; }
  .dialog { background: var(--field); color: var(--control-ink); border-radius: var(--corner-radius); padding: var(--gap-large) var(--gap-large); width: min(560px, 92vw); display: flex; flex-direction: column; gap: var(--gap-medium); box-shadow: 0 10px 40px rgba(0,0,0,.4); }
  .dialog .panel-title { font-size: var(--font-body); font-weight: 400; border-bottom: 1px solid var(--panel-line); padding-bottom: var(--gap-small); }
  .dialog label { display: flex; flex-direction: column; gap: var(--gap-small); font-size: var(--font-body); color: var(--panel-quiet); }
  .dialog input, .dialog textarea, .dialog select { font: inherit; font-size: var(--font-control); color: var(--control-ink); background: var(--field); border: 1px solid #d5dce5; border-radius: var(--corner-radius); padding: var(--gap-small) var(--gap-medium); }
  .dialog textarea { min-height: 90px; resize: vertical; }
  .dialog .buttons { display: flex; justify-content: flex-end; gap: var(--gap-medium); }

  /* Locations expand to what they hold and collapse again, one indent a level. */
  .locations details { margin-left: 14px; }
  .locations > details { margin-left: 0; }
  .locations summary { cursor: pointer; padding: 2px 0; font-size: var(--font-body); }
  .locations .leaf { margin-left: 28px; font-size: var(--font-body); padding: 1px 0; }
  .locations .count { color: var(--panel-quiet); font-size: var(--font-label); }
  table.tree input.rate { width: 70px; text-align: right; font: inherit; }
  .tabs button { background: transparent; color: var(--panel-quiet); border: 0; border-bottom: 2px solid transparent; border-radius: 0; padding: var(--gap-small) 2px; font-size: var(--font-control); }
  .tabs button.current { color: var(--panel-ink); font-weight: 400; border-bottom-color: var(--accent); }
  table.tree td.actions { white-space: nowrap; text-align: right; }
  table.tree button.step { background: transparent; color: var(--panel-quiet); border: var(--outline); padding: 0 var(--gap-small); font-size: var(--font-compact-control); }
  table.tree textarea { width: 100%; box-sizing: border-box; min-height: 60px; font: inherit; }
  #notes { font-size: var(--font-body); color: var(--panel-quiet); margin: 0; }
  .popover { position: fixed; top: 52px; right: 24px; width: 380px; max-height: 70vh; overflow: auto; z-index: 10; background: var(--field); color: var(--control-ink); border: var(--outline); border-radius: var(--corner-radius); padding: var(--gap-medium) var(--gap-medium); box-shadow: 0 6px 24px rgba(0,0,0,.35); }
  .popover .panel-title button.link { color: var(--panel-quiet); }
  .popover.sources { width: 560px; }
  .popover.sources .dim { color: var(--panel-quiet); }
  .popover.sources .source { padding: var(--gap-small) 0; border-top: 1px solid var(--panel-line); white-space: pre-wrap; }
  /* A table: AG Grid Community, every table on the web drawn through dataTable, its headings its filters as the desktop's HeaderFilter is. */
  .data-table { height: 100%; }
  /* When the page last read Eve, ghost text at the foot of every page, the same way on each. */
  .updated { display: none; }
  /* eve's goal under her mark, as the owner set it; a goal to argue over time, so it is one line of the page and nothing reads it. */
  #nav .motto { font-size: var(--font-body); color: var(--ink-strong); text-align: center; white-space: normal; max-width: 140px; margin: 0 auto var(--gap-small); }
  #nav #navUpdated { font-size: var(--font-caption); color: var(--ink-strong); text-align: center; margin-bottom: var(--gap-medium); min-height: 13px; }
  /* A box on Surface takes Surface's ink, even inside a blue box whose words are white, so its words follow Dark or Light. */
  .release, .test-box, .turn .value, .tpill, .pill, .timeline, .turn .when, .hf-pop, tr.chosen td, .log-detail, .badge-hang, .qs-row, .widget-picker,
  .subject-head, .white-box, .add-box, .set-detail .qs-row, .answer-card .bubble {
    --panel-ink: var(--surface-ink); --panel-quiet: var(--surface-quiet); --panel-line: var(--control-line); color: var(--panel-ink);
  }
  /* A pale box keeps the dark ink in Dark and Light alike, since its own colour does not change with them. */
  .tier-Transcripts, .tier-Bronze, .tier-Silver, .tier-Gold, .tpill.packed-instruction, .tpill.packed-chunk, .tpill.packed-conversation, .tpill.packed-prompt, .tpill.copied, .location-pill, .exclusion-area.excluded,
  .exclusion-area.proposed, .contest-box, .callout, .instruction-card, .rules .match {
    --panel-ink: #1b2738; --panel-quiet: #5b6b80; --panel-line: var(--control-line); --link: #0f4c93; color: var(--panel-ink);
  }
  /* What is pressed takes Selected and white ink, a queue item and its subject's heading as a question set is. */
  .qs-row.set.chosen, .subject-head.chosen, .pill-full.chosen { --panel-ink: #fff; --panel-quiet: #c8d6e8; color: #fff; }
  /* A diagram is fitted to its box and scrolls inside it, so it never runs past the page's edge or fold; it sits on Surface, not a white sheet. */
  #diagramView { min-width: 0; min-height: 0; overflow: auto; background: var(--surface); }
  #diagramView .mxgraph { width: 100%; max-width: 100%; }
  /* In Dark the drawing's light boxes and black ink are turned dark and light, keeping each role's hue, since the file is drawn for a white page. */
  :root:not([data-colours="light"]) #diagramView .mxgraph svg { filter: invert(1) hue-rotate(180deg); }
  /* Every box, panel, widget, card, button and field is outlined by the one --outline, as every pill is, so they read alike on every page. */
  .panel, .card, .toolbar, .release, .widget-picker, .grid-stack-item-content, .set-detail, .test-box, .white-box, button.std, .toolbar button, .toolbar select, .toolbar input, .detail-field input, .detail-field select, .detail-field textarea, .comment-box { border: var(--outline); }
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
<div id="chunkSourcesPopover" class="popover sources" hidden><div class="panel-title"><span>Sources</span><button class="link" id="chunkSourcesClose">Close</button></div><div id="chunkSourcesList"></div></div>
<div id="whyPopover" class="popover sources" hidden><div class="panel-title"><span>Why</span><button class="link" id="whyClose">Close</button></div><div id="whyList"></div></div>
<div id="whatsNewPopover" class="popover" hidden><div class="panel-title"><span>What's New</span><button class="link" id="whatsNewClose">Close</button></div><div id="whatsNewList"></div></div>
<main>
  <div id="signedOut" hidden>
    <p>Sign in with your Microsoft Entra account, from the upper right.</p>
  </div>
  <div id="signedIn" class="shell" hidden>
    <nav id="nav"></nav>
    <section id="page-dashboard" class="page" hidden>
      <div class="grid-stack fill" id="dashboard"></div>
      <div class="widget-picker" id="widgetPicker" hidden></div>
      <div class="dashboard-add"><span class="status" id="dashboardStatus"></span><button id="dashboardAdd" class="std accent"><span class="mdl">&#xE710;</span>Add Widget</button></div>
      <div class="updated" data-updated></div>
    </section>
    <section id="page-queue" class="page" hidden>
      <div class="toolbar">
        <button id="queueAdd" class="std small"><span class="mdl">&#xE710;</span>Add</button>
        <button id="queueRefresh" class="std small" title="Read the queue again"><span class="mdl">&#xE72C;</span>Refresh</button>
        <span class="status" id="queueStatus"></span>
        <span class="queue-as-of"><input type="range" id="queueAsOf" min="0" max="720" step="1" value="720" aria-label="As Of" title="Move to see the whole queue as it stood then, hour by hour over the last thirty days"><span id="queueAsOfText">Now</span></span>
        <span data-filter="queueSort"></span><span data-filter="queueTimeFilter"></span><span data-filter="queueSubjectFilter"></span><span data-filter="queueWhoFilter"></span><span data-filter="queueApprovedFilter"></span>
      </div>
      <div class="queue-split fill" id="queueSplit"><div class="panel fill scroll"><div id="queueRows" class="queue-list"></div></div><div class="splitter" id="queueSplitter" title="Drag to make the details wider or narrower" hidden></div><div class="panel fill scroll queue-detail" id="queueDetail" hidden></div></div>
      <div class="updated" data-updated></div>
    </section>
    <section id="page-metadata" class="page" hidden>
      <div class="tabs" id="metadataTabs"><button class="current" data-tab="words">Words</button><button data-tab="locations">Locations</button><button data-tab="names">Names</button><button data-tab="exclusions">Exclusions</button></div>
      <div class="page-part fill" id="metadataWords">
        <div class="toolbar"><span data-filter="lexiconChoice"></span>
          <button class="std small" data-lexicon-step="download_lexicon" title="Download the lexicon from its published source and convert it"><span class="mdl">&#xE896;</span> Download</button><button class="std small" data-lexicon-step="stage_lexicon" title="Load the downloaded rows into Data Explorer beside its table"><span class="mdl">&#xE8F4;</span> Stage</button><button class="std small" data-lexicon-step="import_lexicon" title="Replace the lexicon's words with the staged rows"><span class="mdl">&#xE8B5;</span> Import</button><span class="status" id="lexiconStatus"></span>
          <button class="std small" data-sources="lexicon" title="The lexicons these words come from, listed on Sources"><span class="mdl">&#xE8F1;</span> Sources</button><span data-filter="wordsSearch"></span></div>
        <div class="words-body fill">
          <div class="words-frame"><div class="fill" id="wordsTable"></div>
            <div class="words-pager"><button class="std" id="wordsPrevious"><span class="mdl">&#xE76B;</span>Previous</button><span id="wordsStatus"></span><button class="std" id="wordsNext"><span class="mdl">&#xE76C;</span>Next</button></div></div>
          <div class="words-pane" id="wordsPane"></div>
        </div>
      </div>
      <div class="page-part fill scroll" id="metadataLocations" hidden>
        <div class="toolbar"><button class="std small at-right" data-sources="locations" title="GeoNames, where these locations come from, listed on Sources"><span class="mdl">&#xE8F1;</span> Sources</button></div>
        <div class="body-line quiet-line" id="locationsStatus"></div>
        <div id="locationsTree" class="location-lines"></div>
      </div>
      <div class="page-part fill" id="metadataNames" hidden>
        <div class="lead">Names are a kind of noun: a capitalized word no lexicon knows, found in your own transcripts. Block one that is not a name; it joins the Exclusions and leaves the graph.</div>
        <div class="body-line quiet-line" id="namesStatus"></div>
        <div class="fill" id="namesTable"></div>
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
            <label class="dropdown"><span>Whose</span><select id="purgeWhose" class="filter-control"><option value="me">Mine</option><option value="others">Everyone's but mine</option><option value="trials">Every trial user's</option><option value="everyone">Everyone's</option></select></label>
            <div class="body-line" id="purgeStatus"></div></div></div>
      </div>
      <div class="page-part fill scroll" id="configurePacking">
        <div class="lead">How Enrich chooses the memories packed into every prompt after your words. Changes apply on the next transcript once saved.</div>
        <div class="blue-box"><div class="box-head"><span class="title">Packing</span><button class="std accent" id="packingSave"><span class="mdl">&#xE74E;</span>Save</button></div>
          <div class="white-box"><div id="packingSettings"></div><div class="hint-line" id="packingHistory"></div><div id="summaryModels"></div><div class="hint-line" id="summaryModelsChosenIn"></div><div class="body-line" id="packingStatus"></div></div></div>
      </div>
      <div class="page-part fill scroll" id="configureInstructions" hidden>
        <div class="lead" id="instructionsStatus" hidden></div>
        <div class="add-box"><input id="newInstruction" placeholder="A new instruction, said as you would say it to her"><label class="dropdown"><span>For</span><select id="newInstructionFor" class="filter-control"><option value="all">Everyone</option><option value="me">Only me</option></select></label><button class="std small accent" id="addInstruction"><span class="mdl">&#xE710;</span>Add</button></div>
        <div id="instructionList"></div>
      </div>
      <div class="updated" data-updated></div>
    </section>
    <section id="page-benchmarks" class="page" hidden>
      <div class="tabs" id="benchmarkTabs"><button class="current" data-tab="sets">Benchmarks</button><button data-tab="questions">Questions</button><button data-tab="questionSets">Question Sets</button></div>
      <div class="page-part fill" id="benchmarkSets">
        <div class="toolbar"><button id="benchmarksRefresh" class="std small"><span class="mdl">&#xE72C;</span> Refresh</button><span class="bar-rule"></span>
          <button class="std small" data-step="download_benchmark" disabled><span class="mdl">&#xE896;</span> Download</button><button class="std small" data-step="import_benchmark" disabled><span class="mdl">&#xE8B5;</span> Import</button><button class="std small" data-step="stage_benchmark" disabled><span class="mdl">&#xE8F4;</span> Stage</button><button class="std small at-right" data-sources="benchmark" title="Every benchmark set and its state, listed on Sources"><span class="mdl">&#xE8F1;</span> Sources</button></div>
        <div class="lead" id="benchmarksStatus">Download a set, then import it into Data Explorer and stage it; select a set to see it in detail below. Oracle is the smallest; start there.</div>
        <div class="scroll" id="benchmarkGroups"></div>
        <div class="set-detail fill scroll" id="benchmarkDetail"></div>
      </div>
      <div class="page-part fill" id="benchmarkQuestions" hidden>
        <div class="toolbar"><button id="questionsRefresh" class="std small"><span class="mdl">&#xE72C;</span> Refresh</button><span data-filter="questionsFlavor"></span>
          <label class="check at-right" title="Show the questions in play"><input type="checkbox" id="questionsUncontested" checked>Uncontested</label><label class="check" title="Show the contested questions"><input type="checkbox" id="questionsContested" checked>Contested</label>
          <span data-filter="questionsSearch"></span></div>
        <div class="fill scroll"><div class="question-cards" id="questionCards"></div></div>
        <div class="table-footer"><span class="status" id="questionsStatus"></span><button id="questionsPrevious" class="std small">‹ Previous</button><button id="questionsNext" class="std small">Next ›</button></div>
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
      <div class="tabs" id="evaluationTabs"><button class="current" data-tab="list">Evaluations</button><button data-tab="run">Run</button></div>
      <div class="page-part fill" id="evaluationsListPart">
      <div class="toolbar">
        <button id="evaluationsRefresh" class="std small"><span class="glyph">↻</span>Refresh</button>
        <button id="evaluationsNew" class="std small" title="Write a new evaluation, starting from the one chosen or from a Smoke Test"><span class="glyph">＋</span>New</button>
        <span class="status" id="evaluationsStatus"></span>
      </div>
      <div class="panel" id="evaluationsDetail" hidden></div>
      <div class="panel fill scroll" id="evaluationsList"></div>
      </div>
      <div class="page-part fill" id="evaluationsRunPart" hidden>
        <div class="toolbar"><span class="status" id="runStatus">Press a finished run's Detail on Evaluations to read it here.</span></div>
        <div class="fill scroll" id="runContent"></div>
      </div>
      <div class="updated" data-updated></div>
    </section>
    <section id="page-memory" class="page" hidden>
      <div class="tier-pills" id="tierPills"></div>
      <div class="page-part fill" id="opTranscripts">
        <div class="toolbar">
          <button id="turnCopy" class="std small"><span class="glyph">⧉</span>Copy</button>
          <button id="turnRefresh" class="std small"><span class="glyph">↻</span>Refresh</button>
          <span data-filter="turnSearch"></span>
        </div>
        <div class="fill scroll" id="turnView"></div>
        <div class="table-footer"><span class="status" id="turnStatus"></span><label class="switch"><input type="checkbox" id="turnAuto" checked>Auto Refresh</label><button id="turnNewer" class="std small">‹ Newer</button><button id="turnOlder" class="std small">Older ›</button></div>
      </div>
      <div class="page-part fill graph-page" id="opGraph" hidden>
        <div class="graph-stage"><iframe id="graphFrame" title="Graph"></iframe><div class="graph-status" id="graphStatus">Not read yet.</div>
          <div class="graph-overlay" id="graphOverlay"><div><div class="title" id="graphOverlayTitle">Not read yet</div><div id="graphOverlayDetail">Select Go to read the graph.</div></div></div></div>
        <div class="graph-side" id="graphSide"><button class="graph-collapse" id="graphCollapse" title="Collapse the search">›</button><div class="graph-side-name" id="graphSideName">Search</div>
          <div class="graph-side-content" id="graphSideContent">
            <div class="graph-search"><input id="graphSearch" placeholder="Search"><label class="graph-hops">Hops<input id="graphHops" type="number" min="1" step="1" value="1" title="Hops: how far from the matched nodes to draw. 1 is direct connections, 2 is the neighbourhood. The walk reaches the &quot;user&quot; node but does not cross it, because it touches most of the graph."></label>
              <div class="graph-search-line" id="graphSearchLine" hidden></div><button id="graphGo"><span class="glyph">⌕</span>Go</button></div>
            <div class="graph-selection" id="graphSelection"></div>
            <div class="graph-rule"></div>
            <div class="graph-frequent"><div class="panel-title">Most Frequent</div><div class="chart" id="graphFrequent"></div></div>
          </div></div>
      </div>
      <div class="page-part fill" id="opChunks" hidden>
        <div class="chunk-table fill" id="chunksTableFrame"><div class="panel fill" id="chunksTable"></div></div>
        <div class="table-footer"><span class="status" id="chunksStatus"></span><button id="chunksNewer" class="std small">‹ Newer</button><button id="chunksOlder" class="std small">Older ›</button></div>
      </div>
      <div class="page-part fill" id="opCache" hidden>
        <div class="panel fill" id="cacheTable"></div>
        <div class="table-footer"><span class="status" id="cacheStatus"></span><button id="cacheNewer" class="std small">‹ Newer</button><button id="cacheOlder" class="std small">Older ›</button></div>
        <div class="test-box"><div class="test-title">Test: check_cache</div><div class="test-row"><input id="cacheCheckText" placeholder="A text, such as a noun or a location"><button id="cacheCheck" class="std small accent">✓ Check</button></div><div id="cacheCheckResult"></div></div>
      </div>
      <div class="updated" data-updated></div>
    </section>
    <section id="page-activity" class="page" hidden>
      <div class="toolbar"><span class="status" id="activityStatus"></span><button class="std small at-right" id="activityRefresh" title="Read the scheduled jobs and their runs again"><span class="mdl">&#xE72C;</span> Refresh</button></div>
      <div class="panel activity-jobs"><div class="panel-title">Scheduled Jobs</div><div id="activityJobs"></div></div>
      <div class="panel activity-chart"><div class="panel-title">Last 24 Hours</div><div class="chart" id="activityChart"></div></div>
      <div class="panel fill" id="activityTable"></div>
      <div class="updated" data-updated></div>
    </section>
    <section id="page-sources" class="page" hidden>
      <div class="toolbar"><span class="status" id="sourcesStatus"></span><button class="std small at-right" id="sourcesRefresh" title="Read every source again"><span class="mdl">&#xE72C;</span> Refresh</button></div>
      <div class="panel fill" id="sourcesTable"></div>
      <div class="updated" data-updated></div>
    </section>
    <section id="page-documentation" class="page" hidden>
      <div class="tabs" id="documentationTabs"></div>
      <div class="toolbar"><input id="documentationSearch" placeholder="Search this page" style="width: 260px"><span class="status" id="rulesStatus"></span><button class="std small at-right" id="rulesReload" title="Read it from GitHub again"><span class="mdl">&#xE72C;</span> Reload</button></div>
      <div class="fill scroll rules" id="rulesView"></div>
    </section>
    <section id="page-interface" class="page" hidden>
      <div class="tabs" id="interfaceTabs"><button class="current" data-tab="spacing">Spacing</button><button data-tab="pill">Pill</button><button data-tab="gap">Gap</button><button data-tab="filter">Filter</button><button data-tab="font">Fonts</button><button data-tab="colour">Colours</button></div>
      <div class="toolbar"><span class="cassette" id="spacingSteps"><button class="std small" data-step="-1">Tight</button><button class="std small" data-step="0">Normal</button><button class="std small" data-step="1">Roomy</button></span><span class="cassette" id="colourSteps"><button class="std small" data-colours="dark">Dark</button><button class="std small" data-colours="light">Light</button></span><span class="status" id="interfaceStatus"></span></div>
      <div class="fill scroll" id="interfaceView"></div>
    </section>
    <section id="page-diagram" class="page" hidden>
      <div class="toolbar"><span class="status" id="diagramStatus"></span><button class="std small at-right" id="diagramReload" title="Read the diagram from GitHub again"><span class="mdl">&#xE72C;</span> Reload</button></div>
      <div class="tabs" id="diagramTabs"></div>
      <div class="fill scroll" id="diagramView"></div>
      <div class="updated" data-updated></div>
    </section>
    <section id="page-logs" class="page" hidden>
      <div class="toolbar">
        <span class="cassette" id="logsViews"><button class="std small down" data-view="all">All</button><button class="std small" data-view="deploy">Deploy</button><button class="std small" data-view="test">Tests</button><button class="std small" data-view="update">Updates</button><button class="std small" data-view="errors">Errors</button></span>
        <button id="logsCopy" class="std small"><span class="mdl">&#xE8C8;</span> Copy</button>
        <button id="logsCopyErrors" class="std small" title="Copy every error in the range, with the Type and search on screen"><span class="mdl">&#xE8C8;</span> Copy Errors</button>
        <button id="logsRefresh" class="std small"><span class="mdl">&#xE72C;</span> Refresh</button>
      </div>
      <div class="deploy-runs" id="deployRuns" data-view-only="deploy" hidden></div>
      <div class="panel fill" id="deployTable" data-view-only="deploy" hidden></div>
      <div class="table-footer" data-view-only="deploy" hidden><span class="status" id="deployStatus"></span></div>
      <div class="panel fill" id="logsTable" data-view-not="deploy"></div>
      <div class="table-footer" data-view-not="deploy"><span class="status" id="logsStatus"></span><label class="switch"><input type="checkbox" id="logsAuto" checked>Auto Refresh</label><button id="logsNewer" class="std small">‹ Newer</button><button id="logsOlder" class="std small">Older ›</button></div>
      <div class="log-detail" data-view-not="deploy"><div class="log-detail-head"><span id="logDetailHeading">Press a row to read it whole here.</span><button class="std small" id="logDetailCopy" disabled title="Copy everything shown here"><span class="mdl">&#xE8C8;</span></button><button class="std small" id="logDetailClose" disabled title="Clear the detail"><span class="mdl">&#xE711;</span></button></div>
        <div class="log-detail-facts" id="logDetailFacts"></div><div class="log-detail-text" id="logDetailText"></div></div>
      <div class="test-box" data-view-only="errors" hidden><div class="test-title">Test: triage_errors</div><div class="test-row"><button id="triageRun" class="std small accent">▶ Run</button></div><div id="triageResult" class="test-result"></div></div>
      <div class="updated" data-updated></div>
    </section>
    <section id="page-cost" class="page" hidden>
      <div class="tabs" id="costTabs"><button class="current" data-tab="spend">Spend</button><button data-tab="prices">Prices</button></div>
      <div class="toolbar">
        <button id="refresh" class="std small"><span class="glyph">↻</span>Refresh</button>
        <button id="copy" class="std small"><span class="glyph">⧉</span>Copy</button>
        <span class="status" id="status"></span>
        <span data-filter="range"></span>
        <button class="std small" data-sources="cost" title="The vendors' cost exports this page reads, listed on Sources"><span class="mdl">&#xE8F1;</span> Sources</button>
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
<footer class="page-foot"><label>Zoom<input type="range" class="magnification" id="magnification" min="-2" max="2" step="1" value="0" aria-label="Zoom"></label></footer>
<script>
const OAUTH = "__OAUTH__";
const MCP = "__MCP__";
// What leads each tool's name on a gateway this instance shares, empty on its own. eve-documentation/DECISIONS.md#platform-api-management-refuses-two-mcp-tools-of-one-name
const TOOL_PREFIX = "__TOOLPREFIX__";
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
    try { result = await rpc("tools/call", { name: TOOL_PREFIX + name, arguments: args }, nextRequestId++); }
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
// Every chart's one series order: a series named here keeps its colour on every chart, Anthropic orange and Azure blue wherever they appear,
// and any other series takes the next colour in order, so the biggest job is the same orange as the vendor that bills it.
// A chart draws on a canvas, which follows no style, so it reads each role's colour from the page when it is drawn.
function roleColour(role) { return getComputedStyle(document.documentElement).getPropertyValue("--" + role).trim(); }
const SERIES_COLORS = ["#EB6834", "#2A78D6", "#1BAF7A", "#EDA100", "#A66BD3", "#E87BA4", "#5BC0DE", "#9AA4AF"];
const NAMED_SERIES = { Anthropic: 0, Azure: 1, Worked: 2, Idle: 7, Other: 7 };
const seriesColor = (name, index) => SERIES_COLORS[NAMED_SERIES[name] !== undefined ? NAMED_SERIES[name] : index % SERIES_COLORS.length];
// The Zoom slider: five positions, two steps either side of the default in the middle, setting the Magnification every font is a multiple of
// and kept in this browser alone.
const MAGNIFICATIONS = __MAGNIFICATIONS__;
function applyMagnification(step) {
  const kept = MAGNIFICATIONS[String(step)] !== undefined ? String(step) : "0";
  document.documentElement.style.setProperty("--magnification", String(MAGNIFICATIONS[kept]));
  $("magnification").value = kept;
  magnifyGraphFrame();
  return kept;
}
// The Graph tab's frame is its own document, so the Zoom slider's setting is handed to it as well.
function magnifyGraphFrame() {
  const frame = $("graphFrame"), inner = frame && frame.contentDocument;
  if (inner && inner.documentElement) inner.documentElement.style.setProperty("--magnification", getComputedStyle(document.documentElement).getPropertyValue("--magnification").trim() || "1");
}
// A font role's size in pixels as the page sets it now, for what draws on a canvas rather than through a style.
function fontPixels(name) {
  let probe = $("fontProbe");
  if (!probe) { probe = document.createElement("span"); probe.id = "fontProbe"; probe.hidden = true; document.body.appendChild(probe); }
  probe.style.fontSize = `var(--font-${name})`;
  return parseFloat(getComputedStyle(probe).fontSize) || 11;
}
// A chart's labels are the Caption font, read from the page's own size so they follow the Zoom slider.
const CHART_FONT = { family: "Segoe UI, system-ui, sans-serif", get size() { return fontPixels("caption"); } };
// One date and one clock on every page and status: a date as Dec 9, its year added only when it is not this year's, and a clock as 5:42:17 PM,
// with no leading zero and the seconds kept so a status that refreshes shows that it did.
const DATE_FORMAT = { month: "short", day: "numeric" }, CLOCK_FORMAT = { hour: "numeric", minute: "2-digit", second: "2-digit" };
const formatDate = (value, timeZone) => { const at = new Date(value), year = timeZone ? at.getUTCFullYear() : at.getFullYear();
  return at.toLocaleDateString("en-US", Object.assign({}, DATE_FORMAT, year !== new Date().getFullYear() ? { year: "numeric" } : {}, timeZone ? { timeZone } : {})); };
const formatClock = (value, timeZone) => new Date(value).toLocaleTimeString("en-US", timeZone ? Object.assign({}, CLOCK_FORMAT, { timeZone }) : CLOCK_FORMAT);
const formatWhen = value => formatDate(value) + " " + formatClock(value);
// A chart's axis of hours names each hour alone, 5 PM, since a clock per bar would not fit.
const formatHour = value => new Date(value).toLocaleTimeString("en-US", { hour: "numeric" });
// Every page with live data reads it again on this one interval while it is open and its Auto Refresh is on.
const AUTO_REFRESH_MILLISECONDS = 20000;
// A day as Dec 9, read in UTC since the dates are UTC days.
const shortDate = day => formatDate(String(day).slice(0, 10) + "T00:00:00Z", "UTC");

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
        const parts = chart.data.datasets.filter(other => other.data[index]).length;
        if (parts > 1 && element.x - element.base >= 44 && element.height >= 14) { ctx.fillStyle = "#fff"; ctx.textAlign = "center"; ctx.fillText(options.format(value), (element.x + element.base) / 2, element.y + 4); }
      }));
      ctx.fillStyle = options.ink || roleColour("panel-ink"); ctx.textAlign = "left";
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
    ctx.fillStyle = roleColour("panel-ink");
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
  // On a dark panel the chart's words take the panel's own ink; a bar pressed hands its category's index to onPick.
  const ink = (settings && settings.ink) || roleColour("panel-quiet"), onPick = settings && settings.onPick;
  const valueAxis = { stacked: true, grid: { color: settings && settings.ink ? "rgba(255, 255, 255, .12)" : roleColour("panel-line") }, border: { display: false }, ticks: { font: CHART_FONT, color: ink, callback: value => format(value), maxTicksLimit: 5 } };
  const categoryAxis = { stacked: true, grid: { display: false }, ticks: { font: CHART_FONT, color: ink, autoSkip: !onPick } };
  chartIn(element, {
    type: "bar",
    data: {
      labels: categories,
      datasets: series.map((line, index) => ({ label: line.name, data: line.values.map(value => value || 0), backgroundColor: seriesColor(line.name, index),
        borderColor: roleColour("surface"), borderWidth: 1, borderRadius: 3, borderSkipped: false, maxBarThickness: 64 }))
    },
    options: {
      responsive: true, maintainAspectRatio: false, animation: false,
      indexAxis: horizontal ? "y" : "x",
      layout: { padding: horizontal ? { right: 56 } : { top: 14 } },
      onClick: onPick ? (event, elements) => { if (elements.length) onPick(elements[0].index); } : undefined,
      onHover: onPick ? (event, elements) => { event.native.target.style.cursor = elements.length ? "pointer" : "default"; } : undefined,
      scales: horizontal ? { x: valueAxis, y: categoryAxis } : { x: categoryAxis, y: valueAxis },
      plugins: {
        legend: { display: !(settings && settings.legend === false), position: "bottom", labels: { font: CHART_FONT, color: ink, boxWidth: 7, boxHeight: 7, padding: 10 } },
        tooltip: { callbacks: { label: context => `${context.dataset.label}: ${format(context.raw)}` } },
        barLabels: { format: format, horizontal: horizontal, ink: settings && settings.ink }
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
    data: { datasets: series.map((line, index) => ({ label: line.name, data: line.points, stepped: true, borderColor: seriesColor(line.name, index),
      backgroundColor: seriesColor(line.name, index), pointRadius: 3, borderWidth: 2 })) },
    options: {
      responsive: true, maintainAspectRatio: false, animation: false, parsing: false,
      scales: {
        x: { type: "linear", grid: { display: false }, ticks: { font: CHART_FONT, color: roleColour("panel-quiet"), maxTicksLimit: 6, callback: value => shortDate(new Date(value).toISOString()) } },
        y: { beginAtZero: true, grid: { color: roleColour("panel-line") }, border: { display: false }, ticks: { font: CHART_FONT, color: roleColour("panel-quiet"), callback: value => format(value), maxTicksLimit: 5 } }
      },
      plugins: {
        legend: { position: "bottom", labels: { font: CHART_FONT, color: roleColour("panel-quiet"), boxWidth: 7, boxHeight: 7, padding: 10 } },
        tooltip: { callbacks: { label: context => `${context.dataset.label}: ${format(context.raw.y)}` } }
      }
    }
  });
}

// The web interface's pie chart, drawn by Chart.js: each part's share of the whole as a ring around the total, the largest five named beside
// it and the rest together as Other, nothing at zero; every chart of parts of a whole draws through it.
const ringTotal = {
  id: "ringTotal",
  afterDatasetsDraw(chart, args, options) {
    const meta = chart.getDatasetMeta(0).data[0];
    if (!meta) return;
    const { ctx } = chart;
    ctx.save();
    ctx.font = `${CHART_FONT.size}px ${CHART_FONT.family}`;
    ctx.fillStyle = roleColour("panel-ink");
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
      datasets: [{ data: shown.map(part => part.value), backgroundColor: shown.map((part, index) => seriesColor(part.name, index)), borderColor: roleColour("surface"), borderWidth: 2 }]
    },
    options: {
      responsive: true, maintainAspectRatio: false, animation: false, cutout: "62%",
      plugins: {
        legend: { position: "right", labels: { font: CHART_FONT, color: roleColour("panel-ink"), boxWidth: 7, boxHeight: 7, padding: 6 } },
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
  const text = "Last Updated: " + formatClock(new Date());
  if (foot) foot.textContent = text;
  // The side bar shows the open page's time under Eve's mark; each page keeps its own for when it is opened again.
  if (page && !page.hidden && $("navUpdated")) $("navUpdated").textContent = text;
}

const escapeText = text => String(text).replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/"/g, "&quot;");
const dollars = value => "$" + value.toFixed(2);

// The last five days of what was read, so each bar is wide enough to read; the range still sets the cards and the per-turn line.
// The last five days' model spend by job, as the ledger prices each call, the biggest job at the bottom of each bar.
function drawJobChart(element, answer) {
  const days = (answer.days || []).slice(-5), jobs = answer.jobs || [];
  if (!jobs.length) { element.innerHTML = `<div class="note">No priced calls in these days.</div>`; return; }
  stackedBarChart(element, days.map(day => shortDate(day.date)),
    jobs.map(job => ({ name: job.job, values: job.amounts.slice(-5) })), dollars);
}

// Burndown: each day's completed items, eve's and the person's, on the standard bar chart; its status says what the days opened and what is open now.
const BURNDOWN_DAYS = 14;
function drawBurndown(element, answer) {
  const rows = answer.days || [], you = answer.you || "";
  const whose = owner => owner === "Eve" ? "eve" : owner === you ? "You" : owner;
  const dates = [...new Set(rows.map(row => row.date))], names = [...new Set(rows.map(row => whose(row.owner)))];
  const total = (picked, field) => picked.reduce((sum, row) => sum + (row[field] || 0), 0);
  stackedBarChart(element, dates.map(shortDate), names.map(name => ({ name: name, values: dates.map(date => total(rows.filter(row => row.date === date && whose(row.owner) === name), "completed")) })),
    count => Number(count).toLocaleString());
  const status = $("dashboardBurndownStatus");
  if (status) status.textContent = `Opened: ${total(rows, "opened")} | Completed: ${total(rows, "completed")} | Open: ${total(rows.filter(row => row.date === dates[dates.length - 1]), "open")}`;
}

function drawChart(element, days) {
  const recent = days.slice(-5);
  stackedBarChart(element, recent.map(day => shortDate(day.date)), [
    { name: "Anthropic", values: recent.map(day => day.claude) },
    { name: "Azure", values: recent.map(day => day.azure) }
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
  const pulled = vendor.pulledAt ? `last pulled ${formatWhen(vendor.pulledAt)}` : "never pulled";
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
    $("perTurn").textContent = `Per Transcript: ${cost.perTurn && cost.perTurn.amount !== null ? dollars(cost.perTurn.amount) : "no transcripts yet"}${left}`;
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
// Every tab bar works one way: the pressed tab is marked current and only the panel named for it shows; each page adds only what is its own.
function showTab(barId, tab, panels) {
  $(barId).querySelectorAll("button").forEach(button => button.classList.toggle("current", button.dataset.tab === tab));
  Object.entries(panels).forEach(([name, panelId]) => $(panelId).hidden = name !== tab);
}

function wireTabs(barId, open) {
  $(barId).querySelectorAll("button").forEach(button => button.onclick = () => open(button.dataset.tab));
}

function openCostTab(tab) {
  showTab("costTabs", tab, { spend: "costSpend", prices: "costPrices" });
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
  $("status").textContent = "Copied " + formatClock(new Date());
}

// The side bar's groups, in the order the work happens; a group shows only once one of its pages is on the web.
const GROUPS = ["Evaluate", "Manage"];
// Eve's mark, a robotic hand writing with a pencil, in white, kept in the page so it needs no request of its own.
const EVE_MARK_WHITE = "data:image/png;base64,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";
const PAGES = [
  { group: "", name: "Dashboard", id: "dashboard", load: loadDashboard },
  { group: "", name: "Memory", id: "memory", load: loadOperational, open: child => openOperationalTab(child || "transcripts"),
    children: [["transcripts", "Transcripts"], ["graph", "Graph"], ["cache", "Cache"]] },
  { group: "", name: "Queue", id: "queue", load: loadQueue, open: child => { queueState = child || "active"; loadQueue(); },
    children: [["active", "Active"], ["todo", "To Do"], ["pending", "Pending"], ["blockers", "Blockers"], ["done", "Done"]] },
  { group: "Manage", name: "Settings", id: "settings", load: loadConfigure },
  { group: "Manage", name: "Spend", id: "cost", load: loadCost },
  { group: "Manage", name: "Logs", id: "logs", load: () => refreshLogs() },
  { group: "Manage", name: "Activity", id: "activity", load: loadActivity },
  { group: "Manage", name: "Diagrams", id: "diagram", load: loadDiagram },
  { group: "Manage", name: "Interface", id: "interface", load: () => openInterfaceTab(keptInterfaceTab()), open: child => openInterfaceTab(child || keptInterfaceTab()) },
  { group: "Manage", name: "Documentation", id: "documentation", load: loadRules },
  { group: "Evaluate", name: "Evaluations", id: "evaluations", load: loadEvaluations },
  { group: "Evaluate", name: "Benchmarks", id: "benchmarks", load: loadBenchmarks },
  { group: "Evaluate", name: "Metadata", id: "metadata", load: loadMetadata },
  { group: "Evaluate", name: "Sources", id: "sources", load: () => openSources(""), open: child => openSources(child) }
];

// Every job eve runs on a schedule, on one page: each worker and nightly task as a recurring queue item of subject scheduled-jobs, its next run
// read from its recurrence, and each Data Factory pipeline as get_nightly gives it, with its latest run's steps.
const elapsedClock = seconds => seconds == null ? "" : `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, "0")}`;
// eve's own work by the hour, read from the Logs rows of type scheduled that send_event writes for each run's report, so idle hours and stalls
// show at a glance.
// A run that answers "Nothing to do" or "Nothing changed" is Idle and any other Worked; the chart stacks the runs by the job that ran them.
const ACTIVITY_PAGES = 4;
const SCHEDULED_JOBS = "scheduled-jobs";
// What Happened reads as plain words: a run's report is written in Markdown for a chat, so its marks are taken out.
const plainWords = text => (text || "").replace(/\*\*|__|`/g, "").replace(/^\s*[*#-]+\s+/gm, "").replace(/\s*\n\s*/g, " ").trim();
const activityRun = (when, task, report) => ({
  When: when,
  Task: task,
  Outcome: /^\W*nothing (to do|changed)/i.test(plainWords((report || "").replace(/^[^\n]*·[^\n]*\n/, ""))) ? "Idle" : "Worked",
  Response: plainWords(report)
});

function activityRuns(logs) {
  return (logs || []).filter(row => row.type === "scheduled").map(row => activityRun(row.to, row.activity, row.message))
    .sort((a, b) => String(b.When).localeCompare(String(a.When)));
}

function activityHours(runs, now) {
  const hours = [...Array(24)].map((_, index) => new Date(now.getTime() - (23 - index) * 3600000));
  const tasks = [...new Set(runs.map(run => run.Task))].sort();
  const count = (task, hour) => runs.filter(run => run.Task === task && new Date(run.When) <= hour && new Date(run.When) > new Date(hour.getTime() - 3600000)).length;
  return { labels: hours.map(formatHour), series: tasks.map(task => ({ name: task, values: hours.map(hour => count(task, hour)) })) };
}

// The next time a recurrence comes round, read in Central as the jobs are written: "hourly at :15" or "daily at 2:13 AM".
const CENTRAL = "America/Chicago";
function nextRun(recurrence, now) {
  now = now || new Date();
  const parts = Object.fromEntries(new Intl.DateTimeFormat("en-US", { timeZone: CENTRAL, hour: "numeric", minute: "numeric", hourCycle: "h23" }).formatToParts(now).map(part => [part.type, part.value]));
  const minuteNow = Number(parts.hour) * 60 + Number(parts.minute);
  const hourly = /hourly at :(\d\d)/i.exec(recurrence || ""), daily = /daily at (\d{1,2}):(\d\d) ?(AM|PM)/i.exec(recurrence || "");
  let wait;
  if (hourly) wait = (Number(hourly[1]) - Number(parts.minute) + 60) % 60 || 60;
  else if (daily) { const at = (Number(daily[1]) % 12 + (daily[3].toUpperCase() === "PM" ? 12 : 0)) * 60 + Number(daily[2]); wait = (at - minuteNow + 1440) % 1440 || 1440; }
  else return null;
  return new Date(Math.floor(now.getTime() / 60000) * 60000 + wait * 60000);
}

// The scheduled jobs the queue records, soonest next run first.
async function scheduledJobs() {
  const items = (await callTool("get_queue_items", { subject: SCHEDULED_JOBS })).items || [];
  return items.filter(item => item.recurrence && item.status !== "Done" && item.status !== "Dropped")
    .map(item => ({ item: item, next: nextRun(item.recurrence) })).sort((a, b) => (a.next || Infinity) - (b.next || Infinity));
}

async function loadActivity() {
  $("activityStatus").textContent = "Reading get_logs, get_queue_items, get_nightly";
  try {
    let logs = [], before = null;
    for (let page = 0; page < ACTIVITY_PAGES; page++) {
      const answer = await callTool("get_logs", Object.assign({ range: "Last 7 Days", types: "scheduled", offsetMinutes: -new Date().getTimezoneOffset() }, before ? { before: before } : {}));
      logs = logs.concat(answer.rows || []);
      if (!answer.more || !answer.oldest) break;
      before = answer.oldest;
    }
    const runs = activityRuns(logs), hours = activityHours(runs, new Date());
    const [jobs, nightly] = await Promise.all([scheduledJobs().catch(() => []), callTool("get_nightly", {}).catch(error => ({ message: "get_nightly failed: " + error.message }))]);
    drawScheduledJobs(jobs, nightly, runs);
    stackedBarChart($("activityChart"), hours.labels, hours.series, value => String(value));
    dataTable($("activityTable"), [
      { field: "When", width: 170, flex: 0, cellClass: "dim", valueFormatter: cell => stamp(cell.value) },
      { field: "Task", width: 140, flex: 0 },
      { field: "Outcome", width: 100, flex: 0 },
      { field: "Response", headerName: "What Happened", flex: 1, tooltipField: "Response" }
    ], runs);
    const worked = runs.filter(run => run.Outcome === "Worked").length;
    $("activityStatus").textContent = runs.length ? `Runs: ${runs.length} | Worked: ${worked} | Idle: ${runs.length - worked}` : "No scheduled runs recorded";
    markUpdated($("activityStatus"));
  } catch (error) { $("activityStatus").textContent = "Activity failed: " + error.message; }
}

// Each job is a blue panel named for when it runs and what it is, then why it matters; a run that worked is one quiet line after it,
// and a failure stands out in red with the step that failed and its error, each step's result after its name.
const PIPELINE_NAMES = { evepipeline_wake: "Data Explorer: Wake", evepipeline_errors: "Errors: Onto the Queue" };
const sentence = text => text ? text.charAt(0).toUpperCase() + text.slice(1) : "";
function pipelineName(schedule) {
  if (schedule.pipeline === "evepipeline_nightly") return schedule.next ? `Every Night: ${formatClock(schedule.next, CENTRAL)} Central` : "Every Night";
  return PIPELINE_NAMES[schedule.pipeline] || sentence((schedule.pipeline || "").replace(/^evepipeline_/, "").replace(/_/g, " "));
}
function scheduleCard(schedule, when) {
  const latest = schedule.latest, failed = !!schedule.error || (latest && (latest.status || "").toLowerCase() === "failed")
    || (schedule.triggerState && schedule.triggerState !== "Started");
  const step = step => {
    const status = (step.status || "").toLowerCase();
    return `<div class="nightly-step">${escapeText(step.name)} <span class="nightly-quiet">elapsed ${elapsedClock(step.seconds)}</span>${status === "succeeded" ? "" : ` <span class="nightly-result">${escapeText(sentence(status || "unknown"))}</span>`}`
      + `${step.error ? `<div class="nightly-error">${escapeText(step.error)}</div>` : ""}</div>`;
  };
  const quiet = [latest ? `Last ran ${when(latest.start)}, elapsed ${elapsedClock(latest.seconds)}` : "No run in the last three days",
    `Next: ${when(schedule.next) || "not scheduled"}`];
  const trouble = schedule.error ? `<div class="nightly-error">${escapeText(schedule.error)}</div>`
    : schedule.triggerState && schedule.triggerState !== "Started" ? `<div class="nightly-error">Trigger: ${escapeText(schedule.triggerState)}, so it will not run</div>`
    : latest && failed ? `<div class="nightly-error">Last run failed ${escapeText(when(latest.start))}${latest.message ? ": " + escapeText(latest.message) : ""}</div>`
      + (latest.steps || []).map(step).join("")
    : latest && (latest.status || "").toLowerCase() !== "succeeded" ? `<div>Running since ${escapeText(when(latest.start))}</div>` + (latest.steps || []).map(step).join("") : "";
  return `<div class="card nightly-card${failed ? " failing" : ""}"><div class="nightly-name">${escapeText(pipelineName(schedule))}</div>`
    + `<div>${escapeText(sentence(schedule.purpose || ""))}</div>${trouble}<div class="nightly-quiet">${escapeText(quiet.join(" | "))}</div></div>`;
}

function drawScheduledJobs(jobs, nightly, runs) {
  const when = iso => iso ? formatWhen(iso) : "";
  const lastOf = title => runs.filter(run => run.Task === title).sort((a, b) => String(b.When).localeCompare(String(a.When)))[0];
  const workers = jobs.map(({ item, next }) => {
    const last = lastOf(item.title);
    return `<div class="card nightly-card"><div class="nightly-name">${escapeText(item.title)}</div>`
      + (item.description ? `<div>${escapeText(item.description)}</div>` : "")
      + `<div class="nightly-quiet">${escapeText((last ? `Last ran ${when(last.When)}, ${last.Outcome} | ` : "") + `Next: ${next ? formatWhen(next) : "not scheduled"}`)}</div></div>`;
  });
  const pipelines = nightly.message ? [`<div class="nightly-error">${escapeText(nightly.message)}</div>`] : (nightly.schedules || []).map(schedule => scheduleCard(schedule, when));
  $("activityJobs").innerHTML = pipelines.concat(workers).join("") || `<div class="note">No scheduled jobs recorded</div>`;
}

// The repository's Markdown as committed on main, a tab a file: the rules eve is built by first, then the records, then each folder's README,
// drawn as headings and lines; a name stands out in colour, not bold, and the search marks the lines that hold it.
const DOCUMENTATION_URL = "__DOCUMENTATION__";
// Each tab's third part is its summary, what the file holds and why it matters, drawn above it so the owner need not read the wall below; it
// says what kind of file it is rather than what it says today, so it stays true as the file grows.
const DOCUMENTATION = [
  ["Rules", "CLAUDE.md", "The rules every run builds eve by: source control, reporting, housekeeping, standards and tests. The owner writes them; when a run and a rule disagree, the rule wins."],
  ["Decisions", "eve-documentation/DECISIONS.md", "Why eve is the way she is: each choice made and what breaks if it is undone, each way Azure surprises, and each mistake easily repeated. Read it before undoing something that looks odd."],
  ["Changelog", "eve-documentation/CHANGELOG.md", "What each build changed, newest first: the build, what was found and the test count. It is the history that survives losing the GitHub account."],
  ["Backlog", "eve-documentation/BACKLOG.md", "Work not yet started, most important first, with the substrate count that measures whether eve grows or thins. The queue is where work is ordered now; this is the older list it draws from."],
  ["Report Card", "eve-documentation/REPORTCARD.md", "Eve grading herself after each housekeeping: how she audited and cleaned herself, how efficient she is, what is wrong with her and what changes because of it."],
  ["Read Me", "README.md", "What eve is and how the repository is laid out: the projects, what each does and where to start."],
  ["eve-interface", "eve-interface/README.md", "The desktop app: one window that keeps itself current, shows What's New and installs the service; every page is on the web interface."],
  ["eve-functions", "eve-functions/README.md", "The function app in Azure: the stages every transcript shares, from enriching the prompt to recording the transcript, and the MCP tools behind them."],
  ["eve-deploy", "eve-deploy/README.md", "Deploy All: the steps GitHub runs on every merge to main and nightly to stand up and update eve in Azure."],
  ["eve-service", "eve-service/README.md", "The service on a device: the jobs that need that device, keeping itself and the desktop app current, and the eve icon in the notification area."],
  ["eve-tests", "eve-tests/README.md", "The test suite: how it calls the real code with no network, how to run it, and the rules a test must keep."],
  ["eve-plugin", "eve-plugin/README.md", "The plugin for clients that run hooks: eve's MCP server and the hook that packs every prompt with her memory before the model reads it."]];
let documentationTab = 0, documentationText = "";
// The one Markdown drawing, for Documentation and a queue item's description alike: headings, bullets, a name in colour and code; a search,
// when given, keeps the headings and the lines that hold it, and marks those lines.
function markdownHtml(text, search) {
  search = (search || "").toLowerCase();
  const inline = part => escapeText(part).replace(/\*\*(.+?)\*\*/g, `<span class="rule-name">$1</span>`).replace(/`([^`]+)`/g, `<code>$1</code>`);
  const mark = (line, html) => search && line.toLowerCase().includes(search) ? html.replace(/^<div class="/, `<div class="match `) : html;
  return (text || "").split("\n").filter(line => !search || line.toLowerCase().includes(search) || /^#{1,3}\s/.test(line)).map(line => {
    const heading = line.match(/^(#{1,3})\s+(.*)$/);
    if (heading) return mark(line, `<div class="rule-heading level-${heading[1].length}">${inline(heading[2])}</div>`);
    const bullet = line.match(/^(\s*)[-*]\s+(.*)$/);
    if (bullet) return mark(line, `<div class="rule${bullet[1].length ? " sub" : ""}">${inline(bullet[2])}</div>`);
    return line.trim() ? mark(line, `<div class="rule-text">${inline(line)}</div>`) : "";
  }).join("");
}

function drawDocumentation() {
  const summary = DOCUMENTATION[documentationTab][2];
  $("rulesView").innerHTML = `<div class="summary">${escapeText(summary)}</div>` + markdownHtml(documentationText, $("documentationSearch").value.trim());
}
async function loadRules() {
  if (!DOCUMENTATION_URL) { $("rulesStatus").textContent = "No repository named at deploy, so there is nothing to read"; return; }
  $("documentationTabs").innerHTML = DOCUMENTATION.map(([name], index) => `<button data-tab="${index}">${escapeText(name)}</button>`).join("");
  wireTabs("documentationTabs", tab => { documentationTab = Number(tab); loadRules(); });
  showTab("documentationTabs", String(documentationTab), {});
  const [name, path] = DOCUMENTATION[documentationTab];
  $("rulesStatus").textContent = `Reading ${path} from GitHub`;
  try {
    const response = await fetch(DOCUMENTATION_URL + path, { cache: "no-store" });
    if (!response.ok) throw new Error(`GitHub answered ${response.status}`);
    documentationText = await response.text();
    drawDocumentation();
    $("rulesStatus").textContent = `${path} from main`;
    markUpdated($("rulesStatus"));
  } catch (error) { $("rulesStatus").textContent = `${name} could not be read: ` + error.message; }
}

// eveDiagram.drawio as committed on main, read from GitHub and drawn by the diagrams.net viewer, every page of it, so the diagram is never packaged.
const DIAGRAM_URL = "__DIAGRAM__";
let diagramViewer = null;
async function loadDiagram() {
  if (!DIAGRAM_URL) { $("diagramStatus").textContent = "No repository named at deploy, so there is no diagram to read"; return; }
  $("diagramStatus").textContent = "Reading eveDiagram.drawio from GitHub";
  try {
    const response = await fetch(DIAGRAM_URL, { cache: "no-store" });
    if (!response.ok) throw new Error(`GitHub answered ${response.status}`);
    const xml = await response.text();
    if (!window.GraphViewer) await new Promise((resolve, reject) => {
      const script = document.createElement("script");
      script.src = "https://viewer.diagrams.net/js/viewer-static.min.js";
      script.onload = resolve; script.onerror = () => reject(new Error("the diagrams.net viewer did not load"));
      document.head.appendChild(script);
    });
    // One tab a diagram, each drawn alone and fitted to the box's width.
    const pages = [...new DOMParser().parseFromString(xml, "text/xml").getElementsByTagName("diagram")];
    const show = index => {
      showTab("diagramTabs", String(index), {});
      const view = $("diagramView");
      view.innerHTML = "";
      const holder = document.createElement("div");
      holder.className = "mxgraph";
      const one = `<mxfile>${new XMLSerializer().serializeToString(pages[index])}</mxfile>`;
      holder.setAttribute("data-mxgraph", JSON.stringify({ xml: one, toolbar: "zoom layers", nav: true, resize: false, "auto-fit": true, lightbox: false, "toolbar-nohide": true }));
      view.appendChild(holder);
      window.GraphViewer.processElements();
    };
    $("diagramTabs").innerHTML = pages.map((page, index) => `<button data-tab="${index}">${escapeText(page.getAttribute("name") || "Page " + (index + 1))}</button>`).join("");
    wireTabs("diagramTabs", tab => show(Number(tab)));
    if (pages.length) show(0);
    $("diagramStatus").textContent = "eveDiagram.drawio from main";
    markUpdated($("diagramStatus"));
  } catch (error) { $("diagramStatus").textContent = "The diagram could not be drawn: " + error.message; }
}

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
    + (pages > 1 ? `<div class="table-footer"><span class="status">Page ${page + 1} of ${pages}</span><button class="std small" data-page="${page - 1}"${page === 0 ? " disabled" : ""}>‹ Newer</button><button class="std small" data-page="${page + 1}"${page === pages - 1 ? " disabled" : ""}>Older ›</button></div>` : "");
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
const TABLE_THEME = typeof agGrid === "undefined" ? undefined : agGrid.themeQuartz.withParams({ backgroundColor: "var(--surface)", foregroundColor: "var(--panel-ink)", headerBackgroundColor: "var(--tint)", borderColor: "var(--panel-line)", fontFamily: CHART_FONT.family, fontSize: "var(--font-table)", headerFontSize: "var(--font-table)", rowHeight: "calc(32px * var(--spacing))", headerHeight: "calc(34px * var(--spacing))", spacing: "calc(4px * var(--spacing))" });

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
  const grid = GridStack.init({ column: 12, cellHeight: Math.max(60, Math.floor(element.clientHeight / rows)), margin: 5, float: false }, element); // 5 a side, the 10 between panels everywhere
  grid.removeAll();
  let arrived = false;
  widgets.forEach(widget => {
    // A widget taken off and added again arrives small too, not where it was before.
    const known = widget.arrived ? null : saved[widget.id];
    const position = known || widget.position;
    // gridstack writes a widget's content as text, so the widget's markup is set on its content element after it is placed.
    // A widget of cards or pills is locked to its height, so it never shrinks its contents into a scroll.
    const fixed = widget.fixed ? { noResize: true, minH: widget.position.h, maxH: widget.position.h } : {};
    const placed = known ? { x: position.x, y: position.y } : { autoPosition: true };
    const item = grid.addWidget({ id: widget.id, ...placed, w: position.w, h: widget.fixed ? widget.position.h : position.h, ...fixed });
    if (widget.arrived) arrived = true;
    const content = item.querySelector(".grid-stack-item-content");
    content.classList.add("panel", "widget");
    content.innerHTML = `<div class="panel-title"><span>${escapeText(widget.title)}</span><span id="${widget.id}Status"></span>${widget.remove ? `<button class="widget-remove" title="Take ${escapeText(widget.title)} off the dashboard">✕</button>` : ""}</div><div class="${widget.body}" id="${widget.id}"></div>`;
    if (widget.remove) content.querySelector(".widget-remove").onclick = () => widget.remove(widget.id);
  });
  const keep = () => {
    const positions = {};
    grid.getGridItems().forEach(item => { const node = item.gridstackNode; positions[node.id] = { x: node.x, y: node.y, w: node.w, h: node.h }; });
    try { localStorage.setItem(key, JSON.stringify(positions)); } catch (error) { }
  };
  // A widget just added is kept where it landed at once, so it comes back small on the next visit rather than at its full size.
  if (arrived) keep();
  grid.off("change");
  grid.on("change", () => {
    keep();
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
  showTab("metadataTabs", tab, { words: "metadataWords", exclusions: "metadataExclusions", locations: "metadataLocations", names: "metadataNames" });
  loadMetadata();
}

function loadMetadata() {
  if (metadataTab === "words") return loadWords();
  if (metadataTab === "locations") return loadLocations();
  if (metadataTab === "names") return loadNames();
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
  // The table's place says it is reading from the first press, so a slow first read never looks like an empty page.
  if (!$("wordsTable").table) $("wordsTable").innerHTML = `<div class="reading">Reading words</div>`;
  const args = { search: $("wordsSearch").value.trim(), page: wordsPage, sort: wordsSort, descending: wordsDescending };
  if (wordsTypes.size) args.parts = [...wordsTypes];
  if (wordsLexicons.size) args.lexicons = [...wordsLexicons];
  try {
    const answer = await callTool("get_words", args);
    wordsPages = answer.pages || 1;
    const table = $("wordsTable");
    if (table.table) { table.table.destroy(); table.table = null; }
    table.innerHTML = "";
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

// Every source eve draws on, listed once with what it holds and its state, read from the tools that own each: get_words' lexicons,
// list_locations' GeoNames, list_benchmarks' sets and get_cost's vendor exports; a tool that fails marks its own rows, not the page.
// A page that uses a source links here as #sources/<kind>, which narrows the table to that kind through its Kind heading.
const SOURCE_KINDS = { lexicon: "Lexicon", locations: "Locations", benchmark: "Benchmark", cost: "Cost Export" };
let sourcesKind = "";
let sourcesAll = [];

function openSources(child) {
  sourcesKind = SOURCE_KINDS[child] || "";
  return loadSources();
}

function drawSources() {
  const rows = sourcesKind ? sourcesAll.filter(row => row.Kind === sourcesKind) : sourcesAll;
  const table = dataTable($("sourcesTable"), [
    { field: "Source", width: 260, flex: 0 },
    { field: "Kind", width: 150, flex: 0, headerComponent: headerFilter({ title: "Kind", choices: ["all", ...Object.values(SOURCE_KINDS)],
      value: () => sourcesKind, apply: value => { sourcesKind = value === "all" ? "" : value; drawSources(); } }) },
    { field: "Holds", flex: 1, tooltipField: "Holds" },
    { field: "State", width: 260, flex: 0, tooltipField: "State" },
    { field: "UsedOn", headerName: "Used On", width: 180, flex: 0 }
  ], rows);
  table.refreshHeader();
  return rows;
}

async function loadSources() {
  $("sourcesStatus").textContent = "Reading get_words, list_locations, list_benchmarks, get_cost";
  const failed = name => error => ({ failed: `${name} failed: ${error.message}` });
  const [words, locations, benchmarks, cost] = await Promise.all([
    callTool("get_words", { sources: true }).catch(failed("get_words")),
    callTool("list_locations", {}).catch(failed("list_locations")),
    callTool("list_benchmarks", {}).catch(failed("list_benchmarks")),
    callTool("get_cost", { days: 1 }).catch(failed("get_cost"))]);
  sourcesAll = sourceRows(words, locations, benchmarks, cost);
  const rows = drawSources();
  const failures = [words, locations, benchmarks, cost].filter(answer => answer.failed).length;
  $("sourcesStatus").textContent = `Sources: ${rows.length}` + (failures ? ` | Failed: ${failures}` : "");
  markUpdated($("sourcesStatus"));
}

// One row per source from the four answers; an answer that failed is one row saying so, under the kind it would have filled.
function sourceRows(words, locations, benchmarks, cost) {
  const count = value => Number(value || 0).toLocaleString();
  const rows = [];
  if (words.failed) rows.push({ Source: "Lexicons", Kind: "Lexicon", Holds: "", State: words.failed, UsedOn: "Metadata" });
  else (words.sources || []).forEach(lexicon => {
    const parts = Object.entries(lexicon.parts || {}).sort((a, b) => b[1] - a[1]);
    const total = parts.reduce((sum, part) => sum + part[1], 0);
    rows.push({ Source: lexicon.source, Kind: "Lexicon", Holds: `${count(total)} entries: ` + parts.map(([part, n]) => `${count(n)} ${part}`).join(", "),
      State: total ? "Loaded" : "Not loaded", UsedOn: "Metadata" });
  });
  if (locations.failed) rows.push({ Source: "GeoNames", Kind: "Locations", Holds: "", State: locations.failed, UsedOn: "Metadata" });
  else {
    const levels = locations.levels || [];
    const names = levels.reduce((sum, level) => sum + Number(level.names || 0), 0);
    rows.push({ Source: "GeoNames", Kind: "Locations", Holds: levels.map(level => `${count(level.names)} ${level.level}`).join(", "), State: names ? "Loaded" : "Not loaded", UsedOn: "Metadata" });
  }
  if (benchmarks.failed) rows.push({ Source: "Benchmarks", Kind: "Benchmark", Holds: "", State: benchmarks.failed, UsedOn: "Benchmarks, Evaluations" });
  else (benchmarks.benchmarks || []).forEach(set => rows.push({ Source: set.title, Kind: "Benchmark",
    Holds: `${count(set.published)} questions: ${set.description || ""}`,
    State: set.loaded ? `Loaded ${count(set.loaded)} of ${count(set.published)}, staged ${count(set.staged)}` : (set.staged ? `Staged ${count(set.staged)}` : "Not loaded"),
    UsedOn: "Benchmarks, Evaluations" }));
  const vendors = { anthropic: "Anthropic Cost Export", azure: "Azure Cost Export" };
  if (cost.failed) rows.push({ Source: "Cost Exports", Kind: "Cost Export", Holds: "", State: cost.failed, UsedOn: "Spend" });
  else Object.entries(vendors).forEach(([key, title]) => {
    const vendor = (cost.vendors || {})[key];
    rows.push({ Source: title, Kind: "Cost Export", Holds: vendor ? `${cost.range ? cost.range.label + ": " : ""}${money(vendor.total)}` : "",
      State: vendor && vendor.reportedThrough ? `Reported through ${shortDate(vendor.reportedThrough)}` + (vendor.pulledAt ? `, pulled ${formatWhen(vendor.pulledAt)}` : "") : "Not reported", UsedOn: "Spend" });
  });
  return rows;
}

// Each name list_names finds in the person's turns, with Block, which excludes the word and purges what it made.
async function loadNames() {
  $("namesStatus").textContent = "Reading list_names";
  try {
    const answer = await callTool("list_names", {});
    const names = answer.names || [];
    $("namesStatus").textContent = names.length ? `${names.length.toLocaleString()} names` : (answer.message || "No names found yet");
    dataTable($("namesTable"), [
      { field: "name", headerName: "Name" },
      { field: "turns", headerName: "Transcripts", maxWidth: 110 },
      { field: "byPerson", headerName: "Yours", maxWidth: 110, headerTooltip: "Transcripts where you said it, not eve" },
      { field: "last", headerName: "Last", valueFormatter: cell => cell.value ? formatWhen(cell.value) : "" },
      { headerName: "", field: "name", maxWidth: 110, sortable: false, filter: false, cellRenderer: cell => {
          const button = document.createElement("button");
          button.className = "std";
          button.textContent = "Block";
          button.onclick = async () => {
            $("namesStatus").textContent = `Blocking ${cell.value}`;
            try { await excludeAndPurge(cell.value, "Blocked as not a name on the web"); loadNames(); }
            catch (error) { $("namesStatus").textContent = `Blocking ${cell.value} failed: ${error.message}`; }
          };
          return button;
        } }
    ], names);
    markUpdated($("namesStatus"));
  } catch (error) { $("namesStatus").textContent = "list_names failed: " + error.message; }
}

// A word put on the stop list and every node and edge it made purged, as the graph's Delete and the Names tab's Block both do.
async function excludeAndPurge(word, because) {
  await callTool("set_excluded_words", { words: [word], because });
  await callTool("purge_data", { kind: "rejected" });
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
    pill.className = "pill pill-fit location-pill" + (holds.length ? "" : " leaf");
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
    $("locationsStatus").textContent = count ? `${count.toLocaleString()} locations GeoNames holds; press a location for what it holds.` : "GeoNames is not imported; once it is, every place it holds is listed here.";
    showLocationLevel(locations, 0);
    markUpdated($("locationsStatus"));
  } catch (error) { $("locationsStatus").textContent = "The locations could not be read: " + error.message; }
}

let exclusionsShown = { excluded: [], proposed: [] };

function exclusionPills(element, words, excluded) {
  element.innerHTML = words.length ? words.map(word => `<span class="pill pill-fit exclusion-pill" draggable="true" data-word="${escapeText(word.word)}" title="${escapeText(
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
  showTab("configureTabs", tab, { packing: "configurePacking", instructions: "configureInstructions", purge: "configurePurge" });
  loadConfigure();
}

// Purge: the kinds ticked, emptied for whom Whose names, one purge_data call each; for one person Transcripts goes last, since their other rows are
// found through them, and for everyone first. Costs are everyone's, so they are offered only for everyone. The first press arms it, the second runs it.
const PURGE_KINDS = [["transcripts", "Transcripts", "every past prompt and response: what was said and what it ran on"], ["graph", "Graph", "the nouns, links and locations taken from past transcripts"],
  ["logs", "Logs", "the record of what went wrong"], ["costs", "Costs", "what each transcript cost, everyone's only"]];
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
        : `<button class="std small" data-for title="Press to make it ${instruction.for === "all" ? "only yours" : "everyone's"}"><span class="mdl">&#xE716;</span>${instruction.for === "all" ? "Everyone" : "Only " + escapeText(instruction.for === instruction.savedBy ? "its saver" : "one person")}</button><button class="std small" data-delete><span class="mdl">&#xE74D;</span>Delete</button><button class="std small" data-edit><span class="mdl">&#xE70F;</span>Edit</button>`}</div></div>`
      + `<div class="footer">Saved ${escapeText(savedStamp(instruction.savedAt))} by ${escapeText(instruction.savedBy || "unknown")}</div></div>`;
  }).join("");
  $("instructionList").querySelectorAll(".instruction-card").forEach(card => {
    const id = card.dataset.id;
    const press = (name, action) => { const button = card.querySelector(`[data-${name}]`); if (button) button.onclick = action; };
    press("delete", () => saveInstruction({ id: id, retired: true }));
    // An instruction is everyone's or only the signed-in person's; pressed, it turns to the other.
    press("for", () => saveInstruction({ id: id, for: (instructionsShown.find(each => each.id === id) || {}).for === "all" ? "me" : "all" }));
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
    $("packingStatus").textContent = answer.saved === false ? answer.message : "Saved. The next transcript on every channel packs with it.";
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
  showTab("benchmarkTabs", tab, { sets: "benchmarkSets", questions: "benchmarkQuestions", questionSets: "benchmarkQuestionSets" });
  loadBenchmarks();
}

async function loadBenchmarks() {
  if (!benchmarkList.length || benchmarkTab === "sets") {
    try { benchmarkList = ((await callTool("list_benchmarks", {})) || {}).benchmarks || []; }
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
    $("questionSetsStatus").textContent = `${answer.total} (read ${formatClock(new Date())}).`;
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
// Evaluations open collapsed, as the desktop drew them; each run shows its score, and a finished run's Detail opens it on the Run tab, as the
// desktop's did; the editor shows above the list only while an evaluation is written.
const evaluationOpen = new Set();
let runShown = "";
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
      const part = prefix => (parts.find(each => each.startsWith(prefix)) || "").slice(prefix.length).replace(/:.*$/, "");
      return { id: line.slice(0, at), evaluation: (parts[0] || "").split(" ")[0], version: (parts[0] || "").split(" ")[1] || "", status: parts[1] || "",
        model: (parts[2] || "").replace(/^.* on /, ""), started: part("started "), ended: part("ended "), score: part("Benchmark Score ") };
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
    const open = evaluationOpen.has(evaluation.id);
    return `<div class="bench-group evaluation-box"><div class="head" data-evaluation="${escapeText(evaluation.id)}"><span>${open ? "▾" : "▸"} ${escapeText(evaluation.name)}</span>`
      + `<span class="reference">${escapeText(evaluation.id)} ${escapeText(evaluation.version)} | ${escapeText(evaluation.facts)}</span>`
      + evaluationScore(runs)
      + `<span class="evaluation-buttons"><button class="icon" title="Edit" aria-label="Edit" data-edit="${escapeText(evaluation.id)}">✎</button><button class="icon" title="Run" aria-label="Run" data-run="${escapeText(evaluation.id)}">▶</button></span></div>`
      + (open ? (runs.length === 0 ? `<div class="facts run-none">No runs yet</div>` : runs.map(run => {
        const finished = run.status === "succeeded" || run.status === "failed" || run.status === "cancelled";
        return `<div class="set-card run-card${runShown === run.id ? " selected" : ""}"><div class="run-body">`
          + `<div class="run-title"><span class="name">${escapeText(run.id)}</span><span class="line">${escapeText(run.model)}</span>`
          + `<span class="run-score">${run.score ? "Score " + escapeText(run.score) : ""}</span>${runBadge(run.status)}</div>`
          + `<div class="run-foot"><span class="facts">${escapeText(run.started)}${run.ended ? " to " + escapeText(run.ended) : ""}</span>`
          + (finished ? `<button class="std small" data-detail="${escapeText(run.id)}">Detail ›</button>` : "") + `</div>`
          + `</div></div>`;
      }).join("")) : "") + `</div>`;
  }).join(""))
    + (pages > 1 ? `<div class="table-footer"><span class="status">Page ${evaluationPage + 1} of ${pages}</span><button class="std small" data-evaluation-page="${evaluationPage - 1}"${evaluationPage === 0 ? " disabled" : ""}>‹ Newer</button><button class="std small" data-evaluation-page="${evaluationPage + 1}"${evaluationPage === pages - 1 ? " disabled" : ""}>Older ›</button></div>` : "");
  const list = $("evaluationsList");
  list.querySelectorAll(".evaluation-box > .head").forEach(head => head.onclick = () => {
    const id = head.dataset.evaluation; evaluationOpen.has(id) ? evaluationOpen.delete(id) : evaluationOpen.add(id); drawEvaluations();
  });
  list.querySelectorAll("button[data-run]").forEach(button => button.onclick = event => { event.stopPropagation(); runEvaluation(button.dataset.run); });
  list.querySelectorAll("button[data-edit]").forEach(button => button.onclick = event => { event.stopPropagation(); openEvaluation(button.dataset.edit); });
  list.querySelectorAll("button[data-detail]").forEach(button => button.onclick = event => { event.stopPropagation(); openRun(button.dataset.detail); });
  list.querySelectorAll("[data-evaluation-page]").forEach(button => button.onclick = () => { evaluationPage = Number(button.dataset.evaluationPage); drawEvaluations(); });
}

// The evaluation's latest Score, and its scores over time, oldest at the left, only when they moved: a flat line reads as a stray mark.
function evaluationScore(runs) {
  const scored = runs.filter(run => run.score && /\d/.test(run.score)).slice().sort((a, b) => a.started.localeCompare(b.started));
  if (!scored.length) return "";
  const values = scored.map(run => Math.max(0, Math.min(100, parseFloat(run.score))));
  const latest = `<span class="evaluation-score" title="Latest Score">${escapeText(scored[scored.length - 1].score)}</span>`;
  if (values.length < 2 || values.every(value => value === values[0])) return latest;
  const width = 80, height = 18, step = width / (values.length - 1);
  const points = values.map((value, index) => `${(index * step).toFixed(1)},${(height - 1 - value / 100 * (height - 2)).toFixed(1)}`).join(" ");
  return `<svg class="evaluation-trend" width="${width}" height="${height}" viewBox="0 0 ${width} ${height}" aria-label="Score over ${values.length} runs">`
    + `<title>${escapeText(scored.map(run => run.started + ": " + run.score).join("\n"))}</title><polyline points="${points}" fill="none" stroke="currentColor" stroke-width="1.5"/></svg>` + latest;
}

function openEvaluationTab(tab) {
  showTab("evaluationTabs", tab, { list: "evaluationsListPart", run: "evaluationsRunPart" });
}

// The Run tab reads as a chat: each question, misses first, shows the Packed Prompt the model was sent and then its Response; pressed, the Packed
// Prompt expands to its whole text and the Response to what was expected, the judges' line and each criterion with its reason.
async function openRun(runId) {
  runShown = runId; drawEvaluations(); openEvaluationTab("run");
  $("runStatus").textContent = `Reading ${runId}`;
  $("runContent").innerHTML = "";
  let detail;
  try { detail = await callTool("get_run_detail", { runId: runId }); }
  catch (error) { $("runStatus").textContent = "get_run_detail failed: " + error.message; return; }
  if (runShown !== runId) return;
  if (!detail || typeof detail !== "object") { $("runStatus").textContent = String(detail || "No detail"); return; }
  $("runStatus").textContent = [runId, ...(detail.tallies || []).map(tally => `${tally.memory}: ${tally.line}`)].join(" | ");
  const failed = (detail.trials || []).filter(trial => trial.status === "failed" && trial.reason).map(trial => `<div class="note">${escapeText(trial.memory)}: ${escapeText(trial.reason)}</div>`).join("");
  $("runContent").innerHTML = failed + (detail.questions || []).map(question => `<div class="bench-group question-box">`
      + `<div class="head"><span>Question ${question.number}: ${escapeText(question.prompt)}</span><span class="state-badge ${question.missed ? "failed" : "done"}">${question.missed ? "MISSED" : "MATCHED"}</span></div>`
      + (question.answers || []).map(answer => `<div class="answer-card">`
        + (answer.packedPrompt ? `<div class="bubble sent" data-expand><div class="who">Packed Prompt</div><div class="said collapsed">${escapeText(answer.packedPrompt)}</div></div>` : "")
        + `<div class="bubble reply" data-expand><div class="who">Response <span class="memory">${escapeText(answer.memory)}</span>`
        + `<span class="thumbs" data-trial="${escapeText(answer.trialId || "")}" data-question="${escapeText(question.questionId || "")}">`
        + ["up", "down"].map(thumb => `<button class="thumb${answer.thumb === thumb ? " on" : ""}" data-thumb="${thumb}" title="Thumb ${thumb}">${thumb === "up" ? "👍" : "👎"}</button>`).join("") + `</span></div>`
        + `<div class="said">${escapeText(answer.response || answer.error || answer.status)}</div>`
        + `<div class="more" hidden><div class="named"><b>Expected</b> ${escapeText(question.expected)}</div>`
        + `<div class="named"><b>Judges</b> ${escapeText(answer.judges)}</div>`
        + ((answer.criteria || []).length ? `<div class="criteria">${answer.criteria.map(criterion => `<span><b>${escapeText(criterion.criterion)} ${criterion.score}</b></span><span>${escapeText(criterion.reason)}</span>`).join("")}</div>` : "")
        + `</div></div></div>`).join("")
      + `</div>`).join("");
  // A thumb pressed sets it, pressed again clears it, and the answer neither expands nor collapses for it.
  $("runContent").querySelectorAll("[data-thumb]").forEach(button => button.onclick = async event => {
    event.stopPropagation();
    const holder = button.parentElement, wanted = button.classList.contains("on") ? "none" : button.dataset.thumb;
    try {
      const answer = await callTool("set_thumb", { trialId: holder.dataset.trial, questionId: holder.dataset.question, thumb: wanted });
      if (!answer || answer.saved === false) { $("runStatus").textContent = (answer && answer.message) || "The thumb was not saved"; return; }
      holder.querySelectorAll("[data-thumb]").forEach(other => other.classList.toggle("on", other.dataset.thumb === wanted));
    } catch (error) { $("runStatus").textContent = "set_thumb failed: " + error.message; }
  });
  $("runContent").querySelectorAll("[data-expand]").forEach(bubble => bubble.onclick = () => {
    if (getSelection().toString()) return;
    const more = bubble.querySelector(".more");
    if (more) more.hidden = !more.hidden; else bubble.querySelector(".said").classList.toggle("collapsed");
  });
}

// An evaluation is read and written as create_evaluation takes it: its JSON, edited in place and saved as a new version, or copied without its id
// as a new evaluation; the tool checks it as the desktop's editor did and its refusal is shown as it gave it.
const NEW_EVALUATION = { name: "Oracle Smoke Test", description: "One question from LongMemEval Oracle.", category: "longConversation", model: "Sonnet", runs: 1,
  benchmark: { name: "LongMemEval", flavor: "oracle", size: "smokeTest", pauseSeconds: 5 }, trials: ["persistent"], judgeModel: "Opus" };
let evaluationChosenJson = "";

function drawEvaluationEditor(json, saving) {
  $("evaluationsDetail").hidden = false;
  $("evaluationsDetail").innerHTML = `<div class="note">${saving}</div><textarea id="evaluationJson" class="evaluation-json" spellcheck="false">${escapeText(json)}</textarea>`
    + `<div class="toolbar"><button class="std accent" id="evaluationSave"><span class="glyph">✓</span>Save</button><button class="std small" id="evaluationClose">Close</button><span class="status" id="evaluationSaveStatus"></span></div>`;
  $("evaluationSave").onclick = saveEvaluation;
  $("evaluationClose").onclick = () => { $("evaluationsDetail").hidden = true; $("evaluationsDetail").innerHTML = ""; };
}

async function openEvaluation(id) {
  $("evaluationsDetail").hidden = false;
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
  evaluationOpen.add(id);
  $("evaluationsStatus").textContent = `Starting ${id}`;
  try {
    const timeZone = Intl.DateTimeFormat().resolvedOptions().timeZone;
    $("evaluationsStatus").textContent = (await callToolText("run_evaluation", { evaluationId: id, timeZone: timeZone })).split("\n")[0];
    setTimeout(loadEvaluations, 3000);
  } catch (error) { $("evaluationsStatus").textContent = "run_evaluation failed: " + error.message; }
}

// Operational: what memory holds, each tab drawn as the desktop drew it. Transcripts shows one turn whole through get_transcript_turn; Graph
// draws the desktop's own graph page in a frame, fed by get_graph_drawing, and reads a pressed node or edge through get_graph_selection;
// Transcripts holds every tier of memory as a row of pills, the turns under Transcripts and each chunk tier's table under its own; the tier tables
// and Cache are filtered from their headings and paged from their footers.
let operationalTab = "transcripts";
const GRAPH_PAGE = __GRAPHPAGE__;

function openOperationalTab(tab) {
  operationalTab = tab;
  const tiers = tab === "transcripts";
  $("tierPills").hidden = !tiers;
  $("opTranscripts").hidden = !tiers || chunksTier !== "Transcripts";
  $("opGraph").hidden = tab !== "graph";
  $("opChunks").hidden = !tiers || chunksTier === "Transcripts";
  $("opCache").hidden = tab !== "cache";
  loadOperational();
}

function loadOperational() {
  if (operationalTab === "transcripts") {
    drawTierPills();
    if (chunksTier === "Transcripts") { loadTierCounts(); return loadTurn(); }
    return loadChunks();
  }
  if (operationalTab === "graph") return openGraph();
  return loadCache();
}

// A box pressed shows its whole text over the page, as the desktop's boxes did; pressed again, or anywhere, it goes.
const boldMarkdown = text => escapeText(text).replace(/\*\*([^*]+)\*\*/g, "<b>$1</b>");
const turnWhen = iso => formatWhen(iso);
// A pill pressed copies its whole words, which its width may have cut short; its hover says what it is and where it came from.
const textPill = (text, half, role) => `<span class="pill pill-fit tpill${half ? " half" : ""}${role ? " packed-" + role : ""}" data-copy="${escapeText(text)}" title="${escapeText(text)}\n\nPress to copy"><span class="words">${escapeText(text)}</span></span>`;
const tierBadge = tier => tier ? `<span class="pill kindbox tier-${escapeText(tier)}">${escapeText(tier)}</span>` : "";
const kindPill = (words, kind, tip, bold, half, role, tier) => `<span class="pill pill-fit tpill kind${half ? " half" : ""}${role ? " packed-" + role : ""}" data-copy="${escapeText(words)}" title="${escapeText(words)}${tip ? "\n\n" + escapeText(tip) : ""}\n\nPress to copy"><span class="words">${bold ? `<b>${escapeText(words)}</b>` : escapeText(words)}</span><span class="pill kindbox">${escapeText(kind)}</span>${tierBadge(tier)}</span>`;
// A packed memory's pill carries its own why: resting on it shows the why as its tooltip, and pressing it opens the same why until Close is pressed.
const whyTip = why => why ? `${why.name}: ${why.numbers}${why.equation && why.equation.formula ? "\n" + why.equation.formula + " = " + why.equation.score : ""}` : "";
const packedPill = (memory, index, role) => `<span class="pill pill-fit tpill kind packed-${role}" data-why="${index}" title="${escapeText(memory.chunk)}${memory.why ? "\n\n" + escapeText(whyTip(memory.why)) : ""}\n\nPress for why"><span class="words">${escapeText(memory.chunk)}</span><span class="pill kindbox">${escapeText(memory.kind)}</span>${tierBadge(memory.why && memory.why.tier)}</span>`;
document.addEventListener("click", event => {
  const pill = event.target.closest && event.target.closest(".tpill[data-why]");
  if (!pill || !turnShown) return;
  const memory = turnShown.packed.memories[Number(pill.dataset.why)];
  if (!memory) return;
  $("whyList").innerHTML = `<div class="turn-why"><div class="text">${escapeText(memory.tip)}</div>${memory.why ? turnScores([memory.why]) : `<div class="text missing">${escapeText(turnShown.packed.why)}</div>`}</div>`;
  $("whyPopover").hidden = false;
});
document.addEventListener("click", async event => {
  const pill = event.target.closest && event.target.closest(".tpill[data-copy]");
  if (!pill) return;
  try { await navigator.clipboard.writeText(pill.dataset.copy); pill.classList.add("copied"); setTimeout(() => pill.classList.remove("copied"), 900); } catch (error) { }
});

// One labelled section: its label at the left on the blue, its white box at the right, the whole of it shown when the box is pressed.
function turnSection(label, sub, inner) {
  return `<div class="label${sub ? " sub" : ""}">${escapeText(label)}</div><div class="value">${inner}</div>`;
}

// The prompt the parse read, each word the spelling pass changed in bold and what it was typed as on its hover; otherwise why there is none.
function turnCorrected(corrected) {
  if (corrected.state) return `<div class="text one missing">${escapeText(corrected.state)}</div>`;
  return `<div class="text one" title="${escapeText(corrected.fixes.join("\n"))}">${corrected.parts.map(part => part.changed ? `<b>${escapeText(part.text)}</b>` : escapeText(part.text)).join("")}</div>`;
}

// A side reads its text, then Corrected on the Prompt, then Parsed, then Chunked, its Bronze then the Silver and Gold made from them, each with its tier badge; the Prompt adds Packed past Chunked.
function turnSide(side, label, response, packed) {
  const entities = side.entities.length
    ? `<div class="pills">${side.entities.map(entity => kindPill(entity.entity, entity.kind, entity.tip, true)).join("")}</div>`
    : `<div class="text missing">No nouns or locations found</div>`;
  const chunks = (side.chunksSpinning ? `<div class="spin"></div>` : "") + (side.chunks.length
    ? `<div class="pills">${side.chunks.map(chunk => kindPill(chunk.chunk, chunk.kind, chunk.tip, false, true, null, chunk.tier)).join("")}</div>`
    : `<div class="text one missing">${escapeText(side.chunksText)}</div>`);
  return turnSection(label, false, `<div class="text one${response ? " response" : ""}">${escapeText(side.text)}</div>${side.vector ? `<div class="vector" title="Its vector's first numbers, or pending until it is made">${escapeText(side.vector)}</div>` : ""}`)
    + (side.corrected ? turnSection("└ Corrected", true, turnCorrected(side.corrected)) : "")
    + turnSection("└ Parsed", true, entities)
    + turnSection(side.chunksLabel, true, chunks)
    + (packed ? turnSection("└ Packed", true, packed) : "");
}

function turnScores(scores) {
  return scores.map(score => {
    const equation = score.equation ? `<div class="equation">${score.equation.labelled
      ? `<b>Words (W) </b>${escapeText(score.equation.words)}<b>  |  Meaning (M) </b>${escapeText(score.equation.meaning)}<b>  |  Score (S) </b>${escapeText(score.equation.formula)}`
      : escapeText(score.equation.words)}<span class="total">${escapeText(score.equation.score)}</span></div>` : "";
    return `<div class="score"><span>${escapeText(score.name)}</span><div class="bar"><span style="width:${score.share * 100}%"></span></div>`
      + `<span class="pill pill-fit tpill kind"><span class="words">${escapeText(score.pulled)}</span><span class="pill kindbox">${escapeText(score.kind)}</span>${tierBadge(score.tier)}</span>`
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

// The legend's words for each part of a Packed Prompt, in the order the parts are drawn.
const PACKED_ROLE_NAMES = { instruction: "Instruction", chunk: "Chunk", conversation: "Conversation", prompt: "Prompt" };

let turnPage = 0, turnMore = false, turnShown = null, turnTimer = null;

// Into Memory's Transcripts by default, or into any widget that shows a turn.
function drawTurn(turn, host) {
  const into = host || $("turnView");
  if (!host) turnShown = turn;
  if (!turn) { into.innerHTML = `<div class="note">No transcripts recorded${!host && $("turnSearch").value.trim() ? " that hold that" : ""}.</div>`; return; }
  const packed = turn.packed;
  const memoryRole = memory => memory.kind === "conversation" ? "conversation" : "chunk";
  const roles = [packed.instructions.length && "instruction", ...new Set(packed.memories.map(memoryRole)), packed.has && packed.text.trim() && "prompt"].filter(Boolean);
  const packedInner = `<div class="stack" title="${escapeText(packed.why)}">${roles.length ? `<div class="packed-legend">${roles.map(role => `<span><i class="packed-${role}"></i>${PACKED_ROLE_NAMES[role]}</span>`).join("")}</div>` : ""}`
    + `${packed.instructions.length ? `<div class="pills">${packed.instructions.map(text => textPill(text, true, "instruction")).join("")}</div>` : ""}`
    + `${packed.memories.length ? `<div class="pills">${packed.memories.map((memory, index) => packedPill(memory, index, memoryRole(memory))).join("")}</div>` : `<div class="text missing">${escapeText(packed.why)}</div>`}`
    + `${packed.text.trim() ? (packed.has ? `<div class="pills">${textPill(packed.text.trim(), false, "prompt")}</div>` : `<div class="text missing">${boldMarkdown(packed.text)}</div>`) : ""}</div>`;
  const lanes = `<div class="lanes" style="padding-top:6px">${turn.timeline.rows.map((row, index) => `<div class="label"${index === 1 ? ' style="margin-top:13px"' : ""}>${escapeText(row.title)}</div>`).join("")}</div>`;
  into.innerHTML = `<div class="turn">${turn.headline ? `<div class="headline" title="From the prompt being complete to the answer reaching the person">${escapeText(turn.headline)}</div>` : ""}`
    + `<div class="sections">${turnSide(turn.prompt, "Prompt", false, packedInner)}`
    + turnSide(turn.response, "Response", true)
    + lanes + turnTimeline(turn.timeline) + `</div>`
    + (turn.footer.length ? `<div class="footer">${turn.footer.map(part => `<span class="pill pill-fit tpill"><b>${escapeText(part.header)}</b>: ${escapeText(part.value)}</span>`).join("")}</div>` : "")
    + `<div class="when" title="When this was said"><span>◷ ${escapeText(turnWhen(turn.timestamp))}</span></div></div>`;
}

async function loadTurn(quiet) {
  if (!quiet) $("turnStatus").textContent = "Reading get_transcript_turn";
  try {
    const answer = await callTool("get_transcript_turn", { page: turnPage, search: $("turnSearch").value.trim() });
    if (answer.message) { $("turnStatus").textContent = answer.message; return; }
    turnMore = !!answer.more;
    drawTurn(answer.turn);
    $("turnStatus").textContent = (answer.turn ? `Transcript ${(turnPage + 1).toLocaleString()}` : "No rows") + ($("turnSearch").value.trim() ? ` | Search: ${$("turnSearch").value.trim()}` : "");
    $("turnNewer").disabled = turnPage === 0; $("turnOlder").disabled = !turnMore;
    markUpdated($("turnStatus"));
  } catch (error) { $("turnStatus").textContent = "get_transcript_turn failed: " + error.message; }
  // Only the newest turn refreshes itself while the tab is open, since refreshing an older one would move it under the reader.
  clearTimeout(turnTimer);
  turnTimer = setTimeout(() => { if ($("turnAuto").checked && turnPage === 0 && !$("opTranscripts").hidden && !$("page-memory").hidden) loadTurn(true); }, AUTO_REFRESH_MILLISECONDS);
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
  else if (message.kind === "nodeMenu") openNodeMenu(message);
  else if (message.kind === "renderFailed") graphOverlay("Could not draw the graph", message.message || "Graph rendering failed without an error message.");
});

function openGraph() {
  if (!$("graphFrame").srcdoc) { $("graphFrame").onload = magnifyGraphFrame; $("graphFrame").srcdoc = GRAPH_PAGE; }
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
    drawMostFrequent(answer.snapshot);
  } catch (error) { graphOverlay("Could not read the graph", "get_graph_drawing failed: " + error.message); }
  finally { $("graphGo").disabled = false; }
}

// The nodes the most turns made, most first, as many as the panel's height holds; "user" is left out since it is in every turn. A bar pressed
// searches for its node, as typing it into Search and pressing Go would.
function drawMostFrequent(snapshot) {
  const element = $("graphFrequent"), rows = Math.max(5, Math.floor((element.clientHeight || 220) / 22));
  const nodes = ((snapshot && snapshot.nodes) || []).filter(node => String(node.id).toLowerCase() !== "user")
    .sort((a, b) => (b.count || 0) - (a.count || 0) || String(a.label).localeCompare(String(b.label))).slice(0, rows);
  if (!nodes.length) { if (element.chart) element.chart.destroy(); element.chart = null; element.innerHTML = ""; return; }
  stackedBarChart(element, nodes.map(node => node.label), [{ name: "Transcripts", values: nodes.map(node => node.count || 0) }], value => Number(value).toLocaleString("en-US"),
    { horizontal: true, legend: false, ink: "#d6e2ee", onPick: index => { $("graphSearch").value = nodes[index].label; loadGraph(); } });
}

// A node right-clicked offers Delete: the word is excluded, so no turn captures it again, then purge_data rejected takes it and its edges out.
function openNodeMenu(message) {
  document.querySelectorAll(".node-menu").forEach(menu => menu.remove());
  const frame = $("graphFrame").getBoundingClientRect();
  const menu = document.createElement("div");
  menu.className = "hf-pop node-menu";
  menu.style.left = (frame.left + message.x) + "px";
  menu.style.top = (frame.top + message.y) + "px";
  menu.innerHTML = `<div class="hf-option" data-delete>Delete ${escapeText(message.id)}</div>`;
  document.body.appendChild(menu);
  const close = () => { menu.remove(); document.removeEventListener("click", close); };
  setTimeout(() => document.addEventListener("click", close), 0);
  menu.querySelector("[data-delete]").onclick = async event => {
    event.stopPropagation(); close();
    $("graphStatus").textContent = `Deleting ${message.id}`;
    try {
      await excludeAndPurge(message.id, "Deleted from the graph on the web");
      readGraphSelection({});
      loadGraph();
    } catch (error) { $("graphStatus").textContent = `Deleting ${message.id} failed: ${error.message}`; }
  };
}

async function readGraphSelection(pressed) {
  const box = $("graphSelection");
  if (!pressed.node && !pressed.edge) { box.innerHTML = ""; return; }
  box.innerHTML = `<div class="heading">Selection</div><div class="heading">${escapeText(pressed.node || pressed.edge)}</div><div class="row-label">Status</div><div class="row-text">Reading transcripts</div>`;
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
    pop.innerHTML = spec.choices ? `<select class="filter-control">${spec.choices.map(choice => `<option${choice === (spec.value() || spec.choices[0]) ? " selected" : ""}>${escapeText(choice)}</option>`).join("")}</select>`
      : `<input class="filter-control" placeholder="Search" value="${escapeText(spec.value())}">`;
    const field = pop.firstChild;
    const apply = () => { spec.apply(field.value.trim()); pop.remove(); redraw(); };
    if (spec.choices) field.onchange = apply; else field.onkeydown = event => { if (event.key === "Enter") apply(); if (event.key === "Escape") pop.remove(); };
    document.body.appendChild(pop);
    field.focus();
  }
  setTimeout(() => document.addEventListener("click", function close(event) { if (!pop.contains(event.target)) { pop.remove(); document.removeEventListener("click", close); } }), 0);
}

const stamp = iso => iso ? formatWhen(iso) : "";
let chunksPage = 0, chunksMore = false, chunksTier = "Transcripts", chunksSearch = "";
const chunkSources = row => [Number(row.SourceBronze || 0) ? `Bronze: ${Number(row.SourceBronze).toLocaleString()}` : "", `Transcripts: ${Number(row.SourceTurns || 0).toLocaleString()}`].filter(Boolean).join(" | ");
const turnRange = (first, last) => { const from = first ? formatDate(first) : "", to = last ? formatDate(last) : ""; return !from || from === to ? to : `${from} to ${to}`; };
const CHUNK_STAGES = ["Transcripts", "Bronze", "Silver", "Gold"];
// A fact Re-Chunk kept out of Silver reads with the gate it failed, so the Silver tier shows why it was left out.
const quarantinedChunk = row => row.Reason ? `${row.Chunk || ""} | Kept out: ${row.Reason}` : row.Chunk || "";
let chunkCounts = {};

// One row of ordinary pills in extra-large text, each tier with its count; pressing one shows its turns or chunks below.
function drawTierPills() {
  const holder = $("tierPills");
  holder.innerHTML = "";
  CHUNK_STAGES.forEach(stage => {
    const pill = document.createElement("span");
    pill.className = `pill tier-${stage}` + (chunksTier === stage ? " chosen" : "");
    pill.innerHTML = `<span>${stage}</span><span class="pill">${Number(chunkCounts[stage] || 0).toLocaleString()}</span>`;
    pill.onclick = () => { if (chunksTier === stage) return; chunksTier = stage; chunksPage = 0; chunksSearch = ""; openOperationalTab("transcripts"); };
    holder.appendChild(pill);
  });
}

// Under Transcripts the turn view reads no tier, so the counts come from get_chunks' smallest page, its tiers being every tier's count.
async function loadTierCounts() {
  try { const answer = await callTool("get_chunks", { page: 0, tier: "Gold" }); if (answer.tiers) { chunkCounts = answer.tiers; drawTierPills(); } } catch { }
}

const searchHeader = () => headerFilter({ title: "Chunk", value: () => chunksSearch, apply: value => { chunksSearch = value; chunksPage = 0; loadChunks(); } });

async function loadChunkTier() {
  const answer = await callTool("get_chunks", { page: chunksPage, search: chunksSearch, tier: chunksTier });
  if (answer.message) return answer;
  chunkCounts = answer.tiers || {};
  dataTable($("chunksTable"), [
    { field: "Who", width: 160, flex: 0, headerTooltip: "Whose words the chunk reads: the person, eve, or both for a transcript's summary", tooltipField: "Who", valueFormatter: cell => whoName(cell.value) },
    { field: "Kind", width: 110, flex: 0, cellClass: "dim", headerTooltip: "What the chunk says; Quarantined is a fact Re-Chunk kept out of Silver" },
    { field: "Chunk", flex: 1, tooltipValueGetter: params => quarantinedChunk(params.data), valueGetter: params => quarantinedChunk(params.data), headerComponent: searchHeader() },
    { field: "Sources", width: 170, flex: 0, cellClass: "link-cell", headerTooltip: "The Silver, Bronze chunks and transcripts behind it; press to open them", tooltipValueGetter: params => chunkSources(params.data), valueGetter: params => chunkSources(params.data), onCellClicked: params => openChunkSources(params.data) },
    { field: "TurnRange", headerName: "Transcript Range", width: 190, flex: 0, cellClass: "dim", headerTooltip: "The first to the last transcript behind it", valueGetter: params => turnRange(params.data.FirstTurn, params.data.LastTurn) }
  ], answer.rows || [], { pagination: false, defaultColDef: { sortable: false, filter: false, resizable: true } });
  return answer;
}

async function loadChunks() {
  $("chunksStatus").textContent = "Reading get_chunks";
  try {
    const answer = await loadChunkTier();
    if (answer.message) { $("chunksStatus").textContent = answer.message; return; }
    chunksMore = !!answer.more;
    drawTierPills();
    const rows = (answer.rows || []).length;
    $("chunksStatus").textContent = [rows ? `Rows ${chunksPage * 50 + 1}–${chunksPage * 50 + rows}` : "No rows",
      chunksSearch ? `Search: ${chunksSearch}` : ""].filter(Boolean).join(" | ");
    $("chunksNewer").disabled = chunksPage === 0; $("chunksOlder").disabled = !chunksMore;
    markUpdated($("chunksStatus"));
  } catch (error) { $("chunksStatus").textContent = "get_chunks failed: " + error.message; }
}


// A row's sources, read through get_chunks with the keys and turn ids the row gave, so every Gold ties back through its Silver to the words it came from.
async function openChunkSources(row) {
  const list = $("chunkSourcesList");
  list.textContent = "Reading get_chunks";
  $("chunkSourcesPopover").hidden = false;
  try {
    const answer = await callTool("get_chunks", { sourceKeys: row.SourceKeys || [], sourceTurnIds: row.SourceTurnIds || [] });
    const chunks = answer.chunks || [], turns = answer.turns || [], silver = row.Tier === "Gold" ? answer.silver || [] : [];
    const section = (title, count, total, items) => `<div class="panel-title"><span>${title}: ${count < total ? `${count} of ${total}` : count}</span></div>` + items.join("");
    list.innerHTML = (silver.length ? section("Silver", silver.length, silver.length, silver.map(fact =>
        `<div class="source"><span class="dim">${escapeText(stamp(fact.Rechunked))} | ${escapeText(fact.Subject || "")} | ${escapeText(fact.Kind || "")}</span><br>${escapeText(fact.Chunk || "")}</div>`)) : "")
      + (chunks.length ? section("Bronze", chunks.length, Number(row.SourceBronze || 0), chunks.map(chunk =>
        `<div class="source"><span class="dim">${escapeText(stamp(chunk.Created))} | ${escapeText(whoName(chunk.Who))} | ${escapeText(chunk.Kind || "")}</span><br>${escapeText(chunk.Chunk || "")}</div>`)) : "")
      + section("Transcripts", turns.length, Number(row.SourceTurns || 0), turns.map(turn =>
        `<div class="source"><span class="dim">${escapeText(stamp(turn.Timestamp))}</span><br><b>Prompt:</b> ${escapeText(turn.Prompt || "")}<br><b>Response:</b> ${escapeText(turn.Response || "")}</div>`));
  } catch (error) { list.textContent = "get_chunks failed: " + error.message; }
}

$("chunkSourcesClose").onclick = () => { $("chunkSourcesPopover").hidden = true; };
$("whyClose").onclick = () => { $("whyPopover").hidden = true; };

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
      { field: "Created", width: 170, flex: 0, cellClass: "dim", valueFormatter: cell => cell.value ? stamp(cell.value) : "unknown time" },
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

// The errors pipeline's own call, run now: what it read and each cause it put on the queue, as the next quarter hour would have.
async function triageErrors() {
  $("triageRun").disabled = true;
  $("triageResult").textContent = "Running triage_errors";
  try {
    const answer = await callTool("triage_errors", {});
    const items = (answer.items || []).map(item => `${item.itemId} ${item.status}: ${item.title}`);
    $("triageResult").textContent = [answer.message, ...items].join("\n");
  } catch (error) { $("triageResult").textContent = "triage_errors failed. " + error.message; }
  finally { $("triageRun").disabled = false; }
}

// Logs as the desktop drew it, through get_logs: a page of rows newest first, repeats collapsed with their count and window, the Time heading
// choosing the range, Type and Level each choosing several, Message searching; a row pressed is read whole in the panel under the table; Newer
// and Older page by the oldest row read, and the newest page refreshes itself.
let logsRange = "Last Hour", logsTypes = [], logsLevels = [], logsSearch = "", logsCursors = [], logsOldest = null, logsMore = false, logsChoices = { types: [], levels: [] }, logsTimer = null, logsRows = [];

const logWhen = row => row.count > 1 ? (formatDate(row.from) === formatDate(row.to) ? `${formatWhen(row.from)}–${formatClock(row.to)}` : `${formatWhen(row.from)} to ${formatWhen(row.to)}`) : formatWhen(row.to);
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
      logsSearch ? `Search: ${logsSearch}` : "", `Last updated ${formatClock(new Date())}`].filter(Boolean).join(" | ");
    $("logsNewer").disabled = !logsCursors.length; $("logsOlder").disabled = !logsMore;
    markUpdated($("logsStatus"));
  } catch (error) { $("logsStatus").textContent = "get_logs failed: " + error.message; }
  // The newest page reads itself again every 20 seconds while Logs is open, since the table writes on its own clock.
  clearTimeout(logsTimer);
  logsTimer = setTimeout(() => { if ($("logsAuto").checked && !logsCursors.length && !$("page-logs").hidden && logsView !== "deploy") loadLogs(true); }, AUTO_REFRESH_MILLISECONDS);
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
      { field: "when", headerName: "Time", width: 170, flex: 0, cellClass: "dim", valueFormatter: cell => cell.value ? formatWhen(cell.value) : "" },
      { field: "source", headerName: "From", width: 120, flex: 0, cellClass: "dim" },
      { field: "message", headerName: "Message", flex: 4, tooltipField: "message" }
    ], rows, { pagination: false });
    const failed = rows.filter(row => row.outcome === "Failed").length;
    $("deployStatus").textContent = [`Steps ${rows.length}`, failed ? `${failed} failed` : "", `Last updated ${formatClock(new Date())}`].filter(Boolean).join(" | ");
    markUpdated($("deployStatus"));
  } catch (error) { $("deployStatus").textContent = "get_logs failed: " + error.message; }
  // A deploy writes as it goes, so the page reads itself again every 30 seconds while it is open.
  clearTimeout(deployTimer);
  deployTimer = setTimeout(() => { if (!$("page-logs").hidden && logsView === "deploy") loadDeploy(true); }, AUTO_REFRESH_MILLISECONDS);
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
  { id: "dashboardJobs", title: "Spend by Job", about: "Each of the last five days' model spend by the job that paid for it, from Spend", body: "chart", position: { w: 8, h: 6 },
    draw: async () => drawJobChart($("dashboardJobs"), await callTool("get_cost", { days: 5 })) },
  { id: "whatsNew", title: "What's New", about: "The latest releases", body: "fill scroll", position: { w: 4, h: 6 }, draw: async () => drawWhatsNew() },
  { id: "dashboardNext", title: "What's Next", about: "The five items eve takes up next, in the order she builds them, from the Queue", body: "fill scroll", position: { w: 6, h: 3 },
    draw: async () => drawWhatsNext($("dashboardNext")) },
  { id: "dashboardInFlight", title: "In Flight", about: "What eve is at work on now, how long it has run and how long it has left, from the Queue", body: "fill scroll", position: { w: 6, h: 3 },
    draw: async () => drawInFlight($("dashboardInFlight")) },
  { id: "dashboardBurndown", title: "Burndown", about: "Items completed each of the last fourteen days, eve's and yours, with how many were opened and are still open, from the Queue", body: "chart", position: { w: 8, h: 6 },
    draw: async () => drawBurndown($("dashboardBurndown"), await callTool("get_queue_items", { burndown: BURNDOWN_DAYS, timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone })) },
  { id: "dashboardQueue", title: "Queue", about: "The open items of whom you are acting as, drawn as the Queue page draws them", body: "fill scroll", position: { w: 6, h: 4 },
    draw: async () => {
      const answer = await callTool("get_queue_items", {});
      queueYou = answer.you || queueYou;
      queueAll = (answer.items || []).filter(item => item.status !== "Done" && item.status !== "Dropped");
      const items = queueAll.filter(item => actingEve() ? item.owner === "Eve" : item.owner !== "Eve");
      const openOnPage = id => { queueOpenAfterLoad = id; location.hash = "#queue/todo"; };
      drawQueueTree($("dashboardQueue"), items, { open: openOnPage, add: () => { location.hash = "#queue/todo"; }, drag: false, fields: true });
    } },
  { id: "dashboardErrors", title: "Errors", about: "Every error Logs holds over the range chosen", body: "fill scroll", position: { w: 6, h: 4 },
    draw: async () => {
      const status = $("dashboardErrorsStatus");
      let range = "Last 24 Hours";
      try { range = localStorage.getItem("maas.dashboard.errorsRange") || range; } catch (error) { /* the default */ }
      if (status && !status.querySelector("select")) {
        status.innerHTML = filterPrimitive({ label: "Range", kind: "choose", choices: ["Last Hour", "Last 24 Hours", "Today", "Last 7 Days", "Last 30 Days"], value: range });
        status.querySelector("select").onchange = event => { try { localStorage.setItem("maas.dashboard.errorsRange", event.target.value); } catch (error) { /* kept for this visit */ } DASHBOARD_WIDGETS.find(widget => widget.id === "dashboardErrors").draw(); };
      }
      const rows = (await callTool("get_logs", { range: range, levels: "ERROR", offsetMinutes: -new Date().getTimezoneOffset() })).rows || [];
      $("dashboardErrors").innerHTML = rows.length ? rows.map(row => `<div class="widget-line"><span class="dim">${escapeText(logWhen(row))}</span> ${escapeText(row.type)} · ${escapeText(logMessage(row))}</div>`).join("") : `<div class="note">No errors in the ${escapeText(range.toLowerCase())}.</div>`;
    } },
  { id: "dashboardBenchmarks", title: "Benchmarks", about: "Each set and where it stands, from Benchmarks", body: "fill scroll", position: { w: 6, h: 4 },
    draw: async () => {
      const sets = (await callTool("list_benchmarks", {})).benchmarks || [];
      $("dashboardBenchmarks").innerHTML = sets.map(set => `<div class="widget-line">${setBadge(set)} ${escapeText(set.title)} <span class="dim">${Number(set.loaded || 0).toLocaleString()} of ${Number(set.published || 0).toLocaleString()} loaded</span></div>`).join("");
    } }
];
const DASHBOARD_DEFAULT = ["dashboardNext", "dashboardInFlight", "dashboardCost", "dashboardJobs", "whatsNew"];
// A widget added from Add Widget arrives a third of the page wide and two rows high, for the owner to size; the default dashboard keeps its sizes.
const NEW_WIDGET_SIZE = { w: 4, h: 2 };
let dashboardAdded = null;

function dashboardChosen() {
  try { const chosen = JSON.parse(localStorage.getItem("maas.dashboard.widgets") || "null"); if (Array.isArray(chosen)) return chosen.filter(id => DASHBOARD_WIDGETS.some(widget => widget.id === id)); }
  catch (error) { /* the default stands */ }
  return [...DASHBOARD_DEFAULT];
}

function saveDashboardChosen(chosen) { try { localStorage.setItem("maas.dashboard.widgets", JSON.stringify(chosen)); } catch (error) { /* kept for this visit */ } }

function changeDashboard(chosen, added) {
  dashboardAdded = added || null;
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
  $("widgetPicker").querySelectorAll("[data-add]").forEach(button => button.onclick = () => changeDashboard(dashboardChosen().concat(button.dataset.add), button.dataset.add));
}

async function loadDashboard() {
  const chosen = dashboardChosen();
  const widgets = chosen.map(id => DASHBOARD_WIDGETS.find(widget => widget.id === id)).filter(Boolean)
    .map(widget => Object.assign({}, widget, { remove: id => changeDashboard(dashboardChosen().filter(each => each !== id)) },
      widget.id === dashboardAdded ? { position: NEW_WIDGET_SIZE, arrived: true } : {}));
  if (!dashboard) dashboard = addWidgets($("dashboard"), "maas.dashboard", widgets);
  dashboardAdded = null;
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
// The Queue as a protocol's own page: its states, To Do, Pending and Done, are its children in the side bar. Who filters it to Eve, the person or
// Both, grouped under each, so no item carries an owner pill; it starts as whom the person is acting as, so each empties their own.
const queueMe = () => (tokenClaims().email || tokenClaims().name || "Me").split("@")[0];
const queueOwnerName = owner => owner === "Eve" ? "Eve" : owner === queueYou || owner === "Owner" ? queueMe() : owner;
// Who said or saved a thing, by name: the signed-in person's sign-in id reads as their name from the token; another id stays as it is.
function whoName(id) {
  if (!id || id.toLowerCase() === "eve") return "Eve";
  if (id === "both") return "Both";
  const claims = tokenClaims();
  return id === claims.oid || (queueYou && id === queueYou) ? claims.name || queueMe() : id;
}
const queueWho = whoName;
let queueState = "todo";
// An item pressed in the Dashboard's Queue widget, opened once the Queue page has read the queue.
let queueOpenAfterLoad = null;

// A subject reads as resources are named, lowercase and hyphenated, so an older "Web Interface" and a newer "web-interface" are one box.
const NO_SUBJECT = "no-subject";
const queueSubjectName = text => (text || "").toLowerCase().split(/[\s_-]+/).filter(Boolean).join("-");
const queueSubjectOf = item => queueSubjectName(item.subject) || NO_SUBJECT;
// Every box is an item: a subject's box is the item whose title reads as the subject, drawn as its heading, pressed open as any item is,
// and made the first time it is pressed when no such item exists yet; its heading shows the title, never the subject.
// Wherever it is moved, so a subject's box dragged under another carries its whole tree with it.
const queueSubjectItem = subject => queueAll.concat(queueDone).find(item => queueSubjectOf(item) === subject && queueSubjectName(item.title) === subject);
const queuePretty = subject => subject.split("-").map(word => word ? word[0].toUpperCase() + word.slice(1) : word).join(" ");
const queueStored = (key, fallback) => { try { return JSON.parse(localStorage.getItem(key) || "null") ?? fallback; } catch (error) { return fallback; } };
const queueStore = (key, value) => { try { localStorage.setItem(key, JSON.stringify(value)); } catch (error) { /* kept for this visit */ } };

// An item's place in the owner's own order: where he last dragged it, or its Priority until he has. Priority is eve's build order and a drag
// never writes it. eve-documentation/DECISIONS.md#decision-priority-is-the-build-order-position-is-the-owners
const queuePlace = item => item.position ?? item.priority;
const byQueuePlace = (a, b) => queuePlace(a) - queuePlace(b) || a.priority - b.priority;

// The order within each parent, as Sort is set: the owner's own order, Priority as eve builds, the day due with undated items last, or newest change first.
const queueOrder = () => {
  const sort = $("queueSort").value;
  if (sort === "priority") return (a, b) => a.priority - b.priority;
  if (sort === "due") return (a, b) => (a.due || "9999").localeCompare(b.due || "9999") || a.priority - b.priority;
  if (sort === "changed") return (a, b) => b.savedAt.localeCompare(a.savedAt);
  return byQueuePlace;
};

const QUEUE_BOTH = "both";
const queueIsEve = item => item.owner === "Eve";
function drawQueueFilter() {
  const who = $("queueWhoFilter");
  if (!who.options.length) {
    who.innerHTML = `<option value="Eve">Eve</option><option value="me">${escapeText(queueMe())}</option><option value="${QUEUE_BOTH}">Both</option>`;
    who.value = actingEve() ? "Eve" : "me";
  }
  const subjects = [...new Set(queueAll.map(queueSubjectOf))].sort((a, b) => a === NO_SUBJECT ? 1 : b === NO_SUBJECT ? -1 : a.localeCompare(b));
  const chosen = $("queueSubjectFilter").value;
  $("queueSubjectFilter").innerHTML = `<option value="">all</option>` + subjects.map(subject => `<option>${escapeText(subject)}</option>`).join("");
  $("queueSubjectFilter").value = subjects.includes(chosen) ? chosen : "";
}

// The Queue is one ragged tree: an item hangs under its parent, and nothing else places it. A top-level item with no children floats at the
// top, newest first, so a new item or group is seen at once. Any row drags by itself, dropped on its top to go before a row, its bottom to go
// after, its middle to go under it.
const queueParent = (item, byId) => item.parentId && byId.has(item.parentId) ? item.parentId : "";

function queueNodes(items) {
  items = items || queueItems;
  const byId = new Map(items.map(item => [item.itemId, item]));
  const nodes = items.map(item => ({ id: item.itemId, item: item, parent: queueParent(item, byId) }));
  const parents = new Set(nodes.map(node => node.parent));
  nodes.forEach(node => node.floating = !node.parent && !parents.has(node.id));
  return nodes;
}

function queueSorted(nodes) {
  const order = queueOrder();
  const rank = node => node.item || { priority: Number.MAX_SAFE_INTEGER, position: Number.MAX_SAFE_INTEGER, due: "", savedAt: "" };
  return nodes.sort((a, b) => order(rank(a), rank(b)) || (a.subject || "").localeCompare(b.subject || ""));
}

// Who set to Both groups the tree under Eve and the person, each a collapsed group of its own.
function drawQueue() {
  // Active is In Flight and What's Next, lists of their own, drawn in the tab's one list box; the rest are filters over the whole queue.
  if (queueState === "active") { drawActive($("queueRows")); return; }
  const options = { open: id => openQueueDetail(id), drag: true };
  if ($("queueWhoFilter").value !== QUEUE_BOTH) { drawQueueTree($("queueRows"), queueItems, options); return; }
  const groups = [["who:eve", "Eve", queueItems.filter(queueIsEve)], ["who:me", queueMe(), queueItems.filter(item => !queueIsEve(item))]].filter(group => group[2].length);
  const expanded = new Set(queueStored("maas.queue.expanded", []));
  $("queueRows").innerHTML = groups.map(([id, name]) => `<div class="subject-box queue-node"><div class="pill pill-full subject-head top" data-who="${id}"><span class="subject-title">${escapeText(name)}</span></div>`
    + `${expanded.has(id) ? `<div class="subject-body queue-list" data-who-body="${id}"></div>` : ""}</div>`).join("") || "Nothing open.";
  groups.forEach(([id, , items]) => { const body = $("queueRows").querySelector(`[data-who-body="${id}"]`); if (body) drawQueueTree(body, items, options); });
  $("queueRows").querySelectorAll("[data-who]").forEach(head => head.onclick = () => { toggleQueueExpanded(head.dataset.who); drawQueue(); });
}

// A group's open state, kept in this browser: toggled when its pill is pressed, opened when an item is dropped or added into it.
function toggleQueueExpanded(id, open) {
  const now = new Set(queueStored("maas.queue.expanded", []));
  if (open === true || (open === undefined && !now.has(id))) now.add(id); else now.delete(id);
  queueStore("maas.queue.expanded", [...now]);
}

// An item's badges and its pill, one drawing wherever an item shows: the Queue, its widget and What's Next. The widget also shows every
// item's Due and Priority, ??? where there is none, since it has no details pane to read them from.
function queueBadges(item, ranks) {
  const badge = (text, kind, title) => `<span class="pill badge${kind ? " " + kind : ""}"${title ? ` title="${escapeText(title)}"` : ""}>${escapeText(text)}</span>`;
  const pending = (item.waitsOn || []).some(id => queueAll.some(each => each.itemId === id));
  const late = item.due && item.due < new Date().toISOString().slice(0, 10) && item.status !== "Done";
  const dueBadge = item.due ? badge("Due: " + formatDate(item.due + "T12:00"), late ? "late" : "due", "Due: " + item.due) : ranks ? badge("Due: ???", "due", "No due date") : "";
  const priorityBadge = ranks ? badge("Priority: " + (ranks.has(item.itemId) ? ranks.get(item.itemId) : "???"), "", "Its place by priority among these items, 1 first") : "";
  const approved = item.approved ? badge("Approved", "approved", "The owner said yes to this item") : "";
  return [approved, priorityBadge, dueBadge, item.status !== "Open" ? badge(item.status, "status", item.waitingOn) : "", pending ? badge("Pending Dependency", "", "") : ""].join("");
}
// A queue row's words: its title across the row and, beneath it, one extra-small status line of the parts given, already escaped, set apart by
// " | "; a row with no parts has no second line. An item's parts are where it stands now, as the run on it last wrote, then its time in flight.
const queuePillText = (title, parts) => {
  const shown = parts.filter(Boolean);
  return `<span class="pill-text"><span>${escapeText(title)}</span>${shown.length ? `<span class="status-line">${shown.join(" | ")}</span>` : ""}</span>`;
};
const queuePill = (item, chosen, attributes, options) =>
  `<span class="pill pill-full${chosen || ""}"${attributes || ""} data-open="${escapeText(item.itemId)}" title="${escapeText(item.description || "")}">`
  + queuePillText(item.title, [item.progress ? escapeText(item.progress) : "", options && options.inFlight ? inFlightTime(item.since, item.usualMinutes) : ""]) + ` ${queueBadges(item, options && options.ranks)}</span>`;

// Each item's place in priority order among those given, 1 first; an item with no priority has no place.
function queuePriorityRanks(items) {
  const ranked = items.filter(item => typeof item.priority === "number").sort((a, b) => a.priority - b.priority);
  return new Map(ranked.map((item, index) => [item.itemId, index + 1]));
}

// The one drawing of the queue's tree, on the Queue page and in the Dashboard's Queue widget alike; the page drags and opens in its pane,
// the widget opens the page.
function drawQueueTree(container, items, options) {
  const nodes = queueNodes(items);
  const ranks = options.fields ? queuePriorityRanks(items) : null;
  // Every row with children starts collapsed and opens as it is pressed open, remembered in this browser.
  const expanded = new Set(queueStored("maas.queue.expanded", []));
  const draw = node => {
    const children = queueSorted(nodes.filter(child => child.parent === node.id));
    const title = node.item ? node.item.title : node.title;
    const chosen = node.item && node.item.itemId === queueOpen ? " chosen" : "";
    const drag = options.drag && node.item ? ` draggable="true"` : "";
    if (!children.length && node.item)
      return `<div class="queue-node" data-node="${escapeText(node.id)}">${queuePill(node.item, chosen, drag, { ranks })}</div>`;
    const open = expanded.has(node.id);
    const top = node.parent ? "" : " top";
    return `<div class="subject-box queue-node" data-node="${escapeText(node.id)}"><div class="pill pill-full subject-head${top}${chosen}"${drag} data-toggle="${escapeText(node.id)}"${node.item ? ` data-open="${escapeText(node.id)}"` : ""} title="${escapeText(node.item ? node.item.description || "" : "")}">`
      + `<span class="subject-title">${escapeText(title)}</span>${node.item ? `<span class="head-badges">${queueBadges(node.item, ranks)}</span>` : ""}</div>`
      + (open ? `<div class="subject-body">${children.map(draw).join("")}${options.drag && node.item ? `<div class="queue-drop-line" data-drop-into="${escapeText(node.id)}" title="Drop here to make it this group's last child"></div>` : ""}</div>` : "") + `</div>`;
  };
  const top = nodes.filter(node => !node.parent);
  const floating = top.filter(node => node.floating).sort((a, b) => b.item.savedAt.localeCompare(a.item.savedAt));
  container.innerHTML = floating.concat(queueSorted(top.filter(node => !node.floating))).map(draw).join("") || "Nothing open.";
  // A group's pill pressed anywhere expands or collapses it; on the page it also opens the group in the details pane.
  container.querySelectorAll("[data-toggle]").forEach(head => head.onclick = event => {
    event.stopPropagation();
    toggleQueueExpanded(head.dataset.toggle);
    drawQueueTree(container, items, options);
    if (options.drag && head.dataset.open) options.open(head.dataset.open);
  });
  container.querySelectorAll(".pill[data-open]:not(.subject-head)").forEach(row => row.onclick = () => options.open(row.dataset.open));
  if (!options.drag) return;
  container.querySelectorAll(".queue-node").forEach(element => {
    const row = element.querySelector(":scope > .subject-head, :scope > .pill");
    const grip = row;
    if (row.getAttribute("draggable") === "true") grip.ondragstart = event => { event.stopPropagation(); event.dataTransfer.setData("text/plain", element.dataset.node); element.classList.add("dragging"); };
    grip.ondragend = () => { element.classList.remove("dragging"); container.querySelectorAll(".drop-before, .drop-after, .drop-into, .drop-line-over").forEach(each => each.classList.remove("drop-before", "drop-after", "drop-into", "drop-line-over")); };
    const zone = event => { const box = row.getBoundingClientRect(); const at = (event.clientY - box.top) / box.height; return at < .3 ? "before" : at > .7 ? "after" : "into"; };
    row.ondragover = event => { event.preventDefault(); event.stopPropagation(); row.classList.remove("drop-before", "drop-after", "drop-into"); row.classList.add("drop-" + zone(event)); };
    row.ondragleave = () => row.classList.remove("drop-before", "drop-after", "drop-into");
    row.ondrop = event => { event.preventDefault(); event.stopPropagation(); row.classList.remove("drop-before", "drop-after", "drop-into");
      dropQueueNode(event.dataTransfer.getData("text/plain"), element.dataset.node, zone(event)); };
  });
  // A row dropped on a group's drop line goes in as its last child, so a long group takes an item without scrolling back to its head.
  container.querySelectorAll("[data-drop-into]").forEach(line => {
    line.ondragover = event => { event.preventDefault(); event.stopPropagation(); line.classList.add("drop-line-over"); };
    line.ondragleave = () => line.classList.remove("drop-line-over");
    line.ondrop = event => { event.preventDefault(); event.stopPropagation(); line.classList.remove("drop-line-over"); dropQueueNode(event.dataTransfer.getData("text/plain"), line.dataset.dropInto, "into"); };
  });
  if (options.drag) {
    container.ondragover = event => { event.preventDefault(); container.classList.add("drop-top"); };
    container.ondragleave = event => { if (event.target === container) container.classList.remove("drop-top"); };
    container.ondrop = event => { event.preventDefault(); container.classList.remove("drop-top"); dropQueueNode(event.dataTransfer.getData("text/plain"), null, "top"); };
  }
}

// Interface: each Primitive on a tab of its own, drawn by the functions its pages call, every variant side by side and live, so what shows here is
// what the pages show; Spacing in the toolbar applies to the whole interface from any tab and is kept. The examples are invented and never saved,
// and the queue tree is drawn without drag, since a drop there writes to the real queue.
// Every font role and the one of the five sizes it takes, as the page's root sets them, so the Fonts tab shows what each thing on a page is drawn at.
const FONT_ROLES = [["page-heading", "Extra Large", "a page's heading and a figure"], ["panel-heading", "Large", "a panel's or widget's heading"],
  ["body", "Medium", "running text"], ["label", "Small", "a field's name and a quiet line"], ["caption", "Extra Small", "a badge, a tick and a chart's labels"],
  ["pill", "Medium", "a pill"], ["pill-inside-pill", "Extra Small", "a pill inside a pill, on every page"], ["control", "Medium", "a button or a field"],
  ["compact-control", "Small", "a toolbar's or a row's button"], ["table", "Medium", "a table"], ["code", "Medium", "code and raw text"]];
// Interface's parts are tabs on its page, never a level of the side bar; the last tab opened is kept in this browser and opens next time.
const INTERFACE_TABS = ["spacing", "pill", "gap", "filter", "font", "colour"];
function keptInterfaceTab() {
  try { const kept = localStorage.getItem("eve.interfaceTab"); return INTERFACE_TABS.includes(kept) ? kept : "spacing"; } catch (error) { return "spacing"; }
}
function openInterfaceTab(tab) {
  if (!INTERFACE_TABS.includes(tab)) tab = "spacing";
  showTab("interfaceTabs", tab, {});
  try { localStorage.setItem("eve.interfaceTab", tab); } catch (error) { /* the tab lasts the visit */ }
  const today = new Date().toISOString();
  const example = (itemId, title, more) => Object.assign({ itemId: itemId, title: title, description: "An example item, never saved", status: "Open", savedAt: today }, more || {});
  const section = (title, note, inner) => `<div class="panel"><div class="panel-title">${escapeText(title)}: ${escapeText(note)}</div><div class="pill-area">${inner}</div></div>`;
  $("interfaceStatus").textContent = "Spacing and Colours apply to every page and are kept in this browser";
  if (tab === "colour") {
    const swatch = (role, where) => `<div class="body-line"><span class="colour-swatch" style="background: var(--${role})"></span>${escapeText(role[0].toUpperCase() + role.slice(1))}: ${escapeText(where)}, ${escapeText(getComputedStyle(document.documentElement).getPropertyValue("--" + role).trim())}</div>`;
    $("interfaceView").innerHTML = `<div class="panel"><div class="panel-title">Roles: each thing on a page takes one, so Dark or Light changes them together</div>`
      + swatch("background", "behind the side bar and every page, dark in Dark and light in Light") + swatch("surface", "a page, a panel and a pill, dark in Dark and white in Light")
      + swatch("foreground", "the outline of every box, control and pill, light in Dark and black in Light") + swatch("selected", "the page open in the side bar, a pressed key, a pressed queue item, a chosen location or question set") + `</div>`;
    return;
  }
  if (tab === "pill") {
    const group = example("primitive-example-group", "A group with children");
    const items = [group, example("primitive-example-child-one", "A child", { parentId: group.itemId }),
      example("primitive-example-child-two", "A child that waits", { parentId: group.itemId, status: "Waiting", waitingOn: "An example reason" })];
    $("interfaceView").innerHTML = section("Width fit", "as wide as its words, pressed to copy them", textPill("A pill as wide as its words") + textPill("Another"))
      + section("Nested", "a pill inside a pill is the same class, a size smaller", kindPill("A word", "noun", "An example kind", false) + kindPill("A bold word", "location", "", true))
      + section("Width full", "filling its row, its badges at the right edge", queuePill(example("primitive-example-full", "A pill that fills its row", { due: today.slice(0, 10) })))
      + section("Chosen", "the one pressed", queuePill(example("primitive-example-chosen", "A chosen pill"), " chosen"))
      + section("Pending", "waiting on something not yet done", queuePill(example("primitive-example-pending", "A pending pill"), " pending"))
      + section("Draggable", "the grab hand and the hover outline", queuePill(example("primitive-example-drag", "A pill that drags"), "", ` draggable="true"`))
      + `<div class="panel"><div class="panel-title">Expand and collapse: a group's pill pressed expands it, pressed again collapses it</div><div id="primitivesTree"></div></div>`;
    drawQueueTree($("primitivesTree"), items, { drag: false, open: () => { } });
    return;
  }
  if (tab === "font") {
    $("interfaceView").innerHTML = `<div class="panel">${FONT_ROLES.map(([role, size, note]) => `<div class="body-line"><span data-role="${role}">${escapeText(role.split("-").map(word => word[0].toUpperCase() + word.slice(1)).join(" "))}</span>: ${escapeText(size)}, ${escapeText(note)}, ${fontPixels(role)}px at this Zoom</div>`).join("")}</div>`;
    $("interfaceView").querySelectorAll("[data-role]").forEach(sample => { sample.style.fontSize = `var(--font-${sample.dataset.role})`; });
    return;
  }
  if (tab === "filter") {
    const shown = $("interfaceView");
    shown.innerHTML = section("Choose", "one of a list, what it is set to read in its control", filterPrimitive({ label: "Example", kind: "choose", choices: ["all", "one", "another"] }))
      + section("Search", "narrows when Enter is pressed or the box is left", filterPrimitive({ kind: "search" }))
      + `<div class="panel"><div class="panel-title">Heading: a table's column narrowed from its heading, pressed to open a list or a search</div><div id="primitivesHeader"></div></div>`
      + `<div class="panel"><div class="panel-title">What it is set to</div><div class="note" id="primitivesFilterSet">Nothing chosen yet</div></div>`;
    const said = () => $("primitivesFilterSet").textContent = [...shown.querySelectorAll(".filter-control")].map(control => `${control.closest("label").firstChild.textContent}: ${control.value || "all"}`).join(" | ");
    shown.querySelectorAll(".filter-control").forEach(control => control.onchange = said);
    let headerValue = "";
    const Header = headerFilter({ title: "Example", choices: ["all", "one", "another"], value: () => headerValue, apply: value => { headerValue = value === "all" ? "" : value; $("primitivesFilterSet").textContent = `Heading: ${headerValue || "all"}`; } });
    const header = new Header(); header.init(); $("primitivesHeader").appendChild(header.getGui());
    return;
  }
  if (tab === "gap") {
    const gap = (size, note) => section(size[0].toUpperCase() + size.slice(1), note, `<div style="display: flex; column-gap: var(--gap-${size})">${textPill("One")}${textPill("Two")}${textPill("Three")}</div>`);
    $("interfaceView").innerHTML = gap("small", "4px at Normal spacing, the default between things") + gap("medium", "8px, between groups") + gap("large", "16px, between sections");
    return;
  }
  $("interfaceView").innerHTML = section("Spacing", "every gap, padding and table row", textPill("One") + textPill("Two") + textPill("Three"))
    + `<div class="panel"><div class="panel-title">The same on a queue pill</div>${queuePill(example("formatting-example", "An example item, never saved"))}</div>`;
}

// A row dragged near or past a scrolling panel's top or bottom scrolls the panel, so a parent out of sight can still be reached.
document.addEventListener("dragover", event => {
  const scroller = (document.querySelector(".dragging") || { closest: () => null }).closest(".scroll");
  if (!scroller) return;
  const box = scroller.getBoundingClientRect(), edge = 40;
  if (event.clientY < box.top + edge) scroller.scrollTop -= Math.min(25, box.top + edge - event.clientY);
  else if (event.clientY > box.bottom - edge) scroller.scrollTop += Math.min(25, event.clientY - box.bottom + edge);
}, true);

// Colours, Dark or Light, set on the page's root so every role follows; kept in this browser alone as Spacing is, Dark until one is picked.
function applyColours(choice) {
  const kept = choice === "light" ? "light" : "dark";
  document.documentElement.dataset.colours = kept;
  document.querySelectorAll("#colourSteps button").forEach(button => button.classList.toggle("down", button.dataset.colours === kept));
  return kept;
}

// Spacing, the multiple every gap, padding and table row is drawn at: Tight, Normal or Roomy, kept in this browser alone as Zoom is.
const SPACINGS = { "-1": 0.75, "0": 1, "1": 1.25 };
function applySpacing(step) {
  const kept = SPACINGS[String(step)] !== undefined ? String(step) : "0";
  document.documentElement.style.setProperty("--spacing", String(SPACINGS[kept]));
  document.querySelectorAll("#spacingSteps button").forEach(button => button.classList.toggle("down", button.dataset.step === kept));
  return kept;
}

// A dropped row moves before or after another, as its sibling under the same parent, or into it, as its last child; only the moved item gets a
// new row. A subject drawn without an item becomes one first; an item can never go under itself or its own children.
async function dropQueueNode(movedId, targetId, zone) {
  if (!movedId || movedId === targetId) return;
  const nodes = queueNodes();
  const node = id => nodes.find(each => each.id === id);
  // Dropped on the list's open space, an item leaves its parent for the top level, where it shows with the newest.
  if (zone === "top") { const moved = node(movedId); if (moved && moved.item && moved.parent) saveQueueItem({ itemId: movedId, parentId: "" }); return; }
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
  // A drop places the item in the owner's own order, halfway between its new neighbours, and shows that order; Priority stays as eve set it.
  const siblings = nodes.filter(each => each.parent === newParent && each.id !== movedId).map(each => each.item).filter(Boolean).sort(byQueuePlace);
  let position;
  if (zone === "into") position = siblings.reduce((highest, item) => Math.max(highest, queuePlace(item)), target.item ? queuePlace(target.item) : 0) + 1;
  else {
    const index = siblings.findIndex(item => item.itemId === targetId);
    const here = target.item ? queuePlace(target.item) : 0;
    const neighbour = zone === "before" ? (index > 0 ? queuePlace(siblings[index - 1]) : here - 2) : (index >= 0 && index + 1 < siblings.length ? queuePlace(siblings[index + 1]) : here + 2);
    position = (here + neighbour) / 2;
  }
  if (zone === "into" && parentItemId) toggleQueueExpanded(parentItemId, true);
  $("queueSort").value = "";
  saveQueueItem({ itemId: movedItemId, position: position, parentId: parentItemId });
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
  $("queueDetail").innerHTML = `<div class="detail-head"><input id="queueTitle" class="detail-title" title="Title" value="${escapeText(item.title)}"><button class="std small" id="queueDetailClose" title="Close the details"><span class="mdl">&#xE711;</span></button></div>`
    + `<input id="queueSubject" type="hidden" value="${escapeText(item.subject || "")}">`
    + `<div class="detail-pair">` + field("Due", `<input id="queueDue" type="date" value="${escapeText(item.due || "")}">`)
    + field("Owner", `<select id="queueOwner"><option value="Eve"${item.owner === "Eve" ? " selected" : ""}>Eve</option><option value="${escapeText(queueYou || "Owner")}"${item.owner !== "Eve" ? " selected" : ""}>${escapeText(queueMe())}</option></select>`) + `</div>`
    + field("Status", `<select id="queueStatusPick">${["Open", "Waiting", "Blocked", "Done", "Dropped"].map(status => `<option${status === item.status ? " selected" : ""}>${status}</option>`).join("")}</select>`)
    + `<div id="queueWaitingField">` + field("Waiting On", `<input id="queueWaitingOn" value="${escapeText(item.waitingOn || "")}" placeholder="Why it waits and on whom">`) + `</div>`
    + field("Description", `<div id="queueDescriptionView" class="rules description-view" title="Press to edit; written in Markdown"></div><textarea id="queueDescription" rows="8" hidden>${escapeText(item.description || "")}</textarea>`)
    + `<div class="dim" id="queueDetailStatus"></div>`
    + `<div class="detail-section">Comments</div>`
    + `<textarea id="queueComment" class="comment-box" rows="3" placeholder="A new comment, or why it is complete or dropped"></textarea>`
    + `<div class="detail-buttons"><button class="std" id="queueCommentSave"><span class="mdl">&#xE8BD;</span>Comment</button>`
    + `<button class="std complete" id="queueSave" title="Save every field as it stands, with the comment if there is one"><span class="mdl">&#xE74E;</span>Save</button>`
    + (item.status === "Dropped" ? "" : `<button class="std" id="queueDelete" title="Drop it from every list but Done, its history kept; choosing its Status again brings it back"><span class="mdl">&#xE74D;</span>Delete</button>`) + `</div>`
    + `<div id="queueComments" class="dim">Reading its comments</div>`
    + `<div class="detail-section">History</div>`
    + `<div class="timeline" id="queueTimelineBox" hidden><input type="range" id="queueTimeline" min="0" max="0" step="1" value="0" aria-label="Timeline" title="Move to see the item as it stood at each change"><div id="queueTimelineAt" class="timeline-at"></div></div>`
    + `<div id="queueHistory" class="dim">Reading its history</div>`;
  $("queueDetailClose").onclick = () => { queueOpen = null; showQueueEmpty(); drawQueue(); };
  followTitleWithSubject(item.title);
  // Waiting On is asked only while the item waits or is blocked; dropping it asks why, and the reason is kept as its comment.
  const showWaiting = () => { $("queueWaitingField").hidden = !["Waiting", "Blocked"].includes($("queueStatusPick").value);
    $("queueComment").placeholder = $("queueStatusPick").value === "Dropped" ? "Why it was dropped" : "A new comment, or why it is complete or dropped"; };
  // Anything in the pane saves as it is left: one row with every field, and only when something differs from what was last saved.
  const fields = () => {
    const status = $("queueStatusPick").value;
    return { itemId: itemId, title: $("queueTitle").value.trim(), subject: $("queueSubject").value.trim() || queueSubjectName($("queueTitle").value), owner: $("queueOwner").value, due: $("queueDue").value,
      description: $("queueDescription").value, status: status, waitingOn: status === "Waiting" || status === "Blocked" ? $("queueWaitingOn").value : "" };
  };
  let saved = JSON.stringify(fields());
  const saveFields = () => {
    const change = fields(), status = change.status, why = $("queueComment").value.trim();
    if (JSON.stringify(change) === saved) return;
    saved = JSON.stringify(change);
    if (status === "Dropped" && item.status !== "Dropped" && why) change.comment = "Dropped: " + why;
    saveQueueItem(change, true, false, queueClosing(item, status));
  };
  $("queueStatusPick").onchange = () => { showWaiting(); saveFields(); }; showWaiting();
  ["queueTitle", "queueSubject", "queueDue", "queueOwner", "queueWaitingOn", "queueDescription"].forEach(id => $(id).onchange = saveFields);
  // The description reads formatted, from its Markdown; pressed, it opens as text, and leaving it shows it formatted again.
  const showDescription = () => { $("queueDescriptionView").innerHTML = markdownHtml($("queueDescription").value) || `<div class="dim">No description; press to write one.</div>`; $("queueDescriptionView").hidden = false; $("queueDescription").hidden = true; };
  $("queueDescriptionView").onclick = () => { $("queueDescriptionView").hidden = true; $("queueDescription").hidden = false; $("queueDescription").focus(); };
  $("queueDescription").addEventListener("blur", showDescription);
  showDescription();
  $("queueCommentSave").onclick = () => { const comment = $("queueComment").value.trim(); if (comment) saveQueueItem({ itemId: itemId, comment: comment }, true, true); };
  // Delete is a soft delete: the item is Dropped and nothing is removed, so it asks no confirmation; a comment typed is kept as why.
  if ($("queueDelete")) $("queueDelete").onclick = () => saveQueueItem(queueDeleteChange(itemId, $("queueComment").value.trim()), true, false, true);
  // Save keeps what the fields say, Status included; a comment typed goes with it, so finishing an item is choosing Done and pressing Save.
  $("queueSave").onclick = () => { const change = fields(), comment = $("queueComment").value.trim(); if (comment) change.comment = change.status === "Done" ? "Completed: " + comment : change.status === "Dropped" ? "Dropped: " + comment : comment; saved = JSON.stringify(fields()); saveQueueItem(change, true, true, queueClosing(item, change.status)); };
  try {
    const history = ((await callTool("get_queue_items", { itemId: itemId })).history || []).slice().reverse();
    if (queueOpen !== itemId) return;
    const comments = history.filter(row => row.comment);
    // A closing comment, Completed or the Approved older rows carry, is badged and shows only its words.
    const closing = /^(Completed|Approved):? ?/;
    $("queueComments").innerHTML = comments.map(row => `<div class="comment${closing.test(row.comment) ? " completed" : ""}"><div class="comment-head">`
      + `${closing.test(row.comment) ? `<span class="state-badge done">COMPLETED</span> ` : ""}<b>${escapeText(queueWho(row.savedBy))}</b> <span class="when">${escapeText(formatWhen(row.savedAt))}</span></div>`
      + `<div class="comment-text">${escapeText(row.comment.replace(closing, ""))}</div></div>`).join("") || "No comments yet.";
    $("queueHistory").innerHTML = history.map((row, index) => {
      const before = history[index + 1];
      const changed = queueChangedFields(row, before).map(field => field.key);
      return `<div class="history-row"><span class="when">${escapeText(formatWhen(row.savedAt))}</span> ${escapeText(queueWho(row.savedBy))} ${before ? (changed.length ? "changed " + changed.join(", ") : row.comment ? "commented" : "saved unchanged") : "added it"}`
        + `${changed.includes("status") ? ` to ${escapeText(row.status)}` : ""}${changed.includes("owner") ? `, passed to ${escapeText(queueOwnerName(row.owner))}` : ""}</div>`;
    }).join("") || "No history.";
    drawQueueTimeline(history.slice().reverse());
  } catch (error) { $("queueHistory").textContent = "get_queue_items failed: " + error.message; }
}

// The fields a queue row holds, in the order the timeline shows them; changed against the row before, so a change reads the same in History and the timeline.
const QUEUE_ROW_FIELDS = [["title", "Title"], ["status", "Status"], ["owner", "Owner"], ["priority", "Priority"], ["due", "Due"], ["waitingOn", "Waiting On"],
  ["progress", "Progress"], ["subject", "Subject"], ["parentId", "Parent"], ["position", "Position"], ["description", "Description"]];
function queueChangedFields(row, before) {
  if (!before) return [];
  return QUEUE_ROW_FIELDS.filter(([key]) => JSON.stringify(row[key] ?? "") !== JSON.stringify(before[key] ?? "")).map(([key, label]) => ({ key: key, label: label }));
}
// The timeline replays one item: its rows oldest first, the slider at the newest, and moved, the item as it stood at that row, what that row changed in bold.
function drawQueueTimeline(rows) {
  const box = $("queueTimelineBox"), slider = $("queueTimeline");
  if (!box || !rows.length) return;
  box.hidden = false;
  slider.max = String(rows.length - 1);
  slider.value = String(rows.length - 1);
  const show = () => {
    const at = Number(slider.value), row = rows[at], changed = queueChangedFields(row, rows[at - 1]).map(field => field.key);
    const value = key => key === "owner" ? queueOwnerName(row.owner) : row[key] === undefined || row[key] === null || row[key] === "" ? "none" : String(row[key]);
    $("queueTimelineAt").innerHTML = `<div><span class="when">${escapeText(`Change ${at + 1} of ${rows.length}: ${formatWhen(row.savedAt)}`)}</span> ${escapeText(queueWho(row.savedBy))}${at === 0 ? " added it" : ""}</div>`
      + QUEUE_ROW_FIELDS.filter(([key]) => key !== "description").map(([key, label]) => `<div class="${changed.includes(key) ? "changed" : ""}">${escapeText(label)}: ${escapeText(value(key))}</div>`).join("")
      + `<div class="${changed.includes("description") ? "changed" : ""}">Description${changed.includes("description") ? ", changed here" : ""}</div><div class="rules">${markdownHtml(row.description || "") || "none"}</div>`
      + (row.comment ? `<div class="comment-text">${escapeText(row.comment)}</div>` : "");
  };
  slider.oninput = show;
  show();
}

// Deleting an item drops it, keeping every row it has had; its comment says it was deleted, or why when a reason was typed.
const queueDeleteChange = (itemId, why) => ({ itemId: itemId, status: "Dropped", waitingOn: "", comment: "Dropped: " + (why || "deleted from its panel") });
// An item saved as Done or Dropped from another status leaves the pane and the list together, since the list shows what is still to do.
const queueClosing = (item, status) => (status === "Done" || status === "Dropped") && item.status !== status;
// A save from the pane keeps the pane as it is, so the next field is not redrawn under the cursor; a comment reopens it to show itself.
async function saveQueueItem(change, fromDetail, reopen, close) {
  const line = fromDetail ? $("queueDetailStatus") : $("queueStatus");
  line.textContent = "Saving";
  try {
    const answer = await callTool("set_queue_item", change);
    line.textContent = answer.saved ? "Saved " + formatClock(new Date()) : answer.message;
    if (answer.saved && close && queueOpen === change.itemId) { queueOpen = null; showQueueEmpty(); $("queueStatus").textContent = line.textContent; }
    await loadQueue();
    if (answer.saved && fromDetail && !close && (reopen || !change.itemId)) openQueueDetail(change.itemId || (answer.item && answer.item.itemId));
  } catch (error) {
    line.textContent = "set_queue_item failed: " + error.message;
  }
}

function showQueueFiltered() {
  const subject = $("queueSubjectFilter").value;
  // To Do is what is open, Pending what waits on something, Blockers what waits on the owner alone, Done what was finished or dropped, newest
  // first, so the emptied queue can be read back.
  const pool = queueState === "done" ? queueDone : queueAll.filter(item => item.status === ({ pending: "Waiting", blockers: "Blocked" }[queueState] || "Open"));
  const approved = $("queueApprovedFilter").value;
  // Time narrows to what changed in the last day, week or month, by when each item was last saved.
  const days = Number($("queueTimeFilter").value || 0);
  const since = days ? Date.now() - days * 86400000 : 0;
  const who = $("queueWhoFilter").value;
  queueItems = pool.filter(item => (!subject || queueSubjectOf(item) === subject) && (!since || new Date(item.savedAt).getTime() >= since)
    && (!approved || (approved === "yes") === !!item.approved) && (who === QUEUE_BOTH || (who === "Eve") === queueIsEve(item)));
  drawQueue();
}

// Active, the Queue's first tab: In Flight then What's Next, each under a large heading, in one list box with one details pane; an item in
// flight is not repeated under What's Next.
function drawActive(container) {
  container.innerHTML = `<div class="active-heading">In Flight</div><div id="activeInFlight"></div><div class="active-heading">What's Next</div><div id="activeNext"></div>`;
  const failed = (id, name) => error => { $(id).innerHTML = `<div class="note">${name} failed: ${escapeText(error.message)}</div>`; return []; };
  const inFlight = drawInFlight($("activeInFlight")).catch(failed("activeInFlight", "In Flight"));
  drawWhatsNext($("activeNext"), WHATS_NEXT_COUNT, inFlight).catch(failed("activeNext", "What's Next"));
}

// What's Next, on the Dashboard and on Active: the five items eve takes up next, in the order get_queue_items gives the hourly runs too,
// so each shows what will be built; each pressed opens the item. Items given as skip, those in flight, are left out and the next ones shown.
const WHATS_NEXT_COUNT = 5;
async function drawWhatsNext(element, count, skip) {
  count = count || WHATS_NEXT_COUNT;
  const [answer, skipped] = await Promise.all([callTool("get_queue_items", { next: count + (skip ? WHATS_NEXT_COUNT : 0) }), skip || []]);
  const next = (answer.items || []).filter(item => !skipped.includes(item.itemId)).slice(0, count);
  element.innerHTML = `<div class="queue-list">`
    + (next.length ? next.map(item => `<div class="queue-node">${queuePill(item)}</div>`).join("") : `<div class="note">Nothing open.</div>`) + `</div>`;
  element.querySelectorAll("[data-open]").forEach(pill => pill.onclick = () => {
    if (location.hash.startsWith("#queue")) { openQueueDetail(pill.dataset.open); return; }
    queueOpenAfterLoad = pill.dataset.open; location.hash = "#queue/todo";
  });
}

// In Flight, on the Dashboard and as the Queue's tab: what eve is at work on now, each item as get_queue_items gives it, a run's or a
// conversation's alike, and each scheduled pipeline running now as get_nightly gives it; each says how long it has run and, from how long such
// work took before, how long it has left. When nothing is, it says when each scheduled job runs next and what each worker will take up.
// It answers with the ids of the items it drew, so Active leaves them out of What's Next.
async function drawInFlight(element) {
  element.dataset.inFlight = "drawing";
  const [answer, nightly, jobs, next, pulls] = await Promise.all([callTool("get_queue_items", { inFlight: true }), callTool("get_nightly", {}).catch(() => ({ schedules: [] })),
    scheduledJobs().catch(() => []), callTool("get_queue_items", { next: WHATS_NEXT_COUNT }).catch(() => ({ items: [] })),
    callTool("get_logs", { range: "Last 7 Days", types: "test", search: PULL_REQUESTS_OPEN, offsetMinutes: -new Date().getTimezoneOffset() }).catch(() => ({ rows: [] }))]);
  const running = (nightly.schedules || []).filter(schedule => schedule.latest && ["InProgress", "Queued"].includes(schedule.latest.status));
  const lines = (answer.items || []).map(item => `<div class="queue-node">${queuePill(item, "", "", { inFlight: true })}</div>`)
    .concat(running.map(schedule => `<div class="queue-node"><span class="pill pill-full" title="${escapeText(schedule.purpose || "")}">`
      + queuePillText(schedule.pipeline, [escapeText(schedule.latest.status === "Queued" ? "Queued" : "Running"), inFlightTime(schedule.latest.start, null)]) + `</span></div>`))
    .concat(openPullRequests(pulls.rows || []).map(pull => `<div class="queue-node"><span class="pill pill-full" title="${escapeText(pull.check)}">`
      + queuePillText(`#${pull.number} ${pull.title}`, [escapeText(pull.check)]) + `</span></div>`));
  // A tab changed while the lists were read takes the mark away, so a late answer never draws over the tab now showing.
  if (!element.dataset.inFlight) return [];
  if (!lines.length) {
    const waiting = [...(next.items || [])];
    lines.push(...jobs.map(({ item, next: at }) => {
      const takes = /^hourly/i.test(item.title) ? waiting.shift() : null;
      return `<div class="queue-node"><span class="pill pill-full" title="${escapeText(item.description || "")}">`
        + queuePillText(item.title, [escapeText(at ? "Next " + formatClock(at) : item.recurrence), takes ? escapeText(takes.title) : ""]) + `</span></div>`;
    }));
  }
  element.innerHTML = `<div class="queue-list">${lines.join("") || `<div class="note">No scheduled jobs recorded</div>`}</div>`;
  element.querySelectorAll(".in-flight-time").forEach(badge => badge.textContent = inFlightTimeText(badge));
  element.querySelectorAll("[data-open]").forEach(pill => pill.onclick = () => {
    if (location.hash.startsWith("#queue")) { openQueueDetail(pill.dataset.open); return; }
    queueOpenAfterLoad = pill.dataset.open; location.hash = "#queue/todo";
  });
  return (answer.items || []).map(item => item.itemId);
}

// The pull requests open on GitHub, from the newest row GitHub's workflow wrote to Logs: "Pull requests open | #481 build and test passed: Title | …",
// each part its number and build and test before the first colon and its title after; eve-documentation/DECISIONS.md#decision-github-writes-its-open-pull-requests-to-logs
const PULL_REQUESTS_OPEN = "Pull requests open";
function openPullRequests(rows) {
  const newest = rows.find(row => (row.message || "").startsWith(PULL_REQUESTS_OPEN));
  if (!newest || !newest.message.startsWith(PULL_REQUESTS_OPEN + " | ")) return [];
  return newest.message.split(" | ").slice(1).map(part => {
    const match = /^#(\d+) ([^:]*): (.*)$/.exec(part);
    return match ? { number: match[1], check: match[2], title: match[3] } : null;
  }).filter(Boolean);
}
// How long a line has run, and how long it has left or that it runs past its usual time; the one ticker below keeps it current.
function inFlightTime(since, usualMinutes) {
  if (!since) return "";
  return `<span class="in-flight-time" data-since="${escapeText(since)}" data-usual="${usualMinutes ?? ""}" title="Time so far, and time left by how long such work took before"></span>`;
}
function inFlightTimeText(badge) {
  const minutes = Math.max(0, (Date.now() - new Date(badge.dataset.since).getTime()) / 60000);
  const clock = m => `${Math.floor(m / 60)}:${String(Math.floor(m % 60)).padStart(2, "0")}`;
  const usual = badge.dataset.usual === "" ? null : Number(badge.dataset.usual);
  badge.classList.toggle("late", usual !== null && minutes > usual);
  if (usual === null) return `Elapsed ${clock(minutes)}`;
  return minutes > usual ? `Elapsed ${clock(minutes)}, slow: usually ${clock(usual)}` : `Elapsed ${clock(minutes)}, left about ${clock(usual - minutes)}`;
}
// Every In Flight on the page ticks on the one Auto Refresh interval: each time badge each tick, and each list read again every third while it shows.
let inFlightTicks = 0;
function tickInFlight() {
  document.querySelectorAll(".in-flight-time").forEach(badge => badge.textContent = inFlightTimeText(badge));
  if (++inFlightTicks % 3 === 0) document.querySelectorAll("[data-in-flight]").forEach(element => { if (element.isConnected && element.offsetParent !== null) drawInFlight(element).catch(() => {}); });
}
setInterval(tickInFlight, AUTO_REFRESH_MILLISECONDS);

// The As Of slider replays the whole queue: its right end is now, each step back an hour, and released, the list reads as it stood then.
function queueAsOf() {
  const slider = $("queueAsOf"), back = Number(slider.max) - Number(slider.value);
  if (!back) return null;
  const moment = new Date(Date.now() - back * 3600000);
  moment.setMinutes(0, 0, 0);
  return moment;
}
function showQueueAsOf() {
  const moment = queueAsOf();
  $("queueAsOfText").textContent = moment ? "As of " + formatWhen(moment) : "Now";
}

async function loadQueue() {
  if (!queueOpen && !$("queueNew")) showQueueEmpty();
  $("queueStatus").textContent = "Reading get_queue_items";
  try {
    const moment = queueAsOf();
    const answer = await callTool("get_queue_items", moment ? { asOf: moment.toISOString() } : {});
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

// With a group chosen, the new item goes inside it, and the group opens to show it.
function addQueueItem(prefill) {
  const group = queueOpen && queueAll.some(item => item.parentId === queueOpen) ? queueAll.find(item => item.itemId === queueOpen) : null;
  queueOpen = null;
  drawQueue();
  showQueueDetail();
  const chosen = prefill ? prefill.subject : $("queueSubjectFilter").value;
  const field = (label, inner) => `<label class="detail-field"><span>${label}</span>${inner}</label>`;
  $("queueDetail").innerHTML = `<div class="detail-head" id="queueNew"><input id="queueTitle" class="detail-title" title="Title" value="${escapeText(prefill ? prefill.title : "")}"><button class="std small" id="queueDetailClose" title="Close without adding"><span class="mdl">&#xE711;</span></button></div>`
    + (group ? `<div class="dim">Inside ${escapeText(group.title)}</div>` : "")
    + `<input id="queueSubject" type="hidden" value="${escapeText(chosen && chosen !== NO_SUBJECT ? chosen : "")}">`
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
    const change = { title: title, subject: subject, owner: $("queueOwner").value, due: $("queueDue").value, description: $("queueDescription").value, priority: last + 1 };
    if (group) { change.parentId = group.itemId; toggleQueueExpanded(group.itemId, true); }
    saveQueueItem(change, true);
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
  // Active leads the Queue's tabs; a browser that kept its own tab order before Active was made has it dropped once.
  let activeLed = false;
  try { activeLed = localStorage.getItem("maas.nav.activeFirst") === "1"; localStorage.setItem("maas.nav.activeFirst", "1"); } catch (error) { activeLed = true; }
  if (!activeLed && arrangement.children && arrangement.children.queue) { delete arrangement.children.queue; saveNavArrangement(arrangement); }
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
  // A group is open when pressed open or when a page with tabs inside it is.
  const sectionOpen = section => navOpen === "group:" + section.name || section.items.some(id => navOpen === "page:" + id);
  $("nav").innerHTML = `<a href="#dashboard" class="top pinned${current.id === "dashboard" ? " current" : ""}">${escapeText(navName(arrangement, "dashboard"))}</a>`
    + arrangement.sections.map((section, index) =>
      (section.name ? `<div class="nav-box${sectionOpen(section) ? " open" : ""}" data-box="${index}"><div class="group" data-section="${index}" data-open="group:${escapeText(section.name)}"><span class="grip" draggable="true" title="Drag to move">⋮⋮</span><span class="group-name" title="Double-press to rename">${escapeText(section.name)}</span><span class="chevron">${sectionOpen(section) ? "&#xE70E;" : "&#xE70D;"}</span></div>` : "")
      + `<div class="nav-section" data-section="${index}"${section.name && !sectionOpen(section) ? " hidden" : ""}>${section.items.map(id => item(id, section.name === "")).join("")}</div>`
      + (section.name ? `</div>` : "")).join("")
    + `<div class="nav-tools"><button class="link" id="navAddGroup">+ Group</button><button class="link" id="navReset">Reset</button></div>`
    + `<img class="nav-mark" src="${EVE_MARK_WHITE}" alt="Eve"><div class="motto">best response at minimum cost</div><div id="navUpdated">${escapeText((document.querySelector(".page:not([hidden]) [data-updated]") || {}).textContent || "")}</div>`;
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
  // A page with tabs inside a group, pressed shut, leaves its group open around it.
  const groupOf = key => { const section = arrangement.sections.find(each => each.name && each.items.some(id => key === "page:" + id)); return section ? "group:" + section.name : ""; };
  const toggle = key => { navOpen = navOpen === key ? groupOf(key) : key; drawNav(current); };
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
  // In Flight and What's Next are one tab, Active, so saved links to either still land on it.
  if (["#queue/inflight", "#queue/next"].includes(location.hash)) history.replaceState(null, "", "#queue/active");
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


// The Filter Primitive: every filter on the web, a name beside its control, choose one of a list or search; each narrows as it changes and
// shows what it is set to. A choice is a value or [value, words]; the page's slots are filled from FILTERS before anything is wired.
function filterPrimitive(spec) {
  const id = spec.id ? ` id="${escapeText(spec.id)}"` : "";
  const title = spec.title ? ` title="${escapeText(spec.title)}"` : "";
  const place = spec.atRight ? " at-right" : "";
  if (spec.kind === "search")
    return `<label class="filter${place}"${title}><span>${escapeText(spec.label || "Search")}</span><input${id} class="filter-control" value="${escapeText(spec.value || "")}"></label>`;
  const options = (spec.choices || []).map(choice => { const [value, words] = Array.isArray(choice) ? choice : [choice, choice];
    return `<option value="${escapeText(value)}"${value === spec.value ? " selected" : ""}>${escapeText(words)}</option>`; }).join("");
  return `<label class="filter${place}"${title}><span>${escapeText(spec.label)}</span><select${id} class="filter-control">${options}</select></label>`;
}
const FILTERS = {
  queueSort: { label: "Sort", kind: "choose", choices: [["", "Position"], ["priority", "Priority"], ["due", "Due Date"], ["changed", "Last Changed"]] },
  queueTimeFilter: { label: "Time", kind: "choose", choices: [["", "all"], ["1", "today"], ["7", "last 7 days"], ["30", "last 30 days"]] },
  queueSubjectFilter: { label: "Subject", kind: "choose" },
  queueWhoFilter: { label: "Who", kind: "choose" },
  queueApprovedFilter: { label: "Approved", kind: "choose", choices: [["", "all"], ["yes", "approved"], ["no", "not approved"]] },
  lexiconChoice: { label: "Lexicon", kind: "choose" },
  wordsSearch: { kind: "search", atRight: true, title: "Every word holding what you typed, in the lexicons chosen" },
  questionsFlavor: { label: "Flavor", kind: "choose" },
  questionsSearch: { kind: "search" },
  turnSearch: { kind: "search", atRight: true },
  range: { label: "Range", kind: "choose", value: "MonthToDate", choices: [["MonthToDate", "Month-to-Date (MTD)"], ["Last30Days", "Last 30 Days"], ["Last7Days", "Last 7 Days"], ["Last2Days", "Last 2 Days"]] }
};
document.querySelectorAll("[data-filter]").forEach(slot => { slot.outerHTML = filterPrimitive(Object.assign({ id: slot.dataset.filter }, FILTERS[slot.dataset.filter])); });

window.addEventListener("hashchange", () => { if (token()) openPage(); });

$("acting").onclick = () => { if (!token()) return; $("actingMe").textContent = tokenClaims().email || "Me"; $("actingMenu").hidden = !$("actingMenu").hidden; };
const chooseActing = eve => {
  sessionStorage.setItem("maas.actingEve", eve ? "1" : "0");
  $("actingMenu").hidden = true;
  $("acting").textContent = actingAs();
  if ($("queueWhoFilter").options.length) $("queueWhoFilter").value = eve ? "Eve" : "me";
  if (location.hash.startsWith("#queue")) { queueOpen = null; showQueueEmpty(); showQueueFiltered(); }
};
$("actingMe").onclick = () => chooseActing(false);
$("actingEve").onclick = () => chooseActing(true);
$("person").onclick = () => { if (token()) $("personMenu").hidden = !$("personMenu").hidden; else signIn(); };
$("signOut").onclick = signOut;
function keepSlider(id, apply) {
  $(id).oninput = () => { const step = apply($(id).value); try { localStorage.setItem("eve." + id, step); } catch (error) { /* the setting lasts the visit */ } };
  try { apply(localStorage.getItem("eve." + id) || "0"); } catch (error) { apply("0"); }
}
keepSlider("magnification", applyMagnification);
document.querySelectorAll("#spacingSteps button").forEach(button => button.onclick = () => { const step = applySpacing(button.dataset.step); try { localStorage.setItem("eve.spacing", step); } catch (error) { /* the setting lasts the visit */ } });
try { applySpacing(localStorage.getItem("eve.spacing") || "0"); } catch (error) { applySpacing("0"); }
document.querySelectorAll("#colourSteps button").forEach(button => button.onclick = () => {
  const kept = applyColours(button.dataset.colours);
  try { localStorage.setItem("eve.colours", kept); } catch (error) { /* the setting lasts the visit */ }
  if (location.hash.startsWith("#interface/colour")) openInterfaceTab("colour");
  else if (token()) openPage();
});
try { applyColours(localStorage.getItem("eve.colours")); } catch (error) { applyColours("dark"); }
// Charts draw on canvases, which do not follow a style, so the page is drawn again once the Zoom slider is let go.
$("magnification").onchange = () => { if (token()) openPage(); };
$("refresh").onclick = loadCost;
$("range").onchange = loadCost;
$("logsRefresh").onclick = refreshLogs;
document.querySelectorAll("#logsViews button").forEach(button => button.onclick = () => setLogsView(button.dataset.view));
$("dashboardAdd").onclick = () => { $("widgetPicker").hidden = !$("widgetPicker").hidden; if (!$("widgetPicker").hidden) drawWidgetPicker(); };
// Every popover, each with the button that opens it, closes on Escape, on a press outside both and on a page change, so none stays open on its own;
// the press is read on pointerdown, before the click that may open another, such as a row opening its Sources.
const POPOVERS = [["personMenu", "person"], ["actingMenu", "acting"], ["chunkSourcesPopover", null], ["whyPopover", null], ["whatsNewPopover", "buildLink"], ["widgetPicker", "dashboardAdd"]];
const closePopovers = keep => POPOVERS.forEach(([id, opener]) => { if (!keep || !keep(id, opener)) $(id).hidden = true; });
document.addEventListener("pointerdown", event => closePopovers((id, opener) => $(id).contains(event.target) || (opener && $(opener).contains(event.target))));
document.addEventListener("keydown", event => { if (event.key === "Escape") closePopovers(); });
window.addEventListener("hashchange", () => closePopovers());
$("logsCopy").onclick = () => copyLogs(false);
$("diagramReload").onclick = () => loadDiagram();
$("rulesReload").onclick = () => loadRules();
$("activityRefresh").onclick = () => loadActivity();
$("documentationSearch").oninput = () => drawDocumentation();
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
$("chunksNewer").onclick = () => { if (chunksPage > 0) { chunksPage--; loadChunks(); } };
$("chunksOlder").onclick = () => { if (chunksMore) { chunksPage++; loadChunks(); } };
$("cacheNewer").onclick = () => { if (cachePage > 0) { cachePage--; loadCache(); } };
$("cacheOlder").onclick = () => { if (cacheMore) { cachePage++; loadCache(); } };
$("cacheCheck").onclick = checkCache;
$("triageRun").onclick = triageErrors;
$("cacheCheckText").onkeydown = event => { if (event.key === "Enter") checkCache(); };
$("evaluationsRefresh").onclick = loadEvaluations;
wireTabs("benchmarkTabs", openBenchmarkTab);
wireTabs("evaluationTabs", openEvaluationTab);
$("evaluationsNew").onclick = () => newEvaluation();
$("purgeRun").onclick = runPurge;
$("purgeWhose").onchange = drawPurge;
$("benchmarksRefresh").onclick = () => { benchmarkList = []; loadBenchmarks(); };
$("sourcesRefresh").onclick = loadSources;
document.querySelectorAll("[data-sources]").forEach(button => button.onclick = () => { location.hash = "#sources/" + button.dataset.sources; });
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
wireTabs("configureTabs", openConfigureTab);
$("addInstruction").onclick = () => { const text = $("newInstruction").value.trim(); if (!text) return; $("newInstruction").value = ""; saveInstruction({ text: text, for: $("newInstructionFor").value }); };
$("newInstruction").onkeydown = event => { if (event.key === "Enter") $("addInstruction").click(); };
$("packingSave").onclick = saveEnrichSettings;
wireTabs("metadataTabs", openMetadataTab);
wireTabs("interfaceTabs", tab => { location.hash = "#interface/" + tab; });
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
wireTabs("costTabs", openCostTab);
$("queueSubjectFilter").onchange = showQueueFiltered;
$("queueTimeFilter").onchange = showQueueFiltered;
$("queueWhoFilter").onchange = showQueueFiltered;
$("queueApprovedFilter").onchange = showQueueFiltered;
$("queueSort").onchange = showQueueFiltered;
$("queueSplitter").onmousedown = dragQueueSplitter;
$("queueAdd").onclick = () => addQueueItem();
$("queueRefresh").onclick = () => loadQueue();
$("queueAsOf").oninput = showQueueAsOf;
$("queueAsOf").onchange = () => { showQueueAsOf(); loadQueue(); };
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
