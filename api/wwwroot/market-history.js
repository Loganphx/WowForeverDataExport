const historyForm = document.querySelector('#history-search');
const historyStatus = document.querySelector('#history-status');
const historyResult = document.querySelector('#history-result');
const historyItemInput = historyForm.elements.namedItem('item');
let historyRequest;

connection.addEventListener('input', () => {
    historyRequest?.abort();
    historyStatus.textContent = '';
    historyResult.replaceChildren();
});
historyForm.addEventListener('submit', event => {
    event.preventDefault();
    showMarketHistory(historyItemInput.value.trim());
});

async function showMarketHistory(item, name) {
    if (!connection.reportValidity() || !item) return;
    const params = new URLSearchParams(/^[1-9][0-9]*$/.test(item) ? { itemId: item } : { query: item });
    historyRequest?.abort();
    historyRequest = new AbortController();
    const { signal } = historyRequest;
    historyItemInput.value = item;
    historyResult.replaceChildren();
    historyStatus.textContent = 'Loading price history…';
    if (name) document.querySelector('#history').scrollIntoView({ block: 'start' });
    try {
        const rows = await requestGuild('/market/history?' + params, signal);
        if (signal.aborted) return;
        if (!rows.length) {
            historyStatus.textContent = 'No shared price history matches this search.';
            return;
        }
        historyStatus.textContent = name || (params.has('itemId') ? 'Item #' + item : 'Price history for ' + item);
        const series = new Map();
        for (const quote of rows) {
            const key = JSON.stringify([quote.itemId, quote.market, quote.source, quote.kind]);
            if (!series.has(key)) series.set(key, []);
            series.get(key).push(quote);
        }
        const select = document.createElement('select');
        const label = textElement('label', 'Market and source', 'history-series');
        const groups = [...series.values()];
        for (const [index, [quote]] of groups.entries()) {
            const kind = quote.kind === 'market-average' ? 'Market average' :
                quote.kind === 'last-seen-listing' ? 'Last seen listing' : 'Lowest listing';
            select.add(new Option(`${quote.name || 'Item #' + quote.itemId} · ${quote.market} · ${quote.source} · ${kind}`, index));
        }
        label.append(select);
        const plot = textElement('div', '', 'history-plot');
        historyResult.append(label, plot);
        const draw = () => renderPriceSeries(plot, groups[Number(select.value)]);
        select.addEventListener('change', draw);
        draw();
    } catch (error) {
        if (!signal.aborted) historyStatus.textContent = error.message;
    }
}

function renderPriceSeries(container, quotes) {
    const times = quotes.map(quote => new Date(quote.priceObservedAt || quote.exportedAt));
    const prices = quotes.map(quote => quote.copper);
    const minimum = Math.min(...prices);
    const maximum = Math.max(...prices);
    const chart = trendPlot([{ points: times.map((time, index) => [time.getTime(), prices[index]]) }]);
    const summary = textElement('p', `${quotes.length} samples · ${coinText(minimum)} to ${coinText(maximum)}`);
    const dates = textElement('div', '', 'history-dates');
    dates.append(textElement('span', times[0].toLocaleDateString()), textElement('span', times.at(-1).toLocaleDateString()));
    const note = textElement('p', quotes[0].priceObservedAt ? 'Time is the reported listing observation.' :
        'Time is when the cached price was exported. The underlying price age is unknown.', 'report-note');
    const details = document.createElement('details');
    details.append(textElement('summary', 'Recent observations'));
    listReport(details, quotes.slice(-30).reverse(), '', (li, quote) => li.append(rowHeading(
        new Date(quote.priceObservedAt || quote.exportedAt).toLocaleString(), coinText(quote.copper))));
    container.replaceChildren(summary, chart, dates, note, details);
}

function trendPlot(series) {
    const points = series.flatMap(entry => entry.points);
    const start = Math.min(...points.map(point => point[0]));
    const duration = Math.max(...points.map(point => point[0])) - start;
    const minimum = Math.min(...points.map(point => point[1]));
    const maximum = Math.max(...points.map(point => point[1]));
    const element = tag => document.createElementNS('http://www.w3.org/2000/svg', tag);
    const chart = element('svg');
    chart.setAttribute('viewBox', '0 0 720 145');
    chart.setAttribute('aria-hidden', 'true');
    for (const { points, color } of series) {
        for (const [time, value] of points) {
            const dot = element('circle');
            dot.setAttribute('cx', duration ? 10 + (time - start) / duration * 700 : 360);
            dot.setAttribute('cy', maximum > minimum ? 10 + (maximum - value) / (maximum - minimum) * 125 : 72);
            dot.setAttribute('r', 3);
            if (color) dot.setAttribute('fill', color);
            chart.append(dot);
        }
    }
    return chart;
}
