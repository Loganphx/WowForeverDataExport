const characterSelect = document.querySelector('#inventory-character');
const inventoryStatus = document.querySelector('#inventory-status');
const tooltip = document.querySelector('#item-tooltip');
let activeTooltip;
let inventoryRequest;
let inventoryRevision;
const iconCache = new Map();

connection.addEventListener('submit', event => {
    event.preventDefault();
    loadCharacters();
});
connection.addEventListener('input', () => {
    inventoryRequest?.abort();
    characterSelect.replaceChildren(new Option('Choose a character', ''));
    characterSelect.disabled = true;
    clearInventory('');
});
characterSelect.addEventListener('change', () => loadInventory());
document.addEventListener('pointerdown', event => {
    if (activeTooltip && !activeTooltip.trigger.contains(event.target) && !tooltip.contains(event.target))
        closeItemTooltip();
});
document.addEventListener('keydown', event => {
    if (event.key === 'Escape' && activeTooltip) closeItemTooltip();
});
window.addEventListener('resize', positionItemTooltip);
window.addEventListener('scroll', positionItemTooltip, { passive: true });
if (local) loadCharacters();
window.setInterval(() => {
    if (document.hidden || document.querySelector('#inventory').hidden || activeTooltip ||
        document.querySelector('#character-report :focus, #gear-upgrades :focus'))
        return;
    if (characterSelect.value) loadInventory(true);
    else if (local && characterSelect.options.length <= 1) loadCharacters();
}, 8000);

function clearInventory(message) {
    inventoryRevision = undefined;
    clearArmoryAppearance();
    closeItemTooltip();
    if (typeof cancelGearComparison === 'function') cancelGearComparison();
    document.querySelector('#gear-upgrades').hidden = true;
    document.querySelector('#gear-result').replaceChildren();
    document.querySelector("#character-report").replaceChildren();
    inventoryStatus.textContent = message;
}

async function loadCharacters() {
    inventoryRequest?.abort();
    inventoryRequest = new AbortController();
    const { signal } = inventoryRequest;
    characterSelect.disabled = true;
    clearInventory('Loading characters…');
    const previous = characterSelect.value;
    try {
        const characters = await requestGuild('/inventory/characters', signal);
        if (signal.aborted) return;
        characterSelect.replaceChildren(new Option('Choose a character', ''));
        for (const player of characters) {
            const member = !local && player.reportedBy ? ' / ' + player.reportedBy : '';
            characterSelect.add(new Option(player.name + ' (' + player.realm + ')' + member, player.id));
        }
        characterSelect.disabled = characters.length === 0;
        if (characters.some(player => player.id === previous)) characterSelect.value = previous;
        else if (characters.length === 1) characterSelect.selectedIndex = 1;
        if (characterSelect.value) await loadInventory();
        else inventoryStatus.textContent = characters.length ? '' : 'No character snapshots available yet.';
    } catch (error) {
        if (!signal.aborted) clearInventory(error.message);
    }
}

async function loadInventory(background = false) {
    inventoryRequest?.abort();
    inventoryRequest = new AbortController();
    const { signal } = inventoryRequest;
    if (!background) clearInventory(characterSelect.value ? 'Loading progression…' : '');
    if (!characterSelect.value) return;
    try {
        const inventory = await requestGuild('/inventory/' + encodeURIComponent(characterSelect.value) + '?progression=true', signal);
        const revision = JSON.stringify(inventory.sections.map(section =>
            [section.category, section.status, section.observedAt, section.syncedAt]));
        if (!signal.aborted && inventoryRevision !== revision) {
            inventoryRevision = revision;
            renderInventory(inventory);
        }
    } catch (error) {
        if (!signal.aborted && !background) clearInventory(error.message);
    }
}

function textElement(tag, text, className) {
    const element = document.createElement(tag);
    element.textContent = text;
    if (className) element.className = className;
    return element;
}

function renderInventory(inventory) {
    inventoryStatus.textContent = '';
    const sections = new Map(inventory.sections.map(section => [section.category, section]));
    renderCharacterReport(sections);
    showArmoryAppearance(inventory.name);
    if (typeof setGearBaseline === 'function') setGearBaseline(sections);
}

function sectionPanel(section, heading) {
    const panel = textElement('article', '', 'inventory-panel ' + section.category);
    panel.append(textElement('h3', heading));
    if (section.status !== 'known') {
        panel.append(textElement('p', section.status === 'unknown' ? 'No observation yet' : 'Not shared', 'inventory-empty'));
        return panel;
    }
    panel.append(textElement('p', 'Observed ' + observed(section.observedAt) +
        ' · Synced ' + new Date(section.syncedAt).toLocaleString(), 'inventory-time'));
    if (section.category === 'gold') {
        const money = textElement('div', '', 'money');
        const copper = section.data;
        for (const [value, unit] of [[Math.floor(copper / 10000), 'gold'],
            [Math.floor(copper / 100) % 100, 'silver'], [copper % 100, 'copper']]) {
            money.append(textElement('span', value.toLocaleString() + ' ' + unit, 'coin ' + unit));
        }
        panel.append(money);
        return panel;
    }
    const items = section.data;
    if (!items.length) {
        panel.append(textElement('p', 'No items observed', 'inventory-empty'));
        return panel;
    }

    const containers = new Map();
    for (const item of items) {
        const bag = Number.isInteger(item.bag) && Number.isInteger(item.slot) ? item.bag : null;
        if (!containers.has(bag)) containers.set(bag, []);
        containers.get(bag).push(item);
    }
    const grid = textElement('ul', '', 'slot-grid');
    grid.setAttribute('aria-label', heading + ' slots');
    for (const [bag, entries] of [...containers].sort(([a], [b]) => (a ?? Infinity) - (b ?? Infinity))) {
        if (bag === null) {
            for (const item of entries) grid.append(itemTile(item, 'Slot position unavailable'));
            continue;
        }
        const label = bag === -1 ? 'Main bank' : bag === 0 ? 'Backpack' :
            section.category === 'bank' ? 'Bank container ' + bag : 'Bag ' + bag;
        const slots = new Map(entries.map(item => [item.slot, item]));
        const capacity = Math.max(...entries.map(item => item.capacity ?? item.slot));
        for (let slot = 1; slot <= capacity; slot++) {
            const location = label + ' · Slot ' + slot;
            const item = slots.get(slot);
            if (item) grid.append(itemTile(item, location));
            else {
                const empty = textElement('li', '', 'slot vacant');
                empty.setAttribute('aria-label', location + ', empty');
                grid.append(empty);
            }
        }
    }
    panel.append(grid);
    if (containers.has(null)) panel.append(textElement('p', 'Some stacks have no recorded slot position.', 'inventory-time'));
    return panel;
}

function itemTile(item, location) {
    const tile = textElement('li', '', 'slot occupied');
    const trigger = textElement('button', '', 'slot-button');
    trigger.type = 'button';
    const fallback = textElement('span', item.name ? initials(item.name) : '#' + item.itemId, 'tile-fallback');
    const detail = { trigger, name: item.name || 'Item #' + item.itemId, item, location, lines: [] };
    function updateLabel() {
        trigger.setAttribute('aria-label', detail.name + (item.quantity == null ? '' : ' \u00d7 ' + item.quantity) + ' \u00b7 ' + location);
    }
    updateLabel();
    trigger.append(fallback);
    if (item.quantity > 1) trigger.append(textElement('span', item.quantity.toLocaleString(), 'stack-count'));
    tile.append(trigger);

    trigger.addEventListener('pointerenter', event => {
        if (event.pointerType !== 'touch' && !activeTooltip?.pinned) openItemTooltip(detail);
    });
    trigger.addEventListener('pointerleave', () => {
        if (activeTooltip?.trigger === trigger && !activeTooltip.pinned && document.activeElement !== trigger)
            closeItemTooltip();
    });
    trigger.addEventListener('focus', () => {
        if (activeTooltip?.trigger !== trigger) openItemTooltip(detail);
    });
    trigger.addEventListener('blur', () => {
        if (activeTooltip?.trigger === trigger && !activeTooltip.pinned) closeItemTooltip();
    });
    trigger.addEventListener('click', () => {
        if (activeTooltip?.trigger === trigger && activeTooltip.pinned) closeItemTooltip();
        else openItemTooltip(detail, true);
    });

    itemMetadata(item.itemId).then(metadata => {
        if (!tile.isConnected) return;
        if (metadata) {
            if (!item.name && typeof metadata.name === 'string' && metadata.name.trim()) {
                detail.name = metadata.name.trim();
                fallback.textContent = initials(detail.name);
                updateLabel();
            }
            if (Number.isInteger(metadata.quality) && metadata.quality >= 1 && metadata.quality <= 5)
                tile.dataset.quality = metadata.quality;

            detail.lines = tooltipLines(metadata.html, metadata.name);
            if (activeTooltip?.trigger === trigger) renderItemTooltip();
        }

        const sources = [...new Set([safeIcon(metadata?.icon), safeIcon(item.iconId)].filter(Boolean))];
        if (!sources.length) return;
        const icon = document.createElement('img');
        icon.alt = '';
        icon.referrerPolicy = 'no-referrer';
        icon.addEventListener('load', () => { fallback.hidden = true; });
        icon.addEventListener('error', () => {
            if (sources.length) icon.src = sources.shift();
            else icon.remove();
        });
        icon.src = sources.shift();
        trigger.prepend(icon);
    });
    return tile;
}

function tooltipLines(html, itemName) {
    if (typeof html !== 'string' || html.length > 20000) return [];
    const template = document.createElement('template');
    template.innerHTML = html;
    const content = template.content;
    for (const element of content.querySelectorAll('script, style, iframe, object, svg, template')) element.remove();
    const clean = text => text.replace(/\s+/g, ' ').trim().slice(0, 1000);

    const rows = [...content.querySelectorAll('tt-line')];
    if (rows.length) {
        return rows.map(row => {
            const type = row.getAttribute('data-line-type') || '';
            const style = type.endsWith('-on-use') ? 'use-effect' :
                type.endsWith('-flavor-text') ? 'flavor-text' : '';
            return { text: clean(row.textContent), style };
        }).filter(row => row.text).slice(0, 18);
    }

    for (const title of content.querySelectorAll('tt-title')) title.remove();
    for (const cell of content.querySelectorAll('th, td')) cell.append(' ');
    for (const element of content.querySelectorAll('br')) element.replaceWith('\n');
    for (const element of content.querySelectorAll('tr, div, p, li')) element.append('\n');
    const lines = content.textContent.split(/\n+/).map(clean).filter(Boolean);
    if (typeof itemName === 'string' && lines[0]?.toLowerCase() === itemName.trim().toLowerCase()) lines.shift();
    return lines.slice(0, 18).map(text => ({ text, style: '' }));
}

function openItemTooltip(detail, pinned = false) {
    if (activeTooltip && activeTooltip.trigger !== detail.trigger)
        activeTooltip.trigger.removeAttribute('aria-describedby');
    activeTooltip = { trigger: detail.trigger, detail, pinned };
    detail.trigger.setAttribute('aria-describedby', tooltip.id);
    renderItemTooltip();
}

function closeItemTooltip() {
    if (!activeTooltip) return;
    activeTooltip.trigger.removeAttribute('aria-describedby');
    activeTooltip = undefined;
    tooltip.hidden = true;
    tooltip.replaceChildren();
}

function renderItemTooltip() {
    const { detail, pinned } = activeTooltip;
    tooltip.classList.toggle('pinned', pinned);
    const location = textElement('div', '', 'tooltip-location');
    if (detail.item.quantity != null)
        location.append(textElement('span', 'Stack: ' + detail.item.quantity.toLocaleString(), 'tooltip-stack'));
    location.append(textElement('span', detail.location));
    tooltip.replaceChildren(textElement('strong', detail.name, 'tooltip-name'), location);
    if (detail.item.enchantId > 0)
        tooltip.append(textElement('span', 'Enchantment ID: ' + detail.item.enchantId, 'tooltip-detail use-effect'));
    if (detail.lines.length) {
        const stats = textElement('div', '', 'tooltip-details');
        for (const line of detail.lines) {
            const row = textElement('span', line.text, 'tooltip-detail');
            if (line.style) row.classList.add(line.style);
            stats.append(row);
        }
        tooltip.append(stats);
    }
    tooltip.hidden = false;
    positionItemTooltip();
}

function positionItemTooltip() {
    if (!activeTooltip) return;
    const rect = activeTooltip.trigger.getBoundingClientRect();
    const margin = 8;
    const left = Math.max(margin, Math.min(rect.left, window.innerWidth - tooltip.offsetWidth - margin));
    const below = rect.bottom + margin;
    const top = below + tooltip.offsetHeight <= window.innerHeight - margin
        ? below
        : Math.max(margin, rect.top - tooltip.offsetHeight - margin);
    tooltip.style.left = left + 'px';
    tooltip.style.top = top + 'px';
}

function initials(name) {
    return name.split(/\s+/).filter(Boolean).slice(0, 3).map(word => word[0]).join('').toUpperCase();
}

const catalog = 'https://forever.warcraftdb.com';
function itemMetadata(id) {
    if (!Number.isSafeInteger(id) || id < 1) return Promise.resolve(null);
    if (!iconCache.has(id)) {
        const promise = fetch(catalog + '/api/v1/tooltip/item/' + id, {
            credentials: 'omit', referrerPolicy: 'no-referrer', signal: AbortSignal.timeout(10000)
        }).then(response => response.ok ? response.json() : null).catch(() => null);
        iconCache.set(id, promise);
    }
    return iconCache.get(id);
}

function safeIcon(value) {
    if (Number.isSafeInteger(value) && value > 0) return catalog + '/api/v1/casc/blp/' + value + '.webp';
    if (typeof value !== 'string' || !value) return null;
    try {
        const url = new URL(value, catalog);
        return url.origin === catalog ? url.href : null;
    } catch { return null; }
}
