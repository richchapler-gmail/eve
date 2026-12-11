using System;
using System.Security;

namespace maas.Deploy;

// The web interface, version zero: one page the gateway serves itself under the prefix alone, so it shares an origin with the gateway's sign-in
// and Eve MCP and needs no host, no CORS and no new resource. It signs in through the gateway's own OAuth, as Claude's connector does, and
// reads eve through her MCP tools alone, get_cost first. eve-documentation/DECISIONS.md#decision-a-web-interface-reads-eve-through-mcp-alone
public static class WebInterface
{
    public static string ApiName(DeployContext context) => $"{context.PermanentPrefix}-web-interface";

    // The path is a property of the one API, not its name, so moving it changes that API in place; a second API with the same display name is refused.
    public static string Path(DeployContext context) => context.PermanentPrefix;

    // Where the page is served and where the sign-in returns to; the gateway's authorize step lets this address through beside Claude's.
    public static string Url(DeployContext context) => $"{DeployAzureApiManagement.GatewayUrl(context)}/{Path(context)}/";

    // The page as the gateway returns it: the HTML with the deployment's addresses written in, escaped for the policy's XML. A policy reads
    // "{{" as a named value and "@(" as an expression, so the page holds neither.
    // The build that deployed the page, shown in its header; left out of the step's lineage, so a new build alone does not redeploy the gateway.
    public static string PagePolicy(DeployContext context, string build = "")
        => "<policies><inbound><base /><return-response><set-status code=\"200\" reason=\"OK\" />"
            + "<set-header name=\"Content-Type\" exists-action=\"override\"><value>text/html; charset=utf-8</value></set-header>"
            + "<set-header name=\"Cache-Control\" exists-action=\"override\"><value>no-store</value></set-header>"
            + "<set-body>" + SecurityElement.Escape(Page(EveOAuth.Issuer(context), DeployApiManagementMcpServer.Endpoint(context), Url(context), build)) + "</set-body>"
            + "</return-response></inbound><backend><base /></backend><outbound><base /></outbound><on-error><base /></on-error></policies>";

    public static string Page(string oauth, string mcp, string home, string build = "")
    {
        string page = Template.Replace("__OAUTH__", oauth, StringComparison.Ordinal)
            .Replace("__MCP__", mcp, StringComparison.Ordinal)
            .Replace("__HOME__", home, StringComparison.Ordinal)
            .Replace("__BUILD__", build.Length == 0 ? "" : "Build: " + build, StringComparison.Ordinal);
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
<title>MaaS</title>
<style>
  body { margin: 0; font-family: "Segoe UI", system-ui, sans-serif; background: #0f1b2d; color: #e8eef6; }
  header { display: flex; align-items: center; justify-content: space-between; padding: 16px 24px; border-bottom: 1px solid #23344d; }
  header h1 { margin: 0; font-family: "Segoe Script", "Segoe UI", cursive; font-weight: 400; font-size: 26px; }
  main { padding: 24px; }
  .shell { display: grid; grid-template-columns: 180px 1fr; gap: 24px; max-width: 1300px; margin: 0 auto; }
  nav .group { font-size: 12px; color: #9fb3cc; text-transform: uppercase; letter-spacing: .04em; margin: 14px 0 6px; }
  nav .group:first-child { margin-top: 0; }
  nav a { display: block; color: #e8eef6; text-decoration: none; padding: 7px 10px; border-radius: 6px; font-size: 14px; }
  nav a:hover { background: #162741; }
  nav a.current { background: #23446e; }
  .page[hidden] { display: none; }
  button { background: #2f6fb3; color: #fff; border: 0; border-radius: 6px; padding: 8px 14px; font-size: 14px; cursor: pointer; }
  button.quiet { background: transparent; border: 1px solid #3a5272; }
  button.link { background: transparent; border: 0; padding: 0; font-size: 12px; color: #c8d6e8; }
  button.link:hover { text-decoration: underline; }
  .corner { display: flex; gap: 14px; align-items: center; font-size: 12px; color: #9fb3cc; }
  .cards { display: grid; grid-template-columns: repeat(auto-fit, minmax(220px, 1fr)); gap: 12px; margin-bottom: 20px; }
  .card { background: #162741; border: 1px solid #23344d; border-radius: 8px; padding: 14px 16px; }
  .card .label { font-size: 12px; color: #9fb3cc; text-transform: uppercase; letter-spacing: .04em; }
  .card .value { font-size: 26px; font-weight: 600; margin-top: 4px; }
  .card .split { font-size: 13px; color: #b8c8dc; margin-top: 4px; }
  .panel { background: #fff; color: #1b2738; border-radius: 8px; padding: 16px; }
  .chart-legend { display: flex; justify-content: center; margin-top: 6px; }
  .chart-legend > div { display: inline-flex; gap: 14px; font-size: 11px; color: #1b2738; border: 1px solid #d5dce5; border-radius: 6px; padding: 4px 10px; }
  .chart-legend .swatch { display: inline-block; width: 8px; height: 8px; border-radius: 2px; margin-right: 5px; }
  #status { color: #9fb3cc; font-size: 13px; margin: 8px 0 16px; }
  #notes { font-size: 13px; color: #9fb3cc; }
  .toolbar { display: flex; gap: 8px; align-items: center; margin-bottom: 16px; }
  select { background: #162741; color: #e8eef6; border: 1px solid #3a5272; border-radius: 6px; padding: 6px; }
</style>
</head>
<body>
<header><h1>MaaS</h1><div class="corner"><span class="build">__BUILD__</span><button id="signIn" class="link" hidden>Sign In</button><button id="signOut" class="link" hidden>Sign Out</button></div></header>
<main>
  <div id="signedOut" hidden>
    <p>Sign in with your Microsoft Entra account, from the upper right.</p>
  </div>
  <div id="signedIn" class="shell" hidden>
    <nav id="nav"></nav>
    <section id="page-cost" class="page" hidden>
    <div class="toolbar">
      <strong>Cost</strong>
      <select id="days"><option value="7">7 days</option><option value="14">14 days</option><option value="30" selected>30 days</option></select>
      <button id="refresh" class="quiet">Refresh</button>
    </div>
    <div id="status"></div>
    <div class="cards" id="cards"></div>
    <div class="panel">
      <div id="chart"></div>
    </div>
    <ul id="notes"></ul>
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
  sessionStorage.setItem("token", answer.access_token);
  sessionStorage.removeItem("verifier");
  sessionStorage.removeItem("state");
  history.replaceState(null, "", HOME);
}

function signOut() {
  sessionStorage.clear();
  session = null;
  show();
}

// One JSON-RPC message to Eve MCP; its answer may come as JSON or as a server-sent event, and either is read.
async function rpc(method, params, id) {
  const headers = { "Content-Type": "application/json", "Accept": "application/json, text/event-stream", "Authorization": "Bearer " + sessionStorage.getItem("token") };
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
  if (answer.error) throw new Error(answer.error.message || JSON.stringify(answer.error));
  return answer.result;
}

async function callTool(name, args) {
  if (!session) {
    await rpc("initialize", { protocolVersion: "2025-06-18", capabilities: {}, clientInfo: { name: "maas-web-interface", version: "0" } }, 1);
    await rpc("notifications/initialized", {}, null);
  }
  const result = await rpc("tools/call", { name: name, arguments: args }, Date.now());
  const text = (result.content || []).filter(part => part.type === "text").map(part => part.text).join("");
  if (result.isError) throw new Error(text || name + " failed.");
  let value = JSON.parse(text);
  if (value && value.output !== undefined) value = value.output;
  if (typeof value === "string") value = JSON.parse(value);
  return value;
}

function card(label, figures) {
  return `<div class="card"><div class="label">${label}</div><div class="value">${money(figures.total)}</div><div class="split">Anthropic ${money(figures.claude)} · Azure ${money(figures.azure)}</div></div>`;
}

// The web interface's one chart: bars of stacked series over categories, each segment parted from the next by a white gap and labelled
// with its value where it fits, the total above each bar, and a small outlined legend centred below; every chart on the web draws through it.
const VENDOR = { anthropic: "#EB6834", azure: "#2A78D6", notBilled: "#C9D2DE" };

function stackedBarChart(element, categories, series, format) {
  const width = 1040, height = 280, top = 22, bottom = 34, left = 52, gap = 2;
  const totals = categories.map((_, index) => series.reduce((total, line) => total + (line.values[index] || 0), 0));
  const tallest = Math.max(1, ...totals);
  const step = (width - left) / categories.length;
  const bar = Math.max(4, step * 0.6);
  const scale = value => (height - top - bottom) * value / tallest;
  const labelEvery = Math.ceil(28 / step);
  let svg = `<svg viewBox="0 0 ${width} ${height}" width="100%" role="img">`;
  for (let tick = 0; tick <= 4; tick++) {
    const value = tallest * tick / 4, y = height - bottom - scale(value);
    svg += `<line x1="${left}" x2="${width}" y1="${y}" y2="${y}" stroke="#e6eaef"/><text x="${left - 6}" y="${y + 4}" font-size="10" text-anchor="end" fill="#5b6b80">${format(value)}</text>`;
  }
  categories.forEach((category, index) => {
    const x = left + index * step + (step - bar) / 2;
    let y = height - bottom;
    series.forEach(line => {
      const value = line.values[index];
      if (!value) return;
      const h = Math.max(1, scale(value) - gap);
      y -= h;
      svg += `<rect x="${x}" y="${y}" width="${bar}" height="${h}" fill="${line.color}" rx="1"><title>${category} ${line.name}: ${format(value)}</title></rect>`;
      if (h >= 14 && bar >= 30) svg += `<text x="${x + bar / 2}" y="${y + h / 2 + 4}" font-size="10" text-anchor="middle" fill="#fff">${format(value)}</text>`;
      y -= gap;
    });
    if (totals[index] > 0 && bar >= 22) svg += `<text x="${x + bar / 2}" y="${y - 4}" font-size="10" text-anchor="middle" fill="#1b2738">${format(totals[index])}</text>`;
    if (index % labelEvery === 0) svg += `<text x="${x + bar / 2}" y="${height - bottom + 16}" font-size="10" text-anchor="middle" fill="#5b6b80">${category}</text>`;
  });
  const legend = series.map(line => `<span><span class="swatch" style="background:${line.color}"></span>${line.name}</span>`).join("");
  element.innerHTML = svg + `</svg><div class="chart-legend"><div>${legend}</div></div>`;
}

function drawChart(days) {
  stackedBarChart($("chart"), days.map(day => day.date.slice(5)), [
    { name: "Anthropic", color: VENDOR.anthropic, values: days.map(day => day.claude) },
    { name: "Azure", color: VENDOR.azure, values: days.map(day => day.azure) }
  ], value => "$" + value.toFixed(2));
}

async function loadCost() {
  $("status").textContent = "Reading get_cost";
  try {
    const cost = await callTool("get_cost", { days: Number($("days").value) });
    $("cards").innerHTML = card("Month to date", cost.monthToDate) + card("Projected month", cost.projectedMonth)
      + card("Last " + cost.days.length + " days", { claude: sum(cost.days, "claude"), azure: sum(cost.days, "azure"), total: sum(cost.days, "total") });
    drawChart(cost.days);
    $("notes").innerHTML = (cost.notes || []).map(note => `<li>${note.replace(/</g, "&lt;")}</li>`).join("");
    $("status").textContent = "Read " + new Date().toLocaleTimeString();
  } catch (error) {
    $("status").textContent = "get_cost failed: " + error.message;
  }
}

function sum(days, field) {
  return days.some(day => day[field] === null) ? null : days.reduce((total, day) => total + day[field], 0);
}

// The side bar's groups, in the order the work happens, as the desktop's are; a group shows only once one of its pages is on the web.
const GROUPS = ["Prepare", "Test", "Manage"];
const PAGES = [
  { group: "Manage", name: "Cost", id: "cost", load: loadCost }
];

function drawNav(current) {
  $("nav").innerHTML = GROUPS.filter(group => PAGES.some(page => page.group === group)).map(group =>
    `<div class="group">${group}</div>` + PAGES.filter(page => page.group === group).map(page =>
      `<a href="#${page.id}" class="${page.id === current.id ? "current" : ""}">${page.name}</a>`).join("")).join("");
}

function openPage() {
  const current = PAGES.find(page => "#" + page.id === location.hash) || PAGES[0];
  PAGES.forEach(page => $("page-" + page.id).hidden = page !== current);
  drawNav(current);
  current.load();
}

function show() {
  const signedIn = !!sessionStorage.getItem("token");
  $("signedOut").hidden = signedIn;
  $("signedIn").hidden = !signedIn;
  $("signOut").hidden = !signedIn;
  $("signIn").hidden = signedIn;
  if (signedIn) openPage();
}

window.addEventListener("hashchange", () => { if (sessionStorage.getItem("token")) openPage(); });

$("signIn").onclick = signIn;
$("signOut").onclick = signOut;
$("refresh").onclick = loadCost;
$("days").onchange = loadCost;

(async () => {
  const params = new URLSearchParams(location.search);
  if (params.get("code")) {
    try { await finishSignIn(params); }
    catch (error) { document.body.insertAdjacentHTML("afterbegin", `<p style="padding:16px">${error.message}</p>`); }
  }
  show();
})();
</script>
</body>
</html>
""";
}
