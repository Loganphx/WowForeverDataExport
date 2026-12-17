const form = document.querySelector('#search');
const connection = document.querySelector('#connection');
const status = document.querySelector('#status');
const table = document.querySelector('table');
const body = table.tBodies[0];
const kind = form.elements.kind;
connection.addEventListener('submit', () => {
    document.querySelector('#guild-heading').textContent = connection.elements.guild.value.trim() || 'Forever Pool';
});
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
    request?.abort();
    table.hidden = true;
    body.replaceChildren();
    status.textContent = '';
    const market = kind.value === 'market';
    form.elements.itemId.closest('label').hidden = !market;
    form.elements.itemId.disabled = !market;
    form.elements.query.closest('label').hidden = market;
    form.elements.query.disabled = market;
    form.elements.query.required = !market;
});

form.addEventListener('submit', async event => {
    event.preventDefault();
    request?.abort();
    request = new AbortController();
    const signal = request.signal;
    const { kind, query, itemId } = Object.fromEntries(new FormData(form));
    if (!connection.reportValidity()) return;
    table.hidden = true;
    body.replaceChildren();
    const search = kind === 'market' ? itemId : query.trim();
    if (!search) {
        status.textContent = kind === 'market' ? 'Choose an item.' : 'Enter a recipe to search.';
        return;
    }
    const params = new URLSearchParams(kind === 'market' ? { itemId } : { query: search });
    const path = kind === 'market' ? 'market/prices' : kind;
    status.textContent = 'Searching...';
    try {
        const rows = await requestGuild('/' + path + '?' + params, signal);
        if (signal.aborted) return;
        setSearchHeaders(kind);
        for (const row of rows) {
            if (kind === 'market') {
                const kindLabel = row.kind === 'market-average' ? 'Market average' :
                    row.kind === 'last-seen-listing' ? 'Last seen listing' : 'Lowest listing';
                const result = addSearchRow([row.name || form.elements.itemId.selectedOptions[0]?.text || 'Item #' + row.itemId, row.market, row.source, kindLabel + ' · ' + coinText(row.copper),
                    row.priceObservedAt ? observed(row.priceObservedAt) : 'Price age unknown',
                    observed(row.exportedAt)]);
                const actions = result.insertCell();
                const history = textElement('button', 'History');
                history.type = 'button';
                history.addEventListener('click', () => showMarketHistory(row.itemId, row.name));
                const compare = textElement('button', 'Compare gear');
                compare.type = 'button';
                compare.addEventListener('click', () => selectGearCandidate(row.itemId));
                actions.className = 'market-actions';
                const scan = textElement('button', 'Scan listings');
                scan.type = 'button';
                scan.addEventListener('click', () => openAuctionScans(row.itemId));
                actions.append(history, scan, compare);
                continue;
            }
            if (row.status !== 'known' || !row.result?.length) continue;
            const match = row.result.map(recipe => recipe.observedAtUnix
                    ? recipe.name + ' (observed ' + observed(recipe.observedAtUnix * 1000) + ')'
                    : recipe.name).join(', ');
            const cells = [row.character + ' (' + row.realm + ')', row.category, match,
                observed(row.observedAt), row.syncedAt ? new Date(row.syncedAt).toLocaleString() : '—'];
            addSearchRow(cells);
        }
        status.textContent = body.rows.length ? '' : kind === 'market'
            ? 'No shared auction prices match this search.' : 'No shared learned recipes match this search.';
        table.hidden = body.rows.length === 0;
    } catch (error) {
        if (!signal.aborted) status.textContent = error.message;
    }
});

function addSearchRow(cells) {
    const row = body.insertRow();
    for (const cell of cells) row.insertCell().textContent = cell;
    return row;
}

function setSearchHeaders(kind) {
    const labels = kind === 'market'
        ? ['Item', 'Market', 'Source', 'Price per item', 'Price observed', 'Exported', 'Actions']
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

function requestGuild(path, signal) {
    const guild = connection.elements.guild.value.trim();
    const token = connection.elements.token.value;
    return fetch('/api/guilds/' + encodeURIComponent(guild) + path, {
        headers: local || !token ? {} : { Authorization: 'Bearer ' + token }, signal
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
