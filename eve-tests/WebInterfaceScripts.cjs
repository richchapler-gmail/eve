// Runs the web interface's script files one after another, as a browser does, against stand-ins for the page that answer anything, and prints what each
// threw: a name used while loading that only a later file defines is a ReferenceError here as it is there.
const fs = require('node:fs');
const vm = require('node:vm');

const anything = new Proxy(function () {}, {
    get: (target, name) => name === Symbol.toPrimitive ? () => '' : name === Symbol.iterator ? [][Symbol.iterator].bind([]) : name === 'then' ? undefined : anything,
    set: () => true, has: () => true, apply: () => anything, construct: () => anything
});
const page = { console, URLSearchParams, URL, Intl, TextEncoder, btoa, atob, setTimeout: () => 0, setInterval: () => 0, clearTimeout: () => {}, clearInterval: () => {} };
for (const name of ['document', 'localStorage', 'sessionStorage', 'navigator', 'crypto', 'history', 'fetch', 'getComputedStyle', 'matchMedia',
    'requestAnimationFrame', 'addEventListener', 'ResizeObserver', 'MutationObserver', 'IntersectionObserver', 'Chart', 'GridStack', 'agGrid'])
    page[name] = anything;
page.location = { search: '', hash: '', href: '' };
page.window = page;
vm.createContext(page);

// After them, the expression the caller names, where it names one, whose value as JSON is printed in place of what was thrown.
const thrown = process.argv.slice(2).flatMap(file => {
    try { vm.runInContext(fs.readFileSync(file, 'utf8'), page, { filename: file }); return []; }
    catch (error) { return [`${error.name}: ${error.message}`]; }
});
console.log(thrown.length || !process.env.EVE_EXPRESSION ? thrown.join('\n') : vm.runInContext(`JSON.stringify(${process.env.EVE_EXPRESSION})`, page)
    .replace(/[\u0080-\uffff]/g, letter => '\\u' + letter.charCodeAt(0).toString(16).padStart(4, '0')));
process.exit(0);
