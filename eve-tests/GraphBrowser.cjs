const fs = require('node:fs');
const { pathToFileURL } = require('node:url');
const { withBrowser } = require('./HeadlessBrowser.cjs');

async function run() {
    const [pagePath, ...jobArguments] = process.argv.slice(2);
    const jobs = [];
    for (let index = 0; index < jobArguments.length; index += 2)
        jobs.push({ snapshotPath: jobArguments[index], mode: jobArguments[index + 1] || 'snapshot' });
    // One browser for every render the tests ask for, because starting it is most of each render's time.
    await withBrowser(async ({ send, errors, consoleErrors }) => {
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
            errors.length = consoleErrors.length = 0;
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
            if (job.mode.startsWith('off-')) {
                await send('Runtime.evaluate', { expression: `window.__receive({data: {kind: 'switches', off: ['${job.mode.slice(4)}']}})` });
                await new Promise(resolve => setTimeout(resolve, 500));
            }
            if (job.mode === 'error') {
                await send('Runtime.evaluate', { expression: "setTimeout(function() { throw new Error('fixed render error for overlay'); }, 0)" });
                await new Promise(resolve => setTimeout(resolve, 100));
            }
            const result = await send('Runtime.evaluate', { expression: `JSON.stringify((function() {
                const graph = window.__graph;
                const data = graph ? graph.graphData() : {nodes: [], links: []};
                let spheres = 0, labels = 0, icons = 0, badges = [];
                data.nodes.forEach(function(node) {
                    if (node.__threeObj) node.__threeObj.traverse(function(object) {
                        if (object.geometry && object.geometry.type === 'SphereGeometry') spheres++;
                    });
                });
                if (graph) graph.scene().traverse(function(object) {
                    if (object.userData && object.userData.linkId) labels++;
                    if (object.userData && object.userData.isEveIcon && object.material.visible) icons++;
                    if (object.userData && object.userData.isEveLabel) if (object.userData.badge) badges.push(object.userData.badge.material);
                });
                return {
                    nodes: data.nodes.length,
                    lines: data.links.length,
                    dots: spheres,
                    edgeLabels: labels,
                    icons: icons,
                    badges: badges.map(badge => badge.userData.word).sort(),
                    badgePictures: new Set(badges).size,
                    colors: data.nodes.map(node => node.id + '=' + graph.nodeColor()(node)).sort(),
                    looks: graph ? data.links.map(link => link.author + ' ' + graph.linkWidth() + ' ' + graph.linkColor()(link)) : [],
                    arrowLength: graph ? graph.linkDirectionalArrowLength()(data.links[0]) : 0,
                    drawnAuthors: data.nodes.map(node => node.id + '=' + node.author).sort(),
                    messages: window.__messages
                };
            })())`, returnByValue: true });
            const state = JSON.parse(result.result.value);
            state.errors = [...errors];
            state.consoleErrors = [...consoleErrors];
            results.push(state);
        }
        console.log(JSON.stringify(results));
    });
}

run().catch(error => { console.error(error.stack); process.exitCode = 1; });
