const lootView = document.querySelector('#loot');
const lootForm = document.querySelector('#loot-search');
const lootStatus = document.querySelector('#loot-status');
const lootResults = document.querySelector('#loot-results');
const lootMore = document.querySelector('#loot-more');
const dropPercent = new Intl.NumberFormat(undefined, { style: 'percent', maximumFractionDigits: 2 });
let lootRequest;
let lootQuery = '';
let lootNext;
let lootLoaded = false;

function loadVisibleLoot() {
    if (!lootView.hidden && !lootLoaded && connection.checkValidity()) loadLoot();
}

document.addEventListener('dashboard-view-change', loadVisibleLoot);
connection.addEventListener('submit', loadVisibleLoot);
connection.addEventListener('input', () => {
    lootRequest?.abort();
    lootLoaded = false;
    lootResults.replaceChildren();
    lootStatus.textContent = '';
    lootMore.hidden = true;
});
lootForm.addEventListener('submit', event => {
    event.preventDefault();
    if (!connection.reportValidity()) return;
    lootQuery = lootForm.elements.query.value.trim();
    loadLoot();
});
lootMore.addEventListener('click', () => {
    if (lootNext != null) loadLoot(lootNext);
});
loadVisibleLoot();

async function loadLoot(offset = 0) {
    lootRequest?.abort();
    lootRequest = new AbortController();
    const { signal } = lootRequest;
    lootNext = undefined;
    lootMore.hidden = true;
    if (!offset) lootResults.replaceChildren();
    lootStatus.textContent = 'Loading drop tables…';
    try {
        const params = new URLSearchParams({ query: lootQuery, offset });
        const data = await requestGuild('/loot?' + params, signal);
        if (signal.aborted) return;
        lootLoaded = true;
        lootStatus.textContent = data.mobs.length || offset ? '' :
            (lootQuery ? 'No shared mobs or drops match this search.' : 'No loot observations have been shared yet.');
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
