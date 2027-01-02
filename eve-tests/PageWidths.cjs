// Opens every page of the web interface at a phone's width and a desk's, in a real browser with stand-in answers, and prints what a person could not
// reach: a control past the right edge that nothing scrolls to; then walks a phone's Menu and Queue, and
// the Queue's lists as they read themselves again. The folder holds the files as the gateway serves them.
const fs = require('node:fs');
const path = require('node:path');
const http = require('node:http');
const { withBrowser } = require('./HeadlessBrowser.cjs');

const folder = process.argv[2];
const items = ['First thing', 'Second thing'].map((title, index) => ({
    itemId: 'q-' + index, savedAt: '2026-12-24T12:00:00Z', changedAt: '2026-12-24T12:00:00Z', owner: 'me', subject: 'web-interface', title, description: 'What it means', priority: index, status: 'Open', waitsOn: [], recurrence: index ? 'nightly after 2 AM Central' : '' }));
const benchmarks = [{ id: 'a', title: 'Set A', benchmark: 'Sets', description: 'the small one', published: 5, loaded: 5, staged: 5, revision: '7d958f239f45'.repeat(4) },
    { id: 'b', title: 'Set B', benchmark: 'Sets', description: 'the large one', published: 9, loaded: 0, staged: 0, revision: '' }];

function answer(message) {
    if (message.method !== 'tools/call') return {};
    const text = message.params.name === 'get_queue_items' ? JSON.stringify({ you: 'me', items, itemId: 'q-0', history: items.slice(0, 1) }) : message.params.name === 'list_benchmarks' ? JSON.stringify({ benchmarks }) : null;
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

// Signed in, and the charts, grids and tables borrowed from other sites answered for by something that takes any call; and what the page has asked for
// and not been answered yet is counted, so a step waits for its answers however slow the machine.
const before = `
    // The pages say a date's year only when it isn't this year's, and the stand-ins are of 2026, so the page's clock starts on that year's last day.
    const RealDate = Date, behind = RealDate.UTC(2026, 11, 31, 12) - RealDate.now();
    window.Date = class extends RealDate {
        constructor(...given) { super(...(given.length ? given : [RealDate.now() + behind])); }
        static now() { return RealDate.now() + behind; }
    };
    const claims = btoa(JSON.stringify({ name: 'Alex', email: 'alex@example.com', signed_in_from: 'page' }));
    localStorage.setItem('maas.token', 'x.' + claims + '.x');
    const anything = new Proxy(function () {}, { get: (target, name) => name === Symbol.toPrimitive ? () => '' : name === Symbol.iterator ? [][Symbol.iterator].bind([]) : name === 'then' ? undefined : anything,
        set: () => true, has: () => true, apply: () => anything, construct: () => anything });
    window.Chart = window.GridStack = window.agGrid = anything;
    const fetched = window.fetch.bind(window);
    window.callsUnderWay = 0;
    window.fetch = async (...given) => {
        window.callsUnderWay++;
        try { const response = await fetched(...given); await response.clone().text(); return response; }
        finally { setTimeout(() => window.callsUnderWay--); }
    };`;

// The controls of the page shown that lie past the window's right edge with nothing around them that scrolls sideways.
const unreachable = `[...document.querySelectorAll('header button, .page:not([hidden]) :is(button, input, select, textarea, a)')].filter(control => {
    const box = control.getBoundingClientRect();
    if (!box.width || !box.height || box.right <= innerWidth + 1) return false;
    for (let around = control.parentElement; around; around = around.parentElement)
        if (/auto|scroll/.test(getComputedStyle(around).overflowX)) return false;
    return true;
}).map(control => control.id || control.textContent.trim() || control.tagName)`;

// Whatever hangs off a corner here that is cut or lies under something else: scrolled to, each of its four sides must be the thing itself where a person would press it.
const badlyHung = `[...document.querySelectorAll('.page:not([hidden]) :is(.badge-hang, .std[data-information])')].filter(hung => hung.getClientRects().length).filter(hung => {
    hung.scrollIntoView({ block: 'center' });
    const at = hung.getBoundingClientRect(), x = (at.left + at.right) / 2, y = (at.top + at.bottom) / 2;
    return [[x, at.top + 2], [x, at.bottom - 2], [at.left + 2, y], [at.right - 2, y]].some(point => !hung.contains(document.elementFromPoint(...point)));
}).map(hung => hung.dataset.information || hung.textContent.trim())`;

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
    // Opens a page and waits until it has drawn whatever it asked for.
    const showPage = async hash => {
        await evaluate(`location.hash === '#${hash}' || new Promise(resolve => { addEventListener('hashchange', () => setTimeout(resolve), { once: true }); location.hash = '${hash}'; })`);
        await until('callsUnderWay === 0');
    };
    const size = width => send('Emulation.setDeviceMetricsOverride', { width, height: 800, deviceScaleFactor: 1, mobile: false });
    const shows = selector => evaluate(`(element => !!element && element.getClientRects().length > 0)(document.querySelector(${JSON.stringify(selector)}))`);
    const press = selector => evaluate(`document.querySelector(${JSON.stringify(selector)}).click()`);

    await send('Page.addScriptToEvaluateOnNewDocument', { source: before });
    await size(1600);
    await send('Page.navigate', { url: `http://127.0.0.1:${server.address().port}/` });
    await until("document.readyState === 'complete' && !!document.querySelector('#nav a')");

    const past = [], hidden = [];
    for (const width of [320, 390, 1600]) {
        await size(width);
        for (const id of await evaluate('PAGES.map(page => page.id)')) {
            await showPage(id);
            for (const control of await evaluate(unreachable)) past.push(`${width} ${id}: ${control}`);
            for (const hung of await evaluate(badlyHung)) hidden.push(`${width} ${id}: ${hung}`);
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
    await showPage('queue'); phone.push(await seen());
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
    // An item pressed on Active, and the queue read again with every answer held back.
    await evaluate('loadQueue()');
    await until("$('activeNext').queueAnswered === $('activeNext').queueAsked");
    widgets.pressed = await evaluate(`(async () => {
        const rows = () => [...document.querySelectorAll('#activeNext .queue-pill')], chosen = () => [...document.querySelectorAll('#activeNext .chosen .pill-title')].map(title => title.textContent);
        const row = rows()[0], answers = callTool;
        await openQueueDetail('q-0');
        const answer = { sameRow: rows()[0] === row, chosen: chosen(), badges: document.querySelectorAll('#activeNext .item-updated').length };
        callTool = () => new Promise(() => {}); drawQueue();
        answer.whileReading = [$('activeNext').offsetParent !== null, rows().length];
        callTool = answers; $('queueDetailClose').click(); answer.closed = chosen();
        const size = selector => parseFloat(getComputedStyle(document.querySelector(selector)).fontSize);
        answer.keySmaller = size('#queueStates button') < size('#page-queue .toolbar button.std:not(.cassette *)');
        return answer;
    })()`);
    // A key other than Active shows the queue as it was last read, and says when that was.
    await evaluate("queueReadAt = new Date(2026, 0, 5, 7, 8, 9); setQueueState('todo')");
    widgets.toDo = await evaluate("$('headerUpdated').textContent");
    // The places left for a button, a row of keys and a pager, as they stand once the page has loaded, and three of them pressed.
    widgets.buttons = await evaluate(`(async () => {
        const answer = { unfilled: document.querySelectorAll('[data-button], [data-cassette], [data-pager], [data-refresh]').length };
        // A press wired before its button is drawn reaches nothing, so each that can be pressed now has one, but Try, which sends its form.
        answer.pressless = Object.keys(BUTTONS).filter(id => !$(id).onclick && !$(id).disabled && !$(id).hidden);
        const kept = navigator.clipboard, copy = $('logsCopy');
        Object.defineProperty(navigator, 'clipboard', { configurable: true, value: { writeText: async () => {} } });
        document.querySelector('#logsViews [data-view=errors]').click();
        answer.keys = ['Logs', document.querySelector('#logsViews .down').dataset.view];
        document.querySelector('#logsViews [data-view=all]').click();
        answer.pager = [$('rawNewer').textContent, $('rawOlder').textContent];
        await copyWith(copy, 'words'); answer.copy = [copy.textContent];
        await new Promise(resolve => setTimeout(resolve, 1600)); answer.copy.push(copy.textContent);
        answer.icon = !!copy.querySelector('svg.drawn');
        // Of the two in the Try's form, only Try sends it.
        const form = $('spikeSaying'), back = $('spikeBack'), reads = back.onclick, count = () => { answer.sent.push('sent'); };
        answer.sent = [back.hidden]; form.addEventListener('submit', count); back.onclick = null;
        back.click(); answer.sent.push('back'); $('spikeTry').click(); answer.sent.push('try');
        form.removeEventListener('submit', count); back.onclick = reads;
        await openQueueDetail('q-0'); answer.save = $('queueSave').className; $('queueDetailClose').click();
        Object.defineProperty(navigator, 'clipboard', { configurable: true, value: kept });
        return answer;
    })()`);
    // An i on the Node Creation tab, pressed: it opens in the popup, which at a phone's width is the whole window and scrolls no way but down, another key shows another tier, a prompt
    // turned off is left out, and Escape closes it and gives the i the keyboard back; how else the popup closes is the photos' to show.
    widgets.information = await evaluate(`(async () => {
        const answer = {}, panel = $('popup'), answers = callTool, wait = () => new Promise(resolve => setTimeout(resolve, 50));
        callTool = async name => name === 'get_prompts' ? { prompts: [{ name: 'Judge Words', tier: 'Silver Node', inUse: true }, { name: 'Old Words', tier: 'Silver Node', inUse: false }] } : answers(name, {});
        location.hash = 'memory/cache'; await wait(); answer.nothingToExplain = document.querySelectorAll('#page-memory > [data-information]').length;
        location.hash = 'memory/nodes'; await wait();
        const pressed = document.querySelector('#page-memory > [data-information]'); pressed.focus(); pressed.click(); await wait();
        { const i = pressed.getBoundingClientRect(), page = $('page-memory').getBoundingClientRect(); answer.hangs = [i.left < page.right && i.right > page.right - 1, i.top < page.bottom && i.bottom > page.bottom, i.right <= innerWidth]; }
        answer.opened = [$('popupName').textContent, panel.open];
        panel.querySelector('[data-picture="Silver Node"]').click(); await wait();
        answer.prompts = [...panel.querySelectorAll('.rule-box .rule-lines')][2].textContent;
        callTool = answers;
        return answer;
    })()`);
    for (const type of ['keyDown', 'keyUp']) await send('Input.dispatchKeyEvent', { type, key: 'Escape', code: 'Escape', windowsVirtualKeyCode: 27 });
    await until("!$('popup').open && !$('popupInside').innerHTML");
    widgets.information.back = await evaluate("[document.activeElement.dataset.information, location.hash]");
    await size(390);
    widgets.information.phone = await evaluate(`(() => { openInformation('Gold Chunk'); const panel = $('popup'), at = panel.getBoundingClientRect();
        const answer = [at.width === innerWidth, at.height === innerHeight, panel.scrollWidth <= panel.clientWidth]; panel.close(); return answer; })()`);
    // Raw: what is found is listed with its words marked, one pressed opens whole, and from there it opens on the tab that draws it, by its id.
    widgets.raw = {};
    for (const [name, width] of [['desk', 1322], ['phone', 390]]) {
        await size(width);
        await showPage('memory/cache');
        widgets.raw[name] = await evaluate(`(async () => {
            const kept = callTool, asked = [], wait = () => new Promise(resolve => setTimeout(resolve, 60)), at = '2026-12-22T20:00:00Z', id = '0123456789abcdef0123456789abcdef', far = 'We spoke of the weather for a good long while before anybody said a word about it. '.repeat(3);
            const row = more => ({ Timestamp: at, TurnId: id, Place: '7', Prompt: '', Response: '', Pasted: '', PastedLength: '0', Remembered: '', ...more });
            const rows = [row({ Prompt: far + 'Is the <b>Shed</b> green?', Response: 'The shed\u2019s door is.' }), row({ Prompt: 'Is it green?', Response: 'It is.', Remembered: 'The shed is green' }), row({ Prompt: 'Read this', Response: 'Done. '.repeat(200), Pasted: 'a shed', PastedLength: '900' })];
            callTool = async (tool, given) => {
                asked.push([tool, given]);
                if (tool === 'get_transcript_turn') return { message: 'No stand-in' };
                if (given.search === id) return { rows: [row({ Pasted: 'All of it, a shed and more' })] };
                return given.search === 'nothing' ? { rows: [], words: ['nothing'], total: 0 } : { rows, words: given.search ? ['green', 'shed'] : [], day: given.search ? '2026-12-22' : null, total: given.search ? 53 : 1200, more: true };
            };
            location.hash = 'memory/raw'; await wait();
            const box = $('rawSearch'), list = $('rawList'), popup = $('popup'), type = async words => { box.value = words; box.dispatchEvent(new Event('change', { bubbles: true })); await wait(); };
            const answer = { ready: document.activeElement === box, all: [$('rawStatus').textContent, list.querySelectorAll('mark').length] };
            await type('green shed December 22');
            const drawn = [...list.querySelectorAll('.raw-row')], shade = each => getComputedStyle(each).backgroundColor;
            answer.found = [$('rawStatus').textContent, drawn.map(each => [...each.querySelectorAll('mark')].map(mark => mark.textContent).join()).join(' / ')];
            answer.starts = [list.querySelector('.raw-Prompt').textContent.startsWith('… '), list.querySelector('.raw-Prompt').textContent.includes('<b>')];
            answer.shaded = shade(drawn[0]) !== shade(drawn[1]) && shade(drawn[0]) === shade(drawn[2]);
            answer.fits = [list.scrollWidth <= list.clientWidth, Math.max(...drawn.map(each => each.offsetHeight)) < 220];
            drawn[2].click(); await wait();
            answer.whole = [popup.querySelector('.raw-Pasted').textContent, popup.querySelector('.raw-Response').textContent.length, popup.querySelector('.raw-Pasted mark').textContent, popup.scrollWidth <= popup.clientWidth];
            const clipboard = navigator.clipboard; let copied = '';
            Object.defineProperty(navigator, 'clipboard', { configurable: true, value: { writeText: async text => { copied = text; } } });
            popup.querySelector('[data-rawcopy]').click(); await wait(); Object.defineProperty(navigator, 'clipboard', { configurable: true, value: clipboard });
            answer.copied = copied.split(':\\n').slice(0, 3).map(each => each.split('\\n').pop()).join();
            answer.keys = [...popup.querySelectorAll('#popupFoot button')].map(key => key.textContent).join();
            popup.querySelector('[data-rawopen=chunks]').click(); await wait();
            answer.opened = [location.hash, popup.open, JSON.stringify(asked.at(-1)[1])];
            spikeMore = true; $('spikeOlder').click(); await wait(); answer.older = JSON.stringify(asked.at(-1)[1]);
            spikePage = 0; spikeNewest = true; spikeMore = false;
            location.hash = 'memory/raw'; await wait(); await type('nothing'); answer.none = [$('rawStatus').textContent, list.textContent];
            callTool = kept; box.value = ''; list.innerHTML = '';
            return answer;
        })()`);
    }
    await size(1322);
    // Benchmarks with two sets, on a phone and a desk: each badge hangs whole and clear of the box after it, and a press on a set's box ticks it, which readies the steps.
    await showPage('benchmarks');
    widgets.benchmarks = { says: await evaluate("[...document.querySelectorAll('.set-card')].map(card => card.innerText.replace(/\\s+/g, ' ').trim())") };
    for (const width of [390, 1322]) {
        await size(width);
        for (const hung of await evaluate(badlyHung)) hidden.push(`${width} benchmarks: ${hung}`);
        for (const wrong of await evaluate("[...document.querySelectorAll('.set-card')].filter(card => card.nextElementSibling && card.querySelector('.badge-hang').getBoundingClientRect().bottom > card.nextElementSibling.getBoundingClientRect().top || card.scrollWidth > card.clientWidth + 5).map(card => card.innerText)")) hidden.push(`${width} set: ${wrong}`);
    }
    widgets.benchmarks.pressed = await evaluate(`(() => { const card = document.querySelectorAll('.set-card')[1], ready = () => [card.querySelector('input').checked, !document.querySelector('#benchmarkSets [data-step]').disabled];
        const answer = [ready()]; card.querySelector('.name').click(); answer.push(ready()); card.querySelector('.name').click(); answer.push(ready()); return answer; })()`);
    // Pending Approval pressed: the first press on what cannot be undone only asks for a second, and Approve All leaves it alone.
    widgets.waitingAsks = await evaluate(`(async () => {
        const host = document.createElement('div');
        const own = [...document.querySelectorAll('#waitingAsks, #waitingAsksStatus')].map(element => [element, element.id]);
        own.forEach(([element]) => element.id = '');
        host.innerHTML = '<span id="waitingAsksStatus"></span><div id="waitingAsks"></div>';
        document.body.appendChild(host);
        const waiting = [{ id: 'one', undone: true, inApproveAll: true }, { id: 'two', undone: true, inApproveAll: true }, { id: 'erase', undone: false, inApproveAll: false }].map(ask => ({ ...ask, says: 'Do ' + ask.id, action: 'purge_data', input: {}, askedAt: '2026-12-24T12:00:00Z' }));
        const all = { words: 'Approve 2 of 3', why: 'The other needs its own press', enabled: true };
        const pressed = [], kept = callTool, button = selector => host.querySelector(selector), settled = () => new Promise(resolve => setTimeout(resolve, 50));
        callTool = async (name, given) => { if (name === 'get_waiting_asks') return { asks: waiting, approveAll: all }; pressed.push(given.id + ' ' + given.yes); return { done: true }; };
        waitingAsks = waiting; approveAll = all; drawWaitingAsks('');
        const answer = { all: [button('#waitingAsksStatus button').textContent, button('#waitingAsksStatus button').title] };
        button('[data-ask=erase] [data-yes]').click(); await settled();
        answer.first = [button('[data-ask=erase] [data-yes]').textContent, pressed.length];
        button('[data-ask=erase] [data-yes]').click(); answer.held = [...host.querySelectorAll('button')].every(each => each.disabled); await settled();
        button('[data-ask=one] [data-no]').click(); await settled();
        button('#waitingAsksStatus button').click(); await settled();
        callTool = kept; host.remove(); own.forEach(([element, id]) => element.id = id);
        return { ...answer, pressed };
    })()`);
    // Packing's switches pressed: one saves alone at its press and leaves a slider not yet saved where it was put, one refused or failed goes back and says why, and
    // while one saves none takes a press.
    widgets.switches = await evaluate(`(async () => {
        const kept = callTool, sent = [], wait = () => new Promise(resolve => setTimeout(resolve, 20)), box = $('packingSettings');
        const setting = (key, value, more) => ({ key, name: key, value, least: 0, most: 1, step: 1, meaning: '', percent: false, historyName: key, savedAt: null, source: '', control: 'switch', ...more });
        const settings = [setting('padding', 1, { most: 3, control: 'slider' }), setting('through', 0), setting('gold', 0)];
        let failing = false;
        callTool = async (tool, given) => { sent.push(given); await wait(); if (failing) throw new Error('No answer');
            if (given.gold) return { saved: false, message: 'Its own press' }; Object.entries(given).forEach(([key, value]) => settings.find(each => each.key === key).value = value); return { saved: true, settings, rules: [] }; };
        drawEnrichSettings({ settings: settings.map(each => ({ ...each })), rules: [] });
        const one = key => box.querySelector('[data-setting=' + key + ']'), says = key => one(key).closest('.callout').querySelector('.setting-says').textContent, slider = box.querySelector('input'), settled = () => new Promise(resolve => setTimeout(resolve, 100));
        const answer = { drawn: [box.querySelectorAll('[role=switch]').length, box.querySelectorAll('input[type=range]').length] };
        slider.value = 3; one('through').closest('label').firstChild.click(); one('gold').click(); await settled();
        answer.saved = [JSON.stringify(sent), switchOn(one('through')), switchOn(one('gold')), says('through'), box.querySelector('input').value];
        one('gold').click(); await settled(); answer.refused = [switchOn(one('gold')), says('gold')];
        failing = true; one('through').click(); await settled(); answer.failed = [switchOn(one('through')), says('through')];
        callTool = kept; box.innerHTML = '';
        return answer;
    })()`);
    // The Prompts page pressed: each prompt is one line until it is opened, what is typed in one outlives another being moved and is tried beside the saved words, and one called something else keeps its key.
    widgets.prompts = {};
    for (const [name, width] of [['desk', 1600], ['phone', 390]]) {
        await size(width);
        widgets.prompts[name] = await evaluate(`(async () => {
            const host = document.createElement('div'), page = document.getElementById('configurePrompts'), home = page.parentNode, kept = callTool, sent = [], reads = [], version = (version, words, more) => ({ version, words, savedAt: '2027-01-01T05:00:00Z', because: '', out: [], in: [], ...more });
            host.style.cssText = 'position: fixed; inset: 0; overflow: auto'; document.body.appendChild(host); host.appendChild(page); page.hidden = false;
            const prompt = (name, tier, position, more) => ({ name, group: tier.split(' ')[0], tier, position, does: 'Does a thing.', also: [], size: 'Small', length: 2, words: name + ' words', adds: '', cost: null, changeable: true, inUse: true, tried: true, key: name, job: tier === 'Bronze Chunk' ? 'chunk' : null, tierDoes: 'Does ' + tier + '.',
                movable: true, sized: tier === 'Silver Chunk', saved: { version: 1, savedAt: '2026-12-29T06:00:00Z', savedBy: 'deploy', because: '' }, ...more });
            const rows = [prompt('Listen', 'Bronze Chunk', 10), prompt('Find', 'Silver Chunk', 10), prompt('Write', 'Silver Chunk', 20), prompt('Check', 'Silver Chunk', 30, { inUse: false, tried: false }), prompt('Judge', 'Team', 0, { changeable: false }), prompt('Listen Again', 'Team', 0, { changeable: false, job: 'chunk' }), prompt('Gone', 'Team', 0, { changeable: false, paused: true })];
            const one = name => rows.find(each => each.name === name);
            callTool = async (tool, given) => {
                if (tool === 'get_prompts') reads.push(given.name); else sent.push([tool, given]);
                if (tool === 'set_prompt') { const { name, newName, ...more } = given, row = one(name); if (newName === 'Listen') return { saved: false, message: 'Another prompt is named Listen' }; Object.assign(row, more, newName ? { name: newName } : {}); return { saved: true, message: 'Saved', prompts: [{ ...row }] }; }
                if (tool === 'set_model') { rows.filter(each => each.job === given.job).forEach(each => each.size = given.size); return { message: 'Saved' }; }
                if (tool === 'get_prompts') return { prompts: rows, history: given.name !== 'Find' ? [version(1, given.name, { savedBy: 'deploy', because: 'The words eve was built with' })]
                    : [version(3, 'New line', { savedBy: 'eve', because: 'Moved to place 20' }), version(2, 'New line', { savedBy: 'eve', passedBy: 'pe passed it, as eve told it', because: 'Clearer', out: ['Old <b>line</b>'], in: ['New line'] }), version(1, 'Old <b>line</b>', { savedBy: 'deploy' })] };
                const unsaved = JSON.parse(given.unsaved).Write;
                return { done: true, message: 'One', silver: [], graph: { nodes: [], wrong: [], unread: [], message: '' }, prompts: [], calls: ['Listen', 'Write'].map(name => ({ key: name + (name === 'Write' && unsaved || ''), prompt: name, given: 'given', gave: 'gave', error: '', cost: 0.001, milliseconds: 1000,
                    chunks: name === 'Write' ? [{ kind: 'plan', words: unsaved || 'A <b>shed</b>' }] : [], rest: name === 'Write' ? '' : 'missing key fact' })) };
            };
            const step = name => { const tab = promptTabOf(promptOf(name)); if (tab !== promptTab) openPromptTab(tab); return stepElement(name); }, wait = () => new Promise(resolve => setTimeout(resolve, 20)), seen = element => !!element && element.offsetHeight > 0;
            const press = async (name, key) => { if (key !== 'use' && !step(name).querySelector('.prompt-keys')) step(name).querySelector('.prompt-name').click(); step(name).querySelector('[data-press=' + key + ']').click(); await wait(); };
            const gave = name => step(name).querySelector('[data-side=gave]'), box = element => element.getBoundingClientRect();
            Object.keys(stepStates).forEach(name => delete stepStates[name]); tryLanes = [];
            drawPrompts(rows.map(each => ({ ...each })));
            openPromptTab('Silver');
            // Folded, nothing of a prompt is seen but its line, every line is as tall as the next and its columns stand under one another, and every second one is shaded.
            const lines = [...page.querySelectorAll('.prompt-line')], shade = name => getComputedStyle(step(name)).backgroundColor;
            const answer = { folded: [lines.length, lines.every(line => !seen(line.nextElementSibling)), new Set(lines.map(line => Math.round(box(line).height))).size, new Set(lines.map(line => Math.round(box(line.querySelector('.prompt-cost')).right))).size, shade('Find') !== shade('Write') && shade('Find') === shade('Check')], tabs: [...document.querySelectorAll('#promptTabs [data-tab]')].map(tab => { tab.click(); return [...page.querySelectorAll('.prompt-name')].map(name => name.textContent).join() + (document.getElementById('promptTry').hidden ? '' : '+'); }) };
            await press('Write', 'versions'); await press('Write', 'cancel');
            const alone = step('Write').querySelector('[data-side=words]'); answer.alone = [Math.round(box(alone).width) === Math.round(box(alone.parentElement).width), page.textContent.includes('What it gave') && [...page.querySelectorAll('[data-side=answer]')].some(seen)];
            await press('Write', 'edit');
            const field = step('Write').querySelector('textarea');
            field.value = 'New words'; field.dispatchEvent(new Event('input', { bubbles: true }));
            await press('Check', 'up'); await press('Check', 'up');
            answer.order = [...document.querySelectorAll('#promptSteps [data-prompt]')].map(each => each.dataset.prompt).join();
            answer.typed = step('Write').querySelector('textarea').value;
            await press('Listen', 'use'); answer.warned = [step('Listen').querySelector('.says').textContent.includes('Press the switch again'), switchOn(step('Listen').querySelector('[role=switch]')), seen(step('Listen').querySelector('.prompt-keys'))]; await press('Listen', 'copy');
            // The clipboard answers in its own time, and what it says takes the warning's place.
            for (const last = Date.now() + 5000; !/copied/i.test(step('Listen').textContent) && Date.now() < last;) await new Promise(resolve => setTimeout(resolve, 20));
            await press('Listen', 'use'); answer.sure = one('Listen').inUse; await press('Check', 'use'); answer.turnedOn = [sent.at(-1)[1].inUse, switchOn(step('Check').querySelector('[role=switch]'))]; await press('Check', 'use');
            document.getElementById('tryWords').value = 'A shed'; await press('Write', 'try');
            answer.tried = sent.filter(([tool]) => tool === 'try_prompts').map(([, given]) => given.unsaved);
            answer.pills = [...gave('Write').querySelectorAll('.tpill > .words')].map(each => each.textContent);
            answer.plain = gave('Listen').textContent.includes('missing key fact') && gave('Listen').textContent.includes('The same for both') && !gave('Listen').querySelector('.tpill');
            await press('Write', 'save');
            answer.saved = [sent.at(-1)[1].words, sent.at(-1)[1].readVersion, 'because' in sent.at(-1)[1], step('Write').querySelector('textarea') === null];
            // Words with every mark that could be tidied, drawn, run or fetched: what is saved is what was typed, and what is shown holds each character.
            const typed = '# Rules  \\n\\n1. <turn> \u2014 "a"\\n   - [the person\\'s name]\\n<img src=x onerror="window.ran = 1"><scr' + 'ipt>window.ran = 1</scr' + 'ipt>[a](https://example.com) ![b](https://example.com/b.png)\\n\\n| a | b |\\n| --- | --- |\\n| <examples> | 2 |\\n';
            await press('Write', 'edit');
            const again = step('Write').querySelector('textarea');
            again.value = typed; again.dispatchEvent(new Event('input', { bubbles: true }));
            const side = name => step('Write').querySelector('[data-side=' + name + ']'), shown = side('preview').querySelector('.as-read');
            answer.preview = [!side('preview').hidden, box(side('preview')).left > box(side('words')).left, box(side('preview')).top > box(side('words')).top];
            await press('Write', 'save');
            const read = side('words').querySelector('.as-read');
            answer.exact = [sent.at(-1)[1].words === typed, shown.innerHTML === read.innerHTML];
            answer.safe = [['<turn>', "[the person's name]", '<img src=x', '<script>', '[a](https://example.com)', '![b]', '<examples>'].every(each => read.textContent.includes(each)), read.querySelectorAll('img, script, a').length, window.ran === undefined, read.querySelectorAll('td').length];
            // Called something else, it sends that alone, is still the same prompt with what a try said of it, and a name that is taken leaves what was typed.
            const rename = async name => { await press('Write', 'edit'); const called = step('Write').querySelector('[data-typed=name]'); called.value = name; called.dispatchEvent(new Event('input', { bubbles: true })); await press('Write', 'save'); };
            await rename('Listen'); answer.taken = [step('Write').querySelector('[data-typed=name]').value, step('Write').querySelector('.says').textContent]; await press('Write', 'cancel');
            await rename('Write Memory'); answer.renamed = [Object.keys(sent.at(-1)[1]).join(), step('Write').querySelector('.prompt-name').textContent, gave('Write').querySelectorAll('.tpill').length, promptCalled('Silver Chunk', 'Write')];
            // A size of a job's is its every prompt's, wherever each is shown.
            const choose = step('Listen').querySelector('[data-size]'); choose.value = 'Large'; choose.dispatchEvent(new Event('change', { bubbles: true })); await wait();
            answer.sized = [sent.filter(([tool]) => tool === 'set_model').map(([, given]) => given.job + ' ' + given.size).join(), [...promptSteps, ...promptList].filter(each => each.size === 'Large').map(each => each.name).join()];
            const [left, right] = ['words', 'answer'].map(name => box(side(name))); answer.beside = left.top === right.top && left.height === right.height; answer.beneath = right.top > left.bottom;
            answer.past = [...page.querySelectorAll('button, select, input, textarea')].filter(each => !each.closest('.tabs') && box(each).right > innerWidth + 1).length;
            // Opened, a prompt says over its words on whose word they were saved and what came and went, by the version that gave it them and not one that only moved it, read once; what a try can't run yet has a band of its own.
            one('Find').words = 'New line'; rows.splice(1, 0, prompt('Tin Node', 'Tin Node', 10, { inUse: false, movable: false, tried: false }));
            Object.keys(stepStates).forEach(name => delete stepStates[name]); reads.length = 0; drawPrompts(rows.map(each => ({ ...each })));
            const said = name => step(name).querySelector('.prompt-changed').textContent.replace(savedStamp('2027-01-01T05:00:00Z'), 'AT');
            step('Find').querySelector('.prompt-name').click(); await wait(); await press('Find', 'edit'); await press('Find', 'cancel');
            answer.changed = [said('Find'), reads.join(), page.querySelectorAll('.prompt-changed b b').length];
            step('Tin Node').querySelector('.prompt-name').click(); await wait(); answer.changed.push(said('Tin Node'));
            const clipboard = navigator.clipboard.writeText; navigator.clipboard.writeText = async text => { answer.copied = text; }; promptOf('Find').adds = 'JSON alone'; await press('Find', 'copy'); navigator.clipboard.writeText = clipboard;
            answer.bands = ['Tin', 'Bronze'].map(tab => { openPromptTab(tab); return [...page.querySelectorAll('#promptSteps .tier-band')].map(band => band.querySelector('.tier-name').textContent + ' ' + band.className.split(' ').at(-1)).join(); });
            callTool = kept; page.hidden = true; home.appendChild(page); host.remove();
            return answer;
        })()`);
    }
    // What makes no memory: an old link to its tab lands on the page it moved to, its rows open and take a size there, and a press on another tab of that page shows that one alone.
    widgets.heldPrompts = await evaluate(`(async () => {
        const kept = callTool, sent = [], all = {}, wait = () => new Promise(resolve => setTimeout(resolve, 60));
        const held = (name, group, more) => ({ name, key: name, group, does: 'Does a thing.', also: [], size: 'Small', length: 2, words: name + ' words', adds: '', cost: null, changeable: false, job: 'judging', ...more });
        const rows = [held('Listen', 'Bronze'), held('Manage', 'Team', { job: 'managing' }), held('Gone', 'Team', { paused: true }), held('Answer', 'Evaluations', { job: null }), held('Judge', 'Evaluations'), held('Note', 'Evaluations')];
        callTool = async (tool, given) => { if (tool === 'set_model') { sent.push(given.job + ' ' + given.size); rows.filter(each => each.job === given.job).forEach(each => each.size = given.size); return { message: 'Saved' }; }
            if (tool === 'get_prompts') return { prompts: rows }; if (tool === 'get_models') return { sizes: [{ size: 'Small', name: 'Claude Little 1', inputPerMillion: 1, outputPerMillion: 5 }] }; throw new Error('No stand-in'); };
        const shown = id => [...document.querySelectorAll('#page-' + id + ' > .page-part')].filter(part => part.offsetHeight > 0);
        for (const [link, id] of [['prompts/Team', 'activity'], ['prompts/evaluations', 'evaluations']]) {
            location.hash = link; await wait();
            const [part, ...others] = shown(id), names = () => [...part.querySelectorAll('.prompt-name')].map(name => name.textContent).join();
            const one = all[id] = { at: location.hash, others: others.length, names: names(), sizes: part.querySelector('.model-sizes').textContent };
            part.querySelector('[data-open]').click(); one.opened = [part.querySelector('.prompt-box').offsetHeight > 0, !part.querySelector('[data-press=edit]')];
            const choose = part.querySelector('[data-size]'); choose.value = 'Large'; choose.dispatchEvent(new Event('change', { bubbles: true })); await wait();
            one.sized = [sent.at(-1), part.querySelector('[data-prompts-status]').textContent, [...part.querySelectorAll('[data-size]')].map(each => each.value).join()];
            document.querySelector('#page-' + id + ' [data-tab]').click(); await wait(); one.back = [location.hash, shown(id).length, part.hidden];
        }
        // Tin has an address of its own, Bronze is what opens without one, a tab pressed takes its name into the address, and the models' legend stands at the foot of the page.
        all.tabs = []; for (const link of ['prompts/Tin', 'prompts', 'prompts/Nothing']) { location.hash = link; await wait(); all.tabs.push(document.querySelector('#promptTabs .current').dataset.tab); }
        document.querySelector('#promptTabs [data-tab=Gold]').click(); await wait(); { const part = $('configurePrompts'), legend = part.querySelector('.model-sizes'); all.tabs.push(location.hash, legend === part.lastElementChild && Math.abs(legend.getBoundingClientRect().bottom - part.getBoundingClientRect().bottom) < 2); }
        location.hash = 'activity/nothing'; await wait(); all.unknown = shown('activity').map(part => part.id).join();
        callTool = kept; Object.keys(stepStates).forEach(name => delete stepStates[name]);
        return all;
    })()`);
    // Photos: Hearth's pictures arrive a page at a time, one eve has words for on its own card, and one pressed opens over the page, which stays as it is.
    await evaluate(`(() => {
        const tall = Object.assign(document.createElement('canvas'), { width: 270, height: 360 }), dot = tall.toDataURL('image/jpeg').split(',')[1], at = '2026-12-01T00:00:00Z';
        window.asked = [];
        callTool = async (name, args) => {
            window.asked.push(name + ' ' + (args.page || args.name || ''));
            if (name === 'find_photos') return { photos: [{ photoId: 'p', name: 'Lake Day', people: [], pets: ['Rex'], place: '', taken: '', description: 'Rex swims', savedAt: at, storedIn: 'Hearth', keptAt: 'Photos/lake.jpg' },
                { photoId: 'q', name: 'Old Barn', people: ['Alex'], pets: [], place: 'Oslo', taken: '2025-07-04T00:00:00Z', takenSureness: 'About', description: 'A long day at the barn. '.repeat(20), savedAt: at, storedIn: 'Hearth', keptAt: 'barn.jpg' },
                { photoId: 'r', name: 'Lost', people: [], pets: [], place: '', taken: '2025-07', description: 'Gone', savedAt: at, storedIn: 'Hearth', keptAt: 'gone.jpg' }] };
            if (args.name === 'gone.jpg') return { answered: true, answer: { refused: 'Hearth has no picture of that name' } };
            if (name === 'get_hearth_photo') return { answered: true, answer: { name: args.name, picture: dot + 'AAAA' } };
            return { answered: true, answer: args.page === 1 ? { photos: [{ name: 'lake.jpg', changed: at, taken: '', picture: dot }, { name: '<b>.heic', changed: at, why: 'Not drawn' }], pages: 2, through: 2, held: 3 }
                : { photos: [{ name: 'dock.jpg', changed: at, taken: '2026-11-02T08:30:00', picture: dot }], pages: 2, through: 3, held: 3 } };
        };
        location.hash = 'photos';
    })()`);
    const status = "$('photosStatus').textContent";
    await until(`${status}.endsWith('2 of 3') && $('photoCards').textContent.includes('no picture of that name')`);
    const photos = { first: await evaluate("[...document.querySelectorAll('#photoCards .photo')].map(card => [card.querySelector('img').hidden, card.querySelector('.photo-why').textContent])") };
    photos.words = await evaluate("[...document.querySelectorAll('#photoCards figcaption')].map(words => [...words.children].map(line => line.textContent.slice(0, 40)).join(' / '))");
    photos.sizes = await evaluate("new Set([...document.querySelectorAll('#photoCards .photo')].map(card => [card.offsetWidth, card.offsetHeight].join())).size");
    await press('#photosMore');
    await until(`${status}.endsWith('3 of 3')`);
    photos.status = await evaluate(status);
    photos.more = await shows('#photosMore');
    photos.last = await evaluate("document.querySelector('#photoCards .photo:last-child figcaption').textContent");
    // What each word is drawn at beside the page's own two small sizes, and how far the words' middle is from the middle of the white they stand in.
    photos.looks = await evaluate(`(() => {
        const card = document.querySelector('#photoCards .photo'), sized = words => getComputedStyle(words).fontSize, probe = document.body.appendChild(document.createElement('i'));
        const role = name => { probe.style.fontSize = 'var(--font-' + name + ')'; return sized(probe); }, small = role('small'), extraSmall = role('extra-small'); probe.remove();
        const others = [...document.querySelectorAll('#photoCards figcaption > div:not(.photo-name), #photoCards .photo-why')];
        const middles = [...document.querySelectorAll('#photoCards .photo')].map(each => { const lines = [...each.querySelectorAll('figcaption > div')].map(line => line.getBoundingClientRect()), foot = each.querySelector('.photo-frame').getBoundingClientRect().bottom; return Math.abs((lines[0].top + lines.at(-1).bottom) / 2 - (foot + each.getBoundingClientRect().bottom) / 2); });
        return { white: getComputedStyle(card).backgroundColor, name: sized(card.querySelector('.photo-name')) === small, others: others.every(each => sized(each) === extraSmall), centered: getComputedStyle(card.querySelector('figcaption')).textAlign === 'center' && middles.every(off => off <= 1) };
    })()`);
    const cards = "JSON.stringify([...document.querySelectorAll('#photoCards .photo')].map(card => { const at = card.getBoundingClientRect(); return [at.left, at.top, at.width, at.height]; }))", lay = await evaluate(cards);
    const last = '#photoCards .photo:last-child img', open = async () => { await press(last); await until("$('popup').open && $('popup').querySelector('img').src.endsWith('AAAA')"); };
    await open();
    photos.opened = await evaluate(`(() => { const at = $('popup').getBoundingClientRect(), photo = $('popup').querySelector('.photo'), wide = photo.querySelector('.photo-frame').getBoundingClientRect();
        return { words: photo.querySelector('figcaption').textContent, still: ${cards} === ${JSON.stringify(lay)}, small: !document.querySelector(${JSON.stringify(last)}).src.endsWith('AAAA'), whole: Math.abs(wide.width / wide.height - 270 / 360) < .02,
            fits: at.left >= 0 && at.top >= 0 && at.right <= innerWidth && at.bottom <= innerHeight && $('popup').scrollHeight <= $('popup').clientHeight + 1, larger: wide.height > document.querySelector('#photoCards .photo-frame').offsetHeight }; })()`);
    await press('#popupClose');
    await until("!$('popup').open && !$('popupInside').innerHTML");
    const closed = [true];
    await open();
    for (const type of ['keyDown', 'keyUp']) await send('Input.dispatchKeyEvent', { type, key: 'Escape', code: 'Escape', windowsVirtualKeyCode: 27 });
    await until("!$('popup').open"); closed.push(true);
    await open();
    closed.push(await evaluate("(() => { const down = at => at.dispatchEvent(new PointerEvent('pointerdown', { bubbles: true })); down($('popup').querySelector('figcaption')); const held = $('popup').open; down($('popup')); return held && !$('popup').open; })()"));
    photos.closed = closed;
    photos.chosen = await evaluate(`(() => { let asked = 0; const file = $('photoFile'), said = [$('photoChosen').textContent], choose = event => { asked++; event.preventDefault(); };
        file.addEventListener('click', choose); $('photoChoose').click(); file.removeEventListener('click', choose);
        const held = new DataTransfer(); held.items.add(new File(['x'], 'lake.jpg')); file.files = held.files; file.dispatchEvent(new Event('change')); said.push($('photoChosen').textContent, String(asked)); file.value = ''; sayPhotoChosen(); return said; })()`);
    photos.spilling = await evaluate("[...document.querySelectorAll('#photoCards .photo')].filter(card => card.scrollHeight > card.clientHeight + 1).length");
    photos.asked = await evaluate("asked.filter(each => each.includes('hearth'))");
    // The Spike: a turn with a whole way through, the one word pressed, and one with no nodes, its lines and what is lit read off the page.
    await size(1322);
    const spike = await evaluate(`(async () => {
        const side = (text, words, chunks) => ({ text, corrected: null, entities: words.map(entity => ({ entity, kind: 'noun' })), chunks: chunks.map(([chunk, key]) => ({ chunk, key, kind: 'statement', tier: 'Bronze' })) });
        const why = share => ({ share, tier: 'Silver' }), shed = 'The shed has a green door', boat = 'The boat is by the dock';
        const turn = { timestamp: '2026-12-24T12:00:00Z', headline: '', times: { embed: 300, words: 280, match: 220, query: 3600, pack: 9 }, averages: { embed: 340, words: 310, match: 190, query: 3400, pack: 12, response: 14250, bronzeNode: 0, bronzeChunk: 6200 }, prompt: { ...side('Is teh shed or the boat (old) in Oslo green?', ['shed', 'boat', 'Oslo'], [['Alex asked about the shed', 'U|1']]), corrected: { state: '', fixes: ['teh → the'], parts: [{ text: 'Is ', changed: false }, { text: 'the', changed: true }, { text: ' shed or the boat (old) in Oslo green?', changed: false }] } }, response: side('The shed is.', ['door'], [['Eve says the shed is green', 'E|1']]),
            path: { state: '', line: 0.7, matched: [{ word: 'shed', nodes: [{ node: 'shed', tier: 'Silver', score: '1.00', said: 0, behind: ['shed', 'sheds'] }, { node: 'boat', tier: 'Bronze', score: '0.72', said: 3, behind: [] }] }, { word: 'boat', nodes: [{ node: 'boat', tier: 'Bronze', score: '1.00', said: 3, behind: [] }] }],
                pulled: [{ node: 'shed', tier: 'Silver', count: 9, words: [0], chunks: [{ words: shed, tier: 'Silver', score: '0.70', inPlaceOf: [0, 3], leftOut: [0, 1] }] }, { node: 'boat', tier: 'Bronze', count: 1, words: [1], chunks: [{ words: boat, tier: 'Bronze', score: '0.40' }] }] },
            packed: { has: true, text: '', whole: '#1, The shed has a green door', why: 'One was packed when it scored at least 0.50 and well over the rest, two standard deviations above their average, 5 at most.', promptChunks: [], instructions: ['Be brief'], instructionsFor: ['all'], memories: [{ chunk: shed, kind: 'statement', why: why(0.7) }], notPacked: [{ text: 'The boat is by…', score: 0.4, why: 'under the 0.5 bar', tier: 'Bronze' }] },
            made: { memories: [{ tier: 'Silver', chunk: 'The shed is green', kind: 'statement', from: ['U|1', 'E|1'] }, { tier: 'Gold', chunk: 'The shed stays green', kind: 'statement', from: ['E|1'] }],
                nodes: [{ tier: 'Silver', id: 's1', node: 'shed', from: ['shed', 'sheds'] }, { tier: 'Silver', id: 's2', node: 'oslo', from: ['oslo'] }, { tier: 'Gold', id: 'g1', node: 'the shed', from: ['s1'] }] } };
        const host = document.createElement('div');
        host.className = 'flow-view'; host.style.cssText = 'position: fixed; inset: 0; height: 600px';
        document.body.appendChild(host);
        // The page draws its lines again a frame after what it hears, so each wait ends on a frame, and an opening one only once every line is there: a fixed time was too short on a slow machine.
        const frame = () => new Promise(resolve => requestAnimationFrame(resolve));
        // Every time each drawing writes, wherever it writes one, so one written another way than the rest is found.
        const layOut = layFlow, writes = [], oddTimes = of => of.querySelectorAll('.flow-foot, .flow-prompt > summary, .flow-table td, .label, .legend span, .idle, .step, [data-took]').forEach(each => writes.push(...[each.textContent, each.title, each.dataset.took || ''].join(' | ').match(/[\\d.,]+ ?(?:ms|s|seconds)(?![a-z])/g) || []));
        layFlow = (...given) => { layOut(...given); oddTimes(host); };
        const open = async () => { host.querySelectorAll('.flow-dropped').forEach(each => { each.open = true; }); for (const until = performance.now() + 5000; drawn() !== lines().length && performance.now() < until;) await frame(); };
        const lines = () => flowShown.links.filter(link => !link.inside).map(link => link.from + ' > ' + link.to), settled = () => new Promise(resolve => setTimeout(resolve, 60)).then(frame);
        const names = () => [...host.querySelectorAll('.flow-name')].map(name => name.textContent), drawn = () => host.querySelectorAll('.flow-line:not(.tail)').length, pills = () => [...host.querySelectorAll('.tpill.lit .words')].map(words => words.textContent);
        const wrong = () => [...host.querySelectorAll('.flow-line')].filter(line => /NaN|undefined/.test(line.getAttribute('d'))).length;
        const feet = () => [...host.querySelectorAll('.flow-box')].map(box => { const foot = box.querySelector('.flow-foot'); return box.dataset.box + ': ' + (!foot ? 'none' : foot.textContent + (foot.classList.contains('joined') ? ' <' : '') + (foot.classList.contains('joins') ? ' >' : '')); });
        const reads = box => host.querySelector('[data-box=' + box + '] .flow-list').innerText.split('\\n').join(' ').split(' ').filter(word => word).join(' ');
        // A prompt in two parts, one of its words pointed at: its way is marked and nothing goes pale.
        const split = { ...turn, packed: { ...turn.packed, promptChunks: [{ text: 'Is the shed green?', memories: [{ chunk: shed, scores: ['0.7', '0.65'] }] }, { text: 'Is the boat?', memories: [] }], notPacked: [{ ...turn.packed.notPacked[0], score: 0.55, why: "under Prompt Chunk 2's line of 0.6" }, { text: 'Kept before it was known', score: 0.3, why: 'under the 0.5 bar', tier: 'Bronze' }] } };
        drawFlow(split, host, 'recall'); await settled();
        followFlow(host.firstElementChild, flowShown, 'nodes:said|shed'); await new Promise(resolve => setTimeout(resolve, 250));
        const parted = { pills: [...host.querySelectorAll('[data-box=prompt] .flow-half:last-child .tpill')].map(pill => pill.textContent), seen: [...host.querySelectorAll('.tpill:not(.flow-again)')].every(pill => getComputedStyle(pill).opacity === '1'), dark: getComputedStyle(host.querySelector('[data-box=prompt] .flow-word.lit')).color, marks: [...host.querySelectorAll('[data-box=chunks] .flow-score b')].map(mark => mark.style.left), chunks: reads('chunks'), pack: reads('pack') };
        await open(); parted.opened = reads('chunks');
        // An average turn, then the chunks, the nodes and the recall of one in detail, and a word's line stays in its own drawing. No Gold is made yet, and one day held no turn.
        const over = (average, line) => ({ average, line }), averages = { by: 'day', days: ['2026-12-27', '2026-12-28', '2026-12-29', '2026-12-30'], averages: { prompts: over(61.7, [50, null, 60, 75]), corrected: over(18, [20, null, 16, 18]), split: over(1.25, [1, null, 1.5, 1.25]), parse: over(6, [6, null, 6, 6]), match: over(9.3, [null, null, null, 9.3]),
            matchGold: over(0, [null, null, null, 0]), matchSilver: over(2.1, [null, null, null, 2.1]), matchBronze: over(7.2, [null, null, null, 7.2]), pull: over(1214.4, [null, null, 900, 1528.8]), closest: over(0.712, [0.7, null, 0.71, 0.73]), scored: over(0.42, [0.4, null, 0.42, 0.44]), passed: over(0.61, [0.6, null, 0.61, 0.62]),
            kept: over(6.2, [6, null, 6.2, 6.4]), missed: over(8.1, [8, null, 8, 8.3]), memories: over(7.4, [7, null, 7.4, 7.8]), instructions: over(9, [9, null, 9, 9]), tinNamed: over(3.1, [null, null, 3, 3.2]), tinLed: over(2, [null, null, 2, 2]), tinLate: over(4, [null, null, 8, 0]), confidence: over(93.6, [92, null, 94, 95]), bronzeChunks: over(8.2, [8, null, 8.2, 8.4]), bronzeNodes: over(0.3, [0, null, 0, 0.9]), silverChunks: over(2.1, [null, null, 2, 2.2]), silverKept: over(61.4, [null, null, null, 61.4]),
            embedMs: over(340, []), wordsMs: over(310, []), matchMs: over(190, []), queryMs: over(3400, []), packMs: over(12, []), bronzeChunkMs: over(36200, []), responseMs: over(14250, []), bronzeNodeMs: over(0, []),
            'Bronze Chunk|Real-Time Chunk|Ms': over(2410, [null, null, null, 2410]), 'Bronze Chunk|Real-Time Chunk|made': over(8.2, [null, null, null, 8.2]), 'Bronze Chunk|Real-Time Chunk|leftOut': over(0, [null, null, null, 0]), 'Bronze Chunk|Mark Jokes|Ms': over(900, [null, null, null, 900]), 'Bronze Chunk|Mark Jokes|made': over(0, [null, null, null, 0]), 'Bronze Chunk|Mark Jokes|changed': over(.2, [null, null, null, .2]), 'Bronze Chunk|Mark Jokes|leftOut': over(12.4, [null, null, null, 12.4]),
            'Silver Chunk|Find|made': over(0, [null, null, 0, 0]), 'Gold Node|Join|made': over(0, [null, null, null, 0]), 'Gold Node|Join|changed': over(40, [null, null, null, 40]) } };
        // Mark Jokes goes by another name than its steps are kept by, one is turned off, one never ran, and a prompt of no tier is nobody's line.
        const prompted = (tier, name, more) => ({ tier, name, key: name, inUse: true, ...more }); averages.prompts = [prompted('Bronze Chunk', 'Real-Time Chunk', { cost: { call: '$0.0012 a call on average' } }), prompted('Bronze Chunk', 'Ignore <b>Figurative</b>', { key: 'mark-jokes' }), prompted('Bronze Chunk', 'Old One', { inUse: false }), prompted('Silver Chunk', 'Find'), prompted('Silver Chunk', 'Check Claims'), prompted('Gold Node', 'Join'), { name: 'Answer' }, prompted('Tin Node', 'Tin Node', { inUse: false })];
        host.style.height = '680px'; drawStatistics(averages, host); await settled(); // its charts need more room than a turn does
        const cells = line => line.matches('tr') ? [...line.cells].map(cell => cell.textContent).join(' ').trim() : line.textContent, trends = box => [...host.querySelectorAll('[data-box=' + box + '] .small-chart')].map(chart => [...chart.children].map(part => part.matches('.small-chart-bars') ? [...part.children].map(bar => bar.title ? Math.round(100 * bar.firstChild.offsetHeight / part.clientHeight) + (bar.className ? '!' : '') : '-').join(' ') : [...(part.children.length ? part.children : [part])].map(words => words.textContent).join(' to ')).join(' | '));
        const all = { boxes: names(), lines: lines(), drawn: drawn(), wrong: wrong(), tall: host.scrollHeight > host.clientHeight + 1, sideways: host.scrollWidth > host.clientWidth, feet: feet(), says: Object.fromEntries([...host.querySelectorAll('.flow-box')].map(box => [box.dataset.box, [...box.querySelectorAll('.flow-text, .empty-box, .flow-table:not(:has(th)) tr')].map(cells)])),
            ran: Object.fromEntries(['bronzeChunk', 'silverChunk', 'goldChunk', 'goldNode'].map(box => [box, [...host.querySelectorAll('[data-box=' + box + '] .flow-table:has(th) tbody tr')].map(row => row.cells[0].textContent + ': ' + row.title.split('\\n').join(', '))])),
            trends: ['prompt', 'chunks', 'bronzeNode', 'silverChunk'].flatMap(trends), told: [...host.querySelectorAll('[data-took]')].map(i => i.dataset.took), hover: host.querySelector('[data-box=chunks] .small-chart-bars [title]').title, spilling: [...host.querySelectorAll('.flow-list')].filter(list => list.scrollWidth > list.clientWidth + 1).length };
        // Each i sits half over its box's corner and clear of its time, and nothing it hangs from grows to hold it. In Light a box of no metal is white with dark words, in Dark dark with white.
        const colours = document.documentElement.dataset.colours, look = selector => { const style = getComputedStyle(host.querySelector(selector)); return [style.backgroundColor, style.color].join(' '); };
        all.hung = [...host.querySelectorAll('.flow-box > [data-information]')].map(i => { const at = i.getBoundingClientRect(), box = i.parentElement.getBoundingClientRect(), words = document.createRange(); words.selectNodeContents(i.parentElement.querySelector('.flow-foot')); return at.left < box.right && at.right > box.right && at.top < box.bottom && at.bottom > box.bottom && words.getBoundingClientRect().right <= at.left; });
        all.looks = ['light', 'dark'].map(theme => { document.documentElement.dataset.colours = theme; return look('[data-box=nodes]') + ' | ' + look('[data-box=bronzeNode]'); });
        all.columns = [900, 1].map(width => { const narrow = document.createElement('div'); narrow.className = 'flow'; narrow.style.cssText = 'display: block; min-width: 0; padding: 0; width: ' + width + 'px'; narrow.innerHTML = '<div>' + statisticsPrompts(averages, 'bronzeChunk') + '</div>'; host.append(narrow); fitTables(narrow); const heads = [...narrow.querySelectorAll('th')].map(head => head.textContent).join(); narrow.remove(); return heads; });
        all.tier = ['tinNode', 'bronzeNode'].map(box => getComputedStyle(host.querySelector('[data-box=' + box + ']')).borderTopStyle).join(); all.stands = [...host.querySelectorAll('.flow-box')].map(box => box.dataset.box + ' ' + getComputedStyle(box).gridColumnStart + ',' + getComputedStyle(box).gridRowStart).join(' ');
        all.turned = [...host.querySelectorAll('.flow-line:not(.tail)')].every(line => (line.getAttribute('d').match(/M/g) || []).length === 3) && !/[VH]/.test([...host.querySelectorAll('.flow-line')].map(line => line.getAttribute('d')).join('')); document.documentElement.dataset.colours = colours;
        all.drawnIn = [...new Set([...host.querySelectorAll('.flow-line')].map(line => { const style = getComputedStyle(line); return style.stroke + ' ' + style.opacity; }))];
        host.insertAdjacentHTML('beforeend', '<div id=tinOn>' + statisticsBox({ ...averages, prompts: [] }, 'tinNode') + '</div>'); all.tin = [...$('tinOn').querySelectorAll('tr')].map(cells);
        // Tin Node on: its names in its own box, and at the head of Nodes with its time; late, why it gave none.
        const tinned = { ...turn, tin: { names: ['shed', 'boat'], why: '' }, times: { ...turn.times, tinNode: 640 } };
        drawFlow(tinned, host, 'node'); await settled(); const tin = { named: [...[...host.querySelectorAll('[data-box=tinNode] .words')].map(words => words.textContent), feet().find(foot => foot.startsWith('tinNode'))], wrong: wrong(), tall: host.scrollHeight > host.clientHeight + 1 };
        drawFlow(tinned, host, 'recall'); await settled(); tin.nodes = reads('nodes');
        drawFlow({ ...tinned, tin: { names: [], why: 'it took longer than 1.5 s' }, times: { ...turn.times, tinNode: 1500 } }, host, 'recall'); await settled(); tin.late = reads('nodes');
        drawFlow(turn, host, 'chunk'); await settled();
        const chunk = { boxes: names(), lines: lines(), drawn: drawn(), wrong: wrong(), tall: host.scrollHeight > host.clientHeight + 1 };
        drawFlow(turn, host, 'node'); await settled();
        const node = { boxes: names(), lines: lines(), drawn: drawn(), wrong: wrong(), tall: host.scrollHeight > host.clientHeight + 1, stays: [...host.querySelectorAll('[data-box=bronzeNode] .flow-says')].map(says => says.textContent), tails: [...host.querySelectorAll('.flow-line.tail')].filter(tail => tail.dataset.line === String(flowShown.links.findIndex(link => link.to === 'silverNode:s2'))).length };
        host.querySelector('.flow-word').click(); node.lit = pills(); flowLetGo();
        // A try: each prompt between what it was given and what came of it, and a memory pressed is lit back to the words it came from.
        const askedAt = ms => new Date(Date.UTC(2026, 11, 24, 12) + ms).toISOString(); let asks = 0;
        const asked = (prompt, chunks, rest) => ({ askedAt: askedAt(1000 * asks++), key: prompt, prompt, given: '', gave: '', error: '', cost: 0.0012, milliseconds: 900, chunks, rest });
        const said = 'Alex asked about the shed', tried = triedTurn(turn, { done: true, message: '1 Silver memory, shown and not kept.', prompts: [['Bronze Chunk', 'Listen'], ['Silver Chunk', 'Find'], ['Silver Chunk', 'Write'], ['Silver Node', 'Judge']].map(([tierName, name]) => ({ tierName, name })),
            calls: [asked('Listen', [{ words: said, kind: 'question' }, { words: 'Every shed gets its day', kind: 'figurative' }], ''), asked('Find', [], '{"matters":[{"about":"the shed"}]}'), asked('Write', [{ words: 'Alex wonders if the shed is green', kind: 'fact' }], '')],
            silver: [{ memory: 'Alex wonders if the shed is green', kind: 'fact', bronze: [said], words: [] }], graph: { nodes: [{ words: 'shed', forms: ['shed'], type: 'place', bronze: [] }], wrong: [], unread: [], message: '' } });
        drawFlow(tried, host, 'chunk'); await settled();
        const inside = (box, at) => host.querySelectorAll('[data-box=' + box + '] .flow-prompt')[at], prompts = box => [...host.querySelectorAll('[data-box=' + box + '] .flow-prompt > summary > span:first-of-type')].map(each => each.textContent);
        const trial = { stepFeet: feet(), boxes: names(), inBronze: prompts('bronzeChunk'), inSilver: prompts('silverChunk'), wrong: wrong(), gave: inside('silverChunk', 0).textContent, figurative: [host.querySelector('[data-box=bronzeChunk] .left-out .words').textContent, [...host.querySelectorAll('[data-box=bronzeChunk] .flow-made > .flow-says')].at(-1).textContent] };
        host.querySelector('[data-box=silverChunk] .tpill[data-thing]').click(); trial.lit = pills(); flowLetGo();
        drawFlow(tried, host, 'node'); await settled(); trial.nodes = names(); trial.inNodes = prompts('silverNode');
        drawFlow(tried, host, 'recall'); await settled(); trial.feet = feet(); trial.stops = host.querySelector('[data-box=response] .flow-text').textContent;
        // A kept turn's prompts, each with what it did: what it changed or turned down told with why, and what it let pass only counted; one that ran twice has one box.
        const did = (prompt, outcome, memoryId, before, after, why) => ({ tier: 'Silver Chunk', prompt, place: prompt === 'Find' ? 10 : 20, version: 1, outcome, why: why || '', memoryId, about: 'the ' + memoryId, before, after, kind: 'fact', from: ['U|1'] });
        // The two steps of one answer, then two asked half a second apart and one long after, and node prompts no clock was kept for.
        const timed = (step, at, milliseconds) => ({ ...step, askedAt: askedAt(at), milliseconds });
        const judged = (word, outcome, why, from) => ({ word, outcome, why, type: 'place', from });
        const steps = [timed(did('Find', 'Added', 'M1', '', ''), 0, 1200), timed(did('Find', 'Dropped', 'M2', '', '', 'momentary'), 0, 1200), timed(did('Check', 'Refused', 'M1', 'It is <b>green</b>.', 'It is <b>green</b>.', 'which shed'), 2000, 2000), timed(did('Check', 'Passed', 'M3', 'A', 'A'), 2500, 2000), timed(did('Check', 'Rewritten', 'M1', 'It is green.', 'The shed is green.'), 9000, 500),
            { tier: 'Silver Node', prompt: 'Judge', place: 10, version: 1, outcome: 'Dropped', why: 'one word had no verdict', words: [judged('my', 'No Thing', 'a pointer', []), judged('shed', 'Thing', '', [])] }, { tier: 'Silver Node', prompt: 'Group', place: 20, version: 1, outcome: 'Joined', why: '', words: [judged('shed', 'Joined', '', ['shed', 'sheds']), judged('oslo', 'Passed', '', ['oslo'])] }];
        const told = (box, at) => [...inside(box, at).querySelector('.flow-prompt-inside').children].map(each => [...(each.children.length ? each.children : [each])].map(part => part.textContent).join(': '));
        const listed = (tier, key, position, more) => ({ tier, name: key, key, position, inUse: true, words: key + ' it.', reads: 'Every Memory', saved: { version: 1 }, ...more });
        keepPromptWords([listed('Silver Chunk', 'Find', 10, { words: 'Find <b>what</b> matters.', saved: { version: 2 } }), listed('Silver Chunk', 'Check', 20), listed('Bronze Chunk', 'Cut', 10), listed('Gold Chunk', 'Marry', 20), listed('Gold Chunk', 'Keep', 10, { inUse: false, meanwhile: 'the night shift' })]);
        drawFlow({ ...turn, made: { ...turn.made, steps } }, host, 'chunk'); await settled(); trial.kept = { boxes: names(), feet: feet(), wrong: wrong(), find: told('silverChunk', 0), check: told('silverChunk', 1), inside: prompts('silverChunk') };
        const read = host.querySelector('.flow-prompt-words'), enter = () => read.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true })); read.click(); trial.kept.whole = [read.classList.contains('whole'), !host.querySelector('.filtered')]; enter(); trial.kept.whole.push(!read.classList.contains('whole'));
        const stated = turn.prompt.chunks.find(chunk => chunk.tier === 'Bronze'); trial.kept.twice = flowOf({ ...turn, prompt: { ...turn.prompt, chunks: [stated, { ...stated, chunk: 'It was late', key: 'late' }, stated] } }).links.filter(each => each.to.endsWith('It was late')).map(each => !each.quiet); const run = host.querySelector('[data-box=silverChunk] .flow-run'), beside = host.querySelector('[data-box=silverChunk] .flow-made'); trial.kept.beside = [beside.getBoundingClientRect().top >= run.getBoundingClientRect().bottom && Math.abs(beside.offsetHeight - run.offsetHeight) < 2, beside.querySelector('.tpill').getBoundingClientRect().top < beside.getBoundingClientRect().bottom, run.scrollHeight <= run.clientHeight + 1];
        // What it turned down is told before a press; a press opens one, and the one that was open closes; a memory pressed is told in the row of each prompt that had a hand in it, and pressed again they say no more of it.
        trial.kept.down = [...host.querySelectorAll('[data-box=silverChunk] .flow-down')].map(each => each.textContent); trial.kept.idle = [prompts('bronzeChunk'), prompts('goldChunk')].flat();
        const openNow = () => [...host.querySelectorAll('.flow-prompt[open]')].map(each => each.dataset.expands); trial.kept.opened = []; for (const at of [0, 1, 1]) { inside('silverChunk', at).querySelector('summary').click(); await settled(); trial.kept.opened.push(openNow().join()); }
        drawFlow({ ...turn, made: { ...turn.made, steps: [...steps, timed(did('Write', 'Rewritten', 'M1', 'It is green.', 'The shed is green'), 9600, 100)] } }, host, 'chunk'); await settled(); const green = host.querySelector('[data-box=silverChunk] .flow-made .tpill'); green.click(); const dids = () => [...host.querySelectorAll('.flow-did')].map(each => each.closest('.flow-prompt').dataset.expands + ': ' + each.textContent); trial.kept.road = dids(); green.click(); trial.kept.road.push(String(dids().length));
        // A statement pressed leaves in Silver what was made of it, each prompt counting that alone, and a word in no prompt's hand is told nowhere.
        host.querySelector('[data-box=bronzeChunk] .tpill').click(); trial.kept.narrowed = prompts('silverChunk'); flowLetGo();
        // Every step kept is counted on its prompt's line, whatever came of it, and a memory of another making that shares its name keeps to its own.
        { const all = [...Object.keys(FLOW_RESULTS).filter(each => each !== 'Renamed' && each !== 'Found Nothing'), 'Passed', 'Thing'], every = [...all.map((outcome, at) => did('Find', outcome, 'M' + at, 'a', 'b')), ...all.map(outcome => ({ tier: 'Silver Node', prompt: 'Judge', place: 10, version: 1, outcome: 'Passed', why: '', words: [judged('shed', outcome, '', ['shed'])] }))];
          const count = box => prompts(box)[0].match(/\\d+ /g).reduce((sum, each) => sum + Number(each), 0) ; drawFlow({ ...turn, made: { ...turn.made, steps: every } }, host, 'chunk'); const inChunks = count('silverChunk'); drawFlow({ ...turn, made: { ...turn.made, steps: every } }, host, 'node'); trial.kept.every = [inChunks === all.length, count('silverNode') === all.length];
          trial.kept.makings = [...flowDid({ ...turn, made: { ...turn.made, steps: [{ ...did('Find', 'Written', 'M1', '', 'The shed is green'), made: '1' }, { ...did('Find', 'Dropped', 'M1', 'Another', '', 'momentary'), made: '2' }] } }, { id: 'silverChunk:x', words: 'The shed is green' }).values()].join().includes('momentary'); }
        drawFlow({ ...turn, made: { ...turn.made, steps } }, host, 'chunk'); await settled(); const quiet = host.querySelector('.flow-word'); quiet.click(); trial.kept.word = pills(); quiet.click(); const nowhere = host.querySelectorAll('.flow-word')[1]; nowhere.click(); trial.kept.nowhere = [pills().length, ...['bronzeChunk', 'silverChunk', 'goldChunk'].map(box => host.querySelector('[data-box=' + box + ']').querySelector('.flow-name').textContent + reads(box))]; nowhere.click();
        drawFlow({ ...turn, made: { ...turn.made, steps } }, host, 'node'); await settled(); trial.kept.nodes = names(); { const ran = host.querySelector('[data-box=silverNode] .flow-run').getBoundingClientRect(), into = [...host.querySelectorAll('.flow-line.tail')].map(tail => tail.getBoundingClientRect()).filter(at => at.left < ran.right && at.right > ran.left && at.top < ran.bottom - 1 && at.bottom > ran.top); trial.kept.crossed = [host.querySelectorAll('.flow-line.tail').length > 0, into.length]; } trial.kept.insideNodes = prompts('silverNode'); trial.kept.judge = told('silverNode', 0); trial.kept.group = told('silverNode', 1);
        drawFlow(triedTurn(turn, { done: true, message: '', prompts: [{ tierName: 'Silver Chunk', name: 'Find' }], calls: [asked('Find', [], '{"matters":[]}')], silver: [], graph: { nodes: [], wrong: [], unread: [], message: '' }, steps }), host, 'chunk'); await settled(); trial.kept.tried = told('silverChunk', 0); flowPromptWords = null;
        // What Bronze cut out of what was said is listed beside its prompts already, so there it is counted, and only what a later one changed is told.
        const cut = (prompt, place, outcome, memoryId, before, after) => ({ tier: 'Bronze Chunk', prompt, place, version: 1, outcome, why: '', memoryId, about: '', before, after, kind: 'fact', from: ['U|1'] });
        drawFlow({ ...turn, made: { ...turn.made, steps: [cut('Cut', 10, 'Added', 'U1', '', 'Rex swam'), cut('Cut', 10, 'Added', 'U2', '', 'Rex is a fish'), cut('Mark', 20, 'Passed', 'U1', 'Rex swam', 'Rex swam'), cut('Mark', 20, 'Dropped', 'U2', 'Rex is a fish', '')] } }, host, 'chunk'); await settled(); trial.kept.cut = [...told('bronzeChunk', 0), ...told('bronzeChunk', 1)];
        drawFlow(turn, host, 'recall'); await settled();
        // A Gold node with its Silver behind it, each with its own Bronze: who stands under whom, and that every one of them but the first is struck.
        const gold = document.createElement('div'); gold.className = 'flow'; host.appendChild(gold);
        gold.innerHTML = flowNodes([{ id: 'nodes:said|fob', words: 'fob', word: 'fob', badge: 'noun' }, { id: 'nodes:said|fobs', words: 'fobs', word: 'fobs', badge: 'name' }, { id: 'nodes:said|shed', words: 'shed', word: 'shed' }, { id: 'nodes:Gold|fob', words: 'fob', badge: 'object', line: 0.7, tier: 'Gold', matches: [{ word: 'fob', score: 1 }, { word: 'fobs', score: 0.9 }, { word: 'shed', score: 0.8 }], behind: ['fob', 'fobs', 'key'], silver: [{ word: 'fob', behind: ['fob', 'fobs'] }] }, { id: 'nodes:Bronze|shed', words: 'shed', badge: '', tier: 'Bronze', matches: [{ word: 'shed', score: 1 }], behind: [], silver: [] }], '');
        const family = [...gold.querySelectorAll('.flow-match')].map(row => [...row.children].filter(part => !part.matches('details, .flow-behind')).map(part => [...part.querySelectorAll('.words, .kindbox')].map(each => each.textContent).join(' ') || part.textContent).join(' ') + (row.querySelector('.flow-again') ? ' again' : '') + (row.querySelector('details') ? ' (' + getComputedStyle(row.querySelector('.flow-behind')).display + ': ' + [...row.querySelectorAll('.struck')].map(pill => pill.querySelector('.words').textContent + ' ' + pill.querySelector('.kindbox').textContent).join(', ') + ')' : ''));
        gold.querySelector('details').open = true; family.push(getComputedStyle(gold.querySelector('.flow-behind')).display); gold.remove();
        // As many rows as the box has room for, the closest, and how many more there are under one line.
        host.style.height = '300px'; drawFlow({ ...turn, path: { ...turn.path, matched: Array.from({ length: 30 }, (_, at) => ({ word: 'word' + at, nodes: [{ node: 'word' + at, tier: 'Bronze', score: String(1 - at / 100), behind: [] }] })) } }, host, 'recall'); await settled();
        const fits = { shown: host.querySelectorAll('[data-box=nodes] .flow-list > .flow-matches > *').length, rest: host.querySelectorAll('[data-box=nodes] .flow-dropped .flow-match').length, says: host.querySelector('[data-box=nodes] .flow-dropped > summary').textContent, first: host.querySelector('[data-box=nodes] .flow-match .words').textContent, scrolls: (list => list.scrollHeight > list.clientHeight + 1)(host.querySelector('[data-box=nodes] .flow-list')) };
        host.style.height = '600px'; drawFlow(turn, host, 'recall'); await settled();
        const shut = { lines: lines().length - drawn(), chunks: reads('chunks') }; await open();
        const answer = { trial, all, tin, chunk, node, family, fits, shut, feet: feet(), lines: lines(), drawn: drawn(), wrong: wrong(), spell: reads('prompt'), widest: Math.max(...[...host.querySelectorAll('.flow-box')].map(box => box.offsetWidth)), narrow: host.querySelector('[data-box=nodes]').offsetWidth <= 360, gap: [...new Set([...host.querySelectorAll('.flow-box')].map(box => box.getBoundingClientRect()).map((box, at, all) => at ? Math.round(box.left - all[at - 1].right) : 16))].join(), parted, marks: [...host.querySelectorAll('[data-box=chunks] .flow-score b')].map(mark => mark.style.left), chunks: reads('chunks'), pack: reads('pack'), nodes: reads('nodes'), struck: [...host.querySelectorAll('.flow-behind > .struck, .flow-dropped .struck')].map(pill => pill.querySelector('.words').textContent), inside: [...host.querySelectorAll('.flow-line.tail')].length,
            boxes: names(), marked: [...host.querySelectorAll('[data-box=prompt] .flow-word')].map(word => word.textContent),
            sideways: host.scrollWidth > host.clientWidth, tall: host.scrollHeight > host.clientHeight + 1 };
        const word = host.querySelector('.flow-word');
        word.click();
        answer.lit = pills();
        word.click();
        answer.letGo = !host.querySelector('.filtered, .pressed, .flow-pressed');
        // Pressed, a thing filters the boxes to its right alone: either of two in one box, both of two in different ones; what is pressed stays so whatever else is pressed, in this turn and back on it from another, until it is taken off.
        { const said = () => ['nodes', 'chunks', 'pack'].map(box => (host.querySelector('[data-box=' + box + '] .flow-count') || { textContent: '' }).textContent + ': ' + reads(box)), row = () => [...host.querySelectorAll('.flow-pressed button')].map(each => each.textContent).join(), press = id => host.querySelector('[data-box] [data-thing="' + id + '"]').click(), pressed = {};
          drawFlow(split, host, 'recall'); await settled(); const whole = host.querySelector('[data-box=chunks] .flow-list').firstChild;
          press('prompt:part|1'); await settled(); pressed.part = said(); pressed.row = row(); pressed.lines = drawn(); pressed.marked = [...host.querySelectorAll('.pressed')].map(each => each.dataset.thing).join(); pressed.pale = ![...host.querySelectorAll('.tpill:not(.flow-again)')].every(pill => getComputedStyle(pill).opacity === '1');
          press('prompt:part|2'); pressed.either = said()[1]; press('prompt:part|1'); pressed.other = said();
          press('nodes:said|boat'); pressed.both = [row(), said()[1]]; press('prompt:part|2'); press('prompt:part|1'); pressed.letGo = row();
          document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' })); pressed.back = [row(), host.querySelector('[data-box=chunks] .flow-list').firstChild === whole, host.querySelectorAll('.flow-count').length];
          press('prompt:shed'); host.querySelector('[data-letgo]').click(); pressed.taken = row(); press('prompt:shed'); host.querySelector('[data-box=response] .flow-name').click(); pressed.ground = row(); pressed.checks = host.querySelectorAll('.pressed .flow-check .drawn').length; host.querySelector('[data-letallgo]').click();
          press('nodes:Bronze|boat'); press('prompt:oslo'); pressed.apart = [row(), reads('nodes')]; host.querySelector('[data-letallgo]').click();
          press('prompt:shed'); drawFlow(split, host, 'recall'); pressed.again = row(); drawFlow(split, host, 'node'); pressed.tab = row(); press('turn:Prompt'); pressed.side = [reads('bronzeNode'), reads('silverNode')]; drawFlow({ ...split, timestamp: '2026-12-25T12:00:00Z' }, host, 'recall'); pressed.another = row(); drawFlow(split, host, 'recall'); pressed.another += '/' + row();
          // The address says what is pressed, so a page opened afresh has it, on that turn alone.
          const was = location.hash, view = $('spikeView'), shows = () => $('memoryTabs').querySelectorAll('.flow-pressed [data-letgo]').length; history.replaceState(null, '', '#memory/recall'); flowPresses = { turn: '', of: {} }; flowPressesKept.clear(); drawFlow(split, view, 'recall'); view.querySelector('[data-thing="prompt:part|1"]').click(); const address = location.hash; pressed.address = [/^#memory.recall.[a-z0-9]+[.][a-z0-9]+$/.test(address)];
          for (const turn of [split, { ...split, timestamp: '2026-12-25T12:00:00Z' }]) { flowPresses = { turn: '', of: {} }; flowPressesKept.clear(); history.replaceState(null, '', address); drawFlow(turn, view, 'recall'); pressed.address.push(shows(), location.hash === address); }
          takePressedRow(); view.innerHTML = ''; history.replaceState(null, '', was || location.pathname); flowPresses = { turn: '', of: {} };
          // Scrolled as it was: a box taken down to one and put back stands where it did.
          const many = { ...turn, packed: { ...turn.packed, memories: Array.from({ length: 40 }, (_, at) => ({ chunk: 'Memory number ' + at, kind: 'statement', why: why(0.7) })) } }; drawFlow(many, host, 'recall'); await settled(); const list = host.querySelector('[data-box=pack] .flow-list'); list.scrollTop = 50; press('prompt:shed'); pressed.scrolled = [list.scrollTop]; press('prompt:shed'); pressed.scrolled.push(list.scrollTop);
          answer.pressed = pressed; }
        // Two parts of one box: a short prompt keeps no room a long answer could use, a long one stops at two thirds, and beneath a short answer it has all the rest.
        { const long = 'A line that goes on. '.repeat(400), parts = async (said, answered) => { drawFlow({ ...turn, prompt: { ...turn.prompt, text: said }, response: { ...turn.response, text: answered } }, host, 'node'); await settled(); return [...host.querySelectorAll('[data-box=turn] .flow-half')].map(part => [part.scrollHeight > part.clientHeight + 1, part.offsetHeight]); };
          answer.shared = []; for (const [said, answered] of [['Is it?', long], [long, long], [long, 'Yes.']]) { const [[one, high], [two, low]] = await parts(said, answered); answer.shared.push([one, two, Math.round(high / (high + low) * 10)].join()); } }
        // A drag moves the lanes and presses nothing, though it ends on a word; a text is left to be selected, and a still press is a press.
        letDrag(host);
        const mouse = (kind, target, x) => target.dispatchEvent(new PointerEvent(kind, { bubbles: true, cancelable: true, pointerType: 'mouse', button: 0, clientX: x, clientY: 300 }));
        host.style.width = '600px';
        const pill = host.querySelector('.flow .tpill[data-thing]'), dragged = (target, by) => { host.scrollLeft = 200; mouse('pointerdown', target, 500); mouse('pointermove', target, 500 - by); const held = host.classList.contains('dragging'); mouse('pointerup', target, 500 - by); target.click(); const pressed = !!host.querySelector('.filtered'); if (pressed) target.click(); return [Math.round(host.scrollLeft), held, pressed]; };
        answer.drag = { far: dragged(pill, 150), still: dragged(pill, 1), text: dragged(host.querySelector('.flow-text'), 150) }; host.style.width = '';
        drawFlow({ ...turn, made: { memories: [], nodes: [], unread: 'busy' } }, host, 'node');
        answer.unread = host.querySelector('[data-box=silverNode]').textContent;
        drawFlow({ ...turn, made: null, path: { state: 'Not Used Yet', matched: [], pulled: [] } }, host, 'recall'); await settled();
        answer.withoutNodes = { says: host.querySelector('[data-box=nodes]').textContent, lines: lines().filter(line => line.startsWith('prompt:whole > chunks:')).length };
        drawFlow(turn, host, 'recall'); await settled(); host.querySelector('[data-whole]').click(); answer.whole = $('popup').open && $('popupInside').textContent; $('popup').close();
        host.querySelector('[data-box=nodes] [data-information]').click(); answer.halves = $('popupInside').textContent.includes('Parse Words: ~0.31 s | Match Nodes: ~0.19 s'); $('popup').close();
        // A memory turned down: struck at once wherever its words stand, what is typed of why kept while the thumb lands, and an undo that lets it back; a thumb that failed is down nowhere.
        { const kept = callTool, sent = [], given = () => sent.splice(0).map(each => Object.values(each).join('|')); let land = null;
            callTool = (tool, asked) => { sent.push({ tool, ...asked }); return new Promise((resolve, reject) => { land = { resolve, reject }; }); };
            const struck = () => [...host.querySelectorAll('.tpill.turned-down')].map(pill => pill.closest('.flow-box').dataset.box), rows = () => [...host.querySelectorAll('.memory-down')].map(row => row.querySelector('.status').textContent + (row.querySelector('button').hidden ? '' : ', undo'));
            drawFlow(turn, host, 'recall'); await settled(); const thumb = {};
            thumb.on = [...host.querySelectorAll('[data-memory-thumb]')].map(each => each.closest('.flow-box').dataset.box);
            host.querySelector('[data-box=chunks] [data-memory-thumb]').click(); await settled();
            thumb.atOnce = { struck: struck(), rows: rows(), sent: given(), followed: !!host.querySelector('.filtered') };
            const why = host.querySelector('.memory-down input'); why.value = 'nonsense'; land.resolve({ changed: 2, memories: [{ tier: 'Silver', memory: shed }, { tier: 'Bronze', memory: 'Alex asked about the shed' }] }); await settled();
            thumb.landed = { rows: rows(), typed: why.isConnected && why.value }; why.dispatchEvent(new Event('change')); await settled(); thumb.why = given(); land.resolve({ changed: 2, memories: [] }); await settled();
            drawFlow(turn, host, 'chunk'); await settled(); thumb.same = struck(); thumb.whyKept = host.querySelector('.memory-down input').value;
            host.querySelector('.memory-down button').click(); await settled(); thumb.undo = given(); land.resolve({ changed: 2, memories: [] }); await settled(); thumb.back = { struck: struck(), rows: rows(), on: host.querySelectorAll('[data-memory-thumb]').length };
            host.querySelector('[data-box=silverChunk] [data-memory-thumb]').click(); await settled(); given(); land.reject(new Error('busy')); await settled(); thumb.failed = { struck: struck(), rows: rows(), on: host.querySelectorAll('[data-memory-thumb]').length };
            drawFlow({ ...turn, steps: [] }, host, 'chunk'); await settled(); thumb.tried = host.querySelectorAll('[data-memory-thumb]').length;
            // What is down already is down on a page opened afresh, but not the same words said again later; Undo goes quiet while it puts one back, and a read that still has it down is not believed.
            memoriesDown.clear(); memoriesLetBack.clear(); const held = { pressed: '2026-12-22T20:00:00Z', why: 'nonsense', memories: [{ tier: 'Silver', memory: shed, keys: ['t0|UserSummary|1'] }, { tier: 'Bronze', memory: 'Alex asked about the shed', keys: ['t0|UserSummary|1'] }] }, later = { pressed: '2026-12-23T20:00:00Z', why: '', memories: [{ tier: 'Gold', memory: 'A boat leaks', keys: [] }] };
            const reads = async () => { const reading = readMemoriesDown(); land.resolve({ presses: [later, held] }); await reading; };
            drawFlow(turn, host, 'recall'); await settled(); await reads(); thumb.reloaded = { struck: struck(), why: host.querySelector('.memory-down input').value };
            thumb.keyed = [['t0|UserSummary|1'], ['t9|UserSummary|1'], [undefined]].map(([bronzeKey]) => !!memoryPressOf({ words: 'Alex asked about the shed', bronzeKey }));
            const table = dataTable; let columns = [], listed = []; dataTable = (element, given, rows) => { columns = given; listed = rows; };
            const lines = () => listed.map(row => [row.press.memories.map(each => each.memory).join('+'), row.press.why].join('|')), undo = at => columns[2].cellRenderer({ value: listed[at].press });
            $('opButterflies').hidden = false; drawButterflies(); thumb.listed = lines(); butterfliesSearch = 'NONSENSE'; drawButterflies(); thumb.searched = [lines(), $('butterfliesStatus').textContent]; butterfliesSearch = '';
            drawButterflies(); given(); undo(1).click(); await settled(); thumb.quiet = [undo(1).disabled, host.querySelector('.memory-down button').disabled]; land.resolve({ changed: 2, memories: [] }); await settled();
            thumb.letBack = [given(), lines(), struck(), $('butterfliesStatus').textContent]; await reads(); thumb.notBelieved = lines(); $('opButterflies').hidden = true; dataTable = table;
            memoriesDown.clear(); memoriesLetBack.clear(); callTool = kept; answer.thumb = thumb; }
        // It opens past what eve said unasked, and Newer shows that one too.
        const kept = callTool, pages = [], silent = { ...turn, prompt: { ...turn.prompt, text: '' } }; turn.timeline = silent.timeline = { start: turn.timestamp, saidMs: 15500, endMs: 215216, rows: [
            { name: 'Real-Time', ms: 1857, none: '', gaps: [{ what: 'Answering', startMs: 1857, ms: 13643 }], steps: [['embed', 0, 321], ['query', 675, 1180], ['', 1860, 10], ['', 1870, 10]].map(([time, startMs, ms]) => ({ name: time || 'read elsewhere', time, startMs, ms, color: '#59A14F' })) },
            { name: 'Async', ms: 169416, none: '', gaps: [{ what: 'Waiting to start', startMs: 15500, ms: 30300 }, { what: 'Waiting', startMs: 71226, ms: 138150 }], steps: [['bronzeChunk', 45800, 10200], ['silverChunk', 56000, 15060], ['silverNode', 56085, 2784], ['goldNode', 209376, 5840]].map(([time, startMs, ms]) => ({ name: time, time, startMs, ms, color: '#4E79A7' })) }],
            later: [{ name: 'Gold Chunk', time: 'goldChunk', startMs: 15500 + 3 * 3600000, ms: 3513, color: '#111111' }] };
        callTool = async (tool, given) => { if (tool === 'get_prompts') return { prompts: [] }; if (tool === 'list_memory_thumbs') return { presses: [] }; pages.push(given.page); return { turn: given.page < 2 ? silent : turn, more: given.page < 3, page: given.page }; };
        await loadSpike(); { const at = document.createElement('div'); at.className = 'turn'; at.innerHTML = $('spikeTimes').innerHTML; host.replaceChildren(at); const all = pick => [...at.querySelectorAll(pick)], [first, second] = all('.lane'), words = pick => all(pick).map(each => each.textContent), strip = each => each.parentElement.getBoundingClientRect(), box = each => each.getBoundingClientRect();
          answer.times = { rows: words('.label'), legend: words('.legend span'), waits: all('.idle').map(gap => gap.title), read: all('.idle').filter(gap => gap.lastElementChild.offsetTop < gap.clientHeight).map(gap => gap.textContent), least: [...first.querySelectorAll('.step')].map(step => Math.round(box(step).width * 10) / 10).map(wide => wide < 2 ? wide : 2),
            heights: [...second.querySelectorAll('.step')].map(step => step.style.height).join(), outside: all('.step, .idle').filter(each => box(each).right > strip(each).right + .5 || box(each).left < strip(each).left - .5).length, cut: all('.idle').filter(gap => gap.lastElementChild.offsetTop < gap.clientHeight && gap.scrollWidth > gap.clientWidth + 1).length }; oddTimes(at); } answer.opens = $('spikeStatus').textContent; $('spikeNewer').click(); await settled(); answer.opens += ' / ' + $('spikeStatus').textContent + ' / ' + pages; callTool = kept; spikeNewest = true; spikePage = 0;
        // The Statistics is read once a day however often it is opened, holds nothing of one turn, and what is tried from it is drawn on Recall.
        const asks2 = []; callTool = async tool => { asks2.push(tool); return tool === 'get_turn_averages' ? averages : { message: 'Nothing came back' }; };
        const shows = () => ['statisticsView', 'spikeView', 'spikeTimes', 'spikeSaying', 'spikePager'].filter(id => !$(id).hidden);
        openOperationalTab('statistics'); await settled(); openOperationalTab('statistics'); await settled(); answer.statistics = { asked: [...asks2], status: $('statisticsStatus').textContent, shows: shows(), boxes: $('statisticsView').querySelectorAll('.flow-box').length };
        openOperationalTab('recall'); answer.statistics.recall = shows(); callTool = kept;
        drawFlow(null, host, 'recall');
        answer.none = host.textContent;
        host.remove(); layFlow = layOut;
        answer.timesSeen = writes.length; answer.oddTimes = writes.filter(time => !/^[\\d,]*\\d\\.\\d\\d s$/.test(time));
        return answer;
    })()`);
    // The graph's search: words wait for Enter, the cross brings the whole graph back in one press, and a search it overtook never lands on it.
    await showPage('graph');
    const graph = await evaluate(`(async () => {
        const kept = callTool, asked = [], waiting = [], box = $('graphSearch'), cross = box.nextElementSibling, settled = () => new Promise(resolve => setTimeout(resolve, SEARCH_PAUSE_MILLISECONDS + 100));
        const crossShows = () => cross.getClientRects().length > 0, says = search => ({ status: search ? '1 of 9 nodes' : '9 nodes', searchLine: search ? 'Nothing in this graph is named ' + search : '', overlay: { title: 'Drawn', detail: search || 'everything' } });
        const type = async words => { box.value = words; box.dispatchEvent(new Event('input', { bubbles: true })); await settled(); }, enter = () => box.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
        callTool = async (tool, given) => { asked.push(given.search); return says(given.search); };
        await loadGraph(); asked.length = 0;
        const answer = { fits: box.getBoundingClientRect().right <= $('graphGo').getBoundingClientRect().right, crossEmpty: crossShows() };
        await type('dog'); answer.crossHeld = crossShows(); cross.click(); await settled(); answer.neverSearched = asked.splice(0);
        await type('dog'); enter(); await settled(); answer.searched = asked.splice(0); answer.line = $('graphSearchLine').textContent;
        cross.click(); await settled(); answer.cleared = asked.splice(0); answer.after = [box.value, $('graphSearchLine').hidden, $('graphStatus').textContent, crossShows()].join('|');
        box.value = 'rex'; await loadGraph(); asked.length = 0; cross.click(); await settled(); answer.pickedCleared = asked.splice(0);
        await type('dog'); box.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true })); await settled(); answer.escaped = [box.value, ...asked.splice(0)];
        callTool = (tool, given) => new Promise(resolve => waiting.push(() => resolve(says(given.search))));
        await type('dog'); enter(); cross.click(); waiting[1](); await settled(); waiting[0](); await settled();
        answer.overtaken = [$('graphStatus').textContent, $('graphOverlayDetail').textContent, $('graphGo').disabled].join('|');
        callTool = kept;
        return answer;
    })()`);
    const marks = await evaluate(`(() => {
        const answer = {};
        // The search's arrow, pressed and pressed back, then on a page opened collapsed: its name and which way it points here, by its turn.
        const collapse = $('graphCollapse'), arrow = () => [collapse.title, collapse.getAttribute('aria-label') === collapse.title, collapse.getAttribute('aria-expanded'), $('graphSideContent').offsetHeight > 0, Math.round(new DOMMatrix(getComputedStyle(collapse.querySelector('.drawn')).transform).a)].join('|');
        localStorage.removeItem('maas.graph.collapsed'); openGraph(); answer.arrow = [arrow()];
        collapse.click(); answer.arrow.push(arrow()); openGraph(); answer.arrow.push(arrow()); collapse.click(); answer.arrow.push(arrow());
        // One held down alone has the look of a key held down in a row, and a thumb keeps its own.
        const host = document.createElement('div'); host.innerHTML = cassettePrimitive({ data: 'key', pressed: 'a', keys: [['a', 'A']] }) + buttonPrimitive({ words: 'Down', pressed: true }) + buttonPrimitive({ words: 'Up' }) + '<div class="answer-card"><span class="thumbs">' + buttonPrimitive({ drawn: 'thumbUp', title: 'Thumb up', pressed: true }) + '</span></div>';
        document.body.append(host);
        const [key, alone, up, thumb] = [...host.querySelectorAll('button')].map(each => getComputedStyle(each)).map(look => [look.backgroundColor, look.color].join()); host.remove();
        answer.pressed = [alone === key, up === key, thumb === up];
        return answer;
    })()`);
    // A line of the side bar moved: by the mouse from its icon and never from its words, by a finger held on it, and not by one that only passes over. An old link to a tab
    // of Settings opens its page, and a rule's number brings its setting into view.
    await showPage('settings/interface');
    const sideBar = { landed: await evaluate('location.hash') };
    Object.assign(sideBar, await evaluate(`(async () => {
        const nav = $('nav'), wait = ms => new Promise(resolve => setTimeout(resolve, ms)), order = () => [...nav.querySelectorAll('.nav-item.in-group')].filter(line => line.getClientRects().length).map(line => line.dataset.page).join();
        const words = [...nav.querySelectorAll('.nav-words')].filter(each => each.getClientRects().length).map(each => Math.round(each.getBoundingClientRect().left)), line = id => nav.querySelector('[data-page=' + id + ']');
        const answer = { stoodIn: [...new Set(words)].map((left, at, all) => left - all[0]), came: order() }, top = id => line(id).getBoundingClientRect().top + 2, middle = id => { const box = line(id).getBoundingClientRect(); return { clientX: box.left + 30, clientY: box.top + box.height / 2 }; };
        const drag = (from, id) => { const data = new DataTransfer(), fire = (kind, at, y) => at.dispatchEvent(new DragEvent(kind, { bubbles: true, cancelable: true, dataTransfer: data, clientY: y })); if (fire('dragstart', from, 0)) { fire('dragover', line(id).querySelector('a'), top(id)); fire('dragend', from, 0); } };
        drag(line('purge').querySelector('.nav-icon'), 'instructions'); answer.byIcon = order();
        drag(line('rules').querySelector('.nav-words'), 'purge'); answer.byWords = order() === answer.byIcon;
        const finger = (kind, target, at) => target.dispatchEvent(new TouchEvent(kind, { bubbles: true, cancelable: true, touches: kind === 'touchend' ? [] : [new Touch({ identifier: 1, target, ...at })] }));
        const hold = async (id, over, ms) => { const target = line(id).querySelector('a'); finger('touchstart', target, middle(id)); await wait(ms); finger('touchmove', target, { ...middle(over), clientY: top(over) }); const pressed = finger('touchend', target); await wait(LONG_PRESS_MILLISECONDS); return pressed; };
        answer.passing = [await hold('users', 'purge', 0), order() === answer.byIcon]; answer.held = [await hold('users', 'purge', LONG_PRESS_MILLISECONDS + 50), order()];
        $('navReset').click(); answer.reset = order() === answer.came;
        const kept = callTool; callTool = async () => ({ settings: ['similarityThreshold', 'mostPacked'].map(key => ({ key, name: key, value: 1, least: 0, most: 9, step: 1, meaning: '', percent: false, historyName: key, savedAt: null, source: '', control: 'slider' })), rules: [] });
        location.hash = '#packing/mostPacked'; await wait(200); answer.pointed = [...document.querySelectorAll('.callout.pointed')].map(each => each.dataset.callout).join(); callTool = kept;
        return answer;
    })()`));
    // In letters every console passes on whole, since the one on a Windows runner spoils an arrow or a curled quote.
    console.log(JSON.stringify({ past, hidden, headings, desk, phone, widgets, photos, spike, graph, marks, sideBar }).replace(/[\u0080-\uffff]/g, letter => '\\u' + letter.charCodeAt(0).toString(16).padStart(4, '0')));
}).then(() => server.close(), error => { console.error(error.stack); process.exitCode = 1; server.close(); }));
