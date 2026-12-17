const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const test = require('node:test');

const assets = path.join(__dirname, '../api/wwwroot');
const markup = fs.readFileSync(path.join(assets, 'index.html'), 'utf8');
const script = fs.readFileSync(path.join(assets, 'dashboard.js'), 'utf8');
const header = markup.match(/<header class="site-header">([\s\S]+?)<\/header>/)[1];

function dashboard(hash = '') {
    const location = { hash };
    const events = {};
    const sections = Array.from(markup.matchAll(/<section id="([^"]+)" data-dashboard-view( hidden)? aria-labelledby="([^"]+)">/g),
        ([, id, hidden, title]) => ({
            id, hidden: Boolean(hidden), getAttribute: () => title, scrollIntoView() {}
        }));
    const navigation = markup.match(/<nav aria-label="Dashboard">([\s\S]+?)<\/nav>/)[1];
    const navigationStart = header.indexOf(navigation);
    const anchors = Array.from(header.matchAll(/<a[^>]+href="([^"]+)"/g), match => ({
        href: match[1], hash: match[1].startsWith('#') ? match[1] : '',
        inNavigation: match.index >= navigationStart && match.index < navigationStart + navigation.length,
        addEventListener(_, handler) { this.click = handler; },
        setAttribute(name, value) { this[name] = value; },
        removeAttribute(name) { delete this[name]; }
    }));
    const links = anchors.filter(anchor => anchor.inNavigation);
    let focused;
    const document = {
        dispatchEvent() {},
        querySelectorAll(selector) {
            if (selector === '[data-dashboard-view]') return sections;
            if (selector === '.site-header nav a') return links;
            if (selector === '.site-header a[href^="#"]') return anchors.filter(anchor => anchor.hash);
            if (selector === '.site-header a') return anchors;
            throw new Error('Unexpected selector ' + selector);
        },
        getElementById(title) { return { focus() { focused = title; } }; }
    };
    const context = vm.createContext({
        document, location, CustomEvent: class {},
        history: { pushState(_, __, hash) { location.hash = hash; } },
        window: { addEventListener(name, handler) { events[name] = handler; } }
    });
    vm.runInContext(script, context);
    return {
        links, anchors, location,
        visible: () => sections.filter(section => !section.hidden).map(section => section.id),
        changeHash(hash) { location.hash = hash; events.hashchange(); },
        open: id => vm.runInContext(`openDashboardView(${JSON.stringify(id)})`, context),
        focused: () => focused
    };
}

test('the header download goes straight to the latest Windows installer', () => {
    const download = dashboard().anchors.find(anchor => anchor.href.includes('/releases/latest/download/'));
    assert.ok(download);
    assert.match(download.href, /ForeverPool-Companion-Setup\.exe$/);
    assert.equal(download.click, undefined);
});

test('the root opens Characters and existing links open only their corresponding views', () => {
    const page = dashboard();
    assert.deepEqual(page.visible(), ['inventory']);
    assert.ok(page.links.length >= 5);
    for (const { hash } of page.links) {
        const linked = dashboard(hash);
        assert.deepEqual(linked.visible(), [hash.slice(1)]);
        assert.deepEqual(linked.links.filter(link => link['aria-current'] === 'page').map(link => link.hash), [hash]);
    }
    assert.deepEqual(dashboard('#top').visible(), ['inventory']);
});

test('changing views and returning through history preserves navigation state', () => {
    const page = dashboard('#guild-search');
    page.open('history');
    assert.equal(page.location.hash, '#history');
    assert.equal(page.focused(), 'history-title');
    assert.deepEqual(page.visible(), ['history']);

    page.changeHash('#guild-search');
    assert.deepEqual(page.visible(), ['guild-search']);
    const listings = page.links.find(link => link.hash === '#auction-scans');
    let prevented = false;
    listings.click({ button: 0, preventDefault() { prevented = true; } });
    assert.ok(prevented);
    assert.deepEqual(page.visible(), ['auction-scans']);
});

test('craft margins use modeled yield and auction cut and require priced inputs and output', () => {
    const context = vm.createContext({
        document: { querySelector: () => ({ hidden: true, addEventListener() {} }), addEventListener() {} },
        connection: { addEventListener() {} }
    });
    vm.runInContext(fs.readFileSync(path.join(assets, 'opportunities.js'), 'utf8'), context);
    const margin = vm.runInContext('craftMargin', context);
    const craft = { materialCost: 240, output: { status: 'priced', lowUnitCopper: 400 } };
    assert.equal(margin(craft, 2, 5), 520);
    assert.equal(margin(craft, 1, 50), -40);
    assert.equal(margin({ ...craft, materialCost: null }, 1, 5), null);
    assert.equal(margin({ ...craft, output: { status: 'stale' } }, 1, 5), null);
});

test('the loot name dropdown follows the selected type and loads that exact name', async () => {
    function control() {
        return {
            value: '', options: [],
            replaceChildren(...options) { this.options = options; },
            addEventListener(event, listener) { this[event] = listener; },
            set selectedIndex(index) { this.value = this.options[index].value; }
        };
    }
    const type = control();
    type.value = 'mob';
    const name = control();
    const view = { hidden: true };
    const label = {};
    const form = { ...control(), elements: { type, name } };
    const requests = [];
    const nodes = new Map([['#loot', view], ['#loot-search', form], ['#loot-name-label', label]]);
    const context = vm.createContext({
        AbortController, URLSearchParams,
        Option: class { constructor(text, value) { this.text = text; this.value = value; } },
        document: { querySelector: selector => nodes.get(selector) ?? control(), addEventListener() {} },
        connection: { addEventListener() {}, checkValidity: () => true },
        async requestGuild(path) {
            requests.push(path);
            return path === '/loot/options' ? { mobs: ['Gnoll'], items: ['Gnoll Fang'] } : { mobs: [], nextOffset: null };
        }
    });
    vm.runInContext(fs.readFileSync(path.join(assets, 'loot.js'), 'utf8'), context);
    view.hidden = false;
    await vm.runInContext('loadVisibleLoot()', context);
    assert.equal(label.textContent, 'Mob name');
    assert.deepEqual(name.options.map(option => option.text), ['All mobs', 'Gnoll']);

    type.value = 'item';
    type.change();
    assert.equal(label.textContent, 'Item name');
    assert.deepEqual(name.options.map(option => option.text), ['Select an item', 'Gnoll Fang']);
    name.value = 'Gnoll Fang';
    name.change();
    assert.deepEqual(requests, ['/loot/options', '/loot?offset=0', '/loot?offset=0&type=item&name=Gnoll+Fang']);
});

test('auction dropdowns show their own observed items and preserve a linked listing selection', async () => {
    function picker() {
        return {
            value: '', options: [], addEventListener() {},
            replaceChildren(...options) { this.options = options; this.value = options[0].value; },
            add(option) { this.options.push(option); },
            get selectedOptions() { return this.options.filter(option => option.value === this.value); }
        };
    }
    class Option {
        constructor(text, value) { this.text = text; this.value = String(value); }
    }
    const prices = picker();
    const listings = picker();
    listings.add(new Option('Item #77', 77));
    listings.value = '77';
    const view = { hidden: true };
    const nodes = new Map([['#price-item-picker', prices], ['#scan-item-picker', listings],
        ['#guild-search', view], ['#auction-scans', view]]);
    const context = vm.createContext({
        AbortController, Option,
        kind: { value: 'market', addEventListener() {} },
        connection: { checkValidity: () => true, addEventListener() {} },
        document: { querySelector: selector => nodes.get(selector), addEventListener() {} },
        async requestGuild(endpoint) {
            assert.equal(endpoint, '/market/items');
            return { quotes: [{ itemId: 10, name: 'Thorium Bar' }], scans: [{ itemId: 20, name: 'Mithril Ore' }] };
        }
    });
    vm.runInContext(fs.readFileSync(path.join(assets, 'auction-items.js'), 'utf8'), context);
    view.hidden = false;
    await vm.runInContext('loadVisibleAuctionItems()', context);
    assert.deepEqual(prices.options.map(option => option.text), ['Choose an observed item', 'Thorium Bar']);
    assert.deepEqual(listings.options.map(option => option.text), ['Choose a scanned item', 'Mithril Ore', 'Item #77']);
    assert.equal(listings.value, '77');
});

test('an Armory selection ignores old lookups and image events', async () => {
    const elements = new Map();
    function element(id) {
        return {
            hidden: true,
            removeAttribute(name) { delete this[name]; },
            cloneNode() { return { ...this }; },
            replaceWith(next) { elements.set(id, next); }
        };
    }
    for (const id of ['#character-equipment', '#armory-render', '#armory-link', '#armory-status'])
        elements.set(id, element(id));
    const requests = [];
    const context = vm.createContext({
        AbortController,
        document: { querySelector: id => elements.get(id) },
        characterSelect: { value: 'first' },
        requestGuild(path, signal) {
            return new Promise(resolve => requests.push({ path, signal, resolve }));
        }
    });
    vm.runInContext(fs.readFileSync(path.join(assets, 'character-report.js'), 'utf8'), context);
    const first = vm.runInContext('showArmoryAppearance("First Character")', context);
    const second = vm.runInContext(`
        clearArmoryAppearance();
        characterSelect.value = "second";
        showArmoryAppearance("Second Character");
    `, context);
    assert.equal(requests[0].signal.aborted, true);
    assert.equal(requests[1].path, '/inventory/second/appearance');
    requests[1].resolve({ profile: 'https://example.test/second', image: 'https://example.test/second.png' });
    await second;
    requests[0].resolve({ profile: 'https://example.test/first', image: 'https://example.test/first.png' });
    await first;
    const secondImage = elements.get('#armory-render');
    assert.equal(secondImage.src, 'https://example.test/second.png');
    assert.equal(secondImage.alt, 'Second Character in Blizzard Armory');
    secondImage.onload();
    assert.equal(secondImage.hidden, false);
    assert.equal(elements.get('#armory-status').hidden, true);
    vm.runInContext('clearArmoryAppearance()', context);
    secondImage.onload();
    assert.equal(secondImage.hidden, true);
    assert.equal(secondImage.src, undefined);
    assert.equal(elements.get('#armory-link').href, undefined);
});

test('the render trims transparent space while keeping the whole character', () => {
    const pixels = new Uint8ClampedArray(8 * 10 * 4);
    pixels[(2 * 8 + 3) * 4 + 3] = 255;
    pixels[(8 * 8 + 5) * 4 + 3] = 255;
    const draws = [];
    const drawingContext = {
        drawImage(_, ...coordinates) { draws.push(coordinates); },
        getImageData() { return { data: pixels }; }
    };
    const canvas = {
        getContext() { return drawingContext; },
        setAttribute(name, value) { this[name] = value; }
    };
    const context = vm.createContext({
        document: { querySelector() {}, createElement: () => canvas },
        image: { naturalWidth: 8, naturalHeight: 10, crossOrigin: 'anonymous', alt: 'Test character' }
    });
    vm.runInContext(fs.readFileSync(path.join(assets, 'character-report.js'), 'utf8'), context);
    assert.equal(vm.runInContext('cropArmoryImage(image)', context), canvas);
    assert.deepEqual([canvas.width, canvas.height], [3, 7]);
    assert.deepEqual(draws[1], [3, 2, 3, 7, 0, 0, 3, 7]);
    assert.equal(canvas['aria-label'], 'Test character');
});
