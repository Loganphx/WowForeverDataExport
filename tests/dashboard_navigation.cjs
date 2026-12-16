const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const test = require('node:test');

const assets = path.join(__dirname, '../api/wwwroot');
const markup = fs.readFileSync(path.join(assets, 'index.html'), 'utf8');
const script = fs.readFileSync(path.join(assets, 'dashboard.js'), 'utf8');

function dashboard(hash = '') {
    const location = { hash };
    const events = {};
    const sections = Array.from(markup.matchAll(/<section id="([^"]+)" data-dashboard-view( hidden)? aria-labelledby="([^"]+)">/g),
        ([, id, hidden, title]) => ({
            id, hidden: Boolean(hidden), getAttribute: () => title, scrollIntoView() {}
        }));
    const navigation = markup.match(/<nav aria-label="Dashboard">([\s\S]+?)<\/nav>/)[1];
    const links = Array.from(navigation.matchAll(/href="(#[^"]+)"/g), ([, hash]) => ({
        hash,
        addEventListener(_, handler) { this.click = handler; },
        setAttribute(name, value) { this[name] = value; },
        removeAttribute(name) { delete this[name]; }
    }));
    let focused;
    const document = {
        querySelectorAll(selector) {
            return selector === '[data-dashboard-view]' ? sections : links;
        },
        getElementById(title) { return { focus() { focused = title; } }; }
    };
    const context = vm.createContext({
        document, location,
        history: { pushState(_, __, hash) { location.hash = hash; } },
        window: { addEventListener(name, handler) { events[name] = handler; } }
    });
    vm.runInContext(script, context);
    return {
        links, location,
        visible: () => sections.filter(section => !section.hidden).map(section => section.id),
        changeHash(hash) { location.hash = hash; events.hashchange(); },
        open: id => vm.runInContext(`openDashboardView(${JSON.stringify(id)})`, context),
        focused: () => focused
    };
}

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
