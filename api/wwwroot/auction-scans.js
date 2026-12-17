const scanForm = document.querySelector('#scan-search');
const scanStatus = document.querySelector('#scan-status');
const scanResult = document.querySelector('#scan-result');
let scanRequest;
let selectedAuctionMarket;

connection.addEventListener('input', () => {
    scanRequest?.abort();
    selectedAuctionMarket = undefined;
    scanStatus.textContent = '';
    scanResult.replaceChildren();
});
scanForm.addEventListener('submit', event => {
    event.preventDefault();
    showAuctionScans(selectedAuctionMarket);
});

function openAuctionScans(itemId, quantity) {
    const value = String(itemId);
    const picker = scanForm.elements.itemId;
    if (![...picker.options].some(option => option.value === value))
        picker.add(new Option('Item #' + value, value));
    picker.value = value;
    if (quantity != null) scanForm.elements.quantity.value = quantity;
    openDashboardView('auction-scans');
    scanForm.requestSubmit();
}

function copperPerUnit(value) {
    return Number.isInteger(value) ? coinText(value) : value.toLocaleString(undefined, { maximumFractionDigits: 3 }) + ' copper';
}

function variantName(variant) {
    return variant || 'Variant unavailable';
}

function tableOf(headers, rows) {
    const wrapper = textElement('div', '', 'table-wrap');
    const table = document.createElement('table');
    const head = table.createTHead().insertRow();
    for (const title of headers) {
        const cell = textElement('th', title);
        cell.scope = 'col';
        head.append(cell);
    }
    const body = table.createTBody();
    for (const row of rows) {
        const tr = body.insertRow();
        for (const value of row) tr.insertCell().textContent = value;
    }
    wrapper.append(table);
    return wrapper;
}

async function showAuctionScans(market, observation) {
    if (!connection.reportValidity() || !scanForm.reportValidity()) return;
    scanRequest?.abort();
    scanRequest = new AbortController();
    const { signal } = scanRequest;
    const { itemId, quantity } = Object.fromEntries(new FormData(scanForm));
    const query = new URLSearchParams({ itemId, quantity });
    if (market) query.set('market', market);
    if (observation) query.set('observedAtUnix', observation);
    scanStatus.textContent = 'Loading shared scans…';
    scanResult.replaceChildren();
    try {
        const data = await requestGuild('/market/scans?' + query, signal);
        if (signal.aborted) return;
        if (!data.selected) {
            if (market && data.markets.length && !data.markets.includes(market)) {
                showAuctionScans();
                return;
            }
            scanStatus.textContent = 'No shared scan for item #' + itemId + '.';
            return;
        }
        const scan = data.selected;
        selectedAuctionMarket = scan.market;
        const metadata = await itemMetadata(Number(itemId));
        if (signal.aborted) return;
        scanStatus.textContent = (metadata?.name || 'Item #' + itemId) + ' · Observed ' + observed(scan.observedAt);
        const selectors = textElement('div', '', 'scan-selectors');
        const marketLabel = textElement('label', 'Market');
        const marketPicker = document.createElement('select');
        for (const option of data.markets) marketPicker.add(new Option(option, option));
        marketPicker.value = scan.market;
        marketPicker.addEventListener('change', () => showAuctionScans(marketPicker.value));
        marketLabel.append(marketPicker);
        const dateLabel = textElement('label', 'Observed scan');
        const datePicker = document.createElement('select');
        for (const point of data.history) datePicker.add(new Option(new Date(point.observedAt).toLocaleString(), Date.parse(point.observedAt) / 1000));
        datePicker.value = String(Date.parse(scan.observedAt) / 1000);
        datePicker.addEventListener('change', () => showAuctionScans(scan.market, datePicker.value));
        dateLabel.append(datePicker);
        selectors.append(marketLabel, dateLabel);
        scanResult.append(selectors, textElement('p', (scan.partial ? 'Partial scan' : 'Client response read') + ' · ' +
            `${scan.rowsRead.toLocaleString()} of ${scan.rowsReported.toLocaleString()} reported auction rows read · Synced ${new Date(scan.syncedAt).toLocaleString()}`, 'report-note'));
        if (!scan.variants.length) scanResult.append(textElement('p', 'No buyout listings were observed for this item in the response.'));
        for (const variant of scan.variants) {
            const panel = textElement('section', '', 'inventory-panel scan-variant');
            panel.append(textElement('h3', variantName(variant.variant)));
            const price = variant.estimate;
            const description = `${price.purchasedUnits.toLocaleString()} units in whole stacks · ${coinText(price.copper)}`;
            panel.append(textElement('p', description + (price.missingUnits ? ` · ${price.missingUnits.toLocaleString()} units unpriced` : '')));
            panel.append(tableOf(['Copper per unit', 'Stack buyout', 'Stack size', 'Listings', 'Units'], variant.tiers.map(tier => [
                copperPerUnit(tier.stackCopper / tier.stackSize), coinText(tier.stackCopper), tier.stackSize.toLocaleString(),
                tier.listingCount.toLocaleString(), (tier.listingCount * tier.stackSize).toLocaleString()
            ])));
            scanResult.append(panel);
        }
        const history = document.createElement('details');
        history.append(textElement('summary', 'Scanned price and quantity history'));
        history.append(tableOf(['Observed', 'Coverage', 'Variant', 'Lowest per unit', 'Highest per unit', 'Units'], data.history.flatMap(point => {
            const columns = [new Date(point.observedAt).toLocaleString(), point.partial ? 'Partial' : 'Client response'];
            return point.variants.length ? point.variants.map(variant => [...columns, variantName(variant.variant),
                copperPerUnit(variant.lowUnitCopper), copperPerUnit(variant.highUnitCopper), variant.units.toLocaleString()]) :
                [[...columns, 'No listings observed', '—', '—', '—']];
        })));
        scanResult.append(scanTrends(data.history), history, textElement('p', 'Estimates use the observed listings, starting with the lowest unit price. Listings may change after a scan.', 'report-note'));
    } catch (error) {
        if (!signal.aborted) scanStatus.textContent = error.message;
    }
}

function scanTrends(history) {
    const group = textElement('div', '');
    const variants = [...new Set(history.flatMap(point => point.variants.map(row => row.variant)))];
    if (!variants.length) return group;
    const label = textElement('label', 'History variant', 'history-series');
    const select = document.createElement('select');
    variants.forEach((variant, index) => select.add(new Option(variantName(variant), index)));
    label.append(select);
    const plots = textElement('div', '', 'history-plot');
    group.append(label, plots);
    function draw() {
        const variant = variants[Number(select.value)];
        const points = history.flatMap(point => point.variants.filter(row => row.variant === variant)
            .map(row => ({ ...row, at: Date.parse(point.observedAt) })));
        const values = key => points.map(point => [point.at, point[key]]);
        const priceChart = trendPlot([{ points: values('lowUnitCopper') }, { points: values('highUnitCopper'), color: '#8ac7e9' }]);
        const unitsChart = trendPlot([{ points: values('units') }]);
        const dates = textElement('div', '', 'history-dates');
        dates.append(textElement('span', new Date(points.at(-1).at).toLocaleDateString()),
            textElement('span', new Date(points[0].at).toLocaleDateString()));
        plots.replaceChildren(textElement('h4', 'Unit prices · Gold dots lowest, blue dots highest'), priceChart,
            textElement('h4', 'Observed units'), unitsChart, dates);
    }
    select.addEventListener('change', draw);
    draw();
    return group;
}

async function renderCraftEstimate(target, itemId, signal, market) {
    target.textContent = 'Reading shared scans for the recipe…';
    const query = new URLSearchParams({ outputItemId: itemId });
    if (market) query.set('market', market);
    try {
        let data = await requestGuild('/crafting/estimate?' + query, signal);
        if (!market && selectedAuctionMarket && data.markets.includes(selectedAuctionMarket) && data.market !== selectedAuctionMarket) {
            query.set('market', selectedAuctionMarket);
            data = await requestGuild('/crafting/estimate?' + query, signal);
        }
        if (signal.aborted || !target.isConnected) return;
        target.replaceChildren();
        if (!data.recipes.length) {
            target.textContent = 'No shared recipe for this item.';
            return;
        }
        if (data.markets.length) {
            const label = textElement('label', 'Market');
            const picker = document.createElement('select');
            for (const option of data.markets) picker.add(new Option(option, option));
            picker.value = data.market;
            picker.addEventListener('change', () => renderCraftEstimate(target, itemId, signal, picker.value));
            label.append(picker);
            target.append(label);
        }
        for (const recipe of data.recipes) {
            target.append(textElement('h4', `${recipe.name} · ${recipe.character}`));
            if (!recipe.reagents?.length) {
                target.append(textElement('p', 'Reagent quantities unavailable.'));
                continue;
            }
            const money = recipe.reagents.reduce((total, row) => total + (row.estimate?.copper ?? 0), 0);
            const unpriced = recipe.reagents.some(row => !row.estimate || row.estimate.missingUnits > 0);
            target.append(textElement('p', (unpriced ? 'Priced portion ' : 'Estimated buy cost ') + coinText(money)));
            listReport(target, recipe.reagents, '', (li, row) => {
                const title = textElement('button', 'Item #' + row.itemId);
                title.type = 'button';
                title.addEventListener('click', () => openAuctionScans(row.itemId, row.quantity));
                itemMetadata(row.itemId).then(metadata => { if (metadata?.name) title.textContent = metadata.name; });
                const detail = row.estimate ? `${coinText(row.estimate.copper)} · ${row.estimate.missingUnits} unpriced` :
                    row.ambiguous ? 'Unpriced · Multiple variants observed' : 'Unpriced · No usable scanned listings';
                li.append(title, textElement('span', ` × ${row.quantity} · ${detail}`, 'report-value'));
                if (row.observedAt) li.append(textElement('p', (row.partial ? 'Partial scan · ' : '') + observed(row.observedAt), 'report-note'));
            });
        }
        target.append(textElement('p', 'Estimate covers all recipe inputs. Enter a smaller quantity in the scan view for reagents you already have.', 'report-note'));
    } catch (error) {
        if (!signal.aborted && target.isConnected) target.textContent = error.message;
    }
}
