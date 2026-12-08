const form = document.querySelector('#search');
const connection = document.querySelector('#connection');
const status = document.querySelector('#status');
const table = document.querySelector('table');
const body = table.tBodies[0];
const kind = form.elements.kind;
const local = location.hostname === '127.0.0.1' && location.port === '5089';
if (local) {
    connection.elements.guild.value = 'Stood In Fire';
    connection.elements.token.required = false;
    connection.elements.token.closest('label').hidden = true;
}
let request;
connection.addEventListener('input', () => {
    request?.abort();
    table.hidden = true;
    body.replaceChildren();
    status.textContent = '';
});

kind.addEventListener('change', () => {
    document.querySelector('#query-label').textContent =
        kind.value !== 'crafters' ? 'Item name or ID' : 'Recipe name or ID';
});

form.addEventListener('submit', async event => {
    event.preventDefault();
    request?.abort();
    request = new AbortController();
    const signal = request.signal;
    const { kind, query } = Object.fromEntries(new FormData(form));
    if (!connection.reportValidity()) return;
    table.hidden = true;
    body.replaceChildren();
    const search = query.trim();
    const itemId = /^thorium bars?$/i.test(search) ? '12359' : search;
    const lookupById = kind !== 'crafters' && /^[1-9][0-9]*$/.test(itemId);
    if (!search) {
        status.textContent = 'Enter an item or recipe to search.';
        return;
    }
    const params = new URLSearchParams(lookupById ? { itemId } : { query: search });
    const path = kind === 'market' ? 'market/prices' : kind;
    status.textContent = 'Searching...';
    try {
        const rows = await requestGuild('/' + path + '?' + params, signal);
        if (kind === 'materials' && !lookupById) await addCatalogMatches(rows, search, signal);
        if (signal.aborted) return;
        setSearchHeaders(kind);
        for (const row of rows) {
            if (kind === 'market') {
                const kindLabel = row.kind === 'market-average' ? 'Market average' :
                    row.kind === 'last-seen-listing' ? 'Last seen listing' : 'Lowest listing';
                addSearchRow([row.name || 'Item #' + row.itemId, row.market, row.source, kindLabel + ' · ' + coinText(row.copper),
                    row.priceObservedAt ? observed(row.priceObservedAt) : 'Price age unknown',
                    observed(row.exportedAt)]);
                continue;
            }
            if (row.status !== 'known' || !(lookupById ? row.result > 0 : row.result?.length)) continue;
            const match = lookupById ? String(row.result) : kind === 'materials'
                ? row.result.map(item => item.name + ' x ' + item.quantity).join(', ')
                : row.result.map(recipe => recipe.observedAtUnix
                    ? recipe.name + ' (observed ' + observed(recipe.observedAtUnix * 1000) + ')'
                    : recipe.name).join(', ');
            const cells = [row.character + ' (' + row.realm + ')', row.category, match,
                observed(row.observedAt), row.syncedAt ? new Date(row.syncedAt).toLocaleString() : '—'];
            addSearchRow(cells);
        }
        status.textContent = kind === 'market' && body.rows.length === 0 ? 'No shared auction prices match this search.' : '';
        table.hidden = body.rows.length === 0;
    } catch (error) {
        if (!signal.aborted) status.textContent = error.message;
    }
});

function addSearchRow(cells) {
    const row = body.insertRow();
    for (const cell of cells) row.insertCell().textContent = cell;
}

function setSearchHeaders(kind) {
    const labels = kind === 'market'
        ? ['Item', 'Market', 'Source', 'Price per item', 'Price observed', 'Exported']
        : ['Character', 'Section', 'Result', 'Last observed', 'Last synced'];
    const header = table.tHead.rows[0];
    header.replaceChildren(...labels.map(label => {
        const cell = document.createElement('th');
        cell.scope = 'col';
        cell.textContent = label;
        return cell;
    }));
}

function coinText(copper) {
    const gold = Math.floor(copper / 10000);
    const silver = Math.floor(copper / 100) % 100;
    return gold.toLocaleString() + 'g ' + silver + 's ' + (copper % 100) + 'c';
}

async function addCatalogMatches(rows, search, signal) {
    const unnamed = await requestGuild('/materials/unnamed', signal);
    const ids = [...new Set(unnamed.flatMap(row => row.items.map(item => item.itemId)))];
    const query = search.toLowerCase();
    const matches = new Map();
    let next = 0;
    await Promise.all(Array.from({ length: Math.min(ids.length, 12) }, async () => {
        while (!signal.aborted && next < ids.length) {
            const id = ids[next++];
            const metadata = await itemMetadata(id);
            if (typeof metadata?.name === 'string' && metadata.name.toLowerCase().includes(query))
                matches.set(id, metadata.name);
        }
    }));
    const index = new Map(rows.map(row => [JSON.stringify([row.characterId, row.category]), row]));
    for (const row of unnamed) {
        const result = index.get(JSON.stringify([row.characterId, row.category]))?.result;
        if (!Array.isArray(result)) continue;
        for (const item of row.items) {
            if (matches.has(item.itemId)) result.push({ ...item, name: matches.get(item.itemId) });
        }
    }
}

function requestGuild(path, signal) {
    const guild = connection.elements.guild.value.trim();
    const token = connection.elements.token.value;
    return fetch('/api/guilds/' + encodeURIComponent(guild) + path, {
        headers: local ? {} : { Authorization: 'Bearer ' + token }, signal
    }).then(response => {
        if (!response.ok) throw new Error('Request failed (HTTP ' + response.status + ').');
        return response.json();
    });
}

function observed(timestamp) {
    if (!timestamp) return '—';
    const date = new Date(timestamp);
    const minutes = Math.max(0, Math.floor((Date.now() - date) / 60000));
    return date.toLocaleString() + ' (' + minutes.toLocaleString() + ' min ago)';
}
