using System;
using System.Collections.Generic;
using System.Linq;
using System.Security;
using System.Threading.Tasks;

namespace maas.Deploy;

// The web interface, version zero: one page the gateway serves itself under the prefix alone, so it shares an origin with the gateway's sign-in
// and Eve MCP and needs no host, no CORS and no new resource. It signs in through the gateway's own OAuth, as Claude's connector does, and
// reads eve through her MCP tools alone, get_cost first. decision-a-web-interface-reads-eve-through-mcp-alone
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
        => ServedFiles(context, build, whatsNew)[^1].Policy;

    // One file the gateway serves from an operation and a policy of its own, so each has the whole of a policy's limit to itself.
    public sealed record ServedFile(string Name, string ContentType, string Address, string Body)
    {
        public string Policy => "<policies><inbound><base /><return-response><set-status code=\"200\" reason=\"OK\" />"
            + $"<set-header name=\"Content-Type\" exists-action=\"override\"><value>{ContentType}; charset=utf-8</value></set-header>"
            + "<set-header name=\"Cache-Control\" exists-action=\"override\"><value>no-store</value></set-header>"
            // No other site may draw the page inside its own, where it could lay something over a Yes.
            + "<set-header name=\"Content-Security-Policy\" exists-action=\"override\"><value>frame-ancestors 'none'</value></set-header>"
            + "<set-body>" + EscapeElementText(Body) + "</set-body>"
            + "</return-response></inbound><backend><base /></backend><outbound><base /></outbound><on-error><base /></on-error></policies>";
    }

    // Every file of the page in the order it is published, the page last, so nothing it names is missing when it arrives.
    public static IReadOnlyList<ServedFile> ServedFiles(DeployContext context, string build = "", IReadOnlyList<WhatsNewRelease>? whatsNew = null)
        => InFiles(Page(EveOAuth.Issuer(context), DeployApiManagementMcpServer.Endpoint(context), Url(context), build, whatsNew,
            Environment.GetEnvironmentVariable("GITHUB_REPOSITORY") ?? string.Empty), Url(context));

    // The whole page cut into the files it is served as: each style and script written with a data-file name becomes a file of that name, and the page
    // names it by its address and its content's hash. decision-the-web-interface-is-served-as-several-files
    public static IReadOnlyList<ServedFile> InFiles(string page, string home)
    {
        var files = new List<ServedFile>();
        string rest = NamedFile.Replace(WithoutComments(page), match =>
        {
            bool style = match.Groups["element"].Value == "style";
            string body = match.Groups["body"].Value.Trim();
            string address = match.Groups["name"].Value + (style ? ".css" : ".js");
            files.Add(new ServedFile(match.Groups["name"].Value, style ? "text/css" : "text/javascript", address, body));
            string url = $"{home}{address}?content={ContentHash(body)}";
            return style ? $"<link rel=\"stylesheet\" href=\"{url}\">" : $"<script src=\"{url}\"></script>";
        });
        files.Add(new ServedFile("page", "text/html", string.Empty, rest.Trim()));
        return files;
    }

    private static readonly System.Text.RegularExpressions.Regex NamedFile = new(
        "^<(?<element>style|script) data-file=\"(?<name>[a-z-]+)\">\n(?<body>.*?)^</\\k<element>>$",
        System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.Singleline);

    public static string ContentHash(string body)
        => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(body.Trim()))).ToLowerInvariant()[..16];

    // The files a served page names, each with the hash of the content it was published with.
    public static IReadOnlyList<(string Url, string Hash)> FilesNamedBy(string page, string home)
        => [.. System.Text.RegularExpressions.Regex.Matches(page, "\"(" + System.Text.RegularExpressions.Regex.Escape(home) + "[a-z-]+\\.(?:css|js)\\?content=([0-9a-f]{16}))\"")
            .Select(match => (match.Groups[1].Value, match.Groups[2].Value))];

    // What is wrong with the page as served, none when it names its files and each answers with the content it was published with; asked again for a
    // while, since the gateway takes some seconds to serve what was just published.
    public static async Task<IReadOnlyList<string>> FileProblemsAsync(string home, Func<string, Task<string>> read, TimeSpan wait, int tries = 6)
    {
        for (int attempt = 1; ; attempt++)
        {
            var problems = new List<string>();
            string asked = "the web interface page";
            try
            {
                var files = FilesNamedBy(await read(home), home);
                if (files.Count == 0)
                    problems.Add("the web interface page names no file of its own");
                foreach (var (url, hash) in files)
                {
                    asked = url;
                    if (ContentHash(await read(url)) != hash)
                        problems.Add($"{url} is not the content the page was published with");
                }
            }
            catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException)
            {
                problems.Add($"{asked} could not be read: {ex.Message}");
            }

            if (problems.Count == 0 || attempt >= tries)
                return problems;
            await Task.Delay(wait);
        }
    }

    // What API Management refuses a policy past, the whole document as sent. `platform-api-management-refuses-a-policy-past-512-kib`
    public const int MaxPolicyBytes = 512 * 1024;

    // The page as sent: its script's comment lines are for whoever reads this file, and with Windows' line ends they took some 40 KB of the limit.
    public static string WithoutComments(string page)
        => string.Join('\n', page.ReplaceLineEndings("\n").Split('\n').Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));

    // Only what an element's text must have escaped: a quote needs none there, and SecurityElement.Escape's entities for them took 50 KB of the limit.
    public static string EscapeElementText(string text)
        => text.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal);

    // The releases as JSON the page reads, every @ written as its escape so no subject can read to the gateway as an expression.
    public static string WhatsNewJson(IReadOnlyList<WhatsNewRelease>? releases)
        => System.Text.Json.JsonSerializer.Serialize((releases ?? []).Select(release => new { heading = release.Heading, when = release.When, at = release.At, build = release.Build, changes = release.Changes, notes = release.Notes.Select(note => new { title = note.Title, maker = note.Maker, about = note.About, sentence = note.Sentence }) }))
            .Replace("@", "\\u0040", StringComparison.Ordinal);

    // A file the page runs from another company's site, with the hash of the copy checked, so a browser refuses any other bytes.
    // decision-borrowed-code-is-refused-unless-it-is-the-copy-checked
    public sealed record BorrowedFile(string Url, string Integrity)
    {
        public string Tag() => Url.EndsWith(".css", StringComparison.Ordinal)
            ? $"<link rel=\"stylesheet\" href=\"{Url}\" integrity=\"{Integrity}\" crossorigin=\"anonymous\">"
            : $"<script src=\"{Url}\" integrity=\"{Integrity}\" crossorigin=\"anonymous\"></script>";
    }

    // Each hash is of the file in the npm package of that version, which is what the site serves; a new version takes a new hash.
    private static readonly BorrowedFile GridstackStyle = new("https://cdn.jsdelivr.net/npm/gridstack@14.1.1/dist/gridstack.min.css", "sha384-XCzaytXkt/Mt4Vx1txhYI7wJGYtKckKTERRsWTwoAjEbMHnPP/hGxaIbv24wfHYD");
    private static readonly BorrowedFile Chart = new("https://cdn.jsdelivr.net/npm/chart.js@4.6.3/dist/chart.umd.min.js", "sha384-15+MaZPOQzB6LgzespevqKOM2SRE6r5627BhWsFOtm0OQQS0adbw35Gsmt3mxPVE");
    private static readonly BorrowedFile Gridstack = new("https://cdn.jsdelivr.net/npm/gridstack@14.1.1/dist/gridstack-all.js", "sha384-b5ZTKQ+d8wehuAdvX54hErNU1RoQ2eQ2MALVaAZBlbmOQqR4B0gplrn+oyMlFCiv");
    private static readonly BorrowedFile Grid = new("https://cdn.jsdelivr.net/npm/ag-grid-community@37.0.0/dist/ag-grid-community.min.js", "sha384-TjFdlgSLlNVisE8KLNnNeIkU4s6NcX9nGanDc9DiK6RiB7nnbl539ueTtVDtr8QZ");
    private static readonly BorrowedFile Three = new("https://cdn.jsdelivr.net/npm/three@0.159.0/build/three.min.js", "sha384-Lwojr+0fOVR25P8bdL6E0T2dv0q0ZT4Yy2Ia1dGOz6b5jLSzWZkdqlw0cKTQYKzT");
    private static readonly BorrowedFile ForceGraph = new("https://cdn.jsdelivr.net/npm/3d-force-graph@1.73.4/dist/3d-force-graph.min.js", "sha384-GNPicn8pBA2/PGSyPTpxIlPurgLUYcNYJ2zskIq782dE9+gp5E32WSyuxZqA7J+u");

    public static IReadOnlyList<BorrowedFile> BorrowedFiles { get; } = [GridstackStyle, Chart, Gridstack, Grid, Three, ForceGraph];

    // The hash a browser compares with a file's own.
    public static string IntegrityOf(byte[] content) => "sha384-" + Convert.ToBase64String(System.Security.Cryptography.SHA384.HashData(content));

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
            + "window.addEventListener(\"message\", function (event) { if (event.source === window.parent && !event.data.magnification) handler({ data: event.data }); }); }, "
            + "postMessage: function (message) { window.parent.postMessage({ graph: message }, \"*\"); } }; "
            // Sealed off from the page around it, so the Zoom slider's setting comes as a message too.
            + "window.addEventListener(\"message\", function (event) { if (event.source === window.parent && event.data.magnification) "
            + "document.documentElement.style.setProperty(\"--magnification\", event.data.magnification); });</script>";
        string page = System.Text.RegularExpressions.Regex.Replace(Resource("index.html"), "<meta http-equiv=\"Content-Security-Policy\"[^>]*>", string.Empty);
        return page
            .Replace("<script src=\"render-errors.js\"></script>", channel + "<script>" + Resource("render-errors.js") + "</script>", StringComparison.Ordinal)
            .Replace("<script src=\"vendor/three.min.js\"></script>", Three.Tag(), StringComparison.Ordinal)
            .Replace("<script src=\"vendor/3d-force-graph.min.js\"></script>", ForceGraph.Tag(), StringComparison.Ordinal)
            .Replace("<script src=\"graph.js\"></script>", "<script>" + Resource("graph.js") + "</script>", StringComparison.Ordinal);
    }

    // The Diagrams page's frame: the diagrams.net viewer has no version to hold it to, so it runs sealed off from the page and its sign-in,
    // given each drawing and its colours by message. decision-borrowed-code-is-refused-unless-it-is-the-copy-checked
    public const string DiagramPage = """
<!DOCTYPE html>
<html><head><meta charset="utf-8"><style>
  html, body { margin: 0; }
  .mxgraph { width: 100%; max-width: 100%; }
  /* In Dark the drawing's light boxes and black ink are turned dark and light, keeping each role's hue, since the file is drawn for a white page. */
  .dark .mxgraph svg { filter: invert(1) hue-rotate(180deg); }
  /* Turned about, the lines' near black is grey, so in Dark they are drawn in black and come out white. */
  .dark .mxgraph svg path[stroke="#333333"] { stroke: #000 !important; } .dark .mxgraph svg path[fill="#333333"] { fill: #000 !important; }
</style></head><body><div id="drawing"></div>
<script>
window.addEventListener("message", event => {
  if (event.source !== window.parent) return;
  if (event.data.background) { document.documentElement.style.background = event.data.background; document.documentElement.classList.toggle("dark", event.data.dark); }
  if (!event.data.drawing) return;
  const holder = document.createElement("div");
  holder.className = "mxgraph";
  holder.setAttribute("data-mxgraph", JSON.stringify({ xml: event.data.drawing, toolbar: "zoom layers", nav: true, resize: false, "auto-fit": true, lightbox: false, "toolbar-nohide": true }));
  document.getElementById("drawing").replaceChildren(holder);
  window.GraphViewer.processElements();
});
window.addEventListener("keydown", event => { if (event.key === "Escape") window.parent.postMessage({ diagramEscape: true }, "*"); });
</script>
<script src="https://viewer.diagrams.net/js/viewer-static.min.js"></script>
<script>window.parent.postMessage({ diagramViewer: window.GraphViewer ? "ready" : "missing" }, "*");</script>
</body></html>
""";

    public static string GraphPageJson() => FramePageJson(GraphPage());

    // Written into the page's script, so a closing tag inside it is broken up and every @ is its escape, as What's New's are.
    public static string FramePageJson(string page)
        => System.Text.Json.JsonSerializer.Serialize(page).Replace("</", "<\\/", StringComparison.Ordinal).Replace("@", "\\u0040", StringComparison.Ordinal);

    // The repository whose diagram the Diagrams page draws, as GitHub's deploy names it; empty when deployed from elsewhere, and the page says so.
    // decision-the-diagram-is-read-from-github-not-packaged
    public static string DiagramUrl(string repository)
        => repository.Length == 0 ? string.Empty : $"https://raw.githubusercontent.com/{repository}/main/eve-documentation/eveDiagram.drawio";

    // Where the Documentation page reads the repository's Markdown, CLAUDE.md, the records and every README, as committed on main, so nothing
    // of it is packaged. decision-the-diagram-is-read-from-github-not-packaged
    public static string DocumentationUrl(string repository)
        => repository.Length == 0 ? string.Empty : $"https://raw.githubusercontent.com/{repository}/main/";

    public static string Page(string oauth, string mcp, string home, string build = "", IReadOnlyList<WhatsNewRelease>? whatsNew = null, string repository = "")
    {
        string page = Template.Replace("__OAUTH__", oauth, StringComparison.Ordinal)
            .Replace("__MCP__", mcp, StringComparison.Ordinal)
            .Replace("__HOME__", home, StringComparison.Ordinal)
            .Replace("__BUILD__", build, StringComparison.Ordinal)
            .Replace("__WHATSNEW__", WhatsNewJson(whatsNew), StringComparison.Ordinal)
            .Replace("__EVEICON__", maas.Data.EveIcon.Picture, StringComparison.Ordinal)
            .Replace("__SUBJECTICONS__", SubjectIcons.Json(), StringComparison.Ordinal)
            .Replace("__GRAPHPAGE__", GraphPageJson(), StringComparison.Ordinal)
            .Replace("__DIAGRAMPAGE__", FramePageJson(DiagramPage), StringComparison.Ordinal)
            .Replace("__BORROWED__", string.Join("\n", new[] { GridstackStyle, Chart, Gridstack, Grid }.Select(file => file.Tag())), StringComparison.Ordinal)
            .Replace("__DIAGRAM__", DiagramUrl(repository), StringComparison.Ordinal)
            .Replace("__DOCUMENTATION__", DocumentationUrl(repository), StringComparison.Ordinal)
            .Replace("__FONTSIZES__", FontScale.CssSizes(), StringComparison.Ordinal)
            .Replace("__TIERMETALS__", maas.Data.TierMetals.Css, StringComparison.Ordinal)
            .Replace("__SUBJECTICONS__", SubjectIcons.Json(), StringComparison.Ordinal)
            .Replace("__MAGNIFICATIONS__", FontScale.MagnificationsJson(), StringComparison.Ordinal)
            .Replace("__STORAGELAYOUT__", StorageLayout.Json(), StringComparison.Ordinal)
            .Replace("__QUEUEAGENT__", maas.Data.QueueTable.AgentPattern, StringComparison.Ordinal)
            .Replace("__MANAGERNAME__", maas.Data.AgentNames.ManagerPattern, StringComparison.Ordinal)
            .Replace("__FORTHEM__", maas.Data.AgentNames.ForThemPattern, StringComparison.Ordinal)
            .Replace("__CHANGEMAKER__", ChangeNote.MakerPattern, StringComparison.Ordinal);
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
<link rel="icon" type="image/png" href="__EVEICON__">
<style data-file="style">
  /* The web interface's standard look: every page builds from these classes, and every chart draws through chartPrimitive,
     so a new page or chart takes this look without styling of its own. */
  /* Colours are four roles, Background, Surface, Foreground and Selected; the Dark or Light keys at the page's foot pick, which turns
     Surface and Foreground and the ink on each together, Background staying dark blue behind the frame, and every page draws from the roles rather than naming a colour itself. */
  :root { --background: #0f1b2d; --surface: #1a2a42; --field: #223551; --tint: #1f3049; --chosen: #2c4468; --surface-ink: #e8eef6; --surface-quiet: #9fb3cc; --response-ink: #8fe0b0; --mark-good: #8fe0b0; --mark-late: #f2c063; --mark-bad: #ffa9a0; color-scheme: dark; --link: #8fbfff; --code-ink: #e0a060; --selected: #23446e; --button: #2f6fb3;
          --ground: var(--background);
          --panel: var(--surface); --accent: var(--selected); --control-line: #3d5578; --panel-ink: var(--surface-ink); --panel-quiet: var(--surface-quiet); --panel-line: #2c4062; --control-ink: var(--surface-ink); --header: 56px;
          /* Every font is one of five sizes, each a multiple of the Zoom slider's setting, so one slider resizes every page. */
          --magnification: 1; __FONTSIZES__
          /* Each thing on a page takes its role's size and never names one of the five itself, so a role is resized in one place. */
          --font-page-heading: var(--font-extra-large); --font-panel-heading: var(--font-large); --font-body: var(--font-medium); --font-label: var(--font-small);
          --font-navigation-heading: var(--font-medium); --font-caption: var(--font-extra-small); --font-fine-print: var(--font-extra-extra-small); --font-pill: var(--font-small); --font-pill-inside-pill: var(--font-extra-small); --font-key: var(--font-extra-small);
          --font-control: var(--font-small); --font-compact-control: var(--font-small); --font-table: var(--font-medium); --font-code: var(--font-medium);
          /* The three tiers of memory are the metals they are named for, in Dark and Light alike. */
          __TIERMETALS__
          /* A kind's badge is a shade deeper than any pill's fill, so it shows on every one: decision-a-pill-inside-a-pill-is-light-with-a-black-line */
          --kind-blue: #a9c8ee; --kind-green: #a8d8a8; --kind-lavender: #d2b4ea; --kind-yellow: #f7da7c; --kind-peach: #f6bd9c; --kind-pink: #f2aec6; --kind-teal: #97d9d2; --kind-orange: #ffb45c;
          /* Packed Prompt's parts, each a pale fill by what it is, its legend's dots and its pills alike. */
          --packed-instruction: #dbe8f7; --packed-chunk: #dcefdc; --packed-conversation: #ece0f5; --packed-prompt: #fdf3d0;
          /* A pill inside a pill is near white with near black words and a black hairline, so it stands out from any parent in either theme. */
          --sub-pill: #f6f8fa; --sub-pill-line: .5px solid #000; --lift: rgba(255, 255, 255, .12);
          /* Every rounded corner, pill, box and button alike, is this one radius, so they go from square to round together. */
          --corner-radius: 6px; --footer: 28px;
          /* A badge inside a pill sits this far from the pill's top, bottom and right edge alike, on every pill. */
          --pill-inset: 3px; --drop-mark: #2f6fb4; --slider-track: #8296b0; --slider-knob: #4d8fd6;
          /* Every box, control and pill on a panel is outlined by this one thin line in the Foreground colour, so outlines change together. */
          --foreground: #c8d6e8; --outline-weight: .5px; --outline: var(--outline-weight) solid var(--foreground); --alternate: var(--tint);
          /* Every gap between elements is one of three, small the default, each a multiple of Spacing: Tight 0.75, Normal 1, Roomy 1.25. */
          --spacing: 1; --gap-small: calc(4px * var(--spacing)); --gap-medium: calc(8px * var(--spacing)); --gap-large: calc(16px * var(--spacing)); }
  /* The frame, the header, the side bar, the foot and the words before signing in, is dark blue in Dark and Light alike; it holds these inks itself, so Light changes the pages alone. */
  :root, body > header, #nav, .side-bar.sample, footer.page-foot, #signedOut { --ink-strong: #fff; --nav-line: rgba(255, 255, 255, .22); --nav-line-open: rgba(255, 255, 255, .45); --nav-line-edit: rgba(255, 255, 255, .35); --ink: #e8eef6; --ink-quiet: #9fb3cc; --ink-soft: #b8c8dc; --raised: #162741; --line: #23344d; }
  body > header, #nav, .side-bar.sample, footer.page-foot, #signedOut { color: var(--ink); color-scheme: dark; }
  :root[data-colours="light"] { --ink-strong: #000; --ink: #1b2738; --ink-quiet: #5b6b80; --ink-soft: #3a5878; --raised: #dde5ef; --line: #c8d3e0;
          --nav-line: rgba(0, 0, 0, .2); --nav-line-open: rgba(0, 0, 0, .4); --nav-line-edit: rgba(0, 0, 0, .35);
          --surface: #fff; --field: #fff; --tint: #f1f3f6; --chosen: #e7ecf3; --surface-ink: #1b2738; --surface-quiet: #5b6b80; --response-ink: #0e6b3f; --mark-good: #1e6b2e; --mark-late: #8a5a00; --mark-bad: #b42318; color-scheme: light; --link: #0f4c93; --code-ink: #8a4b00;
          --control-line: #c3c9d1; --panel-line: #e3e8ef; --foreground: #000; --lift: rgba(0, 0, 0, .08); }
  html, body { height: 100%; }
  /* hidden always hides, whatever display a class gives, so one tab's boxes never show on another. */
  [hidden] { display: none !important; }
  body { margin: 0; font-family: "Segoe UI", system-ui, sans-serif; background: var(--ground); color: var(--ink); overflow: hidden; }
  /* The build under eve and the signed-in name share one bottom line. */
  header { height: var(--header); box-sizing: border-box; display: flex; align-items: flex-end; justify-content: space-between; padding: 0 var(--gap-large) var(--gap-small); border-bottom: 1px solid var(--line); }
  header h1 { margin: 0; font-family: "Segoe Script", "Segoe UI", cursive; font-weight: 400; font-size: var(--font-page-heading); line-height: 1; }
  header .name { display: flex; align-items: center; gap: var(--gap-small); }
  /* One tight line, as Azure's portal: the name at the left, the build under it; at the right who is signed in, pressed for Sign Out. */
  main { height: calc(100% - var(--header) - var(--footer)); box-sizing: border-box; padding: var(--gap-large) var(--gap-large); }
  .corner { display: flex; align-items: flex-end; gap: var(--gap-large); font-size: var(--font-label); color: var(--ink-quiet); }
  .corner .who { display: flex; flex-direction: column; align-items: flex-end; line-height: 1.2; }
  #person { font-size: var(--font-control); color: var(--ink-strong); }
  /* The page's foot holds Dark or Light and Zoom at its centre, out of the way of who is signed in. */
  footer.page-foot { height: var(--footer); box-sizing: border-box; display: flex; align-items: center; justify-content: center; gap: var(--gap-large); border-top: 1px solid var(--line); }
  footer.page-foot label.slider > span:first-child { color: var(--ink-quiet); font-size: var(--font-caption); }
  /* Dark or Light is one switch: one line around both halves, each half its own theme's look whichever is on, and the one on in bold. */
  #colourSteps { box-sizing: border-box; height: 18px; border: 1px solid var(--slider-track); border-radius: var(--corner-radius); overflow: hidden; }
  #colourSteps button { justify-content: center; min-width: 40px; height: 100%; padding: 0 var(--gap-small); border: 0; border-radius: 0; font-size: var(--font-caption); line-height: 1; font-weight: 400; }
  #colourSteps button[data-colours=dark] { background: #0f1b2d; color: #e8eef6; } #colourSteps button[data-colours=light] { background: #fff; color: #0f1720; } #colourSteps button.down { font-weight: 700; }
  .popover.menu { width: auto; padding: var(--gap-medium) var(--gap-large); }
  .popover.menu .dim { color: var(--panel-quiet); font-size: var(--font-control); } button.quiet[data-typed] { font: inherit; font-weight: 700; color: inherit; }
  .popover.menu button.quiet { color: var(--panel-ink); font-size: var(--font-control); }
  /* The side bar: a navigation group holds navigation items, each a page; what is beneath an item is a tab on its page. */
  .shell { display: grid; grid-template-columns: max-content 1fr; gap: var(--gap-large); height: 100%; }
  /* As narrow as its words, so a page has the rest of the width. */
  #nav { white-space: nowrap; padding: 0 var(--gap-medium); display: flex; flex-direction: column; min-height: 100%; box-sizing: border-box; }
  /* A side bar taller than the window scrolls rather than squeezing its boxes into one another. */
  #nav > * { flex-shrink: 0; }
  header .left { display: flex; align-items: flex-end; gap: var(--gap-medium); }
  header .brand { display: flex; flex-direction: column; line-height: 1.15; }
  header .brand .name { display: flex; align-items: baseline; gap: var(--gap-medium); }
  header .brand div.build { font-size: var(--font-caption); line-height: 1.2; color: var(--ink-quiet); } #headerUpdated { white-space: pre-wrap; }
  #buildLink { font-size: var(--font-caption); line-height: 1.2; color: var(--ink-quiet); }
  /* A navigation group is the size of the items it holds and in capitals, so a child never reads bigger than its parent. Every line is its icon, its words and
     a chevron where it opens, and within a level the icons stand in one column and the words in the next. */
  .side-bar { user-select: none; -webkit-user-select: none; -webkit-touch-callout: none; }
  .side-bar :is(.group, a) { display: flex; align-items: center; gap: var(--gap-medium); color: var(--ink); text-decoration: none; padding: var(--gap-small) var(--gap-medium) var(--gap-small) var(--gap-small); border-radius: var(--corner-radius); font-size: var(--font-label); }
  .side-bar :is(.group, a.top) { font-size: var(--font-navigation-heading); font-weight: 400; text-transform: uppercase; letter-spacing: .04em; padding-right: var(--gap-small); cursor: pointer; }
  .side-bar a:hover { background: var(--raised); } .side-bar a.current { background: var(--accent); }
  .side-bar a.top, .side-bar a.top:is(:hover, .current) { background: transparent; }
  /* A page that stands in no box starts where one in a box does, past the box's line and padding. */
  .side-bar a.pinned, .side-bar .nav-item:not(.in-group, .nav-box) > a { margin: var(--gap-small) 0; padding-left: calc(2 * var(--gap-small) + 1px); }
  /* The icon is what a line is dragged by, in the color of its words, brighter on the page that is open. */
  .nav-icon { flex: none; opacity: .65; } .nav-icon[draggable] { cursor: grab; } .nav-icon .drawn { display: block; width: 14px; height: 14px; }
  .side-bar :is(a, .group):hover > .nav-icon, .side-bar .current > .nav-icon { opacity: 1; }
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
     next to it. The Menu Primitive, one that chooses rather than narrows, takes the same look. */
  label.filter, label.dropdown { display: inline-flex; align-items: center; gap: var(--gap-small); } label.filter > span, label.dropdown > span { font-size: var(--font-body); color: var(--panel-quiet); }
  /* The Slider Primitive, drawn by sliderPrimitive alone: its name, a thin track with a small round knob, and what it is set to. The track and knob are
     drawn here for Chromium and Firefox alike, and the slider is as tall as a control though they are thin, so a finger finds it. */
  label.slider { display: inline-flex; align-items: center; gap: var(--gap-small); } label.slider > span:first-child { font-size: var(--font-body); color: var(--panel-quiet); }
  .slider-box { display: inline-flex; align-items: center; gap: var(--gap-small); color: inherit; font-size: var(--font-compact-control); }
  .slider-box input[type=range] { -webkit-appearance: none; appearance: none; margin: 0; padding: 0; height: 22px; background: none; border: 0; cursor: pointer; touch-action: pan-y; }
  .slider-box input[type=range]::-webkit-slider-runnable-track { height: 3px; background: var(--slider-track); }
  .slider-box input[type=range]::-moz-range-track { height: 3px; background: var(--slider-track); }
  .slider-box input[type=range]::-webkit-slider-thumb { -webkit-appearance: none; box-sizing: border-box; width: 10px; height: 10px; margin-top: -3.5px; border: 0; border-radius: 50%; background: var(--slider-knob); }
  .slider-box input[type=range]::-moz-range-thumb { box-sizing: border-box; width: 10px; height: 10px; border: 0; border-radius: 50%; background: var(--slider-knob); }
  .slider-value { min-width: 2.6em; white-space: nowrap; } label.slider.wide, label.slider.wide .slider-box { display: flex; flex: 1; } label.slider.wide input[type=range] { flex: 1; min-width: 0; }
  /* The Switch Primitive, drawn by switchPrimitive alone: Off at the left, On at the right, and between them a track in the Button Primitive's colors,
     the accent while it is on. The whole of it is pressed, and a finger has 44 pixels of it though the line it is on grows no taller. */
  label.switch { display: inline-flex; align-items: center; gap: var(--gap-small); cursor: pointer; } label.switch > span:first-child { font-size: var(--font-body); color: var(--panel-quiet); }
  button.switch-control { position: relative; display: inline-flex; align-items: center; gap: var(--gap-small); height: 22px; padding: 0; background: none; color: inherit; font-size: var(--font-compact-control); white-space: nowrap; }
  .switch-control > .word { opacity: .6; } .switch-control[aria-checked=false] > .word.off, .switch-control[aria-checked=true] > .word.on { opacity: 1; font-weight: 700; }
  .switch-track { box-sizing: border-box; width: 32px; height: 16px; padding: 2px; border: 1px solid var(--slider-track); border-radius: var(--corner-radius); } .switch-track::before { content: ""; display: block; width: 10px; height: 10px; border-radius: 50%; background: var(--slider-track); }
  .switch-control[aria-checked=true] > .switch-track { background: var(--accent); } .switch-control[aria-checked=true] > .switch-track::before { margin-left: 16px; background: #fff; }
  .switch-control[aria-busy=true] { opacity: .5; cursor: default; } @media (pointer: coarse) { .switch-control::after { content: ""; position: absolute; inset: -11px 0; } }
  /* The Checkbox Primitive, drawn by checkboxPrimitive alone: one box, one gap and one label size wherever something is checked. */
  label.checkbox { display: inline-flex; align-items: center; gap: var(--gap-small); font-size: var(--font-body); cursor: pointer; }
  label.checkbox input { flex: none; width: 14px; height: 14px; margin: 0; accent-color: var(--button); cursor: pointer; }
  /* The Search Primitive, drawn by searchPrimitive alone: a magnifying glass at its left, and a cross at its right that clears it once it holds something. */
  .search-field { position: relative; display: inline-flex; align-items: center; } .search-field input.filter-control { width: 100%; box-sizing: border-box; padding-left: 26px; padding-right: 22px; } .search-field > .drawn { position: absolute; left: 7px; width: 14px; height: 14px; color: var(--panel-quiet); pointer-events: none; }
  /* A page's own search is in one place on every page, its last line, right above the footer, with its count, its page controls and its Refresh. */
  .table-footer.search-strip { flex: none; flex-wrap: wrap; gap: var(--gap-small) var(--gap-medium); } .search-strip .search-field { flex: 1 1 260px; } .search-strip .status { margin-right: 0; }
  .search-field .search-clear { position: absolute; right: 2px; background: none; border: 0; color: var(--control-ink); padding: 0 var(--gap-small); font-size: var(--font-body); line-height: 1; } .search-field input:placeholder-shown + .search-clear { display: none; }
  /* A toolbar wraps onto a second line rather than run past its box: the Queue page's filters ran off a window 1343 pixels wide. */
  .toolbar { display: flex; flex-wrap: wrap; gap: var(--gap-small); align-items: center; background: var(--tint); border: var(--outline); border-radius: var(--corner-radius); padding: var(--gap-small) var(--gap-small); }
  .toolbar .status { margin-left: auto; color: var(--panel-quiet); font-size: var(--font-body); }
  /* The standard button, as the desktop's: small type and the one outline on a field, whatever bar it sits on, its icon centred on its words. */
  .toolbar button:hover { border-color: #8f98a3; }
  button { background: var(--button); color: #fff; border: 0; border-radius: var(--corner-radius); padding: var(--gap-small) var(--gap-medium); font-size: var(--font-control); cursor: pointer; }
  button.quiet { background: transparent; border: 0; padding: 0; font-size: var(--font-control); color: #c8d6e8; }
  button.quiet:hover { text-decoration: underline; }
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
  /* A grid taller than its page scrolls inside its own box, so a widget never runs past the page's foot. */
  .grid-stack.fill { overflow-y: auto; overflow-x: hidden; }
  /* A widget's heading is the largest text in it and bold, a step above what it holds, set here once for every widget. */
  .widget .panel-title { display: flex; flex-wrap: wrap; justify-content: space-between; font-size: var(--font-panel-heading); font-weight: 700; color: var(--panel-ink); border-bottom: 1px solid var(--panel-line); padding-bottom: var(--gap-small); margin-bottom: var(--gap-medium); }
  /* A widget's status sits whole under its name in the smallest print, wrapping, so it never runs into the name or is cut. */
  .widget .heading-status { order: 1; flex: 0 0 100%; font-size: var(--font-caption); font-weight: 400; color: var(--panel-quiet); }
  .widget .heading-status:empty { display: none; }
  /* Approve All sits at the heading's right, above the Approve buttons it presses. */
  .widget #waitingAsksStatus { order: 0; flex: 0 0 auto; margin-left: auto; }
  /* When a Queue Widget last read, at the right of its heading, the same on every one. */
  .state-badge.widget-updated { margin-left: auto; align-self: center; font-weight: 400; }
  /* The Queue page's headings hold one short status, quiet beside the name. */
  .active-heading .heading-status { font-size: var(--font-label); font-weight: 400; color: var(--panel-quiet); margin-left: auto; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; align-self: center; }
  ul.item-bullets { margin: 2px 0 0; padding-left: 16px; font-size: var(--font-label); }
  /* A chart's legend: small and quiet below it, centred, since what it names is already in the chart's colours. */
  .chart { flex: 1; min-height: 0; position: relative; }
  .chart canvas { position: absolute; inset: 0; }
  .flow.box-samples { display: grid; height: 260px; min-width: 0; grid-template: minmax(0, 1fr) / repeat(4, minmax(0, 1fr)); gap: var(--gap-large); padding: 0; } .box-samples > .flow-box { width: 100%; place-self: stretch; } .activity-chart { height: 220px; flex: none; } .chart-samples { display: grid; grid-template-columns: repeat(auto-fit, minmax(150px, 1fr)); gap: var(--gap-large); } .chart-samples > .flow-box { width: 100%; padding: 0 var(--gap-medium) var(--gap-medium); } .chart-samples > .chart-bare { align-self: center; justify-self: start; padding: var(--gap-medium); background: var(--button); border-radius: var(--corner-radius); }
  .colour-swatch { display: inline-block; width: 28px; height: 14px; vertical-align: middle; margin-right: var(--gap-medium); border: var(--outline); border-radius: var(--corner-radius); }
  #interfaceView .panel { margin-bottom: var(--gap-medium); } .activity-jobs { flex: none; max-height: 40%; overflow: auto; }
  .swatch { display: inline-block; width: 7px; height: 7px; border-radius: var(--corner-radius); margin-right: var(--gap-small); }
  /* A table: headings that stay while its rows scroll, a row with rows beneath it expanding when pressed and collapsing when pressed again. */
  table.tree { width: 100%; border-collapse: collapse; font-size: var(--font-table); }
  table.tree th { position: sticky; top: 0; background: var(--panel); text-align: left; font-weight: 400; color: var(--panel-quiet); border-bottom: 1px solid var(--panel-line); padding: var(--gap-small) var(--gap-medium); }
  table.tree td { padding: var(--gap-small) var(--gap-medium); border-bottom: 1px solid var(--panel-line); }
  table.tree .number { text-align: right; }
  table.tree tr.open-able { cursor: pointer; }
  table.tree .chevron { display: inline-block; width: 14px; color: var(--panel-quiet); }
  /* Tabs: what sits beneath a navigation item, a strip of words above the page bar, the open one underlined, as the desktop's are. */

  .tabs { flex: none; display: flex; flex-wrap: wrap; column-gap: var(--gap-large); border-bottom: 1px solid var(--panel-line); padding: 0 var(--gap-small); }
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
  .summary-line { display: flex; align-items: center; gap: var(--gap-medium); font-size: var(--font-body); color: var(--panel-ink); }
  .summary-line span { flex: 1; }
  .test-box { background: var(--tint); border: var(--outline); border-radius: var(--corner-radius); padding: var(--gap-small) var(--gap-medium); display: flex; flex-direction: column; gap: var(--gap-small); font-size: var(--font-body); }
  .test-title { font-weight: 400; color: var(--panel-ink); }
  #page-photos .test-row { flex-wrap: wrap; } #page-photos .test-row input { flex: 1 1 130px; } #page-photos input { box-sizing: border-box; min-width: 0; max-width: 100%; }
  /* The Photo Primitive, drawn by photoPrimitive: a Polaroid, white with dark words in Dark and Light alike, every one the same size, lying on the page's dark
     blue. The white is even at the sides and top and deeper beneath, its words centered there. Opened, it is as large as the window lets its picture be. */
  .photo-cards { display: grid; grid-template-columns: repeat(auto-fill, minmax(min(100%, 230px), 1fr)); grid-auto-rows: max-content; gap: var(--gap-large); align-content: start; box-sizing: border-box; padding: var(--gap-large); background: var(--background); border-radius: var(--corner-radius); }
  .photo { --ink: #1b2738; --ink-quiet: #5b6b80; --panel-ink: var(--ink); --panel-quiet: var(--ink-quiet); --words-line: calc(var(--font-caption) * 1.4); --name-line: calc(var(--font-label) * 1.4); margin: 0; min-width: 0; box-sizing: border-box; padding: var(--gap-large) var(--gap-large) 0; background: #fff; color: var(--ink); box-shadow: 0 2px 10px rgba(0, 0, 0, .45); font-size: var(--font-caption); }
  .photo-frame { position: relative; aspect-ratio: 1; display: flex; align-items: center; justify-content: center; overflow: hidden; background: #e6eaef; }
  .photo-frame img { width: 100%; height: 100%; object-fit: cover; } .photo-frame img[role="button"] { cursor: pointer; }
  .photo-why { padding: var(--gap-medium); text-align: center; color: var(--ink-quiet); } .photo-frame img:not([hidden]) ~ .photo-why { display: none; }
  .photo figcaption { box-sizing: border-box; height: calc(var(--name-line) + 3 * var(--words-line) + 2 * var(--gap-medium)); padding: var(--gap-medium) 0; overflow: hidden; display: flex; flex-direction: column; justify-content: center; text-align: center; line-height: var(--words-line); overflow-wrap: anywhere; }
  .photo figcaption > div { flex: none; display: -webkit-box; -webkit-box-orient: vertical; -webkit-line-clamp: 1; overflow: hidden; } .photo figcaption > .photo-words { -webkit-line-clamp: 2; }
  .photo figcaption > .photo-name { font-size: var(--font-label); line-height: var(--name-line); }
  .photo .dim { color: var(--ink-quiet); }
  .photo.opened { --shape: 1; width: min(calc(94vw - 2 * var(--gap-large)), calc((94vh - 200px * var(--magnification, 1)) * var(--shape) + 2 * var(--gap-large))); min-width: min(260px, 100%); margin: 0 auto; } .photo.opened .photo-frame { aspect-ratio: var(--shape); } .photo.opened img { object-fit: contain; }
  .photo.opened figcaption { display: block; height: auto; max-height: calc(var(--name-line) + 5 * var(--words-line) + 2 * var(--gap-medium)); overflow: auto; } .photo.opened figcaption > div { display: block; }
  .photo .portrait-row { justify-content: center; margin: 0; padding-bottom: var(--gap-medium); }
  .portrait-circle { position: absolute; box-sizing: border-box; border: 2px solid #fff; border-radius: 50%; box-shadow: 0 0 0 2px rgba(0, 0, 0, .6); pointer-events: none; }
  .portrait-row { display: flex; flex-wrap: wrap; align-items: center; gap: var(--gap-small); margin-top: var(--gap-small); }
  .test-row { display: flex; gap: var(--gap-medium); }
  #page-hearth .box-head { flex-wrap: wrap; }
  .test-result { white-space: pre-line; }
  .test-row input { flex: 1; border: var(--outline); border-radius: var(--corner-radius); padding: 3px var(--gap-small); font-size: var(--font-control); }
  /* The Pill, eve's first Primitive: .pill alone gives every pill its shape, size and type, one legible size on every page. What a pill is for
     is a variant class beside it, tpill, location-pill, exclusion-pill, subject-head, badge or kindbox, setting colour and behaviour only. A pill
     inside a pill is the same class nested, a size smaller. Width is its one parameter: pill-fit as wide as its words, or pill-full filling its row. */
  .pill { display: inline-flex; align-items: center; gap: var(--gap-small); box-sizing: border-box; max-width: 100%; padding: 3px var(--gap-medium); border: var(--outline); border-radius: var(--corner-radius); background: var(--tint); color: var(--panel-ink); font-size: var(--font-pill); font-weight: 400; line-height: 1.3; }
  .pill .pill, .pill.sub-pill { flex: none; gap: var(--gap-small); padding: 0 var(--gap-small); border: var(--sub-pill-line); background: var(--sub-pill); color: var(--metal-ink); font-size: var(--font-pill-inside-pill); line-height: 1.45; cursor: inherit; }
  .pill-fit { display: inline-flex; width: auto; } .pill-full { display: flex; width: 100%; } .pill-full > .badge:first-of-type { margin-left: auto; }
  /* The Queue Pill: its category's icon, its middle on the middle of the title's first line, then the bold category and a few words, what it does for the
     person in one small line, and one quiet line, each line whole on hover. */
  .queue-pill { gap: var(--gap-medium); text-align: left; align-items: flex-start; } .queue-pill[data-open], .queue-pill[data-toggle] { cursor: pointer; }
  .subject-icon { flex: none; width: 1.3em; height: 1.3em; } .subject-icon svg { display: block; width: 100%; height: 100%; }
  .queue-pill .item-updated { flex: none; margin-left: auto; font-weight: 400; } .queue-pill .item-updated.partial { color: var(--mark-late); }
  .refresh-wheel { width: 1em; height: 1em; margin-top: .15em; color: var(--panel-quiet); }
  .queue-pill .pill-text { display: flex; flex-direction: column; flex: 1; min-width: 0; }
  .queue-pill .pill-title { display: -webkit-box; -webkit-box-orient: vertical; -webkit-line-clamp: 2; overflow: hidden; overflow-wrap: anywhere; }
  .queue-pill .pill-sentence { font-size: var(--font-caption); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .queue-pill .status-line { font-size: var(--font-fine-print); font-weight: 400; color: var(--panel-quiet); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  /* A state is a small mark leading the quiet line, told by its shape as well as its colour. */
  .mark, .late { font-weight: 700; } .mark.approved { color: var(--mark-good); } .mark.failed { color: var(--mark-bad); } .late { color: var(--mark-late); }
  .in-flight-time.late::before { content: "\25B2  "; }
  .active-heading { display: flex; gap: var(--gap-medium); font-size: var(--font-page-heading); color: var(--panel-ink); margin: var(--gap-medium) 0 var(--gap-small); }
  .pill[draggable="true"] { cursor: grab; user-select: none; }
  /* A pill that can be pressed brightens under the pointer over whatever colour it has, and its outline stays, so nothing moves or fades. */
  .pill:is([data-open], [data-toggle], [data-who], [draggable="true"]):hover { background-image: linear-gradient(var(--lift), var(--lift)); }
  /* A tier is its metal's pastel with near black words, in Dark and Light alike: a pill by tier-, and by tier-line- a box, a heading or a cell, edged in the metal's own dark shade. */
  :is(.tier-Tin, .tier-line-Tin) { --metal: var(--tin); --metal-edge: var(--tin-edge); } :is(.tier-Bronze, .tier-line-Bronze) { --metal: var(--bronze); --metal-edge: var(--bronze-edge); }
  :is(.tier-Silver, .tier-line-Silver) { --metal: var(--silver); --metal-edge: var(--silver-edge); } :is(.tier-Gold, .tier-line-Gold) { --metal: var(--gold); --metal-edge: var(--gold-edge); }
  :is(.tier-Tin, .tier-Bronze, .tier-Silver, .tier-Gold), .pill .pill:is(.tier-Tin, .tier-Bronze, .tier-Silver, .tier-Gold) { background: var(--metal); }
  :is(.flow-box, .tier-band, .rule-box, .rule-cell)[class*="tier-line-"] { background: var(--metal); border-color: var(--metal-edge); color: var(--metal-ink); --panel-ink: var(--metal-ink); --panel-quiet: #3a4452; }
  .turn { position: relative; margin: 2px 3px var(--gap-medium); padding: var(--gap-small) var(--gap-medium) calc(var(--gap-small) * 3); background: #1f4466; border-radius: var(--corner-radius); }
  .turn .sections { display: grid; grid-template-columns: 112px minmax(0, 1fr); column-gap: var(--gap-medium); row-gap: var(--gap-small); }
  .turn .label { font-size: var(--font-label); line-height: 1.15; color: #d6e2ee; margin-top: 2px; }
  .tpill { background: var(--tint); color: var(--panel-ink); white-space: nowrap; }
  .tpill .words { overflow: hidden; text-overflow: ellipsis; min-width: 0; }
  /* As much room before the words as between them and the first badge. */
  .tpill.kind { background: var(--field); padding: var(--pill-inset) var(--pill-inset) var(--pill-inset) var(--gap-medium); } .tpill.kind > .words { margin-right: var(--gap-small); }
  /* A badge wears a pastel by its kind, the words' beside the facts', so what a pill holds is seen before it is read. */
  .pill .pill.kind-blue { background: var(--kind-blue); } .pill .pill.kind-green { background: var(--kind-green); } .pill .pill.kind-lavender { background: var(--kind-lavender); } .pill .pill.kind-yellow { background: var(--kind-yellow); }
  .pill .pill.kind-peach { background: var(--kind-peach); } .pill .pill.kind-pink { background: var(--kind-pink); } .pill .pill.kind-teal { background: var(--kind-teal); } .pill .pill.kind-orange { background: var(--kind-orange); }
  .tpill b { font-weight: 400; }
  /* One whose words are read where they stand, all of them, on as many lines as they take. */
  .tpill.whole { white-space: normal; } .tpill.whole .words { overflow: visible; overflow-wrap: anywhere; }
  .tpill[data-copy] { cursor: copy; } .tpill.copied { background: #d9f0dc; border-color: #2e7d32; }
  /* Packed Prompt's parts in a pastel by what each is, named by the legend in the corner, so an instruction never reads as a memory. */
  .tpill.packed-instruction { background: var(--packed-instruction); } .tpill.packed-chunk { background: var(--packed-chunk); }
  .tpill.packed-conversation { background: var(--packed-conversation); } .tpill.packed-prompt { background: var(--packed-prompt); }
  /* A legend is one outlined pill of dots and their names, wherever one shows. */
  .legend { display: flex; flex-wrap: wrap; column-gap: var(--gap-medium); box-sizing: border-box; border: var(--outline); border-radius: var(--corner-radius); padding: 1px var(--gap-small) 2px; font-size: var(--font-caption); line-height: 1.3; color: var(--panel-ink); white-space: nowrap; max-width: 100%; }
  .legend i { display: inline-block; box-sizing: border-box; width: 9px; height: 9px; border: var(--outline); border-radius: var(--corner-radius); margin-right: 3px; vertical-align: middle; }
  /* Raw: a transcript found is when it was said beside what was, each side a few lines; one opened is the same, whole. */
  #rawList { padding: 0; }
  .raw-row { display: grid; grid-template-columns: 170px minmax(0, 1fr); gap: var(--gap-small) var(--gap-medium); padding: var(--gap-small) var(--gap-medium); cursor: pointer; } .raw-row:is(:hover, :focus-visible) { background-image: linear-gradient(var(--lift), var(--lift)); }
  .raw-when, .raw-side { font-size: var(--font-label); color: var(--panel-quiet); } .raw-parts, .raw-text { display: grid; grid-template-columns: 84px minmax(0, 1fr); gap: var(--gap-small) var(--gap-medium); align-items: baseline; }
  .raw-piece { font-size: var(--font-body); color: var(--panel-ink); line-height: 1.35; overflow-wrap: anywhere; } .raw-row .raw-piece { display: -webkit-box; -webkit-box-orient: vertical; -webkit-line-clamp: 2; overflow: hidden; } .raw-Response { color: var(--response-ink); }
  .raw-text { row-gap: var(--gap-medium); } .raw-text .raw-piece { white-space: pre-wrap; user-select: text; } .raw-whole > [role=status]:empty { display: none; }
  .raw-piece mark { background: var(--chosen); color: inherit; font-weight: 700; }
  @media (max-width: 700px) { .raw-row, .raw-parts, .raw-text { grid-template-columns: minmax(0, 1fr); } .raw-parts, .raw-row { row-gap: 0; } .raw-row .raw-side:is(.of-Prompt, .of-Response) { display: none; } }
  /* The Spike: one turn drawn as the Memory Rule Set is, left to right, how it was answered in one lane and what was kept of it in two, scrolled sideways, its lines behind its boxes. */
  .flow-view { border-radius: var(--corner-radius); overflow: auto; cursor: grab; } .flow-view.dragging, .flow-view.dragging * { cursor: grabbing; user-select: none; }
  .flow { --font-pill: var(--font-caption); --font-pill-inside-pill: var(--font-extra-small); position: relative; box-sizing: border-box; width: max-content; min-width: 100%; height: 100%; min-height: 260px; padding: var(--gap-large);
    display: grid; grid-template-columns: fit-content(320px) fit-content(180px) fit-content(320px) repeat(3, fit-content(400px)) fit-content(460px); grid-template-rows: minmax(0, max-content); place-content: start; --flow-gap: var(--gap-large); column-gap: var(--flow-gap); row-gap: var(--gap-large); font-size: var(--font-label); color: var(--panel-ink);
    --flow-ink: var(--panel-ink); --flow-quiet: var(--panel-quiet); --flow-rule: var(--control-line); --flow-line: var(--foreground); --flow-lit: #ffe08a; --flow-word: #ffe9b0; --flow-word-line: #ffe08a; --flow-wrong: #ff9d8f; --flow-right: #9be3a5; --flow-trend: #8fd0ff; --flow-alternate: var(--alternate); }
  /* What is drawn on white or on a metal is dark, and a metal is one in Dark too. */
  :root[data-colours="light"] .flow, .flow-box[class*="tier-line-"] { --flow-line: #1b2738; --flow-lit: #b07400; --flow-word: #6b4700; --flow-word-line: #d99a00; --flow-wrong: #a3231a; --flow-right: #1b6b2f; --flow-trend: #0f4c93; }
  .flow-box[class*="tier-line-"] { --flow-ink: var(--metal-ink); --flow-quiet: var(--panel-quiet); --flow-rule: var(--metal-edge); --flow-alternate: color-mix(in srgb, var(--metal-edge) 18%, var(--metal)); }
  .flow[data-flow=recall] { grid-template-columns: fit-content(300px) fit-content(360px) repeat(3, fit-content(300px)); } .flow[data-flow=recall] .flow-box { width: 100%; } .flow:is([data-flow=chunk], [data-flow=node]) { width: 100%; min-width: calc(960px * var(--magnification, 1)); grid-template-columns: minmax(0, 3fr) minmax(0, 4fr) minmax(0, 7fr) minmax(0, 4fr); grid-template-rows: minmax(0, 1fr); } .flow[data-flow=node] { min-width: calc(1080px * var(--magnification, 1)); grid-template-columns: minmax(0, 3fr) minmax(0, 3fr) minmax(0, 4fr) minmax(0, 6fr) minmax(0, 4fr); }
  /* In detail every box takes the whole height, so as little as can be is scrolled to. */
  .flow[data-flow=recall] { grid-template-rows: minmax(0, 1fr); } .flow:not([data-flow=all]) { align-content: stretch; } .flow:not([data-flow=all]) .flow-box { align-self: stretch; } .flow:is([data-flow=chunk], [data-flow=node]) .flow-box { width: 100%; }
  /* Statistics stands in the Memory Rule Set's five columns, the prompt and the response narrow at its two ends, with room between for a line's bend and its arrowhead, and above and beneath for the two that go back. */
  .flow[data-flow=all] { width: 100%; min-width: calc(960px * var(--magnification, 1)); height: auto; min-height: 100%; grid-template-columns: minmax(0, 5fr) repeat(3, minmax(0, 9fr)) minmax(0, 5fr); grid-template-rows: repeat(3, max-content); place-content: center stretch; --flow-gap: 28px; row-gap: var(--gap-large); padding: 20px var(--gap-large); } .flow[data-flow=all] .flow-box { width: 100%; align-self: stretch; cursor: pointer; }
  .flow[data-flow=all] .flow-box:is(:hover, :focus-visible) { filter: brightness(.94); } :root:not([data-colours="light"]) .flow[data-flow=all] .flow-box:not([class*="tier-line-"]):is(:hover, :focus-visible) { filter: brightness(1.2); }
  .flow[data-flow=all] .flow-name { font-size: var(--font-label); font-weight: 600; } .flow[data-flow=all] .flow-text { cursor: inherit; line-height: 1.3; font-size: var(--font-caption); text-transform: lowercase; }
  /* What belongs to one part of the prompt, or to one word of it, stands together, and what a word matched stands in from it. */
  .flow-part { flex: none; box-sizing: border-box; width: 100%; min-width: 0; display: flex; flex-direction: column; align-items: flex-start; gap: var(--gap-small); } .flow-part + :is(.flow-part, .flow-dropped) { margin-top: var(--gap-small); } .flow-under { box-sizing: border-box; width: 100%; min-width: 0; padding-left: var(--gap-large); display: flex; flex-direction: column; align-items: flex-start; gap: var(--gap-small); }
  .flow .flow-dropped { flex: none; box-sizing: border-box; width: 100%; margin: 0; color: var(--flow-quiet); font-size: var(--font-caption); } .flow-dropped .flow-part { padding-top: var(--gap-small); } .flow .flow-dropped .flow-says { text-transform: none; }
  .flow > svg { position: absolute; inset: 0; width: 100%; height: 100%; pointer-events: none; }
  /* A node is a word or two, so a box of them reads as lines of text do; each line in and out runs between the rows to its own word, over the box. */
  .flow-box.of-words .flow-list { flex-flow: row wrap; align-content: flex-start; align-items: center; column-gap: var(--gap-medium); row-gap: 9px; padding-top: 7px; } .flow-box.of-words .flow-side { margin: 0; flex-basis: 100%; }
  #spikeFoot { flex: none; display: flex; flex-wrap: wrap; gap: var(--gap-small) var(--gap-medium); align-items: center; } #spikeFoot .table-footer { flex: 0 1 auto; flex-wrap: wrap; min-width: 0; margin: 0; padding: 0; } #spikeSaying { flex: 1 1 320px; display: flex; flex-wrap: wrap; gap: var(--gap-small); align-items: center; } #spikeSay { flex: 1 1 220px; min-width: 0; }
  .flow-line.quiet:not(.lit) { opacity: 0; }
  .flow-line { fill: none; stroke: var(--flow-line); stroke-width: 1; stroke-linejoin: round; } .flow-line.off { stroke-dasharray: 4 4; } .flow-line.tail:not(.plain) { stroke: #1b2738; }
  /* A box is as big as what it holds, up to its column's width and its lane's share of the height, and scrolls past that. */
  .flow-box { color: var(--flow-ink); box-sizing: border-box; position: relative; place-self: start; min-width: 0; max-width: 100%; min-height: 0; max-height: 100%; display: flex; flex-direction: column; border: var(--outline); border-radius: var(--corner-radius); background: var(--field); } .flow-box[class*="tier-line-"] { border-width: 1px; }
  /* What isn't running is dashed on the same pastel, as the Memory Rule Set draws it. */
  .flow-box { --box-ground: var(--field); } .flow-box[class*="tier-line-"] { --box-ground: var(--metal); } .flow-box.off { border-style: dashed; }
  /* Each prompt in a tier's box is white, in Dark too. */
  .flow .flow-prompt { background: #fff; border-color: var(--metal-edge); color: var(--metal-ink); }
  .flow-name { flex: none; white-space: nowrap; align-self: flex-start; font-size: var(--font-panel-heading); padding: var(--gap-small) var(--gap-medium) 0; text-decoration: underline; text-underline-offset: 3px; text-decoration-thickness: 1px; }
  .flow-score { flex: none; width: 48px; height: 6px; border-radius: var(--corner-radius); background: rgba(127, 127, 127, .35); position: relative; } .flow-score i { display: block; height: 100%; border-radius: var(--corner-radius); background: var(--flow-trend); } .flow-score b { position: absolute; top: -4px; bottom: -4px; width: 2px; margin-left: -1px; background: #e53935; }
  .flow-half { flex: 1 1 0; min-height: 0; overflow: auto; overscroll-behavior: contain; scrollbar-width: thin; scrollbar-color: var(--flow-rule) transparent; box-sizing: border-box; width: 100%; display: flex; flex-direction: column; align-items: flex-start; gap: var(--gap-small); } .flow-half > * { flex: none; } .flow-half + .flow-half { border-top: 1px solid var(--flow-rule); padding-top: var(--gap-small); }
  .flow-prompt { flex: none; box-sizing: border-box; width: 100%; margin: 0; border: 1px solid; border-radius: var(--corner-radius); padding: 3px var(--gap-small); } .flow-prompt.idle:not([open]) { opacity: .7; }
  .flow-prompt > summary { flex-wrap: wrap; row-gap: 0; line-height: 1.35; font-size: var(--font-caption); } .flow-prompt > summary > span { flex: 1; min-width: 0; overflow-wrap: anywhere; } .flow-prompt > summary > :is(.flow-down, .flow-did) { flex: 0 0 100%; box-sizing: border-box; padding-left: calc(1em + var(--gap-small)); font-size: var(--font-caption); color: var(--flow-wrong); overflow: hidden; display: -webkit-box; -webkit-box-orient: vertical; -webkit-line-clamp: 2; } .flow-prompt > summary > .flow-down s { color: var(--flow-quiet); } .flow-prompt > summary > .flow-did { color: inherit; font-weight: 600; }
  .flow-prompt-inside { display: flex; flex-direction: column; align-items: flex-start; gap: var(--gap-small); padding: var(--gap-small) 0; }
  /* A tier's box is halves, its prompts in their order over what they produced, each scrolled by itself, so the halves of every box beside it stand level. */
  .flow-box .flow-list:has(> .flow-run) { overflow: hidden; display: grid; place-items: stretch; place-content: stretch; grid-template-columns: minmax(0, 1fr); grid-template-rows: minmax(0, 1fr) minmax(0, 1fr); gap: var(--gap-small); } .flow-run + .flow-made { border-top: 1px solid var(--flow-rule); padding-top: var(--gap-small); } .flow .flow-rejected > summary { font-weight: 600; font-size: var(--font-body); color: var(--flow-ink); }
  :is(.flow-run, .flow-made) { min-width: 0; min-height: 0; overflow: auto; overscroll-behavior: contain; scrollbar-width: thin; scrollbar-color: var(--flow-rule) transparent; display: flex; flex-direction: column; align-items: flex-start; gap: var(--gap-small); } .of-words .flow-made { flex-flow: row wrap; align-content: flex-start; } .of-words .flow-made > .flow-half-name { flex: 0 0 100%; }
  .flow-prompt-words { color: var(--flow-quiet); font-size: var(--font-caption); line-height: 1.35; white-space: pre-wrap; overflow-wrap: anywhere; cursor: pointer; display: -webkit-box; -webkit-box-orient: vertical; -webkit-line-clamp: 3; overflow: hidden; } .flow-prompt-words.whole { display: block; }
  .flow [data-box=prompt] .flow-half { flex: none; overflow: visible; } .flow [data-box=turn] .flow-list { display: grid; place-items: stretch; place-content: stretch; grid-template-rows: fit-content(66%) minmax(0, 1fr); overflow: hidden; }
  /* Nodes: what was said and what it landed on stand on one row, and the node's type, score and tier line up down the box. */
  .flow-matches { flex: none; box-sizing: border-box; width: 100%; min-width: 0; display: grid; grid-template-columns: fit-content(38%) auto minmax(0, 1fr) repeat(4, auto); gap: var(--gap-small); } .flow-matches > * { grid-column: 1 / -1; display: grid; grid-template-columns: subgrid; row-gap: var(--gap-small); align-items: center; }
  .flow-matches :is(.flow-landed, .flow-nowhere) { grid-column: 3 / 7; } .flow .tpill.flow-landed { display: grid; grid-template-columns: subgrid; column-gap: 0; align-items: center; } .flow-landed > * { min-width: 0; margin-left: var(--gap-small); } .flow-landed > .words { margin-left: 0; } .flow-landed > span:not(.words) { display: flex; align-items: center; gap: var(--gap-small); justify-content: flex-end; }
  .flow-worded { min-width: 0; display: flex; flex-direction: column; } .flow-why { color: var(--panel-quiet); font-size: var(--font-fine-print); line-height: 1.3; white-space: normal; }
  .flow-toward { color: var(--flow-quiet); } .flow-matches .flow-again { opacity: .5; } .flow-matches .flow-same { visibility: hidden; } .flow .flow-forms.several .words { white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .flow-matches .expand-part { margin: 0; } .flow-behind { display: none; grid-column: 3 / -1; flex-wrap: wrap; gap: var(--gap-small); } .flow-match:has(> .expand-part[open]) > .flow-behind { display: flex; }
  /* The Chart Primitive, small: pale bars on a white box, a dark one or a metal, its newest in full color. */
  .small-chart { --bar: var(--flow-trend, var(--link)); --rule: color-mix(in srgb, currentColor 35%, transparent); flex: none; box-sizing: border-box; width: 100%; margin-top: auto; padding-top: var(--gap-small); display: grid; grid-template-columns: auto minmax(0, 1fr); column-gap: var(--gap-small); font-size: var(--font-caption); line-height: 1.4; color: var(--flow-quiet, var(--panel-quiet)); }
  .small-chart-name { grid-column: 1 / -1; } .small-chart-most { width: 2.6em; text-align: right; } .small-chart-ends { grid-column: 2; display: flex; justify-content: space-between; gap: var(--gap-small); white-space: nowrap; }
  .small-chart-bars { box-sizing: border-box; height: 48px; display: flex; border: solid var(--rule); border-width: 0 0 1px 1px; } .small-chart-bars > span { box-sizing: border-box; flex: 1 1 0; min-width: 0; padding: 0 1px; display: flex; align-items: flex-end; } .small-chart-bars.many > span { padding: 0 .5px; }
  .small-chart-bars i { width: 100%; max-width: 28px; margin: 0 auto; background: var(--bar); opacity: .5; } .small-chart-bars .newest i { opacity: 1; } .small-chart-bars > span:hover i { opacity: .8; }
  .small-chart.bare { display: block; width: 80px; padding: 0; margin-top: 0; --bar: #cfe0f5; } .small-chart.bare .small-chart-bars { height: 18px; }
  /* The Box Primitive's two levels of heading, drawn by boxPrimitive and boxPart alone: a box's own name is underlined, and a part's is not and stays in sight as the part scrolls. */
  .flow-half-name { font-weight: 600; } :is(.flow-run, .flow-made) > .flow-half-name { position: sticky; top: 0; z-index: 1; box-sizing: border-box; width: 100%; background: var(--box-ground); }
  .flow-fix s { color: var(--flow-wrong); } .flow-fix b, .flow-fixed { color: var(--flow-right); }
  .flow-list { flex: 1; min-height: 0; overflow: auto; overscroll-behavior: contain; scrollbar-width: thin; scrollbar-color: var(--flow-rule) transparent; padding: var(--gap-small) var(--gap-medium) var(--gap-medium); display: flex; flex-direction: column; align-items: flex-start; gap: var(--gap-small); }
  .flow-foot { flex: none; position: relative; margin: 0 -1px -1px; min-height: 1.4em; padding: 1px var(--gap-small); background: #534ab7; color: #fff; font-size: var(--font-pill-inside-pill); line-height: 1.4; text-align: center; white-space: nowrap; border-radius: 0 0 var(--corner-radius) var(--corner-radius); }
  .flow-box:has(> .std[data-information]) > .flow-foot { padding-right: 16px; }
  .flow-effect { flex: none; box-sizing: border-box; width: 100%; padding: 0 0 0 var(--gap-medium); border-left: 2px solid var(--flow-rule); } .flow-effect .given { color: var(--flow-quiet); } .flow-effect .result { color: var(--flow-right); } .flow-effect:is([data-outcome=Dropped], [data-outcome=Refused], [data-outcome="No Thing"], [data-outcome=Unread]) .result { color: var(--flow-wrong); } .flow-prompt .flow-text { font-size: var(--font-caption); line-height: 1.35; }
  .flow-says { color: var(--flow-quiet); font-size: var(--font-caption); text-transform: lowercase; } .flow-side { color: var(--flow-quiet); font-size: var(--font-caption); margin-top: 2px; }
  /* A box of Statistics is a small table, every second row a step from its own box's color; a prompt's name keeps to one line and its numbers line up at the right. */
  .flow-table { box-sizing: border-box; min-width: 100%; border-collapse: collapse; font-size: var(--font-caption); line-height: 1.3; } .flow-table :is(td, th) { padding: 0 3px; text-align: right; white-space: nowrap; font-weight: 400; } .flow-table :is(td, th):first-child { text-align: left; } .flow-table th { color: var(--flow-quiet); font-size: var(--font-fine-print); }
  .flow-table tbody tr:nth-child(even) { background: var(--flow-alternate); } [data-flow=all] [data-box=prompt] .flow-table td:first-child { white-space: normal; }
  .flow-text { white-space: pre-wrap; overflow-wrap: anywhere; line-height: 1.45; user-select: text; cursor: text; } .flow-text.typed { color: var(--flow-quiet); font-size: var(--font-caption); }
  .flow-word { border-bottom: 1px solid var(--flow-word-line); color: var(--flow-word); } .tpill .flow-word { border-bottom: 2px solid #d99a00; color: inherit; font-weight: 600; } .tpill .flow-fixed { color: #2f9e44; } .tpill .words.flow-text { font-size: var(--font-pill); } .tpill:is(.struck, .turned-down) .words { text-decoration: line-through; opacity: .75; }
  .flow .tpill [data-memory-thumb] { flex: none; opacity: .35; } .flow .tpill [data-memory-thumb]:is(:hover, :focus-visible) { opacity: 1; }
  .butterfly { display: flex; flex-direction: column; align-items: flex-start; gap: var(--gap-small); padding: var(--gap-small) 0; line-height: 1.4; white-space: normal; overflow-wrap: anywhere; } .butterfly .tpill { box-sizing: border-box; max-width: 100%; }
  .memory-down { flex: none; box-sizing: border-box; max-width: 100%; display: flex; flex-wrap: wrap; align-items: center; gap: var(--gap-small); padding-left: var(--gap-medium); } .memory-down input.filter-control { width: 150px; max-width: 100%; box-sizing: border-box; } .memory-down .status { font-size: var(--font-caption); }
  .flow .tpill.kind { flex: none; max-width: 100%; white-space: normal; } .flow .tpill .words { overflow: visible; overflow-wrap: anywhere; }
  .flow .tpill.left-out { border-style: dashed; } .flow [data-thing] { cursor: pointer; } .flow [data-thing]:focus-visible { outline: 2px solid var(--flow-lit); outline-offset: 1px; }
  /* One thing pointed at: its whole way through is ringed and its lines move the way the words went, and nothing else changes. One pressed is filled in too. */
  .flow .tpill[data-thing]:is(.lit, .pressed) { outline: 2px solid var(--flow-lit); outline-offset: -2px; } .flow-again:has(.lit, .pressed) { opacity: 1; } .flow :is(.flow-word, .flow-forms [data-thing], .flow-half-name):is(.lit, .pressed), .flow .tpill.pressed { background: #ffe08a; color: #111; } .flow [data-thing].pressed:not(.tpill) { outline: 2px solid var(--flow-lit); } .flow-check { margin-right: 3px; } .flow-check .drawn { display: inline-block; width: 1em; height: 1em; vertical-align: -.15em; }
  .flow-line.tail:not(.plain).lit { stroke: #8a4b00; } .flow-line.lit { stroke: var(--flow-lit); stroke-width: 1.75; stroke-dasharray: 10 5; animation: flow-along .8s linear infinite; }
  /* What is pressed stands over the boxes, and how much of each it leaves beside its name. */
  .flow:has(> .flow-pressed) { padding-top: calc(var(--gap-medium) + 2.2em); } .flow.filtered .flow-box { min-width: 9.5em; } .flow-pressed { position: absolute; top: var(--gap-small); left: var(--gap-large); right: var(--gap-large); display: flex; align-items: center; gap: var(--gap-small); min-width: 0; } .tabs > .flow-pressed { position: static; margin-left: auto; align-self: center; flex: 0 1 auto; } .tabs .flow-pressed button { border: var(--outline); border-radius: var(--corner-radius); padding: 0 var(--gap-small); font-size: var(--font-compact-control); color: var(--control-ink); background: var(--field); } .flow-pressed > button { min-width: 0; max-width: 300px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .flow-count { display: inline-block; margin-left: var(--gap-small); font-size: var(--font-caption); color: var(--flow-quiet); }
  @keyframes flow-along { to { stroke-dashoffset: -15; } }
  /* A turn just opened comes in from the left, a column after a column. */
  .flow.opening .flow-box { animation: flow-in .35s ease-out backwards; animation-delay: calc(var(--column) * 110ms); } .flow.opening > svg { animation: flow-in .5s ease-out .85s backwards; }
  @keyframes flow-in { from { opacity: 0; } }
  @media (prefers-reduced-motion: reduce) { .flow, .flow * { animation: none !important; } }
  .timeline { background: var(--field); border-radius: var(--corner-radius); padding: var(--gap-small) var(--gap-medium); display: flex; flex-direction: column; gap: var(--gap-small); min-width: 0; }
  .timeline .lane { position: relative; height: 16px; } .timeline .lane .step { position: absolute; bottom: 0; }
  .timeline .strip { position: relative; display: flex; flex-direction: column; gap: var(--gap-small); } .timeline .strip > .idle { position: absolute; top: 0; bottom: 0; }
  /* The Nothing Is Happening Primitive, drawn by idlePrimitive alone; its words drop to a second line, which is cut off, where they don't fit whole. */
  .idle { box-sizing: border-box; display: inline-flex; flex-wrap: wrap; align-items: stretch; justify-content: center; gap: 0 var(--gap-small); overflow: hidden; min-height: 24px; padding: 0 var(--gap-small); border: 1px dashed var(--panel-ink); color: var(--panel-ink); font-size: var(--font-caption); white-space: nowrap; }
  .empty-box { box-sizing: border-box; flex: none; width: 100%; border: 1px dashed var(--flow-ink, var(--panel-ink)); border-radius: var(--corner-radius); padding: var(--gap-small) var(--gap-medium); color: var(--flow-ink, var(--panel-ink)); font-size: var(--font-caption); }
  .idle svg { flex: none; width: 10px; height: 100%; min-height: 22px; fill: none; stroke: currentColor; } .idle > span { display: flex; align-items: center; }
  .timeline .legend { align-self: center; }
  .turn .lanes { display: flex; flex-direction: column; gap: var(--gap-small); padding-top: var(--gap-small); } .turn .lanes .label { height: 16px; display: flex; align-items: center; margin: 0; white-space: nowrap; }
  /* What hangs, a badge or an i, sits half over the bottom right corner of what it belongs to, so it takes no room inside. */
  .badge-hang, .std[data-information] { position: absolute; right: -5px; bottom: -9px; z-index: 1; border-radius: var(--corner-radius); } .badge-hang { background: var(--field); } .badge-hang { display: flex; }
  .page, .pill:has(> .std[data-information]) { position: relative; } .page > .std[data-information] { right: -9px; }
  .graph-page { display: grid; grid-template-columns: minmax(0, 1fr) 320px; gap: var(--gap-medium); background: #0b1622; border-radius: var(--corner-radius); padding: var(--gap-medium); }
  .graph-page.collapsed { grid-template-columns: minmax(0, 1fr) 40px; }
  .graph-stage { position: relative; min-height: 0; }
  .graph-stage iframe { width: 100%; height: 100%; border: 0; display: block; }
  .graph-status { position: absolute; top: 10px; right: 10px; padding: var(--gap-small) var(--gap-medium); border-radius: var(--corner-radius); background: rgba(19, 42, 64, .8); border: 1px solid #3a5878; color: #d6e2ee; font-size: var(--font-body); pointer-events: none; }
  .graph-overlay { position: absolute; inset: 0; background: #0b1622; border-radius: var(--corner-radius); display: flex; align-items: center; justify-content: center; text-align: center; color: #d6e2ee; font-size: var(--font-body); padding: 24px; }
  .graph-overlay[hidden] { display: none; }
  .graph-overlay .title { font-size: var(--font-panel-heading); font-weight: 400; color: #fff; margin-bottom: var(--gap-medium); }
  .graph-side { background: #132a40; border: 1px solid #3a5878; border-radius: var(--corner-radius); padding: var(--gap-large); color: #d6e2ee; font-size: var(--font-body); overflow-y: auto; display: flex; flex-direction: column; gap: var(--gap-small); min-height: 0; }
  /* The arrow points where the filters will go: aside and back on a desk, down and up on a phone, where it stands under the graph. */
  #graphCollapse { align-self: flex-end; } .graph-page.collapsed #graphCollapse .drawn { transform: rotate(180deg); }
  .graph-side-name { display: none; writing-mode: vertical-rl; cursor: pointer; }
  .graph-page.collapsed .graph-side { padding: var(--gap-medium) var(--gap-small); }
  .graph-page.collapsed .graph-side-name { display: block; }
  .graph-page.collapsed .graph-side-content { display: none; }
  .graph-hops input { background: var(--field); color: var(--control-ink); border: var(--outline); border-radius: var(--corner-radius); padding: 3px var(--gap-small); font-size: var(--font-compact-control); }
  .graph-hops { display: flex; gap: var(--gap-small); align-items: center; }
  .graph-hops input { width: 56px; }
  #graphGo { justify-content: center; }
  .graph-side-content { display: flex; flex-direction: column; gap: var(--gap-small); flex: 1; min-height: 0; }
  .graph-side-content .panel-title { color: rgba(255, 255, 255, .6); }
  /* Ten bars to start and the rest by scrolling, so the kinds above it have room for their counts. */
  .graph-frequent { flex: none; margin-top: var(--gap-medium); } .graph-frequent .bars { max-height: calc(180px * var(--magnification)); overflow-y: auto; }
  .graph-kinds { flex: none; display: flex; flex-direction: column; gap: var(--gap-small); }
  .graph-kinds label.checkbox { font-size: var(--font-label); -webkit-user-select: none; user-select: none; -webkit-touch-callout: none; touch-action: manipulation; }
  .graph-kinds .tier-line { padding-left: calc(1.6em + var(--gap-small)); }
  /* As small as the names on the chart beneath them. */
  .graph-kinds .tier-line .pill { font-size: var(--font-fine-print); line-height: 1.3; padding: 0 var(--gap-small); }
  .graph-kinds .count { margin-left: auto; font-variant-numeric: tabular-nums; } .graph-kinds img { width: 1.6em; height: 1.6em; }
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
  .press-menu .hf-option { font-size: var(--font-control); padding: 3px var(--gap-medium); cursor: pointer; border-radius: var(--corner-radius); } .press-menu .hf-option:hover { background: var(--chosen); }
  .data-table .dim { color: var(--panel-quiet); }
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
  /* Configure: an instruction a card with its words and who saved it, and a setting a slider or a switch, and what it does. */
  /* The Button Primitive, drawn by buttonPrimitive: 28 high at the body size, 22 high a size down inside a row of content, the accent for a box's one action. */
  .std { height: 28px; padding: 0 var(--gap-medium); font-size: var(--font-control); background: var(--field); color: var(--control-ink); border: var(--outline); border-radius: var(--corner-radius); display: inline-flex; align-items: center; gap: var(--gap-small); white-space: nowrap; }
  .std.small { height: 22px; padding: 0 var(--gap-small); font-size: var(--font-compact-control); gap: var(--gap-small); }
  .std.accent { background: var(--accent); border-color: var(--accent); color: #fff; }
  /* One held down is Selected, as the open page in the side bar is, in a row of keys or alone, so what is chosen reads alike on every page. */
  .std.down { background: var(--selected); color: #fff; border-color: var(--selected); }
  .std:disabled { opacity: .5; }
  .pager { display: inline-flex; gap: var(--gap-small); } .std > .drawn { display: block; width: 14px; height: 14px; }
  /* The desktop's icons themselves, Windows' own icon font, on the machines the owner uses. */
  .mdl { font-family: "Segoe Fluent Icons", "Segoe MDL2 Assets"; font-size: 1em; line-height: 1; }
  /* Metadata as the desktop drew it: Words' table framed beside its filters, Locations' lines of pills, Exclusions' two drop areas of pills. */
  .sources-filter { font-size: var(--font-compact-control); padding: 1px var(--gap-small); border: var(--outline); border-radius: var(--corner-radius); margin-left: var(--gap-medium); }
  .words-body { display: grid; grid-template-columns: minmax(0, 1fr) 180px; gap: var(--gap-medium); min-height: 0; }
  .words-frame { border: var(--outline); border-radius: var(--corner-radius); display: flex; flex-direction: column; min-height: 0; }
  .words-body > .words-frame { max-height: none; padding: 0; } .words-frame .data-table { flex: 1; }
  /* The Rules page: each rule a line of its own, its name in light blue, large enough to read without glasses. */
  .rules { padding: var(--gap-medium) var(--gap-large); font-size: var(--font-panel-heading); line-height: 1.55; }
  .rules .rule-heading { margin: var(--gap-large) 0 var(--gap-small); color: var(--panel-ink); } .rules .rule-heading.level-1 { font-size: var(--font-page-heading); } .rules .rule-heading.level-2 { font-size: var(--font-panel-heading); } .rules .rule-heading.level-3 { font-size: var(--font-body); }
  .rules .rule { margin: var(--gap-small) 0; padding-left: 14px; border-left: 3px solid var(--panel-line); } .rules .rule.sub { margin-left: 22px; }

  /* What a run failed by, whole beneath its pill, since a quiet line would cut it off. */
  .queue-node:has(> .run-error) { flex-wrap: wrap; } .run-error { flex: 1 0 100%; box-sizing: border-box; color: #fff; background: #b42318; border-radius: var(--corner-radius); padding: var(--gap-small) var(--gap-medium); font-size: var(--font-body); }
  /* The Expand Primitive, drawn by expandPrimitive alone: a line of words that shows what is beneath it, with the caret every other box has. */
  .expand-part { margin: var(--gap-small) 0 0; color: var(--panel-quiet); cursor: auto; } .expand-part > summary { cursor: pointer; display: flex; align-items: center; gap: var(--gap-small); list-style: none; } .expand-part > summary::-webkit-details-marker { display: none; } .expand-part > summary .drawn { width: 1em; height: 1em; flex: none; } .expand-part[open] > summary .drawn { transform: rotate(180deg); }
  .description-view { padding: var(--gap-small) var(--gap-small); font-size: var(--font-body); line-height: 1.45; cursor: text; min-height: 40px; border: var(--outline); border-radius: var(--corner-radius); }
  /* Each document's summary, read before the wall of text below it. */
  .rules .summary { margin: 0 0 var(--gap-large); padding: var(--gap-medium); background: var(--tint); border-left: 3px solid var(--link); color: var(--panel-ink); }
  .rules .rule.numbered { display: flex; gap: var(--gap-small); padding-left: 0; border-left: 0; } .rules .rule.numbered > span:last-child { min-width: 0; }
  .rules pre { margin: var(--gap-small) 0; padding: var(--gap-small) var(--gap-medium); overflow-x: auto; background: var(--tint); border: var(--outline); border-radius: var(--corner-radius); font-size: var(--font-code); }
  .rules .markdown-table { overflow-x: auto; margin: var(--gap-small) 0; } .rules table { border-collapse: collapse; } .rules th, .rules td { border: var(--outline); padding: 2px var(--gap-medium); text-align: left; vertical-align: top; }
  .rules .rule-name { color: var(--link); } .rules code { font-size: var(--font-code); color: var(--code-ink); } .rules .match { background: #fff1a8; }
  .reading { padding: 24px; font-size: var(--font-body); color: var(--panel-quiet); }
  .words-pane { overflow-y: auto; display: flex; flex-direction: column; gap: var(--gap-large); font-size: var(--font-body); }
  .words-pane .pane-title { font-weight: 400; margin-bottom: var(--gap-small); }
  .words-pane label.checkbox { display: flex; margin: 2px 0; }
  .data-table .word-cell { font-weight: 400; color: var(--link); }
  .data-table .unused { opacity: .6; }
  .quiet-line { color: var(--panel-quiet); }
  .location-lines { display: flex; flex-direction: column; gap: var(--gap-small); }
  .location-line { display: flex; flex-wrap: wrap; gap: var(--gap-small); }
  .location-pill { background: #eef5fc; color: #0f4c93; cursor: pointer; }
  .location-pill.leaf { cursor: default; }
  .location-pill.chosen { background: var(--selected); color: #fff; }
  .exclusion-add { display: grid; grid-template-columns: 220px 1fr auto; gap: var(--gap-medium); }
  .exclusion-add input { font-size: var(--font-control); border: var(--outline); border-radius: var(--corner-radius); padding: var(--gap-small) var(--gap-medium); }
  .exclusion-heading { font-size: var(--font-panel-heading); font-weight: 400; color: var(--link); }
  .exclusion-heading-row { display: flex; align-items: center; gap: var(--gap-medium); } .exclusion-heading-row .exclusion-heading { flex: 1; }
  .exclusion-area { border-radius: var(--corner-radius); padding: var(--gap-medium); min-height: 48px; display: flex; flex-wrap: wrap; gap: var(--gap-small); align-content: flex-start; box-sizing: border-box; }
  .exclusion-area.excluded { background: #fdf2f2; border: 1px solid #e8b4b4; }
  .exclusion-area.proposed { background: #f3f7fb; border: var(--outline); }
  .exclusion-area.over { outline: 2px solid var(--accent); outline-offset: 2px; }
  .exclusion-pill { cursor: grab; user-select: none; }
  button.pill { cursor: pointer; background: var(--field); color: var(--control-ink); border: var(--outline); }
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
  .cassette { display: inline-flex; } .cassette .std { font-size: var(--font-key); } .cassette button { border-radius: 0; margin: 0; } .cassette button + button { border-left: 0; }
  .cassette button:first-child { border-radius: var(--corner-radius) 0 0 var(--corner-radius); } .cassette button:last-child { border-radius: 0 var(--corner-radius) var(--corner-radius) 0; }
  .deploy-runs { font-size: var(--font-body); display: flex; flex-direction: column; gap: var(--gap-small); } .deploy-runs .dim { color: var(--panel-quiet); }
  .data-table .level-ERROR { color: #b42318; font-weight: 400; } .data-table .level-WARN { color: #8a5a00; }
  /* Benchmarks as the desktop drew them: a blue box per benchmark of darker set cards, each with its badge off its corner; Questions' blue cards in
     three columns, a contested one edged white; Question Sets' table beside its mix and the chosen set's questions. */
  .toolbar .bar-rule { width: 1px; align-self: stretch; background: var(--control-line); margin: 0 var(--gap-small); }
  .toolbar .checkbox.at-right { margin-left: auto; width: auto; }
  .bench-group { background: #1f4466; border-radius: var(--corner-radius); padding: var(--gap-small) var(--gap-medium) var(--gap-medium); margin-bottom: var(--gap-small); color: #fff; }
  .bench-group > .head { display: flex; gap: var(--gap-medium); align-items: baseline; cursor: pointer; font-size: var(--font-panel-heading); font-weight: 400; }
  .bench-group > .head .reference { font-size: var(--font-body); font-weight: 400; color: #d6e2ee; }
  .set-card { position: relative; margin: var(--gap-small) var(--gap-small) var(--gap-small) 0; background: #2b5580; border: 2px solid transparent; border-radius: var(--corner-radius); padding: var(--gap-medium); display: flex; gap: var(--gap-medium); cursor: pointer; }
  .set-card.selected { border-color: #fff; } .set-card:has(> .badge-hang) { margin-bottom: calc(9px + var(--gap-small)); overflow-wrap: anywhere; }
  .set-card .name { font-size: var(--font-body); font-weight: 400; } .set-card .line { font-size: var(--font-body); color: #d6e2ee; margin-left: 10px; }
  .set-card .facts { font-size: var(--font-label); color: #afc4d8; margin-top: var(--gap-small); }
  /* An evaluation is a benchmark's blue box and its runs are set cards, as the desktop drew both; a run's account opens inside its card. */
  .evaluation-box > .head .evaluation-buttons { margin-left: auto; display: inline-flex; gap: var(--gap-small); }
  .run-card { flex-direction: column; } .run-card .run-body { min-width: 0; width: 100%; }
  .run-card .run-title { display: flex; align-items: center; gap: var(--gap-medium); } .run-card .run-title .state-badge { background: var(--field); }
  .evaluation-box .head .evaluation-score { margin-left: auto; font-weight: 400; } .evaluation-box .head .small-chart { margin-left: auto; color: #cfe0f5; }
  .evaluation-box .head .small-chart + .evaluation-score { margin-left: var(--gap-medium); } .evaluation-box > .head .evaluation-score + .evaluation-buttons { margin-left: 12px; }
  .run-card .run-score { margin-left: auto; font-size: var(--font-body); font-weight: 400; } .run-card .run-title .state-badge { margin-left: var(--gap-medium); }
  .run-card .run-foot { display: flex; align-items: center; gap: var(--gap-medium); } .run-card .run-foot button { margin-left: auto; }
  .question-box { margin-bottom: var(--gap-medium); border: var(--outline); } .question-box > .head { cursor: default; } .question-box > .head .state-badge { margin-left: auto; background: var(--field); }
  /* A question's answer as a chat: what was sent on the right, the reply on the left, each pressed to expand. */
  .answer-card { display: flex; flex-direction: column; gap: var(--gap-medium); margin: var(--gap-medium) 0; }
  .answer-card .bubble { max-width: 80%; border-radius: var(--corner-radius); padding: var(--gap-medium) var(--gap-medium); cursor: pointer; font-size: var(--font-panel-heading); line-height: 1.5; }
  .answer-card .bubble.sent { align-self: flex-end; background: var(--chosen); color: var(--panel-ink); }
  .answer-card .bubble.reply { align-self: flex-start; background: var(--field); color: var(--panel-ink); border: var(--outline); }
  .answer-card .who { font-size: var(--font-body); color: var(--panel-quiet); margin-bottom: 2px; } .answer-card .who .memory { margin-left: var(--gap-small); }
  .answer-card .thumbs { float: right; } .answer-card .thumbs .std { margin-left: var(--gap-small); opacity: .35; }
  .answer-card .thumbs .std:hover { opacity: .8; } .answer-card .thumbs .std.down { opacity: 1; background: var(--field); color: var(--control-ink); border-color: #8fc3ff; }
  .answer-card .said { white-space: pre-wrap; user-select: text; }
  .answer-card .said.collapsed { max-height: 4.5em; overflow: hidden; -webkit-mask-image: linear-gradient(#000 60%, transparent); }
  .answer-card .more { border-top: 1px solid var(--panel-line); margin-top: var(--gap-medium); padding-top: var(--gap-small); }
  .answer-card .named { font-size: var(--font-body); line-height: 1.5; margin-bottom: var(--gap-small); white-space: pre-wrap; } .answer-card .named b { margin-right: var(--gap-small); }
  .answer-card .criteria { display: grid; grid-template-columns: max-content 1fr; gap: var(--gap-small) var(--gap-medium); font-size: var(--font-body); margin: var(--gap-small) 0; }
  #evaluationsDetail[hidden] { display: none; }
  .run-none { font-size: var(--font-label); color: #afc4d8; margin: var(--gap-small) 0 2px var(--gap-small); }
  .state-badge.failed { color: var(--mark-bad); background: rgba(155, 28, 28, .1); border-color: rgba(155, 28, 28, .5); }
  .state-badge.running { color: var(--link); background: rgba(143, 195, 255, .12); border-color: rgba(143, 195, 255, .6); }
  .state-badge { display: inline-block; font-size: var(--font-caption); padding: 0 var(--gap-small) 1px; border-radius: var(--corner-radius); border: 1px solid; white-space: nowrap; }
  .state-badge.done { color: var(--mark-good); background: rgba(27, 127, 75, .12); border-color: rgba(27, 127, 75, .55); }
  .state-badge.partial { color: var(--mark-late); background: rgba(237, 161, 0, .14); border-color: rgba(237, 161, 0, .6); }
  .state-badge.none { color: var(--panel-quiet); background: rgba(200, 214, 232, .1); border-color: rgba(200, 214, 232, .5); }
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
  /* Add Widget is an icon at the page's top right, where a page's own add button belongs, so it covers no widget; its picker opens beneath it. */
  #page-dashboard { position: relative; }
  .dashboard-add { display: flex; justify-content: flex-end; align-items: center; gap: var(--gap-small); padding: 0 var(--gap-medium); }
  .widget-picker { position: absolute; top: 44px; right: 18px; z-index: 30; box-shadow: 0 6px 18px rgba(0, 0, 0, .25); background: var(--field); border-radius: var(--corner-radius); padding: var(--gap-medium) var(--gap-medium); display: flex; flex-direction: column; gap: var(--gap-small); max-width: 520px; font-size: var(--font-body); }
  .widget-picker[hidden] { display: none; }
  .widget-offer { display: flex; gap: var(--gap-medium); align-items: center; justify-content: space-between; }
  .std[data-remove] { margin-left: var(--gap-small); } .std[data-remove]:hover { color: #b42318; }
  .widget-line { font-size: var(--font-body); margin: 2px 0; } .widget-line .dim, .widget-line.dim, .widget-offer .dim { color: var(--panel-quiet); }
  /* The Queue: a box per subject that expands and collapses, and the details pane beside the list, the bar between them dragged to size it. */
  .subject-head { display: flex; gap: var(--gap-medium); cursor: pointer; }
  .subject-head .chevron { margin-left: auto; font-family: "Segoe MDL2 Assets", "Segoe Fluent Icons"; font-size: var(--font-caption); color: var(--panel-quiet); padding: 2px var(--gap-small); }
  .subject-head .subject-title:hover, .subject-head .pill-title:hover { text-decoration: underline; } .subject-head.top .subject-title, .subject-head.top .pill-title, .subject-head.top .subject-icon { font-size: var(--font-body); } .subject-head.chosen, .pill-full.chosen { background: var(--selected); box-shadow: 0 0 0 1px var(--foreground); }
  .detail-pair { display: grid; grid-template-columns: repeat(auto-fit, minmax(min(130px, 100%), 1fr)); gap: var(--gap-medium); } .subject-head .count { font-weight: 400; color: var(--panel-quiet); font-size: var(--font-label); }
  .subject-body { display: flex; flex-direction: column; gap: var(--gap-small); padding: var(--gap-small) 0 0 10px; }
  .queue-split { display: grid; grid-template-columns: minmax(0, 1fr); gap: 0; min-height: 0; } .queue-split:has(> .queue-detail:not([hidden])) { grid-template-columns: minmax(0, 1fr) 6px var(--detail-width); }
  .splitter { cursor: col-resize; width: 6px; background: transparent; border-left: 1px solid var(--panel-line); margin-left: var(--gap-small); }
  .splitter[hidden] { display: none; } .splitter:hover { background: #dbe3ee; }
  /* The details are a step smaller than a page, said here once for all they hold; nothing in them shrinks to a sliver, since the panel scrolls. */
  .queue-detail { --font-page-heading: var(--font-medium); --font-panel-heading: var(--font-small); --font-body: var(--font-small); display: flex; flex-direction: column; gap: var(--gap-medium); font-size: var(--font-body); overflow-wrap: anywhere; }
  .queue-detail > * { flex: none; min-width: 0; max-width: 100%; box-sizing: border-box; } .queue-detail :is(input:not([type="range"]), select, textarea) { background: var(--field); color: var(--control-ink); }
  .queue-detail[hidden] { display: none; }
  .detail-head { display: flex; align-items: flex-start; gap: var(--gap-medium); } .detail-title { flex: 1; font-size: var(--font-panel-heading); font-weight: 400; } input.detail-title { font-size: var(--font-body); min-width: 0; }
  .detail-field { display: flex; flex-direction: column; gap: var(--gap-small); min-width: 0; } .detail-field span { font-weight: 400; color: var(--panel-quiet); font-size: var(--font-label); }
  .detail-field input, .detail-field select, .detail-field textarea { width: 100%; min-width: 0; box-sizing: border-box; font: inherit; font-size: var(--font-control); border: var(--outline); border-radius: var(--corner-radius); padding: var(--gap-small) var(--gap-small); }
  .detail-buttons { display: flex; flex-wrap: wrap; gap: var(--gap-medium); align-items: center; }
  .detail-section { font-weight: 400; margin-top: var(--gap-small); border-top: 1px solid var(--panel-line); padding-top: var(--gap-small); }
  .history-row { margin: 2px 0; } .history-row .when { color: var(--panel-quiet); }
  .history-timeline { display: flex; flex-direction: column; gap: var(--gap-small); }
  .timeline-at { border: var(--outline); border-radius: var(--corner-radius); padding: var(--gap-small) var(--gap-medium); } .timeline-at .when { color: var(--panel-quiet); }
  .timeline-at .changed { font-weight: 600; } .timeline-at .comment-text { margin-top: var(--gap-small); }
  .comment { border: var(--outline); border-radius: var(--corner-radius); padding: var(--gap-small) var(--gap-medium); margin: var(--gap-small) 0; color: var(--panel-ink); }
  .comment.completed { border-color: rgba(27, 127, 75, .55); background: rgba(27, 127, 75, .05); }
  .comment-head .when { color: var(--panel-quiet); } .comment-text { white-space: pre-wrap; user-select: text; margin-top: 2px; }
  .queue-node { position: relative; display: flex; align-items: center; gap: var(--gap-small); } .subject-box.queue-node { display: block; }
  .queue-node .grip { font-size: var(--font-caption); color: var(--panel-quiet); opacity: 0; cursor: move; user-select: none; } .queue-node:hover > .grip, .subject-head:hover > .grip { opacity: .8; }
  /* A pill's grip sits outside it, so a pill starts where a box's heading starts under the same parent. */
  .queue-node > .grip { position: absolute; left: -10px; }
  .queue-node.dragging { opacity: .5; } #queueRows { min-height: 100%; } .queue-list.drop-top { outline: 1px dashed #000; outline-offset: -1px; }
  .drop-before { box-shadow: inset 0 3px 0 var(--drop-mark); } .drop-after { box-shadow: inset 0 -3px 0 var(--drop-mark); } .drop-into { outline: 2px solid var(--drop-mark); }
  /* An open group ends in an empty dashed pill to drop a last child on, shown only while a row is dragged. */
  /* An open group's last gap, a line only while a row is dragged and marked where it would land, as the line between two rows is. */
  .queue-drop-line { display: none; height: 3px; } #queueRows:has(.dragging) .queue-drop-line { display: block; }
  .queue-drop-line.drop-line-over { background: var(--drop-mark); }
  .comment-box { font: inherit; font-size: var(--font-control); border: var(--outline); border-radius: var(--corner-radius); padding: var(--gap-small) var(--gap-small); }
  /* Eve's mark sits white at the foot of the side bar, as wide as it, so every page carries her signature. */
  /* The mark is sized by itself rather than by the side bar, so the side bar is as wide as its words and no wider. */
  #nav .nav-mark { display: block; width: 120px; max-width: 100%; margin: auto auto var(--gap-small); padding-top: 24px; opacity: .9; }
  .nav-tools { margin-top: var(--gap-large); display: flex; gap: var(--gap-medium); } .nav-tools button { font-size: var(--font-compact-control); color: var(--ink-quiet); }
  .nav-section { min-height: 6px; }
  /* What belongs to a group stands in from its name, icon, words and highlight together; asked for three times, so a test holds it. */
  .nav-item.in-group, .nav-child, .sample .in-group { margin-left: calc(12px * var(--magnification)); }
  .side-bar .dragging { opacity: .5; }
  /* What cannot be undone stands off from the pages above it. */
  .nav-item.apart { margin-top: var(--gap-large); }
  /* A group or a page with children is a box, as the desktop draws them: its name pressed expands or collapses it and its chevron at the right says which;
     collapsed until opened, and only one open at a time, so the side bar stays one short list. */
  .side-bar .nav-box { border: 1px solid var(--nav-line); border-radius: var(--corner-radius); margin: var(--gap-small) 0; padding: 2px var(--gap-small) var(--gap-small); }
  .side-bar .nav-box.open { border-color: var(--nav-line-open); }
  .side-bar .chevron { margin-left: auto; padding-left: var(--gap-small); font-family: "Segoe MDL2 Assets", "Segoe Fluent Icons"; font-size: var(--font-caption); opacity: .65; }
  .side-bar [contenteditable="true"] { outline: 1px dashed var(--nav-line-edit); border-radius: var(--corner-radius); user-select: text; -webkit-user-select: text; }
  .side-bar.sample { background: var(--background); border-radius: var(--corner-radius); padding: var(--gap-medium); width: max-content; white-space: nowrap; }
  .icon-names { display: grid; grid-template-columns: repeat(auto-fill, minmax(190px, 1fr)); gap: var(--gap-small) var(--gap-medium); } .icon-names .drawn { width: 14px; height: 14px; flex: none; } .icon-names > span { display: flex; align-items: center; gap: var(--gap-medium); }
  /* Configure as the desktop drew it: Packing's blue box of six callouts, and Instructions' add box over a card per instruction. */
  .lead { font-size: var(--font-body); color: var(--panel-quiet); }
  .blue-box { background: #1f4466; border-radius: var(--corner-radius); padding: var(--gap-small) var(--gap-medium) var(--gap-medium); display: flex; flex-direction: column; gap: var(--gap-small); }
  .blue-box .box-head { display: flex; align-items: center; gap: var(--gap-medium); }
  .blue-box .box-head .title { flex: 1; font-size: var(--font-panel-heading); font-weight: 400; color: #fff; }
  .blue-box.deletes { background: #7a271a; }
  .white-box { background: var(--field); border-radius: var(--corner-radius); padding: var(--gap-medium) var(--gap-medium); display: flex; flex-direction: column; gap: var(--gap-medium); }
  .ask-line { display: flex; gap: var(--gap-medium); align-items: center; font-size: var(--font-body); margin: 2px 0; }
  .ask-line .says { flex: 1; min-width: 0; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; cursor: pointer; }
  .says-words { white-space: pre-line; } .ask-exact { font-size: var(--font-label); color: var(--panel-quiet); user-select: text; } .ask-exact pre { white-space: pre-wrap; overflow-wrap: anywhere; font-size: var(--font-label); margin: 0; }
  .callout { background: #eef5fc; border: 1px solid #c8ddef; border-radius: var(--corner-radius); padding: var(--gap-medium) var(--gap-medium); display: flex; align-items: center; gap: var(--gap-medium); }
  .callout .name { width: 190px; flex: none; font-size: var(--font-body); font-weight: 400; color: #000; }
  .callout :is(label.slider, label.switch) { flex: none; } .callout :is(label.slider, label.switch) > span:first-child { width: 190px; color: #000; } .setting-says { display: block; font-weight: 700; }
  /* As wide as a slider with its value, so what each setting does starts at one line down the page. */
  .callout .switch-control { min-width: calc(160px + var(--gap-small) + 2.6em); }
  .callout .meaning { font-size: var(--font-label); color: #000; opacity: .65; max-width: 560px; }
  @media (max-width: 700px) { .callout, .callout label.slider { flex-wrap: wrap; } .callout label.slider { max-width: 100%; } .callout .switch-control { min-width: 0; } .callout .meaning { flex-basis: 100%; } }
  /* The rules recall goes by: cosine similarity large over the rest, each with whose word it stands on, and the decision behind it expanded by a press. */
  #recallRules { display: flex; flex-direction: column; gap: var(--gap-small); }
  .callout.rule { flex-wrap: wrap; } .callout.rule .does { flex: 1 1 320px; min-width: 0; font-size: var(--font-body); color: #000; } .callout.rule .word { flex: none; width: 190px; font-size: var(--font-label); color: #000; }
  .callout.rule .word.open { color: #a33a00; } .callout.rule .word .since { display: block; opacity: .65; } .callout.rule details { flex-basis: 100%; margin: 0; font-size: var(--font-label); } .callout.rule details div { white-space: pre-line; user-select: text; overflow-wrap: anywhere; }
  .callout.rule .does a { color: inherit; font-weight: 700; } .callout.pointed { outline: 2px solid var(--selected); }
  .callout.rule.first .name, .callout.rule.first .does { font-size: var(--font-panel-heading); }
  @media (max-width: 700px) { .callout.rule .name, .callout.rule .word { width: 100%; } }
  .hint-line { font-size: var(--font-label); color: var(--panel-ink); opacity: .65; }
  .body-line { font-size: var(--font-body); color: var(--panel-ink); }
  .add-box { background: var(--tint); border: var(--outline); border-radius: var(--corner-radius); padding: var(--gap-small) var(--gap-medium); display: flex; gap: var(--gap-medium); align-items: flex-start; }
  .add-box input, .instruction-card textarea { flex: 1; font: inherit; font-size: var(--font-control); border: var(--outline); border-radius: var(--corner-radius); padding: var(--gap-small) var(--gap-small); }
  /* A list whose every second row is shaded, so a long one is followed across. */
  .alternating > :nth-child(even) { background: var(--alternate); }
  /* The Prompts page: a tier or team is its heading over its prompts in the order they run, each one line on one grid until it is pressed, so every column lines up down the page. */
  #promptSteps, .prompt-groups, #tryResult { display: flex; flex-direction: column; gap: var(--gap-medium); container: prompts / inline-size; } #promptSteps:empty, .prompt-groups:empty, #tryResult:empty { display: none; }
  /* Room at the edge of what scrolls for the i that hangs past a tier. */
  :has(> .prompt-tier > .std[data-information]) { padding: 0 var(--gap-medium) var(--gap-medium) 0; box-sizing: border-box; }
  .prompt-tier { flex: none; position: relative; padding: 0; font-size: var(--font-label); }
  .tier-band { border-radius: var(--corner-radius) var(--corner-radius) 0 0; display: flex; flex-wrap: wrap; align-items: center; gap: 0 var(--gap-medium); padding: 2px var(--gap-medium); background: var(--tint); } .tier-band .tier-name { font-size: var(--font-body); font-weight: 700; } .tier-band .tier-does { flex: 1 1 200px; font-size: var(--font-caption); } 
  .prompt-line { display: grid; grid-template-columns: 18px 180px minmax(0, 1fr) 84px 150px 150px 24px; align-items: center; gap: var(--gap-medium); padding: var(--gap-small) var(--gap-medium); cursor: pointer; } .prompt-line:hover { background-image: linear-gradient(var(--lift), var(--lift)); }
  /* The arrow stands over the line between a prompt and the one before it, so the order costs no height. */
  .prompt-place { position: relative; text-align: center; color: var(--panel-quiet); } .prompt + .prompt .prompt-place.runs::before { content: "\2193"; position: absolute; left: 0; right: 0; top: -1.35em; line-height: 1; font-size: var(--font-caption); color: var(--panel-ink); }
  .prompt-name { font-weight: 700; overflow-wrap: anywhere; } .prompt-does { font-size: var(--font-caption); } .prompt.off :is(.prompt-name, .prompt-does) { color: var(--panel-quiet); }
  .prompt-line label.dropdown > span { display: none; } .prompt-line select { width: 100%; min-width: 0; padding-block: 0; } .prompt-state { justify-self: center; color: var(--mark-good); } .prompt-state label.switch { color: var(--panel-ink); } .prompt.off .prompt-state { color: var(--panel-quiet); } .prompt-held { font-size: var(--font-caption); } .prompt-cost { text-align: right; font-size: var(--font-caption); }
  @container prompts (max-width: 800px) { .tier-band .tier-does { order: 1; flex-basis: 100%; } .tier-band > [data-tier] { margin-left: auto; } .prompt-state { justify-self: end; } .prompt-line { grid-template: "place name state caret" auto "none does does does" auto "none size cost cost" auto / 18px minmax(0, 1fr) auto 24px; row-gap: 2px; } .prompt-place { grid-area: place; } .prompt-name { grid-area: name; } .prompt-does { grid-area: does; } .prompt-state { grid-area: state; } .prompt-size { grid-area: size; } .prompt-cost { grid-area: cost; } .prompt-line [data-open] { grid-area: caret; } }
  .prompt-inside { display: flex; flex-direction: column; gap: var(--gap-small); padding: 0 var(--gap-medium) var(--gap-small) calc(18px + 2 * var(--gap-medium)); } .prompt-inside:not(:has(> .prompt-keys, > .says:not(:empty), [data-side=answer]:not([hidden]))) { display: none; }
  .prompt-keys { display: flex; flex-wrap: wrap; align-items: center; gap: var(--gap-small); min-height: 24px; } .prompt-keys > .prompt-facts { margin-left: auto; font-size: var(--font-caption); color: var(--panel-quiet); }
  /* The words alone take the whole width; how they will read while edited, and what they gave once tried, stand beside them where there is room. */
  .prompt-sides { display: grid; grid-template-columns: repeat(auto-fit, minmax(min(100%, 420px), 1fr)); gap: var(--gap-small) var(--gap-medium); } .prompt-sides:not(:has(> :not([hidden]))) { display: none; } .prompt-sides > div { display: flex; min-width: 0; }
  .prompt-box, .words-frame { box-sizing: border-box; overflow: auto; overscroll-behavior: contain; max-height: min(420px, 50vh); border: var(--outline); border-radius: var(--corner-radius); padding: var(--gap-small) var(--gap-medium); background: var(--field); font-size: var(--font-label); line-height: 1.4; } .prompt-box { flex: 1; min-width: 0; resize: none; } textarea.prompt-box { height: min(420px, 50vh); } .words-frame { width: 100%; margin-top: var(--gap-small); }
  .as-read { user-select: text; overflow-wrap: anywhere; } .as-read.rules { padding: 0; font-size: var(--font-label); line-height: inherit; } .as-read.rules > :first-child { margin-top: 0; } .as-read.rules .rule-heading { margin-top: var(--gap-medium); font-weight: 700; } .as-read.rules .rule-heading.level-1 { font-size: var(--font-panel-heading); } .as-read.rules .rule-heading.level-2 { font-size: var(--font-body); } .as-read.rules .rule-heading.level-3 { font-size: var(--font-label); }
  #configurePrompts :is(textarea, input) { font: inherit; font-size: var(--font-control); color: var(--control-ink); background: var(--field); border: var(--outline); border-radius: var(--corner-radius); padding: var(--gap-small); box-sizing: border-box; min-width: 0; } #configurePrompts [data-typed=name] { flex: 0 1 260px; } #configurePrompts [data-typed=because] { width: 100%; margin-top: var(--gap-small); }
  #promptTry { flex: none; display: flex; flex-wrap: wrap; align-items: center; gap: var(--gap-small); } #tryWords { flex: 1 1 260px; resize: vertical; } #tryStatus { flex: 0 0 100%; font-size: var(--font-label); } #tryStatus:empty { display: none; }
  /* The models' legend keeps to the foot of the page while the boxes scroll behind it. */
  .model-sizes { flex: none; position: sticky; bottom: 0; z-index: 2; margin-top: auto; padding-top: var(--gap-small); background: var(--panel); display: flex; flex-wrap: wrap; align-items: center; gap: var(--gap-small); } .model-sizes:empty { display: none; }
  .prompt-gave-heading { display: flex; justify-content: space-between; gap: var(--gap-medium); font-weight: 700; } .step-spend { font-weight: 400; }
  .step-lanes.two { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: var(--gap-medium); }
  .step-pills { display: flex; flex-direction: column; align-items: flex-start; gap: var(--gap-small); }
  .prompt-tier .version { position: relative; padding-right: 34px; overflow-wrap: anywhere; display: flex; flex-direction: column; align-items: flex-start; gap: var(--gap-small); min-height: 24px; } .prompt-tier .version + .version { border-top: var(--outline); padding-top: var(--gap-small); margin-top: var(--gap-small); } .prompt-tier .version > [data-caret] { position: absolute; top: var(--gap-small); right: var(--gap-small); }
  .prompt-foot { flex-basis: 100%; display: flex; flex-wrap: wrap; gap: var(--gap-small); align-items: center; } .prompt-foot > span:first-child { flex: 1 1 200px; min-width: 0; overflow-wrap: anywhere; } .try-result { padding: var(--gap-small) var(--gap-medium); }
  .prompt-tier .prompt-changed { padding: 0 0 var(--gap-small); margin-bottom: var(--gap-small); border-bottom: var(--outline); }
  .prompt-tier :is(.gave, .step-adds) { white-space: pre-wrap; user-select: text; overflow-wrap: anywhere; } .prompt-tier .version .out { color: var(--mark-bad); } .prompt-tier .version .in { color: var(--mark-good); }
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
  .pill.pending { opacity: .55; background: var(--tint); }
  /* The Popup Primitive: over the page, which stands still and dim behind it, in one box that holds its name, its x, what was put in it and any buttons at its foot.
     Only what is inside scrolls, so the name and the x are always there. */
  .popup { box-sizing: border-box; max-width: 96vw; max-height: 96vh; margin: auto; padding: 0; border: 0; background: transparent; color: var(--panel-ink); overflow: hidden; } .popup::backdrop { background: rgba(10, 20, 35, .75); }
  .popup-box { box-sizing: border-box; max-width: 100%; max-height: 96vh; display: flex; flex-direction: column; background: var(--field); border: var(--outline); border-radius: var(--corner-radius); } .popup.wide .popup-box { width: min(1280px, 92vw); }
  .popup-heading { flex: none; display: flex; align-items: center; gap: var(--gap-medium); padding: var(--gap-medium) var(--gap-medium) var(--gap-medium) var(--gap-large); font-size: var(--font-panel-heading); } #popupClose { margin-left: auto; } #popupClose:not(:hover, :focus-visible) { background: transparent; border-color: transparent; color: inherit; } #popupName { min-width: 0; overflow-wrap: anywhere; }
  #popupKeys { display: flex; flex-wrap: wrap; } .popup-heading > :empty { display: none; }
  #popupInside { min-height: 0; overflow: auto; overscroll-behavior: contain; padding: 0 var(--gap-large) var(--gap-large); } #popupFoot { flex: none; display: flex; flex-wrap: wrap; gap: var(--gap-small); padding: var(--gap-medium) var(--gap-large); border-top: 1px solid var(--panel-line); } #popupFoot:empty { display: none; }
  /* A photo is its own white card, and the x stands on that card's edge. */
  .popup.of-photo .popup-box { background: #fff; border: 0; --panel-ink: #1b2738; color: #1b2738; } .popup.of-photo .popup-heading { padding: var(--gap-small); } .popup.of-photo #popupName { display: none; } .popup.of-photo #popupInside { padding: 0; } .popup.of-photo .photo { padding-top: 0; box-shadow: none; }

  /* Locations expand to what they hold and collapse again, one indent a level. */
  .locations details { margin-left: 14px; }
  .locations > details { margin-left: 0; }
  .locations summary { cursor: pointer; padding: 2px 0; font-size: var(--font-body); }
  .locations .leaf { margin-left: 28px; font-size: var(--font-body); padding: 1px 0; }
  .locations .count { color: var(--panel-quiet); font-size: var(--font-label); }
  table.tree input.rate { width: 70px; text-align: right; font: inherit; }
  .tabs button { background: transparent; color: var(--panel-quiet); border: 0; border-bottom: 2px solid transparent; border-radius: 0; padding: var(--gap-small) 2px; font-size: var(--font-body); }
  .tabs button { display: inline-flex; align-items: center; gap: var(--gap-small); white-space: nowrap; } .tabs .drawn { width: 14px; height: 14px; flex: none; opacity: .8; }
  .tabs button.current { color: var(--panel-ink); font-weight: 400; border-bottom-color: var(--accent); }
  table.tree td.actions { white-space: nowrap; text-align: right; }
  table.tree textarea { width: 100%; box-sizing: border-box; min-height: 60px; font: inherit; }
  #notes { font-size: var(--font-body); color: var(--panel-quiet); margin: 0; }
  .popover { position: fixed; top: 52px; right: 24px; width: 380px; max-height: 70vh; overflow: auto; z-index: 10; background: var(--field); color: var(--control-ink); border: var(--outline); border-radius: var(--corner-radius); padding: var(--gap-medium) var(--gap-medium); box-shadow: 0 6px 24px rgba(0,0,0,.35); }
  .popover > .panel-title { display: flex; justify-content: space-between; align-items: center; gap: var(--gap-small); }
  /* What an i opens, in the popup: wide over the page on a desk, the whole window on a phone. */
  .information { display: flex; flex-direction: column; gap: var(--gap-medium); }
  .information a { color: var(--link); font-size: var(--font-label); }
  #informationDiagram { width: 100%; height: calc(100vh - 260px); min-height: 260px; border: 0; background: var(--surface); }
  /* The i: white in a small round dark badge of its own, so it reads the same on a metal, a white box and the page. */
  .std[data-information] { width: 18px; height: 18px; padding: 0; justify-content: center; border: 0; border-radius: 50%; background: #0f1b2d; color: #fff; } .std[data-information] > .drawn { width: 16px; height: 16px; } .std[data-information]:is(:hover, :focus-visible) { background: var(--button); }
  .rule-picture { display: grid; grid-template-columns: 215px minmax(0, 1fr); gap: var(--gap-large); align-items: start; font-size: var(--font-body); line-height: 1.4; user-select: text; }
  .rule-box { border: 2px solid; border-radius: var(--corner-radius); padding: var(--gap-medium) var(--gap-large); display: flex; flex-direction: column; gap: var(--gap-medium); } .rule-title { display: flex; align-items: center; gap: var(--gap-small); font-size: var(--font-panel-heading); } .rule-title > .pill { order: -1; }
  .rule-rows { display: flex; flex-direction: column; gap: var(--gap-medium); min-width: 0; } .rule-says { font-size: var(--font-panel-heading); } .rule-said { border-left: 3px solid var(--link); background: var(--tint); padding: var(--gap-small) var(--gap-medium); }
  .rule-row { display: grid; grid-template-columns: minmax(0, 5fr) 20px minmax(0, 5fr) 20px minmax(0, 6fr); gap: var(--gap-small); align-items: center; } .rule-sides { color: var(--panel-quiet); font-size: var(--font-label); } .rule-way { text-align: center; color: var(--panel-quiet); }
  .rule-cell { border: 1px solid var(--panel-quiet); border-radius: var(--corner-radius); padding: var(--gap-small) var(--gap-medium); white-space: pre-line; overflow-wrap: anywhere; } .rule-cell.left-out { border-style: dashed; color: var(--panel-quiet); }
  .rule-ends { border-top: 1px solid var(--panel-line); padding-top: var(--gap-medium); }
  /* A table: AG Grid Community, every table on the web drawn through dataTable, its headings its filters as the desktop's HeaderFilter is. */
  .data-table { height: 100%; }
  /* When the page last read Eve, ghost text at the foot of every page, the same way on each. */
  .updated { display: none; }
  /* eve's goal under her mark, as the owner set it; a goal to argue over time, so it is one line of the page and nothing reads it. */
  #nav .motto { font-size: var(--font-body); color: var(--ink-strong); text-align: center; white-space: normal; max-width: 140px; margin: 0 auto var(--gap-medium); }
  /* A box on Surface takes Surface's ink, even inside a blue box whose words are white, so its words follow Dark or Light. */
  .test-box, .tpill, .pill, .timeline, .hf-pop, tr.chosen td, .log-detail, .badge-hang, .qs-row, .widget-picker,
  .subject-head, .white-box, .prompt-box, .words-frame, .add-box, .answer-card .bubble {
    --panel-ink: var(--surface-ink); --panel-quiet: var(--surface-quiet); --panel-line: var(--control-line); color: var(--panel-ink);
  }
  /* A pale box keeps the dark ink in Dark and Light alike, since its own colour does not change with them. */
  .tier-Tin, .tier-Bronze, .tier-Silver, .tier-Gold, .tpill.packed-instruction, .tpill.packed-chunk, .tpill.packed-conversation, .tpill.packed-prompt, .tpill.copied, .location-pill, .exclusion-area.excluded,
  .exclusion-area.proposed, .contest-box, .callout, .instruction-card, .rules .match {
    --panel-ink: #1b2738; --panel-quiet: #5b6b80; --panel-line: var(--control-line); --link: #0f4c93; color: var(--panel-ink);
  }
  /* What is pressed takes Selected and white ink, a queue item and its subject's heading as a question set is. */
  .qs-row.set.chosen, .subject-head.chosen, .pill-full.chosen { --panel-ink: #fff; --panel-quiet: #c8d6e8; --mark-good: #8fe0b0; --mark-late: #f2c063; --mark-bad: #ffa9a0; color: #fff; }
  /* A diagram is fitted to its box and scrolls inside it, so it never runs past the page's edge or fold; it sits on Surface, not a white sheet. */
  #diagramView { min-width: 0; min-height: 0; width: 100%; border: none; background: var(--surface); }
  /* Every box, panel, widget, card, button and field is outlined by the one --outline, as every pill is, so they read alike on every page. */
  .panel, .card, .toolbar, .widget-picker, .grid-stack-item-content, .test-box, .white-box, button.std, .toolbar button, .toolbar select, .toolbar input, .detail-field input, .detail-field select, .detail-field textarea, .comment-box { border: var(--outline); }
  /* On a phone the page takes the whole width, and Menu puts the side bar in its place until a page is picked.
     decision-a-small-screen-shows-one-thing-at-a-time */
  #menuButton { display: none; font-size: var(--font-control); color: var(--ink-strong); padding: var(--gap-small) 0; }
  @media (max-width: 700px) {
    #menuButton { display: block; }
    main { padding: var(--gap-medium) var(--gap-small); }
    .shell { grid-template-columns: minmax(0, 1fr); }
    .shell > #nav, .shell.menu-open > .page { display: none; }
    .shell.menu-open > #nav { display: flex; }
    /* A heading keeps a finger's height whatever its words' size. */
    #nav .group, #nav a.top { min-height: 40px; box-sizing: border-box; }
    .tabs, .cassette { flex-wrap: nowrap; overflow-x: auto; max-width: 100%; }
    .tabs button, .cassette button { flex: none; }
    .toolbar label.filter, .search-field, .toolbar .at-right, .toolbar input, .test-row input, .filter-control { max-width: 100%; min-width: 0; box-sizing: border-box; }
    .test-row { flex-wrap: wrap; }
    /* A phone stacks the widgets, so there are no columns to choose. */
    .dashboard-add label.filter { display: none; }
    /* What stands side by side on a desk stands one over the other. */
    .panels, .exclusion-add, .question-cards { grid-template-columns: minmax(0, 1fr); }
    .words-body, .graph-page { grid-template-columns: minmax(0, 1fr); grid-template-rows: minmax(0, 3fr) minmax(0, 2fr); }
    .graph-page.collapsed { grid-template-columns: minmax(0, 1fr); grid-template-rows: minmax(0, 1fr) auto; } .graph-side-name { writing-mode: horizontal-tb; }
    #graphCollapse .drawn { transform: rotate(90deg); } .graph-page.collapsed #graphCollapse .drawn { transform: rotate(270deg); }
    /* The Queue's list, and in its place the item pressed, until it is closed. */
    .queue-split:has(> .queue-detail:not([hidden])) { grid-template-columns: minmax(0, 1fr); }
    .popup:not(.of-photo), .popup:not(.of-photo) .popup-box { width: 100vw; max-width: 100vw; height: 100dvh; max-height: 100dvh; } .popup:not(.of-photo) .popup-box { border: 0; border-radius: 0; }
    /* A finger's reach past the i itself, which stays as small as on a desk. */
    .std[data-information]::after { content: ""; position: absolute; inset: -8px; } .page > .std[data-information] { right: 0; }
    /* An example reads down a phone: what was said, what is made of it, and what comes of it. */
    .rule-picture { grid-template-columns: minmax(0, 1fr); } .rule-row { grid-template-columns: minmax(0, 1fr); padding-bottom: var(--gap-medium); border-bottom: 1px solid var(--panel-line); } .rule-sides, .rule-way { display: none; }
    .queue-split > .splitter, .queue-split:has(.detail-head) > .panel:first-child, .queue-split > .queue-detail:not(:has(.detail-head)) { display: none; }
  }
</style>
__BORROWED__
</head>
<body>
<header><div class="left"><span data-button="menuButton"></span><div class="brand"><div class="name"><h1>eve</h1></div><div class="build"><span data-button="buildLink"></span><span id="headerUpdated"></span></div></div></div><div class="corner"><div class="who"><span data-button="person"></span></div></div></header>
<div id="personMenu" class="popover menu" hidden><span data-button="signOut"></span></div>
<div id="whatsNewPopover" class="popover" hidden><div class="panel-title"><span>What's New</span><span data-button="whatsNewClose"></span></div><div id="whatsNewList"></div></div>
<main>
  <div id="signedOut" hidden>
    <p>Sign in with your Microsoft Entra account, from the upper right.</p>
  </div>
  <div id="signedIn" class="shell" hidden>
    <nav id="nav" class="side-bar"></nav>
    <section id="page-dashboard" class="page" hidden>
      <div class="dashboard-add"><span data-filter="dashboardColumns"></span><span data-button="dashboardAdd"></span><span data-refresh="dashboardRefresh" data-what="every widget"></span></div>
      <div class="widget-picker" id="widgetPicker" hidden></div>
      <div class="grid-stack fill" id="dashboard"></div>
      <div class="updated" data-updated></div>
    </section>
    <section id="page-queue" class="page" hidden>
      <div class="toolbar"><span data-cassette="queueStates"></span></div>
      <div class="toolbar">
        <span data-button="queueAdd"></span>
        <span data-filter="queueSort"></span><span data-filter="queueTimeFilter"></span><span data-filter="queueApprovedFilter"></span>
      </div>
      <div class="queue-split fill" id="queueSplit"><div class="panel fill scroll"><div id="queueRows" class="queue-list"></div></div><div class="splitter" id="queueSplitter" title="Drag to make the details wider or narrower" hidden></div><div class="panel fill scroll queue-detail" id="queueDetail" hidden></div></div>
      <div class="table-footer search-strip"><span data-search="queueSearch"></span><span class="status" id="queueStatus"></span><span data-refresh="queueRefresh" data-what="your queue"></span></div>
      <div class="updated" data-updated></div>
      <span data-information-place="Queue"></span>
    </section>
    <section id="page-metadata" class="page" hidden>
      <div data-tabs="metadataTabs"></div>
      <div class="page-part fill" id="metadataWords">
        <div class="toolbar"><span data-filter="lexiconChoice"></span>
          <span data-button="lexiconDownload"></span><span data-button="lexiconStage"></span><span data-button="lexiconImport"></span><span class="status" id="lexiconStatus"></span>
          <span data-button="lexiconSources"></span></div>
        <div class="words-body fill">
          <div class="words-frame"><div class="fill" id="wordsTable"></div></div>
          <div class="words-pane" id="wordsPane"></div>
        </div>
        <div class="table-footer search-strip"><span data-search="wordsSearch"></span><span class="status" id="wordsStatus"></span><span data-pager="words" data-back="Previous" data-on="Next"></span></div>
      </div>
      <div class="page-part fill scroll" id="metadataLocations" hidden>
        <div class="toolbar"><span data-button="locationsSources"></span></div>
        <div class="body-line quiet-line" id="locationsStatus"></div>
        <div id="locationsTree" class="location-lines"></div>
      </div>
      <div class="page-part fill" id="metadataNames" hidden>
        <div class="lead">Names are a kind of noun: a capitalized word no lexicon knows as anything but a name, found in your own transcripts. Press Not a Name on an ordinary word that is here by mistake; it joins the Exclusions and leaves the graph.</div>
        <div class="body-line quiet-line" id="namesStatus"></div>
        <div class="fill" id="namesTable"></div>
      </div>
      <div class="page-part fill scroll" id="metadataExclusions" hidden>
        <div class="lead">Words fnParse leaves untagged whatever the lexicons say, so they never become a node or an edge: a shout, a stray letter, anything ridiculous. One already on the graph leaves it at once. Found as they come; each row says who excluded it and why, and Include brings it back whole.</div>
        <div class="exclusion-add"><input id="exclusionsWord" placeholder="A word"><input id="exclusionsReason" placeholder="Why it is out, in plain words"><span data-button="exclusionsAdd"></span></div>
        <div class="lead" id="metadataStatus"></div>
        <div class="exclusion-heading">Excluded</div>
        <div class="exclusion-area excluded" id="exclusionsExcluded"></div>
        <div class="exclusion-heading-row"><span class="exclusion-heading">Proposed from the build's own lexicons</span><span data-button="exclusionsEvery"></span></div>
        <div class="exclusion-area proposed" id="exclusionsProposed"></div>
      </div>
      <div class="page-part fill scroll" id="metadataDictionary" hidden>
        <div class="lead">Words of your own, left as you type them. A word here is never corrected; press one to take it out.</div>
        <div class="toolbar"><input id="dictionaryWord" placeholder="A word" aria-label="A word to add"><span data-button="dictionaryAdd"></span><span class="status" id="dictionaryStatus"></span></div>
        <div class="exclusion-area" id="dictionaryWords"></div>
      </div>
      <div class="updated" data-updated></div>
    </section>
    <section id="page-packing" class="page" hidden>
      <div class="page-part fill scroll" id="configurePacking">
        <div class="lead">How Enrich chooses the memories packed into every prompt after your words. A switch saves when it is pressed, a slider at Save, and both apply from the next transcript.</div>
        <div class="blue-box"><div class="box-head"><span class="title">Packing</span><span data-button="packingSave"></span></div>
          <div class="white-box"><div id="packingSettings"></div><div class="hint-line" id="packingHistory"></div><div class="body-line" id="packingStatus"></div></div></div>
      </div>
      <div class="updated" data-updated></div>
    </section>
    <section id="page-rules" class="page" hidden>
      <div class="page-part fill scroll">
        <div class="lead">Everything that decides which memories come back, read from what runs. A rule taken off this list stops acting. A number you can set opens it on Packing.</div>
        <div class="blue-box"><div class="box-head"><span class="title">Rules</span></div>
          <div class="white-box"><div id="recallRules"></div><div class="body-line" id="recallRulesStatus"></div></div></div>
      </div>
      <div class="updated" data-updated></div>
    </section>
    <section id="page-prompts" class="page" hidden>
      <div class="page-part fill scroll prompts-part" id="configurePrompts">
        <div data-tabs="promptTabs"></div>
        <div id="promptTry"><textarea id="tryWords" rows="1" maxlength="20000" placeholder="Type something, as you would say it to eve, to see what each prompt does with it. Nothing is kept." aria-label="Words to try"></textarea><span data-button="tryRun"></span><span id="tryStatus" role="status"></span></div>
        <div id="promptSteps"></div>
        <div id="tryResult"></div>
        <div class="prompt-groups" id="promptGroups"></div>
        <div class="body-line" data-prompts-status></div>
        <div class="model-sizes"></div>
      </div>
      <div class="updated" data-updated></div>
      <span data-information-place="Prompts"></span>
    </section>
    <section id="page-instructions" class="page" hidden>
      <div class="page-part fill scroll">
        <div class="lead" id="instructionsStatus" hidden></div>
        <div class="add-box"><input id="newInstruction" placeholder="A new instruction, said as you would say it to her"><span data-menu="newInstructionFor"></span><span data-button="addInstruction"></span></div>
        <div id="instructionList"></div>
      </div>
      <div class="updated" data-updated></div>
    </section>
    <section id="page-users" class="page" hidden>
      <div class="toolbar"><span>Everybody who has used eve, the latest first</span><span data-button="addUserOpen"></span></div>
      <div class="test-box" id="addUserBox" hidden><div class="test-title">Makes an account for someone new and lets them use eve. The one-time password is shown here once and never kept</div><div class="test-row"><input id="addUserName" placeholder="The account's name before the @, such as alex-phone"><input id="addUserDisplayName" placeholder="The name shown, optional"><span data-button="addUserRun"></span></div><div id="addUserResult" class="test-result"></div></div>
      <div class="panel fill" id="usersTable"></div>
      <div class="table-footer"><span class="status" id="usersStatus"></span></div>
      <div class="updated" data-updated></div>
      <span data-information-place="Users"></span>
    </section>
    <section id="page-purge" class="page" hidden>
      <div class="page-part fill scroll">
        <div class="lead">Empties your own recorded rows, one kind at a time, and nobody else's. The tables, functions and what a deploy seeds all stay. This cannot be undone.</div>
        <div class="blue-box deletes"><div class="box-head"><span class="title">Purge</span><span data-button="purgeRun"></span></div>
          <div class="white-box"><div id="purgeKinds"></div>
            <div class="body-line" id="purgeStatus"></div></div></div>
      </div>
      <div class="updated" data-updated></div>
    </section>
    <section id="page-benchmarks" class="page" hidden>
      <div data-tabs="benchmarkTabs"></div>
      <div class="page-part fill" id="benchmarkSets">
        <div class="toolbar"><span data-button="benchmarkDownload"></span><span data-button="benchmarkImport"></span><span data-button="benchmarkStage"></span><span data-refresh="benchmarksRefresh" data-what="the benchmarks"></span><span data-button="benchmarkSources"></span></div>
        <div class="lead" id="benchmarksStatus">Download a set, then import it into Data Explorer and stage it. Oracle is the smallest; start there.</div>
        <div class="fill scroll" id="benchmarkGroups"></div>
      </div>
      <div class="page-part fill" id="benchmarkQuestions" hidden>
        <div class="toolbar"><span data-filter="questionsFlavor"></span>
          <span data-checkbox="questionsUncontested"></span><span data-checkbox="questionsContested"></span></div>
        <div class="fill scroll"><div class="question-cards" id="questionCards"></div></div>
        <div class="table-footer search-strip"><span data-search="questionsSearch"></span><span class="status" id="questionsStatus"></span><span data-pager="questions" data-back="Previous" data-on="Next"></span><span data-refresh="questionsRefresh" data-what="the questions"></span></div>
      </div>
      <div class="page-part fill" id="benchmarkQuestionSets" hidden>
        <div class="set-line"><span data-menu="questionSetsFlavor"></span><span data-menu="questionSetsVersion"></span>
          <span data-button="questionSetsNew"></span>
          <span data-refresh="questionSetsRefresh" data-what="the question sets"></span></div>
        <div class="question-sets fill"><div class="scroll" id="questionSetsTable"></div><div class="question-sets-right"><div id="questionSetsBars"></div><div class="question-set-detail scroll" id="questionSetDetail"></div></div></div>
        <div class="table-footer"><span class="status" id="questionSetsStatus"></span></div>
      </div>
      <div class="updated" data-updated></div>
    </section>
    <section id="page-evaluations" class="page" hidden>
      <div data-tabs="evaluationTabs"></div>
      <div class="page-part fill" id="evaluationsListPart">
      <div class="toolbar">
        <span data-button="evaluationsNew"></span>
        <span data-refresh="evaluationsRefresh" data-what="the evaluations"></span>
        <span class="status" id="evaluationsStatus"></span>
      </div>
      <div class="panel" id="evaluationsDetail" hidden></div>
      <div class="panel fill scroll" id="evaluationsList"></div>
      </div>
      <div class="page-part fill" id="evaluationsRunPart" hidden>
        <div class="toolbar"><span class="status" id="runStatus">Press a finished run's Detail on Evaluations to read it here.</span></div>
        <div class="fill scroll" id="runContent"></div>
      </div>
      <div class="page-part fill scroll prompts-part" id="evaluationsPrompts" data-prompts-of="Evaluations" hidden></div>
      <div class="updated" data-updated></div>
    </section>
    <section id="page-memory" class="page" hidden>
      <div data-tabs="memoryTabs"></div>
      <div class="page-part fill" id="opRaw" hidden>
        <div class="panel fill scroll" id="rawList"></div>
        <div class="table-footer search-strip"><span data-search="rawSearch"></span><span class="status" id="rawStatus"></span><span data-pager="raw"></span><span data-refresh="rawRefresh" data-what="the transcripts"></span></div>
      </div>
      <div class="page-part fill" id="opSpike" hidden>
        <div class="fill flow-view" id="statisticsView" hidden></div><div class="fill flow-view" id="spikeView"></div>
        <div class="turn" id="spikeTimes"></div>
        <div id="spikeFoot"><form id="spikeSaying"><input id="spikeSay" class="filter-control" maxlength="20000" autocomplete="off" placeholder="Try something, as you would say it to eve" aria-label="Words to try"><span data-button="spikeTry"></span><span data-button="spikeBack"></span></form>
        <div class="table-footer"><span class="status" id="statisticsStatus" hidden></span><span class="status" id="spikeStatus"></span><span id="spikePager"><span data-pager="spike"></span></span><span data-refresh="spikeRefresh" data-what="the transcript"></span></div></div>
      </div>
      <div class="page-part fill" id="opButterflies" hidden>
        <div class="panel fill" id="butterfliesTable"></div>
        <div class="table-footer"><span class="status" id="butterfliesStatus" role="status"></span><span data-refresh="butterfliesRefresh" data-what="what you turned down"></span></div>
      </div>
      <div class="page-part fill" id="opCache" hidden>
        <div class="panel fill" id="cacheTable"></div>
        <div class="table-footer"><span class="status" id="cacheStatus"></span><span data-pager="cache"></span></div>
        <div class="test-box"><div class="test-title">Test: check_cache</div><div class="test-row"><input id="cacheCheckText" placeholder="A text, such as a noun or a location"><span data-button="cacheCheck"></span></div><div id="cacheCheckResult"></div></div>
      </div>
      <div class="updated" data-updated></div>
    </section>
    <section id="page-graph" class="page" hidden>
      <div class="page-part fill graph-page" id="opGraph">
        <div class="graph-stage"><iframe id="graphFrame" title="Graph" sandbox="allow-scripts"></iframe><div class="graph-status" id="graphStatus">Not read yet.</div>
          <div class="graph-overlay" id="graphOverlay"><div><div class="title" id="graphOverlayTitle">Not read yet</div><div id="graphOverlayDetail">Select Go to read the graph.</div></div></div></div>
        <div class="graph-side" id="graphSide"><span data-button="graphCollapse"></span><div class="graph-side-name" id="graphSideName">Filters</div>
          <div class="graph-side-content" id="graphSideContent">
            <div class="graph-selection" id="graphSelection"></div>
            <div class="graph-rule"></div>
            <div class="graph-kinds" id="graphKinds"></div>
            <div class="graph-frequent"><div class="panel-title">Most Frequent</div><div class="bars"><div class="chart" id="graphFrequent"></div></div></div>
          </div></div>
      </div>
      <div class="table-footer search-strip"><span data-search="graphSearch"></span><label class="graph-hops">Hops<input id="graphHops" type="number" min="1" step="1" value="1" title="Hops: how far from the matched nodes to draw. 1 is direct connections, 2 is the neighbourhood. The walk reaches the &quot;user&quot; node but does not cross it, because it touches most of the graph."></label><span class="status" id="graphSearchLine" hidden></span><span data-button="graphGo"></span></div>
    </section>
    <section id="page-code" class="page" hidden>
      <div class="lead">My own code as I know it: what each piece is called, what it does and what it calls. Rebuilt at every update.</div>
      <div class="panel fill" id="codeTable"></div>
      <div class="table-footer"><span class="status" id="codeStatus"></span></div>
      <div class="updated" data-updated></div>
    </section>
    <section id="page-photos" class="page" hidden>
      <div class="fill scroll photo-cards" id="photoCards"></div>
      <div class="test-box"><div class="test-title">Test: add_photo</div>
        <div class="test-row"><input id="photoFile" type="file" accept="image/jpeg" hidden><span data-button="photoChoose"></span><span id="photoChosen" class="status"></span><input id="photoDescription" placeholder="What is going on in it"></div>
        <div class="test-row"><input id="photoPeople" placeholder="People, a comma between"><input id="photoPets" placeholder="Pets, a comma between"><input id="photoPlace" placeholder="Where"><input id="photoTaken" placeholder="When, such as 2026-12-20, if the camera did not say"><span data-button="photoAdd"></span></div>
        <div id="photoAddResult" class="test-result"></div></div>
      <div class="table-footer search-strip"><span data-search="photosSearch"></span><span class="status" id="photosStatus"></span><span data-button="photosMore"></span><span data-refresh="photosRefresh" data-what="your photos"></span></div>
      <div class="updated" data-updated></div>
    </section>
    <section id="page-documents" class="page" hidden>
      <div data-tabs="documentsTabs"></div>
      <div class="page-part fill" id="storageDirectories">
        <div class="lead">This is the plan for where your files will go, not your files: there are none to show until Hearth holds them.</div>
        <div class="panel fill" id="storageDirectoriesTable"></div>
        <div class="table-footer"><span class="status" id="storageDirectoriesStatus"></span><span data-button="storageAddPhoto"></span></div>
      </div>
      <div class="page-part fill" id="storageRules" hidden>
        <div class="panel fill" id="storageRulesTable"></div>
        <div class="table-footer"><span class="status" id="storageRulesStatus"></span></div>
      </div>
      <div class="updated" data-updated></div>
    </section>
    <section id="page-hearth" class="page" hidden>
      <div class="toolbar"><span data-refresh="hearthRefresh" data-what="how Hearth is"></span><span class="status" id="hearthStatus"></span></div>
      <div class="blue-box"><div class="box-head"><span class="title">Hearth</span><span data-button="hearthSwitch"></span></div>
        <div class="white-box"><div id="hearthFacts"></div></div></div>
      <div class="panel fill"><div class="panel-title">Files</div><div class="fill" id="hearthFiles"></div></div>
      <div class="table-footer"><span class="status" id="hearthFilesStatus"></span></div>
      <div class="updated" data-updated></div>
      <span data-information-place="Hearth"></span>
    </section>
    <section id="page-activity" class="page" hidden>
      <div data-tabs="activityTabs"></div>
      <div class="page-part fill" id="activityRuns">
      <div class="toolbar"><span data-refresh="activityRefresh" data-what="what Data Factory runs"></span><span class="status" id="activityStatus"></span></div>
      <div class="panel activity-chart"><div class="panel-title">Last 24 Hours</div><div class="chart" id="activityChart"></div></div>
      <div class="panel activity-jobs"><div class="panel-title">Data Factory</div><div class="queue-list" id="activityJobs"></div></div>
      <div class="panel fill"><div class="panel-title">What Each Run Did, Last 7 Days</div><div class="fill" id="activityTable"></div></div>
      </div>
      <div class="page-part fill scroll prompts-part" id="activityPrompts" data-prompts-of="Team" hidden></div>
      <div class="updated" data-updated></div>
    </section>
    <section id="page-sources" class="page" hidden>
      <div class="toolbar"><span data-refresh="sourcesRefresh" data-what="every source"></span><span class="status" id="sourcesStatus"></span></div>
      <div class="panel fill" id="sourcesTable"></div>
      <div class="updated" data-updated></div>
    </section>
    <section id="page-journal" class="page" hidden>
      <div class="toolbar"><span data-refresh="journalRefresh" data-what="eve's journal"></span><span class="status" id="journalStatus"></span></div>
      <div class="fill scroll rules" id="journalView"></div>
      <div class="updated" data-updated></div>
    </section>
    <section id="page-decisions" class="page" hidden>
      <div class="toolbar"><span data-refresh="decisionsRefresh" data-what="every decision"></span><span class="status" id="decisionsStatus"></span></div>
      <div class="panel fill" id="decisionsTable"></div>
      <div class="log-detail"><div class="log-detail-head"><span id="decisionHeading">Press a decision to read it whole here, and again to collapse it.</span><span data-button="decisionClose"></span></div>
        <div class="log-detail-facts" id="decisionFacts"></div><div class="rules" id="decisionText"></div></div>
      <div class="updated" data-updated></div>
    </section>
    <section id="page-documentation" class="page" hidden>
      <div data-tabs="documentationTabs"></div>
      <div class="fill scroll rules" id="rulesView"></div>
      <div class="fill" id="tablesRows" hidden></div>
      <div class="fill" id="functionsRows" hidden></div>
      <div class="table-footer search-strip"><span data-search="documentationSearch"></span><span class="status" id="rulesStatus"></span><span data-refresh="rulesRefresh" data-what="this page"></span></div>
    </section>
    <section id="page-interface" class="page" hidden>
      <div data-tabs="interfaceTabs"></div>
      <div class="toolbar"><span data-cassette="spacingSteps"></span><span data-cassette="cornerSteps"></span><span data-cassette="outlineSteps"></span><span class="status" id="interfaceStatus"></span></div>
      <div class="fill scroll" id="interfaceView"></div>
    </section>
    <section id="page-diagram" class="page" hidden>
      <div class="toolbar"><span data-refresh="diagramRefresh" data-what="the diagrams"></span><span class="status" id="diagramStatus"></span></div>
      <div data-tabs="diagramTabs"></div>
      <iframe class="fill" id="diagramView" title="Diagram" sandbox="allow-scripts"></iframe>
      <div class="updated" data-updated></div>
    </section>
    <section id="page-logs" class="page" hidden>
      <div class="toolbar">
        <span data-cassette="logsViews"></span>
        <span data-button="logsCopy"></span>
        <span data-button="logsCopyErrors"></span>
        <span data-refresh="logsRefresh" data-what="the logs"></span>
      </div>
      <div class="deploy-runs" id="deployRuns" data-view-only="deploy" hidden></div>
      <div class="panel fill" id="deployTable" data-view-only="deploy" hidden></div>
      <div class="table-footer" data-view-only="deploy" hidden><span class="status" id="deployStatus"></span></div>
      <div class="panel fill" id="logsTable" data-view-not="deploy"></div>
      <div class="table-footer" data-view-not="deploy"><span class="status" id="logsStatus"></span><span data-switch="logsAuto"></span><span data-pager="logs"></span></div>
      <div class="log-detail" data-view-not="deploy"><div class="log-detail-head"><span id="logDetailHeading">Press a row to read it whole here.</span><span data-button="logDetailCopy"></span><span data-button="logDetailClose"></span></div>
        <div class="log-detail-facts" id="logDetailFacts"></div><div class="log-detail-text" id="logDetailText"></div></div>
      <div class="test-box" data-view-only="errors" hidden><div class="test-title">Test: triage_errors</div><div class="test-row"><span data-button="triageRun"></span></div><div id="triageResult" class="test-result"></div></div>
      <div class="updated" data-updated></div>
    </section>
    <section id="page-cost" class="page" hidden>
      <div data-tabs="costTabs"></div>
      <div class="toolbar">
        <span data-button="copy"></span>
        <span data-button="costSources"></span>
        <span data-refresh="costRefresh" data-what="what eve costs"></span>
        <span data-filter="range"></span>
        <span class="status" id="status"></span>
      </div>
      <div class="grid-stack fill" id="costSpend"></div>
      <div class="page-part fill" id="costPrices" hidden>
        <div class="panel fill"><div class="panel-title">Input Price per Million Tokens, Over Time</div><div class="chart" id="priceChart"></div></div>
        <div class="panel fill scroll"><table class="tree"><thead><tr><th>Model</th><th class="number">Input</th><th class="number">Cache Write</th><th class="number">Cache Read</th><th class="number">Output</th><th>Since</th><th></th></tr></thead><tbody id="priceRows"></tbody></table></div>
      </div>
      <div class="page-part fill" id="costStorage" hidden>
        <div class="panel fill"><div class="panel-title">Writes by Day, Last 14 Days</div><div class="chart" id="storageChart"></div></div>
        <div class="panel fill" id="storageRows"></div>
        <div class="table-footer"><span class="status" id="storageStatus"></span></div>
      </div>
      <div class="updated" data-updated></div>
    </section>
  </div>
</main>
<div id="correctedMenu" class="popover menu" hidden></div>
<dialog id="popup" class="popup"><div class="popup-box"><div class="popup-heading"><span id="popupName"></span><span id="popupKeys"></span><span data-button="popupClose"></span></div><div id="popupInside"></div><div id="popupFoot"></div></div></dialog>
<footer class="page-foot"><span data-cassette="colourSteps"></span><span data-slider="magnification"></span></footer>
<script data-file="contents">
// What the page holds beside its own code: the Graph tab's frame and the one a drawing opens in, each a whole page, and What's New, the releases of the
// build that deployed this page, newest first.
const GRAPH_PAGE = __GRAPHPAGE__;
const DIAGRAM_PAGE = __DIAGRAMPAGE__;
const WHATS_NEW = __WHATSNEW__;
// The one set of subject icons, a word's SVG each and a plain dot under the empty word.
const SUBJECT_ICONS = __SUBJECTICONS__;
</script>
<script data-file="first-pages">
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

// The kept token while it has a minute left, else none. One that does not say it was signed in here is from before a press counted for more than
// a chat's word, and is signed in once more. decision-four-actions-start-only-from-a-press-on-the-web-page
function token() {
  const kept = localStorage.getItem("maas.token");
  const claims = claimsOf(kept);
  return kept && claims.signed_in_from === "page" && (!claims.exp || claims.exp * 1000 > Date.now() + 60000) ? kept : null;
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
  if (result.isError) throw new Error(text || name + " failed and gave no reason");
  try { const value = JSON.parse(text); return value && value.output !== undefined ? value.output : value; } catch (error) { return text; }
}

async function callTool(name, args) {
  const result = await callRaw(name, args);
  const text = (result.content || []).filter(part => part.type === "text").map(part => part.text).join("");
  if (result.isError) throw new Error(text || name + " failed and gave no reason");
  let value = JSON.parse(text);
  if (value && value.output !== undefined) value = value.output;
  if (typeof value === "string") value = JSON.parse(value);
  return value;
}

// callTool for a list a person narrows as they type: once a newer read of the same tool has begun, an older one's answer or failure is let go
// unheard, so a slow answer to half a word never draws over the answer to the whole of it.
const newestReads = {};
async function callNewest(name, args) {
  const read = newestReads[name] = (newestReads[name] || 0) + 1;
  const heard = settle => value => read === newestReads[name] ? settle(value) : undefined;
  return new Promise((resolve, reject) => callTool(name, args).then(heard(resolve), heard(reject)));
}

// The Chart Primitive, the one way to draw numbers: bars, lines, parts of a whole, or small, for a box. A page says what to draw and never how, so the colors,
// the type, the rules, the legend and the rollover are each set once and every chart reads as one family.
function chartPrimitive(spec) { return { bars: barsChart, lines: linesChart, parts: partsChart, small: smallChart }[spec.kind](spec); }
// What every large one shares: words small and quiet, the legend beneath, and values on rules with no line of their own.
const chartLegend = (ink, more) => ({ position: "bottom", labels: { font: CHART_FONT, color: ink, boxWidth: 7, boxHeight: 7, padding: 10, ...more } });
const chartValues = (format, ink, rule, more) => ({ grid: { color: rule }, border: { display: false }, ticks: { font: CHART_FONT, color: ink, callback: value => format(value), maxTicksLimit: 5, ...more } });

// Every chart's one series order: a series named here keeps its colour on every chart, Anthropic orange and Azure blue wherever they appear,
// and any other series takes the next colour in order, so the biggest job is the same orange as the vendor that bills it.
// A chart draws on a canvas, which follows no style, so it reads each role's colour from the page when it is drawn.
function roleColour(role) { return getComputedStyle(document.documentElement).getPropertyValue("--" + role).trim(); }
const SERIES_COLORS = ["#EB6834", "#2A78D6", "#1BAF7A", "#EDA100", "#A66BD3", "#E87BA4", "#5BC0DE", "#9AA4AF"];
const NAMED_SERIES = { Anthropic: 0, Azure: 1, Worked: 2, Idle: 7, Other: 7, Added: 7, Closed: 2, Total: 1 };
const seriesColor = (name, index) => SERIES_COLORS[NAMED_SERIES[name] !== undefined ? NAMED_SERIES[name] : index % SERIES_COLORS.length];
// The Zoom slider: five positions, two steps either side of the default in the middle, setting the Magnification every font is a multiple of
// and kept in this browser alone.
const MAGNIFICATIONS = __MAGNIFICATIONS__;
function applyMagnification(step) {
  const kept = MAGNIFICATIONS[String(step)] !== undefined ? String(step) : "0";
  document.documentElement.style.setProperty("--magnification", String(MAGNIFICATIONS[kept]));
  $("magnification").value = kept;
  showSliderValue($("magnification"), Math.round(MAGNIFICATIONS[kept] * 100) + "%");
  magnifyGraphFrame();
  return kept;
}
// The Graph tab's frame is its own document, sealed off from this one, so the Zoom slider's setting is sent to it as a message.
function magnifyGraphFrame() {
  const frame = $("graphFrame");
  if (frame && frame.srcdoc) frame.contentWindow.postMessage({ magnification: getComputedStyle(document.documentElement).getPropertyValue("--magnification").trim() || "1" }, "*");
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
const AUTO_REFRESH_MILLISECONDS = 20000, DAY_MILLISECONDS = 86400000;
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
      ctx.font = `${options.font.size}px ${options.font.family}`; ctx.textBaseline = "middle";
      chart.data.datasets.forEach((dataset, datasetIndex) => chart.getDatasetMeta(datasetIndex).data.forEach((element, index) => {
        const value = dataset.data[index];
        if (!value) return;
        sums[index] += value;
        ends[index] = Math.max(ends[index] ?? element.x, element.x);
        const parts = chart.data.datasets.filter(other => other.data[index]).length;
        if (parts > 1 && element.x - element.base >= 44 && element.height >= 14) { ctx.fillStyle = dataset.ink || "#fff"; ctx.textAlign = "center"; ctx.fillText(options.format(value), (element.x + element.base) / 2, element.y + 1); }
      }));
      ctx.fillStyle = options.ink || roleColour("panel-ink"); ctx.textAlign = "left";
      chart.getDatasetMeta(0).data.forEach((element, index) => { if (ends[index] !== null) ctx.fillText(options.format(sums[index]), ends[index] + 4, element.y + 1); });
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

// One dataset a place in the stack, so each bar stands in its own order, its biggest at the bottom, whatever the bar beside it holds.
function rankedBars(series, days) {
  const bars = days.map((day, at) => series.map((line, index) => ({ name: line.name, value: line.values[at] || 0, color: seriesColor(line.name, index) })).sort((a, b) => b.value - a.value));
  return series.map((line, place) => ({ label: line.name, names: bars.map(bar => bar[place].name), data: bars.map(bar => bar[place].value), backgroundColor: bars.map(bar => bar[place].color) }));
}

// Bars: a bar a category, upright or sideways, its series stacked one against the next, each part labelled where it fits and the total past the bar's end.
// `ranked` stands the biggest at each bar's foot, a series may bring its own color and ink, `told` is each bar's own rollover heading, and a bar pressed hands its place to `onPick`.
function barsChart({ into, categories, series, format, ranked, horizontal, legend = true, axis = true, ink: given, font = CHART_FONT, told, onPick }) {
  // On a dark panel the chart's words take the panel's own ink.
  const ink = given || roleColour("panel-quiet"), total = line => line.values.reduce((sum, value) => sum + (value || 0), 0);
  const valueAxis = { ...chartValues(format, ink, given ? "rgba(255, 255, 255, .12)" : roleColour("panel-line"), { font }), display: axis, stacked: true };
  const categoryAxis = { stacked: true, grid: { display: false }, ticks: { font, color: ink, autoSkip: !onPick && !horizontal } };
  chartIn(into, {
    type: "bar",
    data: {
      labels: categories,
      datasets: (ranked ? rankedBars(series, categories) : series.map((line, index) => ({ label: line.name, ink: line.ink, data: line.values.map(value => value || 0), backgroundColor: line.color || seriesColor(line.name, index) })))
        .map(bars => ({ ...bars, borderWidth: 0, borderRadius: series.length > 1 ? 0 : 3, borderSkipped: false, maxBarThickness: 64 }))
    },
    options: {
      responsive: true, maintainAspectRatio: false, animation: false,
      indexAxis: horizontal ? "y" : "x",
      layout: { padding: horizontal ? { right: 56 } : { top: 14 } },
      onClick: onPick ? (event, elements) => { if (elements.length) onPick(elements[0].index); } : undefined,
      onHover: onPick ? (event, elements) => { event.native.target.style.cursor = elements.length ? "pointer" : "default"; } : undefined,
      scales: horizontal ? { x: valueAxis, y: categoryAxis } : { x: categoryAxis, y: valueAxis },
      plugins: {
        legend: { ...chartLegend(ink, { font, ...(ranked ? { generateLabels: () => series.map((line, index) => ({ text: line.name, fillStyle: seriesColor(line.name, index), fontColor: ink, lineWidth: 0, total: total(line) })).sort((a, b) => b.total - a.total) } : {}) }),
          display: legend, ...(ranked ? { onClick: () => {} } : {}) },
        tooltip: { callbacks: { ...(told ? { title: items => items.length ? told[items[0].dataIndex] : "" } : {}), label: context => `${context.dataset.names ? context.dataset.names[context.dataIndex] : context.dataset.label}: ${format(context.raw)}` } },
        barLabels: { format, horizontal: !!horizontal, font, ink: given }
      }
    },
    plugins: [barLabels]
  });
}

// Writes each bar's value on it where bars stand side by side: inside a tall one, above a short one,
// and on none when any is too narrow, so a lone number is never read as the day's.
const besideLabels = {
  id: "besideLabels",
  afterDatasetsDraw(chart, args, options) {
    const { ctx } = chart;
    ctx.save();
    ctx.font = `${CHART_FONT.size}px ${CHART_FONT.family}`;
    ctx.textAlign = "center";
    const bars = chart.getSortedVisibleDatasetMetas().filter(meta => meta.type === "bar").flatMap(meta => meta.data.map((bar, index) => ({ bar, value: chart.data.datasets[meta.index].data[index].y })))
      .filter(each => each.value).map(each => ({ bar: each.bar, words: options.format(each.value) }));
    if (bars.every(({ bar, words }) => ctx.measureText(words).width <= bar.width)) bars.forEach(({ bar, words }) => {
      const inside = bar.height >= CHART_FONT.size + 10;
      ctx.fillStyle = inside ? "#111" : roleColour("panel-ink");
      ctx.fillText(words, bar.x, inside ? bar.base - 6 : bar.y - 3);
    });
    ctx.restore();
  }
};

// Lines: each series over dates, stepped, since a price holds until the next one replaces it, or straight, or as bars side by side, or on a second axis at the
// right where its series says so, a tick a day from `from` to `to` when given.
function linesChart({ into, series, format, from, to, whole }) {
  const quiet = roleColour("panel-quiet"), days = from ? { min: from - DAY_MILLISECONDS / 2, max: to + DAY_MILLISECONDS / 2 } : null;
  const right = series.find(line => line.right), rightInk = right && seriesColor(right.name, series.indexOf(right));
  const valueAxis = { ...chartValues(format, quiet, roleColour("panel-line"), { precision: whole ? 0 : undefined }), beginAtZero: true };
  const eachDay = axis => { axis.ticks = []; for (let day = from; day <= to; day += DAY_MILLISECONDS) axis.ticks.push({ value: day }); };
  chartIn(into, {
    type: "line",
    data: { datasets: series.map((line, index) => {
      const drawn = { label: line.name, data: line.points, backgroundColor: seriesColor(line.name, index) };
      return line.bars ? { ...drawn, type: "bar", borderRadius: 3, maxBarThickness: 40, order: 1 }
        : { ...drawn, borderColor: drawn.backgroundColor, yAxisID: line.right ? "right" : "y", stepped: !line.straight, pointRadius: 3, borderWidth: 2 };
    }) },
    options: {
      responsive: true, maintainAspectRatio: false, animation: false, parsing: false,
      scales: {
        x: { type: "linear", ...days, grid: { display: false }, afterBuildTicks: days ? eachDay : undefined, ticks: { font: CHART_FONT, color: quiet, maxTicksLimit: days ? 10 : 6, maxRotation: 0, callback: value => shortDate(new Date(value).toISOString()) } },
        y: valueAxis,
        // The second axis wears its line's color and name, so the line is never read against the bars.
        ...(right ? { right: { ...valueAxis, position: "right", grid: { display: false }, title: { display: true, text: right.name, font: CHART_FONT, color: rightInk }, ticks: { ...valueAxis.ticks, color: rightInk } } } : {})
      },
      plugins: {
        legend: chartLegend(quiet),
        tooltip: { callbacks: { title: items => items.length ? shortDate(new Date(items[0].raw.x).toISOString()) : "", label: context => `${context.dataset.label}: ${format(context.raw.y)}` } },
        besideLabels: { format: format }
      }
    },
    plugins: [besideLabels]
  });
}

// Parts of a whole: each one's share as a ring around the total, the largest five named beside it and the rest together as Other, nothing at zero.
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

function partsChart({ into, parts, format }) {
  const sorted = parts.filter(part => part.value > 0).sort((a, b) => b.value - a.value);
  const shown = sorted.length > 6 ? sorted.slice(0, 5).concat([{ name: "Other", value: sorted.slice(5).reduce((total, part) => total + part.value, 0) }]) : sorted;
  const whole = shown.reduce((total, part) => total + part.value, 0);
  chartIn(into, {
    type: "doughnut",
    data: {
      labels: shown.map(part => `${part.name} ${format(part.value)} · ${whole > 0 ? Math.round(100 * part.value / whole) : 0}%`),
      datasets: [{ data: shown.map(part => part.value), backgroundColor: shown.map((part, index) => seriesColor(part.name, index)), borderColor: roleColour("surface"), borderWidth: 2 }]
    },
    options: {
      responsive: true, maintainAspectRatio: false, animation: false, cutout: "62%",
      plugins: {
        legend: { ...chartLegend(roleColour("panel-ink"), { padding: 6 }), position: "right" },
        tooltip: { callbacks: { label: context => context.label } },
        ringTotal: { text: format(whole) }
      }
    },
    plugins: [ringTotal]
  });
}

// Small, for a box: what it counts, then bars on an x and a y axis at zero, each chart of one size, with the highest number at the upper left, the first and the last day beneath, and
// the newest in full color. It answers its markup, since a box is written whole. A null is a gap and never a zero, and too few numbers draw nothing.
// `bare` is its bars alone, for a heading's own line, and `top` is what a full bar stands for where that is not the highest number.
const SMALL_CHART_LEAST = 3, SMALL_CHART_MANY = 24;
function smallChart({ name, values, names, format, top, bare }) {
  const numbers = values.filter(value => typeof value === "number"), highest = Math.max(...numbers), full = top || highest;
  if (numbers.length < SMALL_CHART_LEAST || !(full > 0)) return "";
  const newest = values.findLastIndex(value => typeof value === "number");
  const bars = `<div class="small-chart-bars${values.length > SMALL_CHART_MANY ? " many" : ""}">` + values.map((value, index) => typeof value !== "number" ? "<span></span>"
    : `<span${index === newest ? ` class="newest"` : ""} title="${escapeText(`${names[index]}: ${format(value)}`)}"><i style="height: ${(100 * Math.max(0, value) / full).toFixed(1)}%${value > 0 ? "; min-height: 1px" : ""}"></i></span>`).join("") + `</div>`;
  return `<div class="small-chart${bare ? " bare" : ""}" role="img" aria-label="${escapeText(`${name}, ${names[0]} to ${names.at(-1)}`)}">` + (bare ? bars
    : `<div class="small-chart-name">${escapeText(name)}</div><span class="small-chart-most">${escapeText(format(highest))}</span>${bars}<div class="small-chart-ends"><span>${escapeText(names[0])}</span><span>${escapeText(names.at(-1))}</span></div>`) + `</div>`;
}

// The build line says when the open page was last read, after the build; each page keeps its own time for when it is opened again.
function showUpdated() {
  const text = (document.querySelector(".page:not([hidden]) [data-updated]") || {}).textContent || "";
  $("headerUpdated").textContent = text && (("__BUILD__".length ? " | " : "") + text);
}

// Each page's foot says when it last read Eve, now unless given when.
const lastUpdated = when => "Last Updated: " + formatClock(when);
function markUpdated(element, when) {
  const page = element.closest(".page");
  const foot = page && page.querySelector("[data-updated]");
  if (foot) foot.textContent = lastUpdated(when || new Date());
  if (page && !page.hidden) showUpdated();
}

// Every read of a page goes through readPage: its status line says "Reading your queue", then what read answers, or nothing; null, from a read a newer
// one has overtaken, leaves the line alone. A failure says what could not be read and what to press.
async function readPage(status, name, read, quiet) {
  if (!quiet) status.textContent = "Reading " + name;
  try {
    const said = await read();
    if (said === null) return;
    status.textContent = said || ""; markUpdated(status);
  } catch (error) { sayFailed(status, notRead(status, name), error); }
}
// A page with no Refresh on screen is read again by the browser's reload.
function notRead(element, name) {
  const refresh = [...(element.closest(".page")?.querySelectorAll("[data-again]") || [])].some(button => button.offsetParent);
  return `${name[0].toUpperCase()}${name.slice(1)} could not be read, ${refresh ? "press Refresh" : "reload this page"}`;
}
// A failure in plain words, its error on hover alone, since the function that failed has written it to Logs.
function failedWords(words, error) { return `<span title="${escapeText(error.message)}">${escapeText(words)}</span>`; }
function sayFailed(element, words, error) { element.innerHTML = failedWords(words, error); }

const escapeText = text => String(text).replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/"/g, "&quot;");
const dollars = value => "$" + value.toFixed(2);

// The last five days' model spend, as the ledger prices each call: a row a job, the dearest first, its bar stacked by day from the oldest to the newest, and as many
// rows as the widget is tall enough to read, the rest together as Other, which names them on rollover.
const DAY_BLUES = [["#b9d5f5", "#1b2738"], ["#8dbcee", "#1b2738"], ["#5c9fe3", "#1b2738"], ["#2f7dcf", "#fff"], ["#1c5aa0", "#fff"]];
const JOB_ROW = 21, JOB_LEGEND = 34, JOBS_LEAST = 3;
function jobRows(jobs, most) {
  const rows = jobs.map(job => { const values = job.amounts.slice(-DAY_BLUES.length); return { name: job.job, values, total: values.reduce((sum, value) => sum + (value || 0), 0) }; })
    .filter(row => row.total > 0).sort((a, b) => b.total - a.total);
  const rest = rows.length > most ? rows.splice(most - 1) : [];
  return rest.length ? [...rows, { name: "Other", values: rest[0].values.map((value, day) => rest.reduce((sum, row) => sum + (row.values[day] || 0), 0)), total: rest.reduce((sum, row) => sum + row.total, 0), rest }] : rows;
}
function drawJobChart(element, answer) {
  const days = (answer.days || []).slice(-DAY_BLUES.length), status = $(element.id + "Status"), blues = DAY_BLUES.slice(-days.length);
  const rows = jobRows(answer.jobs || [], Math.max(JOBS_LEAST, Math.floor((element.clientHeight - JOB_LEGEND) / (JOB_ROW * fontPixels("caption") / 11))));
  if (status) status.textContent = rows.length ? `Last ${days.length} Days: ${dollars(rows.reduce((sum, row) => sum + row.total, 0))}` : "";
  if (!rows.length) { element.innerHTML = `<div class="note">No priced calls in these days.</div>`; return; }
  // Made taller or shorter, it holds more rows or fewer.
  element.drawAgain = () => drawJobChart(element, answer);
  chartPrimitive({ kind: "bars", into: element, horizontal: true, axis: false, format: dollars, categories: rows.map(row => row.name),
    told: rows.map(row => row.rest ? [row.name, ...row.rest.map(each => `${each.name} ${dollars(each.total)}`)] : row.name),
    series: days.map((day, index) => ({ name: shortDate(day.date), values: rows.map(row => row.values[index]), color: blues[index][0], ink: blues[index][1] })) });
}

// Queue Activity, the seven days that end today, eve's items and the person's together: what each day added beside what it closed, and on the right axis the
// total left at each day's end. The day before them is read only as where the first began, and lies off the left edge.
const QUEUE_ACTIVITY_DAYS = 8;
function drawQueueActivity(element, answer) {
  const rows = answer.days || [], total = (picked, field) => picked.reduce((sum, row) => sum + (row[field] || 0), 0);
  const at = date => Date.parse(date + "T00:00:00Z"), today = at(rows[rows.length - 1].date);
  const start = today - (QUEUE_ACTIVITY_DAYS - 1) * DAY_MILLISECONDS;
  const week = rows.filter(row => at(row.date) >= start), worked = week.filter(row => at(row.date) > start);
  const byDay = (picked, field) => [...new Set(picked.map(row => row.date))].map(date => ({ x: at(date), y: total(picked.filter(row => row.date === date), field) }));
  const left = byDay(week, "open");
  chartPrimitive({ kind: "lines", into: element, format: count => Math.round(count).toLocaleString(), from: start + DAY_MILLISECONDS, to: today, whole: true, series: [
    { name: "Added", points: byDay(worked, "opened"), bars: true },
    { name: "Closed", points: byDay(worked, "closed"), bars: true },
    { name: "Total", points: left, straight: true, right: true }
  ] });
  const status = $("dashboardBurndownStatus");
  if (status) status.textContent = [["Remaining", left[left.length - 1].y], ["Started", left[0].y], ["Added", total(worked, "opened")], ["Closed", total(worked, "closed")]]
    .map(([name, count]) => `${name}: ${count.toLocaleString()}`).join(" | ");
}

// The last five days' bill by service, each day's biggest at the bottom of its bar and the small ones together as Other.
const COST_SERVICES = 6;
function drawChart(element, answer) {
  const days = (answer.days || []).slice(-5), services = (answer.services || []).map(service => ({ name: service.service, values: service.amounts.slice(-5) }));
  const small = services.slice(COST_SERVICES);
  chartPrimitive({ kind: "bars", into: element, ranked: true, format: dollars, categories: days.map(day => shortDate(day.date)), series: services.slice(0, COST_SERVICES)
    .concat(small.length ? [{ name: "Other", values: days.map((day, index) => small.reduce((sum, service) => sum + service.values[index], 0)) }] : []) });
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
    { id: "costTotals", title: "Totals", body: "", position: { x: 0, y: 0, w: 60, h: 4 }, fixed: true },
    { id: "chart", title: "Last 5 Days, As Billed", body: "chart", position: { x: 0, y: 4, w: 40, h: 4 } },
    { id: "paid", title: "Cost by Resource", body: "chart", position: { x: 40, y: 4, w: 20, h: 4 } },
    { id: "costTable", title: "Spend by Vendor", body: "fill scroll", position: { x: 0, y: 8, w: 60, h: 4 } },
    { id: "costCopies", title: "Azure Each Day, Live and Test Copy", body: "page-part fill", position: { x: 0, y: 12, w: 60, h: 4 } }
  ]);
  $("costTotals").innerHTML = `<div class="cards" id="cards"></div><div id="perTurn" class="note"></div>`;
  $("costTable").innerHTML = `<table class="tree"><thead><tr><th>Vendor, Then What For, Then When</th><th class="number">Last 2d</th><th class="number">Last 7d</th><th class="number">Last 30d</th><th class="number">MTD</th><th class="number">Projected</th><th>Detail</th></tr></thead><tbody id="tree"></tbody></table><ul id="notes"></ul>`;
  $("costCopies").innerHTML = `<div class="fill"><div id="copyRows"></div></div><div class="note" id="copiesNote"></div>`;
}

// What Azure billed each copy over the range shown, such as "Test Copy $1.18", said in the totals so the test copy is seen without scrolling.
const copyTotals = cost => (cost.copies || []).map(copy => `${copy.copy} ${dollars(copy.amounts.reduce((sum, amount) => sum + (amount || 0), 0))}`);

// What Azure billed the live eve and the test copy each day, the newest first, and what each came to; a day not billed yet is blank, never zero.
function drawCopies(cost) {
  const copies = cost.copies || [], days = cost.days || [];
  dataTable($("copyRows"), [{ field: "date", headerName: "Day", filter: false, valueFormatter: cell => shortDate(cell.value) }].concat(copies.map(copy => (
    { field: copy.copy, headerName: copy.copy, type: "rightAligned", filter: false, valueFormatter: cell => cell.value === null ? "" : dollars(cell.value) }))),
    days.map((day, index) => copies.reduce((row, copy) => Object.assign(row, { [copy.copy]: copy.amounts[index] }), { date: day.date })).reverse(), { pagination: false });
  $("costCopiesStatus").textContent = copyTotals(cost).join(" | ");
  $("copiesNote").textContent = copies.length ? cost.copiesNote : "";
}

async function loadCost() {
  if (!costDashboard) addCostWidgets();
  await readPage($("status"), "what eve costs", async () => {
    const range = $("range").value;
    const days = { MonthToDate: new Date().getUTCDate(), Last30Days: 30, Last7Days: 7, Last2Days: 2 }[range];
    const cost = await callTool("get_cost", { days: days, range: range });
    lastCost = cost;
    $("cards").innerHTML = card("Month-to-Date (MTD)", cost.monthToDate) + card("Projected Month", cost.projectedMonth)
      + (cost.vendors ? vendorCard("Anthropic", "Anthropic's cost report", cost.vendors.anthropic) + vendorCard("Azure", "Azure Cost Management", cost.vendors.azure) : "");
    const left = cost.month ? ` | Days Left: ${cost.month.remainingDays} of ${cost.month.daysInMonth}` : "";
    $("perTurn").textContent = `Per Transcript: ${cost.perTurn && cost.perTurn.amount !== null ? dollars(cost.perTurn.amount) : "no transcripts yet"}${left}${copyTotals(cost).length ? ` | Azure: ${copyTotals(cost).join(", ")}` : ""}`;
    drawChart($("chart"), cost);
    chartPrimitive({ kind: "parts", into: $("paid"), parts: (cost.paid || []).map(part => ({ name: part.name, value: part.cost })), format: dollars });
    lastTree = cost.tree || [];
    drawTree();
    drawCopies(cost);
    $("notes").innerHTML = (cost.notes || []).map(note => `<li>${escapeText(note)}</li>`).join("");
  });
}

// Cost's tabs: Spend, what was billed; Prices, what each model costs and has cost, read through get_prices and changed through set_prices; and
// Storage, how much each table holds and was written, read through get_data_size.
// Every tab bar works one way: the pressed tab is marked current and only the panel named for it shows; each page adds only what is its own.
function showTab(barId, tab, panels) {
  $(barId).querySelectorAll("[data-tab]").forEach(button => button.classList.toggle("current", button.dataset.tab === tab));
  placeTabInformation(barId, tab);
  Object.entries(panels).forEach(([name, panelId]) => $(panelId).hidden = name !== tab);
}

// The tab an address names, or the bar's first where it has none of that name.
const tabOrFirst = (barId, tab) => (TABS[barId].find(([name]) => name === tab) || TABS[barId][0])[0];

function wireTabs(barId, open) {
  $(barId).querySelectorAll("[data-tab]").forEach(button => button.onclick = () => open(button.dataset.tab));
}

let costTab = "spend";
function openCostTab(tab) {
  costTab = tab;
  showTab("costTabs", tab, { spend: "costSpend", prices: "costPrices", storage: "costStorage" });
  refreshCost();
}
function refreshCost() { return ({ spend: loadCost, prices: loadPrices, storage: loadStorage })[costTab](); }

// A size as a person reads it: two figures or more, in the largest unit that keeps it above one.
function fileSize(bytes) {
  const units = ["B", "KB", "MB", "GB", "TB"];
  let size = bytes || 0, unit = 0;
  while (size >= 1024 && unit < units.length - 1) { size /= 1024; unit++; }
  return `${size >= 100 || unit === 0 ? Math.round(size) : size.toFixed(1)} ${units[unit]}`;
}

let storageRows = [], storageSearch = "";
function drawStorage() {
  const shown = storageRows.filter(row => row.table.toLowerCase().includes(storageSearch.toLowerCase()));
  const size = (field, heading) => ({ field: field, headerName: heading, type: "rightAligned", filter: false, valueFormatter: cell => fileSize(cell.value) });
  const count = (field, heading) => ({ field: field, headerName: heading, type: "rightAligned", filter: false, valueFormatter: cell => (cell.value || 0).toLocaleString() });
  const days = (field, heading) => ({ field: field, headerName: heading, type: "rightAligned", filter: false, valueFormatter: cell => cell.value === null || cell.value === undefined ? "" : Math.round(cell.value).toLocaleString() });
  dataTable($("storageRows"), [
    { field: "table", flex: 2, sortable: false, filter: false, headerComponent: headerFilter({ title: "Table", value: () => storageSearch, apply: value => { storageSearch = value; drawStorage(); } }) },
    size("bytes", "Size"), size("bytesAddedLastDay", "Added, 24h"), count("writesLastDay", "Writes, 24h"), count("rows", "Rows"),
    size("hotBytes", "Kept Fast"), days("hotDays", "Days Fast"), days("keptDays", "Days Kept")
  ], shown, { pagination: false });
}

async function loadStorage() {
  await readPage($("status"), "what eve stores", async () => {
    const answer = await callTool("get_data_size", {});
    storageRows = answer.tables || [];
    chartPrimitive({ kind: "bars", into: $("storageChart"), categories: (answer.days || []).map(day => shortDate(day.date)), series: [{ name: "Writes", values: (answer.days || []).map(day => day.writes) }],
      format: value => Math.round(value).toLocaleString(), legend: false });
    drawStorage();
    $("storageStatus").textContent = [`Stored: ${fileSize(answer.bytes)}`, `Kept Fast: ${fileSize(answer.hotBytes)}`, `Added Last Day: ${fileSize(answer.bytesAddedLastDay)}`,
      `Writes Last Day: ${(answer.writesLastDay || 0).toLocaleString()}`].concat(answer.notes || []).join(" | ");
  });
}

const RATE_FIELDS = ["inputPerMillion", "cacheWritePerMillion", "cacheReadPerMillion", "outputPerMillion"];

async function loadPrices() {
  await readPage($("status"), "the prices", async () => {
    const prices = await callTool("get_prices", {});
    const models = prices.models || [];
    chartPrimitive({ kind: "lines", into: $("priceChart"), format: value => "$" + Number(value).toFixed(2), series: models.map(model => {
      const points = model.history.map(price => ({ x: Date.parse(price.effectiveFrom), y: price.inputPerMillion }));
      points.push({ x: Date.now(), y: model.current.inputPerMillion });
      return { name: model.model, points: points };
    }) });
    $("priceRows").innerHTML = models.map(model => `<tr data-model="${escapeText(model.model)}"><td>${escapeText(model.model)}</td>`
      + RATE_FIELDS.map(field => `<td class="number"><input class="rate" data-field="${field}" value="${model.current[field]}"></td>`).join("")
      + `<td>${escapeText(model.current.effectiveFrom.slice(0, 10))}</td><td>${buttonPrimitive({ words: "Save", data: { save: "" } })}</td></tr>`).join("");
    $("priceRows").querySelectorAll("button[data-save]").forEach(button => button.onclick = () => savePrice(button.closest("tr")));
  });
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
    sayFailed($("status"), "The price was not saved, press Save again", error);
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
// A nameless one holds the pages that stand in no group. Self holds what eve does to run and build herself, and Settings what the owner sets.
const GROUPS = ["Memories", "Self", "", "Hardware", "Evaluate", "Settings"];
// The icon of each, and of one somebody adds.
const GROUP_ICONS = { Memories: "bookmark", Self: "mirror", Hardware: "chip", Evaluate: "meter", Settings: "gear" }, ADDED_GROUP_ICON = "rows";
// Eve's mark, a robotic hand writing with a pencil, in white, kept in the page so it needs no request of its own.
const EVE_MARK = "data:image/webp;base64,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";
// What Data Factory runs, on one page: each pipeline as get_nightly gives it, then what the five-minute clock wakes, each manager
// with the line it last wrote on its own queue item.
const elapsedClock = seconds => seconds == null ? "" : `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, "0")}`;
// eve's own work by the hour, read from the Logs rows of type scheduled that send_event writes for each run's report, so idle hours and stalls
// show at a glance.
// A run that answers "Nothing to do" or "Nothing changed" is Idle and any other Worked; the chart stacks the runs by the job that ran them.
const ACTIVITY_PAGES = 4;
// What Happened reads as plain words: a run's report is written in Markdown for a chat, so its marks are taken out.
const plainWords = text => (text || "").replace(/\*\*|__|`/g, "").replace(/^\s*[*#-]+\s+/gm, "").replace(/\s*\n\s*/g, " ").trim();
// A name as it is now: a developer was called a worker first, and Logs, GitHub and what this browser kept may still say so, as AgentNames reads it on the server.
const currentName = text => (text || "").replace(/\bWorker(?= (\d+|[Mm]anager)\b)/g, "Developer");
// Every developer is one job on this page however many there are, and every tester another, told by what a run is called and never by a list of them, so one
// added joins by itself; which of them ran stands on that run's own row in Logs. decision-activity-shows-every-worker-as-one
const DEVELOPERS = "Developers", TESTERS = "Testers", DEVELOPER_NAME = /^(hourly\b.*|(worker|developer) \d+)$/i, TESTER_NAME = /^tester \d+$/i;
const taskName = name => DEVELOPER_NAME.test((name || "").trim()) ? DEVELOPERS : TESTER_NAME.test((name || "").trim()) ? TESTERS : currentName(name);
const activityRun = (when, task, report) => ({
  When: when,
  Task: taskName(task),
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

// What the five-minute clock read, from the line run_waiting_jobs writes in Logs once one is answered: whose, what, and what it cost. No call is Idle.
const CLOCK_READING = "Read on Data Factory's clock", NEXT_ITEM = "Next Item";
function clockRuns(logs) {
  return (logs || []).flatMap(row => {
    const read = /^run_waiting_jobs: the (eve|[A-Z][A-Za-z ]* Manager)(?:'s \w+| answered)(?: (?:at|of|on) (#\d+|q-\w+))?(?: is answered)?\. Read on Data Factory's clock(.*)$/.exec(row.message || "");
    if (!read) return [];
    const cost = (/\$\d+\.\d\d/.exec(read[3]) || [""])[0];
    return [{ When: row.to, Task: read[1] === "eve" ? NEXT_ITEM : read[1], Outcome: /[^\d]0 calls/.test(read[3]) ? "Idle" : "Worked", Response: `Read ${read[2] || "what changed"}${cost ? " for " + cost : ""}` }];
  });
}

// The next time a recurrence comes round, read in Central as the jobs are written: "every five minutes", "hourly at :15", "every 4 hours at 3:30 AM" or
// "daily at 10:40 AM and 10:40 PM", the soonest of its times.
const CENTRAL = "America/Chicago";
function nextRun(recurrence, now) {
  now = now || new Date();
  const parts = Object.fromEntries(new Intl.DateTimeFormat("en-US", { timeZone: CENTRAL, hour: "numeric", minute: "numeric", hourCycle: "h23" }).formatToParts(now).map(part => [part.type, part.value]));
  const minuteNow = Number(parts.hour) * 60 + Number(parts.minute);
  const hourly = /hourly at :(\d\d)/i.exec(recurrence || ""), timed = /(?:daily|every (\d{1,2}) hours) at \d/i.exec(recurrence || "");
  let wait;
  if (/^every five minutes/i.test(recurrence || "")) wait = 5 - Number(parts.minute) % 5;
  else if (hourly) wait = (Number(hourly[1]) - Number(parts.minute) + 60) % 60 || 60;
  else if (timed) {
    const every = Number(timed[1] || 24) * 60;
    wait = Math.min(...[...recurrence.matchAll(/(\d{1,2}):(\d\d) ?(AM|PM)/gi)].map(clock =>
      ((Number(clock[1]) % 12 + (clock[3].toUpperCase() === "PM" ? 12 : 0)) * 60 + Number(clock[2]) - minuteNow + 1440) % every || every));
  }
  else return null;
  return new Date(Math.floor(now.getTime() / 60000) * 60000 + wait * 60000);
}

let activityTab = "runs";
function openActivityTab(tab) {
  activityTab = tabOrFirst("activityTabs", tab);
  showTab("activityTabs", activityTab, { runs: "activityRuns", prompts: "activityPrompts" });
  return activityTab === "prompts" ? loadPrompts($("activityPrompts")) : loadActivity();
}
async function loadActivity() {
  await readPage($("activityStatus"), "what Data Factory runs", async () => {
    let logs = [], before = null;
    for (let page = 0; page < ACTIVITY_PAGES; page++) {
      const answer = await callTool("get_logs", Object.assign({ range: "Last 7 Days", types: "scheduled", offsetMinutes: -new Date().getTimezoneOffset() }, before ? { before: before } : {}));
      logs = logs.concat(answer.rows || []);
      if (!answer.more || !answer.oldest) break;
      before = answer.oldest;
    }
    const [items, read, tries, nightly] = await Promise.all([callTool("get_queue_items", { owner: "Eve", status: "Open" }).catch(() => ({})), loggedThisWeek("function", CLOCK_READING).catch(() => ({ rows: [] })), loggedThisWeek("deploy", TEST_COPY_TRY).catch(() => ({ rows: [] })), callTool("get_nightly", {}).catch(() => ({ message: "What Data Factory runs could not be read, press Refresh" }))]);
    const runs = activityRuns(logs).concat(clockRuns(read.rows)).sort((a, b) => String(b.When).localeCompare(String(a.When))), hours = activityHours(runs, new Date());
    drawDataFactory(nightly, managersOf(items.items || []), runs);
    chartPrimitive({ kind: "bars", into: $("activityChart"), categories: hours.labels, series: hours.series, format: value => String(value) });
    dataTable($("activityTable"), [
      { field: "When", width: 170, flex: 0, cellClass: "dim", valueFormatter: cell => stamp(cell.value) },
      { field: "Task", width: 140, flex: 0 },
      { field: "Outcome", width: 100, flex: 0 },
      { field: "Response", headerName: "What Happened", flex: 1, tooltipField: "Response" }
    ], runs);
    const worked = runs.filter(run => run.Outcome === "Worked").length;
    const copy = testCopyLine(tries.rows || []);
    $("activityStatus").title = copy ? copy.whole : "";
    return [runs.length ? `Runs: ${runs.length} | Worked: ${worked} | Idle: ${runs.length - worked}` : "No scheduled runs recorded", copy && copy.short].filter(Boolean).join(" | ");
  });
}

// Each pipeline is a Queue Pill, why it matters on hover; a run that failed says so whole beneath it, with the step that failed.
const PIPELINE_NAMES = { evepipeline_wake: "Every Five Minutes: What Waits", evepipeline_errors: "Errors: Onto the Queue", evepipeline_medallion: "Memory: Silver and Gold" };
const sentence = text => text ? text.charAt(0).toUpperCase() + text.slice(1) : "";
function pipelineName(schedule) {
  if (schedule.pipeline === "evepipeline_nightly") return schedule.next ? `Every Night: ${formatClock(schedule.next, CENTRAL)} Central` : "Every Night";
  return PIPELINE_NAMES[schedule.pipeline] || sentence((schedule.pipeline || "").replace(/^evepipeline_/, "").replace(/_/g, " "));
}
const whenShort = iso => iso ? formatWhen(iso).replace(/:\d\d (?=[AP]M)/, " ") : "";
function scheduleRow(schedule) {
  const latest = schedule.latest, status = ((latest && latest.status) || "").toLowerCase(), off = schedule.triggerState && schedule.triggerState !== "Started";
  const failedStep = status === "failed" && (latest.steps || []).find(step => (step.status || "").toLowerCase() === "failed");
  const error = schedule.error || (off ? `Switched off: ${schedule.triggerState}` : status === "failed" ? [failedStep && failedStep.name, (failedStep && failedStep.error) || latest.message].filter(Boolean).join(": ") || "Failed" : "");
  return { icon: "DevOps", title: pipelineName(schedule), hover: sentence(schedule.purpose || ""), state: error ? "failed" : "", error: error,
    parts: [schedule.paused ? sentence(schedule.paused) : "", !latest ? "No run in three days" : status === "succeeded" || status === "failed" ? `Ran ${whenShort(latest.start)}, elapsed ${elapsedClock(latest.seconds)}` : `Running since ${whenShort(latest.start)}`,
      off || schedule.paused ? "" : `Next ${whenShort(schedule.next)}`] };
}

// What the five-minute clock wakes, by its last run: each manager with the line it last wrote, which pressed opens its item.
function clockRow(name, runs, says, manager) {
  const last = runs.find(run => run.Task === name), next = nextRun(manager.recurrence);
  return { id: manager.itemId, icon: name.replace(/ Manager$/, ""), title: `${name}: ${says}`, hover: manager.purpose, recurrence: manager.recurrence,
    parts: [last ? `Ran ${whenShort(last.When)}` : "No run this week", next ? `Next ${whenShort(next.toISOString())}` : ""] };
}

// The team as the dashboard shows it: each manager by the line it last wrote. A manager whose finished
// look the queue refused in the last ten minutes is stuck, says so and stands first.
const REFUSED_LOOK = "look could not be written on the queue";
const STUCK_MINUTES = 10;
function teamRows(items, refused, now) {
  const row = (id, icon, title, sentence, savedAt, recurrence, stuck) => {
    const next = nextRun(recurrence, now);
    return { id: id, icon: icon, title: title, recurrence: recurrence, sentence: stuck ? "Its work is finished, but the queue refused to save it" : sentence, state: stuck ? "failed" : "",
      parts: [stuck ? "Stuck" : "", savedAt ? `Last ${whenShort(savedAt)}` : "", next ? `Next ${whenShort(next.toISOString())}` : ""] };
  };
  const stuck = name => (refused || []).some(log => (log.message || "").includes(`the ${name}'s ${REFUSED_LOOK}`) && now - new Date(log.to) < STUCK_MINUTES * 60000);
  return managersOf(items).map(manager => row(manager.itemId, manager.name.replace(/ Manager$/, ""), "Manager", manager.latest || manager.purpose, manager.savedAt, manager.recurrence, stuck(manager.name)))
    .sort((a, b) => (b.state === "failed") - (a.state === "failed"));
}
const teamWidget = { empty: "Nobody has worked yet", read: async () => {
  const [answer, refused] = await Promise.all([callTool("get_queue_items", { owner: "Eve", status: "Open" }), loggedThisWeek("function", REFUSED_LOOK)]);
  return teamRows(answer.items || [], refused.rows, new Date());
} };

function drawDataFactory(nightly, managers, runs) {
  const rows = (nightly.schedules || []).map(scheduleRow).concat(managers.map(manager => clockRow(manager.name, runs, manager.latest || manager.purpose, manager)));
  $("activityJobs").innerHTML = (nightly.message ? `<div class="run-error">${escapeText(nightly.message)}</div>` : "")
    + rows.map(row => `<div class="queue-node">${queuePill(row)}${row.error ? `<div class="run-error">${escapeText(row.error)}</div>` : ""}</div>`).join("");
  $("activityJobs").querySelectorAll("[data-open]").forEach(pill => pill.onclick = () => openOnQueue(pill.dataset.open));
}

// eve's managers, each by the recurring queue item it owns, named once: decision-one-eve-judges-and-everybody-else-does-the-pre-work
const MANAGER_NAME = /^__MANAGERNAME__$/;
function managersOf(items) {
  return items.filter((item, index) => item.status === "Open" && item.recurrence && MANAGER_NAME.test(item.owner || "") && items.findIndex(each => each.owner === item.owner && each.recurrence && each.status === "Open") === index)
    .map(item => ({ itemId: item.itemId, name: item.owner, purpose: sentence((item.title || "").replace(/^(?:.*?, who |[^:]*: )/, "")), latest: item.progress || "", savedAt: item.savedAt, recurrence: item.recurrence }))
    .sort((a, b) => a.name.localeCompare(b.name));
}

// The repository's Markdown as committed on main, a tab a file: the rules eve is built by first, then the records, then each folder's README,
// drawn as headings and lines; a name stands out in colour, not bold, and the search marks the lines that hold it.
const DOCUMENTATION_URL = "__DOCUMENTATION__";
// Each tab's third part is its summary, what the file holds and why it matters, drawn above it so the owner need not read the wall below; it
// says what kind of file it is rather than what it says today, so it stays true as the file grows.
const DOCUMENTATION = [
  ["Rules", "CLAUDE.md", "The rules every run builds eve by: source control, reporting, housekeeping, standards and tests. The owner writes them; when a run and a rule disagree, the rule wins."],
  ["Changelog", "eve-documentation/CHANGELOG.md", "What each build changed, newest first: the build, what was found and the test count. It is the history that survives losing the GitHub account."],
  ["Backlog", "eve-documentation/BACKLOG.md", "Work not yet started, most important first, with the substrate count that measures whether eve grows or thins. The queue is where work is ordered now; this is the older list it draws from."],
  ["Report Card", "eve-documentation/REPORTCARD.md", "Eve grading herself after each housekeeping: how she audited and cleaned herself, how efficient she is, what is wrong with her and what changes because of it."],
  ["Read Me", "README.md", "What eve is and how the repository is laid out: the projects, what each does and where to start."],
  ["eve-interface", "eve-interface/README.md", "The desktop app: one window that keeps itself current, shows What's New and installs the service; every page is on the web interface."],
  ["eve-functions", "eve-functions/README.md", "The function app in Azure: the stages every transcript shares, from enriching the prompt to recording the transcript, and the MCP tools behind them."],
  ["eve-deploy", "eve-deploy/README.md", "Deploy All: the steps GitHub runs on every merge to main and nightly to stand up and update eve in Azure."],
  ["eve-service", "eve-service/README.md", "The service on a device: the jobs that need that device, keeping itself and the desktop app current, and the eve icon in the notification area."],
  ["eve-tests", "eve-tests/README.md", "The test suite: how it calls the real code with no network, how to run it, and the rules a test must keep."],
  ["eve-plugin", "eve-plugin/README.md", "The plugin for clients that run hooks: eve's MCP server and the hook that packs every prompt with her memory before the model reads it."],
  // A list, not a file, is read from eve herself, so it holds whatever she holds today; its second part is the id of the table it fills.
  ["Tables", "tablesRows", "", loadTables],
  ["Functions", "functionsRows", "", loadFunctions]];
// The icon of each tab above, in the same order.
const DOCUMENTATION_ICONS = ["law", "versions", "tasks", "grade", "book", "screen", "bolt", "rocket", "server", "flask", "plug", "table", "code"];
let documentationTab = 0, documentationText = "";
// The one Markdown drawing, for Documentation, a queue item and a prompt alike. A tag, a link and a picture show as the characters they are, so nothing in
// the text can run or be fetched. A search keeps the headings and the lines that hold it.
function markdownHtml(text, search) {
  search = (search || "").toLowerCase();
  const inline = part => escapeText(part).replace(/\*\*(.+?)\*\*/g, `<span class="rule-name">$1</span>`).replace(/`([^`]+)`/g, `<code>$1</code>`);
  const mark = (line, html) => search && line.toLowerCase().includes(search) ? html.replace(/^<div class="/, `<div class="match `) : html;
  const one = line => {
    const heading = line.match(/^(#{1,6})\s+(.*)$/);
    if (heading) return mark(line, `<div class="rule-heading level-${Math.min(3, heading[1].length)}">${inline(heading[2])}</div>`);
    const bullet = line.match(/^(\s*)[-*]\s+(.*)$/);
    if (bullet) return mark(line, `<div class="rule${bullet[1].length ? " sub" : ""}">${inline(bullet[2])}</div>`);
    const numbered = line.match(/^(\s*)(\d+[.)])\s+(.*)$/);
    if (numbered) return mark(line, `<div class="rule numbered${numbered[1].length ? " sub" : ""}"><span>${numbered[2]}</span><span>${inline(numbered[3])}</span></div>`);
    return line.trim() ? mark(line, `<div class="rule-text">${inline(line)}</div>`) : "";
  };
  const lines = (text || "").split(/\r?\n/);
  // A search keeps single lines, so a table or a block of code it cuts through is drawn a line at a time.
  if (search) return lines.filter(line => line.toLowerCase().includes(search) || /^#{1,6}\s/.test(line)).map(one).join("");
  const cells = line => line.trim().replace(/^\||\|$/g, "").split(/(?<!\\)\|/).map(cell => inline(cell.trim().replace(/\\\|/g, "|")));
  let html = "";
  for (let at = 0; at < lines.length; at++) {
    const fence = lines[at].match(/^\s*(```+)[^`]*$/);
    if (fence) {
      const close = lines.findIndex((line, index) => index > at && line.trim() === fence[1]), end = close < 0 ? lines.length : close;
      html += `<pre>${escapeText(lines.slice(at + 1, end).join("\n"))}</pre>`;
      at = end;
    } else if (lines[at].includes("|") && /^\s*\|?\s*:?-+:?\s*(\|\s*:?-+:?\s*)+\|?\s*$/.test(lines[at + 1] || "")) {
      const row = (line, tag) => `<tr>${cells(line).map(cell => `<${tag}>${cell}</${tag}>`).join("")}</tr>`, head = row(lines[at], "th");
      let end = at + 2;
      while (end < lines.length && lines[end].includes("|")) end++;
      html += `<div class="markdown-table"><table>${head}${lines.slice(at + 2, end).map(line => row(line, "td")).join("")}</table></div>`;
      at = end - 1;
    } else html += one(lines[at]);
  }
  return html;
}

// A queue item's words are the person's down to a line starting "For the developers:", or "For the workers:" as it was first written; what follows is how it is built, for the runs that build it.
function ownersPart(text) {
  const [owner, ...developers] = (text || "").replace(/^[ \t]*\**__FORTHEM__\**/gim, "\u0000").split("\u0000");
  return { owner: owner.trim(), developers: developers.join("").trim() };
}
// Drawn with the developers' part collapsed; text that is all for the developers is still one collapsed box, never an empty pane.
function descriptionHtml(text) {
  const { owner, developers } = ownersPart(text);
  return markdownHtml(owner) + (developers ? expandPrimitive("For the Developers", markdownHtml(developers)) : "");
}

function drawDocumentation() {
  const summary = DOCUMENTATION[documentationTab][2];
  $("rulesView").innerHTML = `<div class="summary">${escapeText(summary)}</div>` + markdownHtml(documentationText, $("documentationSearch").value.trim());
}
async function loadRules() {
  if (!DOCUMENTATION_URL) { $("rulesStatus").textContent = "No repository named at deploy, so there is nothing to read"; return; }
  $("documentationTabs").innerHTML = tabsInside(DOCUMENTATION.map(([name], index) => [index, name, DOCUMENTATION_ICONS[index]]), documentationTab);
  wireTabs("documentationTabs", tab => { documentationTab = Number(tab); loadRules(); });
  showTab("documentationTabs", String(documentationTab), {});
  const [name, path, , list] = DOCUMENTATION[documentationTab];
  // A list's headings filter it, so the search box over a file's words goes while one is shown.
  $("documentationSearch").closest(".search-field").hidden = !!list;
  ["rulesView", "tablesRows", "functionsRows"].forEach(id => $(id).hidden = id !== (list ? path : "rulesView"));
  if (list) { await list(); return; }
  const asked = documentationTab;
  await readPage($("rulesStatus"), name, async () => {
    const response = await fetch(DOCUMENTATION_URL + path, { cache: "no-store" });
    if (!response.ok) throw new Error(`GitHub answered ${response.status}`);
    const text = await response.text();
    if (asked !== documentationTab) return null;
    documentationText = text;
    drawDocumentation();
    return `${path} from main`;
  });
}

// Documentation's two lists, each read from what runs it as the tab opens. decision-lists-of-tables-and-functions-are-read-live-not-drawn
const listFilter = { table: "", tableWords: "", function: "", functionWords: "", livesIn: "", onMcp: "" };
let tablesHeld = [], functionsHeld = [];
const holds = (words, sought) => (words || "").toLowerCase().includes(sought.toLowerCase());
const listSearch = (title, key, draw) => headerFilter({ title: title, value: () => listFilter[key], apply: value => { listFilter[key] = value; draw(); } });
const listChoice = (title, key, choices, draw) => headerFilter({ title: title, choices: ["All", ...choices], value: () => listFilter[key], apply: value => { listFilter[key] = value === "All" ? "" : value; draw(); } });
const LIST_OPTIONS = { pagination: false };

function drawTables() {
  const rows = tablesHeld.filter(row => holds(row.table, listFilter.table) && holds(row.description, listFilter.tableWords));
  dataTable($("tablesRows"), [
    { field: "table", width: 210, flex: 0, sortable: false, headerComponent: listSearch("Table", "table", drawTables) },
    { field: "description", flex: 2, sortable: false, wrapText: true, autoHeight: true, headerComponent: listSearch("What It Holds", "tableWords", drawTables) },
    { field: "filledBy", headerName: "Filled By", filter: false, flex: 1, wrapText: true, autoHeight: true, cellClass: "dim" },
    { field: "rows", headerName: "Rows", width: 110, filter: false, flex: 0, type: "rightAligned", valueFormatter: cell => (cell.value || 0).toLocaleString() },
    { field: "lastWrite", headerName: "Last Write", filter: false, width: 170, flex: 0, cellClass: "dim", valueFormatter: cell => stamp(cell.value) }
  ], rows, LIST_OPTIONS);
}

async function loadTables() {
  await readPage($("rulesStatus"), "the tables", async () => {
    const answer = await callTool("get_data_size", {});
    tablesHeld = (answer.tables || []).slice().sort((a, b) => a.table.localeCompare(b.table));
    drawTables();
    return [`Tables: ${tablesHeld.length.toLocaleString()}`].concat(answer.notes || []).join(" | ");
  });
}

function drawFunctions() {
  const rows = functionsHeld.filter(row => holds(row.function, listFilter.function) && holds(row.description, listFilter.functionWords)
    && (!listFilter.livesIn || row.livesIn === listFilter.livesIn) && (!listFilter.onMcp || row.onMcp === listFilter.onMcp));
  dataTable($("functionsRows"), [
    { field: "function", width: 230, flex: 0, sortable: false, headerComponent: listSearch("Function", "function", drawFunctions) },
    { field: "description", flex: 1, sortable: false, wrapText: true, autoHeight: true, headerComponent: listSearch("What It Does", "functionWords", drawFunctions) },
    { field: "livesIn", width: 150, flex: 0, sortable: false, headerComponent: listChoice("Lives In", "livesIn", ["Function App", "Data Explorer"], drawFunctions) },
    { field: "calledBy", headerName: "Called By", filter: false, width: 120, flex: 0, cellClass: "dim" },
    { field: "onMcp", width: 120, flex: 0, sortable: false, headerComponent: listChoice("On MCP", "onMcp", ["Yes", "No"], drawFunctions) }
  ], rows, LIST_OPTIONS);
}

// Every tool eve offers a chat, by name; read after a tool's answer, which is what opens the session.
async function readTools() {
  const tools = {};
  let cursor;
  do {
    const page = await rpc("tools/list", cursor ? { cursor: cursor } : {}, nextRequestId++);
    if (!page) throw new Error("Eve MCP gave no list of its tools");
    (page.tools || []).forEach(tool => { tools[tool.name] = tool.description || ""; });
    cursor = page.nextCursor;
  } while (cursor);
  return tools;
}

async function loadFunctions() {
  await readPage($("rulesStatus"), "the functions", async () => {
    const answer = await callTool("get_functions", {});
    const tools = await readTools();
    const offered = row => row.livesIn === "Function App" && row.function in tools;
    functionsHeld = (answer.functions || []).map(row => ({ ...row, onMcp: offered(row) ? "Yes" : "No", description: offered(row) ? tools[row.function] : row.description }));
    drawFunctions();
    return [`Functions: ${functionsHeld.length.toLocaleString()}`, `On MCP: ${functionsHeld.filter(row => row.onMcp === "Yes").length.toLocaleString()}`].concat(answer.notes || []).join(" | ");
  });
}

// Pending Approval, a widget of the Dashboard: what a chat asked for that only a press here starts, and each yes-or-no question on the queue, a line each in eve's own words, which pressed
// expands to exactly what would run; read as the Dashboard is and each time it is looked at again. What cannot be undone takes a second press.
// askSaid outlasts a look at another tab, since a new person's one-time password is shown here once and kept nowhere.
let waitingAsks = [], asksOpen = new Set(), askArmed = null, askBusy = false, asksRead = 0, askSaid = "", approveAll = null;
// Which asks Approve All answers, and its words, come with them, so the page and the panel by the clock go by one rule.
const askInAll = ask => ask.undone && ask.inApproveAll === true;

async function loadWaitingAsks() {
  if (!token() || askBusy || !$("waitingAsks")) return;
  const read = ++asksRead;
  try {
    const answer = await callTool("get_waiting_asks", {});
    if (read !== asksRead || askBusy) return;
    waitingAsks = answer.asks || []; approveAll = answer.approveAll || null;
    if (!waitingAsks.some(ask => ask.id === askArmed)) askArmed = null;
    drawWaitingAsks(askSaid);
  } catch (error) { /* a person who may not press has nothing waiting */ }
}

// An instruction is named by its words as they stand now, since its id says little to the person asked.
const askChanges = (ask, instructions) => {
  const now = ask.action === "set_instruction" && ask.input.id ? (instructions || []).find(each => each.id === ask.input.id) : null;
  return now ? `It now says: ${now.text}` : "";
};

function drawWaitingAsks(says) {
  const box = $("waitingAsks"), status = $("waitingAsksStatus");
  if (!box) return;
  const all = waitingAsks.filter(askInAll);
  status.innerHTML = approveAll ? buttonPrimitive({ words: approveAll.words, title: approveAll.why, main: true, disabled: askBusy || !approveAll.enabled }) : "";
  if (approveAll) status.querySelector("button").onclick = () => answerWaitingAsks(all, true);
  box.innerHTML = waitingAsks.map(ask => `<div data-ask="${escapeText(ask.id)}"><div class="ask-line"><span class="says" title="${escapeText(ask.says)}">${escapeText(ask.says)}</span>`
      + buttonPrimitive({ words: askArmed === ask.id ? "Press again, this cannot be undone" : "Approve", main: true, disabled: askBusy, data: { yes: "" } })
      + buttonPrimitive({ words: "No", disabled: askBusy, data: { no: "" } }) + `</div>`
      + `<div class="ask-exact"${asksOpen.has(ask.id) ? "" : " hidden"}><div>${escapeText(ask.says)}</div><div data-now></div>`
      + (ask.action === "question" ? `<div class="says-words">${escapeText(ask.input.words)}</div>` : `<div>Asked in a chat ${escapeText(stamp(ask.askedAt))}, exactly as it would run:</div><pre>${escapeText(ask.action + " " + JSON.stringify(ask.input, null, 2))}</pre>`) + "</div></div>").join("")
    + (says ? `<div class="widget-line">${escapeText(says)}</div>` : waitingAsks.length ? "" : `<div class="note">Nothing is pending.</div>`);
  box.querySelectorAll("[data-ask]").forEach(line => {
    const ask = waitingAsks.find(each => each.id === line.dataset.ask), exact = line.querySelector(".ask-exact");
    line.querySelector(".says").onclick = () => { exact.hidden = !exact.hidden; if (exact.hidden) asksOpen.delete(ask.id); else asksOpen.add(ask.id); };
    line.querySelector("[data-yes]").onclick = () => answerWaitingAsks([ask], true);
    line.querySelector("[data-no]").onclick = () => answerWaitingAsks([ask], false);
  });
  if (waitingAsks.some(ask => ask.action === "set_instruction" && ask.input.id)) nameAskedInstructions();
}

async function nameAskedInstructions() {
  try {
    const answer = await callTool("get_instructions", {});
    $("waitingAsks").querySelectorAll("[data-ask]").forEach(line => {
      const ask = waitingAsks.find(each => each.id === line.dataset.ask);
      if (ask) line.querySelector("[data-now]").textContent = askChanges(ask, answer.instructions);
    });
  } catch (error) { /* the id and the exact ask are there without it */ }
}

// One ask answered, and what the person still has to know: why it was not done, or a new person's password. One that went through only leaves the list.
async function answerWaitingAsk(ask, yes) {
  try {
    const answer = await callTool("answer_waiting_ask", { id: ask.id, yes: yes });
    const said = answer.answer || {}, failures = said.failures || [];
    const says = answer.dropped ? "" : !answer.done ? answer.message : said.saved === false ? said.message : failures.length ? `${ask.says}: ${failures.join(", ")}` : said.oneTimePassword ? personAdded(said).join(" | ") : "";
    askSaid = said.oneTimePassword ? says : askSaid;
    return says;
  } catch (error) { return `${ask.says} failed: ${error.message}`; }
}

// The asks pressed are the ones on screen, so one that arrived since is never answered unseen.
async function answerWaitingAsks(asks, yes) {
  if (yes && asks.length === 1 && !asks[0].undone && askArmed !== asks[0].id) { askArmed = asks[0].id; drawWaitingAsks(""); return; }
  askArmed = null; askBusy = true; drawWaitingAsks(yes ? "Starting" : "Dropping");
  const told = [];
  for (const ask of asks) told.push(await answerWaitingAsk(ask, yes));
  askBusy = false;
  await loadWaitingAsks();
  const says = told.filter(Boolean).join(" | ");
  drawWaitingAsks(says === askSaid || !askSaid ? says : `${says} | ${askSaid}`);
}

// Hearth under Hardware: what get_hearth_status says of it, and the one button that stops it and starts it. The side bar shows the page once
// Hearth has called in or is stopped, asked once a visit until then. Stop acts on the first press; Start is armed by one and done by a second.
let hearthKnown = false, hearthAsked = false, hearthStopped = false, hearthStartArmed = false, hearthRead = 0;
try { hearthKnown = localStorage.getItem("eve.hearth.known") === "1"; } catch (error) { /* asked again this visit */ }

function keepHearthKnown(answer) {
  if (hearthKnown || !(answer.answered || answer.stopped || answer.lastCalledAt)) return;
  hearthKnown = true;
  try { localStorage.setItem("eve.hearth.known", "1"); } catch (error) { /* asked again next visit */ }
  drawNav(PAGES.find(page => page.id === navPlace().id) || PAGES[0]);
}

async function askForHearth() {
  if (hearthKnown || hearthAsked) return;
  hearthAsked = true;
  try { keepHearthKnown(await callTool("get_hearth_status", {})); } catch (error) { /* a person who may not see Hearth has none */ }
}

function drawHearthSwitch() {
  $("hearthSwitch").disabled = false;
  $("hearthSwitch").innerHTML = hearthStopped ? buttonInside({ words: hearthStartArmed ? "Press again to start" : "Start", icon: "E768" }) : buttonInside({ words: "Stop", icon: "E71A" });
  $("hearthSwitch").title = hearthStopped ? "Let Hearth work for eve again" : "Cut Hearth off from eve until you start it again";
}

function drawHearth(answer) {
  keepHearthKnown(answer);
  hearthStopped = !!answer.stopped;
  hearthStartArmed = false;
  drawHearthSwitch();
  const says = answer.answer || {}, failing = says.failing || [];
  const facts = [["State", hearthStopped ? "Stopped " + stamp(answer.stoppedAt) : answer.answered ? "Working" : answer.reason],
    ["Last Called In", stamp(answer.lastCalledAt) || (answer.answered ? "now" : "never")], ["Machine", says.machine], ["Build", says.build], ["Update", says.update], ["Up For", says.upFor],
    ["Locks", (says.locks || "").replace(/^Device locks: /, "")], ["Failing", failing.join(", ")]];
  $("hearthFacts").innerHTML = facts.filter(([, value]) => value).map(([name, value]) => `<div class="body-line">${name}: ${escapeText(value)}</div>`).join("");
}

// The files Hearth keeps, from list_memory_files, which asks Hearth itself, so what shows is what is on its disk.
let hearthFiles = [], hearthFilesSearch = "";
function drawHearthFiles() {
  const shown = hearthFiles.filter(file => file.name.toLowerCase().includes(hearthFilesSearch.toLowerCase()));
  dataTable($("hearthFiles"), [
    { field: "name", flex: 2, filter: false, headerComponent: headerFilter({ title: "File", value: () => hearthFilesSearch, apply: value => { hearthFilesSearch = value; drawHearthFiles(); } }) },
    { field: "bytes", headerName: "Size", type: "rightAligned", filter: false, valueFormatter: cell => fileSize(cell.value) },
    { field: "savedAt", headerName: "Saved", filter: false, valueFormatter: cell => stamp(cell.value) },
    { field: "earlierVersionsInAll", headerName: "Earlier Versions", type: "rightAligned", filter: false }
  ], shown, { pagination: false });
}

// An empty table reads as nothing kept, so it says when Hearth was not asked or did not answer instead.
function hearthFilesSaid(listed) {
  if (!listed) return "Files show once Hearth answers";
  if (!listed.answered) return `Files not read: ${listed.reason || "Hearth did not answer"}`;
  const files = (listed.answer || {}).files || [];
  return `Files: ${files.length} | Size: ${fileSize(files.reduce((sum, file) => sum + file.bytes, 0))}`;
}

async function loadHearth() {
  // A read can take thirty seconds, so one begun before Stop was pressed is not drawn over what came after it.
  const read = ++hearthRead;
  // Stop is there before Hearth answers, since it is wanted most when Hearth does not.
  drawHearthSwitch();
  await readPage($("hearthStatus"), "Hearth", async () => {
    const answer = await callTool("get_hearth_status", {}).catch(error => { if (read === hearthRead) throw error; });
    if (read !== hearthRead) return null;
    drawHearth(answer);
    const listed = hearthStopped || !answer.answered ? null : await callTool("list_memory_files", {}).catch(error => { if (read === hearthRead) throw error; });
    if (read !== hearthRead) return null;
    $("hearthFilesStatus").textContent = hearthFilesSaid(listed);
    if (listed && listed.answered) hearthFiles = (listed.answer || {}).files || [];
    drawHearthFiles();
  });
}

async function switchHearth() {
  if (hearthStopped && !hearthStartArmed) { hearthStartArmed = true; drawHearthSwitch(); return; }
  const tool = hearthStopped ? "start_hearth" : "stop_hearth";
  hearthRead++;
  $("hearthSwitch").disabled = true;
  $("hearthStatus").textContent = hearthStopped ? "Starting Hearth" : "Stopping Hearth";
  try { await callTool(tool, {}); }
  catch (error) { drawHearthSwitch(); sayFailed($("hearthStatus"), `Hearth was not ${hearthStopped ? "started" : "stopped"}, press again`, error); return; }
  await loadHearth();
}

// Photos under Memory: each photo's words from find_photos and its picture from get_photo, a piece at a time, kept while the page is open. The
// side bar shows Photos once eve holds one, asked once a visit until she does; Documents' button opens it before then, to add the first.
const PHOTO_PIECE_BYTES = [256, 64, 16].map(kilobytes => kilobytes * 1024);
const photoPictures = {};
let photosHeld = false, photosAsked = false;
try { photosHeld = localStorage.getItem("eve.photos.held") === "1"; } catch (error) { /* asked again this visit */ }

function keepPhotosHeld() {
  photosHeld = true;
  try { localStorage.setItem("eve.photos.held", "1"); } catch (error) { /* asked again next visit */ }
  drawNav(PAGES.find(page => page.id === navPlace().id) || PAGES[0]);
}

async function askForPhotos() {
  if (photosHeld || photosAsked) return;
  photosAsked = true;
  try { if (((await callTool("find_photos", { count: 1 })).photos || []).length) keepPhotosHeld(); } catch (error) { /* a person who may not see photos has none */ }
}

async function photoPicture(photo) {
  const key = photo.photoId + photo.savedAt;
  if (photoPictures[key]) return photoPictures[key];
  const pieces = [];
  let count = 1;
  for (let piece = 1; piece <= count; piece++) {
    const answer = await callTool("get_photo", { photoId: photo.photoId, piece: piece });
    if (!answer.content) throw new Error(answer.message || "get_photo gave no picture");
    count = answer.pieces;
    pieces.push(Uint8Array.from(atob(answer.content), letter => letter.charCodeAt(0)));
  }
  return photoPictures[key] = URL.createObjectURL(new Blob(pieces, { type: "image/jpeg" }));
}

// The Popup Primitive, the one thing that opens over the page: its name and its x in the box, what is `inside`, `keys` beside the name and `foot` for buttons, each only
// where given, `look` wide for what is read and of-photo for a picture. Its x, Escape, a press outside it or a page change closes it, and what it held goes with it.
function popupPrimitive({ name, inside, keys = "", foot = "", look = "" }) {
  const popup = $("popup");
  popup.className = `popup ${look}`;
  $("popupName").textContent = name; $("popupKeys").innerHTML = keys; $("popupInside").innerHTML = inside; $("popupFoot").innerHTML = foot;
  popup.setAttribute("aria-label", name);
  if (!popup.open) popup.showModal();
  return popup;
}

// The Photo Primitive: the name it was given if it has one, a quiet line of who, where and when, what is going on, and why there is no picture when there is
// none. The file's own name says nothing to a person, so it is on hover alone. Opened, it has room beneath for what can be done with it.
function photoPrimitive(spec, opened) {
  return `<figure class="photo${opened ? " opened" : ""}"><div class="photo-frame"><img alt="${escapeText(spec.name || spec.facts)}" hidden><span class="photo-why">${escapeText(spec.why || "")}</span></div>`
    + `<figcaption${spec.file ? ` title="${escapeText(spec.file)}"` : ""}>${spec.name ? `<div class="photo-name">${escapeText(spec.name)}</div>` : ""}${spec.facts ? `<div class="dim">${escapeText(spec.facts)}</div>` : ""}${spec.words ? `<div class="photo-words">${escapeText(spec.words)}</div>` : ""}</figcaption>`
    + (opened ? `<div class="portrait-row"></div>` : "") + `</figure>`;
}
const sayNoPhoto = (image, why) => { image.closest(".photo").querySelector(".photo-why").textContent = why; };

// As much of a date as is known, 2026, 2026-12, a day or a minute, as every page writes one. It is the camera's own clock, so no time zone moves it.
function photoWhen(taken) {
  const [, year, month, day, clock] = /^(\d{4})(?:-(\d\d))?(?:-(\d\d))?(?:T(\d\d:\d\d))?/.exec(taken) || [];
  if (!month) return year || "";
  if (!day) return `${shortDate(`${year}-${month}-01`).split(" ")[0]} ${year}`;
  return clock && clock !== "00:00" ? whenShort(`${year}-${month}-${day}T${clock}:00`) : shortDate(`${year}-${month}-${day}`);
}

// Puts a picture in its frame. Pressed, the photo opens in the popup, drawn larger where spec's larger gives one, and the card stays as it is.
function showPhoto(image, spec, small) {
  image.src = small; image.hidden = false; image.tabIndex = 0; image.setAttribute("role", "button"); image.title = "See it large";
  image.onclick = () => openPhoto(spec, small);
  image.onkeydown = event => { if (event.key === "Enter" || event.key === " ") { event.preventDefault(); openPhoto(spec, small); } };
}
async function openPhoto(spec, small) {
  const photo = popupPrimitive({ name: spec.name || spec.facts || "Photo", inside: photoPrimitive(spec, true), look: "of-photo" }).querySelector(".photo"), image = photo.querySelector("img");
  image.onload = () => photo.style.setProperty("--shape", image.naturalWidth / image.naturalHeight);
  image.src = small; image.hidden = false;
  if (spec.onGraph) {
    const row = photo.querySelector(".portrait-row");
    row.innerHTML = buttonPrimitive(ON_THE_GRAPH);
    row.firstChild.onclick = () => choosePortrait(image, spec.onGraph);
  }
  if (!spec.larger) return;
  try {
    const large = await spec.larger();
    if (image.isConnected) image.src = large;
  } catch (error) { image.title = "The larger picture could not be read: " + error.message; }
}

const JPEG_WORDS = "data:image/jpeg;base64,";
async function largeHearthPhoto(name) {
  const said = await callTool("get_hearth_photo", { name: name }), answer = said.answer || {};
  if (!answer.picture) throw Object.assign(new Error(answer.why || answer.failed || answer.refused || said.reason || "Hearth did not answer"), { silent: !said.answered });
  return JPEG_WORDS + answer.picture;
}

const ON_THE_GRAPH = { words: "Put on the graph", data: { portrait: "" } };
let photosLoads = 0;
async function loadPhotos() {
  const search = $("photosSearch").value.trim(), load = ++photosLoads;
  let photos = [], specs = [];
  $("photosMore").hidden = true;
  await readPage($("photosStatus"), "your photos", async () => {
    photos = (await callNewest("find_photos", { search: search, count: 20 })).photos || [];
    if (photos.length && !photosHeld) keepPhotosHeld();
    specs = photos.map(photo => ({ name: photo.name, words: photo.description, file: photo.keptAt,
      facts: [photo.people.concat(photo.pets).join(", "), photo.place, photo.taken && "Taken " + (photo.takenSureness === "About" ? "about " : "") + photoWhen(photo.taken)].filter(Boolean).join(" · ") }));
    $("photoCards").innerHTML = specs.map(spec => photoPrimitive(spec)).join("");
    return photos.length ? `Photos: ${photos.length}` : search ? "No photo found" : "No photos yet";
  });
  const images = [...$("photoCards").querySelectorAll("img")], file = photo => photo.storedIn === "Hearth" ? photo.keptAt.split("/").pop() : "";
  // A search is over the words eve holds, and most pictures on Hearth have none yet.
  const listed = search ? null : loadHearthPhotos(1, load, photos.map((photo, index) => ({ file: file(photo), image: images[index], spec: specs[index] })));
  for (let index = 0; index < photos.length; index++) {
    const image = images[index];
    if (!image.isConnected) return;
    if (file(photos[index])) { sayNoPhoto(image, "Reading from Hearth"); continue; }
    try {
      showPhoto(image, { ...specs[index], onGraph: photos[index] }, await photoPicture(photos[index]));
    }
    catch (error) { sayFailed($("photosStatus"), notRead($("photosStatus"), photos[index].name), error); }
  }
  // One on Hearth that its first page didn't bring is asked for by name, so its card isn't left empty until its page comes. A silent Hearth is asked once.
  await listed;
  let silent = "";
  for (let index = 0; index < photos.length; index++) {
    const image = images[index], name = file(photos[index]);
    if (!name || !image.hidden) continue;
    if (!image.isConnected) return;
    try {
      if (silent) throw new Error(silent);
      const picture = await largeHearthPhoto(name);
      if (image.hidden) showPhoto(image, specs[index], picture);
    }
    catch (error) {
      if (error.silent) silent = error.message;
      sayNoPhoto(image, "Not read from Hearth: " + error.message);
    }
  }
}

// The pictures in Hearth's Photos folder, a page of small ones at a time, straight from Hearth and kept nowhere else. One eve already has words for shows on
// its own card.
async function loadHearthPhotos(page, load, cards) {
  const status = $("photosStatus"), more = $("photosMore");
  more.disabled = true;
  const before = status.textContent.split(" | ")[0], say = words => { status.textContent = `${before} | ${words}`; };
  say("Reading Hearth's pictures");
  try {
    const said = await callTool("list_hearth_photos", { page: page });
    if (load !== photosLoads) return;
    const answer = said.answer || {}, why = answer.failed || answer.refused || said.reason;
    if (!answer.photos) { say(`Hearth's pictures not read: ${why || "Hearth did not answer"}`); more.disabled = false; return; }
    for (const photo of answer.photos) {
      let { image, spec } = cards.find(card => card.file && card.file === photo.name) || {}, large = "";
      if (!image) {
        // When it was taken is the camera's own word; without one the file's time is said to be that.
        spec = { facts: photo.taken ? `Taken ${photoWhen(photo.taken)}` : `File from ${shortDate(photo.changed)}`, why: photo.why, file: photo.name };
        $("photoCards").insertAdjacentHTML("beforeend", photoPrimitive(spec));
        image = $("photoCards").lastElementChild.querySelector("img");
      }
      if (photo.picture && image.hidden) showPhoto(image, { ...spec, larger: async () => large = large || await largeHearthPhoto(photo.name) }, JPEG_WORDS + photo.picture);
    }
    say(`On Hearth: ${answer.through} of ${answer.held}`);
    more.hidden = page >= answer.pages; more.disabled = false;
    more.onclick = () => loadHearthPhotos(page + 1, load, cards);
  } catch (error) { if (load === photosLoads) { more.disabled = false; sayFailed(status, notRead(status, "Hearth's pictures"), error); } }
}

// A face put on the graph: the person presses it on the photo, sizes the circle and says which node it is; eve never picks a face or names one.
// What is sent is the square around the circle, small, so the photo itself never reaches the graph.
const PORTRAIT_PIXELS = 160;

function choosePortrait(image, photo) {
  const frame = image.parentElement, row = image.closest(".photo").querySelector(".portrait-row");
  // The person is on the graph by their own first name, so You is that word and is not offered twice.
  const you = String(tokenClaims().name || "").trim().toLowerCase().split(/\s+/)[0];
  const words = [...new Set(photo.people.concat(photo.pets).flatMap(name => name.toLowerCase().match(/\p{L}{2,}/gu) || []))].filter(word => word !== you);
  row.innerHTML = `<span class="portrait-hint">Press the face</span>${sliderPrimitive({ label: "Circle", least: 8, most: 100, step: 1, value: 35, width: 120, title: "How much of the photo the circle takes" })}
    ${menuPrimitive({ title: "Which node on the graph it is", choices: (you ? [[you, "You"]] : []).concat(words) })}
    ${buttonPrimitive({ words: "Save", data: { save: "" } })}${buttonPrimitive({ words: "Show its icon", data: { off: "" }, title: "Take the picture off that node" })}${buttonPrimitive({ words: "Cancel", data: { cancel: "" } })}`;
  const circle = document.createElement("div"), size = row.querySelector("input"), hint = row.querySelector(".portrait-hint");
  circle.className = "portrait-circle";
  frame.appendChild(circle);
  let centre = { x: .5, y: .5 };
  // Where the picture itself is drawn, since it is fitted inside its box with room left at the sides.
  const drawn = () => {
    const scale = Math.min(image.clientWidth / image.naturalWidth, image.clientHeight / image.naturalHeight), width = image.naturalWidth * scale, height = image.naturalHeight * scale;
    return { left: image.offsetLeft + (image.clientWidth - width) / 2, top: image.offsetTop + (image.clientHeight - height) / 2, width: width, height: height };
  };
  const draw = () => {
    const box = drawn(), across = Math.min(box.width, box.height) * size.value / 100;
    centre.x = Math.min(1 - across / 2 / box.width, Math.max(across / 2 / box.width, centre.x));
    centre.y = Math.min(1 - across / 2 / box.height, Math.max(across / 2 / box.height, centre.y));
    Object.assign(circle.style, { width: across + "px", height: across + "px", left: box.left + centre.x * box.width - across / 2 + "px", top: box.top + centre.y * box.height - across / 2 + "px" });
  };
  const watch = new ResizeObserver(draw);
  watch.observe(image);
  frame.onclick = event => {
    const box = drawn(), at = frame.getBoundingClientRect();
    centre = { x: (event.clientX - at.left - box.left) / box.width, y: (event.clientY - at.top - box.top) / box.height };
    draw();
  };
  size.oninput = draw;
  const done = message => {
    watch.disconnect(); circle.remove(); frame.onclick = null;
    row.innerHTML = `${buttonPrimitive(ON_THE_GRAPH)}<span class="dim">${escapeText(message)}</span>`;
    row.querySelector("[data-portrait]").onclick = () => choosePortrait(image, photo);
  };
  row.querySelector("[data-cancel]").onclick = () => done("");
  const save = async (button, content) => {
    button.disabled = true;
    try {
      const answer = await callTool("set_portrait", Object.assign({ node: row.querySelector("select").value }, content));
      if (!answer.set) { hint.textContent = answer.message; button.disabled = false; return; }
      // The graph is read again when next opened, so the change is on it.
      graphRead = false;
      done(answer.message);
    } catch (error) { sayFailed(hint, "The picture was not saved, press it again", error); button.disabled = false; }
  };
  row.querySelector("[data-off]").onclick = event => save(event.target, {});
  row.querySelector("[data-save]").onclick = event => {
    const across = Math.min(image.naturalWidth, image.naturalHeight) * size.value / 100, canvas = document.createElement("canvas");
    canvas.width = canvas.height = PORTRAIT_PIXELS;
    canvas.getContext("2d").drawImage(image, centre.x * image.naturalWidth - across / 2, centre.y * image.naturalHeight - across / 2, across, across, 0, 0, PORTRAIT_PIXELS, PORTRAIT_PIXELS);
    save(event.target, { content: canvas.toDataURL("image/jpeg", .85).split(",")[1] });
  };
  draw();
}

const sayPhotoChosen = () => { const file = $("photoFile").files[0]; $("photoChosen").textContent = file ? file.name : "No file chosen"; };
// The picture sent in pieces with its fingerprint; a gateway that refuses a piece is tried with smaller ones, so no limit is written down here.
async function addPhoto() {
  const file = $("photoFile").files[0], names = id => $(id).value.split(",").map(name => name.trim()).filter(Boolean);
  if (!file || !$("photoDescription").value.trim()) { $("photoAddResult").textContent = "Choose a photo and say what is going on in it."; return; }
  $("photoAdd").disabled = true;
  try {
    const picture = new Uint8Array(await file.arrayBuffer());
    const fingerprint = [...new Uint8Array(await crypto.subtle.digest("SHA-256", picture))].map(byte => byte.toString(16).padStart(2, "0")).join("");
    const words = { description: $("photoDescription").value.trim(), people: names("photoPeople"), pets: names("photoPets"), place: $("photoPlace").value.trim(), taken: $("photoTaken").value.trim() };
    let answer = null;
    for (const size of PHOTO_PIECE_BYTES) {
      const pieces = Math.ceil(picture.length / size);
      try {
        for (let piece = 1; piece <= pieces; piece++) {
          $("photoAddResult").textContent = `Sending ${piece} of ${pieces}`;
          const bytes = picture.subarray((piece - 1) * size, piece * size);
          let text = "";
          for (let at = 0; at < bytes.length; at += 8192) text += String.fromCharCode(...bytes.subarray(at, at + 8192));
          answer = await callTool("add_photo", Object.assign({ content: btoa(text), fingerprint: fingerprint, piece: piece, pieces: pieces }, piece === pieces ? words : {}));
          if (piece < pieces && answer.piece !== piece) break;
        }
        break;
      } catch (error) { if (size === PHOTO_PIECE_BYTES[PHOTO_PIECE_BYTES.length - 1] || !token()) throw error; }
    }
    $("photoAddResult").textContent = answer.message;
    if (answer.added) {
      ["photoFile", "photoDescription", "photoPeople", "photoPets", "photoPlace", "photoTaken"].forEach(id => $(id).value = "");
      sayPhotoChosen();
      // The row lands through the Event Hub, a batch every ten seconds, so the photos are read again once it has.
      const readAgain = () => { if (navPlace().id === "photos") loadPhotos(); };
      setTimeout(readAgain, AUTO_REFRESH_MILLISECONDS);
    }
  } catch (error) { sayFailed($("photoAddResult"), "The photo was not added, press Add again", error); }
  finally { $("photoAdd").disabled = false; }
}

// Documents under Memory: Hearth's folders and naming rules as StorageLayout holds them for the sorter, written into the page at deploy, so
// the page shows the rules the sorter follows and needs no read of its own. Files, read through get_files, follow once Hearth holds them.
const STORAGE_LAYOUT = __STORAGELAYOUT__;
let documentsTab = "directories";
const storageFilter = { directory: "", appliesTo: [], rule: "" };

function openDocumentsTab(tab) {
  documentsTab = tab === "rules" ? "rules" : "directories";
  showTab("documentsTabs", documentsTab, { directories: "storageDirectories", rules: "storageRules" });
  return documentsTab === "directories" ? drawStorageDirectories() : drawStorageRules();
}

function drawStorageDirectories() {
  const search = storageFilter.directory.toLowerCase();
  const rows = STORAGE_LAYOUT.folders.filter(row => !search || [row.name, row.holds, row.sortedBy].some(text => text.toLowerCase().includes(search)));
  dataTable($("storageDirectoriesTable"), [
    { field: "name", width: 170, flex: 0, headerComponent: headerFilter({ title: "Directory", value: () => storageFilter.directory, apply: value => { storageFilter.directory = value; drawStorageDirectories(); } }) },
    { field: "holds", headerName: "What Belongs", flex: 2, wrapText: true, autoHeight: true },
    { field: "sortedBy", headerName: "Sorted By", flex: 1, wrapText: true, autoHeight: true, cellClass: "dim" }
  ], rows, { pagination: false, defaultColDef: { sortable: false, filter: false, resizable: true } });
  $("storageDirectoriesStatus").textContent = `Directories: ${rows.length === STORAGE_LAYOUT.folders.length ? "" : rows.length + " of "}${STORAGE_LAYOUT.folders.length} planned in ${STORAGE_LAYOUT.root}`;
}

function drawStorageRules() {
  const search = storageFilter.rule.toLowerCase();
  const rows = STORAGE_LAYOUT.rules.filter(row => (!storageFilter.appliesTo.length || storageFilter.appliesTo.includes(row.appliesTo))
    && (!search || [row.rule, row.example].some(text => text.toLowerCase().includes(search))));
  dataTable($("storageRulesTable"), [
    { field: "appliesTo", width: 150, flex: 0, headerComponent: headerFilter({ title: "Applies To", multi: () => [...new Set(STORAGE_LAYOUT.rules.map(row => row.appliesTo))],
      value: () => storageFilter.appliesTo.join(", "), chosen: () => storageFilter.appliesTo, apply: value => { storageFilter.appliesTo = value; drawStorageRules(); } }) },
    { field: "rule", flex: 2, wrapText: true, autoHeight: true, headerComponent: headerFilter({ title: "Rule", value: () => storageFilter.rule, apply: value => { storageFilter.rule = value; drawStorageRules(); } }) },
    { field: "example", headerName: "Example", flex: 1, wrapText: true, autoHeight: true, cellClass: "dim" }
  ], rows, { pagination: false, defaultColDef: { sortable: false, filter: false, resizable: true } });
  $("storageRulesStatus").textContent = `Rules: ${rows.length === STORAGE_LAYOUT.rules.length ? "" : rows.length + " of "}${STORAGE_LAYOUT.rules.length}`;
}

// Every decision as its latest row from get_decisions, newest first, filtered from its headings in the page since one read holds them all;
// a row pressed expands below the table to what was decided, why, what would reopen it, its history and the queue item it settled.
let decisionsRows = [], decisionOpen = "";
const decisionsFilter = { kinds: [], subjects: [], statuses: [], since: "Any Time", search: "" };
const DECISION_TIMES = { "Any Time": 0, "Last 7 Days": 7, "Last 30 Days": 30, "Last 90 Days": 90 };
const decisionChoices = field => [...new Set(decisionsRows.map(row => row[field] || "None"))].sort();

function shownDecisions() {
  const days = DECISION_TIMES[decisionsFilter.since] || 0, after = days ? Date.now() - days * 86400000 : 0, search = decisionsFilter.search.toLowerCase();
  const within = (chosen, value) => !chosen.length || chosen.includes(value || "None");
  return decisionsRows.filter(row => within(decisionsFilter.kinds, row.kind) && within(decisionsFilter.subjects, row.subject) && within(decisionsFilter.statuses, row.status)
    && (!after || Date.parse(row.savedAt) >= after)
    && (!search || [row.decisionId, row.title, row.decided, row.why, row.reopensIf].some(text => (text || "").toLowerCase().includes(search))));
}

function drawDecisions() {
  const rows = shownDecisions();
  const multi = (title, field, key) => headerFilter({ title: title, multi: () => decisionChoices(field), value: () => decisionsFilter[key].join(", "), chosen: () => decisionsFilter[key], apply: value => { decisionsFilter[key] = value; drawDecisions(); } });
  dataTable($("decisionsTable"), [
    { field: "savedAt", width: 170, flex: 0, cellClass: "dim", valueFormatter: cell => stamp(cell.value),
      headerComponent: headerFilter({ title: "Saved", choices: Object.keys(DECISION_TIMES), value: () => decisionsFilter.since === "Any Time" ? "" : decisionsFilter.since, apply: value => { decisionsFilter.since = value; drawDecisions(); } }) },
    { field: "kind", width: 110, flex: 0, headerComponent: multi("Kind", "kind", "kinds") },
    { field: "subject", width: 140, flex: 0, cellClass: "dim", headerComponent: multi("Subject", "subject", "subjects") },
    { field: "status", width: 110, flex: 0, headerComponent: multi("Status", "status", "statuses") },
    { field: "title", flex: 1, tooltipField: "title", headerComponent: headerFilter({ title: "Title", value: () => decisionsFilter.search, apply: value => { decisionsFilter.search = value; drawDecisions(); } }) }
  ], rows, { pagination: false, defaultColDef: { sortable: false, filter: false, resizable: true }, rowSelection: { mode: "singleRow", checkboxes: false, enableClickSelection: true },
    onRowClicked: event => showDecision(decisionOpen === event.data.decisionId ? null : event.data) });
  const narrowed = rows.length !== decisionsRows.length;
  $("decisionsStatus").textContent = decisionsRows.length ? `Decisions: ${narrowed ? `${rows.length.toLocaleString()} of ` : ""}${decisionsRows.length.toLocaleString()}` : "No decisions recorded";
}

async function showDecision(row) {
  decisionOpen = row ? row.decisionId : "";
  $("decisionHeading").textContent = row ? row.title || row.decisionId : "Press a decision to read it whole here, and again to collapse it.";
  $("decisionFacts").textContent = row ? [row.kind, row.subject, row.status, row.replacedBy && "replaced by " + row.replacedBy, row.decisionId].filter(Boolean).join(" · ") : "";
  $("decisionClose").disabled = !row;
  if (!row) { $("decisionText").innerHTML = ""; return; }
  const part = (label, text) => text ? `<div class="rule-heading level-3">${label}</div>` + markdownHtml(text) : "";
  const settled = row.itemId ? `<div class="rule-heading level-3">Queue Item</div><div class="rule-text"><a href="#queue/everyone/todo" data-item="${escapeText(row.itemId)}">${escapeText(row.itemId)}</a></div>` : "";
  const draw = history => {
    $("decisionText").innerHTML = part("Decided", row.decided) + part("Why", row.why) + part("Reopens If", row.reopensIf) + settled
      + `<div class="rule-heading level-3">History</div>` + history;
    $("decisionText").querySelectorAll("[data-item]").forEach(link => link.onclick = () => { queueOpenAfterLoad = link.dataset.item; });
  };
  draw(`<div class="dim">Reading its history</div>`);
  try {
    const history = ((await callTool("get_decisions", { decisionId: row.decisionId })).history || []).slice().reverse();
    await knowPeople(history.map(each => each.savedBy));
    if (decisionOpen !== row.decisionId) return;
    draw(history.map(each => `<div class="history-row"><span class="when">${escapeText(stamp(each.savedAt))}</span> ${escapeText([whoName(each.savedBy), each.status, each.replacedBy && "replaced by " + each.replacedBy].filter(Boolean).join(", "))}</div>`).join(""));
  } catch (error) { if (decisionOpen === row.decisionId) draw(`<div class="dim">${failedWords("Its history could not be read, press Refresh", error)}</div>`); }
}

async function loadDecisions() {
  await readPage($("decisionsStatus"), "the decisions", async () => {
    decisionsRows = ((await callTool("get_decisions", {})).decisions || []).slice().sort((a, b) => Date.parse(b.savedAt) - Date.parse(a.savedAt));
    drawDecisions();
    const open = decisionsRows.find(row => row.decisionId === decisionOpen);
    if (decisionOpen && !open) showDecision(null);
  });
}

// eve's journal from read_journal, newest first and whole: hers alone to write, so the page only reads. A corrected entry stays and says what corrected it.
function journalHtml(entries) {
  const when = entry => stamp(entry.writtenAt), byId = new Map(entries.map(entry => [entry.entryId, entry]));
  return entries.map(entry => {
    const corrected = byId.get(entry.corrects), later = entries.find(each => each.corrects === entry.entryId);
    const notes = [entry.kind, (entry.topics || []).join(", "), entry.corrects && `corrects the entry of ${corrected ? when(corrected) : entry.corrects}`, later && `corrected ${when(later)}`].filter(Boolean).join(" · ");
    return `<div class="rule-heading level-3">${escapeText(when(entry))}</div>${markdownHtml(entry.text)}<div class="dim">${escapeText(notes)}</div>`;
  }).join("");
}

async function loadJournal() {
  await readPage($("journalStatus"), "the journal", async () => {
    const entries = ((await callTool("read_journal", { count: 500 })).entries || []).slice().sort((a, b) => Date.parse(b.writtenAt) - Date.parse(a.writtenAt));
    $("journalView").innerHTML = journalHtml(entries);
    return entries.length ? `Entries: ${entries.length.toLocaleString()}` : "Nothing written yet";
  });
}

// eveDiagram.drawio as committed on main, read from GitHub and drawn by the diagrams.net viewer, every page of it, so the diagram is never packaged.
const DIAGRAM_URL = "__DIAGRAM__";
const diagramViewers = new Map();
// A frame's viewer, loaded once and told each drawing; one that did not load is loaded again the next time it is asked for.
function openDiagramViewer(frame) {
  if (!diagramViewers.has(frame)) diagramViewers.set(frame, new Promise((resolve, reject) => {
    const answered = event => {
      if (event.source !== frame.contentWindow || !event.data || !event.data.diagramViewer) return;
      window.removeEventListener("message", answered);
      if (event.data.diagramViewer === "ready") resolve();
      else { diagramViewers.delete(frame); reject(new Error("the diagrams.net viewer did not load")); }
    };
    window.addEventListener("message", answered);
    frame.srcdoc = DIAGRAM_PAGE;
  }));
  return diagramViewers.get(frame);
}
function colourDiagrams() {
  // A frame that closed with the popup is forgotten.
  for (const frame of [...diagramViewers.keys()]) if (!frame.isConnected) diagramViewers.delete(frame); else frame.contentWindow.postMessage({ background: roleColour("surface"), dark: document.documentElement.dataset.colours !== "light" }, "*");
}
async function readDiagrams() {
  if (!DIAGRAM_URL) throw new Error("No repository named at deploy, so there is no diagram to read");
  const response = await fetch(DIAGRAM_URL, { cache: "no-store" });
  if (!response.ok) throw new Error(`GitHub answered ${response.status}`);
  return [...new DOMParser().parseFromString(await response.text(), "text/xml").getElementsByTagName("diagram")];
}
// One page of the file drawn alone, unless another was asked for while the viewer loaded.
async function drawDiagram(frame, page, wanted = () => true) {
  await openDiagramViewer(frame);
  colourDiagrams();
  if (wanted()) frame.contentWindow.postMessage({ drawing: `<mxfile>${new XMLSerializer().serializeToString(page)}</mxfile>` }, "*");
}
async function loadDiagram() {
  if (!DIAGRAM_URL) { $("diagramStatus").textContent = "No repository named at deploy, so there is no diagram to read"; return; }
  await readPage($("diagramStatus"), "the diagrams", async () => {
    // One tab a diagram, each drawn alone and fitted to the box's width.
    const pages = await readDiagrams();
    const show = index => {
      showTab("diagramTabs", String(index), {});
      return drawDiagram($("diagramView"), pages[index]);
    };
    $("diagramTabs").innerHTML = tabsInside(pages.map((page, index) => [index, page.getAttribute("name") || "Page " + (index + 1)]));
    wireTabs("diagramTabs", tab => show(Number(tab)));
    if (pages.length) await show(0);
    return "eveDiagram.drawio from main";
  });
}

// The page eve opens on, its first panel Cost's last five days, more panels joining it as pages land.

// A release pressed is copied whole, its build, when and changes, so it can be pasted into a chat.
const releaseText = release => `${release.heading}, ${release.when}\n${release.changes.map(change => "- " + change.replace(/^• /, "")).join("\n")}`;

// What a thing is about as its icon, its word on hover and read aloud; a thing that does not say wears eve's own e.
const subjectIcon = about => `<span class="subject-icon"${about ? ` role="img" title="${escapeText(about)}" aria-label="${escapeText(about)}"` : " aria-hidden=\"true\""}>${SUBJECT_ICONS[about] || SUBJECT_ICONS[""]}</span>`;

// The releases shown and the address of the file they came in. A page open since before a deploy still holds the old ones, so each refresh asks the page as
// served now which contents file it names and reads the releases there, only when it is another one; no tool is needed, since they are the page's own.
let whatsNew = WHATS_NEW, whatsNewReadAt = new Date(), whatsNewFrom = (document.querySelector('script[src*="contents.js?content="]') || {}).src || "";
async function readWhatsNew() {
  const named = /src="([^"]*contents\.js\?content=[0-9a-f]+)"/.exec(await (await fetch(HOME, { cache: "no-store" })).text());
  if (!named) return;
  if (named[1] !== whatsNewFrom) {
    const line = /^const WHATS_NEW = (.*);$/m.exec(await (await fetch(named[1])).text());
    if (!line) return;
    whatsNew = JSON.parse(line[1]); whatsNewFrom = named[1];
  }
  whatsNewReadAt = new Date();
}

// What's New as a Queue Widget: a pill a change, its maker, when and build beneath it; one pressed copies its release.
const whatsNewWidget = {
  empty: "Nothing listed for this build",
  readAt: () => whatsNewReadAt,
  read: async refreshing => {
    if (refreshing) await readWhatsNew().catch(() => { });
    return whatsNew.flatMap((release, index) => release.notes.map(note => ({ id: String(index), icon: note.about, title: note.title, sentence: note.sentence, hover: "Press to copy", parts: [note.maker, release.at ? formatWhen(release.at).replace(/:\d\d /, " ") : "", release.build] })));
  },
  press: async (index, pill) => {
    const line = pill.querySelector(".status-line"), words = line.textContent;
    try { await navigator.clipboard.writeText(releaseText(whatsNew[Number(index)])); line.textContent = "Copied"; }
    catch (error) { line.textContent = "Could not copy"; }
    setTimeout(() => { line.textContent = words; }, 1500);
  }
};

// The web interface's one table, AG Grid Community: columns sorted and filtered from their headings, sized to its panel, in the one look;
// every table of rows on the web draws through it.
const TABLE_THEME = typeof agGrid === "undefined" ? undefined : agGrid.themeQuartz.withParams({ backgroundColor: "var(--surface)", foregroundColor: "var(--panel-ink)", headerBackgroundColor: "var(--tint)", borderColor: "var(--panel-line)", fontFamily: CHART_FONT.family, fontSize: "var(--font-table)", headerFontSize: "var(--font-table)", rowHeight: "calc(32px * var(--spacing))", headerHeight: "calc(34px * var(--spacing))", spacing: "calc(4px * var(--spacing))" });

// A menu where something was pressed, each choice its words and what it does; a press anywhere else closes it.
function openPressMenu(x, y, choices) {
  document.querySelectorAll(".press-menu").forEach(menu => menu.remove());
  const menu = document.createElement("div");
  menu.className = "hf-pop press-menu";
  menu.innerHTML = choices.map(([words]) => `<div class="hf-option">${escapeText(words)}</div>`).join("");
  document.body.appendChild(menu);
  menu.style.left = Math.max(0, Math.min(x, innerWidth - menu.offsetWidth)) + "px"; menu.style.top = Math.max(0, Math.min(y, innerHeight - menu.offsetHeight)) + "px";
  const close = () => { menu.remove(); document.removeEventListener("click", close); };
  setTimeout(() => document.addEventListener("click", close), 0);
  menu.querySelectorAll(".hf-option").forEach((option, index) => option.onclick = event => { event.stopPropagation(); close(); choices[index][1](); });
}

// A Copy button says Copied for a moment, or what stopped it, then Copy again.
async function copyWith(button, text) {
  // The words stand last in the button, after its icon.
  const says = button.lastChild;
  try { await navigator.clipboard.writeText(text); says.textContent = "Copied"; } catch (error) { says.textContent = "Not copied"; }
  clearTimeout(button.saying);
  button.saying = setTimeout(() => { says.textContent = "Copy"; }, 1500);
}

// Any table can offer Copy: copy.text writes one row and copy.button is its button. A press chooses a row, Ctrl or Shift several, and a right press,
// or a press held on a phone, offers Copy where it was made.
function copyOptions(copy) {
  const chosen = table => table.getSelectedNodes().sort((one, other) => one.rowIndex - other.rowIndex).map(node => node.data);
  const copyChosen = table => copyWith(copy.button, chosen(table).map(copy.text).join("\n\n"));
  return {
    rowSelection: { mode: "multiRow", checkboxes: false, headerCheckbox: false, enableClickSelection: true },
    enableCellTextSelection: true, preventDefaultOnContextMenu: true,
    onGridReady: ready => { copy.button.onclick = () => copyChosen(ready.api); },
    onSelectionChanged: change => { copy.button.disabled = !change.api.getSelectedNodes().length; },
    onCellContextMenu: pressed => {
      if (!pressed.node.isSelected()) pressed.node.setSelected(true, true);
      const at = (pressed.event.touches && pressed.event.touches[0]) || pressed.event;
      openPressMenu(at.clientX, at.clientY, [["Copy", () => copyChosen(pressed.api)]]);
    }
  };
}

function dataTable(element, columns, rows, options) {
  const { copy, ...given } = options || {};
  if (copy) copy.button.disabled = true;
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
    ...(copy ? copyOptions(copy) : {}),
    ...given
  });
  return element.table;
}

// Every dashboard is gridstack.js's grid, its widgets panels with a title and a body, placed where the owner last left them in this browser.
let dashboard = null;

// Sixty across divides evenly by every count of columns a person may choose, and twelve rows fill the page's height.
const WIDGET_ACROSS = 60, WIDGET_ROWS = 12;
// Every position in code is drawn for three columns, and a column is about this wide where the page chooses how many.
const COLUMNS_IN_CODE = 3, COLUMN_WIDTH = 380;
// The least a widget can be sized to by hand, in pixels: its heading and one line, and words that still read.
const WIDGET_LEAST = { width: 200, height: 110 };
// A phone shows one column, and only the wide page's layouts are kept, so a move there never narrows the widgets on a wide page.
const WIDGET_COLUMNS = { breakpointForWindow: true, columnMax: WIDGET_ACROSS, breakpoints: [{ w: 700, c: 1 }] };
const isOneColumn = () => window.innerWidth <= WIDGET_COLUMNS.breakpoints[0].w;

// The count chosen, or under Auto as many as the page's width holds, two at least and six at most.
const widgetColumnCount = (choice, width) => Number(choice) || Math.min(6, Math.max(2, Math.round(width / COLUMN_WIDTH)));

// Where a widget new to an arranged page goes: its neighbor's size, at its right, at its left where the right has no room, else beneath it.
function besideNeighbor(at) {
  const x = at.x + 2 * at.w <= WIDGET_ACROSS ? at.x + at.w : at.x >= at.w ? at.x - at.w : at.x;
  return { x: x, y: x === at.x ? at.y + at.h : at.y, w: at.w, h: at.h };
}

// What this browser kept of a dashboard: the columns chosen, the count last shown and a layout for each count. One kept before columns could be chosen
// was twelve across and six rows to the page; it opens as it stood, under three, and is left where it was kept, so it is never carried over twice.
function readWidgetLayouts(key) {
  const read = name => { try { return JSON.parse(localStorage.getItem(name) || "null"); } catch (error) { return null; } };
  const kept = read(key + ".layouts");
  if (kept && kept.layouts) return kept;
  const before = Object.entries(read(key) || {});
  if (!before.length) return { choice: "", shown: 0, layouts: {} };
  const carried = Object.fromEntries(before.map(([id, at]) => [id, { x: at.x * 5, y: at.y * 2, w: at.w * 5, h: at.h * 2 }]));
  return { choice: String(COLUMNS_IN_CODE), shown: COLUMNS_IN_CODE, layouts: { [COLUMNS_IN_CODE]: carried } };
}

// Widgets laid evenly in so many columns, in the order they read in and each as tall as it was, the next always in the shortest column; one as wide as
// the page stays so.
function spreadWidgets(positions, count) {
  const width = WIDGET_ACROSS / count, feet = Array(count).fill(0), laid = {};
  Object.entries(positions).sort(([, a], [, b]) => a.y - b.y || a.x - b.x).forEach(([id, at]) => {
    const whole = at.w >= WIDGET_ACROSS;
    const y = whole ? Math.max(...feet) : Math.min(...feet), column = whole ? 0 : feet.indexOf(y);
    laid[id] = { x: column * width, y: y, w: whole ? WIDGET_ACROSS : width, h: at.h };
    if (whole) feet.fill(y + at.h); else feet[column] = y + at.h;
  });
  return laid;
}

// The layout for a count: the one kept for it, with what was added under another count at its foot, or else the one last shown, spread evenly.
function widgetLayoutFor(kept, count, ids) {
  const shown = Object.fromEntries(Object.entries(kept.layouts[kept.shown] || {}).filter(([id]) => ids.includes(id)));
  const own = kept.layouts[count];
  if (!own) return spreadWidgets(shown, count);
  const foot = Math.max(0, ...Object.values(own).map(at => at.y + at.h));
  const added = spreadWidgets(Object.fromEntries(Object.entries(shown).filter(([id]) => !own[id])), count);
  Object.values(added).forEach(at => { at.y += foot; });
  return { ...added, ...own };
}

// Draws the widgets and gives back the columns chosen and the press that chooses others; a dashboard that offers no choice keeps the three in code.
function addWidgets(element, key, widgets, offersColumns) {
  const kept = offersColumns ? readWidgetLayouts(key) : { ...readWidgetLayouts(key), choice: String(COLUMNS_IN_CODE) };
  // A phone stacks the widgets in the order the layout last shown reads, and never makes one of its own. offsetWidth holds the scrollbar, so one that
  // comes and goes never changes the count.
  const countNow = () => isOneColumn() ? kept.shown || COLUMNS_IN_CODE : widgetColumnCount(kept.choice, element.offsetWidth);
  let count = countNow();
  // A widget taken off and added again arrives small, not where it was before, whichever count is shown.
  const arriving = widgets.filter(widget => widget.arrived);
  arriving.forEach(widget => Object.values(kept.layouts).forEach(layout => { delete layout[widget.id]; }));
  const ids = widgets.map(widget => widget.id);
  const inCode = () => Object.fromEntries(widgets.filter(widget => !widget.arrived).map((widget, place) => [widget.id, { x: 0, y: place, w: widget.position.w, h: widget.position.h }]));
  const saved = kept.shown ? widgetLayoutFor(kept, count, ids) : count === COLUMNS_IN_CODE ? {} : spreadWidgets(inCode(), count);

  const rowHeight = Math.max(30, Math.floor(element.clientHeight / WIDGET_ROWS));
  const grid = GridStack.init({ column: WIDGET_ACROSS, cellHeight: rowHeight, margin: 5, float: false }, element); // 5 a side, the 10 between panels everywhere
  grid.off("change");
  grid.removeAll();
  // Drawn again on a phone, the grid is at one column still; the widgets are placed as on a wide page first, the same every time.
  grid.updateOptions({ columnOpts: null });
  grid.column(WIDGET_ACROSS);
  // One narrower or shorter than the least already, as it was kept or in a column of a narrow page, stays as it is.
  const least = at => ({ minW: Math.min(at.w, Math.ceil(WIDGET_LEAST.width * WIDGET_ACROSS / (element.offsetWidth || Infinity))), minH: Math.min(at.h, Math.ceil(WIDGET_LEAST.height / rowHeight)) });
  let arrived = false;
  // One that belongs at the top, or beside a neighbor already placed, is placed last, so it pushes down what was kept there before it.
  const pushes = widget => !saved[widget.id] && (widget.top || saved[widget.beside]) ? 1 : 0;
  [...widgets].sort((a, b) => pushes(a) - pushes(b)).forEach(widget => {
    const known = saved[widget.id];
    const beside = !known && !widget.arrived && saved[widget.beside] ? besideNeighbor(saved[widget.beside]) : null;
    const position = known || beside || (widget.arrived ? { w: WIDGET_ACROSS / count, h: widget.position.h } : widget.position);
    // gridstack writes a widget's content as text, so the widget's markup is set on its content element after it is placed.
    // A widget of cards or pills is locked to its height, so it never shrinks its contents into a scroll.
    const held = widget.fixed ? { noResize: true, minH: widget.position.h, maxH: widget.position.h } : least(position);
    const placed = known || beside ? { x: position.x, y: position.y } : widget.top ? { x: 0, y: 0 } : { autoPosition: true };
    const item = grid.addWidget({ id: widget.id, ...placed, w: position.w, h: widget.fixed ? widget.position.h : position.h, ...held });
    if (widget.arrived || beside) arrived = true;
    const content = item.querySelector(".grid-stack-item-content");
    content.classList.add("panel", "widget");
    content.innerHTML = `<div class="panel-title"><span>${escapeText(widget.title)}</span><span class="heading-status" id="${widget.id}Status"></span>${widget.remove ? buttonPrimitive({ drawn: "cancel", title: `Take ${widget.title} off the dashboard`, data: { remove: "" } }) : ""}</div><div class="${widget.body}" id="${widget.id}"></div>`;
    if (widget.remove) content.querySelector("[data-remove]").onclick = () => widget.remove(widget.id);
  });
  const store = () => { try { localStorage.setItem(key + ".layouts", JSON.stringify(kept)); } catch (error) { /* kept for this visit */ } };
  const keep = () => {
    if (grid.getColumn() !== WIDGET_ACROSS) return;
    const positions = {};
    grid.getGridItems().forEach(item => { const node = item.gridstackNode; positions[node.id] = { x: node.x, y: node.y, w: node.w, h: node.h }; });
    kept.shown = count;
    kept.layouts[count] = positions;
    store();
  };
  // A widget just added is kept where it landed at once, so it comes back small on the next visit rather than at its full size.
  if (arrived) keep();
  // Told once every widget is in its place on the wide page, so a phone stacks them in the order that page reads.
  grid.updateOptions({ columnOpts: WIDGET_COLUMNS });
  grid.on("change", () => {
    keep();
    widgets.forEach(widget => { const body = $(widget.id); if (body && body.drawAgain) body.drawAgain(); else if (body && body.chart) body.chart.resize(); });
  });

  // The layout shown is kept under its own count before another is, so going back to it loses nothing.
  const arrange = () => {
    const next = countNow();
    if (next === count || grid.getColumn() !== WIDGET_ACROSS) return;
    keep();
    const layout = widgetLayoutFor(kept, next, ids);
    count = next;
    grid.load(ids.filter(id => layout[id]).map(id => ({ id: id, ...layout[id], ...least(layout[id]) })), false);
    keep();
  };
  if (element.widthWatcher) element.widthWatcher.disconnect();
  if (offersColumns) {
    // Once the page's width has settled, and after gridstack has come back from one column.
    let settling = 0;
    element.widthWatcher = new ResizeObserver(() => { clearTimeout(settling); settling = setTimeout(() => { if (element.offsetWidth) arrange(); }, 300); });
    element.widthWatcher.observe(element);
  }
  return { choice: kept.choice, chooseColumns: choice => { kept.choice = choice; store(); arrange(); } };
}

// Metadata as the desktop drew it. Words: a page of fifty from get_words with its columns as the desktop's, the
// Word, Tag and Appears in headings sorting it, each row's Exclude, and the Type and Lexicon filters laid open beside it. Locations: GeoNames'
// pill over its places, a line of pills a level, continents, then the countries of the one pressed, then its regions. Exclusions: the excluded
// and the proposed as pills in two drop areas, pressed or dragged across through set_excluded_words.
let metadataTab = "words";

function openMetadataTab(tab) {
  metadataTab = tab;
  showTab("metadataTabs", tab, { words: "metadataWords", exclusions: "metadataExclusions", locations: "metadataLocations", names: "metadataNames", dictionary: "metadataDictionary" });
  loadMetadata();
}

function loadMetadata() {
  if (metadataTab === "words") return loadWords();
  if (metadataTab === "locations") return loadLocations();
  if (metadataTab === "names") return loadNames();
  if (metadataTab === "dictionary") return loadDictionary();
  return loadExclusions();
}

let wordsPage = 0, wordsPages = 1, wordsSort = "Word", wordsDescending = false;
const wordsTypes = new Set(), wordsLexicons = new Set();
const WORD_TYPES = [["NOUN", "noun"], ["PROPN", "name"], ["VERB", "verb"], ["AUX", "helper verb"], ["ADJ", "adjective"], ["ADV", "adverb"], ["PRON", "pronoun"],
  ["DET", "determiner"], ["ADP", "preposition"], ["CCONJ,SCONJ", "conjunction"], ["PART", "particle"], ["NUM", "number"], ["INTJ", "interjection"], ["X,SYM", "other"]];
const LEXICONS = ["Treebank", "WordNet", "Wiktionary", "Brown"];

function drawWordsPane() {
  const list = (title, items, chosen) => `<div><div class="pane-title">${title}</div>${items.map(([value, label]) =>
    checkboxPrimitive({ label: label, value: value, checked: chosen.has(value), data: { pane: title } })).join("")}</div>`;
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
  // The table's place says it is reading from the first press, so a slow first read never looks like an empty page.
  if (!$("wordsTable").table) $("wordsTable").innerHTML = `<div class="reading">Reading words</div>`;
  const args = { search: $("wordsSearch").value.trim(), page: wordsPage, sort: wordsSort, descending: wordsDescending };
  if (wordsTypes.size) args.parts = [...wordsTypes];
  if (wordsLexicons.size) args.lexicons = [...wordsLexicons];
  await readPage($("wordsStatus"), "the words", async () => {
    const answer = await callNewest("get_words", args);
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
      { field: "word", headerName: "", flex: 1, cellRenderer: cell => buttonElement({ words: "Exclude", icon: "E711", title: "Put this word on the exclusion list, so it never becomes a node or an edge" },
        () => setExclusions([cell.value], true, "Excluded from Words")) }
    ], answer.words || [], { pagination: false, defaultColDef: { sortable: false, filter: false, resizable: true }, rowClassRules: { unused: params => params.data && params.data.used === false } });
    $("wordsPrevious").disabled = wordsPage === 0; $("wordsNext").disabled = wordsPage + 1 >= wordsPages;
    return `Page ${(wordsPage + 1).toLocaleString()} of ${wordsPages.toLocaleString()}: ${(answer.total || 0).toLocaleString()} words`;
  });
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
  $("sourcesStatus").textContent = "Reading the sources";
  const failed = () => ({ failed: "Could not be read, press Refresh" });
  const [words, locations, benchmarks, cost] = await Promise.all([
    callTool("get_words", { sources: true }).catch(failed),
    callTool("list_locations", {}).catch(failed),
    callTool("list_benchmarks", {}).catch(failed),
    callTool("get_cost", { days: 1 }).catch(failed)]);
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

// Each name list_names finds in the person's turns, with Not a Name, which excludes the word and purges what it made.
async function loadNames() {
  await readPage($("namesStatus"), "the names", async () => {
    const answer = await callTool("list_names", {});
    const names = answer.names || [];
    dataTable($("namesTable"), [
      { field: "name", headerName: "Name" },
      { field: "turns", headerName: "Transcripts", maxWidth: 110 },
      { field: "byPerson", headerName: "Yours", maxWidth: 110, headerTooltip: "Transcripts where you said it, not eve" },
      { field: "last", headerName: "Last", valueFormatter: cell => cell.value ? formatWhen(cell.value) : "" },
      { headerName: "", field: "name", maxWidth: 110, sortable: false, filter: false, cellRenderer: cell => buttonElement({ words: "Not a Name" }, async () => {
          $("namesStatus").textContent = `Taking out ${cell.value}`;
          try { await excludeAndPurge([cell.value], "Blocked as not a name on the web"); loadNames(); }
          catch (error) { sayFailed($("namesStatus"), `${cell.value} is still here, press Not a Name again`, error); }
        }) }
    ], names);
    return names.length ? `${names.length.toLocaleString()} names` : (answer.message || "No names found yet");
  });
}

// Words put on the stop list and every node and edge it made purged, as the graph's Delete and the Names tab's Not a Name both do.
async function excludeAndPurge(words, because) {
  await callTool("set_excluded_words", { words, because });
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
  await readPage($("locationsStatus"), "the locations", async () => {
    const answer = await callTool("list_locations", {});
    const locations = answer.locations || [];
    $("locationsTree").innerHTML = "";
    const count = countPlaces(locations);
    showLocationLevel(locations, 0);
    return count ? `${count.toLocaleString()} locations GeoNames holds; press a location for what it holds.` : "GeoNames is not imported; once it is, every place it holds is listed here.";
  });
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

// The person's own dictionary, the words the spelling pass leaves alone, each a pill that a press takes out.
function drawDictionary(answer) {
  $("dictionaryWords").innerHTML = (answer.words || []).map(word => buttonPrimitive({ words: word.word, pill: true, data: { word: word.word }, title: `Added ${stamp(word.at)}. Press to take it out` })).join("")
    || `<span class="empty">No words yet</span>`;
  $("dictionaryWords").querySelectorAll("[data-word]").forEach(pill => pill.onclick = () => setDictionary(pill.dataset.word, false));
}

async function loadDictionary() {
  await readPage($("dictionaryStatus"), "your dictionary", async () => drawDictionary(await callTool("get_dictionary_words", {})));
}

async function setDictionary(word, kept) {
  if (!word) { $("dictionaryStatus").textContent = "Type a word to add"; return; }
  $("dictionaryStatus").textContent = "Saving";
  try {
    const answer = await callTool("set_dictionary_words", { words: [word], kept: kept });
    if (answer.saved !== false) drawDictionary(answer);
    $("dictionaryStatus").textContent = answer.message;
  } catch (error) { $("dictionaryStatus").textContent = "Your dictionary could not be saved, try again"; $("dictionaryStatus").title = error.message; }
}

async function loadExclusions() {
  await readPage($("metadataStatus"), "the excluded words", async () => drawExclusions(await callTool("get_excluded_words", {})));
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
  } catch (error) { sayFailed($("metadataStatus"), "The words were not saved, try again", error); }
}


// The pages under Settings that change how eve answers: Instructions, Prompts, Packing and Rules. Each change is a new version, so none is lost.

// Purge: the kinds ticked, emptied for the person signed in alone, one purge_data call each, Transcripts last since the other rows are found
// through them. Costs are everyone's, so they are not offered here. The first press arms it, the second runs it.
const PURGE_KINDS = [["graph", "Graph", "the nouns, links and locations taken from your past transcripts"], ["logs", "Logs", "the record of what went wrong in them"],
  ["transcripts", "Transcripts", "every past prompt and response: what was said and what it ran on. The hourly backup keeps its copy"]];
let purgeArmed = false;

function drawPurge() {
  $("purgeKinds").innerHTML = PURGE_KINDS.map(([kind, name, about]) => checkboxPrimitive({ label: name, data: { purge: kind }, after: `<span class="dim">· ${about}</span>` })).join("<br>");
  $("purgeKinds").querySelectorAll("input").forEach(box => box.onchange = disarmPurge);
  disarmPurge();
}

function disarmPurge() { purgeArmed = false; $("purgeRun").innerHTML = buttonInside(BUTTONS.purgeRun); }

async function runPurge() {
  const kinds = [...$("purgeKinds").querySelectorAll("input:checked")].map(box => box.dataset.purge);
  if (!kinds.length) { $("purgeStatus").textContent = "Tick what to empty"; return; }
  if (!purgeArmed) { purgeArmed = true; $("purgeRun").innerHTML = buttonInside({ ...BUTTONS.purgeRun, words: "Press again to purge" }); $("purgeStatus").textContent = `Purge your own ${kinds.join(", ")}: this cannot be undone`; return; }
  disarmPurge();
  const said = [];
  for (const kind of kinds) {
    $("purgeStatus").textContent = `Purging ${kind}`;
    try {
      const answer = await callTool("purge_data", { kind: kind });
      said.push(escapeText(`${kind}: ${(answer.failures || []).length ? (answer.failures || []).join(", ") : (answer.sent || []).length + " emptied"}${answer.keptInBackup ? `. ${answer.keptInBackup}` : ""}`));
    } catch (error) { said.push(failedWords(`${kind}: may not be emptied, press Purge again`, error)); }
  }
  $("purgeStatus").innerHTML = said.join(" | ");
}

const savedStamp = iso => stamp(iso);
let instructionsShown = [], instructionEditing = null, instructionAgents = [];

// Whom an instruction may be for: everyone, the person signed in, the developers or the testers together or one of eve's own; one saved for another person keeps its own line.
function forOptions(chosen, savedBy) {
  const options = [["all", "Everyone"], ["me", "Only me"], ...instructionAgents.map(name => [name, name])];
  const selected = chosen === tokenClaims().oid ? "me" : chosen;
  if (!options.some(([value]) => value === selected)) options.push([selected, selected === savedBy ? "Only its saver" : /^[0-9a-f-]{36}$/.test(selected) ? "One person" : selected]);
  return { choices: options, value: selected };
}

function drawInstructions() {
  $("instructionList").innerHTML = instructionsShown.map(instruction => {
    const editing = instruction.id === instructionEditing;
    return `<div class="instruction-card" data-id="${escapeText(instruction.id)}"><div class="row">`
      + (editing ? `<textarea rows="2">${escapeText(instruction.text)}</textarea>` : `<div class="text">${escapeText(instruction.text)}</div>`)
      + `<div class="actions">${editing ? buttonPrimitive({ words: "Save", icon: "E74E", main: true, data: { save: "" } }) + buttonPrimitive({ words: "Cancel", icon: "E711", data: { cancel: "" } })
        : `${menuPrimitive({ aria: "Who it is for", data: { for: "" }, ...forOptions(instruction.for, instruction.savedBy) })}${buttonPrimitive({ words: "Delete", icon: "E74D", data: { delete: "" } })}${buttonPrimitive({ words: "Edit", icon: "E70F", data: { edit: "" } })}`}</div></div>`
      + `<div class="footer">Saved ${escapeText(savedStamp(instruction.savedAt))} by ${escapeText(whoName(instruction.savedBy))}</div></div>`;
  }).join("");
  $("instructionList").querySelectorAll(".instruction-card").forEach(card => {
    const id = card.dataset.id;
    const press = (name, action) => { const button = card.querySelector(`[data-${name}]`); if (button) button.onclick = action; };
    press("delete", () => saveInstruction({ id: id, retired: true }));
    const chosen = card.querySelector("[data-for]");
    if (chosen) chosen.onchange = () => saveInstruction({ id: id, for: chosen.value });
    press("edit", () => { instructionEditing = id; drawInstructions(); });
    press("cancel", () => { instructionEditing = null; drawInstructions(); });
    press("save", () => saveInstruction({ id: id, text: card.querySelector("textarea").value }));
  });
}

function instructionsLine(text, error) { $("instructionsStatus").hidden = !text; if (error) sayFailed($("instructionsStatus"), text, error); else $("instructionsStatus").textContent = text || ""; }

async function loadInstructions() {
  instructionsLine("Reading the instructions");
  try { const answer = await callTool("get_instructions", {}); await knowPeople((answer.instructions || []).map(instruction => instruction.savedBy)); instructionsShown = answer.instructions || []; instructionAgents = answer.agents || [];
    const adding = $("newInstructionFor"); adding.innerHTML = menuChoices(forOptions(adding.value || "all")); drawInstructions(); instructionsLine(""); markUpdated($("instructionList")); }
  catch (error) { instructionsLine(notRead($("instructionList"), "the instructions"), error); }
}

async function saveInstruction(change) {
  instructionsLine("Saving");
  try {
    const answer = await callTool("set_instruction", change);
    if (answer.saved === false) { drawInstructions(); instructionsLine(answer.message); return; }
    instructionEditing = null;
    instructionsShown = answer.instructions || [];
    drawInstructions();
    instructionsLine("");
    markUpdated($("instructionList"));
  } catch (error) { instructionsLine("The instruction was not saved, press Save again", error); }
}

let enrichSettings = [];
const settingShown = (setting, value) => setting.percent ? Math.round(value * 100) + "%" : setting.step >= 1 ? String(Math.round(value)) : String(Math.round(value * 100) / 100);

function drawEnrichSettings(answer) {
  enrichSettings = answer.settings || [];
  $("packingSettings").innerHTML = enrichSettings.map(setting => `<div class="callout" data-callout="${escapeText(setting.key)}">`
    + (setting.control === "switch" ? switchPrimitive({ label: setting.name, on: setting.value >= 1, data: { setting: setting.key } })
      : sliderPrimitive({ label: setting.name, least: setting.least, most: setting.most, step: setting.step, value: setting.value, key: setting.key, shown: settingShown(setting, setting.value) }))
    + `<span class="meaning">${escapeText(setting.meaning)}<span class="setting-says" role="status"></span></span></div>`).join("");
  $("packingSettings").style.display = "flex"; $("packingSettings").style.flexDirection = "column"; $("packingSettings").style.gap = "8px";
  $("packingSettings").querySelectorAll("input[type=range]").forEach(slider => slider.oninput = () => {
    const setting = enrichSettings.find(each => each.key === slider.dataset.key);
    showSliderValue(slider, settingShown(setting, Number(slider.value)));
  });
  drawPackingHistory();
}
function drawPackingHistory() {
  $("packingHistory").textContent = "Last saved: " + enrichSettings.map(setting => setting.savedAt
    ? `${setting.historyName} ${savedStamp(setting.savedAt)} by ${setting.source ? whoName(setting.source) : "nobody named"}` : `${setting.historyName} not saved, its default in force`).join(" · ");
}

// What a rule does, with a number that is set on Packing a link to where it is set.
function ruleSays(rule) {
  const [before, ...after] = rule.setting ? rule.does.split(rule.number) : [rule.does];
  return escapeText(before) + (after.length ? `<a href="#packing/${escapeText(rule.setting)}" title="Set on Packing">${escapeText(rule.number)}</a>${escapeText(after.join(rule.number))}` : "");
}

// Every rule recall goes by, from the entries recall reads, with the recorded decision beneath the ones that have one.
function drawRecallRules(rules) {
  $("recallRules").innerHTML = rules.map(rule => `<div class="callout rule${rule.first ? " first" : ""}"><span class="name">${escapeText(rule.name)}</span><span class="does">${ruleSays(rule)}</span>`
    + `<span class="word${/^(Waiting|Nobody)/.test(rule.word) ? " open" : ""}">${escapeText(rule.word)}<span class="since">${rule.since ? "Since " + escapeText(rule.since) : "Day Not Known"}</span></span>`
    + (rule.decision ? expandPrimitive(rule.decision.title, `<div>${escapeText(rule.decision.decided + (rule.decision.why ? "\n\nWhy: " + rule.decision.why : ""))}</div>`) : "") + `</div>`).join("");
}

// The caret of one of a prompt's versions or of one call of it, which shows and hides the frame of words in the same row.
const caretButton = name => buttonPrimitive({ drawn: "expand", title: "Press to expand or collapse", label: `The words of ${name}`, expanded: false, data: { caret: "" } });
const wordsFrame = inner => `<div class="words-frame" tabindex="0" hidden>${inner}</div>`;
// A prompt's words as its Markdown reads; Edit and Copy give every character as a model is sent it.
const promptWords = words => `<div class="as-read rules">${markdownHtml(words)}</div>`;
// The prompts that make no memory stand on the page whose work they do, drawn and pressed as those on Prompts are: eve's team on Activity, what answers and scores a test on Evaluations.
document.querySelectorAll("[data-prompts-of]").forEach(part => { part.innerHTML = `<div class="prompt-groups"></div><div class="body-line" data-prompts-status></div><div class="model-sizes"></div>`; });
const promptParts = [...document.querySelectorAll(".prompts-part")];
const onPrompts = (event, does) => promptParts.forEach(part => part.addEventListener(event, does));
const promptsStatus = part => part.querySelector("[data-prompts-status]");
onPrompts("click", pressed => {
  const caret = pressed.target.closest("[data-caret]");
  if (!caret) return;
  const words = caret.closest(".version").querySelector(":scope > .words-frame");
  words.hidden = !words.hidden;
  caret.setAttribute("aria-expanded", String(!words.hidden));
  caret.innerHTML = drawnIcon(words.hidden ? "expand" : "collapse");
});

// The sizes of model and what each is now, as get_models gives them; without them a size is shown by its name alone.
let modelSizes = [];
const shortModel = name => name.replace("Claude ", "");
const lengthWords = prompt => `${Number(prompt.length).toLocaleString()} words`;
const sizePills = () => modelSizes.map(size => `<span class="pill sub-pill"><b>${escapeText(size.size)}</b> ${escapeText(`${shortModel(size.name)}, $${size.inputPerMillion} in, $${size.outputPerMillion} out`)}</span>`).join("");
// Where a prompt's size is chosen: its own, or its job's, which every prompt of that job runs on. One that is held says what it is and offers nothing.
function sizeControl(prompt, busy) {
  // The size it is at says the model that runs, which for a judge is the one its family is held to.
  const running = (prompt.model || "").replace(/^claude-([a-z])([a-z]*)-(\d+)-(\d+).*$/, (_, first, rest, major, minor) => `${first.toUpperCase()}${rest} ${major}.${minor}`);
  const named = size => { const model = modelSizes.find(each => each.size === size), name = size === prompt.size && running || (model ? shortModel(model.name) : ""); return size + (name ? `, ${name}` : ""); };
  if (!prompt.sized && !prompt.job) return `<span class="prompt-held">${escapeText(named(prompt.size))}</span>`;
  const sharing = prompt.sized ? [] : [...promptSteps, ...promptList].filter(each => each.job === prompt.job && each.key !== prompt.key).map(each => each.name);
  return menuPrimitive({ label: "Size", aria: `Size of model for ${prompt.name}`, title: sharing.length ? `The same size for ${sharing.join(" and ")}` : "", data: { size: prompt.key }, disabled: busy, value: prompt.size, choices: [...new Set(["Small", "Medium", "Large", prompt.size])].map(size => [size, named(size)]) });
}

const METALS = ["Tin", "Bronze", "Silver", "Gold"];
// A tier or a team as its heading over its rows; a tier's heading is in its own metal, as it is on the conversation pages.
const tierPanel = (name, does, inner, more = "") => { const metal = METALS.find(each => name.startsWith(each)); return `<div class="panel prompt-tier"><div class="tier-band${metal ? " tier-line-" + metal : ""}"><span class="tier-name">${escapeText(name)}</span><span class="tier-does">${escapeText(does || "")}</span>${more}</div>${inner}${RULE_PICTURES[name] ? informationButton(name) : ""}</div>`; };

function drawPrompts(prompts) {
  keepPromptWords(prompts);
  // A prompt is told from the others by the name it was first given, which stays when it is called something else.
  const shown = prompts.filter(prompt => !prompt.paused).map(prompt => ({ ...prompt, key: prompt.key || prompt.name }));
  promptSteps = shown.filter(prompt => prompt.changeable);
  promptList = shown.filter(prompt => !prompt.changeable);
  drawPromptSteps();
}

// A size chosen for a job is every one of its prompts', so each is drawn again with what it now runs on and costs; what is typed in one stays.
async function saveJobSize(prompt, size) {
  const part = stepElement(prompt.key).closest(".prompts-part"), status = promptsStatus(part);
  part.querySelectorAll("[data-size]").forEach(select => select.disabled = true);
  status.textContent = "Saving";
  try {
    const answer = await callTool("set_model", { job: prompt.job, size: size });
    const now = (await callTool("get_prompts", {})).prompts || [];
    [...promptSteps, ...promptList].filter(each => each.job === prompt.job).forEach(each => {
      const { size, model, cost } = now.find(one => (one.key || one.name) === each.key) || each;
      Object.assign(each, { size, model, cost });
    });
    status.textContent = answer.message || "";
  } catch (error) { sayFailed(status, "The size may not be saved, choose it again", error); }
  drawPromptSteps();
}

const promptSaver = version => version.passedBy || (version.savedBy === "deploy" ? "the deploy" : version.savedBy === "eve" ? "eve, with your press" : whoName(version.savedBy));
const promptVersion = version => `v${version.version}, ${savedStamp(version.savedAt)}, ${promptSaver(version)}`;

// The prompts that can be changed, in the order they are asked, those turned off among them, and those whose words are in the code. What is being done to each is kept here by its key and never read off
// the page, so one drawn again loses nothing that was typed.
let promptSteps = [], promptList = [], tryLanes = [];
const stepStates = {};
const stepState = key => stepStates[key] || (stepStates[key] = {});
const addState = tier => stepState(`Add ${tier}`);
const promptOf = key => promptSteps.find(each => each.key === key) || promptList.find(each => each.key === key);
const stepElement = key => promptParts.flatMap(part => [...part.querySelectorAll("[data-prompt]")]).find(step => step.dataset.prompt === key);
const tierSteps = tier => promptSteps.filter(prompt => prompt.tier === tier);

// The one line a prompt is until it is pressed: its place, its name, what it does, its switch, its size and what a call costs, with the last day's on hover.
const promptLine = (prompt, state, at) => `<div class="prompt-line"><span class="prompt-place${prompt.changeable ? " runs" : ""}">${prompt.changeable ? at + 1 : ""}</span><span class="prompt-name">${escapeText(prompt.name)}</span><span class="prompt-does">${escapeText(prompt.does)}${prompt.sizeSays ? `<br>${escapeText(prompt.sizeSays)}` : ""}</span>`
  + `<span class="prompt-state">${prompt.movable || prompt.switched ? switchPrimitive({ aria: `${prompt.name} in use`, on: prompt.inUse, busy: state.busy, data: { press: "use" } }) : prompt.changeable ? (prompt.inUse === false ? "Off" : "On") : ""}</span><span class="prompt-size">${sizeControl(prompt, state.busy)}</span>`
  + `<span class="prompt-cost" title="${escapeText(prompt.cost ? prompt.cost.says : "")}">${escapeText(prompt.cost ? prompt.cost.call : "")}</span>`
  + buttonPrimitive({ drawn: state.open ? "collapse" : "expand", title: "Press to expand or collapse", label: `The words of ${prompt.name}`, expanded: !!state.open, data: { open: "" } }) + `</div>`;

// An opened prompt's keys, and at their right what is so of it.
function promptKeys(prompt, state) {
  const beside = tierSteps(prompt.tier), at = beside.indexOf(prompt);
  const key = (press, drawn, title, more) => buttonPrimitive({ drawn: drawn, title: title, data: { press: press }, disabled: state.busy, ...more });
  const facts = [prompt.saved ? promptVersion(prompt.saved) : "The words in the code", lengthWords(prompt), prompt.cost ? prompt.cost.day : ""].filter(Boolean);
  return `<div class="prompt-keys">` + (state.mode === "edit" ? `<input data-typed="name" maxlength="40" aria-label="Its name" title="Its name" value="${escapeText(state.name)}"${state.busy ? " readonly" : ""}>` + key("save", "save", "Save", { main: true }) + key("cancel", "cancel", "Cancel") + (prompt.inUse ? key("try", "tryIt", "Try These Words") : "")
    : state.mode === "versions" ? key("cancel", "cancel", "Close Versions")
    : (prompt.changeable ? key("edit", "edit", "Edit") + key("versions", "versions", "Versions") : "") + key("copy", "copy", "Copy")
      + (prompt.movable ? key("up", "up", "Move Up", { disabled: state.busy || at === 0 }) + key("down", "down", "Move Down", { disabled: state.busy || at === beside.length - 1 }) : ""))
    + `<span class="prompt-facts">${escapeText(facts.join(" | "))}</span></div>`;
}

const sentences = (kind, lines) => lines.map(line => `<div class="${kind}">${kind === "out" ? "Out" : "In"}: ${escapeText(line)}</div>`).join("");
// Over the words themselves: who passed them, when and why, and the sentences that went and came with them.
function promptChanged(prompt, { changed }) {
  if (!prompt.changeable) return "";
  return `<div class="version prompt-changed">` + (!changed ? "Reading what changed" : changed.failed ? changed.failed
    : `<b>${escapeText(promptVersion(changed))}</b>${changed.because ? `<div>${escapeText(changed.because)}</div>` : ""}${sentences("out", changed.out)}${sentences("in", changed.in)}`) + `</div>`;
}

// An opened prompt's words in their box, to read, to change or as every version.
function promptBox(prompt, state) {
  return state.mode === "edit" ? `<textarea class="prompt-box" data-typed="words" aria-label="${escapeText(prompt.name)} words"${state.busy ? " readonly" : ""}>${escapeText(state.words)}</textarea>`
    : `<div class="prompt-box" tabindex="0" role="region" aria-label="${escapeText(prompt.name)} ${state.mode === "versions" ? "versions" : "words"}">` + (state.mode !== "versions" ? promptChanged(prompt, state) + promptWords(prompt.words)
      : state.versions.map((version, index) => `<div class="version"><div class="prompt-foot"><span>${escapeText(promptVersion(version))}</span>`
        + (index ? buttonPrimitive({ words: "Put Back", data: { press: "back", version: version.version }, disabled: state.busy }) : "<b>In use</b>") + `</div>`
        + (version.because ? `<div>${escapeText(version.because)}</div>` : "") + sentences("out", version.out) + sentences("in", version.in)
        + (index ? caretButton(`${prompt.name}, version ${version.version}`) + wordsFrame(promptWords(version.words)) : "") + `</div>`).join("")) + `</div>`;
}

// Beneath an opened prompt's words: a comment for who wants to leave one, and what eve sends besides.
const promptBelow = (prompt, state) => (state.mode !== "edit" ? "" : expandPrimitive("Add a comment", `<input data-typed="because" maxlength="300" aria-label="A comment" value="${escapeText(state.because || "")}"${state.busy ? " readonly" : ""}>`, { open: !!state.because })
    + (prompt.beforeSaving ? `<div>${escapeText(prompt.beforeSaving)}</div>` : ""))
  + (prompt.also.length ? `<div>Also: ${escapeText(prompt.also.join(" "))}</div>` : "") + (prompt.adds ? expandPrimitive("Added by eve beneath these words", `<div class="step-adds">${escapeText(prompt.adds)}</div>`) : "");

// A prompt whole: its line, and beneath it what is open of it. What it gave has a place only once something was tried.
function promptRow(prompt, at) {
  const state = stepState(prompt.key);
  return `<div class="prompt${prompt.inUse === false ? " off" : ""}" data-prompt="${escapeText(prompt.key)}">${promptLine(prompt, state, at)}<div class="prompt-inside">${state.open ? promptKeys(prompt, state) : ""}`
    + `<div class="prompt-sides"><div data-side="words"${state.open ? "" : " hidden"}>${state.open ? promptBox(prompt, state) : ""}</div><div data-side="preview"${state.mode === "edit" ? "" : " hidden"}><div class="prompt-box" tabindex="0" role="region" aria-label="How ${escapeText(prompt.name)} reads"><div class="as-read rules">${state.mode === "edit" ? markdownHtml(state.words) : ""}</div></div></div>`
    + `<div data-side="answer" hidden><div class="prompt-box" tabindex="0" role="region" aria-label="What ${escapeText(prompt.name)} gave"><div class="prompt-gave-heading"><span>What it gave</span><span class="step-spend"></span></div><div data-side="gave"></div></div></div></div>`
    + `<div class="says" role="status">${state.says || ""}</div>${state.open ? `<div class="prompt-below">${promptBelow(prompt, state)}</div>` : ""}</div></div>`;
}

const addButton = tier => stepState(`Add ${tier}`).mode ? "" : `<span data-tier="${escapeText(tier)}">${buttonPrimitive({ words: "Add", title: `Add a ${tier} prompt`, data: { press: "add" } })}</span>`;
function addingStep(tier) {
  const state = addState(tier);
  const typed = (field, tag, more) => `<${tag} data-typed="${field}" ${more}${state.busy ? " readonly" : ""}`;
  return !state.mode ? "" : `<div class="prompt" data-tier="${escapeText(tier)}"><div class="prompt-inside"><div class="prompt-keys">` + typed("name", "input", `placeholder="Its name, a verb and a noun" maxlength="40" aria-label="Its name" value="${escapeText(state.name || "")}"`) + ">"
    + buttonPrimitive({ drawn: "save", title: "Save", main: true, data: { press: "saveNew" }, disabled: state.busy }) + buttonPrimitive({ drawn: "cancel", title: "Cancel", data: { press: "cancelNew" }, disabled: state.busy }) + `</div>`
    + `<div class="prompt-sides"><div>` + typed("words", "textarea", `class="prompt-box" placeholder="What it is to do. It goes last, and is in use within a minute of saving." aria-label="Its words"`) + `>${escapeText(state.words || "")}</textarea></div></div><div class="says" role="status">${state.says || ""}</div></div></div>`;
}

// The tabs of the prompts: a metal's holds its chunk prompts and then its node prompts. The page opens on Bronze unless its address names another.
let promptTab = "Bronze";
const promptTabOf = prompt => METALS.find(metal => (prompt.tier || prompt.group).startsWith(metal)) || prompt.group;
function openPromptTab(tab) {
  promptTab = METALS.includes(tab) ? tab : "Bronze";
  showTab("promptTabs", promptTab, {});
  drawPromptSteps();
}

// The version that gave a prompt the words it has now: one that only moved it, named it or switched it changed none of them.
const wordsVersion = versions => { const words = versions[0].words, before = versions.findIndex(version => version.words !== words); return versions[before < 0 ? versions.length - 1 : before - 1]; };
// What changed in each opened prompt, read once for each.
function readChanges() {
  promptSteps.filter(prompt => stepState(prompt.key).open && !stepState(prompt.key).changed && !stepState(prompt.key).reading).forEach(async prompt => {
    const state = stepState(prompt.key);
    state.reading = true;
    try { state.changed = wordsVersion((await callTool("get_prompts", { name: prompt.name, history: true })).history); }
    catch (error) { state.changed = { failed: failedWords("What changed could not be read, close it and open it again", error) }; }
    state.reading = false;
    if (!state.mode) drawStep(prompt.key);
  });
}

// A prompt as it is copied: its words, and beneath them, marked, what is sent with them.
const SENT_BENEATH = "Sent beneath these words by eve's code, and can't be changed:";
const promptCopied = prompt => prompt.words + (prompt.adds ? `\n\n---\n${SENT_BENEATH}\n\n${prompt.adds}` : "");

// Every prompt of the open tab again, and the button pressed last still the one a keyboard is on.
function drawPromptSteps() {
  const kept = keyboardAt(), here = prompts => prompts.filter(prompt => promptTabOf(prompt) === promptTab);
  const rows = prompts => `<div class="alternating">${prompts.map(promptRow).join("")}`, held = group => tierPanel(group, "", rows(promptList.filter(prompt => prompt.group === group)) + `</div>`);
  $("promptSteps").innerHTML = [...new Set(here(promptSteps).map(prompt => prompt.tier))].map(tier => { const own = tierSteps(tier), grows = own.some(prompt => prompt.movable); return tierPanel(tier, own[0].tierDoes, rows(own) + (grows ? addingStep(tier) : "") + `</div>`, grows ? addButton(tier) : ""); }).join("");
  $("promptGroups").innerHTML = [...new Set(here(promptList).map(prompt => prompt.group))].map(held).join("");
  document.querySelectorAll("[data-prompts-of]").forEach(part => { part.querySelector(".prompt-groups").innerHTML = promptList.some(prompt => prompt.group === part.dataset.promptsOf) ? held(part.dataset.promptsOf) : ""; });
  drawTry();
  kept();
  readChanges();
}
function drawStep(key) {
  const step = stepElement(key), prompt = promptOf(key);
  if (!step || !prompt) return;
  const kept = keyboardAt();
  step.outerHTML = promptRow(prompt, prompt.changeable ? tierSteps(prompt.tier).indexOf(prompt) : 0);
  drawTry();
  kept();
  readChanges();
}
// Where a keyboard is, given back once what it was on is drawn again.
function keyboardAt() {
  const focused = document.activeElement && document.activeElement.closest && document.activeElement.closest(".prompts-part [data-prompt] button");
  if (!focused) return () => { };
  const key = focused.closest("[data-prompt]").dataset.prompt, find = focused.dataset.press ? `[data-press="${focused.dataset.press}"]` : focused.dataset.open === "" ? "[data-open]" : null;
  return () => { const again = find && stepElement(key) && stepElement(key).querySelector(find); if (again) again.focus({ preventScroll: true }); };
}

// One that is refused or fails leaves what was typed where it is; true when it was saved.
async function savePrompt(key, change, again) {
  const prompt = promptOf(key), state = stepState(key);
  Object.assign(state, { busy: true, says: "Saving" });
  drawStep(key);
  let saved = false;
  try {
    const answer = await callTool("set_prompt", { name: prompt.name, readVersion: prompt.saved ? prompt.saved.version : undefined, ...change });
    saved = answer.saved === true;
    state.says = escapeText(answer.message || "Not saved");
    if (saved) {
      if (change.words !== undefined || change.version !== undefined || change.newName !== undefined) stepStates[key] = { says: state.says, open: true };
      takePrompt(answer.prompts[0]);
      sayOnce(key);
    }
  } catch (error) { state.says = failedWords(`The prompt may not be saved, press ${again} again`, error); }
  stepState(key).busy = false;
  if (saved) drawPromptSteps(); else drawStep(key);
  return saved;
}

// What a save said goes after a while, unless something else has been said there since.
const SAID_MILLISECONDS = 8000;
function sayOnce(key) {
  const said = stepState(key).says;
  setTimeout(() => {
    const state = stepState(key), step = stepElement(key);
    if (state.says !== said || state.busy) return;
    state.says = "";
    if (step) step.querySelector(".says").textContent = "";
  }, SAID_MILLISECONDS);
}

// A prompt as it now stands, in its place among its tier's; one called something else keeps what a try said of it, and is so called wherever it is shown.
function takePrompt(now) {
  now = { ...now, key: now.key || now.name };
  const was = promptOf(now.key), tiers = [...new Set(promptSteps.map(prompt => prompt.tier))];
  if (was) tryLanes.filter(lane => lane.answer).forEach(lane => lane.answer.calls.filter(call => call.prompt === was.name).forEach(call => call.prompt = now.name));
  promptSteps = [...promptSteps.filter(prompt => prompt.key !== now.key), now]
    .sort((a, b) => tiers.indexOf(a.tier) - tiers.indexOf(b.tier) || a.position - b.position || (a.name < b.name ? -1 : 1));
  keepPromptWords([...promptSteps, ...promptList]);
}

// The place that puts the prompt at one place of a tier's a step up or down: a number between its new neighbors, or null when none is left between them.
function placeBetween(places, at, up) {
  const least = up ? places[at - 2] || 0 : places[at + 1];
  const most = up ? places[at - 1] : places[at + 2] || Math.min(least + 20, 1001);
  const place = Math.floor((least + most) / 2);
  return place > least && place < most ? place : null;
}

async function movePrompt(prompt, up) {
  const beside = tierSteps(prompt.tier), at = beside.indexOf(prompt), other = beside[at + (up ? -1 : 1)], place = placeBetween(beside.map(each => each.position), at, up);
  const again = up ? "Move Up" : "Move Down", from = prompt.position;
  if (place !== null) return savePrompt(prompt.key, { position: place }, again);
  // With no number left between, the two trade theirs.
  return await savePrompt(prompt.key, { position: other.position }, again) && savePrompt(other.key, { position: from }, again);
}

const STEP_PRESSES = {
  edit: prompt => { Object.assign(stepState(prompt.key), { mode: "edit", words: prompt.words, name: prompt.name, because: "", says: "" }); drawStep(prompt.key); stepElement(prompt.key).querySelector("textarea").focus(); },
  cancel: prompt => { stepStates[prompt.key] = { open: true, changed: stepState(prompt.key).changed }; drawStep(prompt.key); },
  // Only what was changed is sent, so a new name alone leaves the words' version as it was read, and a press with nothing changed closes the box.
  save: prompt => {
    const { words, name, because } = stepState(prompt.key), change = {};
    if (words !== prompt.words) change.words = words;
    if (name.trim() !== prompt.name) change.newName = name.trim();
    if (!Object.keys(change).length) return STEP_PRESSES.cancel(prompt);
    if (change.newName === "") { stepState(prompt.key).says = "Not saved: it needs a name"; return drawStep(prompt.key); }
    return savePrompt(prompt.key, { ...change, ...(because && because.trim() ? { because: because.trim() } : {}) }, "Save");
  },
  try: prompt => runTry(prompt.key),
  back: (prompt, button) => savePrompt(prompt.key, { version: Number(button.dataset.version) }, "Put Back"),
  up: prompt => movePrompt(prompt, true),
  down: prompt => movePrompt(prompt, false),
  use: prompt => {
    if (!prompt.inUse) return savePrompt(prompt.key, { inUse: true }, "the switch");
    const state = stepState(prompt.key);
    // The only one left does all its tier's work, so that takes a second press, made while the warning still stands there.
    const warning = escapeText(`This is the only ${prompt.tier} prompt in use. With it off, nothing is remembered. Press the switch again to do it.`);
    if (prompt.movable && state.says !== warning && tierSteps(prompt.tier).every(each => each === prompt || !each.inUse)) {
      state.says = warning;
      return drawStep(prompt.key);
    }
    return savePrompt(prompt.key, { inUse: false }, "the switch");
  },
  copy: async prompt => {
    try { await navigator.clipboard.writeText(promptCopied(prompt)); stepState(prompt.key).says = "Copied"; } catch (error) { stepState(prompt.key).says = "Not copied"; }
    drawStep(prompt.key);
  },
  versions: async prompt => {
    const state = stepState(prompt.key);
    Object.assign(state, { busy: true, says: "Reading the versions" });
    drawStep(prompt.key);
    try { Object.assign(state, { versions: (await callTool("get_prompts", { name: prompt.name, history: true })).history || [], mode: "versions", says: "" }); }
    catch (error) { state.says = failedWords("The versions could not be read, press Versions again", error); }
    state.busy = false;
    drawStep(prompt.key);
  }
};
const ADD_PRESSES = {
  add: tier => { addState(tier).mode = "edit"; drawPromptSteps(); [...$("promptSteps").querySelectorAll(".prompt[data-tier]")].find(box => box.dataset.tier === tier).querySelector("input").focus(); },
  cancelNew: tier => { delete stepStates[`Add ${tier}`]; drawPromptSteps(); },
  saveNew: async tier => {
    const state = addState(tier);
    Object.assign(state, { busy: true, says: "Saving" });
    drawPromptSteps();
    try {
      const answer = await callTool("set_prompt", { name: state.name || "", tier: tier, words: state.words || "" });
      if (answer.saved) { const added = answer.prompts[0]; takePrompt(added); stepState(added.key || added.name).says = escapeText(answer.message); delete stepStates[`Add ${tier}`]; }
      else state.says = escapeText(answer.message || "Not saved");
    } catch (error) { state.says = failedWords("The prompt may not be saved, press Save again", error); }
    state.busy = false;
    drawPromptSteps();
  }
};
onPrompts("click", event => {
  const button = event.target.closest("[data-press]"), step = event.target.closest("[data-prompt]");
  if (button && step) return void STEP_PRESSES[button.dataset.press](promptOf(step.dataset.prompt), button);
  if (button) return void ADD_PRESSES[button.dataset.press](button.closest("[data-tier]").dataset.tier);
  // The whole line opens and closes a prompt; one being edited stays open, so nothing typed is hidden.
  const line = event.target.closest(".prompt-line");
  if (!line || event.target.closest("select, label")) return;
  const state = stepState(step.dataset.prompt);
  if (state.mode === "edit") return;
  state.open = !state.open;
  if (!state.open) { delete state.mode; if (state.changed && state.changed.failed) delete state.changed; }
  drawStep(step.dataset.prompt);
});
onPrompts("input", event => {
  const field = event.target.dataset.typed, step = event.target.closest("[data-prompt]");
  if (field) (step ? stepState(step.dataset.prompt) : addState(event.target.closest("[data-tier]").dataset.tier))[field] = event.target.value;
  if (step && field === "words") step.querySelector('[data-side="preview"] .as-read').innerHTML = markdownHtml(event.target.value);
});
onPrompts("change", event => {
  const prompt = event.target.dataset.size && promptOf(event.target.dataset.size);
  if (prompt) prompt.sized ? savePrompt(prompt.key, { size: event.target.value }, "the size") : saveJobSize(prompt, event.target.value);
});

// A model's reply as a person reads it: its JSON as named lines, and anything else as it came.
const plainLines = (value, pad = "") => Array.isArray(value)
  ? value.map((each, at) => Object(each) === each ? `${pad}${at + 1}.\n${plainLines(each, pad + "  ")}` : pad + each).join("\n")
  : Object.entries(value).map(([name, held]) => pad + name + (Object(held) !== held ? `: ${held === "" ? "none" : held}` : !Object.keys(held).length ? ": none"
    : Array.isArray(held) && held.every(each => Object(each) !== each) ? `: ${held.join(", ")}` : `:\n${plainLines(held, pad + "  ")}`)).join("\n");
function plainReply(text) {
  try { return plainLines(JSON.parse(text.slice(text.indexOf("{"), text.lastIndexOf("}") + 1))); }
  catch (error) { return text; }
}

// What of a try would be on the graph: each thing with its type and the forms it was said in, each word left out with why, and what of a reply could not be read.
const graphTried = ({ nodes, wrong, unread, message }) => (message ? `<div>${escapeText(message)}</div>` : "")
  + nodes.map(one => `<div class="version">${kindPill(one.words, one.type, { bold: true, whole: true })}`
    + (one.forms.length > 1 ? `<div>Said as: ${escapeText(one.forms.join(", "))}</div>` : "") + one.bronze.map(chunk => `<div>From Bronze: ${escapeText(chunk)}</div>`).join("") + `</div>`).join("")
  + wrong.map(one => `<div>Left out: ${escapeText(one.word)}, ${escapeText(one.why)}</div>`).join("") + unread.map(problem => `<div>Not read: ${escapeText(problem)}</div>`).join("");

// What of a try would be joined with what is remembered already: the Gold, what it is of and the memories it rests on, or why none was made.
const goldTried = ({ memories, message }) => (message ? `<div>${escapeText(message)}</div>` : "") + memories.map(one => `<div class="version">` + (one.gold
  ? kindPill(one.gold.memory, one.gold.kind, { whole: true, tier: "Gold" }) + (one.gold.subject ? `<div>${escapeText(`Subject: ${one.gold.subject}, topic: ${one.gold.topic}`)}</div>` : "")
    + [one.memory, ...one.near].filter(source => one.gold.sources.includes(source.label)).map(source => `<div>${escapeText(`From ${source.tier}: ${source.memory}`)}</div>`).join("")
  : `<div>${escapeText(`${one.memory.memory} ${one.message}`)}</div>`) + `</div>`).join("");

// What a prompt's calls came to: one call's cost and seconds, or how many there were and theirs in all.
const tryPaid = calls => (calls.length > 1 ? `${calls.length} calls, ` : "")
  + (calls.some(one => one.cost === null) ? "an unknown price" : "$" + calls.reduce((sum, one) => sum + one.cost, 0).toFixed(4));
const trySpend = calls => !calls.length ? "" : `${tryPaid(calls)}, ${timeTaken(calls.reduce((sum, one) => sum + one.milliseconds, 0))}${calls.length > 1 ? " in all" : ""}`;

// One call's answer: each chunk in it a pill, what is no chunk in plain words, and what it was given and replied, whole, behind the caret.
const tryCall = one => `<div class="version">` + (one.error ? `<div class="gave">${escapeText(`Did not answer: ${one.error}`)}</div>` : "")
  + (one.chunks.length ? `<div class="step-pills">${one.chunks.map(chunk => kindPill(chunk.words, chunk.kind, { whole: true })).join("")}</div>` : "")
  + (one.rest ? `<div class="gave">${escapeText(plainReply(one.rest))}</div>` : "")
  + caretButton(`what ${one.prompt} was given`) + wordsFrame(`<div class="gave">${escapeText(`What it was given:\n${one.given}${one.gave ? `\n\nWhat it replied:\n${one.gave}` : ""}`)}</div>`) + `</div>`;

// A try as far as it has got: beside each prompt what it gave, the saved words' beside the unsaved ones' where the two differ, then the Silver and what of it would be on the graph.
function drawTry() {
  const started = tryLanes.filter(lane => lane.answer);
  const memory = one => `<div class="version">${kindPill(one.memory, one.kind, { whole: true })}`
    + one.bronze.map(chunk => `<div>From Bronze: ${escapeText(chunk)}</div>`).join("") + one.words.map(words => `<div>From your words: "${escapeText(words)}"</div>`).join("") + `</div>`;
  // Side by side unless both went the same way, when it is said once.
  const sides = (drawn, same) => same || started.length < 2 ? (tryLanes.length > 1 ? `<div><b>${same ? "The same for both" : started[0].title}</b></div>` : "") + drawn(started[0])
    : `<div class="step-lanes two">${started.map(lane => `<div><b>${lane.title}</b>${drawn(lane)}</div>`).join("")}</div>`;
  promptSteps.forEach(prompt => {
    const step = stepElement(prompt.key), asked = lane => lane.answer.calls.filter(one => one.prompt === prompt.name), keys = lane => asked(lane).map(one => one.key).join();
    if (!step) return;
    const same = started.length > 1 && started.every(lane => asked(lane).length && keys(lane) === keys(started[0]));
    const alone = same || started.length === 1;
    step.querySelector(".step-spend").textContent = alone && started.length ? trySpend(asked(started[0])) : "";
    const answered = started.some(lane => asked(lane).length || (prompt.tried && lane.answer.done));
    step.querySelector('[data-side="answer"]').hidden = !answered;
    step.querySelector('[data-side="gave"]').innerHTML = !answered ? ""
      : sides(lane => (alone ? "" : `<div>${escapeText(trySpend(asked(lane)))}</div>`) + (asked(lane).map(tryCall).join("") || `<div>${lane.answer.done ? "Not asked" : "Not asked yet"}</div>`), same);
  });
  const done = started.some(lane => lane.answer.done);
  // What came of it all stands on the tab of the tier that made it.
  $("tryResult").innerHTML = !done ? "" : promptTab === "Silver" ? tierPanel("Silver Chunk", "What would be remembered", `<div class="try-result">` + sides(lane => lane.answer.silver.map(memory).join("") || `<div>${escapeText(lane.answer.done ? lane.answer.message : "Pending")}</div>`, false) + `</div>`)
    + tierPanel("Silver Node", "What would be on the graph", `<div class="try-result">` + sides(lane => lane.answer.done ? graphTried(lane.answer.graph) : "<div>Pending</div>", false) + `</div>`)
    : promptTab === "Gold" ? tierPanel("Gold Chunk", "What would be joined", `<div class="try-result">` + sides(lane => lane.answer.done && lane.answer.gold ? goldTried(lane.answer.gold) : "<div>Pending</div>", false) + `</div>`) : "";
}

// The words being edited that differ from the saved ones, by their prompt; one that is off is in no try.
const unsavedPrompts = () => Object.fromEntries(promptSteps.filter(prompt => prompt.inUse && stepState(prompt.key).mode === "edit" && stepState(prompt.key).words.trim() !== prompt.words.trim())
  .map(prompt => [prompt.name, stepState(prompt.key).words]));

// Every reply so far goes back with each ask, so no call is made twice and the unsaved words are held against the very same replies up to where they differ.
const MOST_TRY_STEPS = 30;
async function trySteps(asked, replies, wanted, heard) {
  let answer = null;
  for (let step = 0; step < MOST_TRY_STEPS && !(answer && answer.done) && wanted(); step++) {
    answer = await callTool("try_prompts", { ...asked, replies: JSON.stringify(replies) });
    const met = {}, held = key => replies.filter(one => one.key === key).length;
    if (!answer.refused) for (const { given, chunks, rest, ...one } of answer.calls) if ((met[one.key] = (met[one.key] || 0) + 1) > held(one.key)) replies.push(one);
    if (wanted()) heard(answer);
  }
  return answer;
}
async function runTry(from) {
  const said = $("tryWords").value.trim(), unsaved = unsavedPrompts(), saidAt = new Date().toISOString(), replies = [];
  // Said at the top, and at the step it was pressed on, which may be a page away.
  const tell = html => {
    $("tryStatus").innerHTML = html;
    if (!from) return;
    stepState(from).says = html;
    const says = stepElement(from) && stepElement(from).querySelector(".says");
    if (says) says.innerHTML = html;
  };
  if ($("tryRun").disabled) return;
  if (!said) { tell("Type something to try first"); $("tryWords").focus(); return; }
  tryLanes = [{ title: "The saved words", unsaved: {} }].concat(Object.keys(unsaved).length ? [{ title: "Your words, not saved", unsaved: unsaved }] : []);
  const lanes = tryLanes;
  $("tryRun").disabled = true;
  drawTry();
  try {
    for (const lane of lanes) {
      const trying = last => tell(escapeText(`Trying ${lanes.length > 1 ? lane.title[0].toLowerCase() + lane.title.slice(1) : "it"}${last ? `: ${last.prompt} answered` : ""}`));
      trying();
      const answer = await trySteps({ said: said, saidAt: saidAt, unsaved: JSON.stringify(lane.unsaved) }, replies, () => true, heard => {
        if (heard.refused) return;
        lane.answer = heard;
        trying(heard.calls.at(-1));
        drawTry();
      });
      if (answer.refused) { tell(escapeText(answer.message)); return; }
    }
    tell(escapeText(lanes.length > 1 ? "Tried both ways, nothing kept" : lanes[0].answer.message));
  } catch (error) { tell(failedWords("The try stopped, press Try again", error)); }
  finally { $("tryRun").disabled = false; }
}

async function loadPrompts(part = $("configurePrompts")) {
  // What is being typed or saved is never drawn over.
  if (Object.values(stepStates).some(state => state.mode || state.busy)) return;
  await readPage(promptsStatus(part), "the prompts", async () => {
    // The models' names are a help and not needed, so the prompts are shown without them when they can't be read.
    const [answer, models] = await Promise.all([callTool("get_prompts", {}), callTool("get_models", {}).catch(() => ({}))]);
    modelSizes = models.sizes || [];
    document.querySelectorAll(".model-sizes").forEach(sizes => { sizes.title = "What each size of model is now, at its maker's list price for a million tokens, about 750,000 words"; sizes.innerHTML = sizePills(); });
    drawPrompts(answer.prompts || []);
  });
}

// A link from a rule names the setting it stands on, which is brought into view and outlined.
async function openPacking(key) {
  await loadEnrichSettings();
  const callout = key && [...$("packingSettings").children].find(each => each.dataset.callout === key);
  if (callout) { callout.classList.add("pointed"); callout.scrollIntoView({ block: "center" }); }
}
async function loadRecallRules() {
  await readPage($("recallRulesStatus"), "the rules", async () => drawRecallRules((await callTool("get_enrich_settings", {})).rules || []));
}
async function loadEnrichSettings() {
  await readPage($("packingStatus"), "the packing settings", async () => { const answer = await callTool("get_enrich_settings", {}); await knowPeople((answer.settings || []).map(setting => setting.source)); drawEnrichSettings(answer); });
}

// A switch saves alone, at its press, and only what is saved is drawn again, so a slider moved and not yet saved stays where it was put. One that
// can't be saved goes back.
$("packingSettings").addEventListener("click", async event => {
  const pressed = event.target.closest("[data-setting]");
  if (!pressed) return;
  const key = pressed.dataset.setting, on = switchOn(pressed), says = pressed.closest(".callout").querySelector(".setting-says");
  const hold = busy => $("packingSettings").querySelectorAll("[data-setting]").forEach(each => each.setAttribute("aria-busy", String(busy)));
  hold(true); says.textContent = "Saving";
  try {
    const answer = await callTool("set_enrich_settings", { [key]: on ? 1 : 0 });
    const now = (answer.settings || []).find(setting => setting.key === key);
    if (now) { enrichSettings = enrichSettings.map(setting => setting.key === key ? now : setting); drawPackingHistory(); }
    setSwitch(pressed, now ? now.value >= 1 : !on);
    says.textContent = answer.saved === false ? answer.message : `Saved: ${on ? "On" : "Off"}`;
  } catch (error) { setSwitch(pressed, !on); sayFailed(says, `It may not be saved, so it is back ${on ? "Off" : "On"}: ${error.message}`, error); }
  hold(false);
});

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
  } catch (error) { sayFailed($("packingStatus"), "The packing settings were not saved, press Save again", error); }
}

// Benchmarks as the desktop drew them, through list_benchmarks, get_questions, get_question_sets, set_contest and add_question_set_version: the sets
// as cards in a box per benchmark, checked for Download, Import and Stage and pressed for their detail; a set's questions as cards in three
// columns, each pressed open to its contest; and the question sets, their table, the benchmark's mix and the chosen set's questions.
// A step's own name, download_benchmark, as the page says it: Download, and the word its line opens with.
const stepSaid = tool => tool[0].toUpperCase() + tool.slice(1).split("_")[0];
let benchmarkTab = "sets", benchmarkList = [], benchmarkChecked = new Set(), benchmarkOpen = new Set();
let questionsPage = 0, questionsPages = 1, questionsOpen = null, questionsShown = [], questionSetChosen = 1, questionSetsAnswer = null;

function openBenchmarkTab(tab) {
  benchmarkTab = tab;
  showTab("benchmarkTabs", tab, { sets: "benchmarkSets", questions: "benchmarkQuestions", questionSets: "benchmarkQuestionSets" });
  loadBenchmarks();
}

const BENCHMARKS_LEAD = $("benchmarksStatus").textContent;
async function loadBenchmarks() {
  if (!benchmarkList.length || benchmarkTab === "sets") {
    try { benchmarkList = ((await callTool("list_benchmarks", {})) || {}).benchmarks || []; }
    catch (error) { const status = $({ questions: "questionsStatus", questionSets: "questionSetsStatus" }[benchmarkTab] || "benchmarksStatus"); sayFailed(status, notRead(status, "the benchmarks"), error); return; }
    if ($("benchmarksStatus").querySelector("span")) $("benchmarksStatus").textContent = BENCHMARKS_LEAD;
    const loaded = benchmarkList.filter(set => set.loaded > 0);
    ["questionsFlavor", "questionSetsFlavor"].forEach(id => {
      const chosen = $(id).value;
      $(id).innerHTML = menuChoices({ choices: (loaded.length ? loaded : benchmarkList).map(set => [set.id, set.title]) });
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
      + (open ? sets.map(set => `<div class="set-card">`
        + checkboxPrimitive({ checked: benchmarkChecked.has(set.id), title: `Choose ${set.title}`, data: { check: set.id } })
        + `<div><div><span class="name">${escapeText(set.title)}</span> <span class="line">${count(set.loaded)} of ${count(set.published)} questions loaded${set.staged ? `, ${count(set.staged)} staged` : ""} | ${escapeText(set.description)}</span></div>`
        + `${set.revision ? `<div class="facts">Revision ${escapeText(set.revision)}</div>` : ""}</div><span class="badge-hang">${setBadge(set)}</span></div>`).join("") : "")
      + `</div>`;
  }).join("");
  $("benchmarkGroups").querySelectorAll(".bench-group > .head").forEach(head => head.onclick = () => {
    const key = "closed:" + head.dataset.group;
    if (benchmarkOpen.has(key)) benchmarkOpen.delete(key); else benchmarkOpen.add(key);
    drawBenchmarkSets();
  });
  // A press anywhere on a set's box is a press on its checkbox.
  $("benchmarkGroups").querySelectorAll(".set-card").forEach(card => card.onclick = event => { if (!event.target.closest("label")) card.querySelector("input").click(); });
  $("benchmarkGroups").querySelectorAll("input[data-check]").forEach(box => box.onchange = () => {
    if (box.checked) benchmarkChecked.add(box.dataset.check); else benchmarkChecked.delete(box.dataset.check);
    document.querySelectorAll("#benchmarkSets [data-step]").forEach(button => button.disabled = !benchmarkChecked.size);
  });
  document.querySelectorAll("#benchmarkSets [data-step]").forEach(button => button.disabled = !benchmarkChecked.size);
  markUpdated($("benchmarkGroups"));
}

// A lexicon's Download, Stage and Import, each one tool that starts the work and answers at once; Logs under import shows how far it has got.
async function runLexiconStep(tool) {
  const lexicon = $("lexiconChoice").value;
  $("lexiconStatus").textContent = `${stepSaid(tool)}: ${lexicon}`;
  try { $("lexiconStatus").textContent = (await callToolText(tool, { lexicon: lexicon })).split("\n")[0]; }
  catch (error) { sayFailed($("lexiconStatus"), `${stepSaid(tool)} did not start for ${lexicon}, press it again`, error); }
}

async function runBenchmarkStep(tool) {
  for (const set of [...benchmarkChecked]) {
    $("benchmarksStatus").textContent = `${stepSaid(tool)}: ${set}`;
    try { $("benchmarksStatus").textContent = (await callToolText(tool, { set: set })).split("\n")[0]; }
    catch (error) { sayFailed($("benchmarksStatus"), `${stepSaid(tool)} did not start for ${set}, press it again`, error); return; }
  }
}

function drawQuestionCards() {
  $("questionCards").innerHTML = questionsShown.map(question => {
    const open = questionsOpen === question.id;
    return `<div class="question-card${question.contested ? " contested" : ""}" data-id="${escapeText(question.id)}"><div class="lines"><div class="question">${escapeText(question.question)}</div>`
      + `<div class="expected">Expected: ${escapeText(question.answer)}</div></div>`
      + (open ? `<div class="contest-box"><div class="standing">${escapeText(question.standing)}</div><textarea placeholder="Why the expected answer is wrong, in plain words"></textarea>`
        + `<div class="presses">${buttonPrimitive({ words: "Contest", icon: "E7BA", tall: true, data: { contest: true }, disabled: question.contested, title: "Contest: set this question aside from every draw" })}`
        + `${buttonPrimitive({ words: "Withdraw", icon: "E7A7", tall: true, data: { contest: false }, disabled: !question.contested, title: "Withdraw the contest: bring this question back into every draw" })}</div></div>` : "")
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
      } catch (error) { sayFailed(card.querySelector(".standing"), "The question was not changed, press again", error); }
    });
  });
}

function drawQuestionCardsLater() { setTimeout(() => $("questionCards").querySelectorAll(".question-card").forEach(card => {
  const question = questionsShown.find(each => each.id === card.dataset.id);
  card.querySelectorAll("[data-contest]").forEach(button => button.disabled = (button.dataset.contest === "true") === question.contested);
}), 0); }

async function loadQuestions(keep) {
  await readPage($("questionsStatus"), "the questions", async () => {
    const answer = await callNewest("get_questions", { flavor: $("questionsFlavor").value || "oracle", search: $("questionsSearch").value.trim(), page: questionsPage,
      uncontested: $("questionsUncontested").checked, contested: $("questionsContested").checked });
    if (answer.message) return answer.message;
    questionsPages = answer.pages || 1;
    questionsShown = answer.questions || [];
    if (!keep) questionsOpen = null;
    drawQuestionCards();
    $("questionsPrevious").disabled = questionsPage === 0; $("questionsNext").disabled = questionsPage + 1 >= questionsPages;
    return `${answer.countLine} | Page ${(questionsPage + 1).toLocaleString()} of ${questionsPages.toLocaleString()}`;
  });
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
  await readPage($("questionSetsStatus"), "the question sets", async () => {
    const args = { flavor: $("questionSetsFlavor").value || "oracle" };
    if ($("questionSetsVersion").value) args.version = $("questionSetsVersion").value;
    const answer = await callTool("get_question_sets", args);
    if (answer.message) return answer.message;
    questionSetsAnswer = answer;
    $("questionSetsVersion").innerHTML = menuChoices({ choices: answer.versions || [], value: answer.version });
    if (!(answer.strata || []).length) { $("questionSetsTable").innerHTML = $("questionSetsBars").innerHTML = $("questionSetDetail").innerHTML = ""; return "This set is not loaded; import it on Benchmarks."; }
    drawQuestionSets();
    return `${answer.total} (read ${formatClock(new Date())}).`;
  });
}

async function newQuestionSetVersion() {
  $("questionSetsNew").disabled = true;
  try {
    const answer = await callTool("add_question_set_version", {});
    $("questionSetsVersion").innerHTML = menuChoices({ choices: [answer.version], value: answer.version });
    await loadQuestionSets();
  } catch (error) { sayFailed($("questionSetsStatus"), "No new version was saved, press New version again", error); }
  finally { $("questionSetsNew").disabled = false; }
}

</script>
<script data-file="information">
// What the i beside a thing opens, the one table of them; a test holds every i to a name here and every drawing in eveDiagram.drawio to an i.
// decision-anything-worth-explaining-carries-an-information-icon
// A tier's rules, drawn by the page. The prompts in its box are read from what is in use, and one named in a row stands in braces by its key, so it is called what it is called now; the rows are examples, about people and places that are made up.
const RULE_PICTURES = {
  "Bronze Chunk": {
    says: "One message, cut into single things.", facts: [["Type", "event-driven"], ["Padding", "1 prior turn"]], columns: ["transcript id"],
    said: "Yes, that one too. Juniper loves to chase squirrels. She ran a million miles an hour, so I'm fixing the fence Saturday. Popcorn is good. Is the vet open Friday? Okay, thanks.",
    sides: ["What was said", "What the prompts say", "Bronze"], from: "", rows: [
      ["Yes, that one too.", "a **preference**: the turn before asked about the red collar, so that is what \"that one\" is", "Alex wants the red collar too.", true],
      ["Juniper loves to chase squirrels.", "a **fact**", "Alex says Juniper loves to chase squirrels.", true],
      ["She ran a million miles an hour,", "**figurative**, with something true in it, so both are kept", "Alex says Juniper ran very fast.\nBeside it, marked figurative: the words as they were said.", true],
      ["so I'm fixing the fence Saturday.", "a **plan**", "Alex plans to fix the fence on Saturday.", true],
      ["Popcorn is good.", "an **opinion**", "Alex says popcorn is good.", true],
      ["Is the vet open Friday?", "a **question**: kept, never recalled", "Alex asked if the vet is open on Friday.", true],
      ["Okay, thanks.", "filler", "nothing kept", false]],
    ends: ["Fast, and it may be wrong", "One who, one verb, one what. The one turn before is read only to tell what words like \"that\" point to, and nothing is kept from it. Nothing is checked: that is Silver's job."] },
  "Silver Chunk": {
    says: "What is worth a month, told so it stands alone.", facts: [["Type", "event-driven"], ["Padding", "2 prior turns"]], columns: ["bronze chunk id", "transcript id"],
    sides: ["Bronze, or a first try", "What the prompts say", "Silver"], from: "Bronze", rows: [
      ["Alex says she is afraid of thunder.", "**{Find}** it, then **{Write}** it: two turns back says \"she\" is Juniper", "Alex said on December 30, 2026 that Juniper is afraid of thunder.", true],
      ["Alex plans to fix the fence on Saturday.", "**{Write}**: Saturday becomes its date", "Alex said on December 30, 2026 that he plans to fix the fence on January 2, 2027.", true],
      ["A first try: Alex fixed the fence.", "**{Is It Really So}** refuses it, he only planned to; **{Rewrite}** puts it right", "the same memory as the one above", true],
      ["A first try: Eve plans to fix the fence.", "**{Who, What, When}** refuses it, the name is wrong; **{Rewrite}** puts it right", "the same memory again", true],
      ["Alex says popcorn is good.", "an opinion, and it says whose", "Alex said on December 30, 2026 that popcorn is good.", true],
      ["Alex asked if the vet is open on Friday.", "a question waiting on an answer", "stays Bronze", false],
      ["Alex says Juniper ran a million miles an hour.", "figurative", "stays Bronze", false]],
    ends: ["Right, but it may be said twice", "Who said it, what it was and when, one speaker at a time. It goes by quality and meaning, not by how often a thing was said. Nothing older is looked up: joining is Gold's job."] },
  "Gold Chunk": {
    says: "What gets in, and what joins.", facts: [["Type", "schedule"], ["Lookback", "similar Silver and Gold, same speaker"]],
    columns: ["subject", "topic", "gold chunk id", "silver chunk id", "bronze chunk id", "transcript id"],
    sides: ["Silver", "What the rules say", "Gold"], from: "Silver", rows: [
      ["Juniper is a collie.\nJuniper is black and white.", "two facts only you could know, about one thing: **Juniper, appearance**", "Juniper is a black and white collie.", true],
      ["Juniper loves to chase squirrels.", "a fact, and yours: **Juniper, behavior**. Once is enough", "Juniper loves to chase squirrels.", true],
      ["Popcorn is good.", "an opinion", "stays Silver", false],
      ["Collies shed.", "a fact, but anybody can look it up", "stays Silver", false],
      ["Juniper ran a million miles an hour.", "hyperbole", "stays Silver", false]],
    ends: ["The subject is the node, the topic is its attribute", "Juniper, appearance: a black and white collie. Gold goes by quality and meaning, not by how often a thing was said; said again, or more of it, it becomes that Gold's next version."] },
  "Bronze Node": {
    says: "A program picks out the nouns and places.", facts: [["Type", "event-driven"], ["Padding", "0 prior turns"]], columns: ["chunk id", "transcript id"],
    said: "By the way, Juniper chased squirrels around Maple Ridge until one squirrel let an acorn fall.",
    sides: ["What was said", "What the program does", "Bronze"], from: "", rows: [
      ["Juniper", "a name: a capital, and in no dictionary", "juniper", true],
      ["squirrels, squirrel", "nouns, each time one is said", "squirrels\nsquirrel", true],
      ["Maple Ridge", "a place, and the noun inside it", "maple ridge\nmaple", true],
      ["acorn", "a noun", "acorn", true],
      ["way, fall", "the dictionary says they can be nouns", "way\nfall", true],
      ["chased, around, until, let", "not nouns", "no node", false]],
    ends: ["Fast, and it may be wrong", "No model is asked. \"Way\" and \"fall\" are no things here, and that is Silver's to catch."] },
  "Silver Node": {
    says: "Each word read where it was said.", facts: [["Type", "event-driven"], ["Padding", "2 prior turns"]], columns: ["bronze node id", "chunk id", "transcript id"],
    said: "By the way, Juniper chased squirrels around Maple Ridge until one squirrel let an acorn fall.",
    sides: ["Bronze", "What the prompts say", "Silver"], from: "Bronze", rows: [
      ["juniper", "a thing", "juniper, an animal", true],
      ["squirrels, squirrel", "**{Group Words}**: forms of one word, one thing", "squirrel, an animal", true],
      ["maple ridge", "a thing", "maple ridge, a place", true],
      ["acorn", "a thing", "acorn, an object", true],
      ["maple", "**{Judge Words}**: only a piece of a longer name", "no node, and the reason is kept", false],
      ["way", "**{Judge Words}**: filler, \"by the way\"", "no node, and the reason is kept", false],
      ["fall", "**{Judge Words}**: something done", "no node, and the reason is kept", false]],
    ends: ["Right, but it may be there twice", "One thing said in one turn. A word left out here is neither drawn nor matched for that turn, though Bronze keeps it. Whether it is the same Juniper as last week is Gold's to say."] },
  "Silver Edge": {
    says: "Each line on the graph is one you really said.", facts: [["Type", "event-driven"], ["Padding", "2 prior turns"]], columns: ["silver node id, from and to", "bronze edge id", "transcript id"],
    said: "Dana's collie Juniper chewed the fence. Does Sam still own the boat? He probably sold it. Ha, and Biscuit runs the bank now.",
    sides: ["Bronze", "What the prompts say", "Silver"], from: "Bronze", rows: [
      ["juniper, chewed, fence", "said outright", "juniper, chewed, fence", true],
      ["dana, owns, juniper\njuniper, belongs to, dana", "**{Group Edges}**: one thing said two ways", "dana, owns, juniper", true],
      ["sam, owns, boat", "a question, by Bronze's own word for it", "no line, and the reason is kept", false],
      ["sam, sold, boat", "**{Judge Edges}**: only a guess", "no line, and the reason is kept", false],
      ["biscuit, runs, bank", "**{Judge Edges}**: a tease", "no line, and the reason is kept", false]],
    ends: ["Said once, kept once", "A plan, an opinion and a wish are yours to say, so they stay and say which they are, and what you said is not so stays so. A line goes with a word that names no thing. The lasting line between two things, however often you say it, is Gold's to draw."] },
  "Gold Node": {
    says: "Every name for one thing, in one node.", facts: [["Type", "schedule"], ["Lookback", "similar Silver and Gold"]],
    columns: ["gold node id", "silver node id", "bronze node id", "chunk id", "transcript id"],
    sides: ["Silver", "What the prompts say", "Gold"], from: "Silver", rows: [
      ["juniper, last week\njuniper, today", "the same name for the same dog", "**Juniper**", true],
      ["mit\nmassachusetts institute of technology", "one is the short form of the other", "**Massachusetts Institute of Technology**", true],
      ["biscuit\nbig goof", "you said so: \"Biscuit, the big goof\"", "**Biscuit**", true],
      ["juniper\ncollie", "a collie is a kind of dog, not her name", "stay apart", false],
      ["alex\nalexander", "close, but two people", "stay apart", false],
      ["vet\ndr. moss", "likely, and never said outright", "stay apart, and listed for you to say", false]],
    ends: ["The thing itself", "A wrong join mixes two people's memories and nobody sees it, so it joins only what was plainly said. This is where Gold chunks land: the subject is the node, and each topic is one of its attributes."] },
  "Gold Edge": {
    says: "One lasting line between two things, with a plain name.", facts: [["Type", "schedule"], ["Lookback", "every line between the same two"]], columns: ["gold node id, from and to", "relation", "silver edge id"],
    sides: ["Silver", "What the prompts say", "Gold"], from: "Silver", rows: [
      ["dana, owns, truck\ntruck, belongs to, dana", "**{Join Edges}**: one thing said from both ends", "dana **owns** truck", true],
      ["theo, is the son of, maria", "**{Name Relations}**: its plainest name", "theo **son of** maria", true],
      ["sam, bought, boat\nsam, sold, boat", "**{Join Edges}**: the later ended the earlier", "sam **sold** boat, and bought is kept behind it", true],
      ["alex, wants to buy, canoe", "a plan, which is not having it", "alex **plans to buy** canoe", true],
      ["alex, built, fence\nalex, painted, fence", "two things done", "stay two lines", false],
      ["sam, sees, owl", "the owl is in no Gold node yet", "waits, and is drawn as Silver", false]],
    ends: ["Every time you said it, behind one line", "It is found again from the Silver behind it, so when two nodes become one their lines come together, and when one is taken apart each line goes back to the thing its own words named."] },
  // Not a tier of its own but what two of them do to Bronze, so it opens from the i of each. What is in force is said by the name of its switch, never as on or off, since a press changes that.
  "Quality Cop": {
    tier: "Silver", of: ["Silver Chunk", "Silver Node"],
    says: "What Silver turns down, Bronze stops remembering.", facts: [["Checks", "each word, and each line a memory is made of"], ["Turned Down", "not matched, not pulled, not on the graph"]], columns: ["bronze chunk id", "transcript id", "reason"],
    sides: ["Bronze", "What Silver says", "What becomes of it"], from: "Bronze", rows: [
      ["Alex says Biscuit runs the bank.", "**{Find}**: a joke", "turned down: joke", false],
      ["Alex is waiting for the kettle.", "**{Find}**: true only that minute", "turned down: momentary", false],
      ["Alex says okay, that works.", "**{Find}**: nothing to remember", "turned down: worth nothing", false],
      ["Eve thinks the vet may have moved.", "**{Find}**: a guess", "turned down: guess", false],
      ["Alex says they are going in June.", "nobody can tell who \"they\" are, and it is still refused once **{Rewrite}** has tried", "turned down: missing key fact", false],
      ["fall, in \"let an acorn fall\"", "**{Judge Words}**: something done, and no thing", "turned down in that one message; fall the season stays", false],
      ["Alex plans to fix the fence on Saturday.", "a first try said he had fixed it, and was refused; **{Rewrite}** put it right", "stays, with a Silver memory made of it", true],
      ["Alex asked if the vet is open on Friday.", "a question, but a memory Silver kept stands on it too", "stays", true]],
    ends: ["Nothing is deleted", "The line stays in the transcript with the reason beside it, struck through on Chunk Creation or Node Creation, and it comes back when its message is read again and passes. A line Silver says nothing of stays. A word leaves at once; a line leaves while Leave Out What Silver Dropped or Leave Out What Silver Refused is on, under Settings, Packing."] }
};
// A drawing is one of the rules above by its tier's name, or a page of eveDiagram.drawio by its own. One that tells of several tiers opens beside each one's own.
const INFORMATION = {
  ...Object.fromEntries(Object.keys(RULE_PICTURES).filter(name => !RULE_PICTURES[name].of).map(name => [name, { heading: `${name} Rules`, pictures: [name, ...Object.keys(RULE_PICTURES).filter(other => (RULE_PICTURES[other].of || []).includes(name))], more: "Read Me" }])),
  "Statistics": { heading: "Statistics", words: "One turn, start to end: how your prompt was answered across the middle, the memories made of it above, and the things it named below. Each tier lists its prompts in the order they run, each with how long a call takes and what comes of it; a dash is one that hasn't run yet, and a dashed box is one that is switched off. Press a box on the page to see it in detail.", pictures: ["memory rule set"], more: "Read Me" },
  "Prompt-Response": { heading: "Prompt-Response", words: "How the turn was answered: what was found in memory, how each piece scored, and what was packed for the model that answered. Press anything and the boxes to its right keep only what goes with it, on all three of these tabs.", pictures: ["one prompt", "enrich"], more: "eve-functions" },
  // The boxes of Prompt-Response that do two things, each told apart here with how long each took.
  "Nodes": { heading: "Nodes", box: true, words: "The things your prompt names. While Tin Node is on they are the ones it named, with how long it took above them. Each row is a word you said and the node it landed on, the closest first, with what type of thing it is, how close it came, and its tier; what fell short is not listed. Press the arrow at a row's end for the words a better node was made from, crossed out because it stands in for them.", pictures: ["memory rule set"], more: "Read Me" },
  "Tin Node": { heading: "Tin Node", box: true, words: "One quick prompt names the things in what you said while you wait, and your memories are found by those names. It has a second and a half: when it is late, or fails, the words the dictionaries know are used in its place, and the box says why. Nothing it names is kept as a node: Bronze does that properly once you have your answer.", pictures: ["memory rule set"], more: "Read Me" },
  "Chunks": { heading: "Chunks", box: true, words: "The memories those nodes lead to, each scored by how close it is in meaning to one part of your prompt, closest first. The red line is what it had to reach: at least the floor set under Settings, Packing, and well over the rest. What missed is under Dropped Items, with why. Point at a memory and the nodes that led to it light up.", pictures: ["memory rule set"], more: "Read Me" },
  "Pack": { heading: "Pack", box: true, words: "What was handed to the model that answered, in the order it was handed over: the memories under the part of your prompt each answers, each once and by its number there, then past conversations, then your instructions. Its score is in Chunks; point at a memory to see which.", pictures: ["memory rule set"], more: "Read Me" },
  "Chunk Creation": { heading: "Chunk Creation", words: "A chunk is one memory in a sentence or two. Bronze cuts what was said into pieces, Silver keeps what is worth a month, puts it right and turns down what is not, and Gold holds the facts of your own life, said once or many times, one for each side of each thing. The time under a box is how long its prompts were at work; what they waited for is drawn on the timeline.", pictures: ["Bronze Chunk", "Silver Chunk", "Quality Cop", "Gold Chunk"], more: "Read Me" },
  "Node Creation": { heading: "Node Creation", words: "A node is one thing you talk about: a person, a place, a pet. Tin names the things quickly while you wait and keeps nothing, Bronze picks out the words, Silver leaves out what names no thing, and Gold puts every name for one thing together. The time under a box is how long its making was at work; what it waited for is drawn on the timeline.", pictures: ["Bronze Node", "Silver Node", "Quality Cop", "Gold Node"], more: "Read Me" },
  "Butterflies": { heading: "Butterflies", words: "A bug is a mistake in logic. A butterfly is a mistake in feel, which only AI can make: a memory that is nonsense, or not what you meant. These are the ones you put your thumb down on, under Prompt-Response or Chunk Creation. eve never uses them again, and nothing is deleted: Undo lets one be used again, with everything that went down with it. The drawing is how Silver turns down what it finds for itself.", pictures: ["Quality Cop"], more: "Read Me" },
  "Raw": { heading: "Raw", words: "Everything ever said, newest first. Type words in any order to find the transcripts that hold all of them, in what you said, what was answered, what was pasted or any memory made from it. Put words in quotation marks to find them just as they stand. Type a day, such as December 22, to find that day. Press one to read it whole.", pictures: ["one call"], more: "eve-functions" },
  "Prompts": { heading: "Prompts", words: "The prompts that make your memory, and where each one runs as a turn is answered and remembered. Those of eve's team are on Activity, and those that answer and score a test on Evaluations.", pictures: ["prompted"], more: "eve-functions" },
  "Users": { heading: "Who May Use eve", words: "Which parts of eve are on the internet, which are private, and what checks each call.", pictures: ["mcp"], more: "Read Me" },
  "Queue": { heading: "Queue", words: "What eve is working on and what waits, most important first. The drawings are how something you ask for goes live, and who does the work.", pictures: ["a request's road", "the team"], more: "Rules" },
  "Evaluations": { heading: "Evaluations", words: "A test of eve's memory: questions with known answers, asked again under each setting, and each answer graded.", pictures: ["evaluation"], more: "Read Me" },
  "Activity": { heading: "Activity", words: "What eve has been doing by herself, what starts each job, and how a change reaches Azure.", pictures: ["triggers", "deploy"], more: "eve-deploy" },
  "Hearth": { heading: "Hearth", words: "The home computer eve lives on: what she may ask of it, and what stops anybody else.", pictures: ["hearth"], more: "eve-service" }
};
// A page has one i, for the tab that is open, hanging off its own corner; a tab with nothing to explain shows none.
const TAB_INFORMATION = {
  memoryTabs: { statistics: "Statistics", recall: "Prompt-Response", chunks: "Chunk Creation", nodes: "Node Creation", butterflies: "Butterflies", raw: "Raw" },
  evaluationTabs: { list: "Evaluations" },
  activityTabs: { runs: "Activity" }
};
const informationButton = (name, took) => INFORMATION[name] ? buttonPrimitive({ drawn: "information", title: `About ${name}`, sends: false, data: { information: name, ...(took ? { took } : {}) } }) : "";
function placeTabInformation(barId, tab) {
  if (!TAB_INFORMATION[barId]) return;
  const page = $(barId).closest(".page");
  page.querySelectorAll(":scope > [data-information]").forEach(button => button.remove());
  page.insertAdjacentHTML("beforeend", informationButton(TAB_INFORMATION[barId][tab]));
}

// The rules of one tier: its box, with the prompts it runs, and a row for each example. Prompts not read yet, or that could not be, say so in their place.
function ruleDrawing(name, prompts, waits) {
  const picture = RULE_PICTURES[name], tier = picture.tier || name.split(" ")[0], tiers = picture.of || [name], called = words => words.replace(/\{([^}]+)\}/g, (_, key) => ((prompts || []).find(prompt => prompt.key === key) || { name: key }).name);
  const own = (prompts || []).filter(prompt => tiers.includes(prompt.tier || prompt.group) && prompt.inUse !== false && !prompt.paused).map(prompt => prompt.name);
  const lines = (heading, all) => `<div class="rule-lines"><b>${heading}</b>${all.map(line => `<div>${escapeText(line)}</div>`).join("")}</div>`;
  const cell = (words, metal) => `<div class="rule-cell${metal ? " tier-line-" + metal : ""}">${boldMarkdown(words)}</div>`;
  return `<div class="rule-picture"><div class="rule-box tier-line-${tier}"><div class="rule-title"><span>${picture.of ? name : name.split(" ")[1]}</span>${tierBadge(tier)}</div>`
    + picture.facts.map(([fact, value]) => lines(fact, [value])).join("")
    + lines("Prompts", !prompts ? [waits || "Reading"] : own.length ? own.map((prompt, at) => `${at + 1}. ${prompt}`) : ["None"]) + lines("Columns", picture.columns.map(column => "+ " + column)) + `</div>`
    + `<div class="rule-rows"><div class="rule-says">${escapeText(picture.says)}</div>${picture.said ? `<div class="rule-said">“${escapeText(picture.said)}”</div>` : ""}`
    + `<div class="rule-row rule-sides">${picture.sides.map(side => `<div>${escapeText(side)}</div>`).join("<span></span>")}</div>`
    + picture.rows.map(([from, says, to, kept]) => `<div class="rule-row">${cell(from, picture.from)}<span class="rule-way">→</span><div>${boldMarkdown(called(says))}</div><span class="rule-way">→</span>`
      + (kept ? cell(to, tier) : `<div class="rule-cell left-out">${boldMarkdown(to)}</div>`) + `</div>`).join("")
    + `<div class="rule-ends"><b>${escapeText(picture.ends[0])}</b><div>${escapeText(picture.ends[1])}</div></div></div></div>`;
}

let informationShown = "";
const properCase = words => words.replace(/(^|\s)[a-z]/g, letter => letter.toUpperCase());
// Opens in the popup at the first of its drawings, and a row of keys shows the others.
function openInformation(name, took) {
  const { heading, words, pictures, more } = INFORMATION[name];
  const popup = popupPrimitive({ name: heading, look: "wide", keys: pictures.length > 1 ? cassettePrimitive({ data: "picture", pressed: pictures[0], keys: pictures.map(picture => [picture, properCase(picture)]) }) : "",
    inside: `<section class="information">` + (words ? `<div class="lead">${escapeText(words)}</div>` : "") + (took ? `<div class="lead">${escapeText(took)}</div>` : "") + `<div id="informationPicture"></div><iframe id="informationDiagram" title="Diagram" hidden sandbox="allow-scripts"></iframe>`
    + `<div class="lead" id="informationStatus" role="status"></div><a id="informationMore" href="#documentation">More in Documentation, ${escapeText(more)}</a></section>` });
  popup.querySelectorAll("[data-picture]").forEach(key => key.onclick = () => showInformationPicture(key.dataset.picture));
  $("informationMore").onclick = () => { documentationTab = DOCUMENTATION.findIndex(([tab]) => tab === more); };
  return showInformationPicture(pictures[0]);
}
async function showInformationPicture(picture) {
  const rules = !!RULE_PICTURES[picture], status = $("informationStatus"), drawing = $("informationPicture"), frame = $("informationDiagram");
  // What answers once another drawing is asked for, or the popup has closed, is let go.
  const wanted = () => informationShown === picture && status.isConnected;
  informationShown = picture;
  $("popup").querySelectorAll("[data-picture]").forEach(key => key.classList.toggle("down", key.dataset.picture === picture));
  drawing.hidden = !rules; frame.hidden = rules;
  $("popupInside").scrollTop = 0;
  if (rules) drawing.innerHTML = ruleDrawing(picture);
  status.textContent = rules ? "" : "Reading the drawing";
  try {
    if (rules) { const { prompts } = await callTool("get_prompts", {}); if (wanted()) drawing.innerHTML = ruleDrawing(picture, prompts || []); return; }
    const drawn = (await readDiagrams()).find(page => page.getAttribute("name") === picture);
    if (!drawn) throw new Error(`eveDiagram.drawio has no page ${picture}`);
    if (wanted()) await drawDiagram(frame, drawn, wanted);
    if (wanted()) status.textContent = "";
  } catch (error) {
    if (!wanted()) return;
    if (rules) drawing.innerHTML = ruleDrawing(picture, null, "Could not be read");
    else sayFailed(status, "The drawing could not be read, close this and press the i again", error);
  }
}
</script>
<script data-file="later-pages">
// The script's second file, sharing every name with the first; the first runs before this one is read, so nothing it does while loading may call here.
// The side bar has two levels and never a third: only a page of no group has children there, and a page in a group holds tabs of its own.
const PAGES = [
  { group: "", name: "Dashboard", id: "dashboard", icon: "dashboard", load: loadDashboard },
  { group: "Memories", name: "Conversations", id: "memory", icon: "talk", load: loadOperational, open: child => openOperationalTab(child || "statistics") },
  { group: "Memories", name: "Code", id: "code", icon: "code", load: loadCode },
  { group: "Memories", name: "Documents", id: "documents", icon: "folder", load: () => openDocumentsTab(documentsTab), open: child => openDocumentsTab(child || "directories") },
  { group: "Memories", name: "Photos", id: "photos", icon: "picture", load: loadPhotos, shown: () => photosHeld },
  { group: "Memories", name: "Graph", id: "graph", icon: "nodes", load: openGraph },
  { group: "Hardware", name: "Hearth", id: "hearth", icon: "flame", load: loadHearth, shown: () => hearthKnown },
  { group: "", name: "Queue", id: "queue", icon: "tasks", load: loadQueue, open: (child, part) => openQueue(child, part),
    children: () => queueNames() },
  { group: "Settings", name: "Instructions", id: "instructions", icon: "checks", load: loadInstructions },
  { group: "Settings", name: "Prompts", id: "prompts", icon: "speech", load: () => loadPrompts(), open: child => { openPromptTab(child); return loadPrompts(); } },
  { group: "Settings", name: "Packing", id: "packing", icon: "box", load: loadEnrichSettings, open: child => openPacking(child) },
  { group: "Settings", name: "Rules", id: "rules", icon: "law", load: loadRecallRules },
  { group: "Settings", name: "Users", id: "users", icon: "people", load: loadUsers },
  { group: "Settings", name: "Interface", id: "interface", icon: "brush", load: () => openInterfaceTab(keptInterfaceTab()), open: child => openInterfaceTab(child || keptInterfaceTab()) },
  { group: "Settings", name: "Purge", id: "purge", icon: "trash", load: drawPurge, apart: true },
  { group: "Self", name: "Activity", id: "activity", icon: "pulse", load: loadActivity, open: child => openActivityTab(child || activityTab) },
  { group: "Self", name: "Journal", id: "journal", icon: "edit", load: loadJournal },
  { group: "Self", name: "Logs", id: "logs", icon: "scroll", load: () => refreshLogs() },
  { group: "Self", name: "Spend", id: "cost", icon: "card", load: refreshCost },
  { group: "Self", name: "Decisions", id: "decisions", icon: "signpost", load: loadDecisions },
  { group: "Self", name: "Documentation", id: "documentation", icon: "book", load: loadRules },
  { group: "Self", name: "Diagrams", id: "diagram", icon: "road", load: loadDiagram },
  { group: "Evaluate", name: "Evaluations", id: "evaluations", icon: "grade", load: loadEvaluations, open: child => { openEvaluationTab(child || evaluationTab); return evaluationTab === "prompts" ? loadPrompts($("evaluationsPrompts")) : loadEvaluations(); } },
  { group: "Evaluate", name: "Benchmarks", id: "benchmarks", icon: "flask", load: loadBenchmarks },
  { group: "Evaluate", name: "Metadata", id: "metadata", icon: "tag", load: loadMetadata },
  { group: "Evaluate", name: "Sources", id: "sources", icon: "globe", load: () => openSources(""), open: child => openSources(child) }
];

// Evaluations as the desktop drew them: a blue box per evaluation, newest first, ten a page, holding a card per run with its status badge off its
// corner, each collapsed until pressed and then showing read_run's account of it; Run starts one, Edit opens its JSON at the right.
let evaluationRows = [], evaluationRuns = [], evaluationPage = 0;
// Evaluations open collapsed, as the desktop drew them; each run shows its score, and a finished run's Detail opens it on the Run tab, as the
// desktop's did; the editor shows above the list only while an evaluation is written.
const evaluationOpen = new Set();
let runShown = "";
const EVALUATIONS_PER_PAGE = 10;

async function loadEvaluations() {
  await readPage($("evaluationsStatus"), "the evaluations", async () => {
    const [evaluations, runs] = await Promise.all([callToolText("list_evaluations", {}), callToolText("read_run", {})]);
    evaluationRows = String(evaluations).split("\n").filter(line => line.trim()).map(line => {
      const at = line.indexOf(": "); const head = line.slice(0, at).split(" "); const about = line.slice(at + 2).split(", ");
      return { id: head[0], version: head[1] || "", name: about[0], facts: about.slice(1).join(", ") };
    });
    evaluationRuns = String(runs).split("\n").filter(line => line.trim()).map(line => {
      const at = line.indexOf(": "); const parts = line.slice(at + 2).split(", ");
      const part = prefix => (parts.find(each => each.startsWith(prefix)) || "").slice(prefix.length).replace(/:.*$/, "");
      return { id: line.slice(0, at), evaluation: (parts[0] || "").split(" ")[0], version: (parts[0] || "").split(" ")[1] || "", status: parts[1] || "",
        model: (parts[2] || "").replace(/^.* on /, ""), started: part("started "), ended: part("ended "), judge: part("judged by "), score: part("Benchmark Score ") };
    });
    drawEvaluations();
    return `${evaluationRows.length} evaluations | ${evaluationRuns.length} runs`;
  });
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
      + `<span class="evaluation-buttons">${buttonPrimitive({ drawn: "edit", title: "Edit", data: { edit: evaluation.id } })}${buttonPrimitive({ drawn: "tryIt", title: "Run", data: { run: evaluation.id } })}</span></div>`
      + (open ? (runs.length === 0 ? `<div class="facts run-none">No runs yet</div>` : runs.map(run => {
        const finished = run.status === "succeeded" || run.status === "failed" || run.status === "cancelled";
        return `<div class="set-card run-card${runShown === run.id ? " selected" : ""}"><div class="run-body">`
          + `<div class="run-title"><span class="name">${escapeText(run.id)}</span><span class="line">${escapeText(run.model + (run.judge ? `, judged by ${run.judge}` : ""))}</span>`
          + `<span class="run-score">${run.score ? "Score " + escapeText(run.score) : ""}</span>${runBadge(run.status)}</div>`
          + `<div class="run-foot"><span class="facts">${escapeText(run.started)}${run.ended ? " to " + escapeText(run.ended) : ""}</span>`
          + (finished ? buttonPrimitive({ words: "Detail ›", data: { detail: run.id } }) : "") + `</div>`
          + `</div></div>`;
      }).join("")) : "") + `</div>`;
  }).join(""))
    + (pages > 1 ? `<div class="table-footer"><span class="status">Page ${evaluationPage + 1} of ${pages}</span>${pagerPrimitive({ data: { "evaluation-page": evaluationPage - 1 }, disabled: evaluationPage === 0 }, { data: { "evaluation-page": evaluationPage + 1 }, disabled: evaluationPage === pages - 1 })}</div>` : "");
  const list = $("evaluationsList");
  list.querySelectorAll(".evaluation-box > .head").forEach(head => head.onclick = () => {
    const id = head.dataset.evaluation; evaluationOpen.has(id) ? evaluationOpen.delete(id) : evaluationOpen.add(id); drawEvaluations();
  });
  list.querySelectorAll("button[data-run]").forEach(button => button.onclick = event => { event.stopPropagation(); runEvaluation(button.dataset.run); });
  list.querySelectorAll("button[data-edit]").forEach(button => button.onclick = event => { event.stopPropagation(); openEvaluation(button.dataset.edit); });
  list.querySelectorAll("button[data-detail]").forEach(button => button.onclick = event => { event.stopPropagation(); openRun(button.dataset.detail); });
  list.querySelectorAll("[data-evaluation-page]").forEach(button => button.onclick = () => { evaluationPage = Number(button.dataset.evaluationPage); drawEvaluations(); });
}

// The evaluation's latest Score, and its scores over time, oldest at the left, only when they moved: a flat line reads as a stray mark. Two judges' scores can't be compared, so the line goes back only as far as the latest one's.
function evaluationScore(runs) {
  const scored = runs.filter(run => run.score && /\d/.test(run.score)).slice().sort((a, b) => a.started.localeCompare(b.started));
  if (!scored.length) return "";
  const latestJudge = scored.at(-1).judge, other = scored.findLastIndex(run => run.judge !== latestJudge), alike = scored.slice(other + 1);
  const values = alike.map(run => Math.max(0, Math.min(100, parseFloat(run.score))));
  const latest = `<span class="evaluation-score" title="Latest Score">${escapeText(scored[scored.length - 1].score)}</span>`;
  if (values.every(value => value === values[0])) return latest;
  return chartPrimitive({ kind: "small", bare: true, name: `Score over ${values.length} runs`, values, names: alike.map(run => run.started), format: value => String(value), top: 100 }) + latest;
}
let evaluationTab = "list";
function openEvaluationTab(tab) {
  evaluationTab = tabOrFirst("evaluationTabs", tab);
  showTab("evaluationTabs", evaluationTab, { list: "evaluationsListPart", run: "evaluationsRunPart", prompts: "evaluationsPrompts" });
}

// The Run tab reads as a chat: each question, misses first, shows the Packed Prompt the model was sent and then its Response; pressed, the Packed
// Prompt expands to its whole text and the Response to what was expected, the judges' line and each criterion with its reason.
async function openRun(runId) {
  runShown = runId; drawEvaluations(); openEvaluationTab("run");
  // The address names the tab, or a press on the one it still named would change nothing.
  history.replaceState(null, "", "#evaluations/run");
  $("runStatus").textContent = `Reading ${runId}`;
  $("runContent").innerHTML = "";
  let detail;
  try { detail = await callTool("get_run_detail", { runId: runId }); }
  catch (error) { sayFailed($("runStatus"), "The run could not be read, press its Detail again", error); return; }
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
        + ["up", "down"].map(thumb => buttonPrimitive({ drawn: thumb === "up" ? "thumbUp" : "thumbDown", title: `Thumb ${thumb}`, pressed: answer.thumb === thumb, data: { thumb: thumb } })).join("") + `</span></div>`
        + `<div class="said">${escapeText(answer.response || answer.error || answer.status)}</div>`
        + `<div class="more" hidden><div class="named"><b>Expected</b> ${escapeText(question.expected)}</div>`
        + `<div class="named"><b>Judges</b> ${escapeText(answer.judges)}</div>`
        + ((answer.criteria || []).length ? `<div class="criteria">${answer.criteria.map(criterion => `<span><b>${escapeText(criterion.criterion)} ${criterion.score}</b></span><span>${escapeText(criterion.reason)}</span>`).join("")}</div>` : "")
        + `</div></div></div>`).join("")
      + `</div>`).join("");
  // A thumb pressed sets it, pressed again clears it, and the answer neither expands nor collapses for it.
  $("runContent").querySelectorAll("[data-thumb]").forEach(button => button.onclick = async event => {
    event.stopPropagation();
    const holder = button.parentElement, wanted = button.classList.contains("down") ? "none" : button.dataset.thumb;
    try {
      const answer = await callTool("set_thumb", { trialId: holder.dataset.trial, questionId: holder.dataset.question, thumb: wanted });
      if (!answer || answer.saved === false) { $("runStatus").textContent = (answer && answer.message) || "The thumb was not saved"; return; }
      holder.querySelectorAll("[data-thumb]").forEach(other => other.classList.toggle("down", other.dataset.thumb === wanted));
    } catch (error) { sayFailed($("runStatus"), "The thumb was not saved, press it again", error); }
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
    + `<div class="toolbar">${buttonPrimitive({ words: "✓ Save", main: true, tall: true, id: "evaluationSave" })}${buttonPrimitive({ words: "Close", id: "evaluationClose" })}<span class="status" id="evaluationSaveStatus"></span></div>`;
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
  } catch (error) { $("evaluationsDetail").innerHTML = `<div class="note">${failedWords("The evaluation could not be read, press it again", error)}</div>`; }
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
  } catch (error) { sayFailed($("evaluationSaveStatus"), "The evaluation was not saved, press Save again", error); }
}

async function runEvaluation(id) {
  evaluationOpen.add(id);
  $("evaluationsStatus").textContent = `Starting ${id}`;
  try {
    const timeZone = Intl.DateTimeFormat().resolvedOptions().timeZone;
    $("evaluationsStatus").textContent = (await callToolText("run_evaluation", { evaluationId: id, timeZone: timeZone })).split("\n")[0];
    setTimeout(loadEvaluations, 3000);
  } catch (error) { sayFailed($("evaluationsStatus"), "The run did not start, press Run again", error); }
}

// What memory holds. Graph is the desktop's own graph page in a frame, fed by get_graph_drawing, and what is pressed there is read through get_graph_selection.
// A link from before the tabs had the names they have still opens its own.
const FLOW_TABS = { recall: "recall", chunks: "chunk", nodes: "node" }, OLD_TABS = { transcripts: "raw", spike: "statistics", everything: "statistics", rules: "statistics" };
let operationalTab = "statistics";

function openOperationalTab(tab) {
  takePressedRow();
  tab = OLD_TABS[tab] || tab;
  operationalTab = tab === "cache" || tab === "raw" || tab === "butterflies" || FLOW_TABS[tab] ? tab : "statistics";
  tab = operationalTab;
  showTab("memoryTabs", tab, {});
  $("opRaw").hidden = tab !== "raw";
  $("opButterflies").hidden = tab !== "butterflies";
  $("opCache").hidden = tab !== "cache";
  const statistics = tab === "statistics";
  $("opSpike").hidden = !FLOW_TABS[tab] && !statistics;
  // What is one turn's own leaves Statistics, Try with it.
  $("statisticsView").hidden = $("statisticsStatus").hidden = !statistics;
  ["spikeView", "spikeTimes", "spikeSaying", "spikeStatus", "spikePager"].forEach(id => $(id).hidden = statistics);
  // The turn, or the try, in hand is drawn the new way; the newest is read again once what is in hand has had time to be old.
  if (FLOW_TABS[tab] && $("spikeTry").disabled) { spikeFlow = FLOW_TABS[tab]; if (spikeTurn) showFlow(spikeFlow); return; }
  if (FLOW_TABS[tab] && spikeTurn && (flowOpened || (spikePage && !spikeNewest) || spikeTurn.steps || Date.now() - spikeReadAt < AUTO_REFRESH_MILLISECONDS)) return showFlow(FLOW_TABS[tab]);
  loadOperational();
}

function loadOperational() {
  if (operationalTab === "raw") {
    // A finger would be given its keyboard over the list, so there the box waits to be pressed.
    if (!matchMedia("(pointer: coarse)").matches) $("rawSearch").focus();
    return loadRaw();
  }
  if (operationalTab === "statistics") return loadStatistics();
  if (FLOW_TABS[operationalTab]) { spikeFlow = FLOW_TABS[operationalTab]; return loadSpike(); }
  return operationalTab === "butterflies" ? loadButterflies() : loadCache();
}

// A box pressed shows its whole text over the page, as the desktop's boxes did; pressed again, or anywhere, it goes.
const boldMarkdown = text => escapeText(text).replace(/\*\*([^*]+)\*\*/g, "<b>$1</b>");
const turnWhen = iso => formatWhen(iso);
// A pill pressed copies its whole words, which its width may have cut short; its hover says what it is and where it came from.
const textPill = text => `<span class="pill pill-fit tpill" data-copy="${escapeText(text)}" title="${escapeText(text)}\n\nPress to copy"><span class="words">${escapeText(text)}</span></span>`;
// Each kind's pastel, by name, a chunk's and a word's alike; one not named here stays near white.
const KIND_PASTELS = { statement: "blue", preference: "pink", opinion: "lavender", plan: "green", question: "yellow", figurative: "orange", joke: "orange", noun: "yellow", name: "peach", location: "teal", verb: "green", adjective: "lavender", instruction: "blue", transcript: "lavender" };
const kindBadge = kind => !kind ? "" : `<span class="pill kindbox${KIND_PASTELS[kind] ? " kind-" + KIND_PASTELS[kind] : ""}">${escapeText(kind)}</span>`;
const tierBadge = tier => tier ? `<span class="pill kindbox tier-${escapeText(tier)}">${escapeText(tier)}</span>` : "";
// The one pill of a chunk or a word with its badges. Of its options, role is its part of a Packed Prompt, and whole shows every word where it stands.
function kindPill(words, kind, options = {}) {
  const { tip, bold, whole, role, tier } = options, said = escapeText(words);
  return `<span class="pill pill-fit tpill kind${whole ? " whole" : ""}${role ? " packed-" + role : ""}" data-copy="${said}" title="${said}${tip ? "\n\n" + escapeText(tip) : ""}\n\nPress to copy">`
    + `<span class="words">${bold ? `<b>${said}</b>` : said}</span>${kindBadge(kind)}${tierBadge(tier)}</span>`;
}
// A legend in its one pill, each entry a color and its name.
const legendPill = entries => `<div class="legend">${entries.map(([color, name]) => `<span><i style="background:${color}"></i>${escapeText(name)}</span>`).join("")}</div>`;
document.addEventListener("click", async event => {
  const pill = event.target.closest && event.target.closest(".tpill[data-copy]");
  if (!pill) return;
  try { await navigator.clipboard.writeText(pill.dataset.copy); pill.classList.add("copied"); setTimeout(() => pill.classList.remove("copied"), 900); } catch (error) { }
});

// A corrected word pressed offers what was typed for the dictionary, beside the word; said there, since the row keeps what this turn's parse read.
document.addEventListener("click", event => {
  const word = event.target.closest && event.target.closest("button[data-typed]");
  if (!word || !word.dataset.typed) return;
  event.stopPropagation();
  const typed = word.dataset.typed, menu = $("correctedMenu"), at = word.getBoundingClientRect();
  menu.innerHTML = `<div class="dim">Typed as ${escapeText(typed)}</div>` + (/\s/.test(typed) ? "" : buttonPrimitive({ words: "Add to Dictionary", quiet: true, id: "addToDictionary" }));
  menu.hidden = false;
  menu.style.right = "auto";
  menu.style.top = Math.min(at.bottom + 4, window.innerHeight - menu.offsetHeight - 8) + "px";
  menu.style.left = Math.max(8, Math.min(at.left, window.innerWidth - menu.offsetWidth - 8)) + "px";
  if ($("addToDictionary")) $("addToDictionary").onclick = async () => {
    menu.innerHTML = `<div class="dim">Saving</div>`;
    try { const answer = await callTool("set_dictionary_words", { words: [typed] }); menu.innerHTML = `<div class="dim">${escapeText(answer.saved === false ? answer.message : `${typed} stays as you type it from now on`)}</div>`; }
    catch (error) { menu.innerHTML = `<div class="dim" title="${escapeText(error.message)}">Could not be saved, press the word to try again</div>`; }
  };
}, true);

// Every time a page tells is written here, in seconds to a hundredth, so any two can be compared at a glance. decision-a-turns-time-is-drawn-on-one-scale
const timeTaken = ms => ms < 10 ? "under 0.01 s" : `${(ms / 1000).toFixed(2)} s`;
const longAfter = ms => { const [many, unit] = ms < 3600000 ? [ms / 60000, "minute"] : ms < 86400000 ? [ms / 3600000, "hour"] : [ms / 86400000, "day"], count = Math.round(many); return `${count.toLocaleString()} ${unit}${count === 1 ? "" : "s"} later`; };

// The legend's words for each part of a Packed Prompt, in the order the parts are drawn.
const PACKED_ROLE_NAMES = { instruction: "Instruction", chunk: "Chunk", conversation: "Conversation", prompt: "Prompt" };

// The Nothing Is Happening Primitive: on any chart over time, a stretch where nothing ran is one short dashed box with a break through it, of the same width however long it
// was, that says what was waited on and its real time; so what did run has the room.
const idlePrimitive = ({ what, ms, style = "" }) => { const says = `${what}, ${timeTaken(ms)}`; return `<span class="idle"${style ? ` style="${style}"` : ""} title="${escapeText(says)}"><svg viewBox="0 0 10 36" aria-hidden="true"><path d="M1 36L5 0M5 36L9 0"/></svg><span>${escapeText(says)}</span></span>`; };
// Each stretch where no row ran, cut where what is waited on changes; one under a second stays on the scale.
const IDLE_LEAST = 1000;
function timelineIdles(timeline) {
  const gaps = timeline.rows.flatMap(row => row.gaps).sort((a, b) => a.startMs - b.startMs), idles = [];
  let reached = 0;
  const wait = (from, to) => {
    const add = (what, start, end) => { if (end - start >= IDLE_LEAST) idles.push({ what, startMs: start, ms: end - start }); };
    let at = from;
    gaps.forEach(gap => { const start = Math.max(at, gap.startMs), end = Math.min(to, gap.startMs + gap.ms); if (end - start < IDLE_LEAST) return; add("Waiting", at, start); add(gap.what, start, end); at = end; });
    add("Waiting", at, to);
  };
  timeline.rows.flatMap(row => row.steps).sort((a, b) => a.startMs - b.startMs).forEach(step => { if (step.startMs > reached) wait(reached, step.startMs); reached = Math.max(reached, step.startMs + step.ms); });
  return idles;
}

// Where a turn's time went, from the press to the end of the last step: what was waited on, then what ran after it, every step on one scale and each wait broken out of it.
// Where a step starts before another ends, it lies over the lower part of it, so both starts and both ends are seen. Steps of one name are one entry of the legend, and those no box is for
// are counted together. decision-a-turns-time-is-drawn-on-one-scale
function turnTimes(timeline) {
  const drawn = timeline.rows.flatMap(row => row.steps), every = [...drawn, ...timeline.later], idles = timelineIdles(timeline);
  const ran = Math.max(1, timeline.endMs - idles.reduce((sum, idle) => sum + idle.ms, 0)), wide = `min(150px, ${60 / (idles.length || 1)}%)`;
  // So much of the scale and so many breaks stand before a moment; one inside a break is at its start.
  const before = ms => idles.reduce(([work, breaks], idle) => ms >= idle.startMs + idle.ms ? [work - idle.ms, breaks + 1] : ms > idle.startMs ? [work - (ms - idle.startMs), breaks] : [work, breaks], [ms, 0]);
  const share = ([work, breaks]) => `calc((100% - ${idles.length} * ${wide}) * ${(work / ran).toFixed(5)} + ${breaks} * ${wide})`, across = (from, to) => share([before(to)[0] - before(from)[0], before(to)[1] - before(from)[1]]);
  const called = step => { const box = Object.keys(FLOW_TIMES).find(box => FLOW_TIMES[box].includes(step.time)); return box ? FLOW_BOXES[box][0] : "Everything Else"; };
  const names = [...new Set(every.map(called))].map(name => { const like = every.filter(step => called(step) === name); return { name, color: name === "Everything Else" ? "#9AA4AF" : like[0].color, says: `${name} ${timeTaken(like.reduce((sum, step) => sum + step.ms, 0))}${drawn.includes(like[0]) ? "" : `, ${longAfter(like[0].startMs - timeline.saidMs)}`}` }; });
  const lane = row => {
    const ends = [];
    return row.steps.map(step => {
      const under = ends.reduce((deep, end, at) => end > step.startMs ? at + 1 : deep, 0);
      ends[under] = step.startMs + step.ms; ends.length = under + 1;
      return `<span class="step" style="left:min(${share(before(step.startMs))}, 100% - 2px);width:max(2px, ${across(step.startMs, step.startMs + step.ms)});height:${100 / (under + 1)}%;background:${names.find(each => each.name === called(step)).color}" title="${escapeText(`${called(step)} ${timeTaken(step.ms)}`)}"></span>`;
    }).join("");
  };
  return `<div class="sections"><div class="lanes">${timeline.rows.map(row => `<div class="label">${row.name}: ${row.ms === null ? row.none : timeTaken(row.ms)}</div>`).join("")}</div><div class="timeline">`
    + (every.length ? `<div class="strip">${timeline.rows.map(row => `<div class="lane">${lane(row)}</div>`).join("")}${idles.map(idle => idlePrimitive({ ...idle, style: `left:${share(before(idle.startMs))};width:${wide}` })).join("")}</div>` + legendPill(names.map(each => [each.color, each.says])) : `<span class="text missing">nothing timed</span>`) + `</div></div>`;
}

// Raw: one search box over everything ever said, for finding the one transcript that is wanted. What is found is listed as text with the words looked for
// marked, and one pressed opens whole in the popup, from where it is opened on the tabs that draw it.
let rawPage = 0, rawMore = false, rawRows = [], rawWords = [];
const rawFinds = words => words.length ? new RegExp(`(${[...words].sort((a, b) => b.length - a.length).map(word => word.replace(/[.*+?^${}()|[\]\\]/g, "\\$&").replace(/['\u2019]/g, "['\u2019]")).join("|")})`, "giu") : null;
const rawMarked = (text, words) => words.length ? String(text).split(rawFinds(words)).map((part, index) => index % 2 ? `<mark>${escapeText(part)}</mark>` : escapeText(part)).join("") : escapeText(text);
// As much of a text as a row shows, from a little before the first word found in it where that is further on.
const RAW_SHOWN = 400, RAW_BEFORE = 60;
function rawPiece(text, words) {
  const line = String(text || "").replace(/\s+/g, " ").trim(), at = words.length ? line.search(rawFinds(words)) : -1, from = at > 2 * RAW_BEFORE ? line.indexOf(" ", at - RAW_BEFORE) + 1 : 0;
  return (from ? "… " : "") + rawMarked(line.slice(from, from + RAW_SHOWN), words) + (line.length > from + RAW_SHOWN ? " …" : "");
}
const rawParts = (row, words) => [["Prompt", row.Prompt], ["Pasted", row.Pasted && Number(row.PastedLength) > row.Pasted.length ? row.Pasted.trimEnd() + " …" : row.Pasted], ["Response", row.Response], ["Remembered", row.Remembered]].map(([name, text]) => [name, rawPiece(text, words)]).filter(([, piece]) => piece);
const rawRow = (row, index, words) => `<div class="raw-row" role="button" tabindex="0" data-raw="${index}"><div class="raw-when">${escapeText(turnWhen(row.Timestamp))}</div><div class="raw-parts">`
  + rawParts(row, words).map(([name, piece]) => `<div class="raw-side of-${name}">${name}</div><div class="raw-piece raw-${name}">${piece}</div>`).join("") + `</div></div>`;

async function loadRaw() {
  const search = $("rawSearch").value.trim();
  await readPage($("rawStatus"), "the transcripts", async () => {
    const answer = await callNewest("get_transcripts", { page: rawPage, search: search, timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone });
    if (answer.message) return answer.message;
    rawRows = answer.rows || []; rawWords = answer.words || []; rawMore = !!answer.more;
    $("rawList").innerHTML = rawRows.length ? `<div class="alternating">${rawRows.map((row, index) => rawRow(row, index, rawWords)).join("")}</div>` : `<div class="note">${search ? "No transcript holds that" : "No transcripts yet"}</div>`;
    $("rawList").scrollTop = 0;
    $("rawNewer").disabled = rawPage === 0; $("rawOlder").disabled = !rawMore;
    const first = rawPage * 50 + 1, total = Number(answer.total || 0).toLocaleString();
    // A day is said as it was read, so one taken for a day by mistake is seen.
    const day = answer.day ? `On ${formatDate(answer.day + "T12:00:00Z", "UTC")}` : "";
    return [rawRows.length ? `${search ? "Found" : "Transcripts"}: ${first.toLocaleString()} to ${(first + rawRows.length - 1).toLocaleString()} of ${total}` : "Found: 0", day].filter(Boolean).join(" | ");
  });
}

const rawWhole = row => [["Prompt", row.Prompt], ["Pasted", row.Pasted], ["Response", row.Response]].filter(([, text]) => text && text.trim());
const rawCopied = row => [turnWhen(row.Timestamp), ...rawWhole(row).map(([name, text]) => `${name}:\n${text.trim()}`)].join("\n\n");
// The tabs that draw one transcript, each by its name on the page's own row.
const RAW_OPENS = ["recall", "chunks", "nodes"];
async function openRaw(index) {
  const words = rawWords, tabs = TABS.memoryTabs.filter(([tab]) => RAW_OPENS.includes(tab));
  let row = rawRows[index];
  if (!row) return;
  const popup = popupPrimitive({ name: turnWhen(row.Timestamp), look: "wide", inside: `<section class="information raw-whole"><div class="lead" role="status"></div><div class="raw-text"></div></section>`,
    foot: `${buttonPrimitive({ words: "Copy", drawn: "copy", data: { rawcopy: "" } })}${row.TurnId ? tabs.map(([tab, name, icon]) => buttonPrimitive({ words: name, drawn: icon, title: `Open it on ${name}`, data: { rawopen: tab } })).join("") : ""}` });
  const status = popup.querySelector("[role=status]"), text = popup.querySelector(".raw-text"), copy = popup.querySelector("[data-rawcopy]");
  const draw = () => { text.innerHTML = rawWhole(row).map(([name, whole]) => `<div class="raw-side">${name}</div><div class="raw-piece raw-${name}">${rawMarked(whole.trim(), words)}</div>`).join("") + (row.Remembered ? `<div class="raw-side">Remembered</div><div class="raw-piece">${rawMarked(row.Remembered, words)}</div>` : ""); };
  draw();
  copy.onclick = () => copyWith(copy, rawCopied(row));
  popup.querySelectorAll("[data-rawopen]").forEach(button => button.onclick = () => { popup.close(); openTranscript(row, button.dataset.rawopen); });
  if (!(Number(row.PastedLength) > (row.Pasted || "").length)) return;
  // Only a piece of what was pasted comes with the list, so the whole of it is read as one is opened.
  copy.disabled = true; status.textContent = "Reading all that was pasted";
  try {
    const whole = ((await callTool("get_transcripts", { search: row.TurnId })).rows || [])[0];
    if (!whole) throw new Error("get_transcripts gave no transcript for its id");
    row = { ...row, Pasted: whole.Pasted };
    if (!status.isConnected) return;
    draw(); status.textContent = "";
  } catch (error) { if (status.isConnected) sayFailed(status, "Only a piece of what was pasted is shown, close this and open it again", error); }
  copy.disabled = false;
}

// One transcript on a tab that draws it, by its id, since new ones move its place; Newer and Older go on from where it stood when it was found.
function openTranscript(row, tab) {
  spikeFound = row.TurnId; spikeNewest = false; spikePage = Number(row.Place) || 0; spikeTurn = null;
  $("spikeView").innerHTML = $("spikeTimes").innerHTML = "";
  location.hash = "#memory/" + tab;
}

// A turn drawn as the Memory Rule Set is. flowOf says what is in each box and what leads where, from the turn alone, so drawFlow shows only what happened;
// drawStatistics holds every box as an average turn has it. Both are laid out by layFlow.
const FLOW_BOXES = {
  turn: ["Prompt-Response"], prompt: ["User Prompt"], nodes: ["Nodes"], chunks: ["Chunks"], pack: ["Pack"], response: ["Response"],
  bronzeChunk: ["Bronze Chunk", "Bronze"], silverChunk: ["Silver Chunk", "Silver"], goldChunk: ["Gold Chunk", "Gold"],
  tinNode: ["Tin Node"], bronzeNode: ["Bronze Node", "Bronze"], silverNode: ["Silver Node", "Silver"], goldNode: ["Gold Node", "Gold"]
};
// Statistics stands as the Memory Rule Set does: what somebody said alone at its left with Tin Node beneath, the answer alone at its right, and each metal a column between them.
const FLOWS = Object.fromEntries(Object.entries({
  all: [["", "bronzeChunk", "silverChunk", "goldChunk"], ["prompt", "nodes", "chunks", "pack", "response"], ["tinNode", "bronzeNode", "silverNode", "goldNode"]],
  recall: [["prompt", "nodes", "chunks", "pack", "response"]],
  chunk: [["turn", "bronzeChunk", "silverChunk", "goldChunk"]],
  node: [["turn", "tinNode", "bronzeNode", "silverNode", "goldNode"]]
}).map(([drawing, lanes]) => [drawing, lanes.flatMap((lane, row) => lane.map((box, at) => box && { box, name: FLOW_BOXES[box][0], metal: METALS.find(metal => FLOW_BOXES[box][0].startsWith(metal)), lane: row + 1, at }).filter(box => box))]));
// Two makings can each call a memory M1, so each goes by its making too.
const flowSteps = turn => (turn.steps ? turn.steps.flatMap(step => step.effects) : turn.made && turn.made.steps || []).map(step => step.made && step.memoryId ? { ...step, memoryId: `${step.made}|${step.memoryId}` } : step);
// What each prompt of a tier did stands inside that tier's own box. A prompt can run more than once, so it holds every step of it, a memory's together, in the order they ran;
// one that did not run on this message is listed too, with why.
function flowPrompts(turn) {
  if (turn.steps) return turn.steps;
  const boxes = [];
  flowSteps(turn).forEach(step => { const key = step.key || step.prompt; let box = boxes.find(each => each.tier === step.tier && promptId(each.key) === promptId(key)); if (!box) boxes.push(box = { tier: step.tier, name: promptCalled(step.tier, key) || step.prompt, key: key, place: step.place, calls: [], effects: [] }); box.effects.push(step); });
  const idle = Object.values(flowPromptWords || {}).filter(prompt => !boxes.some(box => box.tier === prompt.tier && promptId(box.key) === promptId(prompt.key)))
    .map(prompt => ({ tier: prompt.tier, name: prompt.name, key: prompt.key, place: prompt.position, calls: [], effects: [], waits: flowIdle(turn, prompt, boxes.filter(box => box.tier === prompt.tier)) }));
  return [...boxes, ...idle].sort((a, b) => a.place - b.place);
}
// Why a prompt did not run on this message, from its row and from what the others of its tier did.
const FLOW_ONLY_REFUSED = "Refused Memories";
function flowIdle(turn, prompt, ran) {
  const made = turn.made || {}, metal = prompt.tier.split(" ")[0], chunks = prompt.tier.endsWith("Chunk");
  if (!prompt.inUse) return prompt.meanwhile ? `off, ${prompt.meanwhile} do this` : "off";
  if (made.unread || made.stepsUnread) return "could not be read, press Refresh";
  if (!ran.length) return (metal === "Bronze" ? [...turn.prompt.chunks, ...turn.response.chunks] : chunks ? made.memories || [] : made.nodes || []).some(each => each.tier === metal) ? "not kept" : flowLate(turn) ? "nothing kept" : "pending";
  return prompt.reads === FLOW_ONLY_REFUSED && !ran.some(step => step.effects.some(effect => effect.outcome === "Refused")) ? "nothing was refused" : "nothing was left for it";
}
// How the boxes of the high level lead to one another, as the Memory Rule Set draws them.
const FLOW_WAYS = [["prompt", "nodes"], ["prompt", "tinNode"], ["tinNode", "nodes"], ["tinNode", "bronzeNode"], ["nodes", "chunks"], ["chunks", "pack"], ["pack", "response"], ["response", "bronzeChunk"], ["response", "bronzeNode"], ["prompt", "bronzeChunk"], ["bronzeChunk", "silverChunk"], ["silverChunk", "goldChunk"], ["nodes", "bronzeNode"], ["bronzeNode", "silverNode"], ["silverNode", "goldNode"]];
// The boxes whose things are a word or two, drawn as lines of text are instead of one beneath another.
const FLOW_WORDS = new Set(["tinNode", "bronzeNode", "silverNode", "goldNode"]);
const FLOW_NO_FIXES = "no corrections required";
const FLOW_EMPTY = { nodes: "No nouns or locations found", chunks: "No memory was found", pack: "Nothing was packed", bronzeNode: "None" };

// Memories go by their words here, since a pulled one is kept without its key and cut at two hundred letters.
const flowKey = words => String(words).trim().toLowerCase().replace(/…$/, "").slice(0, 180).trim();

// A place keeps its capitals in a turn and has none as a node, so a word is told by its letters alone.
const flowWord = word => String(word).toLowerCase();

const flowDown = why => `turned down by Silver${why ? `: ${why}` : ""}`;
function flowOf(turn) {
  const boxes = Object.fromEntries(Object.keys(FLOW_BOXES).map(box => [box, []])), links = [], known = new Set();
  const add = (box, id, thing) => { const at = `${box}:${id}`; if (!known.has(at)) { known.add(at); boxes[box].push({ id: at, ...thing }); } return at; };
  // One inside a box is followed and never drawn, since the two stand on one row.
  const link = (from, to, quiet, inside) => { if (known.has(from) && known.has(to) && !links.some(each => each.from === from && each.to === to)) links.push({ from, to, quiet, inside }); };
  known.add("prompt:whole"); known.add("response:whole");
  // What a try made is kept nowhere, so only what it recalled can be turned down.
  const madeHere = tier => turn.steps ? {} : { memory: tier };

  // What Tin Node named, as it was typed, since a turn keeps its names in small letters; where it stood in, the prompt's own memories were found by these and not by the words a dictionary knows.
  const tin = turn.tin, asTyped = name => (new RegExp(`(?<![\\p{L}\\p{N}])${name.replace(/[.*+?^${}()|[\]\\]/g, "\\$&")}(?![\\p{L}\\p{N}])`, "iu").exec(turn.prompt.text) || [name])[0], named = tin && !tin.why ? tin.names.map(asTyped) : null;
  const words = [...new Map([...turn.prompt.entities.map(entity => entity.entity), ...(named || [])].map(word => [flowWord(word), word])).values()];
  (named || []).forEach(name => { known.add(`prompt:${flowWord(name)}`); link(`prompt:${flowWord(name)}`, add("tinNode", flowWord(name), { words: name })); });
  // What Silver turned down of Bronze, and why: a word by the verdict on it, a line by the row kept of it while its words are the ones that were read.
  const downWords = new Map(((turn.made || {}).steps || []).filter(step => step.tier === "Silver Node").flatMap(step => step.words || []).filter(word => word.outcome === "No Thing").map(word => [flowWord(word.word), flowDown(word.why)]));
  const downLine = chunk => { const row = ((turn.made || {}).turnedDown || []).find(each => each.key === chunk.key && each.chunk === String(chunk.chunk).trim()); return row ? flowDown(row.why) : ""; };
  turn.prompt.entities.forEach(entity => {
    const word = flowWord(entity.entity);
    known.add(`prompt:${word}`);
    // One Tin Node named too is reached through it.
    link(`${known.has(`tinNode:${word}`) ? "tinNode" : "prompt"}:${word}`, add("bronzeNode", `prompt|${word}`, { words: entity.entity, side: "Prompt", struck: downWords.get(word) || "" }));
  });
  turn.response.entities.forEach(entity => link("response:whole", add("bronzeNode", `response|${flowWord(entity.entity)}`, { words: entity.entity, side: "Response" })));

  // Bronze by its key, then each Silver and Gold by what it was made from: Gold from the Silver that shares its Bronze, and from the Bronze itself where none does.
  const bronze = {};
  for (const [side, name] of [["prompt", "Prompt"], ["response", "Response"]])
    turn[side].chunks.filter(chunk => chunk.tier === "Bronze").forEach(chunk => {
      const id = add("bronzeChunk", `${side}|${chunk.chunk}`, { words: chunk.chunk, badge: chunk.kind, side: name, out: chunk.kind === "figurative", struck: downLine(chunk), bronzeKey: chunk.key, ...madeHere("Bronze") });
      if (chunk.key) bronze[chunk.key] = id;
      link(`${side}:whole`, id);
      // A statement is made from the whole of what was said, so a word's own way to those that hold it is drawn once the word is pointed at.
      if (side === "prompt") words.filter(word => flowText(chunk.chunk, [word], "").includes("flow-word")).forEach(word => link(`prompt:${flowWord(word)}`, id, true));
    });
  const made = turn.made || { memories: [...turn.prompt.chunks, ...turn.response.chunks].filter(chunk => chunk.tier !== "Bronze").map(chunk => ({ ...chunk, from: [] })), nodes: [] };
  const silver = made.memories.filter(memory => memory.tier === "Silver"), gold = made.memories.filter(memory => memory.tier === "Gold");
  silver.forEach(memory => { const id = add("silverChunk", memory.chunk, { words: memory.chunk, badge: memory.kind, ...madeHere("Silver") }); memory.from.forEach(key => link(bronze[key], id)); });
  gold.forEach(memory => {
    const id = add("goldChunk", memory.chunk, { words: memory.chunk, badge: memory.kind, ...madeHere("Gold") }), through = silver.filter(each => each.from.some(key => memory.from.includes(key)));
    if (through.length) through.forEach(each => link(`silverChunk:${each.chunk}`, id)); else memory.from.forEach(key => link(bronze[key], id));
  });
  made.nodes.filter(node => node.tier === "Silver").forEach(node => { const id = add("silverNode", node.id, { words: node.node, badge: node.type, forms: node.from }); node.from.forEach(form => link(`bronzeNode:prompt|${flowWord(form)}`, id)); });
  made.nodes.filter(node => node.tier === "Gold").forEach(node => { const id = add("goldNode", node.id, { words: node.node, badge: node.type, forms: made.nodes.filter(each => node.from.includes(each.id)).flatMap(each => [each.node, ...each.from]) }); node.from.forEach(from => link(`silverNode:${from}`, id)); });

  // One left out is kept cut short, so its words and tier are taken from where it was pulled.
  const path = turn.path, pulled = path.pulled.flatMap(pull => pull.chunks);
  const whole = memory => { const key = flowKey(memory.text), same = pulled.find(chunk => flowKey(chunk.words) === key && (!memory.tier || chunk.tier === memory.tier)) || (/…$/.test(memory.text) ? pulled.find(chunk => flowKey(chunk.words).startsWith(key) && (!memory.tier || chunk.tier === memory.tier)) : null);
    return { words: same ? same.words : memory.text, tier: memory.tier || (same && same.tier) || "", score: memory.score, why: memory.why }; };
  // The parts of the prompt, each what its memories stand under; a prompt that says one thing is one part.
  const split = turn.packed.promptChunks, parts = split.length ? split.map(chunk => chunk.text) : [turn.prompt.text], lines = flowLinesDrawn(turn.packed);
  const found = memory => { for (const [at, chunk] of split.entries()) { const same = chunk.memories.find(each => flowKey(each.chunk) === flowKey(memory.words)); if (same) return { part: at + 1, scores: same.scores || [] }; } return { part: split.length ? 0 : 1, scores: [] }; };
  // The line a part's memories had to reach; a prompt in one part keeps its own under 0.
  const lineOf = part => lines[split.length ? part : 0] || lines.least;
  const packed = turn.packed.memories.map((memory, at) => ({ ...memory, number: Number((/^#(\d+)/.exec(memory.tip || "") || [])[1]) || at + 1 })).filter(memory => memory.kind !== "conversation")
    .map(memory => ({ words: memory.chunk, badge: memory.kind, number: memory.number, tier: memory.why && memory.why.tier, score: memory.why ? memory.why.share : null })).map(memory => ({ ...memory, ...found(memory) }));
  const dropped = turn.packed.notPacked.map(whole).map(memory => ({ ...memory, part: split.length ? Number((/Prompt Chunk (\d+)/.exec(memory.why || "") || [])[1]) || 0 : 1, dropped: flowWhy(memory.why) }));
  const memoryAt = (box, memory) => `${box}:${memory.tier || ""}|${flowKey(memory.words)}`, addMemory = (box, memory, thing) => add(box, memoryAt(box, memory).slice(box.length + 1), { words: memory.words, part: memory.part, memory: memory.tier || "Any", ...thing });

  // Each word once, in the order said, and each node once with every word that landed on it, the closest first and the purer first where two are as close.
  const closest = new Map(), kinds = new Map((named ? named.map(name => ({ entity: name })) : turn.prompt.entities).map(entity => [flowWord(entity.entity), entity])), purest = ["Gold", "Silver", "Bronze"];
  const said = new Map([...path.matched.map(word => [flowWord(word.word), word.word]), ...kinds].map(([word, is]) => [word, is.entity || is]));
  said.forEach((is, word) => { const entity = kinds.get(word); link(`prompt:${word}`, add("nodes", `said|${word}`, { words: is, badge: entity && entity.kind, word })); });
  path.matched.forEach(word => word.nodes.forEach(node => { const at = `${node.tier}|${node.node}`, score = Number(node.score) || 0, held = closest.get(at) || { ...node, score, matches: [] }; held.score = Math.max(held.score, score); held.matches.push({ word: flowWord(word.word), score }); closest.set(at, held); }));
  [...closest].sort(([, a], [, b]) => b.score - a.score || purest.indexOf(a.tier) - purest.indexOf(b.tier)).forEach(([at, node]) => add("nodes", at, { words: node.node, badge: node.type, score: node.score, line: path.line, tier: node.tier, matches: node.matches, behind: node.behind || [], silver: node.silver || [] }));
  path.matched.forEach(word => word.nodes.forEach(node => link(`nodes:said|${flowWord(word.word)}`, `nodes:${node.tier}|${node.node}`, false, true)));

  // Every memory scored, closest first, and a line to each from every node that led to it; without nodes the whole prompt is what finds them.
  [...packed, ...dropped].sort((a, b) => (b.score || 0) - (a.score || 0)).forEach(memory => { const id = addMemory("chunks", memory, { score: memory.score, line: lineOf(memory.part), tier: memory.tier, dropped: memory.dropped || "" }); if (path.state) link("prompt:whole", id); });
  path.pulled.forEach(pull => pull.chunks.forEach(chunk => link(`nodes:${pull.tier}|${pull.node}`, memoryAt("chunks", chunk))));

  // One that two parts came close to is packed once, and says the other.
  const also = memory => memory.scores.map((score, at) => ({ part: at + 1, score: Number(score) })).filter(({ part, score }) => part !== memory.part && score > 0 && score >= lineOf(part)).map(({ part }) => parts[part - 1]).filter(text => text);
  packed.forEach(memory => { const id = addMemory("pack", memory, { badge: memory.badge, number: memory.number, role: "chunk", also: also(memory) }); link(memoryAt("chunks", memory), id); link(id, "response:whole"); });
  turn.packed.memories.filter(memory => memory.kind === "conversation").forEach(memory => link(add("pack", `turn|${memory.chunk}`, { words: memory.chunk, role: "conversation", group: "Past Conversations" }), "response:whole"));
  turn.packed.instructions.forEach((text, index) => add("pack", `instruction|${index}`, { words: text, badge: (turn.packed.instructionsFor[index] === "me" ? queueMe() : turn.packed.instructionsFor[index]) || "instruction", role: "instruction", group: "Instructions" }));

  // A part of the prompt stands for its own words, the nodes they landed on and what was found and packed for it, and for nothing another part alone found.
  const wholes = new Map(split.map((chunk, at) => {
    const own = (named || words).filter(word => flowText(chunk.text, [word], "").includes("flow-word")).map(flowWord), ids = new Set(own.flatMap(word => [`prompt:${word}`, `nodes:said|${word}`]));
    links.filter(each => each.inside && ids.has(each.from)).forEach(each => ids.add(each.to));
    boxes.pack.filter(thing => thing.part === at + 1 || (thing.also || []).includes(chunk.text)).forEach(thing => { ids.add(thing.id); ids.add(thing.id.replace("pack:", "chunks:")); });
    // A dropped one that was kept without its part goes by the nodes that led to it.
    boxes.chunks.filter(thing => thing.part === at + 1 || (!thing.part && links.some(each => each.to === thing.id && ids.has(each.from)))).forEach(thing => ids.add(thing.id));
    return [`prompt:part|${at + 1}`, ids];
  }));

  return { boxes, links, wholes, words, named: named || words, parts, whole: turn.packed.whole, says: { nodes: path.state, tinNode: flowTin(turn), pack: turn.packed.has ? "" : turn.packed.text, ...turn.says, ...(made.unread ? Object.fromEntries(["silverChunk", "goldChunk", "silverNode", "goldNode"].map(box => [box, "Could not be read, press Refresh"])) : {}) } };
}

// Why Tin Node's box holds no name: it was late or failed, it named nothing, or it was off when this was said.
const flowTin = turn => { const tin = turn.tin; return tin ? tin.why ? `${tin.why}, so the dictionaries' words stood in` : "It named nothing" : turn.packed.has ? "Off when this was said" : "Nothing was asked of it"; };

// Where the threshold stood, by the part of the prompt it was for, 0 for a prompt in one part: the spread's own line where a memory fell under it, and never less than the least.
function flowLinesDrawn(packed) {
  const least = Number((/at least ([\d.]+)/.exec(packed.why || "") || [])[1]) || 0, lines = { least };
  packed.notPacked.forEach(memory => { const line = /(?:Prompt Chunk (\d+)'s )?line of ([\d.]+)/.exec(memory.why || ""); if (line) lines[line[1] || 0] = Math.max(least, Number(line[2])); });
  return lines;
}

// What a part of the prompt is called over what stands under it.
const flowFor = text => `<div class="flow-side">For “${escapeText(flowCut(text, 60))}”</div>`;

// Why a memory stayed out, in words a reader needs no rule to follow.
const flowWhy = why => /^past the (\d+)/.test(why) ? `only the closest ${/\d+/.exec(why)[0]} are kept` : /parent came back/.test(why) ? "the better memory made from it is kept"
  : /^under the ([\d.]+) bar/.test(why) ? `under ${/[\d.]+/.exec(why)[0]}, too far off` : /line of ([\d.]+)/.test(why) ? `under ${/line of ([\d.]+)/.exec(why)[1]}, no closer than most` : why || "not said";

// The words of a text a parse took from it, each marked where it stands, the longest first so a name is one thing and not its parts.
function flowText(text, words, box) {
  const said = [...words].sort((a, b) => b.length - a.length).map(word => word.replace(/[.*+?^${}()|[\]\\]/g, "\\$&"));
  if (!said.length) return escapeText(text);
  return text.split(new RegExp(`(?<![\\p{L}\\p{N}])(${said.join("|")})(?![\\p{L}\\p{N}])`, "giu")).map((part, index) => index % 2
    ? `<span class="flow-word" tabindex="0" role="button" data-thing="${escapeText(`${box}:${flowWord(part)}`)}">${escapeText(part)}</span>` : escapeText(part)).join("");
}

const flowShare = score => Math.round(Math.min(1, Math.max(0, score)) * 100);
const flowReach = (score, line) => `${score.toFixed(2)} of 1.00${line ? `, with the line to reach at ${line.toFixed(2)}` : ""}`;
const flowScore = (score, line) => typeof score === "number" ? `<span class="flow-score" title="${flowReach(score, line)}"><i style="width:${flowShare(score)}%"></i>${line ? `<b style="left:${flowShare(line)}%"></b>` : ""}</span>${kindBadge(score.toFixed(2))}` : "";
const flowThing = thing => thing.says ? `<div class="flow-says">${escapeText(thing.says)}</div>`
  : `<span class="pill pill-fit tpill kind${thing.role ? " packed-" + thing.role : ""}${thing.out ? " left-out" : ""}${thing.struck || thing.dropped ? " struck" : ""}" tabindex="0" role="button" data-thing="${escapeText(thing.id)}">${thing.number ? kindBadge(`#${thing.number}`) : ""}${thing.struck ? `<span class="flow-worded"><span class="words">${escapeText(thing.words)}</span><span class="flow-why">${escapeText(thing.struck)}</span></span>` : `<span class="words">${escapeText(thing.words)}</span>`}${kindBadge(thing.badge)}${flowScore(thing.score, thing.line)}${tierBadge(thing.tier)}</span>${(thing.also || []).map(text => `<div class="flow-says">also for “${escapeText(flowCut(text, 40))}”</div>`).join("")}`;

const flowCut = (text, most) => { const line = text.replace(/\s+/g, " ").trim(); return line.length > most ? line.slice(0, most).replace(/[\s.]+$/, "") + "…" : line; };

// What one prompt gave: what it did to each memory or word where that is known, else its memories as pills and anything else as named lines, and what it cost.
const flowStep = step => ((step.effects || []).length ? step.calls.filter(one => one.error).map(one => `<div class="flow-says">${escapeText(`Did not answer: ${one.error}`)}</div>`).join("") + flowEffects(step.effects) : step.calls.map(one => (one.error ? `<div class="flow-says">${escapeText(`Did not answer: ${one.error}`)}</div>` : "") + one.chunks.map(chunk => flowPlain(chunk.words, chunk.kind)).join("")
  + (one.rest ? `<div class="flow-text">${escapeText(plainReply(one.rest))}</div>` : "")).join("") || `<div class="flow-says">${escapeText(step.waits)}</div>`) + (step.calls.length ? `<div class="flow-says">${escapeText(tryPaid(step.calls))}</div>` : "");
const FLOW_RESULTS = { Added: "Worth remembering, so it goes on to be written", Written: "These are the memory's words now", Rewritten: "These are the memory's words now, in place of the old", Changed: "What it is about or its kind was put right", Refused: "Turned down: it goes to be written again, and is not kept unless that puts it right",
  Dropped: "Left out, it goes no further", Unread: "The reply could not be read, so it changed nothing", "Found Nothing": "Nothing worth remembering", "No Thing": "Not a node, since it names no thing", Joined: "One node in place of these", Unsure: "Not sure they are one thing, so they were left apart", Renamed: "What the thing is called now" };
// What it changed, turned down or took out, each with its words before and after and why; what it let pass is only counted, since nothing came of it.
function flowEffects(effects) {
  const memories = effects.filter(effect => !effect.words), words = effects.flatMap(effect => effect.words || []), passed = memories.filter(effect => effect.outcome === "Passed").length, whole = words.filter(word => word.outcome === "Passed");
  // What it was handed, what it answered, and what came of that in plain words.
  const said = (name, text, look) => text ? `<div class="flow-side">${name}</div><div class="flow-text ${look || ""}">${escapeText(text)}</div>` : "";
  const effect = (outcome, says, was, why, given) => `<div class="flow-effect" data-outcome="${escapeText(outcome)}">${said("Given", was || given, "given")}${said("Response", [says, why].filter(Boolean).join("\n"))}${said("Result", FLOW_RESULTS[outcome] || outcome, "result")}</div>`;
  const order = [...new Set(memories.map(each => each.memoryId))], cut = memories.filter(each => each.tier === "Bronze Chunk" && each.outcome === "Added").length;
  // What Bronze cut out of what was said is listed whole under what it produced, so here it is only counted.
  return (cut ? `<div class="flow-says">${cut.toLocaleString()} made</div>` : "") + order.flatMap(id => memories.filter(each => each.memoryId === id && each.outcome !== "Passed" && !(cut && each.outcome === "Added"))).map(each => effect(each.outcome, each.before && each.before === each.after ? "" : each.after || (each.before ? "" : each.about), each.before, each.why, each.before || !each.after ? "" : each.about)).join("")
    + (passed ? `<div class="flow-says">${passed.toLocaleString()} found right and passed on as ${passed === 1 ? "it was" : "they were"}</div>` : "")
    + words.filter(word => word.outcome === "No Thing" || word.outcome === "Unread").map(word => effect(word.outcome, "", word.word, word.why)).join("")
    + effects.filter(effect => effect.words && effect.why).map(effect => `<div class="flow-says">${escapeText(effect.why)}</div>`).join("")
    + words.filter(word => word.outcome === "Joined").map(word => effect("Joined", word.type ? `${word.word} (${word.type})` : word.word, word.from.join(", "), "")).join("")
    + words.filter(word => word.outcome === "Changed").map(word => effect("Renamed", word.word, word.from.join(", "), "")).join("") + words.filter(word => word.outcome === "Unsure").map(word => effect("Unsure", "", word.word, word.why)).join("")
    + (words.some(word => word.outcome === "Thing") ? `<div class="flow-side">Thing</div><div class="flow-text">${escapeText(words.filter(word => word.outcome === "Thing").map(word => word.word).join(", "))}</div>` : "")
    + (whole.length ? `<div class="flow-side">Kept as it was</div><div class="flow-text">${escapeText(whole.map(word => word.type ? `${word.word} (${word.type})` : word.word).join(", "))}</div>` : "");
}
const flowPlain = (words, kind) => `<span class="pill pill-fit tpill kind"><span class="words">${escapeText(words)}</span>${kindBadge(kind)}</span>`;

// What each box's time is the sum of, by the names a turn keeps them by, and what the i of a box with two of them calls each.
const FLOW_TIMES = { ...Object.fromEntries(Object.keys(FLOW_BOXES).filter(box => box !== "turn").map(box => [box, [box]])), prompt: ["embed"], nodes: ["words", "match"], chunks: ["query"] };
const FLOW_PARTS = { words: "Parse Words", match: "Match Nodes", query: "Pull and Score, in one read", pack: "Merge and Pack" };
// The blue foot of a box, as the Memory Rule Set draws it, in the words `says` has for its times.
const flowFoot = (box, says) => box === "turn" ? "" : `<div class="flow-foot">${says(FLOW_TIMES[box] || [])}</div>`;
// A turn from before matching was timed by itself has it in the memories' read, so it says where it is counted.
const flowTold = (box, says) => (FLOW_TIMES[box] || []).filter(name => FLOW_PARTS[name]).map(name => { const took = says([name]).replace("average: ", ""); return `${FLOW_PARTS[name]}: ${name === "match" && took === "not timed" ? "counted in Chunks" : took}`; }).join(" | ");
const flowSum = times => { const timed = times.filter(ms => typeof ms === "number"); return timed.length ? timed.reduce((sum, ms) => sum + ms, 0) : null; };
// Gold is made on a schedule and Tin Node can be off, so a turn neither has touched has no time there, and nothing is missing.
const notTimed = names => /^(gold|tin)/.test(names[0] || "") ? "" : "not timed";
const aboutTime = ms => (ms < 10 ? "" : "~") + timeTaken(ms);
const averageTime = (ms, names) => typeof ms === "number" ? `average: ${aboutTime(ms)}` : notTimed(names);
// The averages until something is tried, then the try's own. What was made of one message says that message's own time, its prompts' where they are what took it.
function turnTime(turn, names, own) {
  if (!own && !turn.steps && turn.averages) return averageTime(flowSum(names.map(name => turn.averages[name])), names);
  const ms = flowSum(names.map(name => (turn.times || {})[name]));
  return typeof ms === "number" ? timeTaken(ms) : names.length && turn.steps && !turn.tried ? "not yet" : notTimed(names);
}

let spikeReadAt = 0, spikeFound = "", spikePage = 0, spikeNewest = true, spikeMore = false, spikeFlow = "recall", spikeTurn = null, flowShown = null;
// What is pressed in each drawing of the turn in hand, its name by flowMark, and what was in every other turn looked at this visit, so each is found as it was left.
let flowPresses = { turn: "", of: {} };
const flowPressesKept = new Map();
// Takes off every press of the drawing on the page.
let flowLetGo = () => {};
document.addEventListener("keydown", event => { if (event.key === "Escape" && !$("popup").open && !(event.target.closest && event.target.closest("input, textarea"))) flowLetGo(); });

// User Prompt is in three parts, one after another, in every drawing, since every way through starts from the prompt as the spelling pass left it.
// The words each prompt goes by, read once and again whenever the Prompts page reads them.
let flowPromptWords = null;
// A name as its row's id is made from it, so one kept under the name or under the id is the same prompt.
const promptId = name => (name.toLowerCase().match(/[\p{L}\p{N}]+/gu) || []).join("-");
const keepPromptWords = prompts => { flowPromptWords = Object.fromEntries(prompts.filter(prompt => prompt.tier).map(prompt => [`${prompt.tier}|${promptId(prompt.key || prompt.name)}`, { tier: prompt.tier, key: prompt.key || prompt.name, name: prompt.name, words: prompt.words, version: prompt.saved && prompt.saved.version, inUse: prompt.inUse !== false, position: prompt.position, reads: prompt.reads, meanwhile: prompt.meanwhile }])); };
// What a step was kept under is the name its prompt was first given; this is what the prompt is called now.
const promptCalled = (tier, key) => { const now = flowPromptWords && flowPromptWords[`${tier}|${promptId(key)}`]; return now && now.name; };
async function readPromptWords() {
  if (flowPromptWords) return;
  try { keepPromptWords((await callTool("get_prompts", {})).prompts || []); } catch (error) { return; } // a person who may not read them sees the names and what they did
  if (spikeTurn) { const view = $("spikeView"), left = view.scrollLeft; drawFlow({ ...spikeTurn, redrawn: true }, view, spikeFlow); view.scrollLeft = left; }
}
// How long a prompt was at work, from calls or the steps they left: those asked side by side are one stretch, and the steps of one answer one call. Null where none was timed.
function flowTook(asked) {
  const timed = asked.filter(one => one.askedAt).map(one => [Date.parse(one.askedAt), one.milliseconds]).sort((a, b) => a[0] - b[0]);
  let took = 0, until = 0;
  timed.forEach(([from, ms]) => { took += Math.max(0, from + ms - Math.max(from, until)); until = Math.max(until, from + ms); });
  return timed.length ? took : null;
}
// What came of a prompt on this message, each outcome counted, so that no step kept for it goes missing; for a try not told step by step, what it answered.
const FLOW_TURNED_DOWN = ["Refused", "Dropped", "No Thing"];
function flowCame(step) {
  const outcomes = step.effects.flatMap(effect => (effect.words || []).length ? effect.words.map(word => word.outcome) : [effect.outcome]), kinds = [...new Set(outcomes)];
  if (!kinds.length) return !step.calls.length ? step.waits : step.calls.some(one => one.error) ? "did not answer" : `${step.calls.reduce((sum, one) => sum + one.chunks.length, 0) || "nothing"} made`;
  return [...kinds.filter(kind => !FLOW_TURNED_DOWN.includes(kind)), ...kinds.filter(kind => FLOW_TURNED_DOWN.includes(kind))].map(kind => { const count = outcomes.filter(each => each === kind).length;
    return kind === "Found Nothing" ? "found nothing" : `${count.toLocaleString()} ${kind === "Thing" && count > 1 ? "things" : kind.toLowerCase()}`; }).join(", ");
}
// The first few it turned down, each with why, told before it is pressed since they are what is looked for.
const FLOW_TOLD = 3;
function flowTurnedDown(step) {
  const down = step.effects.flatMap(effect => effect.words ? effect.words.map(word => ({ ...word, says: word.word })) : [{ ...effect, says: effect.after || effect.before || effect.about }]).filter(each => FLOW_TURNED_DOWN.includes(each.outcome));
  return down.slice(0, FLOW_TOLD).map(each => `<span class="flow-down" title="${escapeText([each.says, each.why].filter(Boolean).join(": "))}">${each.why ? `${escapeText(each.why)}: ` : ""}<s>${escapeText(each.says || "one")}</s></span>`).join("")
    + (down.length > FLOW_TOLD ? `<span class="flow-down">${(down.length - FLOW_TOLD).toLocaleString()} more, press to read</span>` : "");
}
// The prompts of a tier in the order they run, a line each with how long it took and what came of it, all in sight; pressed, one opens to its words and what it did, and the one that was open closes.
let flowPromptOpen = null;
const flowPromptId = step => `${step.tier}|${promptId(step.key || step.name)}`;
// While the page is filtered, `left` is what stays in the box, and each prompt is told by what it did with those alone.
function flowInside(turn, box, left) {
  const steps = flowPrompts(turn).filter(step => step.tier === FLOW_BOXES[box][0]), own = left && flowOwn(turn, FLOW_BOXES[box][0], left), named = left && new Set(left.map(thing => flowKey(thing.words)));
  return steps.map((each, at) => {
    const effects = left ? own(each.effects) : each.effects, calls = !left || effects.length ? each.calls : each.effects.length ? [] : each.calls.map(one => ({ ...one, rest: "", chunks: one.chunks.filter(chunk => named.has(flowKey(chunk.words))) })).filter(one => one.chunks.length), step = { ...each, effects, calls };
    if (left && !effects.length && !calls.length) return "";
    const now = flowPromptWords && flowPromptWords[`${step.tier}|${promptId(step.key || step.name)}`], ran = step.effects.map(effect => effect.version).find(version => version), took = flowTook(step.calls.length ? step.calls : step.effects), idle = !step.effects.length && !step.calls.length;
    const sides = step.tier === "Silver Chunk" && at ? new Set(step.effects.map(effect => effect.memoryId)).size : 0, again = step.effects.some(effect => effect.outcome === "Rewritten") ? steps.slice(2, at).map(each => each.name) : [], id = flowPromptId(step);
    return expandPrimitive(`${at + 1}. ${step.name}: ${took === null ? "" : `${timeTaken(took)}, `}${flowCame(step)}`,
      `<div class="flow-prompt-inside">${sides > 1 ? `<div class="flow-says">${sides.toLocaleString()} memories, side by side</div>` : ""}${now ? `<div class="flow-side">Prompt</div><div class="flow-prompt-words" tabindex="0" role="button" title="Press to read all of it">${escapeText(now.words)}</div>${ran && now.version && ran !== now.version ? `<div class="flow-says">ran on version ${ran}; these are version ${now.version}'s words</div>` : ""}` : ""}${flowStep(step)}${again.length ? `<div class="flow-says">↑ what was rewritten goes through ${escapeText(again.join(" and "))} again</div>` : ""}</div>`,
      { className: `flow-prompt${idle ? " idle" : ""}`, open: flowPromptOpen === id, beneath: flowTurnedDown(step), only: "flow-prompt", id });
  }).join("");
}

// What of a tier's steps some things had a part in: a memory by the one it ended as, a word by any name its node goes by.
function flowOwn(turn, tier, things) {
  const ends = new Map(), forms = new Set(things.flatMap(thing => [thing.words, ...(thing.forms || [])]).map(flowWord));
  flowSteps(turn).filter(step => step.tier === tier && step.memoryId).forEach(step => ends.set(step.memoryId, step.after));
  const ids = new Set(things.map(thing => [...ends].filter(([, words]) => words && flowKey(words) === flowKey(thing.words)).map(([id]) => id).at(-1)).filter(id => id));
  return effects => effects.map(effect => {
    if (!effect.words) return ids.has(effect.memoryId) ? effect : null;
    const words = effect.words.filter(word => [word.word, ...word.from].some(each => forms.has(flowWord(each))));
    return words.length ? { ...effect, words, why: words.length === effect.words.length ? effect.why : "" } : null;
  }).filter(effect => effect);
}
// What each prompt did with one thing, in a line for that prompt's own row, by the row's id; a prompt with nothing to tell has none.
function flowDid(turn, thing) {
  const tier = FLOW_BOXES[thing.id.slice(0, thing.id.indexOf(":"))][0], own = flowOwn(turn, tier, [thing]);
  const line = (outcome, was, is, why) => { const changed = was === is ? "" : [was, was || flowKey(is) !== flowKey(thing.words) ? is : ""].filter(Boolean).join(" → "), says = outcome.toLowerCase() + (why ? `, ${why}` : "") + (changed ? `: ${changed}` : ""); return `<span class="flow-did" title="${escapeText(says)}">${escapeText(says)}</span>`; };
  return new Map(flowPrompts(turn).filter(step => step.tier === tier).map(step => [flowPromptId(step), own(step.effects).flatMap(effect => effect.words ? effect.words.map(word => line(word.outcome, word.from.join(", "), word.from.length ? word.word : "", word.why)) : [line(effect.outcome, effect.before || "", effect.after || "", effect.why)]).join("")]));
}

// Nodes: a row for each match, the closest first: the word as it was said, the node it landed on, and that node's type, score and tier. Words that are forms of the one node share its row,
// one said again on a later row is paler there, and what a better node was made from, struck through since it is matched in their place, is closed until somebody wants it.
function flowNodes(things, state, filtered) {
  const words = new Map(things.filter(thing => thing.word).map(thing => [thing.word, thing]));
  if (state) return `${filtered ? "" : `<div class="flow-says">${escapeText(state)}</div>`}${[...words.values()].map(flowThing).join("")}`;
  const rows = things.filter(thing => !thing.word).flatMap(node => {
    const own = new Set([node.words, ...node.behind].map(flowWord)), matches = node.matches.filter(match => words.has(match.word)), forms = matches.filter(match => own.has(match.word)), others = matches.filter(match => !forms.includes(match));
    return [...(forms.length ? [{ score: Math.max(...forms.map(form => form.score)), said: forms }] : []), ...others.map(other => ({ score: other.score, said: [other] }))].map(row => ({ node, score: row.score, said: row.said.map(({ word }) => words.get(word)) }));
  }).map(row => ({ ...row, key: row.said.map(word => word.id).join() }));
  // A word stands once, its matches beside it, the closest first; the word with the closest match of all comes first.
  const best = {}, order = [...words.values()];
  rows.forEach(row => { best[row.key] = Math.max(best[row.key] || 0, row.score); });
  rows.sort((a, b) => best[b.key] - best[a.key] || order.indexOf(a.said[0]) - order.indexOf(b.said[0]) || a.key.localeCompare(b.key) || b.score - a.score);
  const landed = new Set(rows.flatMap(row => row.said)), seen = new Set();
  const say = (said, same) => { const again = said.every(word => seen.has(word)); said.forEach(word => seen.add(word));
    return `<span class="pill pill-fit tpill kind flow-forms${said.length > 1 ? " several" : ""}${again ? " flow-again" : ""}${same ? " flow-same" : ""}" title="${escapeText(said.map(word => word.words).join(", "))}"><span class="words">${said.map(word => `<span tabindex="0" role="button" data-thing="${escapeText(word.id)}">${escapeText(word.words)}</span>`).join(", ")}</span></span><span class="flow-toward${same ? " flow-same" : ""}" aria-hidden="true">»</span>`; };
  const behind = (word, tier = "Bronze") => `<span class="pill pill-fit tpill kind struck" title="Left to the better node made from it"><span class="words">${escapeText(word)}</span>${tierBadge(tier)}</span>`;
  const row = ({ node, score, said, key }, at) => {
    const kinds = new Set(said.map(word => word.badge).filter(kind => kind)), named = new Set(node.silver.flatMap(silver => silver.behind));
    // A Silver of a Gold one stands before its own Bronze, and a Bronze word none of them names stands last.
    const from = [...node.silver.flatMap(silver => [behind(silver.word, "Silver"), ...silver.behind.map(word => behind(word))]), ...node.behind.filter(word => !named.has(word)).map(word => behind(word))];
    return `<div class="flow-match">${say(said, at > 0 && rows[at - 1].key === key)}<span class="pill tpill kind flow-landed" tabindex="0" role="button" data-thing="${escapeText(node.id)}"><span class="words">${escapeText(node.words)}</span><span>${kindBadge(kinds.size > 1 ? "various" : node.badge || [...kinds][0])}</span><span title="${flowReach(score, node.line)}">${kindBadge(score.toFixed(2))}</span><span>${tierBadge(node.tier)}</span></span>`
      + (from.length ? `${expandPrimitive("", "")}<div class="flow-behind">${from.join("")}</div>` : "") + `</div>`;
  };
  return `<div class="flow-matches">${rows.map(row).join("")}${[...words.values()].filter(word => !landed.has(word)).map(word => `<div class="flow-match">${say([word])}<span class="flow-says flow-nowhere">matched nothing</span></div>`).join("")}</div>`;
}
// The rows that fit stand open, and the rest under one line that says how many, so the closest are read without scrolling, with room kept for what is pressed to stand over the boxes.
function fitMatches(drawn) {
  const list = drawn.querySelector("[data-box=nodes] .flow-list"), matches = list && list.querySelector(":scope > .flow-matches"), rows = matches ? [...matches.children] : [];
  if (!rows.length || list.scrollHeight <= list.clientHeight) return;
  const box = list.getBoundingClientRect(), line = rows[0].getBoundingClientRect().height, fit = Math.max(1, rows.filter(row => row.getBoundingClientRect().bottom < box.bottom - 2 * line).length), rest = rows.slice(fit);
  if (!rest.length) return;
  matches.insertAdjacentHTML("afterend", expandPrimitive(`More Matches: ${rest.length}`, `<div class="flow-matches"></div>`, { className: "flow-dropped" }));
  matches.nextElementSibling.querySelector(".flow-matches").append(...rest);
  rest[0].querySelectorAll(".flow-same").forEach(each => each.classList.remove("flow-same"));
}
// Chunks: under each part of the prompt what it kept, then what it dropped, closed until somebody wants it, each reason once over those that share it.
function flowDropped(things, of) {
  return things.length ? expandPrimitive(`Dropped Items: ${things.length}${of ? ` of ${of}` : ""}`, [...new Set(things.map(thing => thing.dropped))].map(why => `<div class="flow-part"><div class="flow-says">${escapeText(why.charAt(0).toUpperCase() + why.slice(1))}</div>${things.filter(thing => thing.dropped === why).map(flowThing).join("")}</div>`).join(""), { className: "flow-dropped" }) : "";
}
// While the page is filtered, `all` is what the box holds without it.
function flowMemories(things, parts, all) {
  const dropped = at => flowDropped(things.filter(thing => (thing.part || 0) === at && thing.dropped), all && all.filter(thing => (thing.part || 0) === at && thing.dropped).length);
  return parts.map((text, at) => { const own = things.filter(thing => thing.part === at + 1), kept = own.filter(thing => !thing.dropped);
    return all && !own.length ? "" : `<div class="flow-part">${flowFor(text)}${kept.map(flowThing).join("") || (all ? "" : `<div class="flow-says">none came close enough</div>`)}${dropped(at + 1)}</div>`; }).join("")
    // A turn kept before a dropped memory said which part it was for.
    + things.filter(thing => !thing.part && !thing.dropped).map(flowThing).join("") + dropped(0);
}
// Pack: what was handed over, as it was: the memories under the part each answers, past conversations, the instructions, the same every time and so closed, and the whole text a press away.
function flowPacked(things, parts, whole, filtered) {
  const memories = things.filter(thing => !thing.group), grouped = name => things.filter(thing => thing.group === name), past = grouped("Past Conversations"), told = grouped("Instructions"), pills = own => own.map(flowThing).join("");
  return (whole ? buttonPrimitive({ words: "Read It Whole", title: "The Packed Prompt word for word", data: { whole: "" } }) : "")
    + (memories.length || filtered ? "" : `<div class="flow-says">no memory was packed</div>`) + memories.filter(thing => !thing.part).map(flowThing).join("")
    + parts.map((text, at) => { const own = memories.filter(thing => thing.part === at + 1); return own.length ? `<div class="flow-part">${flowFor(text)}${own.map(flowThing).join("")}</div>` : ""; }).join("")
    + (past.length ? `<div class="flow-part"><div class="flow-side">Past Conversations</div>${pills(past)}</div>` : "") + (told.length ? expandPrimitive(`Instructions: ${told.length}`, `<div class="flow-part">${pills(told)}</div>`, { className: "flow-dropped" }) : "");
}
const openPacked = whole => popupPrimitive({ name: "Packed Prompt", look: "wide", inside: `<div class="raw-piece packed-whole">${escapeText(whole)}</div>` });

// What somebody said, in a pill as a chunk of it is; its words come escaped.
const flowSaid = words => `<span class="pill pill-fit tpill kind said"><span class="words flow-text">${words}</span></span>`;
const flowRun = (ran, made, produced, noun = "Chunk") => ran ? boxPart("Prompts", ran, { look: "flow-run" }) + boxPart(`Produced ${produced || noun}`, made, { look: "flow-made" }) : produced ? boxPart(`Produced ${produced}`, made, { look: "flow-made" }) : made;
// Where there is nothing to show, a dashed box says so, so what has something and what has nothing stand alike.
const emptyPrimitive = (words = "not applicable") => `<div class="empty-box">${escapeText(words)}</div>`;
// The Box Primitive: a box of any drawing, its name, what it holds, its foot and its i; and a part of one, whose name is a level down.
const boxPrimitive = ({ name, inside, foot = "", information = "", look = "", own = "" }) => `<section class="flow-box ${look}" aria-label="${escapeText(name)}"${own}><div class="flow-name">${escapeText(name)}</div><div class="flow-list">${inside}</div>${foot}${information}</section>`;
const boxPart = (name, inside, { look = "flow-half", thing = "" } = {}) => `<div class="${look}"><div class="flow-half-name"${thing ? ` tabindex="0" role="button" data-thing="${escapeText(thing)}"` : ""}>${escapeText(name)}</div>${inside}</div>`;
// What is not made yet says about when it comes: Silver follows a turn by a few minutes, and Gold is looked for every five. Once that is past and there is none, there was nothing to keep.
const FLOW_SOON = 20 * 60000, FLOW_CLOCK = 5 * 60000;
const flowLate = (turn, now = Date.now()) => now - Date.parse(turn.timestamp) > FLOW_SOON;
function flowPending(turn, now = Date.now()) {
  const said = Date.parse(turn.timestamp);
  return emptyPrimitive(flowLate(turn, now) ? undefined : `pending: about ${formatClock(Math.ceil(Math.max(now, said + FLOW_CLOCK) / FLOW_CLOCK) * FLOW_CLOCK).replace(/:\d\d /, " ")}`);
}
const flowParts = (typed, spelled, split) => `<div class="flow-half">${typed}</div>` + boxPart("Spelling Correction", spelled) + boxPart("Split", split);

let flowRejectedOpen = false;
const producedName = (box, things) => !things.some(thing => !thing.says) ? "" : FLOW_BOXES[box][0].split(" ")[1] + (things.filter(thing => !thing.dropped && !thing.struck && !thing.says).length > 1 ? "s" : "");
function drawFlow(turn, view, drawing) {
  if (!turn) { view.innerHTML = `<div class="note">No transcripts recorded.</div>`; flowShown = null; return; }
  const flow = flowOf(turn), shown = new Set(FLOWS[drawing].map(({ box }) => box)), boxOf = id => id.slice(0, id.indexOf(":")), corrected = turn.prompt.corrected, fixes = corrected ? corrected.fixes : [];
  // Chunks and nodes are made once the answer is given, of what was said on both sides, so there the two are one box and how the answer came about is left out.
  if (shown.has("turn")) flow.links.forEach(each => { each.from = each.from.replace(/^prompt:whole$/, "turn:Prompt").replace(/^response:whole$/, "turn:Response").replace(/^prompt:/, "turn:"); });
  flow.links = flow.links.filter(({ from, to }) => shown.has(boxOf(from)) && shown.has(boxOf(to)));
  flow.off = turn.tin ? [] : ["tinNode"];
  // The words are all that leads from the prompt to its nodes, so its name stands for every one of them.
  if (drawing === "node") flow.wholes.set("turn:Prompt", flowLeads(flow, flow.words.map(word => `turn:${flowWord(word)}`)).lit);
  flow.turn = flowMark(turn.timestamp + turn.prompt.text);
  const texts = {
    turn: ["Prompt", "Response"].map((side, at) => boxPart(side, flowSaid(at ? escapeText(turn.response.text) : flowText(turn.prompt.text, flow.words, "turn")), { thing: `turn:${side}` })).join(""),
    // What was typed above and what the spelling pass made of it below. What the parse read is what is marked, so a line leaves from the words as they were read.
    prompt: flowParts(flowSaid(fixes.length ? escapeText(turn.prompt.text) : flowText(turn.prompt.text, flow.named, "prompt")),
      fixes.length ? fixes.map(fix => { const [was, is] = fix.split(" → "); return `<div class="flow-fix"><s>${escapeText(was)}</s> → <b>${buttonPrimitive({ words: is || "", quiet: true, title: "Press to keep it as you typed it from now on", data: { typed: was } })}</b></div>`; }).join("") + `<div class="flow-side">Read as</div>${flowSaid(corrected.parts.map(part => part.changed ? `<b class="flow-fixed">${flowText(part.text, flow.named, "prompt")}</b>` : flowText(part.text, flow.named, "prompt")).join(""))}`
        : emptyPrimitive(corrected && corrected.state && corrected.state !== "no changes" ? corrected.state : FLOW_NO_FIXES),
      // The parent prompt's children, each on its own; a prompt that says one thing was not split.
      turn.packed.promptChunks.map((chunk, at) => `<span class="pill pill-fit tpill kind said" tabindex="0" role="button" data-thing="prompt:part|${at + 1}"><span class="words">${flowText(chunk.text, flow.named, "prompt")}</span>${kindBadge(`child ${at + 1}`)}</span>`).join("") || emptyPrimitive()),
    response: `<div class="flow-text">${escapeText(turn.response.text)}</div>` };
  const listed = (box, left) => {
    const things = left || flow.boxes[box];
    // Naming the things is the first half of Nodes, so what Tin Node did stands at its head.
    if (box === "nodes" && turn.tin) return `<div class="flow-side">Tin Node${typeof (turn.times || {}).tinNode === "number" ? `: ${timeTaken(turn.times.tinNode)}` : ""}</div>${turn.tin.why || !turn.tin.names.length ? `<div class="flow-says">${escapeText(flow.says.tinNode)}</div>` : ""}${flowNodes(things, flow.says.nodes, !!left)}`;
    if (!things.length) return flow.says[box] || FLOW_EMPTY[box] ? emptyPrimitive(flow.says[box] || FLOW_EMPTY[box]) : flowPending(turn);
    if (box === "nodes") return flowNodes(things, flow.says.nodes, !!left);
    if (box === "chunks") return flowMemories(things, flow.parts, left && flow.boxes[box]);
    if (box === "pack") return flowPacked(things, flow.parts, flow.whole, !!left);
    const each = some => some.map((thing, index) => { const heading = thing.side, last = index && some[index - 1].side; return (heading && heading !== last ? `<div class="flow-side">${escapeText(heading)}</div>` : "") + flowThing(thing); }).join("");
    // What the next tier turned down is put by under one line, open where something in it is pressed.
    const rejected = things.filter(thing => thing.struck), open = flowRejectedOpen || rejected.some(thing => flow.filter && flow.filter.pressed.includes(thing.id));
    return each(things.filter(thing => !thing.struck)) + (rejected.length ? expandPrimitive(`Rejected: ${rejected.length.toLocaleString()}`, `<div class="flow-part">${each(rejected)}</div>`, { className: "flow-dropped flow-rejected", open }) : "")
      + (box === "bronzeChunk" && things.some(thing => thing.out) ? `<div class="flow-says">Dashed: not meant word for word, so it goes no further</div>` : "")
      + (box === "bronzeNode" && things.some(thing => thing.side === "Response") ? `<div class="flow-says flow-side">Only your words go on to Silver; the response's stay here, where a search finds them</div>` : "");
  };
  flow.did = id => { const box = boxOf(id), thing = FLOW_BOXES[box][1] && flow.boxes[box].find(each => each.id === id); return thing ? flowDid(turn, thing) : new Map(); };
  if (!turn.redrawn) flowPromptOpen = null;
  layFlow(view, drawing, flow, (box, left) => texts[box] || (left && !left.length ? emptyPrimitive() : FLOW_BOXES[box][1] ? flowRun(flowInside(turn, box, left), listed(box, left), producedName(box, left || flow.boxes[box]), FLOW_BOXES[box][0].split(" ")[1]) : listed(box, left)),
    names => turnTime(turn, names, shown.has("turn")), turn.redrawn);
}

// The memories turned down on this page, by their words, each with the press it went down by: one press takes every memory that says the same, and its undo lets them all back.
const memoriesDown = new Map();
// Those let back here: a read begun before that has landed still has them down.
const memoriesLetBack = new Set();
let memoriesDownRead = null;
// The press a memory is down by. The same words said again in a later turn are a line of their own, which that press never took.
function memoryPressOf(thing) {
  const press = memoriesDown.get(flowKey(thing.words));
  return press && press.keys && thing.bronzeKey && !press.keys.has(thing.bronzeKey) ? undefined : press;
}
// What was turned down before this page was opened, or on another screen. What was pressed here stands as it is, since a press takes half a minute to land.
async function readMemoriesDown() {
  const { presses } = await callTool("list_memory_thumbs", {});
  [...memoriesDown].filter(([, press]) => press.read || !press.down).forEach(([words]) => memoriesDown.delete(words));
  (presses || []).filter(held => !held.memories.some(each => memoriesLetBack.has(flowKey(each.memory)))).forEach(held => {
    const press = { words: held.memories[0].memory, tier: "Any", memories: held.memories, keys: new Set(held.memories.flatMap(each => each.keys)), at: held.pressed, down: true, why: held.why, says: "", read: true, asked: Promise.resolve() };
    held.memories.map(each => flowKey(each.memory)).filter(words => !memoriesDown.has(words)).forEach(words => memoriesDown.set(words, press));
  });
  drawMemoryThumbs();
}
// Read once for the page, and again only where it failed, which it answers with.
const readMemoriesDownOnce = () => memoriesDownRead = memoriesDownRead || readMemoriesDown().then(() => null, error => { memoriesDownRead = null; return error; });
function drawMemoryThumbs() {
  document.querySelectorAll(".flow").forEach(drawn => {
    const memories = new Map(Object.values((drawn.flow || {}).boxes || {}).flat().filter(thing => thing.memory).map(thing => [thing.id, thing]));
    drawn.querySelectorAll(".tpill[data-thing]").forEach(pill => {
      const thing = memories.get(pill.dataset.thing);
      if (!thing) return;
      const press = memoryPressOf(thing), down = !!press && press.down, thumb = pill.querySelector("[data-memory-thumb]");
      let beneath = drawn.querySelector(`.memory-down[data-of="${CSS.escape(thing.id)}"]`);
      pill.classList.toggle("turned-down", down);
      if (thumb && down) thumb.remove();
      if (!thumb && !down) pill.insertAdjacentHTML("beforeend", buttonPrimitive({ drawn: "thumbDown", title: "Never use this memory again", data: { "memory-thumb": "" } }));
      if (!press) { if (beneath) beneath.remove(); return; }
      // Changed where it stands, or words being typed in it would be lost when the answer lands.
      if (!beneath) {
        pill.insertAdjacentHTML("afterend", `<div class="memory-down" data-of="${escapeText(thing.id)}">${buttonPrimitive({ words: "Undo", title: "Let it be used again", data: { "memory-undo": "" } })}<input class="filter-control" maxlength="300" placeholder="Why, if you like" aria-label="Why it was turned down"><span class="status" role="status"></span></div>`);
        beneath = pill.nextElementSibling;
        beneath.querySelector("input").value = press.why;
        beneath.querySelector("input").onchange = event => { const now = memoryPressOf(thing); if (now) askMemoryThumb(now, "down", event.target.value.trim()); };
        beneath.querySelector("button").onclick = () => { const now = memoryPressOf(thing); if (now) askMemoryThumb(now, "none"); };
      }
      beneath.querySelector("button").hidden = beneath.querySelector("input").hidden = !down;
      beneath.querySelector("button").disabled = beneath.querySelector("input").disabled = !!press.backing;
      beneath.querySelector(".status").innerHTML = press.says;
    });
  });
  if (!$("opButterflies").hidden) drawButterflies();
}
function pressMemoryThumb(thing) {
  const press = { words: thing.words, tier: thing.memory, memories: [{ tier: thing.memory === "Any" ? "" : thing.memory, memory: thing.words }], at: new Date().toISOString(), down: true, why: "", says: "", asked: Promise.resolve() };
  memoriesDown.set(flowKey(thing.words), press);
  memoriesLetBack.delete(flowKey(thing.words));
  return askMemoryThumb(press, "down", "");
}
// What is asked of one press goes one after another, so an undo never overtakes the thumb or its why.
function askMemoryThumb(press, thumb, why) {
  const back = thumb === "none", failed = back ? "It was not put back, press Undo again" : why ? "Why was not kept, type it again" : "It was not turned down, press the thumb again";
  press.says = back ? "Putting it back" : why ? "Keeping why" : "Turning it down";
  if (!back) press.why = why;
  press.read = false; press.backing = back;
  drawMemoryThumbs();
  return press.asked = press.asked.then(async () => {
    if (!press.down) return;
    try {
      const answer = await callTool("set_memory_thumb", { memory: press.words, thumb: thumb, ...(press.tier === "Any" ? {} : { tier: press.tier }), ...(why ? { why: why } : {}) });
      if (!answer.changed) throw new Error(answer.message);
      if (back) { press.down = false; [...memoriesDown].filter(([, each]) => each === press).forEach(([words]) => { memoriesDown.delete(words); memoriesLetBack.add(words); }); }
      else if (answer.memories.length) { press.memories = answer.memories; answer.memories.forEach(each => { memoriesDown.set(flowKey(each.memory), press); memoriesLetBack.delete(flowKey(each.memory)); }); }
      press.says = why ? "Never used again, and why is kept" : "Never used again";
    } catch (error) {
      press.says = failedWords(failed, error);
      if (!back && !why) press.down = false;
    }
    press.backing = false;
    drawMemoryThumbs();
  });
}

// Butterflies: every memory the person has turned down, a press to a row, with what went down with it and the undo that lets them all back.
let butterfliesSearch = "";
function drawButterflies() {
  const held = [...new Set(memoriesDown.values())].filter(press => press.down), search = butterfliesSearch.toLowerCase();
  const rows = held.filter(press => [press.why, ...press.memories.map(each => each.memory)].some(text => text.toLowerCase().includes(search))).sort((a, b) => Date.parse(b.at) - Date.parse(a.at)).map(press => ({ press, at: press.at }));
  dataTable($("butterfliesTable"), [
    { field: "press", flex: 1, minWidth: 220, autoHeight: true, headerComponent: headerFilter({ title: "Memory", value: () => butterfliesSearch, apply: value => { butterfliesSearch = value; drawButterflies(); } }),
      cellRenderer: cell => { const each = document.createElement("div"); each.className = "butterfly"; each.innerHTML = cell.value.memories.map(memory => kindPill(memory.memory, "", { whole: true, tier: memory.tier })).join("") + (cell.value.why ? `<div class="dim">Why: ${escapeText(cell.value.why)}</div>` : ""); return each; } },
    { field: "at", headerName: "Turned Down", width: 170, flex: 0, filter: false, cellClass: "dim", valueFormatter: cell => stamp(cell.value) },
    { field: "press", headerName: "", width: 90, flex: 0, filter: false, pinned: "right", cellRenderer: cell => { const button = buttonElement({ words: "Undo", title: "Let it be used again, with everything that went down with it" }, () => letButterflyBack(cell.value)); button.disabled = !!cell.value.backing; return button; } }
  ], rows, { pagination: false, defaultColDef: { sortable: false, filter: false, resizable: true } });
  $("butterfliesStatus").textContent = held.length ? `Turned down: ${rows.length === held.length ? "" : `${rows.length.toLocaleString()} of `}${held.length.toLocaleString()}` : "Nothing turned down yet";
}
async function letButterflyBack(press) {
  await askMemoryThumb(press, "none");
  if (press.down) $("butterfliesStatus").innerHTML = press.says; else $("butterfliesStatus").textContent = "Let back, and used again in about half a minute";
}
async function loadButterflies() {
  await readPage($("butterfliesStatus"), "what you turned down", async () => { await readMemoriesDown(); memoriesDownRead = Promise.resolve(null); drawButterflies(); return $("butterfliesStatus").textContent; });
}

// A drawing's boxes in their lanes, each with what `inside` puts in it and its time beneath, its lines, and what pointing at a thing or pressing it does.
function layFlow(view, drawing, flow, inside, says, redrawn) {
  const high = drawing === "all";
  view.innerHTML = `<div class="flow${redrawn ? "" : " opening"}" data-flow="${drawing}"><svg aria-hidden="true"></svg>` + FLOWS[drawing].map(({ box, name, lane, at, metal }) =>
    boxPrimitive({ name, inside: inside(box), foot: flowFoot(box, says), information: RULE_PICTURES[name] || (INFORMATION[name] || {}).box ? informationButton(name, flowTold(box, says)) : "",
      look: [metal && "tier-line-" + metal, (flow.off || []).includes(box) && "off", !high && FLOW_WORDS.has(box) && "of-words"].filter(Boolean).join(" "),
      own: ` data-box="${box}"${high ? ` tabindex="0" title="Press to see it in detail"` : ""} style="grid-row:${lane};grid-column:${at + 1};--column:${at}"` })).join("") + `<svg class="over" aria-hidden="true"></svg></div>`;
  const drawn = view.firstElementChild;
  drawn.flow = flow; flowShown = flow;
  drawMemoryThumbs();
  shareRoom(drawn);
  fitMatches(drawn);
  fitTables(drawn);
  let waiting = false;
  const again = () => { if (waiting) return; waiting = true; requestAnimationFrame(() => { waiting = false; if (drawn.isConnected) { shareRoom(drawn); flowLines(drawn, flow); } }); };
  drawn.addEventListener("scroll", again, { passive: true, capture: true });
  new ResizeObserver(again).observe(drawn);
  flowLines(drawn, flow);
  if (high) return;
  const thingAt = event => { const thing = event.target.closest("[data-thing]"); return thing && thing.dataset.thing; }, filter = flowFilter(drawn, drawing, flow, inside);
  drawn.addEventListener("pointerover", event => { if (event.pointerType === "mouse") followFlow(drawn, flow, thingAt(event)); });
  drawn.addEventListener("pointerleave", () => followFlow(drawn, flow, null));
  drawn.addEventListener("focusin", event => { if (event.target.matches(":focus-visible")) followFlow(drawn, flow, thingAt(event)); });
  drawn.addEventListener("focusout", () => followFlow(drawn, flow, null));
  const press = event => {
    const letGo = event.target.closest("[data-letgo]"); if (letGo) { filter.toggle(letGo.dataset.letgo); return; }
    if (event.target.closest("[data-letallgo]")) { filter.clear(); return; }
    if (event.target.closest("summary, .memory-down, [data-information]")) return;
    if (event.target.closest("[data-memory-thumb]")) { const pressed = thingAt(event); pressMemoryThumb(Object.values(flow.boxes).flat().find(each => each.id === pressed)); again(); return; }
    if (event.target.closest("[data-whole]")) { openPacked(flow.whole); return; }
    const read = event.target.closest(".flow-prompt-words"); if (read) { read.classList.toggle("whole"); again(); return; }
    const thing = thingAt(event);
    // Empty ground lets go of nothing: what is pressed stays so until it is taken off. decision-what-is-pressed-stays-until-he-takes-it-off
    if (thing) { filter.toggle(thing); if (event.type === "click") followFlow(drawn, flow, thing); }
  };
  drawn.addEventListener("toggle", event => { const prompt = event.target.dataset.expands; if (event.target.matches(".flow-rejected")) flowRejectedOpen = event.target.open; if (!prompt) { again(); return; } if (event.target.open) flowPromptOpen = prompt; else if (flowPromptOpen === prompt) flowPromptOpen = null; again(); }, true);
  drawn.addEventListener("click", press);
  drawn.addEventListener("keydown", event => { if (event.key === "Enter" && !event.target.closest("button") && (thingAt(event) || event.target.closest(".flow-prompt-words"))) press(event); });
  flowLetGo = () => { if (drawn.isConnected && drawn.getClientRects().length) filter.clear(); };
}

// A few letters that stand for a longer name in the address.
const flowMark = text => [...text].reduce((sum, letter) => (Math.imul(sum, 31) + letter.codePointAt(0)) >>> 0, 7).toString(36);
const flowBoxOf = id => id.slice(0, id.indexOf(":"));
// What is left of each box: one to the right of a press holds only what goes with it, with either of two pressed in one box and with both of two in different ones.
// The box pressed in and those to its left stay whole, and what is pressed stays where it is whatever is pressed further left.
function flowLeft(flow, order, pressed) {
  // In Nodes a word and what it landed on are one row, so a press on either keeps both, or the row could not be drawn.
  const left = {}, still = [], from = {}, goes = [], kept = new Set(pressed);
  flow.links.filter(link => link.inside).forEach(({ from: word, to: node }) => { if (pressed.includes(word)) kept.add(node); if (pressed.includes(node)) kept.add(word); });
  order.forEach(box => {
    const narrowed = [...goes], stays = id => kept.has(id) || narrowed.every(set => set.has(id));
    if (narrowed.length) left[box] = stays;
    const own = pressed.filter(id => flowBoxOf(id) === box);
    if (!own.length) return;
    still.push(...own); from[box] = flowLeads(flow, own).lit; goes.push(from[box]);
  });
  return { left, pressed: still, from };
}
const takePressedRow = () => $("memoryTabs").querySelectorAll(".flow-pressed").forEach(each => each.remove());
// The presses of one drawing and what they do to it. A box's own inside is put by while it is filtered and put back as it was, scrolled as it was.
function flowFilter(drawn, drawing, flow, inside) {
  const order = FLOWS[drawing].map(({ box }) => box), putBy = new Map(), showing = {}, tab = Object.keys(FLOW_TABS).find(each => FLOW_TABS[each] === drawing);
  const things = () => [...new Set([...drawn.querySelectorAll("[data-thing]")].map(each => each.dataset.thing))], counted = list => list.filter(thing => !thing.dropped && !thing.word && thing.role !== "instruction").length;
  const addressed = () => drawn.parentElement.id === "spikeView" && navPlace().id === "memory" && navPlace().child === tab;
  // The row of what is pressed stands at the right of the page's tabs, so the boxes never move for it; a phone has no room there, and has it over the boxes.
  const inTabs = () => drawn.parentElement.id === "spikeView" && !isOneColumn(), takeRow = () => { drawn.querySelectorAll(".flow-pressed").forEach(each => each.remove()); if (drawn.parentElement.id === "spikeView") takePressedRow(); };
  takeRow();
  let pressed = [];
  const draw = () => {
    const now = flowLeft(flow, order, pressed), back = [];
    pressed = now.pressed; flow.filter = pressed.length ? now : null;
    drawn.classList.toggle("filtered", !!pressed.length);
    order.forEach(box => {
      const all = flow.boxes[box], stays = all.length && now.left[box] && all.filter(thing => now.left[box](thing.id)), shows = stays ? stays.map(thing => thing.id).join("\n") : null;
      if (shows === (box in showing ? showing[box] : null)) return;
      const section = drawn.querySelector(`[data-box=${box}]`), list = section.querySelector(".flow-list"), count = section.querySelector(".flow-count");
      showing[box] = shows;
      if (count) count.remove();
      list.style.gridTemplateRows = "";
      if (!stays) { const held = putBy.get(box); putBy.delete(box); list.replaceChildren(...held.inside); back.push(...held.scrolled); return; }
      if (!putBy.has(box)) putBy.set(box, { scrolled: [list, ...list.querySelectorAll(".flow-run, .flow-made")].map(each => [each, each.scrollTop]), inside: [...list.childNodes] });
      list.innerHTML = inside(box, stays); list.scrollTop = 0;
      if (counted(all)) section.querySelector(".flow-name").insertAdjacentHTML("beforeend", `<span class="flow-count">${counted(stays).toLocaleString()} of ${counted(all).toLocaleString()}</span>`);
      if (box === "nodes") fitMatches(drawn);
    });
    drawn.querySelectorAll(".flow-did").forEach(each => each.remove()); takeRow();
    drawn.querySelectorAll(".flow-check").forEach(each => each.remove());
    drawn.querySelectorAll("[data-thing]").forEach(each => {
      each.classList.toggle("pressed", pressed.includes(each.dataset.thing));
      if (pressed.includes(each.dataset.thing)) (each.querySelector(".words") || each).insertAdjacentHTML("afterbegin", `<span class="flow-check">${drawnIcon("save")}</span>`);
    });
    pressed.forEach(id => flow.did(id).forEach((did, prompt) => { const row = did && drawn.querySelector(`.flow-prompt[data-expands="${CSS.escape(prompt)}"] > summary`); if (row) row.insertAdjacentHTML("beforeend", did); }));
    if (pressed.length) (inTabs() ? $("memoryTabs") : drawn).insertAdjacentHTML(inTabs() ? "beforeend" : "afterbegin", `<div class="flow-pressed" role="group" aria-label="What is pressed">` + pressed.map(id => { const thing = drawn.querySelector(`[data-thing="${CSS.escape(id)}"]`), words = (thing.querySelector(".words") || thing).textContent; return buttonPrimitive({ drawn: "save", words: `${flowCut(words, 32)} ×`, title: `Take off ${words}`, data: { letgo: id } }); }).join("") + buttonPrimitive({ words: "Clear", title: "Take off every one", data: { letallgo: "" } }) + `</div>`);
    if (pressed.length && inTabs()) $("memoryTabs").lastElementChild.onclick = event => { const one = event.target.closest("[data-letgo]"); event.stopPropagation(); if (one) act.toggle(one.dataset.letgo); else if (event.target.closest("[data-letallgo]")) act.clear(); };
    drawMemoryThumbs();
    shareRoom(drawn);
    back.forEach(([each, top]) => { each.scrollTop = top; });
    flowLines(drawn, flow);
    flowPresses.of[drawing] = pressed;
    if (addressed()) history.replaceState(null, "", `#memory/${tab}${pressed.length ? `/${[flow.turn, ...pressed.map(flowMark)].join(".")}` : ""}`);
  };
  const set = next => { if (next.length || pressed.length) { pressed = next; draw(); } };
  // A page opened afresh takes what its address says was pressed on this same turn.
  if (flowPresses.turn !== flow.turn) { if (flowPresses.turn) flowPressesKept.set(flowPresses.turn, flowPresses.of); const [turn, ...marks] = addressed() ? navPlace().part.split(".") : []; flowPresses = { turn: flow.turn, of: turn === flow.turn ? { [drawing]: things().filter(id => marks.includes(flowMark(id))) } : flowPressesKept.get(flow.turn) || {} }; }
  const held = (flowPresses.of[drawing] || []).filter(id => things().includes(id));
  const act = { toggle: id => set(pressed.includes(id) ? pressed.filter(each => each !== id) : [...pressed, id]), clear: () => set([]) };
  if (held.length || (addressed() && navPlace().part)) { pressed = held; draw(); }
  return act;
}
// Two parts of one box, one over the other: the first is as tall as what it holds and the second has all that is left. Where both can't be whole neither keeps
// room it has no use for, and the first stops at two thirds.
function shareRoom(drawn) {
  const scale = drawn.getBoundingClientRect().width / drawn.offsetWidth || 1;
  drawn.querySelectorAll(".flow-box:not([data-box=prompt]) .flow-list:has(> .flow-half)").forEach(list => {
    const parts = [...list.children], style = getComputedStyle(list);
    if (parts.length !== 2 || style.gridTemplateColumns.split(" ").length > 1) return;
    const room = list.clientHeight - parseFloat(style.paddingTop) - parseFloat(style.paddingBottom) - (parseFloat(style.rowGap) || 0);
    const [first, second] = parts.map(part => Math.ceil(Math.max(0, ...[...part.children].map(each => each.getBoundingClientRect().bottom)) / scale - part.getBoundingClientRect().top / scale + part.scrollTop) + 1);
    const rows = `${Math.max(0, first + second <= room ? first : Math.min(first, Math.max(room - second, room * 2 / 3)))}px minmax(0, 1fr)`;
    if (list.style.gridTemplateRows !== rows) list.style.gridTemplateRows = rows;
  });
}

// What each box says on Statistics: a number get_turn_averages gives, what it is, and how it is written. The first a box has is the one its line draws.
// A thing is counted whole, and one that happens less than half the time says so rather than 0; the chart beneath draws the exact number.
const some = value => value > 0 && value < .5 ? "<1" : Math.round(value).toLocaleString(), percent = value => `${value > 0 && value < .5 ? "<1" : Math.round(value)}%`, scored = value => value.toFixed(2);
const STATISTICS = {
  prompt: [["prompts", "Prompts a Day", some], ["corrected", "Spelling Corrected", percent], ["split", "Child Prompts", some]],
  nodes: [["parse", "Words", some], ["match", "Nodes", some], ["matchGold", "Gold", some], ["matchSilver", "Silver", some], ["matchBronze", "Bronze", some]],
  chunks: [["closest", "Closest", scored], ["scored", "Average", scored], ["pull", "Memories Looked At", some], ["passed", "Score to Be Included", scored], ["kept", "Included", some], ["missed", "Just Missed", some]],
  pack: [["memories", "Memories", some], ["instructions", "Instructions", some]],
  response: [["confidence", "Sure", percent]],
  bronzeChunk: [["bronzeChunks", "Chunks a Turn", some]],
  silverChunk: [["silverChunks", "Chunks a Turn", some], ["silverKept", "Kept of What Was Found", percent], ["bronzeTurnedDown", "Bronze Turned Down", percent]],
  goldChunk: [["goldChunks", "Chunks a Turn", some]],
  tinNode: [["tinNamed", "Things", some], ["tinLed", "Lead to a Node", some], ["tinLate", "Too Late", percent]],
  bronzeNode: [["bronzeNodes", "Nodes a Turn", some]], silverNode: [["silverNodes", "Nodes a Turn", some]], goldNode: [["goldNodes", "Nodes a Turn", some]]
};
// A tier's prompts in the order they run, from the rows in use, each with how long a call of it takes and what comes of it.
function statisticsPrompts(answer, box) {
  const tier = FLOW_BOXES[box][1] && FLOW_BOXES[box][0], prompts = (answer.prompts || []).filter(prompt => prompt.tier === tier && prompt.inUse);
  if (!tier || !prompts.length) return "";
  const named = Object.fromEntries(Object.entries(answer.averages).filter(([name]) => name.startsWith(`${tier}|`)).map(([name, held]) => { const [, key, what] = name.split("|"); return [`${promptId(key)}|${what}`, held]; }));
  const rows = prompts.map(prompt => { const of = what => (named[`${promptId(prompt.key || prompt.name)}|${what}`] || {}).average, ran = of("made") !== undefined, share = value => ran && value > 0 ? percent(value) : "";
    return { prompt, cells: [typeof of("Ms") === "number" ? aboutTime(of("Ms")) : ran ? "" : "–", of("made") > 0 ? some(of("made")) : "", share(of("leftOut")), share(of("changed"))] }; });
  const columns = ["Time", "Made", "Left Out", "Changed"].map((name, at) => ({ name, at })).filter(({ at }) => rows.some(row => row.cells[at])), of = tier === "Gold Node" ? " of its runs" : "";
  return `<table class="flow-table"><thead><tr><th></th>${columns.map(({ name }) => `<th>${name}</th>`).join("")}</tr></thead><tbody>` + rows.map(({ prompt, cells }, at) => {
    const told = [...columns.filter(each => cells[each.at]).map(each => `${each.name}: ${cells[each.at] === "–" ? "not run yet" : cells[each.at] + (each.at > 1 ? of : "")}`), prompt.cost && prompt.cost.call].filter(Boolean).join("\n") || "changed nothing";
    return `<tr title="${escapeText(told)}"><td>${at + 1}. ${escapeText(prompt.name)}</td>${columns.map(each => `<td>${escapeText(cells[each.at])}</td>`).join("")}</tr>`; }).join("") + `</tbody></table>`;
}
// A box too narrow for a whole table gives up the column least needed first, and a row's rollover says all of it, so no name is ever cut.
function fitTables(drawn) {
  drawn.querySelectorAll(".flow-table").forEach(table => { const room = table.parentElement.clientWidth - 2 * parseFloat(getComputedStyle(table.parentElement).paddingRight); for (const name of ["Changed", "Left Out", "Made"]) {
    if (table.offsetWidth <= room + 1) return;
    const at = [...table.rows[0].cells].findIndex(cell => cell.textContent === name);
    if (at > 0) [...table.rows].forEach(row => row.cells[at].remove());
  } });
}
// Since when each tier's prompts are counted, where that is under a month: they were kept from different days, and nothing older is guessed.
const PROMPTS_KEPT_DAYS = 31;
function statisticsSince(answer) {
  const days = new Map();
  Object.entries(answer.averages).filter(([name]) => name.endsWith("|made")).forEach(([name, held]) => { const tier = name.split("|")[0], day = held.line.findIndex(value => value !== null); if (day >= 0) days.set(tier, Math.min(day, days.has(tier) ? days.get(tier) : day)); });
  const lately = Object.values(FLOW_BOXES).map(([name]) => name).filter(tier => answer.by === "day" && days.has(tier) && answer.days.length - days.get(tier) < PROMPTS_KEPT_DAYS);
  return [...new Set(lately.map(tier => days.get(tier)))].sort((a, b) => a - b).map(day => ` | ${lately.filter(tier => days.get(tier) === day).join(", ")} prompts: since ${statisticsDay(answer, day)}`).join("");
}
const tinOff = answer => (answer.prompts || []).some(prompt => prompt.tier === FLOW_BOXES.tinNode[0] && !prompt.inUse);
function statisticsBox(answer, box) {
  // Tin Node is its own one prompt, and off it does nothing, whatever it once did.
  if (box === "tinNode" && tinOff(answer)) return `<div class="flow-text">Off</div>`;
  const held = name => (answer.averages[name] || {}).average, lines = STATISTICS[box].filter(([name]) => typeof held(name) === "number");
  if (!lines.length) return emptyPrimitive("pending") + statisticsPrompts(answer, box);
  // The number a box is for is drawn over time beneath it, by what it is a count of.
  const [drawn, what, says] = lines[0], values = answer.averages[drawn].line;
  return `<table class="flow-table"><tbody>${lines.map(([name, what, says]) => `<tr><td>${what}</td><td>${escapeText(says(held(name)))}</td></tr>`).join("")}</tbody></table>` + statisticsPrompts(answer, box)
    + chartPrimitive({ kind: "small", name: says !== some || / a /.test(what) ? what : `${what} a Turn`, values, names: values.map((value, index) => statisticsDay(answer, index)), format: says });
}
// A month goes by its name and, in another year, that year, as a day does.
const statisticsDay = (answer, index) => { const day = formatDate(answer.days.at(index) + "T12:00:00"); return answer.by === "month" ? day.replace(/ \d{1,2}(,|$)/, "$1") : day; };
function drawStatistics(answer, view) {
  const flow = { links: FLOW_WAYS.map(([from, to]) => ({ from: `${from}:whole`, to: `${to}:whole` })), off: tinOff(answer) ? ["tinNode"] : [] };
  layFlow(view, "all", flow, box => statisticsBox(answer, box), names => averageTime(flowSum(names.map(name => (answer.averages[`${name}Ms`] || {}).average)), names));
}
// Whole days through last midnight, so it is read once a day and again on Refresh.
let statisticsReadOn = "";
async function loadStatistics(again) {
  const today = new Date().toDateString();
  if (statisticsReadOn === today && !again) return;
  await readPage($("statisticsStatus"), "the averages", async () => {
    // The prompts are worth less than the averages, so a read of them that fails leaves the boxes without their lines.
    const [answer, { prompts }] = await Promise.all([callNewest("get_turn_averages", { timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone }), callTool("get_prompts", {}).catch(() => ({}))]);
    if (answer.message) return answer.message;
    answer.prompts = prompts;
    statisticsReadOn = today;
    drawStatistics(answer, $("statisticsView"));
    return answer.days.length ? `An average turn, drawn by ${answer.by}: ${statisticsDay(answer, 0)} to ${statisticsDay(answer, -1)}${statisticsSince(answer)}` : "No whole day of turns yet";
  });
}

// Everything some things lead to, or, back, all they came from. The response is where a way through ends: what was made of it has its own, from its own things.
function flowLeads(flow, things, back) {
  const [here, there] = back ? ["to", "from"] : ["from", "to"], lit = new Set(things), lines = new Set();
  for (const next = things.filter(thing => !(flow.wholes && flow.wholes.has(thing))), seen = new Set(next); next.length;) {
    const at = next.pop();
    flow.links.forEach((link, index) => { if (link[here] !== at) return; lines.add(index); lit.add(link[there]); if (!seen.has(link[there]) && link[there] !== "response:whole") { seen.add(link[there]); next.push(link[there]); } });
  }
  things.forEach(thing => { const whole = flow.wholes && flow.wholes.get(thing); if (whole && !back) { whole.forEach(each => lit.add(each)); flow.links.forEach((link, index) => { if (whole.has(link.from) && whole.has(link.to)) lines.add(index); }); } });
  return { lit, lines };
}
// The whole way of one thing, each way on its own, so a word's line never turns back into another word's.
function flowPath(flow, thing) {
  const [on, back] = [false, true].map(way => flowLeads(flow, [thing], way)), lit = new Set([...on.lit, ...back.lit]);
  (flow.wholes || new Map()).forEach((holds, id) => { if (holds.has(thing)) lit.add(id); });
  return { lit, lines: new Set([...on.lines, ...back.lines]) };
}

// Whether it stands in a part nobody has opened, where the browser still gives it a place.
const flowClosed = thing => !!thing.closest("details:not([open])");
// Lights the way of the thing pointed at, or of nothing; one that leads nowhere in this drawing lights nothing.
function followFlow(drawn, flow, thing) {
  const led = thing ? flowPath(flow, thing) : null, path = led && led.lines.size ? led : null;
  drawn.querySelectorAll("[data-thing]").forEach(each => each.classList.toggle("lit", !!path && path.lit.has(each.dataset.thing)));
  drawn.querySelectorAll(".flow-line").forEach(line => line.classList.toggle("lit", !!path && path.lines.has(Number(line.dataset.line))));
}

// A line through these points with its corners rounded, as the Memory Rule Set's are, and an arrowhead where it ends when one is asked for. Every line that turns is drawn by it.
const FLOW_BEND = 14;
function bentLine(points, arrow) {
  const toward = (from, to, by) => { const far = Math.hypot(to[0] - from[0], to[1] - from[1]) || 1; return [from[0] + (to[0] - from[0]) * by / far, from[1] + (to[1] - from[1]) * by / far]; }, apart = (a, b) => Math.hypot(a[0] - b[0], a[1] - b[1]);
  const room = (from, to, end) => end ? Math.max(0, apart(from, to) - (arrow ? 5 : 0)) : apart(from, to) / 2;
  const turns = points.slice(1, -1).map((corner, at) => { const before = points[at], after = points[at + 2], by = Math.min(FLOW_BEND, room(before, corner, at === 0), room(corner, after, at === points.length - 3)); return `L${toward(corner, before, by).join(" ")}Q${corner.join(" ")} ${toward(corner, after, by).join(" ")}`; });
  return `M${points[0].join(" ")}${turns.join("")}L${points.at(-1).join(" ")}${arrow ? arrowhead(points.at(-2), points.at(-1)) : ""}`;
}
function arrowhead([x, y], [tipX, tipY]) {
  const far = Math.hypot(tipX - x, tipY - y) || 1, across = (tipX - x) / far, down = (tipY - y) / far;
  return [1, -1].map(side => `M${tipX - 5 * across - 3.5 * side * down} ${tipY - 5 * down + 3.5 * side * across}L${tipX} ${tipY}`).join("");
}
// How one box of Statistics leads to another: on to the next beside it, straight down to one beneath, up from the prompt into Bronze's side, and back from the response over every box or under them all.
function wayBetween(from, to, boxes) {
  const middle = box => (box.left + box.right) / 2, half = box => (box.top + box.bottom) / 2, arrow = true;
  if (to.right < from.left) {
    const above = to.top < from.top, past = above ? Math.min(...boxes.map(box => box.top)) - FLOW_BEND : Math.max(...boxes.map(box => box.bottom)) + FLOW_BEND;
    return bentLine([[middle(from), above ? from.top : from.bottom], [middle(from), past], [middle(to), past], [middle(to), above ? to.top : to.bottom]], arrow);
  }
  if (Math.abs(to.left - from.left) < 1) { const down = Math.min(middle(from), middle(to)); return bentLine([[down, from.bottom], [down, to.top]], arrow); }
  if (to.bottom < from.top && !boxes.some(box => Math.abs(box.left - from.left) < 1 && box.bottom < from.top)) return bentLine([[middle(from), from.top], [middle(from), half(to)], [to.left, half(to)]], arrow);
  // One that climbs past another box in its own column turns in the space between the columns.
  const climbs = to.bottom < from.top, start = climbs ? from.top + (from.bottom - from.top) * .15 : half(from), end = climbs ? to.bottom - (to.bottom - to.top) * .15 : half(to), turn = (from.right + to.left) / 2;
  return bentLine(climbs ? [[from.right, start], [turn, start], [turn, end], [to.left, end]] : [[from.right, start], [to.left, end]], arrow);
}

// A line leaves the right edge of its box at the height of its thing and enters the next at the height of its own; one scrolled out of sight is held to its
// box's edge.
function flowLines(drawn, flow) {
  const high = drawn.dataset.flow === "all";
  const frame = drawn.getBoundingClientRect(), scale = frame.width / drawn.offsetWidth || 1, boxes = {}, things = {};
  drawn.querySelectorAll(".flow-box").forEach(box => {
    const at = box.getBoundingClientRect(), made = box.querySelector(".flow-made"), list = (made || box.querySelector(".flow-list")).getBoundingClientRect();
    boxes[box.dataset.box] = { left: (at.left - frame.left) / scale, right: (at.right - frame.left) / scale, top: (at.top - frame.top) / scale, bottom: (at.bottom - frame.top) / scale, from: (list.top - frame.top) / scale, to: (list.bottom - frame.top) / scale, start: (at.left - frame.left) / scale };
  });
  // What stands in a part that is closed has no place of its own, so no line goes to it until it is opened.
  const closed = new Set();
  drawn.querySelectorAll("[data-thing]").forEach(each => { if (flowClosed(each)) closed.add(each.dataset.thing); else if (!things[each.dataset.thing]) { const at = each.getBoundingClientRect(); things[each.dataset.thing] = { middle: ((at.top + at.bottom) / 2 - frame.top) / scale, top: (at.top - frame.top) / scale, bottom: (at.bottom - frame.top) / scale, left: (at.left - frame.left) / scale }; } });
  // Where a line meets a box: at the height of its thing, or, among nodes, in the space over a word it goes to and under one it leaves, with the rest of the way to the word itself.
  // Past prompts that stand before what they made, it goes on from where they end, since a line through a heading reads as crossed out.
  const end = (id, leaving) => {
    const name = id.slice(0, id.indexOf(":")), box = boxes[name], thing = things[id], node = thing && FLOW_WORDS.has(name);
    const at = !thing ? (box.top + box.bottom) / 2 : !node ? thing.middle : leaving ? thing.bottom + 3 : thing.top - 3, y = Math.min(box.to - 4, Math.max(box.from + 1, at)), far = y !== at;
    return { box, y, plain: !FLOW_BOXES[name][1], tail: !node || far ? "" : leaving ? bentLine([[thing.left + 10, thing.bottom], [thing.left + 10, y], [box.right, y]]) : bentLine([[box.start, y], [thing.left + 10, y], [thing.left + 10, thing.top]]) };
  };
  const lit = new Set([...drawn.querySelectorAll(".flow-line.lit")].map(line => line.dataset.line));
  const tails = [];
  // Filtered, a line runs only between what is left, and from a box with something pressed only from that; a word's own line, drawn on pointing at it, stays while it is pressed.
  const only = flow.filter, gone = id => only.left[flowBoxOf(id)] && (flow.boxes[flowBoxOf(id)] || []).length && !only.left[flowBoxOf(id)](id);
  drawn.querySelector(":scope > svg:not(.over)").innerHTML = flow.links.map(({ from, to, quiet, inside }, index) => {
    if (inside || [from, to].some(id => closed.has(id) && !things[id])) return "";
    const pressedIn = only && only.from[flowBoxOf(from)];
    if (only && (gone(from) || gone(to) || (pressedIn && !pressedIn.has(from)))) return "";
    const look = `${quiet && !(pressedIn && only.pressed.includes(from)) ? " quiet" : ""}${lit.has(String(index)) ? " lit" : ""}${[from, to].some(id => (flow.off || []).includes(id.slice(0, id.indexOf(":")))) ? " off" : ""}" data-line="${index}"`;
    if (high) return `<path class="flow-line${look} d="${wayBetween(boxes[from.slice(0, from.indexOf(":"))], boxes[to.slice(0, to.indexOf(":"))], Object.values(boxes))}"/>`;
    const a = end(from, true), b = end(to, false), bend = Math.max(14, (b.box.left - a.box.right) / 2);
    tails.push(...[a, b].filter(({ tail }) => tail).map(({ tail, plain }) => `<path class="flow-line tail${plain ? " plain" : ""}${look} d="${tail}"/>`));
    return `<path class="flow-line${look} d="M${a.box.right} ${a.y}C${a.box.right + bend} ${a.y} ${b.box.left - bend} ${b.y} ${b.box.left} ${b.y}"/>`;
  }).join("");
  drawn.querySelector("svg.over").innerHTML = tails.join("");
}

// A wheel turned over the lanes moves along them, since there is nothing above or below to go to; over a box that scrolls it moves the box.
function wheelAlong(event) {
  const view = event.currentTarget, list = event.target.closest(".flow-list");
  if (event.ctrlKey || event.shiftKey || event.deltaX || view.scrollHeight > view.clientHeight + 1 || (list && list.scrollHeight > list.clientHeight + 1)) return;
  view.scrollLeft += event.deltaY;
  event.preventDefault();
}

// A hand takes hold of the lanes with the mouse and drags them, from anywhere but a text, whose words can be selected, and a box's own scroll bar; a finger
// scrolls them already. Moved a few pixels it is a drag, and the click that ends one presses nothing.
const DRAG_PIXELS = 4;
let dragEnded = false;
function dragAlong(event) {
  const view = event.currentTarget, list = event.target.closest(".flow-list"), edge = list && list.getBoundingClientRect();
  dragEnded = false;
  if (event.pointerType !== "mouse" || event.button !== 0 || event.target.closest(".flow-text, input") || event.target === view || (event.target === list && event.clientX > edge.left + list.clientWidth * edge.width / list.offsetWidth)) return;
  const from = { x: event.clientX, y: event.clientY, left: view.scrollLeft, top: view.scrollTop };
  const move = moved => {
    const across = moved.clientX - from.x, down = moved.clientY - from.y;
    if (!dragEnded && Math.hypot(across, down) < DRAG_PIXELS) return;
    dragEnded = true;
    view.classList.add("dragging");
    view.scrollLeft = from.left - across; view.scrollTop = from.top - down;
  };
  const stop = () => { view.classList.remove("dragging"); window.removeEventListener("pointermove", move); window.removeEventListener("pointerup", stop); window.removeEventListener("pointercancel", stop); };
  window.addEventListener("pointermove", move); window.addEventListener("pointerup", stop); window.addEventListener("pointercancel", stop);
  event.preventDefault();
}
const dropDragClick = event => { if (dragEnded) { dragEnded = false; event.stopPropagation(); event.preventDefault(); } };
const letDrag = view => { view.addEventListener("pointerdown", dragAlong); view.addEventListener("click", dropDragClick, true); };

// A try drawn as a turn is: how it would be recalled for, then its chunks and nodes as each prompt answers, and nothing kept. Bronze is what the last of its
// prompts gave, the figures of speech too, and Silver names the Bronze it came from by its words.
const SPIKE_TRIED = { response: "A try stops here, at what the answer would be made from", goldNode: "A try stops at Silver" };
function triedTurn(turn, tried, failed) {
  const waits = failed || (!tried ? "Not asked yet" : tried.done ? tried.message || "None" : "Pending"), calls = tried ? tried.calls : [], prompts = tried ? tried.prompts : [];
  const steps = prompts.map((prompt, at) => { const own = calls.filter(one => one.prompt === prompt.name); return { tier: prompt.tierName, name: prompt.name, key: prompt.key || prompt.name, calls: own, effects: (tried.steps || []).filter(effect => effect.tier === prompt.tierName && (effect.key || effect.prompt) === (prompt.key || prompt.name)), waits: failed || (tried.done ? "Not asked" : "Not asked yet") }; });
  const cutting = steps.filter(step => step.tier === "Bronze Chunk" && step.calls.some(one => one.chunks.length)).at(-1), bronze = cutting ? cutting.calls.flatMap(one => one.chunks).map((chunk, at) => ({ chunk: chunk.words, kind: chunk.kind, tier: "Bronze", key: `try|${at}` })) : [];
  const from = words => bronze.filter(chunk => words.includes(chunk.chunk)).map(chunk => chunk.key), graph = tried ? tried.graph : { nodes: [], message: "" }, joined = tried && tried.gold ? tried.gold.memories : [];
  // What each tier's prompts took, one after another; nothing answered yet has no time.
  const took = Object.fromEntries([["Bronze Chunk", "bronzeChunk"], ["Silver Chunk", "silverChunk"], ["Silver Node", "silverNode"], ["Gold Chunk", "goldChunk"]].map(([tier, box]) => [box, steps.filter(step => step.tier === tier).flatMap(step => step.calls)]).filter(([, own]) => own.length).map(([box, own]) => [box, flowTook(own)]));
  return { ...turn, redrawn: !!tried, tried: !!failed || !!(tried && tried.done), times: { embed: turn.times.embed, words: turn.times.words, match: turn.times.match, tinNode: turn.times.tinNode, query: turn.times.query, pack: turn.times.pack, ...took }, steps, prompt: { ...turn.prompt, chunks: bronze }, response: { ...turn.response, text: SPIKE_TRIED.response },
    says: { bronzeChunk: waits, silverChunk: waits, silverNode: failed || (tried && tried.done && graph.message) || waits, goldChunk: joined.map(one => one.message)[0] || waits, goldNode: SPIKE_TRIED.goldNode },
    made: { memories: tried ? tried.silver.map(memory => ({ tier: "Silver", chunk: memory.memory, kind: memory.kind, from: from(memory.bronze) }))
      .concat(joined.flatMap((one, at) => one.gold ? [{ tier: "Gold", chunk: one.gold.memory, kind: one.gold.kind, from: from(tried.silver[at].bronze) }] : [])) : [], nodes: graph.nodes.map((node, at) => ({ tier: "Silver", id: `try${at}`, node: node.words, from: node.forms })) } };
}
let spikeTried = 0;
async function trySpike() {
  const said = $("spikeSay").value.trim(), mine = ++spikeTried, wanted = () => mine === spikeTried, tell = words => { if (wanted()) $("spikeStatus").textContent = words; };
  if (!said) { tell("Type something to try first"); $("spikeSay").focus(); return; }
  $("spikeTry").disabled = true;
  tell("Trying it: finding what comes back");
  try {
    const recalled = await callTool("try_recall", { prompt: said, turn: true, timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone });
    if (!wanted()) return;
    if (!recalled.turn) { tell(recalled.message || "Nothing came back, press Try again"); return; }
    const draw = (tried, failed) => { const view = $("spikeView"), left = view.scrollLeft; spikeTurn = triedTurn(recalled.turn, tried, failed); drawFlow(spikeTurn, view, spikeFlow); view.scrollLeft = left; };
    draw(null);
    $("spikeTimes").innerHTML = turnTimes({ ...recalled.turn.timeline, rows: recalled.turn.timeline.rows.map((row, at) => at ? { ...row, none: "nothing kept" } : row) });
    $("spikeBack").hidden = false;
    tell("Trying it: asking each prompt");
    let last = null;
    try {
      const tried = await trySteps({ said: said, saidAt: new Date().toISOString(), unsaved: "{}" }, [], wanted, answer => {
        if (answer.refused) return;
        last = answer; draw(answer);
        if (answer.calls.length) tell(`Trying it: ${answer.calls.at(-1).prompt} answered`);
      });
      if (tried && tried.refused) draw(last, tried.message);
      tell(tried && tried.refused ? tried.message : "A try, nothing kept");
    } catch (error) { if (wanted()) { draw(last, "The try stopped"); sayFailed($("spikeStatus"), "The try stopped, press Try again", error); } }
  } catch (error) { if (wanted()) sayFailed($("spikeStatus"), "The try stopped, press Try again", error); }
  finally { if (wanted()) $("spikeTry").disabled = false; }
}

const MOST_UNASKED = 10;
async function loadSpike() {
  // A transcript asked for ends a try that is still running.
  spikeTried++; $("spikeTry").disabled = false; $("spikeBack").hidden = true;
  const down = readMemoriesDownOnce();
  await readPage($("spikeStatus"), "the transcript", async () => {
    // It opens on the last thing the person said; what eve said unasked has no prompt to draw, and is stepped past until Newer or Older is pressed.
    if (spikeNewest) spikePage = 0;
    let answer;
    do {
      answer = await callNewest("get_transcript_turn", spikeFound ? { page: 0, search: spikeFound, made: true } : { page: spikePage, made: true });
      if (answer.message) return answer.message;
    } while (spikeNewest && answer.turn && !answer.turn.prompt.text.trim() && answer.more && spikePage < MOST_UNASKED && ++spikePage);
    spikeMore = !!answer.more || !!spikeFound;
    spikeTurn = answer.turn && { ...answer.turn, averages: answer.averages }; spikeReadAt = Date.now();
    if (flowOpened) showFlow(spikeFlow); else drawFlow(spikeTurn, $("spikeView"), spikeFlow);
    readPromptWords();
    $("spikeTimes").innerHTML = spikeTurn ? turnTimes(spikeTurn.timeline) : "";
    $("spikeNewer").disabled = spikePage === 0; $("spikeOlder").disabled = !spikeMore;
    return answer.turn ? `Transcript ${(spikePage + 1).toLocaleString()} | ${turnWhen(answer.turn.timestamp)}` : "No rows";
  });
  const unread = await down;
  if (unread) $("spikeStatus").insertAdjacentHTML("beforeend", ` | ${failedWords("What you turned down could not be read, press Refresh", unread)}`);
}

// The graph: the desktop's page in a frame, its messages passed through, the snapshot sent once the page says it is ready.
let graphReady = false, graphWaiting = null, graphRead = false;

function graphOverlay(title, detail, error) {
  $("graphOverlay").hidden = !title;
  $("graphOverlayTitle").textContent = title || "";
  if (error) sayFailed($("graphOverlayDetail"), detail, error); else $("graphOverlayDetail").textContent = detail || "";
}

function sendGraph(answer) {
  if (!graphReady) { graphWaiting = answer; return; }
  $("graphFrame").contentWindow.postMessage(answer.snapshot, "*");
  $("graphFrame").contentWindow.postMessage(Object.assign({ switchedOff: [...graphSwitchedOff] }, answer.filter), "*");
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
  showGraphSearch(!collapsed);
  if (!graphRead) loadGraph();
}
function showGraphSearch(expanded) {
  const press = $("graphCollapse"), title = expanded ? "Collapse the filters" : "Expand the filters";
  $("opGraph").classList.toggle("collapsed", !expanded);
  press.title = title;
  press.setAttribute("aria-label", title);
  press.setAttribute("aria-expanded", String(expanded));
}

let graphReads = 0, graphSearched = "";
async function loadGraph() {
  // A search cleared while it is still being read is let go, so its answer never lands on the whole graph.
  const mine = ++graphReads, box = $("graphSearch");
  graphRead = true;
  box.narrowedTo = box.value;
  graphSearched = box.value.trim();
  $("graphGo").disabled = true;
  graphOverlay("Reading", "Reading the current nodes and edges.");
  try {
    const answer = await callTool("get_graph_drawing", { search: graphSearched, hops: Math.max(1, Number($("graphHops").value) || 1) });
    if (mine !== graphReads) return;
    if (answer.message) { graphOverlay("The graph could not be read", answer.message); return; }
    $("graphStatus").textContent = answer.status;
    $("graphSearchLine").hidden = !answer.searchLine;
    $("graphSearchLine").textContent = answer.searchLine;
    if (answer.overlay) { graphOverlay(answer.overlay.title, answer.overlay.detail); return; }
    graphOverlay("Drawing", "Drawing the nodes and edges.");
    graphAnswer = answer;
    sendGraph(answer);
    showGraphKinds();
  } catch (error) { if (mine === graphReads) graphOverlay("The graph could not be read", "Press Go to read it again.", error); }
  finally { if (mine === graphReads) $("graphGo").disabled = false; }
}

// Where the graph's nodes came from, beside it, each source a switch with how many of what is drawn are its own, and under conversations each tier
// in its metal, the legend of the balls. What is switched off stays off through a search, since the two narrow the same graph.
const graphSwitchedOff = new Set();
let graphAnswer = null;

// The switch a node goes by: its tier, or its kind where it stands in none, as what a photo made does.
const graphSwitch = node => node.tier || node.kind;
const graphSwitches = source => [...source.kinds, ...(source.tiers || []).map(tier => tier.name)];

// How many of the nodes the search reached go by each switch, shown or not, so one switched off still says what it holds.
function graphSwitchCounts(answer) {
  const reached = answer.filter && answer.filter.nodeIds ? new Set(answer.filter.nodeIds) : null, counts = {};
  answer.snapshot.nodes.forEach(node => { if (!reached || reached.has(node.id)) counts[graphSwitch(node)] = (counts[graphSwitch(node)] || 0) + 1; });
  return counts;
}

// The line over the graph, "212 of 1,770 nodes" where something keeps some of them off it.
function graphStatusWords(answer, off) {
  const shown = Object.entries(graphSwitchCounts(answer)).reduce((sum, [name, count]) => sum + (off.has(name) ? 0 : count), 0), every = answer.snapshot.nodes.length;
  return shown < every ? answer.status.replace(/^[\d,]+ nodes?/, `${shown.toLocaleString("en-US")} of ${every.toLocaleString("en-US")} nodes`) : answer.status;
}

function drawGraphKinds() {
  const sources = graphAnswer.snapshot.sources || [], counts = graphSwitchCounts(graphAnswer), box = $("graphKinds");
  const line = (names, shown, spec) => checkboxPrimitive({ ...spec, checked: shown, before: `<img alt="" src="data:image/svg+xml;charset=utf-8,${encodeURIComponent(spec.svg)}">${spec.badge || ""}`,
    after: `<span class="count">${names.reduce((sum, name) => sum + (counts[name] || 0), 0).toLocaleString("en-US")}</span>`, data: { switches: names.join() } });
  box.hidden = !sources.length;
  box.innerHTML = !sources.length ? "" : `<div class="panel-title">Nodes</div>` + sources.map(source => {
    const tiers = source.tiers || [], off = tiers.filter(tier => graphSwitchedOff.has(tier.name)).length;
    const shown = tiers.length ? off === tiers.length ? false : off ? "partial" : true : !source.kinds.every(name => graphSwitchedOff.has(name));
    return line(graphSwitches(source), shown, { label: source.name, svg: source.svg, title: `Show or hide what is ${source.words}` })
      + tiers.map(tier => line([tier.name], !graphSwitchedOff.has(tier.name), { className: "tier-line", svg: tier.svg, badge: tierBadge(tier.name), title: `Show or hide what is ${tier.name}` })).join("");
  }).join("");
  if (!sources.length) return;
  settleCheckboxes(box);
  box.querySelectorAll("[data-switches]").forEach(input => input.onchange = () => {
    input.dataset.switches.split(",").forEach(name => input.checked ? graphSwitchedOff.delete(name) : graphSwitchedOff.add(name));
    showGraphKinds();
  });
}

// Whether a node is one the photos alone made: no turn said it, so it is counted by no bar and is no word to delete.
const fromPhotos = kind => (graphAnswer.snapshot.sources || []).some(source => source.name === "Photos" && source.kinds.includes(kind));

// What the switches say, drawn on what was already read: the nodes left stay where they are.
function showGraphKinds() {
  $("graphStatus").textContent = graphStatusWords(graphAnswer, graphSwitchedOff);
  if (graphReady) $("graphFrame").contentWindow.postMessage({ kind: "switches", off: [...graphSwitchedOff] }, "*");
  drawGraphKinds();
  drawMostFrequent();
}

// The nodes the most turns made, most first, of the kinds shown. A bar pressed searches for its node, as typing it into Search and pressing Go would.
const MOST_FREQUENT = 50;
function drawMostFrequent() {
  const element = $("graphFrequent");
  const nodes = graphAnswer.snapshot.nodes.filter(node => !graphSwitchedOff.has(graphSwitch(node)) && !fromPhotos(node.kind))
    .sort((a, b) => (b.count || 0) - (a.count || 0) || String(a.label).localeCompare(String(b.label))).slice(0, MOST_FREQUENT);
  if (!nodes.length) { if (element.chart) element.chart.destroy(); element.chart = null; element.innerHTML = ""; element.style.height = "0"; return; }
  element.style.height = `calc(${nodes.length * 18}px * var(--magnification))`;
  chartPrimitive({ kind: "bars", into: element, categories: nodes.map(node => node.label), series: [{ name: "Transcripts", values: nodes.map(node => node.count || 0) }], format: value => Number(value).toLocaleString("en-US"),
    horizontal: true, legend: false, axis: false, font: { family: CHART_FONT.family, size: fontPixels("fine-print") }, ink: "#d6e2ee", onPick: index => { $("graphSearch").value = nodes[index].label; loadGraph(); } });
}

// Every word a node was said by, so Delete takes a plural out with its singular rather than leaving it a node of its own.
// A word another node is said by too is that node's as well, so it stays.
const wordsOf = (nodes, id) => {
  const said = ((nodes.find(node => node.id === id) || {}).saidAs || []).filter(word => word === id || !nodes.some(node => node.id !== id && (node.id === word || (node.saidAs || []).includes(word))));
  return said.length ? said : [id];
};

// A node right-clicked offers Delete: the word is excluded, so no turn captures it again, then purge_data rejected takes it and its edges out.
function openNodeMenu(message) {
  if (fromPhotos((graphAnswer.snapshot.nodes.find(node => node.id === message.id) || {}).kind)) return;
  const frame = $("graphFrame").getBoundingClientRect(), words = wordsOf(graphAnswer.snapshot.nodes, message.id), said = words.join(", ");
  openPressMenu(frame.left + message.x, frame.top + message.y, [[`Delete ${said}`, async () => {
    $("graphStatus").textContent = `Deleting ${said}`;
    try {
      await excludeAndPurge(words, "Deleted from the graph on the web");
      readGraphSelection({});
      loadGraph();
    } catch (error) { sayFailed($("graphStatus"), `${said} was not deleted, try again`, error); }
  }]]);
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
  } catch (error) { box.innerHTML = `<div class="heading">Selection</div><div class="note">${failedWords("Its details could not be read, press it again", error)}</div>`; }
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
    pop.innerHTML = `<div class="hf-list">${spec.multi().map(choice => checkboxPrimitive({ label: choice, value: choice, checked: chosen.has(choice) })).join("")}</div>`;
    pop.querySelectorAll("input").forEach(box => box.onchange = () => { if (box.checked) chosen.add(box.value); else chosen.delete(box.value); spec.apply([...chosen]); redraw(); });
    document.body.appendChild(pop);
  } else {
    pop.innerHTML = spec.choices ? menuPrimitive({ choices: spec.choices, value: spec.value() || spec.choices[0] })
      : searchPrimitive({ value: spec.value() });
    const field = pop.querySelector(".filter-control");
    // A choice made closes the box; a search narrows as it is typed and stays open until Enter, Escape or a press elsewhere.
    field.onchange = () => { spec.apply(field.value.trim()); if (spec.choices) pop.remove(); redraw(); };
    if (!spec.choices) field.onkeydown = event => { if (event.key === "Enter") field.dispatchEvent(new Event("change", { bubbles: true })); if (["Enter", "Escape"].includes(event.key)) { clearTimeout(field.pause); pop.remove(); } };
    document.body.appendChild(pop);
    field.focus();
  }
  setTimeout(() => document.addEventListener("click", function close(event) { if (!pop.contains(event.target)) { pop.remove(); document.removeEventListener("click", close); } }), 0);
}

const stamp = iso => iso ? formatWhen(iso) : "";
let cachePage = 0, cacheMore = false, cacheSearch = "";

function age(iso) {
  const minutes = Math.max(0, Math.round((Date.now() - new Date(iso).getTime()) / 60000));
  const parts = [[Math.floor(minutes / 1440), "day"], [Math.floor(minutes / 60) % 24, "hour"], [minutes % 60, "minute"]].filter(([count]) => count > 0).slice(0, 2);
  return parts.length ? parts.map(([count, unit]) => `${count} ${unit}${count === 1 ? "" : "s"}`).join(" ") : "just now";
}

async function loadCache() {
  await readPage($("cacheStatus"), "the cache", async () => {
    const answer = await callNewest("get_cache", { page: cachePage, search: cacheSearch });
    if (answer.message) return answer.message;
    cacheMore = !!answer.more;
    const rows = answer.rows || [];
    dataTable($("cacheTable"), [
      { field: "Text", flex: 1, tooltipField: "Text", headerComponent: headerFilter({ title: "Text", value: () => cacheSearch, apply: value => { cacheSearch = value; cachePage = 0; loadCache(); } }) },
      { field: "Created", width: 170, flex: 0, cellClass: "dim", valueFormatter: cell => cell.value ? stamp(cell.value) : "unknown time" },
      { field: "Start", headerName: "Vector", width: 260, flex: 0, cellClass: "dim mono", valueFormatter: cell => cell.value ? cell.value + " …" : "" }
    ], rows, { pagination: false, defaultColDef: { sortable: false, filter: false, resizable: true } });
    const texts = Number(answer.texts || 0), dimensions = rows.length ? Number(rows[0].Dimensions || 0) : 0;
    $("cacheNewer").disabled = cachePage === 0; $("cacheOlder").disabled = !cacheMore;
    return [rows.length ? `Rows ${cachePage * 50 + 1}–${cachePage * 50 + rows.length}` : "No rows",
      texts ? `${texts.toLocaleString()} texts, ${dimensions.toLocaleString()} dimensions each` : "Empty",
      texts && answer.newest ? `Newest ${age(answer.newest)}` : "", cacheSearch ? `Search: ${cacheSearch}` : ""].filter(Boolean).join(" | ");
  });
}

// Code: the index of eve's own code through find_code, the pieces most others call until something is searched for.
let codeSearch = "";
async function loadCode() {
  await readPage($("codeStatus"), "the code index", async () => {
    const answer = await callNewest("find_code", { words: codeSearch });
    const cards = answer.cards || [];
    dataTable($("codeTable"), [
      { field: "name", width: 280, flex: 0, tooltipField: "name", headerComponent: headerFilter({ title: "Name", value: () => codeSearch, apply: value => { codeSearch = value; loadCode(); } }) },
      { field: "says", headerName: "What It Does", flex: 1, tooltipField: "says" },
      { field: "where", headerName: "Where", width: 300, flex: 0, cellClass: "dim", tooltipField: "where" },
      { field: "calls", headerName: "Calls", width: 90, flex: 0, type: "rightAligned", tooltipValueGetter: cell => cell.data.callsNames },
      { field: "calledBy", headerName: "Called By", width: 110, flex: 0, type: "rightAligned", tooltipValueGetter: cell => cell.data.calledByNames }
    ], cards.map(card => ({ ...card, where: `${card.path}, line ${card.fromLine}`, calls: card.calls.length, callsNames: card.calls.join("\n"), calledBy: card.calledByCount, calledByNames: card.calledBy.join("\n") })),
      { pagination: false, defaultColDef: { sortable: false, filter: false, resizable: true } });
    return [`Pieces: ${Number(answer.pieces || 0).toLocaleString()}`, codeSearch ? `Nearest to ${codeSearch}: ${cards.length}` : `Most called: ${cards.length}`].join(" | ");
  });
}

async function checkCache() {
  const text = $("cacheCheckText").value.trim();
  if (!text) { $("cacheCheckResult").textContent = "Write a text first."; return; }
  $("cacheCheck").disabled = true;
  try { $("cacheCheckResult").textContent = (await callTool("get_cache", { check: text })).message; }
  catch (error) { sayFailed($("cacheCheckResult"), "The text could not be checked, press Check again", error); }
  finally { $("cacheCheck").disabled = false; }
}

// Users: everybody who has used eve, through list_users, each said as a person: who, what they last did and since when.
async function loadUsers() {
  await readPage($("usersStatus"), "the users", async () => {
    const answer = await callTool("list_users", {});
    const users = (answer.users || []).map(user => ({ ...user, name: (user.name || whoName(user.userId)) + (user.asking ? ", you" : "") }));
    const channel = name => name ? name[0].toUpperCase() + name.slice(1) : "";
    const ago = iso => { const since = age(iso); return since === "just now" ? since : since + " ago"; };
    dataTable($("usersTable"), [
      { field: "name", headerName: "Name", tooltipField: "userId" },
      { field: "lastUsed", headerName: "Last Used", filter: false, valueFormatter: cell => cell.value ? ago(cell.value) : "" },
      { field: "channel", headerName: "Through", valueFormatter: cell => channel(cell.value) },
      { field: "firstUsed", headerName: "Since", filter: false, valueFormatter: cell => cell.value ? stamp(cell.value) : "" },
      { field: "transcripts", headerName: "Transcripts", type: "rightAligned", filter: false, valueFormatter: cell => (cell.value || 0).toLocaleString() }
    ], users, { pagination: false });
    return users.length ? `Users: ${users.length.toLocaleString()}` : "Nobody has used eve yet";
  });
}

// What adding somebody came to, the one time their password is shown, from this page's own press or a chat's ask pressed here.
const personAdded = answer => [`${answer.userPrincipalName} ${answer.inGroup ? "added to" : "made, but not yet in"} ${answer.group}`, `One-time password: ${answer.oneTimePassword}`, answer.note];

// add_user from this page, whose press makes the account at once; a chat's call only asks.
async function addUser() {
  const name = $("addUserName").value.trim();
  if (!name) { $("addUserResult").textContent = "Write the account's name first."; return; }
  $("addUserRun").disabled = true;
  $("addUserResult").textContent = "Adding";
  try {
    const answer = await callTool("add_user", Object.assign({ name: name }, $("addUserDisplayName").value.trim() ? { displayName: $("addUserDisplayName").value.trim() } : {}));
    $("addUserResult").textContent = personAdded(answer).join("\n");
  } catch (error) { sayFailed($("addUserResult"), "Nobody was added, press Add again", error); }
  finally { $("addUserRun").disabled = false; }
}

// The errors pipeline's own call, run now: what it read and each cause it put on the queue, as the next quarter hour would have.
async function triageErrors() {
  $("triageRun").disabled = true;
  $("triageResult").textContent = "Reading the errors";
  try {
    const answer = await callTool("triage_errors", {});
    const items = (answer.items || []).map(item => `${item.itemId} ${item.status}: ${item.title}`);
    $("triageResult").textContent = [answer.message, ...items].join("\n");
  } catch (error) { sayFailed($("triageResult"), "The errors could not be read, press Run again", error); }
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
  await readPage($("logsStatus"), "the logs", async () => {
    const answer = await callNewest("get_logs", logArgs(logsCursors.length ? { before: logsCursors[logsCursors.length - 1] } : {}));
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
    $("logsNewer").disabled = !logsCursors.length; $("logsOlder").disabled = !logsMore;
    return [logsRows.length ? `Rows ${logsRows.length.toLocaleString()}` : "No rows", logsRange,
      logsSearch ? `Search: ${logsSearch}` : "", `Last updated ${formatClock(new Date())}`].filter(Boolean).join(" | ");
  }, quiet);
  // The newest page reads itself again every 20 seconds while Logs is open, since the table writes on its own clock.
  clearTimeout(logsTimer);
  logsTimer = setTimeout(() => { if (switchOn($("logsAuto")) && !logsCursors.length && !$("page-logs").hidden && logsView !== "deploy") loadLogs(true); }, AUTO_REFRESH_MILLISECONDS);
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
  const read = search => callTool("get_logs", { range: "Today", types: "deploy", search: search, offsetMinutes: -new Date().getTimezoneOffset() });
  await readPage($("deployStatus"), "the deploy", async () => {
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
    return [`Steps ${rows.length}`, failed ? `${failed} failed` : "", `Last updated ${formatClock(new Date())}`].filter(Boolean).join(" | ");
  }, quiet);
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
  } catch (error) { sayFailed($("logsStatus"), "Nothing was copied, press Copy again", error); }
}

// The dashboard's two cost widgets draw from one answer: the second, asked while the first is still being read, waits for the same one.
let dashboardCostRead = null;
function readDashboardCost() {
  if (!dashboardCostRead) dashboardCostRead = callTool("get_cost", { days: 5 }).finally(() => { dashboardCostRead = null; });
  return dashboardCostRead;
}

// The dashboard: widgets chosen from every page, each placed where the owner last left it; Add Widget lists those not on it yet, and a widget's ✕
// takes it off. Which are on it, and where, are kept in this browser.
const DASHBOARD_WIDGETS = [
  { id: "waitingAsks", title: "Pending Approval", about: "Every yes I am waiting on, and what only your press starts", body: "fill scroll", position: { w: 60, h: 4 }, top: true, draw: loadWaitingAsks },
  { id: "dashboardTeam", title: "Team", about: "Each manager on the five-minute clock: what it last did, when it goes next, and who is stuck", body: "fill scroll", position: { w: 60, h: 4 }, top: true,
    draw: async () => drawQueueWidget($("dashboardTeam"), teamWidget) },
  { id: "dashboardCost", title: "Cost Summary", about: "Each of the last five days' spend by service, as billed, from Cost", body: "chart", position: { w: 40, h: 12 },
    draw: async () => drawChart($("dashboardCost"), await readDashboardCost()) },
  { id: "dashboardJobs", title: "Spend by Job", about: "Each of the last five days' model spend by the job that paid for it, from Spend", body: "chart", position: { w: 40, h: 12 },
    draw: async () => drawJobChart($("dashboardJobs"), await readDashboardCost()) },
  { id: "whatsNew", title: "What's New", about: "The latest releases", body: "fill scroll", position: { w: 20, h: 12 }, draw: async () => drawQueueWidget($("whatsNew"), whatsNewWidget) },
  { id: "dashboardNext", title: "What's Next (Team)", about: "The five items eve and her team take up next, in the order they build them, from the Queue", body: "fill scroll", position: { w: 20, h: 6 },
    draw: async () => drawQueueWidget($("dashboardNext"), whatsNextWidget()) },
  { id: "dashboardMine", title: "What's Next (Me)", about: "Five things of your own, what is due first, from the Queue", body: "fill scroll", position: { w: 20, h: 6 }, beside: "dashboardNext",
    draw: async () => drawQueueWidget($("dashboardMine"), whatsNextWidget(QUEUE_ME)) },
  { id: "dashboardInFlight", title: "In Flight", about: "What eve is at work on now, how long it has run and how long it has left, from the Queue", body: "fill scroll", position: { w: 20, h: 6 },
    draw: async () => drawQueueWidget($("dashboardInFlight"), inFlightWidget()) },
  { id: "dashboardBurndown", title: "Queue Activity", about: "What each of the last seven days added and closed, eve's items and yours, and the total left, from the Queue", body: "chart", position: { w: 40, h: 12 },
    draw: async () => drawQueueActivity($("dashboardBurndown"), await callTool("get_queue_items", { burndown: QUEUE_ACTIVITY_DAYS, timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone })) },
  { id: "dashboardQueue", title: "Queue", about: "Your open items, drawn as the Queue page draws them", body: "fill scroll", position: { w: 30, h: 8 },
    draw: async () => drawQueueWidget($("dashboardQueue"), {
      read: async () => {
        const answer = await callTool("get_queue_items", { owner: "Owner" });
        queueYou = answer.you || queueYou;
        return (answer.items || []).filter(item => item.status !== "Done" && item.status !== "Dropped");
      },
      draw: (element, items) => { element.classList.add("queue-list"); drawQueueTree(element, items, { open: openOnQueue, drag: false, fields: true }); }
    }) },
  { id: "dashboardErrors", title: "Errors", about: "Every error Logs holds over the range chosen", body: "fill scroll", position: { w: 30, h: 8 },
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
  { id: "dashboardBenchmarks", title: "Benchmarks", about: "Each set and where it stands, from Benchmarks", body: "fill scroll", position: { w: 30, h: 8 },
    draw: async () => {
      const sets = (await callTool("list_benchmarks", {})).benchmarks || [];
      $("dashboardBenchmarks").innerHTML = sets.map(set => `<div class="widget-line">${setBadge(set)} ${escapeText(set.title)} <span class="dim">${Number(set.loaded || 0).toLocaleString()} of ${Number(set.published || 0).toLocaleString()} loaded</span></div>`).join("");
    } }
];
const DASHBOARD_DEFAULT = ["waitingAsks", "dashboardTeam", "dashboardNext", "dashboardMine", "dashboardInFlight", "dashboardCost", "dashboardJobs", "whatsNew"];
// A widget added from Add Widget arrives one column wide and this many rows high, for the owner to size; the default dashboard keeps its sizes.
const NEW_WIDGET_HEIGHT = 4;
let dashboardAdded = null;

// A dashboard chosen before one of these was a widget is given it once, and one taken off after that stays off; one that names a neighbor
// is given only where that neighbor is, and right after it.
const GIVEN_ONCE = [["eve.dashboard.waitingAsks", "waitingAsks"], ["eve.dashboard.team", "dashboardTeam"], ["eve.dashboard.mine", "dashboardMine", "dashboardNext"]];
function withGivenOnce(chosen) {
  const missing = GIVEN_ONCE.filter(([key]) => !localStorage.getItem(key));
  if (!missing.length) return chosen;
  const given = missing.filter(([, id]) => !chosen.includes(id)).reduceRight((kept, [, id, neighbor]) =>
    neighbor ? kept.flatMap(each => each === neighbor ? [each, id] : [each]) : [id, ...kept], chosen);
  saveDashboardChosen(given);
  return given;
}

function dashboardChosen() {
  try { const chosen = JSON.parse(localStorage.getItem("maas.dashboard.widgets") || "null"); if (Array.isArray(chosen)) return withGivenOnce(chosen).filter(id => DASHBOARD_WIDGETS.some(widget => widget.id === id)); }
  catch (error) { /* the default stands */ }
  return [...DASHBOARD_DEFAULT];
}

function saveDashboardChosen(chosen) { try { localStorage.setItem("maas.dashboard.widgets", JSON.stringify(chosen)); GIVEN_ONCE.forEach(([key]) => localStorage.setItem(key, "given")); } catch (error) { /* kept for this visit */ } }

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
    + buttonPrimitive({ words: "Add", icon: "E710", main: true, data: { add: widget.id } }) + `</div>`).join("") : `<div class="note">Every widget is on the dashboard.</div>`;
  $("widgetPicker").querySelectorAll("[data-add]").forEach(button => button.onclick = () => changeDashboard(dashboardChosen().concat(button.dataset.add), button.dataset.add));
}

async function loadDashboard() {
  const chosen = dashboardChosen();
  const widgets = chosen.map(id => DASHBOARD_WIDGETS.find(widget => widget.id === id)).filter(Boolean)
    .map(widget => Object.assign({}, widget, { remove: id => changeDashboard(dashboardChosen().filter(each => each !== id)) },
      widget.id === dashboardAdded ? { position: { h: NEW_WIDGET_HEIGHT }, arrived: true } : {}));
  if (!dashboard) {
    dashboard = addWidgets($("dashboard"), "maas.dashboard", widgets, true);
    $("dashboardColumns").value = dashboard.choice;
  }
  dashboardAdded = null;
  await Promise.all(widgets.map(async widget => {
    const status = $(widget.id + "Status");
    // Only a failure is cleared, since a widget may hold a status or a choice of its own there.
    if (status && status.dataset.failed) { status.textContent = ""; delete status.dataset.failed; }
    try { await widget.draw(); }
    catch (error) { if (status) { sayFailed(status, notRead(status, widget.title), error); status.dataset.failed = "true"; } }
  }));
  markUpdated($("dashboard"));
}

// The Queue: each open item of the chosen owner and subject, most important first, through get_queue_items, in a box per subject that expands and
// collapses; an item pressed opens in the details pane at the right, whose width is dragged by the bar between them, its fields saved and its
// history read there; dragged onto another, an item takes that one's position and parent; a child sits under its parent, indented.
let queueAll = [], queueDone = [], queueItems = [], queueOpen = null, queueYou = "", queueReadAt = null;
// Two queues, the person's and eve's, which holds what any manager, developer or tester of hers still owns; the keys across the page choose which of its
// items show. decision-the-queue-has-two-names-the-owners-and-eves
const queueMe = () => (tokenClaims().email || tokenClaims().name || "Me").split("@")[0];
const queueOwnerName = owner => owner === "Eve" ? "Eve" : owner === queueYou || owner === "Owner" ? queueMe() : owner;
// Who said or saved a thing, by name: the signed-in person's sign-in id or address reads as their name from the token, another's as Users has it, and
// an id nobody's name is known for as Somebody Else, never the id.
const peopleNames = new Map(), PERSON_ID = /^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i;
const isSignedIn = id => { const claims = tokenClaims(); return id === claims.oid || (!!queueYou && id === queueYou) || (!!claims.email && id.toLowerCase() === claims.email.toLowerCase()); };
function whoName(id) {
  if (!id || id.toLowerCase() === "eve") return "Eve";
  if (id === "both") return "Both";
  if (isSignedIn(id)) return tokenClaims().name || queueMe();
  return peopleNames.get(id) || (PERSON_ID.test(id) ? "Somebody Else" : id);
}
// The names of the people a page is about to say, read from Users once and only when one is not known; without them a page still says Somebody Else.
let peopleRead = null;
async function knowPeople(ids) {
  if (!ids.some(id => PERSON_ID.test(id || "") && !isSignedIn(id) && !peopleNames.has(id))) return;
  peopleRead = peopleRead || callTool("list_users", {}).then(answer => (answer.users || []).forEach(user => { if (user.name) peopleNames.set(user.userId, user.name); }))
    .catch(() => { peopleRead = null; });
  await peopleRead;
}
const queueWho = whoName;
const QUEUE_ME = "me", QUEUE_EVE = "eve", QUEUE_STATES = ["active", "todo", "pending", "blockers", "done"];
let queueState = "active", queueWhose = QUEUE_ME;
const queueOwnerKey = owner => owner === "Eve" || QUEUE_AGENT.test(owner || "") ? QUEUE_EVE : QUEUE_ME;
const QUEUE_AGENT = /__QUEUEAGENT__/;
const queueIsWhose = item => queueOwnerKey(item.owner) === queueWhose;
const queueNames = () => [[QUEUE_ME, queueMe(), "person"], [QUEUE_EVE, "Eve", "robot"]];

// #queue/eve/done opens eve's queue with one key down.
function openQueue(whose, state) {
  queueWhose = whose || QUEUE_ME;
  // An item of the queue left goes from the details with it, so what is read there is always in the list beside it.
  const reading = queueAll.concat(queueDone).find(item => item.itemId === queueOpen);
  if (reading && !queueIsWhose(reading)) queueOpen = null;
  queueState = QUEUE_STATES.includes(state) ? state : "active";
  showQueueState();
  loadQueue();
}
function showQueueState() { document.querySelectorAll("#queueStates button").forEach(button => button.classList.toggle("down", button.dataset.state === queueState)); }
// A key pressed changes what is shown of what was already read, and the address with it, so a link kept opens the same view.
function setQueueState(state) {
  queueState = state;
  history.replaceState(null, "", `#queue/${queueWhose}/${state}`);
  showQueueState();
  showQueueFiltered();
  // Active's lists read themselves again and move the page's time; the other keys show the queue as it was last read.
  if (state !== "active" && queueReadAt) markUpdated($("queueStatus"), queueReadAt);
}
// An item pressed on another page opens in eve's queue, or in the person's once the queue is read and says it is theirs.
function openOnQueue(id) { queueOpenAfterLoad = id; location.hash = `#queue/${QUEUE_EVE}/todo`; }
// An item pressed in the Dashboard's Queue widget, opened once the Queue page has read the queue.
let queueOpenAfterLoad = null;

// A subject reads as resources are named, lowercase and hyphenated, so an older "Web Interface" and a newer "web-interface" are one box.
const queueSubjectName = text => (text || "").toLowerCase().split(/[\s_-]+/).filter(Boolean).join("-");
const queuePretty = subject => subject.split("-").map(word => word ? word[0].toUpperCase() + word.slice(1) : word).join(" ");
const queueStored = (key, fallback) => { try { return JSON.parse(localStorage.getItem(key) || "null") ?? fallback; } catch (error) { return fallback; } };
const queueStore = (key, value) => { try { localStorage.setItem(key, JSON.stringify(value)); } catch (error) { /* kept for this visit */ } };

// An item's place in the owner's own order: where he last dragged it, or its Priority until he has. Priority is eve's build order and a drag
// never writes it. decision-priority-is-the-build-order-position-is-the-owners
const queuePlace = item => item.position ?? item.priority;
const byQueuePlace = (a, b) => queuePlace(a) - queuePlace(b) || a.priority - b.priority;

// The order within each parent, as Sort is set: the owner's own order, Priority as eve builds, the day due with undated items last, or newest change first.
const queueOrder = () => {
  const sort = $("queueSort").value;
  if (sort === "priority") return (a, b) => a.priority - b.priority;
  if (sort === "due") return (a, b) => (a.due || "9999").localeCompare(b.due || "9999") || a.priority - b.priority;
  if (sort === "changed") return (a, b) => changedWhen(b).localeCompare(changedWhen(a));
  return byQueuePlace;
};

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

function drawQueue() {
  // Active is short lists of its own, drawn in the page's one list box; the other keys are filters over the whole queue.
  const searched = !!queueSearchText();
  if (queueState === "active" && !searched) { drawActive($("queueRows")); return; }
  drawQueueTree($("queueRows"), queueItems, { open: id => openQueueDetail(id), drag: true, expanded: searched });
}

// Which row wears the pressed look, moved as an item opens or closes; the lists are not drawn again for it, so nothing on them moves or goes.
function showQueueChosen() {
  $("queueRows").querySelectorAll(".queue-pill").forEach(pill => pill.classList.toggle("chosen", !!queueOpen && pill.dataset.open === queueOpen));
}

// A group's open state, kept in this browser: toggled when its pill is pressed, opened when an item is dropped or added into it.
function toggleQueueExpanded(id, open) {
  const now = new Set(queueStored("maas.queue.expanded", []));
  if (open === true || (open === undefined && !now.has(id))) now.add(id); else now.delete(id);
  queueStore("maas.queue.expanded", [...now]);
}

// A title as its category and its few words, "Security: Your Press Only", the category one of the icons' own words; one that opens with anything else, as
// each did before, takes what it is about for its category and leaves off the name of whoever wrote it, which the quiet line says.
function titleParts(title, about) {
  const colon = title.indexOf(":"), named = title.slice(0, colon < 0 ? 0 : colon).trim().toLowerCase();
  const header = named && Object.keys(SUBJECT_ICONS).find(word => word.toLowerCase() === named);
  if (header) return { header: header, words: title.slice(colon + 1).trim(), short: true };
  const words = title.replace(CHANGE_MAKER, "").replace(/^Error in (?=\w)/, "");
  return { header: about || "", words: words && words !== title ? words[0].toUpperCase() + words.slice(1) : title, short: false };
}

// The Queue Pill, eve's one drawing of a piece of work, in every Queue Widget and on the Queue alike: icon, the category it is about, bold before the title;
// title, a few words; sentence, what it does for the person, small beneath; hover; parts, the
// quiet line's, in one order everywhere, who, where it stands, how long or when, then its build or pull request, each words or a time in flight; state,
// approved or failed, a mark before them; recurrence, when it comes back, a refresh wheel at its right; and id, what a press opens.
// sync-16 of the Octicons the categories' icons come from, since a phone has no Segoe icons.
const REFRESH_WHEEL = `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 16 16" fill="currentColor"><path d="M1.705 8.005a.75.75 0 0 1 .834.656 5.5 5.5 0 0 0 9.592 2.97l-1.204-1.204a.25.25 0 0 1 .177-.427h3.646a.25.25 0 0 1 .25.25v3.646a.25.25 0 0 1-.427.177l-1.38-1.38A7.002 7.002 0 0 1 1.05 8.84a.75.75 0 0 1 .656-.834ZM8 2.5a5.487 5.487 0 0 0-4.131 1.869l1.204 1.204A.25.25 0 0 1 4.896 6H1.25A.25.25 0 0 1 1 5.75V2.104a.25.25 0 0 1 .427-.177l1.38 1.38A7.002 7.002 0 0 1 14.95 7.16a.75.75 0 0 1-1.49.178A5.5 5.5 0 0 0 8 2.5Z"/></svg>`;
const refreshWheel = recurrence => `<span class="subject-icon refresh-wheel" role="img" title="Recurring: ${escapeText(recurrence)}" aria-label="Recurring: ${escapeText(recurrence)}">${REFRESH_WHEEL}</span>`;
const QUEUE_MARKS = { approved: ["\u2713", "The owner said yes to this item"], failed: ["\u2715", "Failed"] };
function queuePillInside(row) {
  const parts = (row.parts || []).filter(Boolean), mark = QUEUE_MARKS[row.state];
  const drawn = parts.map(part => part.since ? inFlightTime(part.since, part.usualMinutes) : part.late ? `<span class="late">${escapeText(part.late)}</span>` : escapeText(part)).join(" | ");
  const whole = row.whole || parts.map(part => part.late || (part.since ? "" : part)).filter(Boolean).join(" | ");
  return subjectIcon(row.icon) + `<span class="pill-text"><span class="pill-title">${row.icon ? `<b>${escapeText(row.icon)}</b>: ` : ""}${escapeText(row.title)}</span>`
    + (row.sentence ? `<span class="pill-sentence" title="${escapeText(row.sentence)}">${escapeText(row.sentence)}</span>` : "")
    + (drawn || mark ? `<span class="status-line" title="${escapeText(whole)}">${mark ? `<span class="mark ${row.state}" role="img" aria-label="${mark[1]}" title="${mark[1]}">${mark[0]}</span> ` : ""}${drawn}</span>` : "") + `</span>`
    + updatedBadge(row) + (row.recurrence ? refreshWheel(row.recurrence) : "");
}
// When an item last really changed, in the badge every page has: the time alone today, the day before that. Open work nobody has touched in three days
// stands out; a recurring item is measured by the day it is due instead.
const changedWhen = item => item.changedAt || item.savedAt, STALE_DAYS = 3;
function updatedBadge(row) {
  if (!row.changedAt) return "";
  const today = formatDate(row.changedAt) === formatDate(new Date()), stale = row.goesStale && Date.now() - Date.parse(row.changedAt) > STALE_DAYS * DAY_MILLISECONDS;
  return `<span class="state-badge ${stale ? "partial" : "none"} item-updated" title="${escapeText(`Last Updated: ${whenShort(row.changedAt)}${stale ? `, more than ${STALE_DAYS} days ago` : ""}`)}">${escapeText(today ? formatClock(row.changedAt).replace(/:\d\d (?=[AP]M)/, " ") : formatDate(row.changedAt))}</span>`;
}
const queuePill = (row, chosen, attributes) =>
  `<span class="pill pill-full queue-pill${chosen || ""}"${attributes || ""}${row.id ? ` data-open="${escapeText(row.id)}"` : ""} title="${escapeText(row.hover || "")}">${queuePillInside(row)}</span>`;

// What an item is about where its title does not say: the first of these its subject names, else nothing, drawn as eve's e.
const SUBJECT_WORDS = [["Cost", "cost|budget|spend"], ["Hardware", "hearth|hardware"], ["Security", "security"], ["Memory", "memory|medallion|chunking|graph|recall|enrich"],
  ["Error", "errors?|stabilization"], ["Testing", "test|evaluations?|benchmarks?"], ["Documentation", "documentation|decisions?|dissertation"], ["Queue", "queue|approvals"],
  ["Developer", "agent|scheduled|scheduling"], ["DevOps", "development|deploy|redundancy|reproducible"], ["Interface", "interface|formatting|web"]].map(([word, names]) => [word, new RegExp(`(^|-)(${names})(-|$)`)]);
const subjectWord = subject => (SUBJECT_WORDS.find(([, names]) => names.test(subject || "")) || [""])[0];

// A run closes its Progress with its pull request and its own name, ". #708, Developer 1", which the quiet line gives once in places of their own.
// A pipeline's own line, "Last run 2026-12-24 07:47 UTC: Succeeded, run" and its id, reads as when it ran here, in the reader's time.
function progressParts(progress) {
  const run = /^Last run (\d{4}-\d\d-\d\d) (\d\d:\d\d) UTC: (\w+), run \S+$/.exec(progress || "");
  if (run) return { stands: `${run[3] === "Succeeded" ? "Ran" : "Failed"} ${formatWhen(run[1] + "T" + run[2] + ":00Z").replace(/:\d\d (?=[AP]M)/, " ")}`, pull: "" };
  const closing = /[.;,]\s*(#\d+)?(,?\s*(?:Developer|Tester|Worker|Hearth|Interface|Stability|Memory) \d+)?\.?$/.exec(progress || "");
  return { stands: (closing ? progress.slice(0, closing.index) : progress || "").trim(), pull: (closing && closing[1]) || "" };
}

// A due day is Central, as the queue's own order reads it; by UTC's day, what is due today read as past due from six in the evening.
// Swedish writes a day as a due is written, year first.
const isPastDue = (due, now) => due < new Intl.DateTimeFormat("sv-SE", { timeZone: CENTRAL }).format(now);

// An item as a row a Queue Pill draws: who when owner is asked for, where it stands or, in flight, its stage and time, then what a tree's row
// needs and a list does without, and its pull request.
function queueItemRow(item, options) {
  options = options || {};
  const { stands, pull } = progressParts(item.progress), ranks = options.ranks;
  const late = item.due && isPastDue(item.due, new Date()) && item.status !== "Done";
  const due = item.due ? "Due: " + formatDate(item.due + "T12:00") : ranks ? "Due: ???" : "";
  const pending = (item.waitsOn || []).some(id => queueAll.some(each => each.itemId === id));
  const title = titleParts(item.title, subjectWord(item.subject)), forThem = ownersPart(item.description).owner;
  return { id: item.itemId, icon: title.header, title: title.words, sentence: title.short ? forThem.split("\n")[0].replace(/\*\*/g, "").trim() : "", hover: forThem, state: item.approved ? "approved" : "", recurrence: item.recurrence || "",
    changedAt: item.changedAt || "", goesStale: item.status === "Open" && !item.recurrence,
    whole: options.inFlight ? item.progress : "",
    parts: [options.owner ? queueOwnerName(item.owner) : "", item.because || "", ...(options.inFlight ? [stands.split(/[\s:]/)[0], { since: item.since, usualMinutes: item.usualMinutes }] : [
      item.status !== "Open" ? item.status : "", stands || (item.status !== "Open" ? item.waitingOn : ""), pending ? "Pending Dependency" : "",
      ranks ? "Priority: " + (ranks.get(item.itemId) ?? "???") : "", late ? { late: due } : due]), pull] };
}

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
  // Every row with children starts collapsed and opens as it is pressed open, remembered in this browser; a search shows what it found expanded.
  const expanded = new Set(queueStored("maas.queue.expanded", []));
  const draw = node => {
    const children = queueSorted(nodes.filter(child => child.parent === node.id));
    const title = node.item ? node.item.title : node.title;
    const chosen = node.item && node.item.itemId === queueOpen ? " chosen" : "";
    const drag = options.drag && node.item ? ` draggable="true"` : "";
    if (!children.length && node.item)
      return `<div class="queue-node" data-node="${escapeText(node.id)}">${queuePill(queueItemRow(node.item, { ranks }), chosen, drag)}</div>`;
    const open = options.expanded || expanded.has(node.id);
    const top = node.parent ? "" : " top";
    return `<div class="subject-box queue-node" data-node="${escapeText(node.id)}"><div class="pill pill-full queue-pill subject-head${top}${chosen}"${drag} data-toggle="${escapeText(node.id)}"${node.item ? ` data-open="${escapeText(node.id)}"` : ""} title="${escapeText(node.item ? node.item.description || "" : "")}">`
      + `${node.item ? queuePillInside(queueItemRow(node.item, { ranks })) : `<span class="subject-title">${escapeText(title)}</span>`}</div>`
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
// Every font role and the one of the six sizes it takes, as the page's root sets them, so the Fonts tab shows what each thing on a page is drawn at.
const FONT_ROLES = [["page-heading", "Extra Large", "a page's heading and a figure"], ["panel-heading", "Large", "a panel's or widget's heading"],
  ["body", "Medium", "running text"], ["label", "Small", "a field's name and a quiet line"], ["caption", "Extra Small", "a badge, a tick and a chart's labels"], ["fine-print", "Extra Extra Small", "a Queue Pill's quiet line"],
  ["pill", "Small", "a pill"], ["pill-inside-pill", "Extra Small", "a pill inside a pill, on every page"], ["control", "Small", "a button or a field"],
  ["compact-control", "Small", "a toolbar's or a row's button"], ["key", "Extra Small", "a key in a row of keys"], ["table", "Medium", "a table"], ["code", "Medium", "code and raw text"]];
// Interface's parts are tabs on its page, never a level of the side bar; the last tab opened is kept in this browser and opens next time.
const INTERFACE_TABS = ["spacing", "pill", "gap", "filter", "menu", "button", "tabs", "sideBar", "photo", "chart", "idle", "popup", "box", "font", "colour"];
function keptInterfaceTab() {
  try { const kept = localStorage.getItem("eve.interfaceTab"); return INTERFACE_TABS.includes(kept) ? kept : "spacing"; } catch (error) { return "spacing"; }
}
function openInterfaceTab(tab) {
  if (!INTERFACE_TABS.includes(tab)) tab = "spacing";
  showTab("interfaceTabs", tab, {});
  try { localStorage.setItem("eve.interfaceTab", tab); } catch (error) { /* the tab lasts the visit */ }
  const today = new Date().toISOString();
  const example = (itemId, title, more) => Object.assign({ itemId: itemId, title: title, description: "An example item, never saved", status: "Open", savedAt: today }, more || {});
  const examplePill = (row, chosen, attributes) => queuePill(Object.assign({ icon: "Interface", title: "An Example", sentence: "What it does for you, in one plain sentence", parts: ["Developer 4", "Where it stands", "8:32 AM", "#700"] }, row), chosen, attributes);
  const section = (title, note, inner) => `<div class="panel"><div class="panel-title">${escapeText(title)}: ${escapeText(note)}</div><div class="pill-area">${inner}</div></div>`;
  $("interfaceStatus").textContent = "Spacing, Corners, Outline and Colours apply to every page and are kept in this browser";
  if (tab === "colour") {
    const swatch = (role, where) => `<div class="body-line"><span class="colour-swatch" style="background: var(--${role})"></span>${escapeText(role[0].toUpperCase() + role.slice(1))}: ${escapeText(where)}, ${escapeText(getComputedStyle(document.documentElement).getPropertyValue("--" + role).trim())}</div>`;
    $("interfaceView").innerHTML = `<div class="panel"><div class="panel-title">Roles: each thing on a page takes one, so Dark or Light changes them together</div>`
      + swatch("background", "behind the header, the side bar and every page, dark blue in Dark and Light alike") + swatch("surface", "a page, a panel and a pill, dark in Dark and white in Light")
      + swatch("foreground", "the outline of every box, control and pill, light in Dark and black in Light") + swatch("selected", "the page open in the side bar, a pressed key, a pressed queue item, a chosen location or question set") + `</div>`;
    return;
  }
  if (tab === "pill") {
    const group = example("primitive-example-group", "A group with children");
    const items = [group, example("primitive-example-child-one", "A child", { parentId: group.itemId }),
      example("primitive-example-child-two", "A child that waits", { parentId: group.itemId, status: "Waiting", waitingOn: "An example reason" })];
    $("interfaceView").innerHTML = section("Width fit", "as wide as its words, pressed to copy them", textPill("A pill as wide as its words") + textPill("Another"))
      + section("Nested", "a pill inside a pill is the same class, a size smaller", kindPill("A word", "noun", { tip: "An example kind" }) + kindPill("A bold word", "location", { bold: true }))
      + section("Legend", "what each color on the page stands for, in one outlined pill", legendPill(Object.entries(PACKED_ROLE_NAMES).map(([role, name]) => [`var(--packed-${role})`, name])))
      + ["on the page's own", "on pale green", "on pale blue", "on cream", "on pale lavender"].map((name, index) => section("Nested, " + name, "a pill inside a pill is light on every parent, a tier in its metal",
        [...Object.keys(KIND_PASTELS), "all"].map(kind => kindPill("A parent", kind, { role: ["", "chunk", "instruction", "prompt", "conversation"][index] })).join("") + ["Bronze", "Silver", "Gold"].map(tier => kindPill("A parent", "statement", { role: ["", "chunk", "instruction", "prompt", "conversation"][index], tier })).join(""))).join("")
      + section("Queue Pill", "a piece of work wherever one shows: its category and a few words, what it does for you, and one quiet line of who, where it stands, when and its number", examplePill({}))
      + section("Queue Pill, Categories", "each category with its icon, and eve's e where nothing says", Object.keys(SUBJECT_ICONS).map(word => examplePill({ icon: word, title: "A Few Words" })).join(""))
      + section("Queue Pill, Approved", "the owner said yes to it", examplePill({ state: "approved" }))
      + section("Queue Pill, Recurring", "it comes back on its own, and its wheel says when on hover", examplePill({ recurrence: "nightly after 2 AM Central" }))
      + section("Queue Pill, In Flight", "its time runs, and turns when it is past its usual", examplePill({ parts: ["Developer 4", "Building", { since: new Date(Date.now() - 600000).toISOString(), usualMinutes: 30 }] }) + examplePill({ parts: ["Developer 4", "Testing", { since: new Date(Date.now() - 6000000).toISOString(), usualMinutes: 30 }] }))
      + section("Queue Pill, Failed", "it could not be done", examplePill({ state: "failed" }))
      + section("Queue Pill, Chosen", "the one pressed", examplePill({}, " chosen"))
      + section("Queue Pill, Draggable", "the grab hand, brighter under the pointer", examplePill({}, "", ` draggable="true"`))
      + `<div class="panel widget"><div class="panel-title"><span>Queue Widget</span></div><div id="primitivesWidget"></div></div>`
      + `<div class="panel"><div class="panel-title">Expand and collapse: a group's pill pressed expands it, pressed again collapses it</div><div id="primitivesTree"></div></div>`;
    drawQueueTree($("primitivesTree"), items, { drag: false, open: () => { } });
    drawQueueWidget($("primitivesWidget"), { press: () => { }, read: async () => [1, 2].map(each => ({ id: "primitive-example-row-" + each, icon: "Queue", title: `Row ${each} of a list of work, which reads itself again while it shows`, parts: ["Developer 4", "8:32 AM"] })) });
    $("interfaceView").querySelectorAll(".in-flight-time").forEach(showInFlightTime);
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
      + section("Search", "narrows as you type, and its cross or Escape clears it; a page's own stands on its last line", searchPrimitive({ placeholder: "Search examples" }))
      + section("Slider", "its name, a thin track and what it is set to", sliderPrimitive({ id: "primitivesSlider", label: "Example", least: 0, most: 10, step: 1, value: 5, shown: "5" }))
      + section("Switch", "on or off, and saved at the press", switchPrimitive({ id: "primitivesSwitch", label: "Example", on: true }))
      + section("Checkbox", "yes or no, and partial where a box stands for several or means either", checkboxPrimitive({ id: "primitivesCheckbox", label: "Two", checked: true }) + checkboxPrimitive({ id: "primitivesThree", label: "Three", three: true, checked: "partial" }))
      + `<div class="panel"><div class="panel-title">Heading: a table's column narrowed from its heading, pressed to open a list or a search</div><div id="primitivesHeader"></div></div>`
      + `<div class="panel"><div class="panel-title">What it is set to</div><div class="note" id="primitivesFilterSet">Nothing chosen yet</div></div>`;
    const said = () => $("primitivesFilterSet").textContent = [...shown.querySelectorAll(".filter-control")].map(control => `${control.closest("label").firstChild.textContent}: ${control.value || "all"}`).join(" | ");
    shown.querySelectorAll(".filter-control").forEach(control => control.onchange = said);
    settleCheckboxes(shown);
    ["primitivesCheckbox", "primitivesThree"].forEach(id => $(id).onchange = () => { $("primitivesFilterSet").textContent = `Checkbox: ${checkboxState($(id))}`; });
    $("primitivesSwitch").onclick = () => { $("primitivesFilterSet").textContent = `Switch: ${switchOn($("primitivesSwitch")) ? "On" : "Off"}`; };
    $("primitivesSlider").oninput = () => showSliderValue($("primitivesSlider"), $("primitivesSlider").value);
    let headerValue = "";
    const Header = headerFilter({ title: "Example", choices: ["all", "one", "another"], value: () => headerValue, apply: value => { headerValue = value === "all" ? "" : value; $("primitivesFilterSet").textContent = `Heading: ${headerValue || "all"}`; } });
    const header = new Header(); header.init(); $("primitivesHeader").appendChild(header.getGui());
    return;
  }
  if (tab === "menu") {
    $("interfaceView").innerHTML = section("Menu", "one of a list is chosen, its name beside it", menuPrimitive({ label: "Example", choices: ["One", "Two", "Three"], value: "Two" }))
      + section("Menu, Alone", "where what it chooses is said already beside it", menuPrimitive({ title: "Example", choices: ["One", "Two", "Three"] }))
      + section("Menu, Disabled", "nothing to choose yet", menuPrimitive({ label: "Example", choices: ["One"], disabled: true }))
      + section("Expand", "a line of words that shows what is beneath it once pressed, and hides it pressed again", expandPrimitive("Example", "What is beneath it"));
    return;
  }
  if (tab === "button") {
    $("interfaceView").innerHTML = section("Plain", "any press beside others", buttonPrimitive({ words: "Example" }) + buttonPrimitive({ words: "Example", icon: "E710" }))
      + section("Main", "a box's one action", buttonPrimitive({ words: "Example", main: true }) + buttonPrimitive({ words: "Example", icon: "E710", main: true }))
      + section("Tall", "a size up, where it stands alone rather than in a row", buttonPrimitive({ words: "Example", icon: "E710", tall: true }) + buttonPrimitive({ words: "Example", icon: "E710", tall: true, main: true }))
      + section("Icon", "no words, its name on hover", buttonPrimitive({ icon: "E710", title: "Example" }) + buttonPrimitive({ icon: "E710", title: "Example", main: true }))
      + section("Drawn", "an icon alone that shows on a phone too", Object.keys(BUTTON_ICONS).map(drawn => buttonPrimitive({ drawn: drawn, title: "Example" })).join(""))
      + section("Quiet", "words alone, with no box", buttonPrimitive({ words: "Example", quiet: true }))
      + section("Pill", "a pill that a press acts on", buttonPrimitive({ words: "Example", pill: true }))
      + section("Disabled", "nothing to press yet", buttonPrimitive({ words: "Example", icon: "E710", disabled: true }) + buttonPrimitive({ words: "Example", icon: "E710", main: true, disabled: true }))
      + section("Pressed", "one held down, alone or the one chosen in a row of keys", buttonPrimitive({ words: "Example", pressed: true }) + cassettePrimitive({ data: "key", pressed: "1", keys: [["1", "One"], ["2", "Two"], ["3", "Three"]] }))
      + section("Pager", "a page back and a page on, each with its arrow on the side it goes to, and nothing to press where there is no more", pagerPrimitive({}, {}) + pagerPrimitive({ words: "Previous", disabled: true }, { words: "Next" }))
      + section("Information", "the i hanging off the corner of what it explains, pressed to open its drawing over the page", `<span class="pill">Example${informationButton("Silver Chunk")}</span>`);
    return;
  }
  if (tab === "tabs") {
    $("interfaceView").innerHTML = section("Tabs", "what sits beneath a page, each its icon and its words, the open one underlined", tabsPrimitive({ tabs: [["one", "One", "file"], ["two", "Two", "folder"], ["three", "Three", "graph"]], open: 1 }))
      + section("Words alone", "where what they list has no icon of its own", tabsPrimitive({ tabs: [["one", "One"], ["two", "Two"], ["three", "Three"]] }));
    return;
  }
  if (tab === "sideBar") {
    const line = spec => menuLinePrimitive({ still: true, ...spec }), named = (icon, words) => `<span>${drawnIcon(icon)}${escapeText(words)}</span>`;
    $("interfaceView").innerHTML = section("Side Bar", "every line its icon and its words, a group's in capitals with which way it opens, and the page that is open lit; on eve's own side bar the icon moves its line",
      `<div class="side-bar sample"><div class="nav-box"><div class="group">${line({ icon: "rows", words: "Closed", open: false })}</div></div><div class="nav-box open"><div class="group">${line({ icon: "rows", words: "Open", open: true })}</div>`
      + `<a class="in-group current">${line({ icon: "file", words: "The page that is open" })}</a><a class="in-group">${line({ icon: "folder", words: "Another page" })}</a></div></div>`)
      + `<div class="panel"><div class="panel-title">Icons: what each stands for, no two pages alike</div><div class="icon-names">${Object.entries(GROUP_ICONS).map(([name, icon]) => named(icon, name + ", a group")).join("")}${named(ADDED_GROUP_ICON, "A group you add")}`
      + `${PAGES.map(page => named(page.icon, page.name)).join("")}</div></div>`;
    return;
  }
  if (tab === "photo") {
    const drawing = "data:image/svg+xml;charset=utf-8," + encodeURIComponent(`<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 400 300"><rect width="400" height="300" fill="#7fb2d9"/><circle cx="310" cy="70" r="28" fill="#f7da7c"/><path d="M0 210 L120 110 L210 200 L290 140 L400 220 V300 H0 Z" fill="#4f7f5f"/></svg>`);
    const samples = [["With words", { name: "An Example", facts: "Who · Where · Taken Dec 9", words: "What is going on in it, two lines of it here and all of it once the picture is pressed, however much there is to say" }],
      ["With a date alone", { facts: "Taken Dec 9" }], ["Not drawn", { facts: "File from Dec 9", why: "Why there is no picture" }]];
    $("interfaceView").innerHTML = `<div class="panel"><div class="panel-title">Photo: every one the same size, pressed to see it large over the page</div><div class="photo-cards">${samples.map(([, sample]) => photoPrimitive(sample)).join("")}</div></div>`;
    $("interfaceView").querySelectorAll(".photo").forEach((photo, index) => { if (!samples[index][1].why) showPhoto(photo.querySelector("img"), samples[index][1], drawing); });
    return;
  }
  if (tab === "chart") {
    const days = ["Dec 5", "Dec 6", "Dec 7", "Dec 8", "Dec 9"], values = [3, 5, 4, 7, 6], day = Date.parse("2026-12-05T00:00:00Z"), plain = value => String(value);
    const two = [{ name: "Anthropic", values }, { name: "Azure", values: [2, 1, 3, 2, 4] }], small = { kind: "small", name: "Examples a Day", values, names: days, format: plain };
    const large = [["Bars", "how much, one beside the next", { kind: "bars", categories: days, series: [two[0]], legend: false, format: plain }], ["Bars, stacked", "how much, and of what", { kind: "bars", categories: days, series: two, ranked: true, format: plain }],
      ["Bars, sideways", "where the names are long", { kind: "bars", horizontal: true, axis: false, categories: ["A Name as Long as It Likes", "Another", "A Third"], series: days.map((name, index) => ({ name, values: [values[index], 3, 1], color: DAY_BLUES[index][0], ink: DAY_BLUES[index][1] })), format: plain }],
      ["Lines", "a number over time, or bars with a line", { kind: "lines", from: day, to: day + 4 * DAY_MILLISECONDS, whole: true, format: plain, series: [{ name: "Added", bars: true, points: values.map((y, index) => ({ x: day + index * DAY_MILLISECONDS, y })) }, { name: "Total", straight: true, points: values.map((y, index) => ({ x: day + index * DAY_MILLISECONDS, y: 8 - index })) }] }],
      ["Parts", "each one's share of a whole", { kind: "parts", parts: [{ name: "Anthropic", value: 6 }, { name: "Azure", value: 3 }, { name: "Other", value: 1 }], format: plain }]];
    $("interfaceView").innerHTML = `<div class="panel"><div class="panel-title">Small: for a box, the same on white and on each metal, and its bars alone for a heading's line</div><div class="chart-samples">`
      + ["", "Tin", "Bronze", "Silver", "Gold"].map(tier => `<div class="flow-box ${tier ? `tier-line-${tier}` : ""}">${chartPrimitive(small)}</div>`).join("") + `<div class="chart-bare">${chartPrimitive({ ...small, bare: true })}</div></div></div>`
      + large.map(([name, note]) => `<div class="panel"><div class="panel-title">${name}: ${note}</div><div class="chart activity-chart" data-sample="${name}"></div></div>`).join("");
    large.forEach(([name, , spec]) => chartPrimitive({ ...spec, into: $("interfaceView").querySelector(`[data-sample="${name}"]`) }));
    return;
  }
  if (tab === "box") {
    const sample = (name, tier, inside) => boxPrimitive({ name, look: tier ? `tier-line-${tier}` : "", inside, foot: `<div class="flow-foot">1.00 s</div>` }), line = words => `<div class="flow-text">${words}</div>`, lines = (word, many) => Array.from({ length: many }, (none, at) => line(`${word} ${at + 1}`)).join("");
    $("interfaceView").innerHTML = `<div class="panel"><div class="panel-title">Box: its own name underlined, a part's name not; with two parts each has half, and each scrolls by itself under its name</div><div class="flow box-samples">`
      + sample("An Example", "", line("What it holds")) + ["Bronze", "Silver", "Gold"].map(tier => sample(`${tier} Example`, tier, flowRun(lines("Prompt", 12), lines("What it gave", tier === "Gold" ? 1 : 12), tier === "Gold" ? "Chunk" : "Chunks"))).join("") + `</div></div>`;
    return;
  }
  if (tab === "idle") {
    $("interfaceView").innerHTML = section("Nothing Is Happening", "a stretch of a chart over time where nothing ran: one width however long it was, with what was waited on and its real time", idlePrimitive({ what: "Answering", ms: 75130 }) + idlePrimitive({ what: "Waiting", ms: 7200000 }))
      + section("Not Applicable", "where a box or a part of one has nothing, and what it waits for where it waits", emptyPrimitive() + emptyPrimitive("pending: about 9:45 AM"))
      + `<div class="panel"><div class="panel-title">On the timeline: what ran shares the rest on one scale</div><div class="turn">${turnTimes({ endMs: 100000, saidMs: 0, later: [], rows: [{ name: "Real-Time", ms: 4000, gaps: [{ what: "Answering", startMs: 4000, ms: 60000 }], steps: [{ time: "", startMs: 0, ms: 4000, color: "#9AA4AF" }] },
        { name: "Async", ms: 20000, gaps: [{ what: "Waiting", startMs: 74000, ms: 16000 }], steps: [{ time: "bronzeChunk", startMs: 64000, ms: 10000, color: "#76B7B2" }, { time: "silverChunk", startMs: 90000, ms: 10000, color: "#4E79A7" }] }] })}</div></div>`;
    return;
  }
  if (tab === "popup") {
    const open = (words, data) => buttonPrimitive({ words, data: { popup: data } });
    $("interfaceView").innerHTML = section("Popup", "what is read or looked at on its own, over the page; its name, its x, and only what is inside scrolls", open("Open One", "plain") + open("With Keys and Buttons", "whole"));
    const samples = { plain: { name: "An Example", inside: `<div class="lead">What it has to say</div>` },
      whole: { name: "An Example", look: "wide", keys: cassettePrimitive({ data: "key", pressed: "1", keys: [["1", "One"], ["2", "Two"]] }), inside: Array.from({ length: 40 }, (none, index) => `<div class="lead">Line ${index + 1}</div>`).join(""), foot: buttonPrimitive({ words: "Example" }) } };
    $("interfaceView").querySelectorAll("[data-popup]").forEach(button => button.onclick = () => popupPrimitive(samples[button.dataset.popup]));
    return;
  }
  if (tab === "gap") {
    const gap = (size, note) => section(size[0].toUpperCase() + size.slice(1), note, `<div style="display: flex; column-gap: var(--gap-${size})">${textPill("One")}${textPill("Two")}${textPill("Three")}</div>`);
    $("interfaceView").innerHTML = gap("small", "4px at Normal spacing, the default between things") + gap("medium", "8px, between groups") + gap("large", "16px, between sections");
    return;
  }
  $("interfaceView").innerHTML = section("Spacing", "every gap, padding and table row", textPill("One") + textPill("Two") + textPill("Three"))
    + `<div class="panel"><div class="panel-title">The same on a queue pill</div>${examplePill({})}</div>`;
}

// A row dragged near or past a scrolling panel's top or bottom scrolls the panel, so a parent out of sight can still be reached.
document.addEventListener("dragover", event => {
  const scroller = (document.querySelector(".dragging") || { closest: () => null }).closest(".scroll");
  if (!scroller) return;
  const box = scroller.getBoundingClientRect(), edge = 40;
  if (event.clientY < box.top + edge) scroller.scrollTop -= Math.min(25, box.top + edge - event.clientY);
  else if (event.clientY > box.bottom - edge) scroller.scrollTop += Math.min(25, event.clientY - box.bottom + edge);
}, true);

// Colours, Dark or Light, pressed at the page's foot and set on the page's root so every role follows; kept in this browser alone as Spacing is, Dark until one is picked.
function applyColours(choice) {
  const kept = choice === "light" ? "light" : "dark";
  document.documentElement.dataset.colours = kept;
  document.querySelectorAll("#colourSteps button").forEach(button => button.classList.toggle("down", button.dataset.colours === kept));
  colourDiagrams();
  return kept;
}

// Each setting of three steps sets one value on the page's root, so every page follows it, and is kept in this browser alone as Zoom is:
// Spacing, the multiple every gap, padding and table row is drawn at; Corners, the one radius; Outline, the one line's weight.
const STEP_SETTINGS = {
  spacing: { variable: "--spacing", steps: { "-1": "0.75", "0": "1", "1": "1.25" } },
  corner: { variable: "--corner-radius", steps: { "-1": "0px", "0": "6px", "1": "12px" } },
  outline: { variable: "--outline-weight", steps: { "-1": ".5px", "0": "1px", "1": "2px" } }
};
function applyStepSetting(name, step) {
  const setting = STEP_SETTINGS[name];
  const kept = setting.steps[String(step)] !== undefined ? String(step) : "0";
  document.documentElement.style.setProperty(setting.variable, setting.steps[kept]);
  document.querySelectorAll(`#${name}Steps button`).forEach(button => button.classList.toggle("down", button.dataset.step === kept));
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
    const answer = await callTool("set_queue_item", { title: queuePretty(subject), subject: subject, owner: queueYou || "Owner",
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
  $("queueSplit").style.setProperty("--detail-width", queueStored("maas.queue.detailWidth", 420) + "px");
}

function showQueueEmpty() {
  showQueueDetail();
  $("queueDetail").innerHTML = `<div class="dim">Press an item to see it here, or Add one.</div>`;
}

// Who an item can be passed to, the one given chosen; one of eve's own is a choice only while it holds the item, so a save never takes it away unasked.
function queueOwnerChoices(chosen) {
  const agent = QUEUE_AGENT.test(chosen || ""), held = agent || chosen === "Eve" ? chosen : queueYou || "Owner";
  return { value: held, choices: [[queueYou || "Owner", queueMe()], ["Eve", "Eve"]].concat(agent ? [[chosen, chosen]] : []) };
}
const queueNewOwner = () => queueWhose === QUEUE_EVE ? "Eve" : "Owner";

// An item pressed shows in the details pane: its fields, saved as one new row, and its history, every row it has had, newest first.
async function openQueueDetail(itemId) {
  const item = queueAll.concat(queueDone).find(each => each.itemId === itemId);
  if (!item) return;
  queueOpen = itemId;
  showQueueChosen();
  showQueueDetail();
  const field = (label, inner) => `<label class="detail-field"><span>${label}</span>${inner}</label>`;
  $("queueDetail").innerHTML = `<div class="detail-head"><input id="queueTitle" class="detail-title" title="Title" value="${escapeText(item.title)}">${buttonPrimitive({ drawn: "cancel", id: "queueDetailClose", title: "Close the details" })}</div>`
    + `<input id="queueSubject" type="hidden" value="${escapeText(item.subject || "")}">`
    + `<div class="detail-pair">` + field("Due", `<input id="queueDue" type="date" value="${escapeText(item.due || "")}">`)
    + field("Owner", menuPrimitive({ id: "queueOwner", ...queueOwnerChoices(item.owner) })) + `</div>`
    + field("Status", menuPrimitive({ id: "queueStatusPick", value: item.status, choices: ["Open", "Waiting", "Blocked", "Done", "Dropped"] }))
    + `<div id="queueWaitingField">` + field("Waiting On", `<input id="queueWaitingOn" value="${escapeText(item.waitingOn || "")}" placeholder="Why it waits and on whom">`) + `</div>`
    + field("Description", `<div id="queueDescriptionView" class="rules description-view" title="Press to edit; written in Markdown"></div><textarea id="queueDescription" rows="8" hidden>${escapeText(item.description || "")}</textarea>`)
    + `<div class="dim" id="queueDetailStatus"></div>`
    + `<div class="detail-section">Comments</div>`
    + `<textarea id="queueComment" class="comment-box" rows="3" placeholder="A new comment, or why it is complete or dropped"></textarea>`
    + `<div class="detail-buttons">${buttonPrimitive({ words: "Comment", icon: "E8BD", id: "queueCommentSave" })}`
    + buttonPrimitive({ words: "Save", icon: "E74E", main: true, id: "queueSave", title: "Save every field as it stands, with the comment if there is one" })
    + (item.status === "Dropped" ? "" : buttonPrimitive({ words: "Delete", icon: "E74D", id: "queueDelete", title: "Drop it from every list but Done, its history kept; choosing its Status again brings it back" })) + `</div>`
    + `<div id="queueComments" class="dim">Reading its comments</div>`
    + `<div class="detail-section">History</div>`
    + `<div class="history-timeline" id="queueTimelineBox" hidden>${sliderPrimitive({ id: "queueTimeline", label: "Timeline", least: 0, most: 0, step: 1, value: 0, wide: true, title: "Move to see the item as it stood at each change" })}<div id="queueTimelineAt" class="timeline-at"></div></div>`
    + `<div id="queueHistory" class="dim">Reading its history</div>`;
  $("queueDetailClose").onclick = () => { queueOpen = null; showQueueEmpty(); showQueueChosen(); };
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
  const showDescription = () => { $("queueDescriptionView").innerHTML = descriptionHtml($("queueDescription").value) || `<div class="dim">No description; press to write one.</div>`; $("queueDescriptionView").hidden = false; $("queueDescription").hidden = true; };
  $("queueDescriptionView").onclick = pressed => { if (pressed.target.closest(".expand-part")) return; $("queueDescriptionView").hidden = true; $("queueDescription").hidden = false; $("queueDescription").focus(); };
  $("queueDescription").addEventListener("blur", showDescription);
  showDescription();
  $("queueCommentSave").onclick = () => { const comment = $("queueComment").value.trim(); if (comment) saveQueueItem(queueCommentChange(itemId, comment), true, true); };
  // Delete is a soft delete: the item is Dropped and nothing is removed, so it asks no confirmation; a comment typed is kept as why.
  if ($("queueDelete")) $("queueDelete").onclick = () => saveQueueItem(queueDeleteChange(itemId, $("queueComment").value.trim()), true, false, true);
  // Save keeps what the fields say, Status included; a comment typed goes with it, so finishing an item is choosing Done and pressing Save.
  $("queueSave").onclick = () => { const change = fields(), comment = $("queueComment").value.trim(); if (comment) change.comment = change.status === "Done" ? "Completed: " + comment : change.status === "Dropped" ? "Dropped: " + comment : comment; saved = JSON.stringify(fields()); saveQueueItem(change, true, true, queueClosing(item, change.status)); };
  try {
    const history = ((await callTool("get_queue_items", { itemId: itemId })).history || []).slice().reverse();
    await knowPeople(history.map(row => row.savedBy));
    if (queueOpen !== itemId) return;
    const comments = queueCommentsAdded(history.slice().reverse()).reverse();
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
  } catch (error) { sayFailed($("queueHistory"), "Its history could not be read, press the item again", error); }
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
      + `<div class="${changed.includes("description") ? "changed" : ""}">Description${changed.includes("description") ? ", changed here" : ""}</div><div class="rules">${descriptionHtml(row.description) || "none"}</div>`
      + (row.comment ? `<div class="comment-text">${escapeText(row.comment)}</div>` : "");
  };
  slider.oninput = show;
  show();
}

// Deleting an item drops it, keeping every row it has had; its comment says it was deleted, or why when a reason was typed.
const queueDeleteChange = (itemId, why) => ({ itemId: itemId, status: "Dropped", waitingOn: "", comment: "Dropped: " + (why || "deleted from its panel") });
// A comment is added beneath what is there, so it wipes out nobody's note; an approval is sent whole, since it counts only at a comment's start.
const queueCommentChange = (itemId, words) => /^approved/i.test(words) ? { itemId: itemId, comment: words } : { itemId: itemId, addComment: words };
// Each saved comment with only what it added, oldest first, since a row whose note was added holds the ones before it too.
// The time a note was saved, which the page already shows beside its writer.
const SAVED_LINE = /\n\(saved [-0-9T:Z]+\)$/;
const queueCommentsAdded = rows => rows.filter(row => row.comment).map((row, index, all) => {
  const before = index ? all[index - 1].comment : "";
  return { savedAt: row.savedAt, savedBy: row.savedBy, comment: (before && row.comment.startsWith(before) ? row.comment.slice(before.length).trim() : row.comment).replace(SAVED_LINE, "") };
}).filter(row => row.comment);
// An item saved as Done or Dropped from another status leaves the pane and the list together, since the list shows what is still to do.
const queueClosing = (item, status) => (status === "Done" || status === "Dropped") && item.status !== status;
// What an ended item freed, named on the page once the list is read again, so finishing one thing shows what it moved up.
const queueFreed = freed => (freed || []).length ? "Ready now: " + freed.map(item => item.title).join(", ") : "";
// A save from the pane keeps the pane as it is, so the next field is not redrawn under the cursor; a comment reopens it to show itself.
async function saveQueueItem(change, fromDetail, reopen, close) {
  const line = fromDetail ? $("queueDetailStatus") : $("queueStatus");
  line.textContent = "Saving";
  try {
    const answer = await callTool("set_queue_item", change);
    line.textContent = answer.saved ? "Saved " + formatClock(new Date()) : answer.message;
    if (answer.saved && close && queueOpen === change.itemId) { queueOpen = null; showQueueEmpty(); $("queueStatus").textContent = line.textContent; }
    await loadQueue();
    if (queueFreed(answer.freed)) $("queueStatus").textContent = queueFreed(answer.freed);
    if (answer.saved && fromDetail && !close && (reopen || !change.itemId)) openQueueDetail(change.itemId || (answer.item && answer.item.itemId));
  } catch (error) {
    sayFailed(line, "The item was not saved, press Save again", error);
  }
}

const queueSearchText = () => $("queueSearch").value.trim().toLowerCase();
const queueHolds = (item, search) => [item.title, item.description, item.comment, item.progress, item.waitingOn, item.subject, item.itemId].some(text => (text || "").toLowerCase().includes(search));
// What a search found, each with the items it sits under, so a row found inside a parent is still drawn inside it.
function withQueueParents(found) {
  const every = new Map(queueAll.concat(queueDone).map(item => [item.itemId, item]));
  const shown = new Map();
  found.forEach(item => { for (let each = item; each && !shown.has(each.itemId); each = every.get(each.parentId)) shown.set(each.itemId, each); });
  return [...shown.values()];
}

function showQueueFiltered() {
  const search = queueSearchText();
  // To Do is what is open, Pending what waits on something, Blockers what waits on the owner alone, Done what was finished or dropped, newest
  // first, so the emptied queue can be read back.
  // Active is short lists, so a search there reads every open item of the name shown.
  const everyOpen = queueState === "active";
  const pool = queueState === "done" ? queueDone : everyOpen ? queueAll : queueAll.filter(item => item.status === ({ pending: "Waiting", blockers: "Blocked" }[queueState] || "Open"));
  const approved = checkboxState($("queueApprovedFilter"));
  // Time narrows to what changed in the last day, week or month, by when each item last really changed.
  const days = Number($("queueTimeFilter").value || 0);
  const since = days ? Date.now() - days * 86400000 : 0;
  const found = pool.filter(item => (!search || queueHolds(item, search)) && (!since || Date.parse(changedWhen(item)) >= since)
    && (approved === "partial" || (approved === "yes") === !!item.approved) && queueIsWhose(item));
  queueItems = search ? withQueueParents(found) : found;
  drawQueue();
}

// The Queue Widget, eve's one list of work: What's New, In Flight, What's Next, the Dashboard's Queue and Active's lists are each a use of it. It is given
// read, which answers its rows, each a Queue Pill's; and where it needs them, draw, for a list that is a tree; press, what a pressed row does; empty, its
// words with no rows; drawn, told how many rows it shows; and readAt, when its rows were read, where read answers from what the page already held. It reads
// itself again while it shows, and the heading just above it says when it last did.
async function drawQueueWidget(element, widget, refreshing) {
  element.queueWidget = widget;
  element.dataset.queueWidget = "";
  const asked = element.queueAsked = (element.queueAsked || 0) + 1;
  let rows;
  try { rows = await widget.read(refreshing); }
  catch (error) {
    // What is on screen is worth more than a failed reading of it; the next one mends it.
    if (!refreshing && element.queueWidget === widget) { element.queueRows = null; element.innerHTML = `<div class="note">${failedWords("This list could not be read, trying again within a minute", error)}</div>`; if (widget.drawn) widget.drawn(1); }
    return;
  }
  // A slow answer to an older reading never draws over a newer one's.
  if (element.queueWidget !== widget || asked < (element.queueAnswered || 0)) return;
  element.queueAnswered = asked;
  showWidgetUpdated(element, widget.readAt ? widget.readAt() : new Date());
  if (!widget.readAt) markUpdated(element);
  // Drawn again only when it changed, so nothing moves under a finger.
  const now = JSON.stringify(rows);
  if (now !== element.queueRows || !refreshing) {
    element.queueRows = now;
    if (widget.draw && rows.length) widget.draw(element, rows);
    else element.innerHTML = `<div class="queue-list">${rows.map(row => row.note ? `<div class="note">${escapeText(row.note)}</div>` : `<div class="queue-node">${queuePill(row)}</div>`).join("") || `<div class="note">${escapeText(widget.empty || "Nothing open")}</div>`}</div>`;
    if (!widget.draw) element.querySelectorAll("[data-open]").forEach(pill => pill.onclick = () => (widget.press || openQueueRow)(pill.dataset.open, pill));
    element.querySelectorAll(".in-flight-time").forEach(showInFlightTime);
    if ($("queueRows").contains(element)) showQueueChosen();
  }
  if (widget.drawn) widget.drawn(rows.length);
}
// When a Queue Widget last read, at the right of its heading: every reading moves it, changed or not, and one that failed leaves it standing.
function showWidgetUpdated(element, when) {
  const heading = element.previousElementSibling;
  if (!heading.querySelector(".widget-updated")) heading.firstElementChild.insertAdjacentHTML("afterend", `<span class="state-badge none widget-updated"></span>`);
  heading.querySelector(".widget-updated").textContent = lastUpdated(when);
}
// An item pressed opens in the details pane, or on the Queue when pressed on another page.
const openQueueRow = id => { if (location.hash.startsWith("#queue")) openQueueDetail(id); else openOnQueue(id); };

// Every Queue Widget on the page, Pending Approval and each time in flight move on every tick of the one Auto Refresh interval while they show, and at
// once when the tab comes back into view.
function refreshQueueWidgets() {
  if (document.hidden) return;
  document.querySelectorAll(".in-flight-time").forEach(showInFlightTime);
  // A first press on what cannot be undone is left waiting for its second, not drawn over.
  if ($("waitingAsks") && $("waitingAsks").offsetParent !== null && !askArmed) loadWaitingAsks();
  document.querySelectorAll("[data-queue-widget]").forEach(element => { if (element.queueWidget && element.offsetParent !== null) drawQueueWidget(element, element.queueWidget, true); });
}
setInterval(refreshQueueWidgets, AUTO_REFRESH_MILLISECONDS);
document.addEventListener("visibilitychange", refreshQueueWidgets);

// Active, the first key: what is In Flight, what is next and the Recurring Jobs of the name shown, each a Queue Widget under a large heading in one list
// box; a part with nothing in it is left out, but for eve's, whose empty In Flight and What's Next say something. Drawn again for the same name, each part
// keeps the rows it has until the new ones come.
function drawActive(container) {
  const heading = (words, id) => `<div class="active-part" hidden><div class="active-heading"><span>${words}</span></div><div id="${id}"></div></div>`;
  const kept = !!$("activeJobs") && container.dataset.activeFor === queueWhose;
  container.dataset.activeFor = queueWhose;
  if (!kept) container.innerHTML = heading("In Flight", "activeInFlight") + heading("What's Next", "activeNext") + heading("Pending", "activePending") + heading("Recurring Jobs", "activeJobs");
  const builds = queueWhose === QUEUE_EVE, whose = queueWhose;
  // One switched off is Blocked and never runs, so it is under Blockers and not here.
  const jobs = queueAll.filter(item => queueIsWhose(item) && item.recurrence && item.status !== "Blocked").sort((a, b) => a.title.localeCompare(b.title));
  const part = (id, widget, always) => drawQueueWidget($(id), Object.assign(widget, { drawn: count => { if ($(id)) $(id).parentNode.hidden = !count && !always; } }), kept);
  part("activeInFlight", inFlightWidget(whose), builds);
  part("activeNext", whatsNextWidget(whose), builds || !jobs.length);
  part("activePending", pendingChangesWidget(whose));
  part("activeJobs", { readAt: () => queueReadAt, read: async () => jobs.map(item => queueItemRow(item)) });
}

// What's Next, on the Dashboard and on Active: the items get_queue_items gives as next, eve's in the order she builds, the one list the hourly runs read too,
// or the person's own, what is due first. Theirs holds nothing dated later, so with no dated one in it nothing is due, and it says so.
const WHATS_NEXT_COUNT = 5;
const NOTHING_DUE = "Nothing due";
function whatsNextRows(items, eves) {
  const rows = items.map(item => queueItemRow(item, { owner: eves }));
  return eves || !items.length || items.some(item => item.due) ? rows : [{ note: NOTHING_DUE }, ...rows];
}
const whatsNextWidget = whose => ({ empty: whose === QUEUE_ME ? NOTHING_DUE : "", read: async () => {
  const eves = whose !== QUEUE_ME;
  const answer = await callTool("get_queue_items", Object.assign({ next: WHATS_NEXT_COUNT }, eves ? {} : { owner: "Owner" }));
  queueYou = answer.you || queueYou;
  return whatsNextRows(answer.items || [], eves);
} });

const loggedThisWeek = (types, search) => callTool("get_logs", { range: "Last 7 Days", types: types, search: search, offsetMinutes: -new Date().getTimezoneOffset() });

// In Flight, on the Dashboard and on Active: the work under way, each item as get_queue_items gives it and each open pull request, with how long it has run
// and has left. Who does it, a scheduled job or an agent, is on Activity and never here. A pull request an item under way already names is the same work
// and is left out; one no item names is eve's. A change that has passed and is not in line has nobody at work on it and waits
// for somebody, so it is Pending on Active instead; a draft waits for nobody until it is put forward, so it is in neither.
const pullIsDraft = pull => /draft/.test(pull.check);
const pullUnderWay = pull => !pullIsDraft(pull) && /in line|running|failed|not begun/.test(pull.check);
const pullsPending = pulls => pulls.filter(pull => !pullIsDraft(pull) && !pullUnderWay(pull));
const pullRow = pull => ({ icon: pull.about, title: pull.title, parts: [pull.maker, pull.check, "#" + pull.number], state: /failed/.test(pull.check) ? "failed" : "" });
function pendingChangesWidget(whose) {
  return { read: async () => whose === QUEUE_EVE ? pullsPending(openPullRequests((await loggedThisWeek("test", PULL_REQUESTS_OPEN)).rows || [])).map(pullRow) : [] };
}
function inFlightWidget(whose) {
  const shown = owner => !whose || queueOwnerKey(owner) === whose;
  return { empty: "Nothing in flight", read: async () => {
    const [answer, pulls] = await Promise.all([callTool("get_queue_items", { inFlight: true }), loggedThisWeek("test", PULL_REQUESTS_OPEN)]);
    const working = answer.items || [], named = new Set(working.flatMap(item => (item.progress || "").match(/#\d+/g) || []));
    queueYou = answer.you || queueYou;
    return working.filter(item => shown(item.owner)).map(item => queueItemRow(item, { inFlight: true, owner: whose !== QUEUE_ME }))
      .concat(openPullRequests(pulls.rows || []).filter(pull => pullUnderWay(pull) && !named.has("#" + pull.number) && shown("Eve"))
        .map(pullRow));
  } };
}

// The pull requests open on GitHub, from the newest row GitHub's workflow wrote to Logs: "Pull requests open | #481 build and test passed: Title | …",
// each part its number and build and test before the first colon and its title after; decision-github-writes-its-open-pull-requests-to-logs
const PULL_REQUESTS_OPEN = "Pull requests open", CHANGE_MAKER = /__CHANGEMAKER__/u;
function openPullRequests(rows) {
  const newest = rows.find(row => (row.message || "").startsWith(PULL_REQUESTS_OPEN));
  if (!newest || !newest.message.startsWith(PULL_REQUESTS_OPEN + " | ")) return [];
  return newest.message.split(" | ").slice(1).map(part => {
    const match = /^#(\d+) ([^:]*): (.*)$/.exec(part);
    if (!match) return null;
    const maker = (CHANGE_MAKER.exec(match[3]) || { groups: { maker: "" } });
    const title = titleParts(match[3].replace(/ *\(build [^)]*\)/g, ""));
    return { number: match[1], check: match[2], maker: currentName(maker.groups.maker), about: title.header, title: title.words };
  }).filter(Boolean);
}

// The test copy on Activity's status line, the whole of it on hover, from the newest try the deploy wrote to Logs: "Try of evetest: up, passed, #684 Title"; the build a title ends with is
// left out. decision-the-test-copys-last-try-is-a-line-in-logs
const TEST_COPY_TRY = "Try of ";
function testCopyLine(rows) {
  for (const row of rows) {
    const said = /^Try of \S+: (up|not answering), (passed|failed), (.*)$/.exec(row.message || "");
    if (said) return { short: `Test Copy: ${said[1]}, last try ${said[2]} ${formatClock(row.to).replace(/:\d\d /, " ")}`, whole: `${said[3].replace(/ *\(build [^)]*\)/g, "")}, ${said[2]} ${formatWhen(row.to)}` };
  }
  return null;
}
// How long a line has run, and how long it has left or that it runs past its usual time; the one ticker below keeps it current.
function inFlightTime(since, usualMinutes) {
  if (!since) return "";
  return `<span class="in-flight-time" data-since="${escapeText(since)}" data-usual="${usualMinutes ?? ""}" title="Time so far, and time left by how long such work took before"></span>`;
}
function showInFlightTime(badge) { badge.textContent = inFlightTimeText(badge); }
function inFlightTimeText(badge) {
  const minutes = Math.max(0, (Date.now() - new Date(badge.dataset.since).getTime()) / 60000);
  const clock = m => `${Math.floor(m / 60)}:${String(Math.floor(m % 60)).padStart(2, "0")}`;
  const usual = badge.dataset.usual === "" ? null : Number(badge.dataset.usual);
  badge.classList.toggle("late", usual !== null && minutes > usual);
  if (usual === null) return `Elapsed ${clock(minutes)}`;
  return minutes > usual ? `Elapsed ${clock(minutes)}, usually ${clock(usual)}` : `Elapsed ${clock(minutes)}, left about ${clock(usual - minutes)}`;
}
async function loadQueue() {
  if (!queueOpen && !$("queueNew")) showQueueEmpty();
  await readPage($("queueStatus"), "your queue", async () => {
    const answer = await callTool("get_queue_items", {});
    queueYou = answer.you || "";
    queueReadAt = new Date();
    queueAll = (answer.items || []).filter(item => item.status !== "Done" && item.status !== "Dropped");
    queueDone = (answer.items || []).filter(item => item.status === "Done" || item.status === "Dropped").sort((a, b) => b.savedAt.localeCompare(a.savedAt));
    const asked = queueAll.concat(queueDone).find(item => item.itemId === queueOpenAfterLoad);
    if (asked && !queueIsWhose(asked)) {
      queueWhose = queueOwnerKey(asked.owner);
      history.replaceState(null, "", `#queue/${queueWhose}/${queueState}`);
      drawNav(PAGES.find(page => page.id === "queue"));
    }
    showQueueFiltered();
    if (queueOpen && !queueAll.concat(queueDone).some(item => item.itemId === queueOpen)) queueOpen = null;
    if (queueOpenAfterLoad) { const id = queueOpenAfterLoad; queueOpenAfterLoad = null; openQueueDetail(id); }
    if (!queueOpen && !$("queueNew")) showQueueEmpty();
  });
}

// A new item is written in the details pane, its owner the person, until they choose Eve.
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
  showQueueChosen();
  showQueueDetail();
  const field = (label, inner) => `<label class="detail-field"><span>${label}</span>${inner}</label>`;
  $("queueDetail").innerHTML = `<div class="detail-head" id="queueNew"><input id="queueTitle" class="detail-title" title="Title" value="${escapeText(prefill ? prefill.title : "")}">${buttonPrimitive({ drawn: "cancel", id: "queueDetailClose", title: "Close without adding" })}</div>`
    + (group ? `<div class="dim">Inside ${escapeText(group.title)}</div>` : "")
    + `<input id="queueSubject" type="hidden" value="${escapeText(prefill ? prefill.subject || "" : "")}">`
    + `<div class="detail-pair">` + field("Due", `<input id="queueDue" type="date">`)
    + field("Owner", menuPrimitive({ id: "queueOwner", ...queueOwnerChoices(queueNewOwner()) })) + `</div>`
    + field("Description", `<textarea id="queueDescription" rows="5"></textarea>`)
    + `<div class="detail-buttons">${buttonPrimitive({ words: "Add", icon: "E710", main: true, id: "queueSave" })}<span class="dim" id="queueDetailStatus"></span></div>`;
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

// The side bar as the owner arranges it, always: an item or group dragged by its icon to another place, a name double-pressed to rename it,
// groups added; kept in this browser. The Dashboard stays first, and a page the arrangement does not name joins its own group.
function navArrangement() {
  let saved = null;
  try { saved = JSON.parse(localStorage.getItem("maas.nav") || "null"); } catch (error) { saved = null; }
  // Memory became Memories, with Code after Conversations and Graph last; a browser that kept its side bar has it so once, and its own order after that.
  if (saved && Array.isArray(saved.sections)) saved.sections.filter(section => section.name === "Memory").forEach(section => {
    section.name = "Memories";
    const rest = section.items.filter(id => !["memory", "code", "graph"].includes(id));
    section.items = [...section.items.filter(id => id === "memory"), "code", ...rest, "graph"];
    saveNavArrangement(saved);
  });
  // A page with nothing true to show yet, such as Hearth before it has called in, is left out until it has, or its own address opens it.
  const visible = PAGES.filter(page => !page.shown || page.shown() || navPlace().id === page.id);
  const arrangement = saved && Array.isArray(saved.sections) ? saved : { sections: [{ name: "", items: [] }]
    .concat(GROUPS.map(group => ({ name: group, items: visible.filter(page => page.group === group).map(page => page.id) })).filter(section => section.items.length)), names: {} };
  // Prepare and Test, groups before 1.2026.1215, are one group now, Evaluate, wherever a browser kept them.
  const merged = arrangement.sections.filter(section => ["Prepare", "Test"].includes(section.name));
  if (merged.length) {
    let evaluate = arrangement.sections.find(section => section.name === "Evaluate");
    if (!evaluate) { evaluate = { name: "Evaluate", items: [] }; arrangement.sections.splice(arrangement.sections.indexOf(merged[0]), 0, evaluate); }
    merged.forEach(section => evaluate.items.push(...section.items));
    arrangement.sections = arrangement.sections.filter(section => !merged.includes(section));
  }
  // Memories is a group; a browser that kept its side bar before 1.2026.1223 gets the group once.
  if (saved && !arrangement.sections.some(section => section.name === "Memories")) {
    arrangement.sections.forEach(section => section.items = section.items.filter(id => !["memory", "code", "documents", "graph", "storage"].includes(id)));
    arrangement.sections.splice(arrangement.sections[0] && arrangement.sections[0].name === "" ? 1 : 0, 0, { name: "Memories", items: ["memory", "code", "documents", "graph"] });
    saveNavArrangement(arrangement);
  }
  // Memories leads the side bar; a browser that kept Queue above it has it moved up once, everything else where it was put.
  let memoryLed = true;
  try { memoryLed = localStorage.getItem("maas.nav.memoryFirst") === "1"; localStorage.setItem("maas.nav.memoryFirst", "1"); } catch (error) { memoryLed = true; }
  if (saved && !memoryLed) {
    arrangement.sections = [{ name: "", items: [] }, arrangement.sections.find(section => section.name === "Memories"), ...arrangement.sections.filter(section => section.name !== "Memories")];
    saveNavArrangement(arrangement);
  }
  // Self came after a browser may have kept its side bar: once, the pages still under Manage that are about eve move to it, after Memory.
  let selfMoved = true;
  try { selfMoved = localStorage.getItem("maas.nav.self") === "1"; localStorage.setItem("maas.nav.self", "1"); } catch (error) { selfMoved = true; }
  if (saved && !selfMoved && !arrangement.sections.some(section => section.name === "Self")) {
    const hers = PAGES.filter(page => page.group === "Self").map(page => page.id), manage = arrangement.sections.find(section => section.name === "Manage");
    const moved = manage ? manage.items.filter(id => hers.includes(id)) : [];
    if (manage) manage.items = manage.items.filter(id => !hers.includes(id));
    arrangement.sections.splice(arrangement.sections.findIndex(section => section.name === "Memories") + 1, 0, { name: "Self", items: hers.filter(id => moved.includes(id)) });
    saveNavArrangement(arrangement);
  }
  // Settings was a page of tabs under Manage: once, a browser that kept its side bar has the group by its new name, with a page for each tab where the one stood, and Purge last.
  if (saved && !arrangement.sections.some(section => section.items.includes("instructions"))) {
    const manage = arrangement.sections.find(section => section.name === "Manage"), stood = arrangement.sections.find(section => section.items.includes("settings"));
    if (manage && !arrangement.sections.some(section => section.name === "Settings")) manage.name = "Settings";
    const home = stood || manage;
    if (home) {
      const tabs = ["instructions", "prompts", "packing", "rules"];
      home.items = stood ? home.items.flatMap(id => id === "settings" ? tabs : [id]) : [...tabs, ...home.items];
      arrangement.sections.filter(section => section.items.includes("purge")).forEach(section => section.items = [...section.items.filter(id => id !== "purge"), "purge"]);
      saveNavArrangement(arrangement);
    }
  }
  const placed = new Set(arrangement.sections.flatMap(section => section.items));
  arrangement.sections.forEach(section => section.items = section.items.filter(id => visible.some(page => page.id === id) && id !== "dashboard"));
  visible.filter(page => !placed.has(page.id) && page.id !== "dashboard").forEach(page => {
    let home = arrangement.sections.find(section => section.name === page.group);
    // Hardware came after a browser may have kept its side bar, so it is added there, after Memory.
    if (!home && page.group === "Hardware") {
      home = { name: page.group, items: [] };
      arrangement.sections.splice(arrangement.sections.findIndex(section => section.name === "Memories") + 1, 0, home);
    }
    (home || arrangement.sections[0]).items.push(page.id);
  });
  if (!arrangement.sections.length || arrangement.sections[0].name !== "") arrangement.sections.unshift({ name: "", items: [] });
  // A page with children dragged into a group would make a third level, so it goes back to the top.
  arrangement.sections.filter(section => section.name).forEach(section => {
    const led = section.items.filter(id => PAGES.find(page => page.id === id).children);
    section.items = section.items.filter(id => !led.includes(id));
    arrangement.sections[0].items.push(...led);
  });
  arrangement.names = arrangement.names || {};
  return arrangement;
}

function saveNavArrangement(arrangement) { try { localStorage.setItem("maas.nav", JSON.stringify(arrangement)); } catch (error) { /* kept for this visit */ } }
const navName = (arrangement, id) => arrangement.names[id] || PAGES.find(page => page.id === id).name;
const navPlace = () => { const [id, child, part] = location.hash.slice(1).split("/"); return { id: id, child: child || "", part: part || "" }; };

// Which group or page with children is open: the one holding the page shown, until another is pressed open or this one pressed shut.
let navOpen = "";
const navKeyOf = (arrangement, id) => {
  const page = PAGES.find(each => each.id === id);
  if (page && page.children) return "page:" + id;
  const index = arrangement.sections.findIndex(section => section.name && section.items.includes(id));
  return index < 0 ? "" : "group:" + arrangement.sections[index].name;
};

// The line being moved and what lets it go, kept past a redrawing; while one is moved, or a finger is on one, nothing is drawn beneath it.
let navMoved = null, navHeld = 0, navTouched = false, navKeep = () => { };
const LONG_PRESS_MILLISECONDS = 450, FINGER_STILL_PIXELS = 8;

function drawNav(current) {
  if (navMoved || navTouched) return;
  const arrangement = navArrangement();
  const place = navPlace();
  const childOrder = page => {
    const kept = (arrangement.children || {})[page.id] || [];
    const given = page.children ? page.children() : [], known = given.map(([id]) => id);
    return kept.filter(id => known.includes(id)).concat(known.filter(id => !kept.includes(id))).map(id => given.find(([each]) => each === id));
  };
  const children = page => childOrder(page).map(child => childLine(page, child)).join("");
  const childLine = (page, [id, name, icon]) => {
    const on = page.id === current.id && (place.child || page.children()[0][0]) === id;
    return `<div class="nav-child" data-child="${id}"><a href="#${page.id}/${id}" class="child${on ? " current" : ""}" draggable="false">${menuLinePrimitive({ icon, words: name })}</a></div>`;
  };
  const item = (id, top) => {
    const page = PAGES.find(each => each.id === id);
    const open = navOpen === "page:" + id;
    return `<div class="nav-item${top ? "" : " in-group"}${page.apart ? " apart" : ""}${page.children ? " nav-box" + (open ? " open" : "") : ""}" data-page="${id}"><a href="#${id}" draggable="false" data-name="${id}" data-open="page:${id}" class="${top ? "top" : ""}${id === current.id && !page.children ? " current" : ""}">${menuLinePrimitive({ icon: page.icon, words: navName(arrangement, id), open: page.children ? open : undefined })}</a>${page.children && open ? children(page) : ""}</div>`;
  };
  const sectionOpen = section => navOpen === "group:" + section.name;
  $("nav").innerHTML = `<a href="#dashboard" class="top pinned${current.id === "dashboard" ? " current" : ""}" draggable="false">${menuLinePrimitive({ icon: PAGES.find(page => page.id === "dashboard").icon, words: navName(arrangement, "dashboard"), still: true })}</a>`
    + arrangement.sections.map((section, index) =>
      (section.name ? `<div class="nav-box${sectionOpen(section) ? " open" : ""}" data-box="${index}"><div class="group" data-section="${index}" data-open="group:${escapeText(section.name)}">${menuLinePrimitive({ icon: GROUP_ICONS[section.name] || ADDED_GROUP_ICON, words: section.name, open: sectionOpen(section) })}</div>` : "")
      + `<div class="nav-section" data-section="${index}"${section.name && !sectionOpen(section) ? " hidden" : ""}>${section.items.map(id => item(id, section.name === "")).join("")}</div>`
      + (section.name ? `</div>` : "")).join("")
    + `<div class="nav-tools">${buttonPrimitive({ words: "+ Group", quiet: true, id: "navAddGroup" })}${buttonPrimitive({ words: "Reset", quiet: true, id: "navReset" })}</div>`
    + `<img class="nav-mark" src="${EVE_MARK}" alt="Eve"><div class="motto">best response at minimum cost</div>`;
  showUpdated();
  const collect = () => {
    const next = { sections: [], names: arrangement.names, children: {} };
    $("nav").querySelectorAll(".nav-item").forEach(element => {
      const kids = [...element.querySelectorAll(".nav-child")].map(child => child.dataset.child);
      // Names whose page is collapsed keep the places they had.
      const kept = (arrangement.children || {})[element.dataset.page] || [];
      if (kids.length || kept.length) next.children[element.dataset.page] = kids.concat(kept.filter(id => !kids.includes(id)));
    });
    $("nav").querySelectorAll(".nav-section").forEach(sectionElement => {
      const index = Number(sectionElement.dataset.section);
      const head = $("nav").querySelector(`.group[data-section="${index}"]`);
      next.sections.push({ name: head ? head.querySelector(".nav-words").textContent.trim() : "", items: [...sectionElement.querySelectorAll(".nav-item")].map(element => element.dataset.page) });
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
    rename(link.querySelector(".nav-words"), name => { const next = collect(); if (name) next.names[id] = name; saveNavArrangement(next); drawNav(current); });
  });
  $("nav").querySelectorAll(".group > .nav-words").forEach(name => name.ondblclick = () => rename(name, () => { saveNavArrangement(collect()); drawNav(current); }));
  const toggle = key => { navOpen = navOpen === key ? "" : key; drawNav(current); };
  $("nav").querySelectorAll(".group").forEach(head => head.onclick = event => { if (!event.target.matches("[contenteditable='true']")) toggle(head.dataset.open); });
  // A page with children pressed opens as it is shown; pressed again while open, it collapses and the page stays.
  $("nav").querySelectorAll(".nav-box > a[data-open]").forEach(link => link.onclick = event => { if (navOpen === link.dataset.open) { event.preventDefault(); toggle(link.dataset.open); } });
  navKeep = () => { saveNavArrangement(collect()); drawNav(current); };
  $("navAddGroup").onclick = () => { const next = collect(); next.sections.push({ name: "New Group", items: [] }); saveNavArrangement(next); drawNav(current); };
  $("navReset").onclick = () => { try { localStorage.removeItem("maas.nav"); } catch (error) { /* nothing kept */ } drawNav(current); };
}

// Every line is moved one way, by the mouse from its icon or by a finger held on it: a group among the groups, a page into any open group, a name among its own page's.
// Listened for by name, since a browser with no touch screen has no ontouchstart to set.
function wireNavMoves() {
  const nav = $("nav");
  const lift = at => { navMoved = at.closest(".nav-child") || at.closest(".nav-item") || at.closest("[data-box]"); if (navMoved) navMoved.classList.add("dragging"); };
  const carry = (at, y) => {
    if (navMoved.contains(at)) return;
    const over = at.closest(navMoved.matches(".nav-child") ? ".nav-child" : navMoved.matches("[data-box]") ? "[data-box]" : ".nav-item");
    if (over && navMoved.matches(".nav-child") && over.parentNode !== navMoved.parentNode) return;
    if (over) { const box = over.getBoundingClientRect(); if (y > box.top + box.height / 2) over.after(navMoved); else over.before(navMoved); return; }
    const section = navMoved.matches(".nav-item") && at.closest(".nav-section");
    if (section) section.appendChild(navMoved);
  };
  const settle = () => { clearTimeout(navHeld); navTouched = false; if (!navMoved) return; navMoved.classList.remove("dragging"); navMoved = null; navKeep(); };
  nav.addEventListener("dragstart", event => { const icon = !navTouched && event.target.closest && event.target.closest(".nav-icon"); if (!icon) { event.preventDefault(); return; } lift(icon); event.dataTransfer.setDragImage(navMoved, 0, 0); });
  nav.addEventListener("dragover", event => { if (navMoved) { event.preventDefault(); carry(event.target, event.clientY); } });
  nav.addEventListener("dragend", settle);
  let from = null;
  nav.addEventListener("touchstart", event => {
    clearTimeout(navHeld);
    const line = event.touches.length === 1 && event.target.closest(".nav-child, .nav-item, .group");
    if (!line) return;
    navTouched = true; from = event.touches[0];
    navHeld = setTimeout(() => { if (line.isConnected) lift(line); }, LONG_PRESS_MILLISECONDS);
  }, { passive: true });
  nav.addEventListener("touchmove", event => {
    const finger = event.touches[0];
    if (!navMoved) { if (from && Math.hypot(finger.clientX - from.clientX, finger.clientY - from.clientY) > FINGER_STILL_PIXELS) clearTimeout(navHeld); return; }
    event.preventDefault();
    const at = document.elementFromPoint(finger.clientX, finger.clientY);
    if (at && nav.contains(at)) carry(at, finger.clientY);
  }, { passive: false });
  // A finger lifted after a move is no press, so the line it ends on doesn't open.
  nav.addEventListener("touchend", event => { if (navMoved) event.preventDefault(); settle(); });
  nav.addEventListener("touchcancel", settle);
  nav.addEventListener("contextmenu", event => { if (navTouched) event.preventDefault(); });
}

// On a small screen the side bar stands in the page's place while Menu is pressed; on a wide one it always shows and this changes nothing.
function showMenu(open) {
  $("signedIn").classList.toggle("menu-open", open);
  $("menuButton").setAttribute("aria-expanded", String(open));
}

function openPage() {
  // The Queue's side bar held Active to Done before it held names, so a saved link to one still lands on it.
  const old = /^#queue\/(inflight|next|active|todo|pending|blockers|done)$/.exec(location.hash);
  if (old) history.replaceState(null, "", ["inflight", "next", "active"].includes(old[1]) ? `#queue/${QUEUE_EVE}/active` : `#queue/${QUEUE_ME}/${old[1]}`);
  // It held everyone together and each of eve's own by name until there were two, so a link to any of those opens eve's.
  const others = /^#queue\/(?!(?:me|eve)(?:\/|$))[^/]+/;
  if (others.test(location.hash)) history.replaceState(null, "", location.hash.replace(others, `#queue/${QUEUE_EVE}`));
  // Storage's folders and rules live on Documents now, so a saved link to Storage opens them there.
  if (location.hash === "#managers") history.replaceState(null, "", "#activity"); // the managers are on Activity now
  // Settings was a page of tabs before each had a page of its own, and Models was one of them until it joined Prompts.
  const tab = /^#settings(?:\/([^/]*))?/.exec(location.hash);
  if (tab) history.replaceState(null, "", "#" + (tab[1] === "models" ? "prompts" : PAGES.some(page => page.group === "Settings" && page.id === tab[1]) ? tab[1] : "instructions"));
  // The team's and the evaluations' prompts were tabs of Prompts, which holds only what makes memory.
  const prompts = /^#prompts\/(team|evaluations)$/i.exec(location.hash);
  if (prompts) history.replaceState(null, "", prompts[1].toLowerCase() === "team" ? "#activity/prompts" : "#evaluations/prompts");
  if (location.hash === "#memory/graph") history.replaceState(null, "", "#graph"); // the graph is a page of its own now
  if (location.hash.startsWith("#storage")) history.replaceState(null, "", location.hash.replace("#storage", "#documents"));
  showMenu(false);
  const place = navPlace();
  const current = PAGES.find(page => page.id === place.id) || PAGES[0];
  PAGES.forEach(page => $("page-" + page.id).hidden = page !== current);
  navOpen = navKeyOf(navArrangement(), current.id);
  drawNav(current);
  if (current.open) current.open(place.child, place.part); else current.load();
}

function show() {
  const signedIn = !!token();
  $("signedOut").hidden = signedIn;
  $("signedIn").hidden = $("menuButton").hidden = !signedIn;
  $("person").textContent = signedIn ? personName() : "Sign In";
  $("buildLink").hidden = !"__BUILD__".length;
  if (signedIn) { openPage(); askForPhotos(); askForHearth(); }
}


</script>
<script data-file="primitives">
// The script's last file: what every page is drawn from, and then each place filled and each press wired. The files before it only name what is here, and never call it as they load.
// The Filter Primitive: every filter on the web, a name beside its control, choose one of a list or check; each narrows as it changes and
// shows what it is set to. A choice is a value or [value, words]; the page's slots are filled from FILTERS before anything is wired.
function filterPrimitive(spec) {
  if (spec.kind === "check") return checkboxPrimitive(spec);
  return menuPrimitive({ ...spec, look: spec.atRight ? "filter at-right" : "filter" });
}
// The Menu Primitive: every menu on the web that one of a list is chosen from, its name beside it where it has one. A choice is a value or [value, words].
const menuChoices = spec => (spec.choices || []).map(choice => { const [value, words] = Array.isArray(choice) ? choice : [choice, choice];
  return `<option value="${escapeText(value)}"${value === spec.value ? " selected" : ""}>${escapeText(words)}</option>`; }).join("");
function menuPrimitive(spec) {
  const title = spec.title ? ` title="${escapeText(spec.title)}"` : "", own = Object.entries(spec.data || {}).map(([name, value]) => ` data-${name}="${escapeText(value)}"`).join("");
  const menu = `<select${spec.id ? ` id="${escapeText(spec.id)}"` : ""} class="filter-control"${own}${spec.aria ? ` aria-label="${escapeText(spec.aria)}"` : ""}${spec.label ? "" : title}${spec.disabled ? " disabled" : ""}>${menuChoices(spec)}</select>`;
  return spec.label ? `<label class="${spec.look || "dropdown"}"${title}><span>${escapeText(spec.label)}</span>${menu}</label>` : menu;
}
// The Expand Primitive: a line of words that shows what is beneath it once pressed and hides it again, with the caret every other box has.
// `only` names a set of which one is open at a time, and `beneath` is told under its words while it is collapsed too.
const expandPrimitive = (words, inner, more = {}) => `<details class="expand-part${more.className ? " " + more.className : ""}"${more.only ? ` name="${escapeText(more.only)}"` : ""}${more.id ? ` data-expands="${escapeText(more.id)}"` : ""}${more.open ? " open" : ""}><summary title="Press to expand or collapse">${drawnIcon("expand")}${more.only ? `<span>${escapeText(words)}</span>` : escapeText(words)}${more.beneath || ""}</summary>${inner}</details>`;
// The Search Primitive: every search on the web, in a page's last line or in a heading's list, with a magnifying glass and quiet words that say what it searches.
// It narrows by its change event alone, sent once typing pauses, so whoever wires its onchange narrows as the person types; the browser's own change on Enter or on
// leaving the box is let through only when it says something new. Its cross and Escape both clear it.
const SEARCH_PAUSE_MILLISECONDS = 350;
const searchPrimitive = spec => `<span class="search-field"${spec.title ? ` title="${escapeText(spec.title)}"` : ""}>${drawnIcon("search")}<input${spec.id ? ` id="${escapeText(spec.id)}"` : ""} class="filter-control" type="text" role="searchbox" aria-label="${escapeText(spec.placeholder || "Search")}" placeholder="${escapeText(spec.placeholder || "Search")}" value="${escapeText(spec.value || "")}"><button type="button" class="search-clear" title="Clear">×</button></span>`;
const searchBoxOf = event => event.target.matches && event.target.matches(".search-field input") ? event.target : null;
document.addEventListener("input", event => {
  const box = searchBoxOf(event);
  if (!box) return;
  clearTimeout(box.pause);
  box.pause = setTimeout(() => box.dispatchEvent(new Event("change", { bubbles: true })), SEARCH_PAUSE_MILLISECONDS);
}, true);
document.addEventListener("change", event => {
  const box = searchBoxOf(event);
  if (!box) return;
  clearTimeout(box.pause);
  if ((box.narrowedTo ?? box.defaultValue) === box.value) { event.stopImmediatePropagation(); return; }
  box.narrowedTo = box.value;
}, true);
document.addEventListener("click", event => {
  if (!event.target.matches || !event.target.matches(".search-clear")) return;
  const box = event.target.previousElementSibling;
  clearSearch(box); box.focus();
});
const clearSearch = box => { box.value = ""; box.dispatchEvent(new Event("change", { bubbles: true })); };
// Escape in a box that holds something clears it and does nothing more; in an empty one it goes on to whatever it closes.
document.addEventListener("keydown", event => {
  const box = searchBoxOf(event);
  if (!box || event.key !== "Escape" || !box.value) return;
  event.preventDefault(); event.stopImmediatePropagation(); clearSearch(box);
}, true);

// The Slider Primitive: every slider on the web, its name, its track and, where one is given, what it is set to in words.
function sliderPrimitive(spec) {
  return `<label class="slider${spec.wide ? " wide" : ""}"${spec.title ? ` title="${escapeText(spec.title)}"` : ""}><span>${escapeText(spec.label)}</span><span class="slider-box">`
    + `<input type="range"${spec.id ? ` id="${escapeText(spec.id)}"` : ""}${spec.key ? ` data-key="${escapeText(spec.key)}"` : ""} min="${spec.least}" max="${spec.most}" step="${spec.step}" value="${spec.value}" style="width: ${spec.wide ? "100%" : (spec.width || 160) + "px"}">`
    + `${spec.shown === undefined ? "" : `<span class="slider-value">${escapeText(spec.shown)}</span>`}</span></label>`;
}
// The Switch Primitive: whatever is only on or off and is turned so by its press, with no Save. One without a label says what it is by its aria. A box that
// picks rows from a list is a checkbox.
function switchPrimitive(spec) {
  const own = Object.entries(spec.data || {}).map(([name, value]) => ` data-${name}="${escapeText(value)}"`).join("");
  return `<label class="switch"${spec.title ? ` title="${escapeText(spec.title)}"` : ""}>${spec.label ? `<span>${escapeText(spec.label)}</span>` : ""}`
    + `<button type="button" role="switch" class="switch-control"${spec.id ? ` id="${escapeText(spec.id)}"` : ""}${own} aria-checked="${!!spec.on}" aria-label="${escapeText(spec.aria || spec.label)}"${spec.busy ? ` aria-busy="true"` : ""}>`
    + `<span class="word off">Off</span><span class="switch-track"></span><span class="word on">On</span></button></label>`;
}
const switchOn = control => control.getAttribute("aria-checked") === "true";
const setSwitch = (control, on) => control.setAttribute("aria-checked", String(on));
// Ahead of the page's own handlers, so each reads what the press came to; one still saving takes no press, and keeps the keyboard, which a disabled one would lose.
document.addEventListener("click", event => {
  const control = event.target.closest && event.target.closest("[role=switch]");
  if (!control) return;
  if (control.getAttribute("aria-busy") === "true") event.stopImmediatePropagation(); else setSwitch(control, !switchOn(control));
}, true);
// The Checkbox Primitive: every checkbox on the web, yes, no or partial. A box is pressed between yes and no, and one of three goes partial, yes,
// no and round again; spec.titles says each state in words. before and after are markup beside its label, and data its own data- names.
const CHECKBOX_NEXT = { partial: "yes", yes: "no", no: "partial" };
function checkboxPrimitive(spec) {
  const state = spec.checked === "partial" ? "partial" : spec.checked ? "yes" : "no";
  const title = spec.titles ? spec.titles[state] : spec.title;
  const own = Object.entries(spec.data || {}).map(([name, value]) => ` data-${name}="${escapeText(value)}"`).join("");
  return `<label class="${["checkbox", spec.className, spec.atRight ? "at-right" : ""].filter(Boolean).join(" ")}"${title ? ` title="${escapeText(title)}"` : ""}>`
    + `<input type="checkbox"${spec.id ? ` id="${escapeText(spec.id)}"` : ""}${spec.value === undefined ? "" : ` value="${escapeText(spec.value)}"`}${own} data-state="${state}"${spec.three ? " data-three" : ""}`
    + `${spec.titles ? ` data-titles="${escapeText(JSON.stringify(spec.titles))}"` : ""}${state === "yes" ? " checked" : ""}${spec.disabled ? " disabled" : ""}>`
    + `${spec.before || ""}${spec.label ? `<span>${escapeText(spec.label)}</span>` : ""}${spec.after || ""}</label>`;
}
const checkboxState = box => box.indeterminate ? "partial" : box.checked ? "yes" : "no";
function setCheckbox(box, state) {
  box.checked = state === "yes"; box.indeterminate = state === "partial"; box.dataset.state = state;
  if (box.dataset.titles) box.closest("label").title = JSON.parse(box.dataset.titles)[state];
}
// Markup cannot say partial, so whoever writes a box that may be calls this once it is on the page.
function settleCheckboxes(within) { within.querySelectorAll("label.checkbox input[data-state=partial]").forEach(box => setCheckbox(box, "partial")); }
// Ahead of the page's own handlers, so each reads the state the press came to.
document.addEventListener("change", event => {
  const box = event.target;
  if (box.matches && box.matches("label.checkbox input")) setCheckbox(box, box.dataset.three === undefined ? checkboxState(box) : CHECKBOX_NEXT[box.dataset.state]);
}, true);

// The Button Primitive's icons, for a button with no words: drawn, since Windows' icon font is on no phone, and named by its title for a screen reader.
// From GitHub's Octicons 19, MIT, Copyright (c) GitHub Inc., but for widget, which is eve's own.
const BUTTON_ICONS = {
  edit: "M11.013 1.427a1.75 1.75 0 0 1 2.474 0l1.086 1.086a1.75 1.75 0 0 1 0 2.474l-8.61 8.61c-.21.21-.47.364-.756.445l-3.251.93a.75.75 0 0 1-.927-.928l.929-3.25c.081-.286.235-.547.445-.758l8.61-8.61Zm.176 4.823L9.75 4.81l-6.286 6.287a.253.253 0 0 0-.064.108l-.558 1.953 1.953-.558a.253.253 0 0 0 .108-.064Zm1.238-3.763a.25.25 0 0 0-.354 0L10.811 3.75l1.439 1.44 1.263-1.263a.25.25 0 0 0 0-.354Z",
  save: "M13.78 4.22a.75.75 0 0 1 0 1.06l-7.25 7.25a.75.75 0 0 1-1.06 0L2.22 9.28a.751.751 0 0 1 .018-1.042.751.751 0 0 1 1.042-.018L6 10.94l6.72-6.72a.75.75 0 0 1 1.06 0Z",
  cancel: "M3.72 3.72a.75.75 0 0 1 1.06 0L8 6.94l3.22-3.22a.749.749 0 0 1 1.275.326.749.749 0 0 1-.215.734L9.06 8l3.22 3.22a.749.749 0 0 1-.326 1.275.749.749 0 0 1-.734-.215L8 9.06l-3.22 3.22a.751.751 0 0 1-1.042-.018.751.751 0 0 1-.018-1.042L6.94 8 3.72 4.78a.75.75 0 0 1 0-1.06Z",
  tryIt: "M8 0a8 8 0 1 1 0 16A8 8 0 0 1 8 0ZM1.5 8a6.5 6.5 0 1 0 13 0 6.5 6.5 0 0 0-13 0Zm4.879-2.773 4.264 2.559a.25.25 0 0 1 0 .428l-4.264 2.559A.25.25 0 0 1 6 10.559V5.442a.25.25 0 0 1 .379-.215Z",
  versions: "m.427 1.927 1.215 1.215a8.002 8.002 0 1 1-1.6 5.685.75.75 0 1 1 1.493-.154 6.5 6.5 0 1 0 1.18-4.458l1.358 1.358A.25.25 0 0 1 3.896 6H.25A.25.25 0 0 1 0 5.75V2.104a.25.25 0 0 1 .427-.177ZM7.75 4a.75.75 0 0 1 .75.75v2.992l2.028.812a.75.75 0 0 1-.557 1.392l-2.5-1A.751.751 0 0 1 7 8.25v-3.5A.75.75 0 0 1 7.75 4Z",
  copy: "M0 6.75C0 5.784.784 5 1.75 5h1.5a.75.75 0 0 1 0 1.5h-1.5a.25.25 0 0 0-.25.25v7.5c0 .138.112.25.25.25h7.5a.25.25 0 0 0 .25-.25v-1.5a.75.75 0 0 1 1.5 0v1.5A1.75 1.75 0 0 1 9.25 16h-7.5A1.75 1.75 0 0 1 0 14.25ZM5 1.75C5 .784 5.784 0 6.75 0h7.5C15.216 0 16 .784 16 1.75v7.5A1.75 1.75 0 0 1 14.25 11h-7.5A1.75 1.75 0 0 1 5 9.25Zm1.75-.25a.25.25 0 0 0-.25.25v7.5c0 .138.112.25.25.25h7.5a.25.25 0 0 0 .25-.25v-7.5a.25.25 0 0 0-.25-.25Z",
  location: "m12.596 11.596-3.535 3.536a1.5 1.5 0 0 1-2.122 0l-3.535-3.536a6.5 6.5 0 1 1 9.192-9.193 6.5 6.5 0 0 1 0 9.193Zm-1.06-8.132v-.001a5 5 0 1 0-7.072 7.072L8 14.07l3.536-3.534a5 5 0 0 0 0-7.072ZM8 9a2 2 0 1 1-.001-3.999A2 2 0 0 1 8 9Z",
  person: "M10.561 8.073a6.005 6.005 0 0 1 3.432 5.142.75.75 0 1 1-1.498.07 4.5 4.5 0 0 0-8.99 0 .75.75 0 0 1-1.498-.07 6.004 6.004 0 0 1 3.431-5.142 3.999 3.999 0 1 1 5.123 0ZM10.5 5a2.5 2.5 0 1 0-5 0 2.5 2.5 0 0 0 5 0Z",
  people: "M2 5.5a3.5 3.5 0 1 1 5.898 2.549 5.508 5.508 0 0 1 3.034 4.084.75.75 0 1 1-1.482.235 4 4 0 0 0-7.9 0 .75.75 0 0 1-1.482-.236A5.507 5.507 0 0 1 3.102 8.05 3.493 3.493 0 0 1 2 5.5ZM11 4a3.001 3.001 0 0 1 2.22 5.018 5.01 5.01 0 0 1 2.56 3.012.749.749 0 0 1-.885.954.752.752 0 0 1-.549-.514 3.507 3.507 0 0 0-2.522-2.372.75.75 0 0 1-.574-.73v-.352a.75.75 0 0 1 .416-.672A1.5 1.5 0 0 0 11 5.5.75.75 0 0 1 11 4Zm-5.5-.5a2 2 0 1 0-.001 3.999A2 2 0 0 0 5.5 3.5Z",
  book: "M0 1.75A.75.75 0 0 1 .75 1h4.253c1.227 0 2.317.59 3 1.501A3.743 3.743 0 0 1 11.006 1h4.245a.75.75 0 0 1 .75.75v10.5a.75.75 0 0 1-.75.75h-4.507a2.25 2.25 0 0 0-1.591.659l-.622.621a.75.75 0 0 1-1.06 0l-.622-.621A2.25 2.25 0 0 0 5.258 13H.75a.75.75 0 0 1-.75-.75Zm7.251 10.324.004-5.073-.002-2.253A2.25 2.25 0 0 0 5.003 2.5H1.5v9h3.757a3.75 3.75 0 0 1 1.994.574ZM8.755 4.75l-.004 7.322a3.752 3.752 0 0 1 1.992-.572H14.5v-9h-3.495a2.25 2.25 0 0 0-2.25 2.25Z",
  box: "m8.878.392 5.25 3.045c.54.314.872.89.872 1.514v6.098a1.75 1.75 0 0 1-.872 1.514l-5.25 3.045a1.75 1.75 0 0 1-1.756 0l-5.25-3.045A1.75 1.75 0 0 1 1 11.049V4.951c0-.624.332-1.201.872-1.514L7.122.392a1.75 1.75 0 0 1 1.756 0ZM7.875 1.69l-4.63 2.685L8 7.133l4.755-2.758-4.63-2.685a.248.248 0 0 0-.25 0ZM2.5 5.677v5.372c0 .09.047.171.125.216l4.625 2.683V8.432Zm6.25 8.271 4.625-2.683a.25.25 0 0 0 .125-.216V5.677L8.75 8.432Z",
  chip: "M6.5.75V2h3V.75a.75.75 0 0 1 1.5 0V2h1.25c.966 0 1.75.784 1.75 1.75V5h1.25a.75.75 0 0 1 0 1.5H14v3h1.25a.75.75 0 0 1 0 1.5H14v1.25A1.75 1.75 0 0 1 12.25 14H11v1.25a.75.75 0 0 1-1.5 0V14h-3v1.25a.75.75 0 0 1-1.5 0V14H3.75A1.75 1.75 0 0 1 2 12.25V11H.75a.75.75 0 0 1 0-1.5H2v-3H.75a.75.75 0 0 1 0-1.5H2V3.75C2 2.784 2.784 2 3.75 2H5V.75a.75.75 0 0 1 1.5 0Zm5.75 11.75a.25.25 0 0 0 .25-.25v-8.5a.25.25 0 0 0-.25-.25h-8.5a.25.25 0 0 0-.25.25v8.5c0 .138.112.25.25.25ZM5.75 5h4.5a.75.75 0 0 1 .75.75v4.5a.75.75 0 0 1-.75.75h-4.5a.75.75 0 0 1-.75-.75v-4.5A.75.75 0 0 1 5.75 5Zm.75 4.5h3v-3h-3Z",
  speech: "M1.75 1h8.5c.966 0 1.75.784 1.75 1.75v5.5A1.75 1.75 0 0 1 10.25 10H7.061l-2.574 2.573A1.458 1.458 0 0 1 2 11.543V10h-.25A1.75 1.75 0 0 1 0 8.25v-5.5C0 1.784.784 1 1.75 1ZM1.5 2.75v5.5c0 .138.112.25.25.25h1a.75.75 0 0 1 .75.75v2.19l2.72-2.72a.749.749 0 0 1 .53-.22h3.5a.25.25 0 0 0 .25-.25v-5.5a.25.25 0 0 0-.25-.25h-8.5a.25.25 0 0 0-.25.25Zm13 2a.25.25 0 0 0-.25-.25h-.5a.75.75 0 0 1 0-1.5h.5c.966 0 1.75.784 1.75 1.75v5.5A1.75 1.75 0 0 1 14.25 12H14v1.543a1.458 1.458 0 0 1-2.487 1.03L9.22 12.28a.749.749 0 0 1 .326-1.275.749.749 0 0 1 .734.215l2.22 2.22v-2.19a.75.75 0 0 1 .75-.75h1a.25.25 0 0 0 .25-.25Z",
  tasks: "M2 2h4a1 1 0 0 1 1 1v4a1 1 0 0 1-1 1H2a1 1 0 0 1-1-1V3a1 1 0 0 1 1-1Zm4.655 8.595a.75.75 0 0 1 0 1.06L4.03 14.28a.75.75 0 0 1-1.06 0l-1.5-1.5a.749.749 0 0 1 .326-1.275.749.749 0 0 1 .734.215l.97.97 2.095-2.095a.75.75 0 0 1 1.06 0ZM9.75 2.5h5.5a.75.75 0 0 1 0 1.5h-5.5a.75.75 0 0 1 0-1.5Zm0 5h5.5a.75.75 0 0 1 0 1.5h-5.5a.75.75 0 0 1 0-1.5Zm0 5h5.5a.75.75 0 0 1 0 1.5h-5.5a.75.75 0 0 1 0-1.5Zm-7.25-9v3h3v-3Z",
  checks: "M2.5 1.75v11.5c0 .138.112.25.25.25h3.17a.75.75 0 0 1 0 1.5H2.75A1.75 1.75 0 0 1 1 13.25V1.75C1 .784 1.784 0 2.75 0h8.5C12.216 0 13 .784 13 1.75v7.736a.75.75 0 0 1-1.5 0V1.75a.25.25 0 0 0-.25-.25h-8.5a.25.25 0 0 0-.25.25Zm13.274 9.537v-.001l-4.557 4.45a.75.75 0 0 1-1.055-.008l-1.943-1.95a.75.75 0 0 1 1.062-1.058l1.419 1.425 4.026-3.932a.75.75 0 1 1 1.048 1.074ZM4.75 4h4.5a.75.75 0 0 1 0 1.5h-4.5a.75.75 0 0 1 0-1.5ZM4 7.75A.75.75 0 0 1 4.75 7h2a.75.75 0 0 1 0 1.5h-2A.75.75 0 0 1 4 7.75Z",
  trash: "M11 1.75V3h2.25a.75.75 0 0 1 0 1.5H2.75a.75.75 0 0 1 0-1.5H5V1.75C5 .784 5.784 0 6.75 0h2.5C10.216 0 11 .784 11 1.75ZM4.496 6.675l.66 6.6a.25.25 0 0 0 .249.225h5.19a.25.25 0 0 0 .249-.225l.66-6.6a.75.75 0 0 1 1.492.149l-.66 6.6A1.748 1.748 0 0 1 10.595 15h-5.19a1.75 1.75 0 0 1-1.741-1.575l-.66-6.6a.75.75 0 1 1 1.492-.15ZM6.5 1.75V3h3V1.75a.25.25 0 0 0-.25-.25h-2.5a.25.25 0 0 0-.25.25Z",
  flask: "M5 5.782V2.5h-.25a.75.75 0 0 1 0-1.5h6.5a.75.75 0 0 1 0 1.5H11v3.282l3.666 5.76C15.619 13.04 14.543 15 12.767 15H3.233c-1.776 0-2.852-1.96-1.899-3.458Zm-2.4 6.565a.75.75 0 0 0 .633 1.153h9.534a.75.75 0 0 0 .633-1.153L12.225 10.5h-8.45ZM9.5 2.5h-3V6c0 .143-.04.283-.117.403L4.73 9h6.54L9.617 6.403A.746.746 0 0 1 9.5 6Z",
  question: "M0 8a8 8 0 1 1 16 0A8 8 0 0 1 0 8Zm8-6.5a6.5 6.5 0 1 0 0 13 6.5 6.5 0 0 0 0-13ZM6.92 6.085h.001a.749.749 0 1 1-1.342-.67c.169-.339.436-.701.849-.977C6.845 4.16 7.369 4 8 4a2.756 2.756 0 0 1 1.637.525c.503.377.863.965.863 1.725 0 .448-.115.83-.329 1.15-.205.307-.47.513-.692.662-.109.072-.22.138-.313.195l-.006.004a6.24 6.24 0 0 0-.26.16.952.952 0 0 0-.276.245.75.75 0 0 1-1.248-.832c.184-.264.42-.489.692-.661.103-.067.207-.132.313-.195l.007-.004c.1-.061.182-.11.258-.161a.969.969 0 0 0 .277-.245C8.96 6.514 9 6.427 9 6.25a.612.612 0 0 0-.262-.525A1.27 1.27 0 0 0 8 5.5c-.369 0-.595.09-.74.187a1.01 1.01 0 0 0-.34.398ZM9 11a1 1 0 1 1-2 0 1 1 0 0 1 2 0Z",
  stack: "M7.122.392a1.75 1.75 0 0 1 1.756 0l5.003 2.902c.83.481.83 1.68 0 2.162L8.878 8.358a1.75 1.75 0 0 1-1.756 0L2.119 5.456a1.251 1.251 0 0 1 0-2.162ZM8.125 1.69a.248.248 0 0 0-.25 0l-4.63 2.685 4.63 2.685a.248.248 0 0 0 .25 0l4.63-2.685ZM1.601 7.789a.75.75 0 0 1 1.025-.273l5.249 3.044a.248.248 0 0 0 .25 0l5.249-3.044a.75.75 0 0 1 .752 1.298l-5.248 3.044a1.75 1.75 0 0 1-1.756 0L1.874 8.814A.75.75 0 0 1 1.6 7.789Zm0 3.5a.75.75 0 0 1 1.025-.273l5.249 3.044a.248.248 0 0 0 .25 0l5.249-3.044a.75.75 0 0 1 .752 1.298l-5.248 3.044a1.75 1.75 0 0 1-1.756 0l-5.248-3.044a.75.75 0 0 1-.273-1.025Z",
  graph: "M1.5 1.75V13.5h13.75a.75.75 0 0 1 0 1.5H.75a.75.75 0 0 1-.75-.75V1.75a.75.75 0 0 1 1.5 0Zm14.28 2.53-5.25 5.25a.75.75 0 0 1-1.06 0L7 7.06 4.28 9.78a.751.751 0 0 1-1.042-.018.751.751 0 0 1-.018-1.042l3.25-3.25a.75.75 0 0 1 1.06 0L10 7.94l4.72-4.72a.751.751 0 0 1 1.042.018.751.751 0 0 1 .018 1.042Z",
  road: "M0 1.75C0 .784.784 0 1.75 0h3.5C6.216 0 7 .784 7 1.75v3.5A1.75 1.75 0 0 1 5.25 7H4v4a1 1 0 0 0 1 1h4v-1.25C9 9.784 9.784 9 10.75 9h3.5c.966 0 1.75.784 1.75 1.75v3.5A1.75 1.75 0 0 1 14.25 16h-3.5A1.75 1.75 0 0 1 9 14.25v-.75H5A2.5 2.5 0 0 1 2.5 11V7h-.75A1.75 1.75 0 0 1 0 5.25Zm1.75-.25a.25.25 0 0 0-.25.25v3.5c0 .138.112.25.25.25h3.5a.25.25 0 0 0 .25-.25v-3.5a.25.25 0 0 0-.25-.25Zm9 9a.25.25 0 0 0-.25.25v3.5c0 .138.112.25.25.25h3.5a.25.25 0 0 0 .25-.25v-3.5a.25.25 0 0 0-.25-.25Z",
  search: "M10.68 11.74a6 6 0 0 1-7.922-8.982 6 6 0 0 1 8.982 7.922l3.04 3.04a.749.749 0 0 1-.326 1.275.749.749 0 0 1-.734-.215ZM11.5 7a4.499 4.499 0 1 0-8.997 0A4.499 4.499 0 0 0 11.5 7Z",
  note: "M0 3.75C0 2.784.784 2 1.75 2h12.5c.966 0 1.75.784 1.75 1.75v8.5A1.75 1.75 0 0 1 14.25 14H1.75A1.75 1.75 0 0 1 0 12.25Zm1.75-.25a.25.25 0 0 0-.25.25v8.5c0 .138.112.25.25.25h12.5a.25.25 0 0 0 .25-.25v-8.5a.25.25 0 0 0-.25-.25ZM3.5 6.25a.75.75 0 0 1 .75-.75h7a.75.75 0 0 1 0 1.5h-7a.75.75 0 0 1-.75-.75Zm.75 2.25h4a.75.75 0 0 1 0 1.5h-4a.75.75 0 0 1 0-1.5Z",
  nodes: "M15 3a3 3 0 0 1-5.175 2.066l-3.92 2.179a2.994 2.994 0 0 1 0 1.51l3.92 2.179a3 3 0 1 1-.73 1.31l-3.92-2.178a3 3 0 1 1 0-4.133l3.92-2.178A3 3 0 1 1 15 3Zm-1.5 10a1.5 1.5 0 1 0-3.001.001A1.5 1.5 0 0 0 13.5 13Zm-9-5a1.5 1.5 0 1 0-3.001.001A1.5 1.5 0 0 0 4.5 8Zm9-5a1.5 1.5 0 1 0-3.001.001A1.5 1.5 0 0 0 13.5 3Z",
  file: "M2 1.75C2 .784 2.784 0 3.75 0h6.586c.464 0 .909.184 1.237.513l2.914 2.914c.329.328.513.773.513 1.237v9.586A1.75 1.75 0 0 1 13.25 16h-9.5A1.75 1.75 0 0 1 2 14.25Zm1.75-.25a.25.25 0 0 0-.25.25v12.5c0 .138.112.25.25.25h9.5a.25.25 0 0 0 .25-.25V6h-2.75A1.75 1.75 0 0 1 9 4.25V1.5Zm6.75.062V4.25c0 .138.112.25.25.25h2.688l-.011-.013-2.914-2.914-.013-.011Z",
  database: "M1 3.5c0-.626.292-1.165.7-1.59.406-.422.956-.767 1.579-1.041C4.525.32 6.195 0 8 0c1.805 0 3.475.32 4.722.869.622.274 1.172.62 1.578 1.04.408.426.7.965.7 1.591v9c0 .626-.292 1.165-.7 1.59-.406.422-.956.767-1.579 1.041C11.476 15.68 9.806 16 8 16c-1.805 0-3.475-.32-4.721-.869-.623-.274-1.173-.62-1.579-1.04-.408-.426-.7-.965-.7-1.591Zm1.5 0c0 .133.058.318.282.551.227.237.591.483 1.101.707C4.898 5.205 6.353 5.5 8 5.5c1.646 0 3.101-.295 4.118-.742.508-.224.873-.471 1.1-.708.224-.232.282-.417.282-.55 0-.133-.058-.318-.282-.551-.227-.237-.591-.483-1.101-.707C11.102 1.795 9.647 1.5 8 1.5c-1.646 0-3.101.295-4.118.742-.508.224-.873.471-1.1.708-.224.232-.282.417-.282.55Zm0 4.5c0 .133.058.318.282.551.227.237.591.483 1.101.707C4.898 9.705 6.353 10 8 10c1.646 0 3.101-.295 4.118-.742.508-.224.873-.471 1.1-.708.224-.232.282-.417.282-.55V5.724c-.241.15-.503.286-.778.407C11.475 6.68 9.805 7 8 7c-1.805 0-3.475-.32-4.721-.869a6.15 6.15 0 0 1-.779-.407Zm0 2.225V12.5c0 .133.058.318.282.55.227.237.592.484 1.1.708 1.016.447 2.471.742 4.118.742 1.647 0 3.102-.295 4.117-.742.51-.224.874-.47 1.101-.707.224-.233.282-.418.282-.551v-2.275c-.241.15-.503.285-.778.406-1.247.549-2.917.869-4.722.869-1.805 0-3.475-.32-4.721-.869a6.327 6.327 0 0 1-.779-.406Z",
  folder: "M0 2.75C0 1.784.784 1 1.75 1H5c.55 0 1.07.26 1.4.7l.9 1.2a.25.25 0 0 0 .2.1h6.75c.966 0 1.75.784 1.75 1.75v8.5A1.75 1.75 0 0 1 14.25 15H1.75A1.75 1.75 0 0 1 0 13.25Zm1.75-.25a.25.25 0 0 0-.25.25v10.5c0 .138.112.25.25.25h12.5a.25.25 0 0 0 .25-.25v-8.5a.25.25 0 0 0-.25-.25H7.5c-.55 0-1.07-.26-1.4-.7l-.9-1.2a.25.25 0 0 0-.2-.1Z",
  law: "M8.75.75V2h.985c.304 0 .603.08.867.231l1.29.736c.038.022.08.033.124.033h2.234a.75.75 0 0 1 0 1.5h-.427l2.111 4.692a.75.75 0 0 1-.154.838l-.53-.53.529.531-.001.002-.002.002-.006.006-.006.005-.01.01-.045.04c-.21.176-.441.327-.686.45C14.556 10.78 13.88 11 13 11a4.498 4.498 0 0 1-2.023-.454 3.544 3.544 0 0 1-.686-.45l-.045-.04-.016-.015-.006-.006-.004-.004v-.001a.75.75 0 0 1-.154-.838L12.178 4.5h-.162c-.305 0-.604-.079-.868-.231l-1.29-.736a.245.245 0 0 0-.124-.033H8.75V13h2.5a.75.75 0 0 1 0 1.5h-6.5a.75.75 0 0 1 0-1.5h2.5V3.5h-.984a.245.245 0 0 0-.124.033l-1.289.737c-.265.15-.564.23-.869.23h-.162l2.112 4.692a.75.75 0 0 1-.154.838l-.53-.53.529.531-.001.002-.002.002-.006.006-.016.015-.045.04c-.21.176-.441.327-.686.45C4.556 10.78 3.88 11 3 11a4.498 4.498 0 0 1-2.023-.454 3.544 3.544 0 0 1-.686-.45l-.045-.04-.016-.015-.006-.006-.004-.004v-.001a.75.75 0 0 1-.154-.838L2.178 4.5H1.75a.75.75 0 0 1 0-1.5h2.234a.249.249 0 0 0 .125-.033l1.288-.737c.265-.15.564-.23.869-.23h.984V.75a.75.75 0 0 1 1.5 0Zm2.945 8.477c.285.135.718.273 1.305.273s1.02-.138 1.305-.273L13 6.327Zm-10 0c.285.135.718.273 1.305.273s1.02-.138 1.305-.273L3 6.327Z",
  grade: "M7.693 1.066a.747.747 0 0 1 .614 0l7.25 3.25a.75.75 0 0 1 0 1.368L13 6.831v2.794c0 1.024-.81 1.749-1.66 2.173-.893.447-2.075.702-3.34.702-.278 0-.55-.012-.816-.036a.75.75 0 0 1 .133-1.494c.22.02.45.03.683.03 1.082 0 2.025-.221 2.67-.543.69-.345.83-.682.83-.832V7.503L8.307 8.934a.747.747 0 0 1-.614 0L4 7.28v1.663c.296.105.575.275.812.512.438.438.688 1.059.688 1.796v3a.75.75 0 0 1-.75.75h-3a.75.75 0 0 1-.75-.75v-3c0-.737.25-1.358.688-1.796.237-.237.516-.407.812-.512V6.606L.443 5.684a.75.75 0 0 1 0-1.368ZM2.583 5 8 7.428 13.416 5 8 2.572ZM2.5 11.25v2.25H4v-2.25c0-.388-.125-.611-.25-.735a.697.697 0 0 0-.5-.203.707.707 0 0 0-.5.203c-.125.124-.25.347-.25.735Z",
  screen: "M14.25 1c.966 0 1.75.784 1.75 1.75v7.5A1.75 1.75 0 0 1 14.25 12h-3.727c.099 1.041.52 1.872 1.292 2.757A.752.752 0 0 1 11.25 16h-6.5a.75.75 0 0 1-.565-1.243c.772-.885 1.192-1.716 1.292-2.757H1.75A1.75 1.75 0 0 1 0 10.25v-7.5C0 1.784.784 1 1.75 1ZM1.75 2.5a.25.25 0 0 0-.25.25v7.5c0 .138.112.25.25.25h12.5a.25.25 0 0 0 .25-.25v-7.5a.25.25 0 0 0-.25-.25ZM9.018 12H6.982a5.72 5.72 0 0 1-.765 2.5h3.566a5.72 5.72 0 0 1-.765-2.5Z",
  bolt: "M9.504.43a1.516 1.516 0 0 1 2.437 1.713L10.415 5.5h2.123c1.57 0 2.346 1.909 1.22 3.004l-7.34 7.142a1.249 1.249 0 0 1-.871.354h-.302a1.25 1.25 0 0 1-1.157-1.723L5.633 10.5H3.462c-1.57 0-2.346-1.909-1.22-3.004L9.503.429Zm1.047 1.074L3.286 8.571A.25.25 0 0 0 3.462 9H6.75a.75.75 0 0 1 .694 1.034l-1.713 4.188 6.982-6.793A.25.25 0 0 0 12.538 7H9.25a.75.75 0 0 1-.683-1.06l2.008-4.418.003-.006a.036.036 0 0 0-.004-.009l-.006-.006-.008-.001c-.003 0-.006.002-.009.004Z",
  rocket: "M14.064 0h.186C15.216 0 16 .784 16 1.75v.186a8.752 8.752 0 0 1-2.564 6.186l-.458.459c-.314.314-.641.616-.979.904v3.207c0 .608-.315 1.172-.833 1.49l-2.774 1.707a.749.749 0 0 1-1.11-.418l-.954-3.102a1.214 1.214 0 0 1-.145-.125L3.754 9.816a1.218 1.218 0 0 1-.124-.145L.528 8.717a.749.749 0 0 1-.418-1.11l1.71-2.774A1.748 1.748 0 0 1 3.31 4h3.204c.288-.338.59-.665.904-.979l.459-.458A8.749 8.749 0 0 1 14.064 0ZM8.938 3.623h-.002l-.458.458c-.76.76-1.437 1.598-2.02 2.5l-1.5 2.317 2.143 2.143 2.317-1.5c.902-.583 1.74-1.26 2.499-2.02l.459-.458a7.25 7.25 0 0 0 2.123-5.127V1.75a.25.25 0 0 0-.25-.25h-.186a7.249 7.249 0 0 0-5.125 2.123ZM3.56 14.56c-.732.732-2.334 1.045-3.005 1.148a.234.234 0 0 1-.201-.064.234.234 0 0 1-.064-.201c.103-.671.416-2.273 1.15-3.003a1.502 1.502 0 1 1 2.12 2.12Zm6.94-3.935c-.088.06-.177.118-.266.175l-2.35 1.521.548 1.783 1.949-1.2a.25.25 0 0 0 .119-.213ZM3.678 8.116 5.2 5.766c.058-.09.117-.178.176-.266H3.309a.25.25 0 0 0-.213.119l-1.2 1.95ZM12 5a1 1 0 1 1-2 0 1 1 0 0 1 2 0Z",
  server: "M1.75 1h12.5c.966 0 1.75.784 1.75 1.75v4c0 .372-.116.717-.314 1 .198.283.314.628.314 1v4a1.75 1.75 0 0 1-1.75 1.75H1.75A1.75 1.75 0 0 1 0 12.75v-4c0-.358.109-.707.314-1a1.739 1.739 0 0 1-.314-1v-4C0 1.784.784 1 1.75 1ZM1.5 2.75v4c0 .138.112.25.25.25h12.5a.25.25 0 0 0 .25-.25v-4a.25.25 0 0 0-.25-.25H1.75a.25.25 0 0 0-.25.25Zm.25 5.75a.25.25 0 0 0-.25.25v4c0 .138.112.25.25.25h12.5a.25.25 0 0 0 .25-.25v-4a.25.25 0 0 0-.25-.25ZM7 4.75A.75.75 0 0 1 7.75 4h4.5a.75.75 0 0 1 0 1.5h-4.5A.75.75 0 0 1 7 4.75ZM7.75 10h4.5a.75.75 0 0 1 0 1.5h-4.5a.75.75 0 0 1 0-1.5ZM3 4.75A.75.75 0 0 1 3.75 4h.5a.75.75 0 0 1 0 1.5h-.5A.75.75 0 0 1 3 4.75ZM3.75 10h.5a.75.75 0 0 1 0 1.5h-.5a.75.75 0 0 1 0-1.5Z",
  plug: "M4 8H2.5a1 1 0 0 0-1 1v5.25a.75.75 0 0 1-1.5 0V9a2.5 2.5 0 0 1 2.5-2.5H4V5.133a1.75 1.75 0 0 1 1.533-1.737l2.831-.353.76-.913c.332-.4.825-.63 1.344-.63h.782c.966 0 1.75.784 1.75 1.75V4h2.25a.75.75 0 0 1 0 1.5H13v4h2.25a.75.75 0 0 1 0 1.5H13v.75a1.75 1.75 0 0 1-1.75 1.75h-.782c-.519 0-1.012-.23-1.344-.63l-.761-.912-2.83-.354A1.75 1.75 0 0 1 4 9.867Zm6.276-4.91-.95 1.14a.753.753 0 0 1-.483.265l-3.124.39a.25.25 0 0 0-.219.248v4.734c0 .126.094.233.219.249l3.124.39a.752.752 0 0 1 .483.264l.95 1.14a.25.25 0 0 0 .192.09h.782a.25.25 0 0 0 .25-.25v-8.5a.25.25 0 0 0-.25-.25h-.782a.25.25 0 0 0-.192.09Z",
  table: "M0 1.75C0 .784.784 0 1.75 0h12.5C15.216 0 16 .784 16 1.75v12.5A1.75 1.75 0 0 1 14.25 16H1.75A1.75 1.75 0 0 1 0 14.25ZM6.5 6.5v8h7.75a.25.25 0 0 0 .25-.25V6.5Zm8-1.5V1.75a.25.25 0 0 0-.25-.25H6.5V5Zm-13 1.5v7.75c0 .138.112.25.25.25H5v-8ZM5 5V1.5H1.75a.25.25 0 0 0-.25.25V5Z",
  code: "m11.28 3.22 4.25 4.25a.75.75 0 0 1 0 1.06l-4.25 4.25a.749.749 0 0 1-1.275-.326.749.749 0 0 1 .215-.734L13.94 8l-3.72-3.72a.749.749 0 0 1 .326-1.275.749.749 0 0 1 .734.215Zm-6.56 0a.751.751 0 0 1 1.042.018.751.751 0 0 1 .018 1.042L2.06 8l3.72 3.72a.749.749 0 0 1-.326 1.275.749.749 0 0 1-.734-.215L.47 8.53a.75.75 0 0 1 0-1.06Z",
  arrows: "M3.72 3.72a.751.751 0 0 1 1.042.018.751.751 0 0 1 .018 1.042L2.56 7h10.88l-2.22-2.22a.751.751 0 0 1 .018-1.042.751.751 0 0 1 1.042-.018l3.5 3.5a.75.75 0 0 1 0 1.06l-3.5 3.5a.749.749 0 0 1-1.275-.326.749.749 0 0 1 .215-.734l2.22-2.22H2.56l2.22 2.22a.749.749 0 0 1-.326 1.275.749.749 0 0 1-.734-.215l-3.5-3.5a.75.75 0 0 1 0-1.06Z",
  tag: "M1 7.775V2.75C1 1.784 1.784 1 2.75 1h5.025c.464 0 .91.184 1.238.513l6.25 6.25a1.75 1.75 0 0 1 0 2.474l-5.026 5.026a1.75 1.75 0 0 1-2.474 0l-6.25-6.25A1.752 1.752 0 0 1 1 7.775Zm1.5 0c0 .066.026.13.073.177l6.25 6.25a.25.25 0 0 0 .354 0l5.025-5.025a.25.25 0 0 0 0-.354l-6.25-6.25a.25.25 0 0 0-.177-.073H2.75a.25.25 0 0 0-.25.25ZM6 5a1 1 0 1 1 0 2 1 1 0 0 1 0-2Z",
  columns: "M2.75 0h2.5C6.216 0 7 .784 7 1.75v12.5A1.75 1.75 0 0 1 5.25 16h-2.5A1.75 1.75 0 0 1 1 14.25V1.75C1 .784 1.784 0 2.75 0Zm8 0h2.5C14.216 0 15 .784 15 1.75v12.5A1.75 1.75 0 0 1 13.25 16h-2.5A1.75 1.75 0 0 1 9 14.25V1.75C9 .784 9.784 0 10.75 0ZM2.5 1.75v12.5c0 .138.112.25.25.25h2.5a.25.25 0 0 0 .25-.25V1.75a.25.25 0 0 0-.25-.25h-2.5a.25.25 0 0 0-.25.25Zm8 0v12.5c0 .138.112.25.25.25h2.5a.25.25 0 0 0 .25-.25V1.75a.25.25 0 0 0-.25-.25h-2.5a.25.25 0 0 0-.25.25Z",
  filter: "M.75 3h14.5a.75.75 0 0 1 0 1.5H.75a.75.75 0 0 1 0-1.5ZM3 7.75A.75.75 0 0 1 3.75 7h8.5a.75.75 0 0 1 0 1.5h-8.5A.75.75 0 0 1 3 7.75Zm3 4a.75.75 0 0 1 .75-.75h2.5a.75.75 0 0 1 0 1.5h-2.5a.75.75 0 0 1-.75-.75Z",
  letters: "M6.71 10H2.332l-.874 2.498a.75.75 0 0 1-1.415-.496l3.39-9.688a1.217 1.217 0 0 1 2.302.018l3.227 9.681a.75.75 0 0 1-1.423.474Zm3.13-4.358C10.53 4.374 11.87 4 13 4c1.5 0 3 .939 3 2.601v5.649a.75.75 0 0 1-1.448.275C13.995 12.82 13.3 13 12.5 13c-.77 0-1.514-.231-2.078-.709-.577-.488-.922-1.199-.922-2.041 0-.694.265-1.411.887-1.944C11 7.78 11.88 7.5 13 7.5h1.5v-.899c0-.54-.5-1.101-1.5-1.101-.869 0-1.528.282-1.84.858a.75.75 0 1 1-1.32-.716ZM6.21 8.5 4.574 3.594 2.857 8.5Zm8.29.5H13c-.881 0-1.375.22-1.637.444-.253.217-.363.5-.363.806 0 .408.155.697.39.896.249.21.63.354 1.11.354.732 0 1.26-.209 1.588-.449.35-.257.412-.495.412-.551Z",
  brush: "M11.134 1.535c.7-.509 1.416-.942 2.076-1.155.649-.21 1.463-.267 2.069.34.603.601.568 1.411.368 2.07-.202.668-.624 1.39-1.125 2.096-1.011 1.424-2.496 2.987-3.775 4.249-1.098 1.084-2.132 1.839-3.04 2.3a3.744 3.744 0 0 1-1.055 3.217c-.431.431-1.065.691-1.657.861-.614.177-1.294.287-1.914.357A21.151 21.151 0 0 1 .797 16H.743l.007-.75H.749L.742 16a.75.75 0 0 1-.743-.742l.743-.008-.742.007v-.054a21.25 21.25 0 0 1 .13-2.284c.067-.647.187-1.287.358-1.914.17-.591.43-1.226.86-1.657a3.746 3.746 0 0 1 3.227-1.054c.466-.893 1.225-1.907 2.314-2.982 1.271-1.255 2.833-2.75 4.245-3.777ZM1.62 13.089c-.051.464-.086.929-.104 1.395.466-.018.932-.053 1.396-.104a10.511 10.511 0 0 0 1.668-.309c.526-.151.856-.325 1.011-.48a2.25 2.25 0 1 0-3.182-3.182c-.155.155-.329.485-.48 1.01a10.515 10.515 0 0 0-.309 1.67Zm10.396-10.34c-1.224.89-2.605 2.189-3.822 3.384l1.718 1.718c1.21-1.205 2.51-2.597 3.387-3.833.47-.662.78-1.227.912-1.662.134-.444.032-.551.009-.575h-.001V1.78c-.014-.014-.113-.113-.548.027-.432.14-.995.462-1.655.942Zm-4.832 7.266-.001.001a9.859 9.859 0 0 0 1.63-1.142L7.155 7.216a9.7 9.7 0 0 0-1.161 1.607c.482.302.889.71 1.19 1.192Z",
  card: "M10.75 9a.75.75 0 0 0 0 1.5h1.5a.75.75 0 0 0 0-1.5h-1.5ZM0 3.75C0 2.784.784 2 1.75 2h12.5c.966 0 1.75.784 1.75 1.75v8.5A1.75 1.75 0 0 1 14.25 14H1.75A1.75 1.75 0 0 1 0 12.25ZM14.5 6.5h-13v5.75c0 .138.112.25.25.25h12.5a.25.25 0 0 0 .25-.25Zm0-2.75a.25.25 0 0 0-.25-.25H1.75a.25.25 0 0 0-.25.25V5h13Z",
  press: "M8 16A8 8 0 1 1 8 0a8 8 0 0 1 0 16Zm0-1.5a6.5 6.5 0 1 0 0-13 6.5 6.5 0 0 0 0 13ZM5 5.75A.75.75 0 0 1 5.75 5h4.5a.75.75 0 0 1 .75.75v4.5a.75.75 0 0 1-.75.75h-4.5a.75.75 0 0 1-.75-.75Z",
  picture: "M16 13.25A1.75 1.75 0 0 1 14.25 15H1.75A1.75 1.75 0 0 1 0 13.25V2.75C0 1.784.784 1 1.75 1h12.5c.966 0 1.75.784 1.75 1.75ZM1.75 2.5a.25.25 0 0 0-.25.25v10.5c0 .138.112.25.25.25h.94l.03-.03 6.077-6.078a1.75 1.75 0 0 1 2.412-.06L14.5 10.31V2.75a.25.25 0 0 0-.25-.25Zm12.5 11a.25.25 0 0 0 .25-.25v-.917l-4.298-3.889a.25.25 0 0 0-.344.009L4.81 13.5ZM7 6a2 2 0 1 1-3.999.001A2 2 0 0 1 7 6ZM5.5 6a.5.5 0 1 0-1 0 .5.5 0 0 0 1 0Z",
  dashboard: "M5.75 10c.966 0 1.75.784 1.75 1.75v1.5A1.75 1.75 0 0 1 5.75 15h-3A1.75 1.75 0 0 1 1 13.25v-1.5c0-.966.784-1.75 1.75-1.75zm-3 1.5a.25.25 0 0 0-.25.25v1.5c0 .138.112.25.25.25h3a.25.25 0 0 0 .25-.25v-1.5a.25.25 0 0 0-.25-.25zM13.25 7c.966 0 1.75.784 1.75 1.75v4.5A1.75 1.75 0 0 1 13.25 15h-3a1.75 1.75 0 0 1-1.75-1.75v-4.5c0-.966.784-1.75 1.75-1.75zm-3 1.5a.25.25 0 0 0-.25.25v4.5c0 .138.112.25.25.25h3a.25.25 0 0 0 .25-.25v-4.5a.25.25 0 0 0-.25-.25zM5.75 1c.966 0 1.75.784 1.75 1.75v4.5A1.75 1.75 0 0 1 5.75 9h-3A1.75 1.75 0 0 1 1 7.25v-4.5C1 1.784 1.784 1 2.75 1zm-3 1.5a.25.25 0 0 0-.25.25v4.5c0 .138.112.25.25.25h3A.25.25 0 0 0 6 7.25v-4.5a.25.25 0 0 0-.25-.25zM13.25 1c.966 0 1.75.784 1.75 1.75v1.5A1.75 1.75 0 0 1 13.25 6h-3A1.75 1.75 0 0 1 8.5 4.25v-1.5c0-.966.784-1.75 1.75-1.75zm-3 1.5a.25.25 0 0 0-.25.25v1.5c0 .138.112.25.25.25h3a.25.25 0 0 0 .25-.25v-1.5a.25.25 0 0 0-.25-.25z",
  bookmark: "M3 2.75C3 1.784 3.784 1 4.75 1h6.5c.966 0 1.75.784 1.75 1.75v11.5a.75.75 0 0 1-1.227.579L8 11.722l-3.773 3.107A.751.751 0 0 1 3 14.25Zm1.75-.25a.25.25 0 0 0-.25.25v9.91l3.023-2.489a.75.75 0 0 1 .954 0l3.023 2.49V2.75a.25.25 0 0 0-.25-.25Z",
  talk: "M1.75 1h8.5c.966 0 1.75.784 1.75 1.75v5.5A1.75 1.75 0 0 1 10.25 10H7.061l-2.574 2.573A1.458 1.458 0 0 1 2 11.543V10h-.25A1.75 1.75 0 0 1 0 8.25v-5.5C0 1.784.784 1 1.75 1ZM1.5 2.75v5.5c0 .138.112.25.25.25h1a.75.75 0 0 1 .75.75v2.19l2.72-2.72a.749.749 0 0 1 .53-.22h3.5a.25.25 0 0 0 .25-.25v-5.5a.25.25 0 0 0-.25-.25h-8.5a.25.25 0 0 0-.25.25Zm13 2a.25.25 0 0 0-.25-.25h-.5a.75.75 0 0 1 0-1.5h.5c.966 0 1.75.784 1.75 1.75v5.5A1.75 1.75 0 0 1 14.25 12H14v1.543a1.458 1.458 0 0 1-2.487 1.03L9.22 12.28a.749.749 0 0 1 .326-1.275.749.749 0 0 1 .734.215l2.22 2.22v-2.19a.75.75 0 0 1 .75-.75h1a.25.25 0 0 0 .25-.25Z",
  mirror: "M15.547 3.061A.75.75 0 0 1 16 3.75v8.5a.751.751 0 0 1-1.265.545l-4.5-4.25a.75.75 0 0 1 0-1.09l4.5-4.25a.75.75 0 0 1 .812-.144ZM0 12.25v-8.5a.751.751 0 0 1 1.265-.545l4.5 4.25a.75.75 0 0 1 0 1.09l-4.5 4.25A.75.75 0 0 1 0 12.25Zm1.5-6.76v5.02L4.158 8ZM11.842 8l2.658 2.51V5.49ZM8 4a.75.75 0 0 1 .75.75v.5a.75.75 0 0 1-1.5 0v-.5A.75.75 0 0 1 8 4Zm.75-2.25v.5a.75.75 0 0 1-1.5 0v-.5a.75.75 0 0 1 1.5 0Zm0 6v.5a.75.75 0 0 1-1.5 0v-.5a.75.75 0 0 1 1.5 0ZM8 10a.75.75 0 0 1 .75.75v.5a.75.75 0 0 1-1.5 0v-.5A.75.75 0 0 1 8 10Zm0 3a.75.75 0 0 1 .75.75v.5a.75.75 0 0 1-1.5 0v-.5A.75.75 0 0 1 8 13Z",
  pulse: "M6 2c.306 0 .582.187.696.471L10 10.731l1.304-3.26A.751.751 0 0 1 12 7h3.25a.75.75 0 0 1 0 1.5h-2.742l-1.812 4.528a.751.751 0 0 1-1.392 0L6 4.77 4.696 8.03A.75.75 0 0 1 4 8.5H.75a.75.75 0 0 1 0-1.5h2.742l1.812-4.529A.751.751 0 0 1 6 2Z",
  scroll: "M5 8.25a.75.75 0 0 1 .75-.75h4a.75.75 0 0 1 0 1.5h-4A.75.75 0 0 1 5 8.25ZM4 10.5A.75.75 0 0 0 4 12h4a.75.75 0 0 0 0-1.5H4ZM13-.005c1.654 0 3 1.328 3 3 0 .982-.338 1.933-.783 2.818-.443.879-1.028 1.758-1.582 2.588l-.011.017c-.568.853-1.104 1.659-1.501 2.446-.398.789-.623 1.494-.623 2.136a1.5 1.5 0 1 0 2.333-1.248.75.75 0 0 1 .834-1.246A3 3 0 0 1 13 16H3a3 3 0 0 1-3-3c0-1.582.891-3.135 1.777-4.506.209-.322.418-.637.623-.946.473-.709.923-1.386 1.287-2.048H2.51c-.576 0-1.381-.133-1.907-.783A2.68 2.68 0 0 1 0 2.995a3 3 0 0 1 3-3Zm0 1.5a1.5 1.5 0 0 0-1.5 1.5c0 .476.223.834.667 1.132A.75.75 0 0 1 11.75 5.5H5.368c-.467 1.003-1.141 2.015-1.773 2.963-.192.289-.381.571-.558.845C2.13 10.711 1.5 11.916 1.5 13A1.5 1.5 0 0 0 3 14.5h7.401A2.989 2.989 0 0 1 10 13c0-.979.338-1.928.784-2.812.441-.874 1.023-1.748 1.575-2.576l.017-.026c.568-.853 1.103-1.658 1.501-2.448.398-.79.623-1.497.623-2.143 0-.838-.669-1.5-1.5-1.5Zm-10 0a1.5 1.5 0 0 0-1.5 1.5c0 .321.1.569.27.778.097.12.325.227.74.227h7.674A2.737 2.737 0 0 1 10 2.995c0-.546.146-1.059.401-1.5Z",
  signpost: "M7.75 0a.75.75 0 0 1 .75.75V3h3.634c.414 0 .814.147 1.13.414l2.07 1.75a1.75 1.75 0 0 1 0 2.672l-2.07 1.75a1.75 1.75 0 0 1-1.13.414H8.5v5.25a.75.75 0 0 1-1.5 0V10H2.75A1.75 1.75 0 0 1 1 8.25v-3.5C1 3.784 1.784 3 2.75 3H7V.75A.75.75 0 0 1 7.75 0Zm4.384 8.5a.25.25 0 0 0 .161-.06l2.07-1.75a.248.248 0 0 0 0-.38l-2.07-1.75a.25.25 0 0 0-.161-.06H2.75a.25.25 0 0 0-.25.25v3.5c0 .138.112.25.25.25h9.384Z",
  flame: "M9.533.753V.752c.217 2.385 1.463 3.626 2.653 4.81C13.37 6.74 14.498 7.863 14.498 10c0 3.5-3 6-6.5 6S1.5 13.512 1.5 10c0-1.298.536-2.56 1.425-3.286.376-.308.862 0 1.035.454C4.46 8.487 5.581 8.419 6 8c.282-.282.341-.811-.003-1.5C4.34 3.187 7.035.75 8.77.146c.39-.137.726.194.763.607ZM7.998 14.5c2.832 0 5-1.98 5-4.5 0-1.463-.68-2.19-1.879-3.383l-.036-.037c-1.013-1.008-2.3-2.29-2.834-4.434-.322.256-.63.579-.864.953-.432.696-.621 1.58-.046 2.73.473.947.67 2.284-.278 3.232-.61.61-1.545.84-2.403.633a2.79 2.79 0 0 1-1.436-.874A3.198 3.198 0 0 0 3 10c0 2.53 2.164 4.5 4.998 4.5Z",
  robot: "M0 8a8 8 0 0 1 16 0v5.25a.75.75 0 0 1-1.5 0V8a6.5 6.5 0 1 0-13 0v5.25a.75.75 0 0 1-1.5 0Zm3-1.25C3 5.784 3.784 5 4.75 5h6.5c.966 0 1.75.784 1.75 1.75v1.5A1.75 1.75 0 0 1 11.25 10h-6.5A1.75 1.75 0 0 1 3 8.25Zm1.47-.53a.75.75 0 0 0 0 1.06l1.5 1.5a.75.75 0 0 0 1.06 0L8 7.81l.97.97a.75.75 0 0 0 1.06 0l1.5-1.5a.749.749 0 0 0-.326-1.275.749.749 0 0 0-.734.215l-.97.97-.97-.97a.75.75 0 0 0-1.06 0l-.97.97-.97-.97a.75.75 0 0 0-1.06 0Zm1.03 6.03a.75.75 0 0 1 .75-.75h3.5a.75.75 0 0 1 0 1.5h-3.5a.75.75 0 0 1-.75-.75Z",
  meter: "M8 1.5a6.5 6.5 0 1 0 6.016 4.035.75.75 0 0 1 1.388-.57 8 8 0 1 1-4.37-4.37.75.75 0 1 1-.569 1.389A6.473 6.473 0 0 0 8 1.5Zm6.28.22a.75.75 0 0 1 0 1.06l-4.063 4.064a2.5 2.5 0 1 1-1.06-1.06L13.22 1.72a.75.75 0 0 1 1.06 0ZM7 8a1 1 0 1 0 2 0 1 1 0 0 0-2 0Z",
  globe: "M8 0a8 8 0 1 1 0 16A8 8 0 0 1 8 0ZM5.78 8.75a9.64 9.64 0 0 0 1.363 4.177c.255.426.542.832.857 1.215.245-.296.551-.705.857-1.215A9.64 9.64 0 0 0 10.22 8.75Zm4.44-1.5a9.64 9.64 0 0 0-1.363-4.177c-.307-.51-.612-.919-.857-1.215a9.927 9.927 0 0 0-.857 1.215A9.64 9.64 0 0 0 5.78 7.25Zm-5.944 1.5H1.543a6.507 6.507 0 0 0 4.666 5.5c-.123-.181-.24-.365-.352-.552-.715-1.192-1.437-2.874-1.581-4.948Zm-2.733-1.5h2.733c.144-2.074.866-3.756 1.58-4.948.12-.197.237-.381.353-.552a6.507 6.507 0 0 0-4.666 5.5Zm10.181 1.5c-.144 2.074-.866 3.756-1.58 4.948-.12.197-.237.381-.353.552a6.507 6.507 0 0 0 4.666-5.5Zm2.733-1.5a6.507 6.507 0 0 0-4.666-5.5c.123.181.24.365.353.552.714 1.192 1.436 2.874 1.58 4.948Z",
  gear: "M8 0a8.2 8.2 0 0 1 .701.031C9.444.095 9.99.645 10.16 1.29l.288 1.107c.018.066.079.158.212.224.231.114.454.243.668.386.123.082.233.09.299.071l1.103-.303c.644-.176 1.392.021 1.82.63.27.385.506.792.704 1.218.315.675.111 1.422-.364 1.891l-.814.806c-.049.048-.098.147-.088.294.016.257.016.515 0 .772-.01.147.038.246.088.294l.814.806c.475.469.679 1.216.364 1.891a7.977 7.977 0 0 1-.704 1.217c-.428.61-1.176.807-1.82.63l-1.102-.302c-.067-.019-.177-.011-.3.071a5.909 5.909 0 0 1-.668.386c-.133.066-.194.158-.211.224l-.29 1.106c-.168.646-.715 1.196-1.458 1.26a8.006 8.006 0 0 1-1.402 0c-.743-.064-1.289-.614-1.458-1.26l-.289-1.106c-.018-.066-.079-.158-.212-.224a5.738 5.738 0 0 1-.668-.386c-.123-.082-.233-.09-.299-.071l-1.103.303c-.644.176-1.392-.021-1.82-.63a8.12 8.12 0 0 1-.704-1.218c-.315-.675-.111-1.422.363-1.891l.815-.806c.05-.048.098-.147.088-.294a6.214 6.214 0 0 1 0-.772c.01-.147-.038-.246-.088-.294l-.815-.806C.635 6.045.431 5.298.746 4.623a7.92 7.92 0 0 1 .704-1.217c.428-.61 1.176-.807 1.82-.63l1.102.302c.067.019.177.011.3-.071.214-.143.437-.272.668-.386.133-.066.194-.158.211-.224l.29-1.106C6.009.645 6.556.095 7.299.03 7.53.01 7.764 0 8 0Zm-.571 1.525c-.036.003-.108.036-.137.146l-.289 1.105c-.147.561-.549.967-.998 1.189-.173.086-.34.183-.5.29-.417.278-.97.423-1.529.27l-1.103-.303c-.109-.03-.175.016-.195.045-.22.312-.412.644-.573.99-.014.031-.021.11.059.19l.815.806c.411.406.562.957.53 1.456a4.709 4.709 0 0 0 0 .582c.032.499-.119 1.05-.53 1.456l-.815.806c-.081.08-.073.159-.059.19.162.346.353.677.573.989.02.03.085.076.195.046l1.102-.303c.56-.153 1.113-.008 1.53.27.161.107.328.204.501.29.447.222.85.629.997 1.189l.289 1.105c.029.109.101.143.137.146a6.6 6.6 0 0 0 1.142 0c.036-.003.108-.036.137-.146l.289-1.105c.147-.561.549-.967.998-1.189.173-.086.34-.183.5-.29.417-.278.97-.423 1.529-.27l1.103.303c.109.029.175-.016.195-.045.22-.313.411-.644.573-.99.014-.031.021-.11-.059-.19l-.815-.806c-.411-.406-.562-.957-.53-1.456a4.709 4.709 0 0 0 0-.582c-.032-.499.119-1.05.53-1.456l.815-.806c.081-.08.073-.159.059-.19a6.464 6.464 0 0 0-.573-.989c-.02-.03-.085-.076-.195-.046l-1.102.303c-.56.153-1.113.008-1.53-.27a4.44 4.44 0 0 0-.501-.29c-.447-.222-.85-.629-.997-1.189l-.289-1.105c-.029-.11-.101-.143-.137-.146a6.6 6.6 0 0 0-1.142 0ZM11 8a3 3 0 1 1-6 0 3 3 0 0 1 6 0ZM9.5 8a1.5 1.5 0 1 0-3.001.001A1.5 1.5 0 0 0 9.5 8Z",
  rows: "M16 10.75v2.5A1.75 1.75 0 0 1 14.25 15H1.75A1.75 1.75 0 0 1 0 13.25v-2.5C0 9.784.784 9 1.75 9h12.5c.966 0 1.75.784 1.75 1.75Zm0-8v2.5A1.75 1.75 0 0 1 14.25 7H1.75A1.75 1.75 0 0 1 0 5.25v-2.5C0 1.784.784 1 1.75 1h12.5c.966 0 1.75.784 1.75 1.75Zm-1.75-.25H1.75a.25.25 0 0 0-.25.25v2.5c0 .138.112.25.25.25h12.5a.25.25 0 0 0 .25-.25v-2.5a.25.25 0 0 0-.25-.25Zm0 8H1.75a.25.25 0 0 0-.25.25v2.5c0 .138.112.25.25.25h12.5a.25.25 0 0 0 .25-.25v-2.5a.25.25 0 0 0-.25-.25Z",
  bars: "M1.75 0a.75.75 0 0 1 .75.75V2h7.75c.966 0 1.75.784 1.75 1.75v1.5q-.001.127-.02.25h1.27c.966 0 1.75.784 1.75 1.75v1.5a1.75 1.75 0 0 1-1.75 1.75H8.98q.019.123.02.25v1.5A1.75 1.75 0 0 1 7.25 14H2.5v1.25a.75.75 0 0 1-1.5 0V.75A.75.75 0 0 1 1.75 0m.75 12.5h4.75a.25.25 0 0 0 .25-.25v-1.5a.25.25 0 0 0-.25-.25H2.5zm0-3.5h10.75a.25.25 0 0 0 .25-.25v-1.5a.25.25 0 0 0-.25-.25H2.5zm0-3.5h7.75a.25.25 0 0 0 .25-.25v-1.5a.25.25 0 0 0-.25-.25H2.5z",
  cards: "M10.5 3a.75.75 0 0 1 .75.75v1h1a.75.75 0 0 1 0 1.5h-1v1a.75.75 0 0 1-1.5 0v-1h-1a.75.75 0 0 1 0-1.5h1v-1A.75.75 0 0 1 10.5 3Z M6.75 0h7.5C15.216 0 16 .784 16 1.75v7.5A1.75 1.75 0 0 1 14.25 11h-7.5A1.75 1.75 0 0 1 5 9.25v-7.5C5 .784 5.784 0 6.75 0ZM6.5 1.75v7.5c0 .138.112.25.25.25h7.5a.25.25 0 0 0 .25-.25v-7.5a.25.25 0 0 0-.25-.25h-7.5a.25.25 0 0 0-.25.25Z M1.75 5A1.75 1.75 0 0 0 0 6.75v7.5C0 15.216.784 16 1.75 16h7.5A1.75 1.75 0 0 0 11 14.25v-1.5a.75.75 0 0 0-1.5 0v1.5a.25.25 0 0 1-.25.25h-7.5a.25.25 0 0 1-.25-.25v-7.5a.25.25 0 0 1 .25-.25h1.5a.75.75 0 0 0 0-1.5h-1.5Z",
  sideBar: "M6.823 7.823a.25.25 0 0 1 0 .354l-2.396 2.396A.25.25 0 0 1 4 10.396V5.604a.25.25 0 0 1 .427-.177ZM1.75 0h12.5C15.216 0 16 .784 16 1.75v12.5A1.75 1.75 0 0 1 14.25 16H1.75A1.75 1.75 0 0 1 0 14.25V1.75C0 .784.784 0 1.75 0ZM1.5 1.75v12.5c0 .138.112.25.25.25H9.5v-13H1.75a.25.25 0 0 0-.25.25ZM11 14.5h3.25a.25.25 0 0 0 .25-.25V1.75a.25.25 0 0 0-.25-.25H11Z",
  tabs: "M0 2.75C0 1.784.784 1 1.75 1h12.5c.966 0 1.75.784 1.75 1.75v10.5A1.75 1.75 0 0 1 14.25 15H1.75A1.75 1.75 0 0 1 0 13.25ZM14.5 6h-13v7.25c0 .138.112.25.25.25h12.5a.25.25 0 0 0 .25-.25Zm-6-3.5v2h6V2.75a.25.25 0 0 0-.25-.25ZM5 2.5v2h2v-2Zm-3.25 0a.25.25 0 0 0-.25.25V4.5h2v-2Z",
  up: "M3.47 7.78a.75.75 0 0 1 0-1.06l4.25-4.25a.75.75 0 0 1 1.06 0l4.25 4.25a.751.751 0 0 1-.018 1.042.751.751 0 0 1-1.042.018L9 4.81v7.44a.75.75 0 0 1-1.5 0V4.81L4.53 7.78a.75.75 0 0 1-1.06 0Z",
  down: "M13.03 8.22a.75.75 0 0 1 0 1.06l-4.25 4.25a.75.75 0 0 1-1.06 0L3.47 9.28a.751.751 0 0 1 .018-1.042.751.751 0 0 1 1.042-.018l2.97 2.97V3.75a.75.75 0 0 1 1.5 0v7.44l2.97-2.97a.75.75 0 0 1 1.06 0Z",
  information: "M0 8a8 8 0 1 1 16 0A8 8 0 0 1 0 8Zm8-6.5a6.5 6.5 0 1 0 0 13 6.5 6.5 0 0 0 0-13ZM6.5 7.75A.75.75 0 0 1 7.25 7h1a.75.75 0 0 1 .75.75v2.75h.25a.75.75 0 0 1 0 1.5h-2a.75.75 0 0 1 0-1.5h.25v-2h-.25a.75.75 0 0 1-.75-.75ZM8 6a1 1 0 1 1 0-2 1 1 0 0 1 0 2Z",
  widget: "M2.25 1.25h4a1 1 0 0 1 1 1v4a1 1 0 0 1-1 1h-4a1 1 0 0 1-1-1v-4a1 1 0 0 1 1-1Zm.5 1.5v3h3v-3ZM9.75 1.25h4a1 1 0 0 1 1 1v4a1 1 0 0 1-1 1h-4a1 1 0 0 1-1-1v-4a1 1 0 0 1 1-1Zm.5 1.5v3h3v-3ZM2.25 8.75h4a1 1 0 0 1 1 1v4a1 1 0 0 1-1 1h-4a1 1 0 0 1-1-1v-4a1 1 0 0 1 1-1Zm.5 1.5v3h3v-3ZM11 8.75h1.5V11h2.25v1.5H12.5v2.25H11V12.5H8.75V11H11Z",
  off: "M8 0a8 8 0 1 1 0 16A8 8 0 0 1 8 0ZM3.965 13.096a6.5 6.5 0 0 0 9.131-9.131ZM1.5 8a6.474 6.474 0 0 0 1.404 4.035l9.131-9.131A6.499 6.499 0 0 0 1.5 8Z",
  expand: "M12.78 5.22a.749.749 0 0 1 0 1.06l-4.25 4.25a.749.749 0 0 1-1.06 0L3.22 6.28a.749.749 0 1 1 1.06-1.06L8 8.939l3.72-3.719a.749.749 0 0 1 1.06 0Z",
  collapse: "M3.22 10.53a.749.749 0 0 1 0-1.06l4.25-4.25a.749.749 0 0 1 1.06 0l4.25 4.25a.749.749 0 1 1-1.06 1.06L8 6.811 4.28 10.53a.749.749 0 0 1-1.06 0Z",
  pause: "M5 2h1a1 1 0 0 1 1 1v10a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V3a1 1 0 0 1 1-1Zm5 0h1a1 1 0 0 1 1 1v10a1 1 0 0 1-1 1h-1a1 1 0 0 1-1-1V3a1 1 0 0 1 1-1Z",
  before: "M9.78 12.78a.75.75 0 0 1-1.06 0L4.47 8.53a.75.75 0 0 1 0-1.06l4.25-4.25a.751.751 0 0 1 1.042.018.751.751 0 0 1 .018 1.042L6.06 8l3.72 3.72a.75.75 0 0 1 0 1.06Z",
  aside: "M6.22 3.22a.75.75 0 0 1 1.06 0l4.25 4.25a.75.75 0 0 1 0 1.06l-4.25 4.25a.751.751 0 0 1-1.042-.018.751.751 0 0 1-.018-1.042L9.94 8 6.22 4.28a.75.75 0 0 1 0-1.06Z",
  thumbUp: "M8.347.631A.75.75 0 0 1 9.123.26l.238.04a3.25 3.25 0 0 1 2.591 4.098L11.494 6h.665a3.25 3.25 0 0 1 3.118 4.167l-1.135 3.859A2.751 2.751 0 0 1 11.503 16H6.586a3.75 3.75 0 0 1-2.184-.702A1.75 1.75 0 0 1 3 16H1.75A1.75 1.75 0 0 1 0 14.25v-6.5C0 6.784.784 6 1.75 6h3.417a.25.25 0 0 0 .217-.127ZM4.75 13.649l.396.33c.404.337.914.521 1.44.521h4.917a1.25 1.25 0 0 0 1.2-.897l1.135-3.859A1.75 1.75 0 0 0 12.159 7.5H10.5a.75.75 0 0 1-.721-.956l.731-2.558a1.75 1.75 0 0 0-1.127-2.14L6.69 6.611a1.75 1.75 0 0 1-1.523.889H4.75ZM3.25 7.5h-1.5a.25.25 0 0 0-.25.25v6.5c0 .138.112.25.25.25H3a.25.25 0 0 0 .25-.25Z",
  thumbDown: "M7.653 15.369a.75.75 0 0 1-.776.371l-.238-.04a3.25 3.25 0 0 1-2.591-4.099L4.506 10h-.665A3.25 3.25 0 0 1 .723 5.833l1.135-3.859A2.75 2.75 0 0 1 4.482 0H9.43c.78.003 1.538.25 2.168.702A1.752 1.752 0 0 1 12.989 0h1.272A1.75 1.75 0 0 1 16 1.75v6.5A1.75 1.75 0 0 1 14.25 10h-3.417a.25.25 0 0 0-.217.127ZM11.25 2.351l-.396-.33a2.248 2.248 0 0 0-1.44-.521H4.496a1.25 1.25 0 0 0-1.199.897L2.162 6.256A1.75 1.75 0 0 0 3.841 8.5H5.5a.75.75 0 0 1 .721.956l-.731 2.558a1.75 1.75 0 0 0 1.127 2.14L9.31 9.389a1.75 1.75 0 0 1 1.523-.889h.417Zm1.5 6.149h1.5a.25.25 0 0 0 .25-.25v-6.5a.25.25 0 0 0-.25-.25H13a.25.25 0 0 0-.25.25Z"
};
// What stands in a button, which one that changes its words is given again.
const drawnIcon = name => name ? `<svg class="drawn" viewBox="0 0 16 16" fill="currentColor" aria-hidden="true"><path d="${BUTTON_ICONS[name]}"/></svg>` : "";
const buttonInside = spec => `${drawnIcon(spec.drawn)}${spec.icon ? `<span class="mdl">&#x${escapeText(spec.icon)};</span>` : ""}${escapeText(spec.words || "")}${drawnIcon(spec.after)}`;
// In a form a button sends it, so one that does something else there says sends: false. Quiet is words with no box, and pill is a pill that a press acts on.
function buttonPrimitive(spec) {
  const label = spec.label || (spec.words ? "" : spec.title);
  const title = (spec.title ? ` title="${escapeText(spec.title)}"` : "") + (label ? ` aria-label="${escapeText(label)}"` : "")
    + (spec.expanded === undefined ? "" : ` aria-expanded="${spec.expanded}"`) + (spec.controls ? ` aria-controls="${escapeText(spec.controls)}"` : "");
  const look = spec.quiet ? ["quiet"] : spec.pill ? ["pill", "pill-fit"] : ["std", spec.tall ? "" : "small"];
  const own = Object.entries(spec.data || {}).map(([name, value]) => ` data-${name}="${escapeText(value)}"`).join("");
  return `<button${spec.sends === false ? ` type="button"` : ""} class="${[...look, spec.main ? "accent" : "", spec.pressed ? "down" : "", spec.atRight ? "at-right" : ""].filter(Boolean).join(" ")}"${spec.id ? ` id="${escapeText(spec.id)}"` : ""}${own}${title}${spec.disabled ? " disabled" : ""}${spec.hidden ? " hidden" : ""}>`
    + buttonInside(spec) + `</button>`;
}
// The same button as an element with its press, for a table's cell.
function buttonElement(spec, press) {
  const holder = document.createElement("div");
  holder.innerHTML = buttonPrimitive(spec);
  holder.firstChild.onclick = press;
  return holder.firstChild;
}
// A row of keys with one down at a time, each found by its data.
const cassettePrimitive = spec => `<span class="cassette"${spec.id ? ` id="${escapeText(spec.id)}"` : ""}>${spec.keys.map(([value, words]) => buttonPrimitive({ words: words, pressed: value === spec.pressed, data: { [spec.data]: value } })).join("")}</span>`;
// The Pager Primitive: the two buttons that page back and on wherever there is more than one page, each with its arrow on the side it goes to.
const pagerPrimitive = (back, on) => `<span class="pager">${buttonPrimitive({ drawn: "before", words: "Newer", ...back })}${buttonPrimitive({ after: "aside", words: "Older", ...on })}</span>`;
const BUTTONS = {
  menuButton: { words: "Menu", quiet: true, expanded: false, controls: "nav" },
  buildLink: { words: "__BUILD__", quiet: true },
  person: { words: "Sign In", quiet: true },
  signOut: { words: "Sign Out", quiet: true },
  whatsNewClose: { words: "Close" },
  dashboardAdd: { drawn: "widget", title: "Add Widget" },
  lexiconDownload: { words: "Download", icon: "E896", data: { "lexicon-step": "download_lexicon" }, title: "Download the lexicon from its published source and convert it" },
  lexiconStage: { words: "Stage", icon: "E8F4", data: { "lexicon-step": "stage_lexicon" }, title: "Load the downloaded rows into Data Explorer beside its table" },
  lexiconImport: { words: "Import", icon: "E8B5", data: { "lexicon-step": "import_lexicon" }, title: "Replace the lexicon's words with the staged rows" },
  lexiconSources: { words: "Sources", icon: "E8F1", data: { sources: "lexicon" }, title: "The lexicons these words come from, listed on Sources" },
  locationsSources: { words: "Sources", icon: "E8F1", atRight: true, data: { sources: "locations" }, title: "GeoNames, where these locations come from, listed on Sources" },
  exclusionsAdd: { words: "Exclude", icon: "E711", main: true, tall: true },
  exclusionsEvery: { words: "Exclude every proposed", icon: "E711", tall: true, title: "Put every proposed word on the list, each with its reason" },
  dictionaryAdd: { words: "Add", icon: "E710", main: true },
  addUserOpen: { words: "Add a Person", atRight: true, title: "Give someone new a sign-in to eve" },
  addUserRun: { words: "▶ Add", main: true },
  purgeRun: { words: "Purge", icon: "E74D", main: true, tall: true },
  packingSave: { words: "Save", icon: "E74E", main: true, tall: true },
  tryRun: { words: "Try", drawn: "tryIt", main: true },
  addInstruction: { words: "Add", icon: "E710", main: true },
  benchmarkDownload: { words: "Download", icon: "E896", data: { step: "download_benchmark" }, disabled: true },
  benchmarkImport: { words: "Import", icon: "E8B5", data: { step: "import_benchmark" }, disabled: true },
  benchmarkStage: { words: "Stage", icon: "E8F4", data: { step: "stage_benchmark" }, disabled: true },
  benchmarkSources: { words: "Sources", icon: "E8F1", atRight: true, data: { sources: "benchmark" }, title: "Every benchmark set and its state, listed on Sources" },
  questionSetsNew: { words: "New version", icon: "E8B1", title: "Deal the questions into ten new sets with a fresh shuffle, saved as the next version; earlier versions and the evaluations drawn from them stay as they are" },
  evaluationsNew: { words: "＋ New", title: "Write a new evaluation, starting from the one chosen or from a Smoke Test" },
  graphGo: { words: "Go", tall: true },
  graphCollapse: { drawn: "aside", title: "Collapse the filters", expanded: true, controls: "graphSideContent" },
  photosMore: { words: "More", hidden: true, title: "Show the next pictures from Hearth" },
  photoChoose: { words: "Choose File", title: "Choose the photo to add" },
  photoAdd: { words: "＋ Add", main: true },
  popupClose: { drawn: "cancel", title: "Close" },
  storageAddPhoto: { words: "＋ Photo", title: "Add a photo to memory" },
  hearthSwitch: { main: true, tall: true, disabled: true },
  queueAdd: { words: "Add", icon: "E710" },
  spikeTry: { words: "Try", icon: "E768", main: true },
  spikeBack: { words: "Back to the Transcript", sends: false, hidden: true },
  cacheCheck: { words: "✓ Check", main: true },
  decisionClose: { drawn: "cancel", disabled: true, title: "Collapse the decision" },
  logsCopy: { words: "Copy", drawn: "copy" },
  logsCopyErrors: { words: "Copy Errors", drawn: "copy", title: "Copy every error in the range, with the Type and search on screen" },
  logDetailCopy: { drawn: "copy", disabled: true, title: "Copy everything shown here" },
  logDetailClose: { drawn: "cancel", disabled: true, title: "Clear the detail" },
  triageRun: { words: "▶ Run", main: true },
  copy: { words: "Copy", drawn: "copy" },
  costSources: { words: "Sources", icon: "E8F1", data: { sources: "cost" }, title: "The vendors' cost exports this page reads, listed on Sources" }
};
// The Menu Line Primitive: what stands in every line of the side bar, its icon, which moves the line unless it stands still, its words, and which way it opens where it does.
const menuLinePrimitive = spec => `<span class="nav-icon"${spec.still ? "" : ` draggable="true" title="Drag to move"`}>${drawnIcon(spec.icon)}</span><span class="nav-words">${escapeText(spec.words)}</span>`
  + (spec.open === undefined ? "" : `<span class="chevron">${spec.open ? "&#xE70E;" : "&#xE70D;"}</span>`);
// The Tabs Primitive: a row of tabs, each the page's name for it, its words and its icon from the buttons' own set; the first is open until another is.
const tabsInside = (tabs, open = 0) => tabs.map(([tab, words, icon], index) => `<button${index === open ? ` class="current"` : ""} data-tab="${escapeText(tab)}">${drawnIcon(icon)}${escapeText(words)}</button>`).join("");
const tabsPrimitive = spec => `<div class="tabs"${spec.id ? ` id="${escapeText(spec.id)}"` : ""}>${tabsInside(spec.tabs, spec.open)}</div>`;
// Every row of tabs; Documentation's and Diagrams' are filled from what they list as their page opens.
const TABS = {
  metadataTabs: [["words", "Words", "letters"], ["locations", "Locations", "location"], ["names", "Names", "person"], ["exclusions", "Exclusions", "off"], ["dictionary", "Dictionary", "book"]],
  promptTabs: [["Tin", "Tin", "bolt"], ["Bronze", "Bronze", "speech"], ["Silver", "Silver", "note"], ["Gold", "Gold", "grade"]],
  benchmarkTabs: [["sets", "Benchmarks", "flask"], ["questions", "Questions", "question"], ["questionSets", "Question Sets", "stack"]],
  evaluationTabs: [["list", "Evaluations", "tasks"], ["run", "Run", "graph"], ["prompts", "Prompts", "speech"]],
  memoryTabs: [["statistics", "Statistics", "road"], ["recall", "Prompt-Response", "search"], ["chunks", "Chunk Creation", "note"], ["nodes", "Node Creation", "nodes"], ["butterflies", "Butterflies", "thumbDown"], ["raw", "Raw", "file"], ["cache", "Cache", "database"]],
  documentsTabs: [["directories", "Directories", "folder"], ["rules", "Rules", "law"]],
  activityTabs: [["runs", "Activity", "pulse"], ["prompts", "Prompts", "speech"]],
  documentationTabs: [],
  interfaceTabs: [["spacing", "Spacing", "arrows"], ["pill", "Pill", "tag"], ["gap", "Gap", "columns"], ["filter", "Filter", "filter"], ["menu", "Menu", "expand"], ["button", "Button", "press"], ["tabs", "Tabs", "tabs"], ["sideBar", "Side Bar", "sideBar"], ["photo", "Photo", "picture"], ["chart", "Chart", "bars"], ["idle", "Idle", "pause"], ["popup", "Popup", "cards"], ["box", "Box", "box"], ["font", "Fonts", "letters"], ["colour", "Colours", "brush"]],
  diagramTabs: [],
  costTabs: [["spend", "Spend", "card"], ["prices", "Prices", "tag"], ["storage", "Storage", "database"]]
};
const CASSETTES = {
  queueStates: { data: "state", pressed: "active", keys: [["active", "Active"], ["todo", "To Do"], ["pending", "Pending"], ["blockers", "Blockers"], ["done", "Done"]] },
  logsViews: { data: "view", pressed: "all", keys: [["all", "All"], ["deploy", "Deploy"], ["test", "Tests"], ["update", "Updates"], ["errors", "Errors"]] },
  spacingSteps: { data: "step", keys: [["-1", "Tight"], ["0", "Normal"], ["1", "Roomy"]] },
  cornerSteps: { data: "step", keys: [["-1", "Square"], ["0", "Soft"], ["1", "Round"]] },
  outlineSteps: { data: "step", keys: [["-1", "Thin"], ["0", "Fine"], ["1", "Bold"]] },
  colourSteps: { data: "colours", keys: [["dark", "Dark"], ["light", "Light"]] }
};
document.querySelectorAll("[data-tabs]").forEach(slot => { slot.outerHTML = tabsPrimitive({ id: slot.dataset.tabs, tabs: TABS[slot.dataset.tabs] }); });
document.querySelectorAll("[data-button]").forEach(slot => { slot.outerHTML = buttonPrimitive({ id: slot.dataset.button, ...BUTTONS[slot.dataset.button] }); });
document.querySelectorAll("[data-information-place]").forEach(slot => { slot.outerHTML = informationButton(slot.dataset.informationPlace); });
Object.keys(TAB_INFORMATION).forEach(barId => placeTabInformation(barId, ($(barId).querySelector(".current") || { dataset: {} }).dataset.tab));
document.querySelectorAll("[data-cassette]").forEach(slot => { slot.outerHTML = cassettePrimitive({ id: slot.dataset.cassette, ...CASSETTES[slot.dataset.cassette] }); });
document.querySelectorAll("[data-pager]").forEach(slot => {
  const { pager, back = "Newer", on = "Older" } = slot.dataset;
  slot.outerHTML = pagerPrimitive({ words: back, id: pager + back }, { words: on, id: pager + on });
});

function showSliderValue(slider, words) { slider.parentNode.querySelector(".slider-value").textContent = words; }
// The Refresh Primitive: every button that reads a page again, one arrow, one word and one size, the last of its bar's left-hand buttons.
const refreshButton = (id, what) => buttonPrimitive({ words: "Refresh", icon: "E72C", id: id, data: { again: "" }, title: `Read ${what} again` });
document.querySelectorAll("[data-refresh]").forEach(slot => { slot.outerHTML = refreshButton(slot.dataset.refresh, slot.dataset.what); });
const SLIDERS = {
  magnification: { label: "Zoom", least: -2, most: 2, step: 1, value: 0, width: 96, shown: "100%" }
};
document.querySelectorAll("[data-slider]").forEach(slot => { slot.outerHTML = sliderPrimitive(Object.assign({ id: slot.dataset.slider }, SLIDERS[slot.dataset.slider])); });

const FILTERS = {
  dashboardColumns: { label: "Columns", kind: "choose", choices: [["", "Auto"], "2", "3", "4", "5", "6"], title: "How many columns the widgets fall into; Auto goes by the page's width, and each count keeps its own layout" },
  queueSort: { label: "Sort", kind: "choose", choices: [["", "Position"], ["priority", "Priority"], ["due", "Due Date"], ["changed", "Last Changed"]] },
  queueTimeFilter: { label: "Time", kind: "choose", choices: [["", "all"], ["1", "today"], ["7", "last 7 days"], ["30", "last 30 days"]] },
  queueApprovedFilter: { label: "Approved", kind: "check", three: true, checked: "partial", titles: { yes: "Only what is approved", no: "Only what is not approved", partial: "Approved or not" } },
  lexiconChoice: { label: "Lexicon", kind: "choose" },
  questionsFlavor: { label: "Flavor", kind: "choose" },
  range: { label: "Range", kind: "choose", value: "MonthToDate", choices: [["MonthToDate", "Month-to-Date (MTD)"], ["Last30Days", "Last 30 Days"], ["Last7Days", "Last 7 Days"], ["Last2Days", "Last 2 Days"]] }
};
const SEARCHES = {
  queueSearch: { placeholder: "Search your queue", title: "Every item holding what you typed, in its title, its description, its comment, where it stands, its subject or its id" },
  wordsSearch: { placeholder: "Search words", title: "Every word holding what you typed, in the lexicons chosen" },
  questionsSearch: { placeholder: "Search questions" },
  rawSearch: { placeholder: "Search words, \"words together\" or a day", title: "Finds every transcript that holds all the words typed, in any order, a few words in quotation marks as they stand, and a day such as December 22" },
  documentationSearch: { placeholder: "Search this page", title: "What this page says that holds what you typed" },
  graphSearch: { placeholder: "Search a word, or +word exactly", title: "A word finds every name that holds it. A + before it, such as +work, finds that word alone." },
  photosSearch: { placeholder: "Search who, where or what is going on", title: "Who, where or what is going on, in plain words" }
};
document.querySelectorAll("[data-search]").forEach(slot => { slot.outerHTML = searchPrimitive({ id: slot.dataset.search, ...SEARCHES[slot.dataset.search] }); });
const CHECKBOXES = {
  questionsUncontested: { label: "Uncontested", checked: true, atRight: true, title: "Show the questions in play" },
  questionsContested: { label: "Contested", checked: true, title: "Show the contested questions" }
};
document.querySelectorAll("[data-checkbox]").forEach(slot => { slot.outerHTML = checkboxPrimitive(Object.assign({ id: slot.dataset.checkbox }, CHECKBOXES[slot.dataset.checkbox])); });
const SWITCHES = {
  logsAuto: { label: "Auto Refresh", on: true }
};
document.querySelectorAll("[data-switch]").forEach(slot => { slot.outerHTML = switchPrimitive(Object.assign({ id: slot.dataset.switch }, SWITCHES[slot.dataset.switch])); });
const MENUS = {
  newInstructionFor: { aria: "Who it is for", title: "Who it is for" },
  questionSetsFlavor: { label: "Sets of" },
  questionSetsVersion: { label: "Version", title: "Each version is its own shuffle; an evaluation keeps the questions it drew, and scores are compared within one version" }
};
document.querySelectorAll("[data-menu]").forEach(slot => { slot.outerHTML = menuPrimitive({ id: slot.dataset.menu, ...MENUS[slot.dataset.menu] }); });
document.querySelectorAll("[data-filter]").forEach(slot => { slot.outerHTML = filterPrimitive(Object.assign({ id: slot.dataset.filter }, FILTERS[slot.dataset.filter])); });
settleCheckboxes(document);

window.addEventListener("hashchange", () => { if (token()) openPage(); });
$("menuButton").onclick = () => showMenu(!$("signedIn").classList.contains("menu-open"));
// The page already open, pressed again, changes no address, so the press itself closes the menu; one that only expands or collapses a box leaves it.
$("nav").addEventListener("click", event => { if (event.target.closest("a") && !event.defaultPrevented) showMenu(false); });

$("person").onclick = () => { if (token()) $("personMenu").hidden = !$("personMenu").hidden; else signIn(); };
$("signOut").onclick = signOut;
function keepSlider(id, apply) {
  $(id).oninput = () => { const step = apply($(id).value); try { localStorage.setItem("eve." + id, step); } catch (error) { /* the setting lasts the visit */ } };
  try { apply(localStorage.getItem("eve." + id) || "0"); } catch (error) { apply("0"); }
}
keepSlider("magnification", applyMagnification);
// Outline was drawn at .5px before it was a setting, so a browser that never picked one keeps Thin.
Object.entries({ spacing: "0", corner: "0", outline: "-1" }).forEach(([name, first]) => {
  document.querySelectorAll(`#${name}Steps button`).forEach(button => button.onclick = () => { const step = applyStepSetting(name, button.dataset.step); try { localStorage.setItem("eve." + name, step); } catch (error) { /* the setting lasts the visit */ } });
  try { applyStepSetting(name, localStorage.getItem("eve." + name) || first); } catch (error) { applyStepSetting(name, first); }
});
document.querySelectorAll("#colourSteps button").forEach(button => button.onclick = () => {
  const kept = applyColours(button.dataset.colours);
  try { localStorage.setItem("eve.colours", kept); } catch (error) { /* the setting lasts the visit */ }
  if (location.hash.startsWith("#interface/colour")) openInterfaceTab("colour");
  else if (token()) openPage();
});
try { applyColours(localStorage.getItem("eve.colours")); } catch (error) { applyColours("dark"); }
// Charts draw on canvases, which do not follow a style, so the page is drawn again once the Zoom slider is let go.
$("magnification").onchange = () => { if (token()) openPage(); };
$("costRefresh").onclick = refreshCost;
$("range").onchange = loadCost;
$("logsRefresh").onclick = refreshLogs;
document.querySelectorAll("#logsViews button").forEach(button => button.onclick = () => setLogsView(button.dataset.view));
$("dashboardRefresh").onclick = () => loadDashboard();
$("dashboardColumns").onchange = event => { if (dashboard) dashboard.chooseColumns(event.target.value); };
$("dashboardAdd").onclick = () => { $("widgetPicker").hidden = !$("widgetPicker").hidden; if (!$("widgetPicker").hidden) drawWidgetPicker(); };
// Every popover, each with the button that opens it, closes on Escape, on a press outside both and on a page change, so none stays open on its own;
// the press is read on pointerdown, before the click that may open another, such as a row opening its Sources.
const POPOVERS = [["personMenu", "person"], ["correctedMenu", null], ["whatsNewPopover", "buildLink"], ["widgetPicker", "dashboardAdd"]];
const closePopovers = keep => POPOVERS.forEach(([id, opener]) => { if (!keep || !keep(id, opener)) $(id).hidden = true; });
document.addEventListener("pointerdown", event => closePopovers((id, opener) => $(id).contains(event.target) || (opener && $(opener).contains(event.target))));
document.addEventListener("keydown", event => { if (event.key === "Escape") closePopovers(); });
window.addEventListener("hashchange", () => { closePopovers(); $("popup").close(); });
$("popupClose").onclick = () => $("popup").close();
// A press on the dim page around what is shown is outside it; a drag that began inside, such as the circle's slider, is not.
$("popup").addEventListener("pointerdown", event => { if (event.target === $("popup")) $("popup").close(); });
// It says it closed a moment after it did, so one opened again by then keeps what it was given.
$("popup").addEventListener("close", () => { if (!$("popup").open) ["popupKeys", "popupInside", "popupFoot"].forEach(part => { $(part).innerHTML = ""; }); });
$("logsCopy").onclick = () => copyLogs(false);
$("diagramRefresh").onclick = () => loadDiagram();
$("rulesRefresh").onclick = () => loadRules();
$("activityRefresh").onclick = () => loadActivity();
$("hearthRefresh").onclick = () => loadHearth();
$("hearthSwitch").onclick = switchHearth;
$("photosRefresh").onclick = () => loadPhotos();
$("photosSearch").onchange = () => loadPhotos();
$("photoAdd").onclick = addPhoto;
$("photoChoose").onclick = () => $("photoFile").click();
$("photoFile").onchange = sayPhotoChosen;
sayPhotoChosen();
$("storageAddPhoto").onclick = () => { location.hash = "#photos"; };
$("decisionsRefresh").onclick = () => loadDecisions();
$("journalRefresh").onclick = () => loadJournal();
$("decisionClose").onclick = () => showDecision(null);
$("documentationSearch").onchange = () => drawDocumentation();
$("logsCopyErrors").onclick = () => copyLogs(true);
$("logsNewer").onclick = () => { if (logsCursors.length) { logsCursors.pop(); loadLogs(); } };
$("logsOlder").onclick = () => { if (logsMore && logsOldest) { logsCursors.push(logsOldest); loadLogs(); } };
$("logsAuto").onclick = () => { if (switchOn($("logsAuto"))) loadLogs(); };
$("logDetailClose").onclick = () => showLogDetail(null);
$("rawRefresh").onclick = () => loadRaw();
$("butterfliesRefresh").onclick = () => loadButterflies();
$("spikeRefresh").onclick = () => operationalTab === "statistics" ? loadStatistics(true) : loadSpike();
$("spikeSaying").onsubmit = event => { event.preventDefault(); trySpike(); };
$("spikeBack").onclick = () => loadSpike();
["statisticsView", "spikeView"].forEach(id => { $(id).addEventListener("wheel", wheelAlong, { passive: false }); letDrag($(id)); });
function showFlow(drawing) {
  spikeFlow = drawing;
  drawFlow(spikeTurn, $("spikeView"), spikeFlow);
  const same = flowOpened && $("spikeView").querySelector(`[data-box=${flowOpened}]`);
  $("spikeView").scrollLeft = same ? same.offsetLeft - 16 : 0;
  flowOpened = null;
}
// A box of Statistics opens the tab that has it in detail, at that box.
let flowOpened = null;
function openFlowBox(event) {
  const box = event.target.closest(".flow[data-flow=all] .flow-box");
  if (!box || event.target.closest("[data-information]") || (event.type === "keydown" && event.key !== "Enter")) return;
  flowOpened = box.dataset.box;
  location.hash = "#memory/" + (flowOpened.endsWith("Chunk") ? "chunks" : flowOpened.endsWith("Node") ? "nodes" : "recall");
}
$("statisticsView").addEventListener("click", openFlowBox);
$("statisticsView").addEventListener("keydown", openFlowBox);
const spikeGo = to => { spikeFound = ""; spikeNewest = false; spikePage = to; loadSpike(); };
$("spikeNewer").onclick = () => { if (spikePage > 0) spikeGo(spikePage - 1); };
$("spikeOlder").onclick = () => { if (spikeMore) spikeGo(spikePage + 1); };
$("rawNewer").onclick = () => { if (rawPage > 0) { rawPage--; loadRaw(); } };
$("rawOlder").onclick = () => { if (rawMore) { rawPage++; loadRaw(); } };
$("rawSearch").onchange = () => { rawPage = 0; loadRaw(); };
$("rawList").onclick = event => { const row = event.target.closest("[data-raw]"); if (row && !String(getSelection())) openRaw(Number(row.dataset.raw)); };
$("rawList").onkeydown = event => { if (event.key === "Enter" && event.target.matches("[data-raw]")) openRaw(Number(event.target.dataset.raw)); };
$("graphGo").onclick = loadGraph;
$("graphSearch").onkeydown = event => { if (event.key === "Enter") loadGraph(); };
// Words wait for Go or Enter, since each search draws the whole graph again; one emptied after a search brings the whole graph back at once.
$("graphSearch").onchange = event => { if (graphSearched && !event.target.value.trim()) loadGraph(); };
$("graphCollapse").onclick = $("graphSideName").onclick = () => {
  const collapsed = !$("opGraph").classList.contains("collapsed");
  showGraphSearch(!collapsed);
  try { localStorage.setItem("maas.graph.collapsed", String(collapsed)); } catch (error) { /* the choice lasts the visit */ }
};
$("cacheNewer").onclick = () => { if (cachePage > 0) { cachePage--; loadCache(); } };
$("cacheOlder").onclick = () => { if (cacheMore) { cachePage++; loadCache(); } };
$("cacheCheck").onclick = checkCache;
$("triageRun").onclick = triageErrors;
$("addUserRun").onclick = addUser;
$("addUserOpen").onclick = () => { $("addUserBox").hidden = !$("addUserBox").hidden; };
$("cacheCheckText").onkeydown = event => { if (event.key === "Enter") checkCache(); };
$("evaluationsRefresh").onclick = loadEvaluations;
wireTabs("benchmarkTabs", openBenchmarkTab);
wireTabs("evaluationTabs", tab => { location.hash = "#evaluations/" + tab; });
wireTabs("activityTabs", tab => { location.hash = "#activity/" + tab; });
$("evaluationsNew").onclick = () => newEvaluation();
$("purgeRun").onclick = runPurge;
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
wireNavMoves();
// The address takes the tab's name without the page being read again, so what is typed in a prompt stays.
wireTabs("promptTabs", tab => { openPromptTab(tab); history.pushState(null, "", "#prompts/" + tab); });
openPromptTab("Bronze");
$("addInstruction").onclick = () => { const text = $("newInstruction").value.trim(); if (!text) return; $("newInstruction").value = ""; saveInstruction({ text: text, for: $("newInstructionFor").value }); };
$("newInstruction").onkeydown = event => { if (event.key === "Enter") $("addInstruction").click(); };
$("packingSave").onclick = saveEnrichSettings;
wireTabs("metadataTabs", openMetadataTab);
wireTabs("interfaceTabs", tab => { location.hash = "#interface/" + tab; });
wireTabs("memoryTabs", tab => { location.hash = "#memory/" + tab; });
wireTabs("documentsTabs", tab => { location.hash = "#documents/" + tab; });
$("lexiconChoice").innerHTML = menuChoices({ choices: LEXICONS });
document.querySelectorAll("[data-lexicon-step]").forEach(button => button.onclick = () => runLexiconStep(button.dataset.lexiconStep));
$("wordsPrevious").onclick = () => { if (wordsPage > 0) { wordsPage--; loadWords(); } };
$("wordsNext").onclick = () => { if (wordsPage + 1 < wordsPages) { wordsPage++; loadWords(); } };
$("wordsSearch").onchange = () => { wordsPage = 0; loadWords(); };
$("exclusionsAdd").onclick = () => { const word = $("exclusionsWord").value.trim(), reason = $("exclusionsReason").value.trim(); $("exclusionsWord").value = ""; $("exclusionsReason").value = ""; setExclusions(word ? [word] : [], true, reason); };
$("dictionaryAdd").onclick = () => { const word = $("dictionaryWord").value.trim(); $("dictionaryWord").value = ""; setDictionary(word, true); };
$("dictionaryWord").onkeydown = event => { if (event.key === "Enter") $("dictionaryAdd").click(); };
$("exclusionsEvery").onclick = async () => {
  const proposed = exclusionsShown.proposed;
  for (const reason of [...new Set(proposed.map(word => word.because || ""))]) await setExclusions(proposed.filter(word => (word.because || "") === reason).map(word => word.word), true, reason);
};
$("buildLink").onclick = () => { drawQueueWidget($("whatsNewList"), whatsNewWidget); $("whatsNewPopover").hidden = false; };
document.addEventListener("click", event => { const pressed = event.target.closest && event.target.closest("[data-information]"); if (pressed) openInformation(pressed.dataset.information, pressed.dataset.took); });
// The drawing's frame is sealed, so Escape pressed inside it is told by message.
window.addEventListener("message", event => { const frame = $("informationDiagram"); if (frame && event.source === frame.contentWindow && event.data && event.data.diagramEscape) $("popup").close(); });
$("tryRun").onclick = () => runTry();
$("whatsNewClose").onclick = () => { $("whatsNewPopover").hidden = true; };
wireTabs("costTabs", openCostTab);
$("queueSearch").onchange = showQueueFiltered;
$("queueTimeFilter").onchange = showQueueFiltered;
document.querySelectorAll("#queueStates button").forEach(button => button.onclick = () => setQueueState(button.dataset.state));
$("queueApprovedFilter").onchange = showQueueFiltered;
$("queueSort").onchange = showQueueFiltered;
$("queueSplitter").onmousedown = dragQueueSplitter;
$("queueAdd").onclick = () => addQueueItem();
$("queueRefresh").onclick = () => loadQueue();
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
