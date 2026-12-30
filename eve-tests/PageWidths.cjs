// Opens every page of the web interface at a phone's width and a desk's, in a real browser with stand-in answers, and prints what a person could not
// reach: a control past the right edge that nothing scrolls to; then walks a phone's Menu and Queue, and
// the Queue's lists as they read themselves again. The folder holds the files as the gateway serves them.
const fs = require('node:fs');
const path = require('node:path');
const http = require('node:http');
const { withBrowser } = require('./HeadlessBrowser.cjs');

const folder = process.argv[2];
const items = ['First thing', 'Second thing'].map((title, index) => ({
    itemId: 'q-' + index, savedAt: '2026-12-24T12:00:00Z', owner: 'me', subject: 'web-interface', title, description: 'What it means', priority: index, status: 'Open', waitsOn: [], recurrence: index ? 'nightly after 2 AM Central' : '' }));

function answer(message) {
    if (message.method !== 'tools/call') return {};
    const text = message.params.name === 'get_queue_items' ? JSON.stringify({ you: 'me', items, itemId: 'q-0', history: items.slice(0, 1) }) : null;
    return text ? { content: [{ type: 'text', text }] } : { isError: true, content: [{ type: 'text', text: 'No stand-in' }] };
}

const server = http.createServer((request, response) => {
    if (request.method === 'POST') {
        let body = '';
        request.on('data', part => body += part);
        request.on('end', () => {
            const message = JSON.parse(body);
            response.writeHead(200, { 'Content-Type': 'application/json' });
            response.end(JSON.stringify({ jsonrpc: '2.0', id: message.id, result: answer(message) }));
        });
        return;
    }
    const name = path.basename(new URL(request.url, 'http://eve').pathname) || 'page.html';
    const file = path.join(folder, name);
    response.writeHead(fs.existsSync(file) ? 200 : 404, { 'Content-Type': name.endsWith('.css') ? 'text/css' : name.endsWith('.js') ? 'text/javascript' : 'text/html; charset=utf-8' });
    response.end(fs.existsSync(file) ? fs.readFileSync(file) : '');
});

// Signed in, and the charts, grids and tables borrowed from other sites answered for by something that takes any call.
const before = `
    const claims = btoa(JSON.stringify({ name: 'Alex', email: 'alex@example.com', signed_in_from: 'page' }));
    localStorage.setItem('maas.token', 'x.' + claims + '.x');
    const anything = new Proxy(function () {}, { get: (target, name) => name === Symbol.toPrimitive ? () => '' : name === Symbol.iterator ? [][Symbol.iterator].bind([]) : name === 'then' ? undefined : anything,
        set: () => true, has: () => true, apply: () => anything, construct: () => anything });
    window.Chart = window.GridStack = window.agGrid = anything;`;

// The controls of the page shown that lie past the window's right edge with nothing around them that scrolls sideways.
const unreachable = `[...document.querySelectorAll('header button, .page:not([hidden]) :is(button, input, select, textarea, a)')].filter(control => {
    const box = control.getBoundingClientRect();
    if (!box.width || !box.height || box.right <= innerWidth + 1) return false;
    for (let around = control.parentElement; around; around = around.parentElement)
        if (/auto|scroll/.test(getComputedStyle(around).overflowX)) return false;
    return true;
}).map(control => control.id || control.textContent.trim() || control.tagName)`;

server.listen(0, '127.0.0.1', () => withBrowser(async ({ send, errors }) => {
    const evaluate = async expression => {
        const answer = await send('Runtime.evaluate', { expression, returnByValue: true, awaitPromise: true });
        if (answer.exceptionDetails) throw new Error(answer.exceptionDetails.exception?.description || answer.exceptionDetails.text);
        return answer.result.value;
    };
    const until = async expression => {
        for (const deadline = Date.now() + 20000; Date.now() < deadline; await new Promise(resolve => setTimeout(resolve, 50)))
            if (await evaluate(expression)) return;
        throw new Error(`Never came true: ${expression}. Links in the side bar: ${await evaluate("document.querySelectorAll('#nav a').length")}. The page threw: ${errors.join('; ') || 'nothing'}`);
    };
    const size = width => send('Emulation.setDeviceMetricsOverride', { width, height: 800, deviceScaleFactor: 1, mobile: false });
    const shows = selector => evaluate(`(element => !!element && element.getClientRects().length > 0)(document.querySelector(${JSON.stringify(selector)}))`);
    const press = selector => evaluate(`document.querySelector(${JSON.stringify(selector)}).click()`);

    await send('Page.addScriptToEvaluateOnNewDocument', { source: before });
    await size(1600);
    await send('Page.navigate', { url: `http://127.0.0.1:${server.address().port}/` });
    await until("document.readyState === 'complete' && !!document.querySelector('#nav a')");

    const past = [];
    for (const width of [320, 390, 1600]) {
        await size(width);
        for (const id of await evaluate('PAGES.map(page => page.id)')) {
            await evaluate(`location.hash = ${JSON.stringify(id)}; new Promise(resolve => setTimeout(resolve, 150))`);
            for (const control of await evaluate(unreachable)) past.push(`${width} ${id}: ${control}`);
        }
    }
    // The side bar's headings against the items beneath them.
    const fonts = selector => evaluate(`[...document.querySelectorAll(${JSON.stringify(selector)})].map(element => parseFloat(getComputedStyle(element).fontSize))`);
    const headings = { smallest: Math.min(...await fonts('#nav .group, #nav a.top')), largestItem: Math.max(...await fonts('#nav a:not(.top)')) };
    const desk = { menu: await shows('#menuButton'), sideBar: await shows('#nav') };

    await size(390);
    await evaluate("location.hash = 'queue'");
    await until("document.querySelector('#queueRows').textContent.includes('First thing')");
    const seen = async () => ({ sideBar: await shows('#nav'), list: await shows('#queueRows'), details: await shows('#queueDetail') });
    const phone = [await seen()];
    await press('#menuButton'); phone.push(await seen());
    headings.shortestOnAPhone = await evaluate("Math.min(...[...document.querySelectorAll('#nav .group, #nav a.top')].map(heading => heading.getBoundingClientRect().height))");
    await press('#nav a.pinned'); await until("location.hash === '#dashboard'");
    await evaluate("location.hash = 'queue'; new Promise(resolve => setTimeout(resolve, 300))"); phone.push(await seen());
    await evaluate("openQueueDetail('q-0')"); phone.push(await seen());
    await press('#queueDetailClose'); phone.push(await seen());

    // The Queue Widgets: each step sets what the headings say to a word no reading writes, so what moved is seen.
    await size(1600);
    // Read once more to its end first, since each reading of the queue draws Active's lists anew.
    await evaluate("loadQueue()");
    const badge = "document.querySelector('#activeNext').previousElementSibling.querySelector('.widget-updated')";
    await until(`!!${badge} && ${badge}.offsetParent !== null`);
    await evaluate("$('buildLink').onclick()");
    await until("!!document.querySelector('#whatsNewPopover .widget-updated')");
    const said = `({ next: ${badge}.textContent, whatsNew: document.querySelector('#whatsNewPopover .widget-updated').textContent, page: $('headerUpdated').textContent })`;
    const forget = `${badge}.textContent = 'old'; document.querySelector('#page-queue [data-updated]').textContent = 'old'; showUpdated();`;
    const widgets = { first: await evaluate(said) };
    widgets.wheels = await evaluate("[...document.querySelectorAll('#activeNext .queue-pill')].map(pill => pill.querySelector('.refresh-wheel')?.title || '')");
    // One tick of the interval, with the rows the same: the time moves and the rows are not drawn again.
    await evaluate(`${forget} window.keptRow = document.querySelector('#activeNext .queue-pill'); refreshQueueWidgets()`);
    await until(`${badge}.textContent !== 'old'`);
    widgets.tick = await evaluate(said);
    widgets.sameRow = await evaluate("keptRow === document.querySelector('#activeNext .queue-pill')");
    // Back to the tab.
    await evaluate(`${forget} document.dispatchEvent(new Event('visibilitychange'))`);
    await until(`${badge}.textContent !== 'old'`);
    // A reading that fails leaves the time and the rows.
    await evaluate(`${forget} window.answers = callTool; callTool = async () => { throw new Error('No answer'); }; drawQueueWidget($('activeNext'), $('activeNext').queueWidget, true)`);
    widgets.failed = await evaluate(said);
    widgets.rowsAfterFailing = await evaluate("document.querySelectorAll('#activeNext .queue-pill').length");
    // A slow answer that comes after a newer one is let go.
    widgets.overtaken = await evaluate(`(async () => {
        const waiting = [];
        callTool = () => new Promise(resolve => waiting.push(resolve));
        const older = drawQueueWidget($('activeNext'), $('activeNext').queueWidget, true), newer = drawQueueWidget($('activeNext'), $('activeNext').queueWidget, true);
        const one = title => ({ you: 'me', items: [{ itemId: 'q-9', title, status: 'Open', owner: 'me' }] });
        waiting[1](one('Newer')); await newer; waiting[0](one('Older')); await older;
        callTool = answers;
        return $('activeNext').textContent.trim();
    })()`);
    // A key other than Active shows the queue as it was last read, and says when that was.
    await evaluate("queueReadAt = new Date(2026, 0, 5, 7, 8, 9); setQueueState('todo')");
    widgets.toDo = await evaluate("$('headerUpdated').textContent");
    // Pending Approval pressed: the first press on what cannot be undone only asks for a second, and Approve All leaves it alone.
    widgets.waitingAsks = await evaluate(`(async () => {
        const host = document.createElement('div');
        const own = [...document.querySelectorAll('#waitingAsks, #waitingAsksStatus')].map(element => [element, element.id]);
        own.forEach(([element]) => element.id = '');
        host.innerHTML = '<span id="waitingAsksStatus"></span><div id="waitingAsks"></div>';
        document.body.appendChild(host);
        const waiting = [{ id: 'one', undone: true }, { id: 'two', undone: true }, { id: 'erase', undone: false }].map(ask => ({ ...ask, says: 'Do ' + ask.id, action: 'purge_data', input: {}, askedAt: '2026-12-24T12:00:00Z' }));
        const pressed = [], kept = callTool, button = selector => host.querySelector(selector), settled = () => new Promise(resolve => setTimeout(resolve, 50));
        callTool = async (name, given) => { if (name === 'get_waiting_asks') return { asks: waiting }; pressed.push(given.id + ' ' + given.yes); return { done: true }; };
        waitingAsks = waiting; drawWaitingAsks('');
        const answer = { all: button('#waitingAsksStatus button').textContent };
        button('[data-ask=erase] [data-yes]').click(); await settled();
        answer.first = [button('[data-ask=erase] [data-yes]').textContent, pressed.length];
        button('[data-ask=erase] [data-yes]').click(); answer.held = [...host.querySelectorAll('button')].every(each => each.disabled); await settled();
        button('[data-ask=one] [data-no]').click(); await settled();
        button('#waitingAsksStatus button').click(); await settled();
        callTool = kept; host.remove(); own.forEach(([element, id]) => element.id = id);
        return { ...answer, pressed };
    })()`);
    // A turn's Packed Prompt, its legend against its pills, and whether a pill or a score runs past its box, at a desk and on a phone.
    const packed = {};
    for (const [name, width] of [['desk', 1600], ['phone', 390]]) {
        await size(width);
        packed[name] = await evaluate(`(() => {
            const long = 'A shed by the back fence with a green door and a roof that leaks', side = { text: 'Words', entities: [], chunks: [{ chunk: long, kind: 'preference', tier: 'Bronze' }], chunksText: '', chunksLabel: '└ Chunked' }, host = document.createElement('div');
            host.style.cssText = 'position: fixed; inset: 0; overflow: auto';
            document.body.appendChild(host);
            drawTurn({ headline: '', timestamp: '2026-12-24T12:00:00Z', footer: [], prompt: side, response: side, timeline: { rows: [], stretches: [] },
                packed: { why: '', has: true, text: 'A prompt', instructions: Array(12).fill('An instruction of several words, as long as most are'), instructionsFor: [], memories: [{ chunk: 'A shed', kind: 'plan' }, { chunk: long, kind: 'preference', why: { tier: 'Bronze', name: 'Memory 2', numbers: '' } }],
                    promptChunks: Array.from({ length: 8 }, (_, index) => ({ number: index + 1, text: 'What of the shed?', memories: index ? [] : [{ chunk: long, kind: 'preference', scores: Array(8).fill('0.6234'), sum: '4.9872' }] })) } }, host);
            const at = element => element.getBoundingClientRect(), size = selector => parseFloat(getComputedStyle(host.querySelector(selector)).fontSize);
            const legend = at(host.querySelector('.packed > .legend')), box = at(host.querySelector('.packed')), pills = [...host.querySelectorAll('.packed > .pills > .pill')].map(at);
            const answer = { besideTheFirstRow: pills[0].top < legend.bottom, atTheRight: Math.abs(legend.right - box.right) < 1,
                covered: pills.filter(pill => pill.right > legend.left && pill.left < legend.right && pill.bottom > legend.top && pill.top < legend.bottom).length,
                past: [...host.querySelectorAll('.value .pill, .chunk-math > span')].filter(element => element.offsetParent && at(element).right > at(element.parentElement.closest('.pill, .pills, .packed')).right + 1).length,
                wordsSeen: [...host.querySelectorAll('.pill > .words')].every(words => at(words).width >= Math.min(40, words.scrollWidth) - 1),
                scoresApart: [...host.querySelectorAll('.chunk-math > .number')].every(number => { const words = document.createRange(); words.selectNodeContents(number); return at(words).width < at(number).width + 1; }),
                scoresUnderTheirHeadings: [...host.querySelectorAll('.chunk-math > .heading')].every((heading, index) => Math.abs(at(heading).right - at(host.querySelectorAll('.chunk-math > .number:not(.heading)')[index]).right) < 1),
                smallerSubItem: size('.label.sub') < size('.label:not(.sub)') };
            host.remove();
            return answer;
        })()`);
    }
    // What matched a memory: right of its Sum at a desk, beneath its scores on a phone, and never past the edge of Packed.
    const matched = {};
    for (const [name, width] of [['desk', 1600], ['phone', 390]]) {
        await size(width);
        matched[name] = await evaluate(`(() => {
            const memory = { chunk: 'A shed by the back fence', kind: 'plan', scores: ['0.71', '0.2'], sum: '0.91', summed: true, matchReason: 'Subject Name: shed | Best For Prompt Chunk 1' };
            const side = { text: 'Words', entities: [], chunks: [], chunksText: '', chunksLabel: '└ Chunked' }, host = document.createElement('div');
            host.style.cssText = 'position: fixed; inset: 0; overflow: auto';
            document.body.appendChild(host);
            drawTurn({ headline: '', timestamp: '2026-12-24T12:00:00Z', footer: [], prompt: side, response: side, timeline: { rows: [], stretches: [] },
                packed: { why: '', has: true, text: 'A prompt', instructions: [], instructionsFor: [], memories: [memory], promptChunks: [{ number: 1, text: 'What of the shed?', memories: [memory] }, { number: 2, text: 'And the fence?', memories: [] }] } }, host);
            const at = element => element.getBoundingClientRect(), sum = at(host.querySelector('.number.sum:not(.heading)')), reason = host.querySelector('.reason:not(.named)'), box = at(reason);
            const answer = { says: reason.textContent, right: box.left >= sum.right, beneath: box.top >= sum.bottom, inside: box.right <= at(host.querySelector('.packed')).right + 1,
                headings: [...host.querySelectorAll('.chunk-math > .heading, .chunk-math > .named')].filter(heading => heading.offsetParent).map(heading => heading.textContent.replace('\u00a0', ' ')) };
            host.remove();
            return answer;
        })()`);
    }
    // The Spike: a turn with a whole way through, the one word pressed, and one with no nodes, its lines and what is lit read off the page.
    await size(1322);
    const spike = await evaluate(`(async () => {
        const side = (text, words, chunks) => ({ text, corrected: null, entities: words.map(entity => ({ entity, kind: 'noun' })), chunks: chunks.map(([chunk, key]) => ({ chunk, key, kind: 'statement', tier: 'Bronze' })) });
        const why = share => ({ share, tier: 'Silver' }), shed = 'The shed has a green door', boat = 'The boat is by the dock';
        const turn = { timestamp: '2026-12-24T12:00:00Z', headline: '', prompt: side('Is the shed or the boat (old) green?', ['shed', 'boat'], [['Alex asked about the shed', 'U|1']]), response: side('The shed is.', ['door'], [['Eve says the shed is green', 'E|1']]),
            path: { state: '', matched: [{ word: 'shed', nodes: [{ node: 'shed', tier: 'Silver', score: '1.00' }] }, { word: 'boat', nodes: [{ node: 'boat', tier: 'Bronze', score: '1.00' }] }],
                pulled: [{ node: 'shed', tier: 'Silver', count: 9, words: [0], chunks: [{ words: shed, tier: 'Silver', score: '0.70' }] }, { node: 'boat', tier: 'Bronze', count: 1, words: [1], chunks: [{ words: boat, tier: 'Bronze', score: '0.40' }] }] },
            packed: { has: true, text: '', why: '', promptChunks: [], instructions: ['Be brief'], instructionsFor: ['all'], memories: [{ chunk: shed, kind: 'statement', why: why(0.7) }], notPacked: [{ text: boat, score: 0.4, why: 'under the 0.5 bar' }] },
            made: { memories: [{ tier: 'Silver', chunk: 'The shed is green', kind: 'statement', from: ['U|1', 'E|1'] }, { tier: 'Gold', chunk: 'The shed stays green', kind: 'statement', from: ['E|1'] }],
                nodes: [{ tier: 'Silver', id: 's1', node: 'shed', from: ['shed', 'sheds'] }, { tier: 'Gold', id: 'g1', node: 'the shed', from: ['s1'] }] } };
        const before = $('turnView').innerHTML, host = document.createElement('div');
        host.className = 'flow-view'; host.style.cssText = 'position: fixed; inset: 0; height: 600px';
        document.body.appendChild(host);
        const lines = () => flowShown.links.map(link => link.from + ' > ' + link.to), settled = () => new Promise(resolve => setTimeout(resolve, 60));
        drawFlow(turn, host); await settled();
        const answer = { lines: lines(), drawn: host.querySelectorAll('.flow-line').length, wrong: [...host.querySelectorAll('.flow-line')].filter(line => /NaN|undefined/.test(line.getAttribute('d'))).length,
            boxes: [...host.querySelectorAll('.flow-name')].map(name => name.textContent), marked: [...host.querySelectorAll('.flow-word')].map(word => word.textContent),
            sideways: host.scrollWidth > host.clientWidth, tall: host.scrollHeight > host.clientHeight + 1 };
        const word = host.querySelector('.flow-word');
        word.click();
        answer.lit = [...host.querySelectorAll('.tpill.lit .words')].map(words => words.textContent);
        word.click();
        answer.letGo = !host.querySelector('.following, .lit');
        drawFlow({ ...turn, made: null, path: { state: 'Not Used Yet', matched: [], pulled: [] } }, host); await settled();
        answer.withoutNodes = { says: host.querySelector('[data-box=match]').textContent, lines: lines().filter(line => line.startsWith('prompt:whole > score:')).length };
        drawFlow(null, host);
        answer.none = host.textContent; answer.transcriptsLeftAlone = $('turnView').innerHTML === before;
        host.remove();
        return answer;
    })()`);
    console.log(JSON.stringify({ past, headings, desk, phone, widgets, packed, matched, spike }));
}).then(() => server.close(), error => { console.error(error.stack); process.exitCode = 1; server.close(); }));
