const opportunitiesView = document.querySelector('#opportunities');
const opportunitySearch = document.querySelector('#opportunity-search');
const opportunityStatus = document.querySelector('#opportunity-status');
const opportunityBaseline = document.querySelector('#opportunity-baseline');
const opportunityAlerts = document.querySelector('#opportunity-alerts');
const profitSettings = document.querySelector('#profit-settings');
const opportunityCrafts = document.querySelector('#opportunity-crafts');
const profitMore = document.querySelector('#profit-more');
const craftYields = new Map();
const priceStatuses = {
    unobserved: 'No listings observed', stale: 'Scan older than 24 hours', partial: 'Partial scan',
    ambiguous: 'Multiple item variants', insufficient: 'Insufficient listed units', unpricedQuantity: 'Quantity too large'
};
let opportunityRequest;
let opportunityData;
let visibleCrafts = 15;

function openVisibleOpportunities() {
    if (!opportunitiesView.hidden && !opportunityData && connection.checkValidity()) refreshOpportunities();
}

document.addEventListener('dashboard-view-change', openVisibleOpportunities);
connection.addEventListener('submit', openVisibleOpportunities);
connection.addEventListener('input', () => {
    opportunityRequest?.abort();
    opportunityData = undefined;
    opportunitySearch.elements.market.selectedIndex = 0;
    opportunitySearch.elements.characterId.selectedIndex = 0;
    craftYields.clear();
    clearOpportunities();
});
opportunitySearch.addEventListener('submit', event => {
    event.preventDefault();
    if (connection.reportValidity()) refreshOpportunities();
});
opportunitySearch.addEventListener('change', () => { if (connection.checkValidity()) refreshOpportunities(); });
profitSettings.addEventListener('submit', event => {
    event.preventDefault();
    visibleCrafts = 15;
    renderCraftProfits();
});
profitMore.addEventListener('click', () => { visibleCrafts += 15; renderCraftProfits(); });
openVisibleOpportunities();

function clearOpportunities() {
    opportunityStatus.textContent = '';
    opportunityBaseline.textContent = '';
    opportunityAlerts.replaceChildren();
    opportunityCrafts.replaceChildren();
    profitMore.hidden = true;
}

async function refreshOpportunities() {
    opportunityRequest?.abort();
    opportunityRequest = new AbortController();
    const { signal } = opportunityRequest;
    const params = new URLSearchParams(new FormData(opportunitySearch));
    for (const [name, value] of [...params]) if (!value) params.delete(name);
    clearOpportunities();
    opportunityData = undefined;
    opportunityStatus.textContent = 'Loading market opportunities…';
    try {
        const data = await requestGuild('/market/opportunities?' + params, signal);
        if (signal.aborted) return;
        opportunityData = data;
        visibleCrafts = 15;
        setOpportunityOptions(opportunitySearch.elements.market, 'Most recently scanned',
            data.markets.map(market => [market, market]), data.market);
        setOpportunityOptions(opportunitySearch.elements.characterId, 'Choose from shared recipes',
            data.crafters.map(row => [row.characterId, `${row.character} (${row.realm})`]), data.characterId);
        opportunityStatus.textContent = data.markets.length ? '' : 'No shared Forever Pool auction scans yet.';
        renderPriceAlerts(data);
        renderCraftProfits();
    } catch (error) {
        if (!signal.aborted) opportunityStatus.textContent = error.message;
    }
}

function setOpportunityOptions(select, placeholder, options, current) {
    select.replaceChildren(new Option(placeholder, ''), ...options.map(([value, label]) => new Option(label, value)));
    select.value = current ?? '';
}

function renderPriceAlerts(data) {
    opportunityBaseline.textContent = `Alerts show changes of at least ${data.alertPercent}% against the median of previous hourly low listings over ${data.historyDays} days. At least ${data.minimumSamples} historical observations and a complete scan from the last ${data.freshHours} hours are required.`;
    if (!data.alerts.length) {
        opportunityAlerts.textContent = 'No alerts meet the price and history requirements.';
        return;
    }
    const alerts = tableOf(['Item', 'Change', 'Lowest listing per unit', 'Typical low', 'Units at alert prices', 'Observed'],
        data.alerts.map(row => ['', `${row.changePercent > 0 ? '+' : ''}${row.changePercent.toFixed(1)}%`,
            copperPerUnit(row.lowCopper), `${copperPerUnit(row.baselineCopper)} · ${row.samples} samples`,
            row.units.toLocaleString(), observed(row.observedAt)]));
    data.alerts.forEach((row, index) => {
        const cell = alerts.querySelector('tbody').rows[index].cells[0];
        cell.append(opportunityItem(row.itemId, data.market, 1));
        if (row.variant) cell.append(textElement('p', variantName(row.variant), 'report-note'));
    });
    opportunityAlerts.append(alerts);
}

function opportunityItem(itemId, market, quantity) {
    const button = textElement('button', 'Item #' + itemId);
    button.type = 'button';
    button.addEventListener('click', () => {
        selectedAuctionMarket = market ?? undefined;
        openAuctionScans(itemId, quantity);
    });
    itemMetadata(itemId).then(metadata => { if (metadata?.name) button.textContent = metadata.name; });
    return button;
}

function craftMargin(craft, units, cut) {
    if (craft.output.status !== 'priced' || craft.materialCost == null) return null;
    return Math.floor(craft.output.lowUnitCopper * units * (100 - cut) / 100) - craft.materialCost;
}

function renderCraftProfits() {
    if (!opportunityData) return;
    const { crafts, market, characterId } = opportunityData;
    const cut = profitSettings.elements.cut.valueAsNumber;
    const query = profitSettings.elements.query.value.trim().toLowerCase();
    opportunityCrafts.replaceChildren();
    profitMore.hidden = true;
    if (!profitSettings.checkValidity()) {
        opportunityCrafts.textContent = 'Enter an auction cut from 0 to 100 percent.';
        return;
    }
    const ranked = crafts.filter(craft => craft.name.toLowerCase().includes(query) || String(craft.outputItemId) === query)
        .map(craft => {
            const key = JSON.stringify([characterId, craft.outputItemId, craft.name]);
            const units = craftYields.get(key) ?? 1;
            return { craft, key, units, margin: craftMargin(craft, units, cut) };
        }).sort((first, second) => (second.margin ?? -Infinity) - (first.margin ?? -Infinity) ||
            first.craft.name.localeCompare(second.craft.name));
    if (!ranked.length) {
        opportunityCrafts.textContent = crafts.length ? 'No recipes match this search.' : 'No learned recipes with an output item have been shared for this character.';
        return;
    }
    const page = ranked.slice(0, visibleCrafts);
    const report = tableOf(['Learned recipe', 'Units per craft', 'Whole-stack inputs', 'Output listing per unit', 'Estimated profit per craft', 'Price details'],
        page.map(({ craft }) => [craft.name, '', craft.materialCost == null ? 'Unpriced' : coinText(craft.materialCost),
            craft.output.lowUnitCopper == null ? priceStatuses[craft.output.status] : copperPerUnit(craft.output.lowUnitCopper), '', '']));
    const rows = report.querySelector('tbody').rows;
    page.forEach(({ craft, key, units, margin }, index) => {
        const cells = rows[index].cells;
        const yieldInput = document.createElement('input');
        yieldInput.type = 'number';
        yieldInput.min = '1';
        yieldInput.max = '100000';
        yieldInput.step = '1';
        yieldInput.required = true;
        yieldInput.value = units;
        yieldInput.setAttribute('aria-label', 'Units per craft for ' + craft.name);
        yieldInput.style.width = '7ch';
        function showMargin(value) {
            cells[4].textContent = value == null ? 'Unpriced' : (value < 0 ? '−' : '') + coinText(Math.abs(value));
        }
        yieldInput.addEventListener('change', () => {
            if (!yieldInput.reportValidity()) { yieldInput.value = craftYields.get(key) ?? 1; return; }
            craftYields.set(key, yieldInput.valueAsNumber);
            showMargin(craftMargin(craft, yieldInput.valueAsNumber, cut));
        });
        showMargin(margin);
        cells[1].append(yieldInput);
        const evidence = document.createElement('details');
        evidence.append(textElement('summary', 'Listings and inputs'));
        evidence.addEventListener('toggle', () => {
            if (!evidence.open || evidence.children.length > 1) return;
            appendCraftEvidence(evidence, craft.output, market, true);
            if (!craft.reagents?.length) evidence.append(textElement('p', 'Reagent quantities unavailable.'));
            for (const reagent of craft.reagents ?? []) appendCraftEvidence(evidence, reagent, market, false);
            const ids = [craft.outputItemId, ...(craft.reagents ?? []).map(row => row.itemId)];
            const unique = [...new Set(ids)].filter(id => id <= 2147483647);
            for (let offset = 0; offset < unique.length; offset += 12) {
                const command = '/fpool scan ' + unique.slice(offset, offset + 12).join(' ');
                const copy = textElement('button', 'Copy scan command');
                copy.type = 'button';
                copy.addEventListener('click', async () => {
                    try {
                        await navigator.clipboard.writeText(command);
                        copy.textContent = 'Copied scan command';
                    } catch {
                        copy.replaceWith(textElement('code', command));
                    }
                });
                evidence.append(copy);
            }
        });
        cells[5].append(evidence);
    });
    profitMore.hidden = page.length === ranked.length;
    opportunityCrafts.append(report);
}

function appendCraftEvidence(target, price, market, output) {
    const row = textElement('p', '');
    row.append(opportunityItem(price.itemId, market, Math.min(price.quantity, 100000)));
    const amount = output ? 'Output listing' : `${price.quantity.toLocaleString()} needed`;
    const coverage = price.estimate && !output ?
        `${coinText(price.estimate.copper)} for ${price.estimate.purchasedUnits.toLocaleString()} units` : '';
    const missing = price.estimate?.missingUnits ? `${price.estimate.missingUnits.toLocaleString()} units unpriced` : '';
    const details = [amount, coverage, missing, priceStatuses[price.status], price.observedAt && observed(price.observedAt)].filter(Boolean);
    row.append(document.createTextNode(' · ' + details.join(' · ')));
    target.append(row);
}
