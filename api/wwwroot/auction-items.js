const priceItemPicker = document.querySelector('#price-item-picker');
const scanItemPicker = document.querySelector('#scan-item-picker');
const priceView = document.querySelector('#guild-search');
const scanView = document.querySelector('#auction-scans');
let auctionItemsRequest;
let auctionItemsLoaded = false;

function resetAuctionPicker(picker, text) {
    picker.replaceChildren(new Option(text, ''));
}

connection.addEventListener('input', () => {
    auctionItemsRequest?.abort();
    auctionItemsRequest = undefined;
    auctionItemsLoaded = false;
    resetAuctionPicker(priceItemPicker, 'Choose an observed item');
    resetAuctionPicker(scanItemPicker, 'Choose a scanned item');
});
document.addEventListener('dashboard-view-change', loadVisibleAuctionItems);
connection.addEventListener('submit', loadVisibleAuctionItems);
kind.addEventListener('change', loadVisibleAuctionItems);
priceItemPicker.addEventListener('change', () => {
    if (priceItemPicker.value) form.requestSubmit();
    else {
        request?.abort();
        table.hidden = true;
        body.replaceChildren();
        status.textContent = '';
    }
});
loadVisibleAuctionItems();

async function loadVisibleAuctionItems() {
    const pricesVisible = !priceView.hidden && kind.value === 'market';
    if ((!pricesVisible && scanView.hidden) || !connection.checkValidity() || auctionItemsLoaded || auctionItemsRequest) return;
    auctionItemsRequest = new AbortController();
    const { signal } = auctionItemsRequest;
    try {
        const items = await requestGuild('/market/items', signal);
        if (signal.aborted) return;
        auctionItemsLoaded = true;
        fillAuctionPicker(priceItemPicker, items.quotes, 'Choose an observed item', 'No shared auction prices');
        fillAuctionPicker(scanItemPicker, items.scans, 'Choose a scanned item', 'No shared auction scans');

        // Resolve a limited number of unknown names through the same catalog used by item tooltips.
        const ids = [...new Set([...items.scans, ...items.quotes].filter(item => !item.name).map(item => item.itemId))].slice(0, 32);
        for (let offset = 0; offset < ids.length && !signal.aborted; offset += 6) {
            await Promise.all(ids.slice(offset, offset + 6).map(async id => {
                const metadata = await itemMetadata(id);
                if (!metadata?.name || signal.aborted) return;
                for (const picker of [priceItemPicker, scanItemPicker]) {
                    const option = [...picker.options].find(entry => entry.value === String(id));
                    if (option) option.text = metadata.name;
                }
            }));
        }
    } catch (error) {
        if (!signal.aborted) {
            for (const picker of [priceItemPicker, scanItemPicker]) picker.options[0].text = 'Could not load items';
        }
    } finally {
        if (!signal.aborted) auctionItemsRequest = undefined;
    }
}

function fillAuctionPicker(picker, items, placeholder, empty) {
    const selected = picker.selectedOptions[0];
    resetAuctionPicker(picker, items.length ? placeholder : empty);
    for (const item of items) picker.add(new Option(item.name || 'Item #' + item.itemId, item.itemId));
    if (selected?.value) {
        if (!items.some(item => String(item.itemId) === selected.value)) picker.add(selected);
        picker.value = selected.value;
    }
}
