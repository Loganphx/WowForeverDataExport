const lootView = document.querySelector('#loot');
const lootForm = document.querySelector('#loot-search');
const lootType = lootForm.elements.type;
const lootName = lootForm.elements.name;
const lootNameLabel = document.querySelector('#loot-name-label');
const lootStatus = document.querySelector('#loot-status');
const lootResults = document.querySelector('#loot-results');
const lootMore = document.querySelector('#loot-more');
const dropPercent = new Intl.NumberFormat(undefined, { style: 'percent', maximumFractionDigits: 2 });
let lootRequest;
let lootOptionsRequest;
let lootOptions;
let lootNext;

async function loadVisibleLoot() {
    if (lootView.hidden || lootOptions || lootOptionsRequest || !connection.checkValidity()) return;
    lootOptionsRequest = new AbortController();
    const { signal } = lootOptionsRequest;
    lootStatus.textContent = 'Loading drop table names…';
    try {
        const options = await requestGuild('/loot/options', signal);
        if (signal.aborted) return;
        lootOptions = options;
        setLootNames();
        loadLoot();
    } catch (error) {
        if (!signal.aborted) lootStatus.textContent = error.message;
    } finally {
        if (!signal.aborted) lootOptionsRequest = undefined;
    }
}

document.addEventListener('dashboard-view-change', loadVisibleLoot);
connection.addEventListener('submit', loadVisibleLoot);
connection.addEventListener('input', () => {
    lootOptionsRequest?.abort();
    lootOptionsRequest = undefined;
    lootOptions = undefined;
    setLootNames();
    clearLootResults();
});
lootForm.addEventListener('submit', event => event.preventDefault());
lootType.addEventListener('change', () => {
    setLootNames();
    if (lootOptions) loadLoot();
});
lootName.addEventListener('change', () => loadLoot());
lootMore.addEventListener('click', () => {
    if (lootNext != null) loadLoot(lootNext);
});
loadVisibleLoot();

function setLootNames() {
    const item = lootType.value === 'item';
    const names = (item ? lootOptions?.items : lootOptions?.mobs) ?? [];
    lootNameLabel.textContent = item ? 'Item name' : 'Mob name';
    const placeholder = new Option(item ? 'Select an item' : 'All mobs', '');
    placeholder.disabled = item;
    lootName.replaceChildren(placeholder, ...names.map(name => new Option(name, name)));
    lootName.selectedIndex = 0;
    lootName.disabled = names.length === 0;
}

function clearLootResults() {
    lootRequest?.abort();
    lootNext = undefined;
    lootResults.replaceChildren();
    lootStatus.textContent = '';
    lootMore.hidden = true;
}

async function loadLoot(offset = 0) {
    if (!offset) clearLootResults();
    const type = lootType.value;
    const name = lootName.value;
    if (type === 'item' && !name) {
        lootStatus.textContent = lootOptions.items.length ? 'Choose an item to see which mobs dropped it.' : 'No named item drops have been shared yet.';
        return;
    }
    lootRequest?.abort();
    lootRequest = new AbortController();
    const { signal } = lootRequest;
    lootNext = undefined;
    lootMore.hidden = true;
    lootStatus.textContent = 'Loading drop tables…';
    try {
        const params = new URLSearchParams({ offset });
        if (name) {
            params.set('type', type);
            params.set('name', name);
        }
        const data = await requestGuild('/loot?' + params, signal);
        if (signal.aborted) return;
        lootStatus.textContent = data.mobs.length || offset ? '' :
            (name ? 'No shared loot observations match this name.' : 'No loot observations have been shared yet.');
        for (const mob of data.mobs) lootResults.append(lootCard(mob, data.mobs.length === 1 && !offset));
        lootNext = data.nextOffset;
        lootMore.hidden = lootNext == null;
    } catch (error) {
        if (!signal.aborted) lootStatus.textContent = error.message;
    }
}

function lootCard(mob, open) {
    const card = textElement('details', '', 'inventory-panel report-card');
    card.open = open;
    card.append(textElement('summary', `${mob.name || 'NPC #' + mob.npcId} · ${mob.inspected.toLocaleString()} readable corpses`));
    card.append(textElement('p', `NPC #${mob.npcId} · ${mob.kills.toLocaleString()} recorded kills`, 'report-note'));
    if (!mob.drops.length) {
        card.append(textElement('p', mob.inspected ? 'No item drops observed.' : 'No readable loot yet.', 'inventory-empty'));
        return card;
    }
    const rows = mob.drops.map(drop => {
        const chance = drop.corpses / mob.inspected;
        return [drop.name || 'Item #' + drop.itemId, drop.quantity.toLocaleString(),
            `${drop.corpses.toLocaleString()} / ${mob.inspected.toLocaleString()}`,
            chance < 0.0001 ? '<0.01%' : dropPercent.format(chance)];
    });
    card.append(tableOf(['Drop', 'Units', 'Corpses', 'Observed rate'], rows));
    return card;
}
