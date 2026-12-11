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

    // The path is a property of the one API, not its name, so moving it changes that API in place; a second API with the same display name is refused.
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

    public static string Page(string oauth, string mcp, string home, string build = "", IReadOnlyList<WhatsNewRelease>? whatsNew = null)
    {
        string page = Template.Replace("__OAUTH__", oauth, StringComparison.Ordinal)
            .Replace("__MCP__", mcp, StringComparison.Ordinal)
            .Replace("__HOME__", home, StringComparison.Ordinal)
            .Replace("__BUILD__", build.Length == 0 ? "" : "Build: " + build, StringComparison.Ordinal)
            .Replace("__WHATSNEW__", WhatsNewJson(whatsNew), StringComparison.Ordinal);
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
  /* The web interface's standard look: every page builds from these classes, and every chart draws through stackedBarChart or pieChart,
     so a new page or chart takes this look without styling of its own. */
  :root { --ink: #e8eef6; --ink-quiet: #9fb3cc; --ink-soft: #b8c8dc; --ground: #0f1b2d; --raised: #162741; --line: #23344d;
          --panel: #fff; --panel-ink: #1b2738; --panel-quiet: #5b6b80; --panel-line: #e3e8ef; --header: 64px; }
  html, body { height: 100%; }
  body { margin: 0; font-family: "Segoe UI", system-ui, sans-serif; background: var(--ground); color: var(--ink); overflow: hidden; }
  header { height: var(--header); box-sizing: border-box; display: flex; align-items: center; justify-content: space-between; padding: 0 24px; border-bottom: 1px solid var(--line); }
  header h1 { margin: 0; font-family: "Segoe Script", "Segoe UI", cursive; font-weight: 400; font-size: 24px; }
  main { height: calc(100% - var(--header)); box-sizing: border-box; padding: 16px 24px; }
  .corner { display: flex; gap: 6px; align-items: center; font-size: 12px; color: var(--ink-quiet); }
  /* The side bar: a navigation group holds navigation items, each a page; what is beneath an item is a tab on its page. */
  .shell { display: grid; grid-template-columns: 170px 1fr; gap: 20px; height: 100%; max-width: 1400px; margin: 0 auto; }
  nav .group { font-size: 11px; color: var(--ink-quiet); text-transform: uppercase; letter-spacing: .04em; margin: 12px 0 4px; }
  nav a { display: block; color: var(--ink); text-decoration: none; padding: 6px 10px; border-radius: 6px; font-size: 13px; }
  nav a:hover { background: var(--raised); }
  nav a.current { background: #23446e; }
  /* A page fills the window below the header and never scrolls past it; a part that can grow, a table, scrolls inside its own panel. */
  .page { display: flex; flex-direction: column; gap: 10px; height: 100%; min-height: 0; }
  .page[hidden] { display: none; }
  .fill { flex: 1; min-height: 0; }
  .scroll { overflow: auto; }
  .toolbar { display: flex; gap: 8px; align-items: center; }
  .toolbar .status { margin-left: auto; color: var(--ink-quiet); font-size: 12px; }
  button { background: #2f6fb3; color: #fff; border: 0; border-radius: 6px; padding: 6px 12px; font-size: 13px; cursor: pointer; }
  button.quiet { background: transparent; border: 1px solid #3a5272; }
  button.link { background: transparent; border: 0; padding: 0; font-size: 12px; color: #c8d6e8; }
  button.link:hover { text-decoration: underline; }
  select { background: var(--raised); color: var(--ink); border: 1px solid #3a5272; border-radius: 6px; padding: 5px; font-size: 13px; }
  /* A card: a figure with its label above and its detail below, small enough that a row of them is read at a glance. */
  .cards { display: grid; grid-template-columns: repeat(auto-fit, minmax(190px, 1fr)); gap: 10px; }
  .card { background: var(--raised); border: 1px solid var(--line); border-radius: 8px; padding: 10px 12px; }
  .card .label { font-size: 11px; color: var(--ink-quiet); text-transform: uppercase; letter-spacing: .04em; }
  .card .value { font-size: 20px; font-weight: 600; margin-top: 2px; }
  .card .split, .card .fresh { font-size: 11px; color: var(--ink-soft); margin-top: 2px; }
  .note { font-size: 12px; color: var(--ink-soft); }
  /* A panel: white, rounded, a small title above what it holds. */
  .panel { background: var(--panel); color: var(--panel-ink); border-radius: 8px; padding: 10px 12px; box-sizing: border-box; display: flex; flex-direction: column; min-height: 0; }
  .panel-title { font-size: 11px; color: var(--panel-quiet); margin-bottom: 4px; }
  .panels { display: grid; grid-template-columns: 2fr 1fr; gap: 10px; }
  /* A dashboard: widgets in a grid that fills the page, each widget a panel with its title; every dashboard is built from these two. */
  .dashboard { display: grid; grid-template-columns: repeat(auto-fit, minmax(360px, 1fr)); grid-auto-rows: minmax(0, 1fr); gap: 10px; }
  .widget { overflow: auto; }
  .widget .release { font-size: 12px; font-weight: 600; margin-top: 8px; }
  .widget .release:first-child { margin-top: 0; }
  .widget .when { font-size: 10px; color: var(--panel-quiet); }
  .widget ul { margin: 2px 0 0; padding-left: 16px; font-size: 12px; }
  /* A chart's legend: small and quiet below it, centred, since what it names is already in the chart's colours. */
  .chart { flex: 1; min-height: 0; display: flex; flex-direction: column; }
  .chart svg { flex: 1; min-height: 0; }
  .chart-legend { display: flex; justify-content: center; gap: 12px; font-size: 9px; color: var(--panel-quiet); margin-top: 2px; }
  .swatch { display: inline-block; width: 7px; height: 7px; border-radius: 2px; margin-right: 4px; }
  .pie { display: flex; gap: 12px; align-items: center; height: 100%; }
  .pie svg { height: 100%; max-height: 150px; flex: none; }
  .pie .parts { font-size: 11px; line-height: 1.7; }
  /* A table: headings that stay while its rows scroll, a row with rows beneath it expanding when pressed and collapsing when pressed again. */
  table.tree { width: 100%; border-collapse: collapse; font-size: 12px; }
  table.tree th { position: sticky; top: 0; background: var(--panel); text-align: left; font-weight: 600; color: var(--panel-quiet); border-bottom: 1px solid var(--panel-line); padding: 5px 8px; }
  table.tree td { padding: 4px 8px; border-bottom: 1px solid #f0f3f7; }
  table.tree .number { text-align: right; }
  table.tree tr.open-able { cursor: pointer; }
  table.tree .chevron { display: inline-block; width: 14px; color: var(--panel-quiet); }
  #notes { font-size: 12px; color: var(--ink-quiet); margin: 0; }
</style>
</head>
<body>
<header><h1>MaaS</h1><div class="corner"><span class="build">__BUILD__</span><span id="signInDot">·</span><button id="signIn" class="link" hidden>Sign In</button><button id="signOut" class="link" hidden>Sign Out</button></div></header>
<main>
  <div id="signedOut" hidden>
    <p>Sign in with your Microsoft Entra account, from the upper right.</p>
  </div>
  <div id="signedIn" class="shell" hidden>
    <nav id="nav"></nav>
    <section id="page-dashboard" class="page" hidden>
      <div class="toolbar"><strong>Dashboard</strong><span class="status" id="dashboardStatus"></span></div>
      <div class="dashboard fill">
        <div class="panel widget"><div class="panel-title">Cost, Last 5 UTC Days, As Billed</div><div class="chart" id="dashboardChart"></div></div>
        <div class="panel widget"><div class="panel-title">What's New</div><div id="whatsNew"></div></div>
      </div>
    </section>
    <section id="page-cost" class="page" hidden>
      <div class="toolbar">
        <strong>Cost</strong>
        <select id="range"><option value="MonthToDate" selected>Month To Date</option><option value="Last30Days">Last 30 Days</option><option value="Last7Days">Last 7 Days</option><option value="Last2Days">Last 2 Days</option></select>
        <button id="refresh" class="quiet">Refresh</button>
        <button id="copy" class="quiet">Copy</button>
        <span class="status" id="status"></span>
      </div>
      <div class="cards" id="cards"></div>
      <div id="perTurn" class="note"></div>
      <div class="panels fill">
        <div class="panel"><div class="panel-title" id="chartTitle"></div><div class="chart" id="chart"></div></div>
        <div class="panel"><div class="panel-title">Who Was Paid, Month To Date</div><div class="fill" id="paid"></div></div>
      </div>
      <div class="panel fill scroll"><table class="tree"><thead><tr><th>Vendor, Then What For, Then When</th><th class="number">Month To Date</th><th class="number">Projected</th><th>Detail</th></tr></thead><tbody id="tree"></tbody></table></div>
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

// The web interface's bar chart: stacked series over categories, sized to its panel, each segment rounded and parted from the next by a white
// gap and labelled with its value where it fits and the bar has more than one, the total above each bar, and a small quiet legend below; every bar chart draws through it.
const VENDOR = { anthropic: "#EB6834", azure: "#2A78D6" };

function stackedBarChart(element, categories, series, format) {
  const legend = series.map(line => `<span><span class="swatch" style="background:${line.color}"></span>${escapeText(line.name)}</span>`).join("");
  element.innerHTML = `<svg role="img"></svg><div class="chart-legend">${legend}</div>`;
  const box = element.querySelector("svg");
  const width = Math.max(240, box.clientWidth), height = Math.max(120, box.clientHeight), top = 16, bottom = 22, left = 44, gap = 2;
  const totals = categories.map((_, index) => series.reduce((total, line) => total + (line.values[index] || 0), 0));
  const tallest = Math.max(1, ...totals);
  const step = (width - left) / Math.max(1, categories.length);
  const bar = Math.max(4, Math.min(64, step * 0.55));
  const scale = value => (height - top - bottom) * value / tallest;
  let svg = "";
  for (let tick = 0; tick <= 4; tick++) {
    const value = tallest * tick / 4, y = height - bottom - scale(value);
    svg += `<line x1="${left}" x2="${width}" y1="${y}" y2="${y}" stroke="#eef1f5"/><text x="${left - 6}" y="${y + 3}" font-size="9" text-anchor="end" fill="#5b6b80">${format(value)}</text>`;
  }
  categories.forEach((category, index) => {
    const x = left + index * step + (step - bar) / 2;
    let y = height - bottom;
    series.forEach(line => {
      const value = line.values[index];
      if (!value) return;
      const h = Math.max(1, scale(value) - gap);
      y -= h;
      svg += `<rect x="${x}" y="${y}" width="${bar}" height="${h}" fill="${line.color}" rx="3"><title>${escapeText(category)} ${escapeText(line.name)}: ${format(value)}</title></rect>`;
      const parts = series.filter(other => other.values[index]).length;
      if (parts > 1 && h >= 14 && bar >= 30) svg += `<text x="${x + bar / 2}" y="${y + h / 2 + 3}" font-size="9" text-anchor="middle" fill="#fff">${format(value)}</text>`;
      y -= gap;
    });
    if (totals[index] > 0 && bar >= 14) svg += `<text x="${x + bar / 2}" y="${y - 3}" font-size="9" text-anchor="middle" fill="#1b2738">${format(totals[index])}</text>`;
    svg += `<text x="${x + bar / 2}" y="${height - bottom + 14}" font-size="9" text-anchor="middle" fill="#5b6b80">${escapeText(category)}</text>`;
  });
  box.setAttribute("viewBox", `0 0 ${width} ${height}`);
  box.innerHTML = svg;
}

// The web interface's pie chart: each part's share of the whole as a ring around the total, the largest five named beside it and the rest
// together as Other, nothing at zero; every chart of parts of a whole draws through it.
const PART_COLORS = ["#EB6834", "#2A78D6", "#1BAF7A", "#EDA100", "#E87BA4", "#9AA4AF"];

function pieChart(element, parts, format) {
  const sorted = parts.filter(part => part.value > 0).sort((a, b) => b.value - a.value);
  const shown = sorted.length > 6 ? sorted.slice(0, 5).concat([{ name: "Other", value: sorted.slice(5).reduce((total, part) => total + part.value, 0) }]) : sorted;
  const whole = shown.reduce((total, part) => total + part.value, 0);
  const size = 160, middle = size / 2, outer = 74, inner = 48;
  const point = (radius, at) => `${middle + radius * Math.cos(at)} ${middle + radius * Math.sin(at)}`;
  let angle = -Math.PI / 2, svg = `<svg viewBox="0 0 ${size} ${size}" role="img">`;
  shown.forEach((part, index) => {
    const sweep = whole > 0 ? 2 * Math.PI * part.value / whole : 0;
    const end = angle + Math.min(sweep, 2 * Math.PI - 0.0001), large = sweep > Math.PI ? 1 : 0;
    svg += `<path d="M ${point(outer, angle)} A ${outer} ${outer} 0 ${large} 1 ${point(outer, end)} L ${point(inner, end)} A ${inner} ${inner} 0 ${large} 0 ${point(inner, angle)} Z" fill="${PART_COLORS[index % PART_COLORS.length]}" stroke="#fff" stroke-width="2"><title>${escapeText(part.name)}: ${format(part.value)}</title></path>`;
    angle = end;
  });
  svg += `<text x="${middle}" y="${middle + 5}" font-size="14" font-weight="600" text-anchor="middle" fill="#1b2738">${format(whole)}</text></svg>`;
  const list = shown.map((part, index) => `<div><span class="swatch" style="background:${PART_COLORS[index % PART_COLORS.length]}"></span>${escapeText(part.name)} ${format(part.value)} · ${whole > 0 ? Math.round(100 * part.value / whole) : 0}%</div>`).join("");
  element.innerHTML = `<div class="pie">${svg}<div class="parts">${list}</div></div>`;
}

const escapeText = text => String(text).replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/"/g, "&quot;");
const dollars = value => "$" + value.toFixed(2);

// The last five days of what was read, so each bar is wide enough to read; the range still sets the cards and the per-turn line.
function drawChart(element, days) {
  const recent = days.slice(-5);
  stackedBarChart(element, recent.map(day => day.date.slice(5)), [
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

function vendorCard(name, source, vendor, label) {
  const through = vendor.reportedThrough ? `reported through ${vendor.reportedThrough.slice(5)}, later days not billed yet` : `no day reported in ${label} yet`;
  const pulled = vendor.pulledAt ? `last pulled ${new Date(vendor.pulledAt).toLocaleString([], { month: "short", day: "numeric", hour: "numeric", minute: "2-digit" })}` : "never pulled";
  return `<div class="card"><div class="label">${name}, ${label}</div><div class="value">${money(vendor.total)}</div><div class="fresh">${source}: ${through}, ${pulled}</div></div>`;
}

// The month by vendor, then what for, then when; a row with rows beneath it expands when pressed and collapses when pressed again.
const openRows = new Set();
let lastTree = [];

function drawTree() {
  let rows = "";
  const walk = (node, depth, key) => {
    const has = node.children && node.children.length > 0, open = openRows.has(key);
    rows += `<tr class="${has ? "open-able" : ""}" data-key="${escapeText(key)}"><td style="padding-left:${8 + depth * 18}px"><span class="chevron">${has ? (open ? "▾" : "▸") : ""}</span>${depth === 0 ? "<strong>" + escapeText(node.name) + "</strong>" : escapeText(node.name)}</td>`
      + `<td class="number">${dollars(node.amount)}</td><td class="number">${escapeText(node.projected || "")}</td><td>${escapeText(node.detail || "")}</td></tr>`;
    if (has && open) node.children.forEach((child, index) => walk(child, depth + 1, key + "|" + index));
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

async function loadCost() {
  $("status").textContent = "Reading get_cost";
  try {
    const range = $("range").value;
    const days = { MonthToDate: new Date().getUTCDate(), Last30Days: 30, Last7Days: 7, Last2Days: 2 }[range];
    const cost = await callTool("get_cost", { days: days, range: range });
    lastCost = cost;
    const label = cost.range ? cost.range.label : "the range";
    $("cards").innerHTML = card("Month To Date", cost.monthToDate) + card("Projected Month", cost.projectedMonth)
      + (cost.vendors ? vendorCard("Anthropic", "Anthropic's cost report", cost.vendors.anthropic, label) + vendorCard("Azure", "Azure Cost Management", cost.vendors.azure, label) : "");
    const left = cost.month ? `${cost.month.remainingDays} of ${cost.month.daysInMonth} UTC days left this month` : "";
    $("perTurn").textContent = cost.perTurn && cost.perTurn.amount !== null
      ? `Per turn, ${label}: ${dollars(cost.perTurn.amount)}, what both vendors billed divided by ${cost.perTurn.turns} turns | ${left}`
      : `Per turn, ${label}: no turns yet | ${left}`;
    $("chartTitle").textContent = "Last 5 UTC Days, As Billed";
    drawChart($("chart"), cost.days);
    pieChart($("paid"), (cost.paid || []).map(part => ({ name: part.name, value: part.cost })), dollars);
    lastTree = cost.tree || [];
    drawTree();
    $("notes").innerHTML = (cost.notes || []).map(note => `<li>${escapeText(note)}</li>`).join("");
    $("status").textContent = "Read " + new Date().toLocaleTimeString();
  } catch (error) {
    $("status").textContent = "get_cost failed: " + error.message;
  }
}

// What the page shows, as text to paste elsewhere.
async function copyCost() {
  if (!lastCost) return;
  const line = (name, figures) => `${name}: ${money(figures.total)}, Anthropic ${money(figures.claude)}, Azure ${money(figures.azure)}`;
  const text = [line("Month To Date", lastCost.monthToDate), line("Projected Month", lastCost.projectedMonth), $("perTurn").textContent]
    .concat((lastCost.paid || []).map(part => `${part.name}: ${dollars(part.cost)}`)).join("\n");
  await navigator.clipboard.writeText(text);
  $("status").textContent = "Copied " + new Date().toLocaleTimeString();
}

function sum(days, field) {
  return days.some(day => day[field] === null) ? null : days.reduce((total, day) => total + day[field], 0);
}

// The side bar's groups, in the order the work happens, as the desktop's are; a group shows only once one of its pages is on the web.
const GROUPS = ["Prepare", "Test", "Manage"];
const PAGES = [
  { group: "", name: "Dashboard", id: "dashboard", load: loadDashboard },
  { group: "Manage", name: "Cost", id: "cost", load: loadCost }
];

// The page eve opens on, its first panel Cost's last five days, more panels joining it as pages land.
// What's New, the releases of the build that deployed this page, newest first, each under its build and when it was made.
const WHATS_NEW = __WHATSNEW__;

function drawWhatsNew() {
  $("whatsNew").innerHTML = WHATS_NEW.length === 0 ? "<div class=\"when\">Nothing listed for this build.</div>"
    : WHATS_NEW.map(release => `<div class="release">Build ${escapeText(release.build)}</div><div class="when">${escapeText(release.when)}</div><ul>${release.changes.map(change => `<li>${escapeText(change.replace(/^• /, ""))}</li>`).join("")}</ul>`).join("");
}

async function loadDashboard() {
  drawWhatsNew();
  $("dashboardStatus").textContent = "Reading get_cost";
  try {
    const cost = await callTool("get_cost", { days: 5 });
    drawChart($("dashboardChart"), cost.days);
    $("dashboardStatus").textContent = "Read " + new Date().toLocaleTimeString();
  } catch (error) {
    $("dashboardStatus").textContent = "get_cost failed: " + error.message;
  }
}

function drawNav(current) {
  const ungrouped = PAGES.filter(page => page.group === "").map(page => `<a href="#${page.id}" class="${page.id === current.id ? "current" : ""}">${page.name}</a>`).join("");
  $("nav").innerHTML = ungrouped + GROUPS.filter(group => PAGES.some(page => page.group === group)).map(group =>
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
  $("signInDot").hidden = !"__BUILD__".length;
  if (signedIn) openPage();
}

window.addEventListener("hashchange", () => { if (sessionStorage.getItem("token")) openPage(); });

$("signIn").onclick = signIn;
$("signOut").onclick = signOut;
$("refresh").onclick = loadCost;
$("range").onchange = loadCost;
$("copy").onclick = copyCost;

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
