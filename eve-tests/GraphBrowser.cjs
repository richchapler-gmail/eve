const fs = require('node:fs');
const path = require('node:path');
const { spawn } = require('node:child_process');
const { pathToFileURL } = require('node:url');

async function run() {
    // One browser for every render the tests ask for, because starting it is most of each render's time.
    const [pagePath, ...jobArguments] = process.argv.slice(2);
    const jobs = [];
    for (let index = 0; index < jobArguments.length; index += 2)
        jobs.push({ snapshotPath: jobArguments[index], mode: jobArguments[index + 1] || 'snapshot' });
    const browserPath = process.env.EVE_GRAPH_BROWSER || [
        'C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe',
        'C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe'
    ].find(candidate => fs.existsSync(candidate));
    if (!browserPath) throw new Error('No headless Edge or Chrome executable was found. Set EVE_GRAPH_BROWSER.');
    // In the clone's bin rather than the temp folder: run from the installed eve, writes under AppData land in its private copy, where Edge cannot find its profile.
    const profileRoot = path.join(__dirname, 'bin', 'graph-browser');
    fs.mkdirSync(profileRoot, { recursive: true });
    const profile = fs.mkdtempSync(path.join(profileRoot, 'profile-'));
    const browserArguments = ['--headless=new', '--remote-debugging-port=0', '--no-first-run',
        // No reaching out at start: on a poor network Edge's own updates and sync stalled the start past its two minutes.
        '--disable-background-networking', '--disable-component-update', '--disable-sync',
        '--no-default-browser-check', '--enable-unsafe-swiftshader', '--use-angle=swiftshader',
        '--user-data-dir=' + profile, 'about:blank'];
    // A cloud worker runs as root, where Chromium refuses to start sandboxed; Windows never takes this path.
    if (process.platform !== 'win32' && process.getuid && process.getuid() === 0) browserArguments.unshift('--no-sandbox');
    let browser = startDirectly(browserPath, browserArguments);
    let brokeAway = false;
    let socket;
    try {
        const activePort = path.join(profile, 'DevToolsActivePort');
        const deadline = Date.now() + 20000;
        let port;
        while (!port) {
            // Run from the installed eve, Edge inherits the package and hands itself to the Edge already open, exiting 0 at once; started by WMI it is outside the package.
            if (browser.exitCode() === 0 && process.platform === 'win32' && !brokeAway) {
                brokeAway = true;
                browser = await startOutsidePackage(browserPath, browserArguments, profile);
                continue;
            }
            if (browser.exitCode() !== null) throw new Error('Headless browser did not start: ' + browserPath + ' exited with code ' + browser.exitCode() + '.');
            if (Date.now() > deadline) throw new Error('Headless browser did not start: ' + browserPath + ' wrote no DevToolsActivePort to ' + profile + ' within 20 seconds' + (brokeAway ? ', started outside the package.' : '.'));
            try {
                const candidate = fs.readFileSync(activePort, 'utf8').split('\n')[0];
                if (/^\d+$/.test(candidate) && Number(candidate) > 0) port = candidate;
            } catch (error) {
                // Edge creates this file before releasing its Windows write lock.
                if (error.code !== 'ENOENT' && error.code !== 'EBUSY') throw error;
            }
            if (!port) await new Promise(resolve => setTimeout(resolve, 100));
        }
        const targets = await (await fetch('http://127.0.0.1:' + port + '/json/list')).json();
        const target = targets.find(item => item.type === 'page');
        socket = new WebSocket(target.webSocketDebuggerUrl);
        await new Promise((resolve, reject) => { socket.onopen = resolve; socket.onerror = reject; });
        const pending = new Map();
        let errors = [];
        let consoleErrors = [];
        let nextId = 0;
        socket.onmessage = event => {
            const message = JSON.parse(event.data);
            if (message.id) {
                const request = pending.get(message.id);
                pending.delete(message.id);
                if (message.error) request.reject(new Error(JSON.stringify(message.error)));
                else request.resolve(message.result);
            }
            if (message.method === 'Runtime.exceptionThrown') {
                const detail = message.params.exceptionDetails;
                errors.push(detail.exception?.description || detail.text);
            }
            if (message.method === 'Runtime.consoleAPICalled' && message.params.type === 'error') {
                consoleErrors.push(message.params.args.map(arg => arg.value || arg.description).join(' '));
            }
        };
        function send(method, params = {}) {
            return new Promise((resolve, reject) => {
                const id = ++nextId;
                pending.set(id, { resolve, reject });
                socket.send(JSON.stringify({ id, method, params }));
            });
        }
        await send('Page.enable');
        await send('Runtime.enable');
        await send('Page.addScriptToEvaluateOnNewDocument', { source: `
            window.__messages = [];
            window.__receive = null;
            window.chrome = window.chrome || {};
            window.chrome.webview = {
                postMessage: function(message) { window.__messages.push(message); },
                addEventListener: function(kind, callback) { if (kind === 'message') window.__receive = callback; }
            };
            let original;
            Object.defineProperty(window, 'ForceGraph3D', {
                configurable: true,
                get: function() { return function() { const instance = original.apply(this, arguments); window.__graph = instance; return instance; }; },
                set: function(value) { original = value; }
            });
        ` });
        async function waitFor(expression) {
            const deadline = Date.now() + 20000;
            while (Date.now() < deadline) {
                const probe = await send('Runtime.evaluate', { expression, returnByValue: true });
                if (probe.result.value === true) return;
                await new Promise(resolve => setTimeout(resolve, 100));
            }
            throw new Error('Graph page timed out: ' + expression + '; errors: ' + errors.join('\n'));
        }
        const results = [];
        for (const job of jobs) {
            errors = [];
            consoleErrors = [];
            // The last page's messages are cleared first, so its 'ready' cannot pass for the next page's.
            await send('Runtime.evaluate', { expression: 'window.__messages = []; window.__receive = null;' });
            await send('Page.navigate', { url: pathToFileURL(pagePath).href });
            await waitFor("!!window.__receive && window.__messages.some(message => message.kind === 'ready')");
            const payload = JSON.parse(fs.readFileSync(job.snapshotPath, 'utf8'));
            const invoke = await send('Runtime.evaluate', { expression: `
                window.__receive({data: ${JSON.stringify(payload)}});
            `, returnByValue: true });
            if (invoke.exceptionDetails) errors.push(invoke.exceptionDetails.exception?.description || invoke.exceptionDetails.text);
            await waitFor("window.__messages.some(message => message.kind === 'rendered' || message.kind === 'renderFailed')");
            await new Promise(resolve => setTimeout(resolve, 1500));
            if (job.mode === 'hide-eve') {
                await send('Runtime.evaluate', { expression: "window.__receive({data: {kind: 'filter', hiddenAuthors: ['Eve']}})" });
                await new Promise(resolve => setTimeout(resolve, 500));
            }
            if (job.mode === 'error') {
                await send('Runtime.evaluate', { expression: "setTimeout(function() { throw new Error('fixed render error for overlay'); }, 0)" });
                await new Promise(resolve => setTimeout(resolve, 100));
            }
            const result = await send('Runtime.evaluate', { expression: `JSON.stringify((function() {
                const graph = window.__graph;
                const data = graph ? graph.graphData() : {nodes: [], links: []};
                let spheres = 0, labels = 0, icons = 0;
                data.nodes.forEach(function(node) {
                    if (node.__threeObj) node.__threeObj.traverse(function(object) {
                        if (object.geometry && object.geometry.type === 'SphereGeometry') spheres++;
                    });
                });
                if (graph) graph.scene().traverse(function(object) {
                    if (object.userData && object.userData.linkId) labels++;
                    if (object.userData && object.userData.isEveIcon && object.material.visible) icons++;
                });
                return {
                    nodes: data.nodes.length,
                    lines: data.links.length,
                    dots: spheres,
                    edgeLabels: labels,
                    icons: icons,
                    arrowLength: graph ? graph.linkDirectionalArrowLength()(data.links[0]) : 0,
                    drawnAuthors: data.nodes.map(node => node.id + '=' + node.author).sort(),
                    messages: window.__messages
                };
            })())`, returnByValue: true });
            const state = JSON.parse(result.result.value);
            state.errors = errors;
            state.consoleErrors = consoleErrors;
            results.push(state);
        }
        console.log(JSON.stringify(results));
        await send('Browser.close');
    } finally {
        if (socket) socket.close();
        await browser.stop();
        // Best effort: the result is already printed, and a temp folder left behind is not a failed render.
        try {
            fs.rmSync(profile, { recursive: true, force: true, maxRetries: 10, retryDelay: 200 });
        } catch (error) {
            console.warn(`profile folder not removed: ${error.message}`);
        }
    }
}

// A browser as the rest of the script needs it: whether it has exited, and how to stop it with every child, since Edge's children keep the profile's files open.
function startDirectly(browserPath, browserArguments) {
    const child = spawn(browserPath, browserArguments, { stdio: 'ignore' });
    return {
        exitCode: () => child.exitCode,
        stop: () => child.exitCode !== null ? Promise.resolve() : new Promise(resolve => {
            child.once('exit', resolve);
            if (process.platform === 'win32')
                spawn('taskkill', ['/pid', String(child.pid), '/T', '/F'], { stdio: 'ignore' });
            else
                child.kill();
            setTimeout(resolve, 3000);
        })
    };
}

async function startOutsidePackage(browserPath, browserArguments, profile) {
    const commandLine = [browserPath, ...browserArguments].map(part => '"' + part.replace(/"/g, '\\"') + '"').join(' ');
    const script = "$r = Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{ CommandLine = $env:EVE_GRAPH_BROWSER_COMMAND }; if ($r.ReturnValue -ne 0) { exit 1 }";
    await runPowerShell(script, { EVE_GRAPH_BROWSER_COMMAND: commandLine }, 'WMI did not start ' + browserPath + ' outside the package.');
    // Edge started this way hands itself to a process of its own, so the one WMI started is no guide: the profile's DevToolsActivePort and its deadline are,
    // and stopping finds every Edge process by the profile on its command line.
    const stopScript = "Get-CimInstance Win32_Process -Filter \"Name='msedge.exe'\" | Where-Object { $_.CommandLine -like ('*' + $env:EVE_GRAPH_BROWSER_PROFILE + '*') } | Invoke-CimMethod -MethodName Terminate | Out-Null";
    return {
        exitCode: () => null,
        stop: () => Promise.race([
            runPowerShell(stopScript, { EVE_GRAPH_BROWSER_PROFILE: profile }, 'Edge was not stopped.').catch(() => {}),
            new Promise(resolve => setTimeout(resolve, 10000))
        ])
    };
}

function runPowerShell(script, variables, failure) {
    return new Promise((resolve, reject) => {
        const shell = spawn('powershell', ['-NoProfile', '-NonInteractive', '-Command', script], { env: { ...process.env, ...variables }, stdio: 'ignore' });
        shell.on('error', reject);
        shell.on('exit', code => code === 0 ? resolve() : reject(new Error(failure)));
    });
}

run().catch(error => { console.error(error.stack); process.exitCode = 1; });
