const gearForm = document.querySelector('#gear-compare');
const gearPanel = document.querySelector('#gear-upgrades');
const gearResult = document.querySelector('#gear-result');
const gearItemInput = gearForm.elements.namedItem('item');
const gearFind = document.querySelector('#gear-find');
const gearSuggestions = document.querySelector('#gear-suggestions');
let gearBaseline;
let gearRequest;
let suggestionRequest;

function cancelGearComparison() {
    gearRequest?.abort();
    suggestionRequest?.abort();
    gearSuggestions.replaceChildren();
}

function setGearBaseline(sections) {
    const gear = sections.get('equipment');
    const level = sections.get('xp')?.data?.level;
    const entries = gear?.data?.entries.filter(entry => ![4, 19].includes(entry.slot)) ?? [];
    gearPanel.hidden = !entries.length;
    const key = JSON.stringify([characterSelect.value, level, entries]);
    if (gearBaseline?.key === key) return;
    cancelGearComparison();
    gearBaseline = { key, level, entries };
    gearResult.replaceChildren();
    const select = gearForm.elements.slot;
    select.replaceChildren(...entries.map(entry => new Option(equipmentSlots[entry.slot], entry.slot)));
}

function selectGearCandidate(itemId) {
    if (gearPanel.hidden) {
        status.textContent = 'Select one of your characters with an equipped gear snapshot to compare an item.';
        return;
    }
    gearItemInput.value = itemId;
    openDashboardView('inventory');
    gearPanel.scrollIntoView({ block: 'nearest' });
    gearForm.elements.slot.focus();
}

function parseGear(metadata) {
    if (typeof metadata?.html !== 'string') return null;
    const markup = document.createElement('template');
    markup.innerHTML = metadata.html;
    const slot = markup.content.querySelector('tt-double-line > span')?.textContent.trim();
    const lines = Array.from(markup.content.querySelectorAll('tt-line'), line => line.textContent.trim());
    const requirement = lines.find(line => /^Requires Level \d+/i.test(line));
    const stats = new Map();
    for (const line of lines) {
        const armor = line.match(/^([\d,]+) Armor$/i);
        const attribute = line.match(/^\+(\d+) (Strength|Agility|Stamina|Intellect|Spirit)$/i);
        if (armor) stats.set('Armor', Number(armor[1].replaceAll(',', '')));
        if (attribute) stats.set(attribute[2], Number(attribute[1]));
    }
    return { slot, stats, level: requirement ? Number(requirement.match(/\d+/)[0]) : null, lines };
}

const comparableSlots = new Map([
    [11, ['Finger']], [12, ['Finger']], [13, ['Trinket']], [14, ['Trinket']],
    [16, ['Main Hand', 'One-Hand', 'Two-Hand']], [17, ['Off Hand', 'Held In Off-hand', 'One-Hand']],
    [18, ['Ranged', 'Thrown', 'Relic']]
]);

function matchesGearSlot(item, slot) {
    return (comparableSlots.get(slot) || [equipmentSlots[slot]])
        .some(label => item?.slot?.toLowerCase() === label.toLowerCase());
}

gearForm.elements.slot.addEventListener('change', () => {
    cancelGearComparison();
    gearResult.replaceChildren();
});
gearFind.elements.stat.addEventListener('change', () => {
    suggestionRequest?.abort();
    gearSuggestions.replaceChildren();
});

gearFind.addEventListener('submit', async event => {
    event.preventDefault();
    const baseline = gearBaseline;
    const worn = baseline?.entries.find(entry => entry.slot === Number(gearForm.elements.slot.value));
    if (!worn) return;
    const stat = gearFind.elements.stat.value;
    suggestionRequest?.abort();
    suggestionRequest = new AbortController();
    const { signal } = suggestionRequest;
    gearSuggestions.textContent = 'Checking gear in shared prices and learned recipes…';
    try {
        const [sources, wornMetadata] = await Promise.all([
            requestGuild('/gear/candidates', signal), itemMetadata(worn.itemId)
        ]);
        if (signal.aborted) return;
        const equipped = parseGear(wornMetadata);
        if (!equipped?.slot) {
            gearSuggestions.textContent = 'Warcraft DB did not return the equipped item details.';
            return;
        }
        const priced = new Set(sources.pricedItems);
        const crafted = new Set(sources.recipeOutputs);
        const itemIds = [...new Set([...priced, ...crafted])].filter(id => id !== worn.itemId);
        const matches = [];
        let missing = 0;
        let next = 0;
        await Promise.all(Array.from({ length: Math.min(6, itemIds.length) }, async () => {
            while (!signal.aborted && next < itemIds.length) {
                const itemId = itemIds[next++];
                const metadata = await itemMetadata(itemId);
                const candidate = parseGear(metadata);
                if (!candidate) { missing++; continue; }
                if (!matchesGearSlot(candidate, worn.slot) ||
                    (baseline.level != null && candidate.level != null && candidate.level > baseline.level)) continue;
                const delta = (candidate.stats.get(stat) ?? 0) - (equipped.stats.get(stat) ?? 0);
                if (delta > 0) matches.push({ itemId, name: metadata.name || 'Item #' + itemId, delta });
            }
        }));
        if (signal.aborted) return;
        matches.sort((a, b) => b.delta - a.delta || a.name.localeCompare(b.name));
        gearSuggestions.replaceChildren();
        listReport(gearSuggestions, matches.slice(0, 10), 'No matching stat upgrades in the checked items.', (li, match) => {
            const button = textElement('button', match.name);
            button.type = 'button';
            button.addEventListener('click', () => {
                gearItemInput.value = match.itemId;
                gearForm.requestSubmit();
                gearResult.scrollIntoView({ block: 'nearest' });
            });
            const paths = [priced.has(match.itemId) && 'Auction quote', crafted.has(match.itemId) && 'Learned recipe'].filter(Boolean);
            li.append(button, textElement('span', ` +${match.delta} ${stat} · ${paths.join(' and ')}`, 'report-note'));
        });
        gearSuggestions.append(textElement('p', `Checked ${itemIds.length - missing} of ${itemIds.length} sampled items. ` +
            'Open an item to see tradeoffs, requirements, and available prices.', 'report-note'));
    } catch (error) {
        if (!signal.aborted) gearSuggestions.textContent = error.message;
    }
});

gearForm.addEventListener('submit', async event => {
    event.preventDefault();
    if (!gearBaseline || gearPanel.hidden) return;
    const baseline = gearBaseline;
    const current = baseline.entries.find(entry => entry.slot === Number(gearForm.elements.slot.value));
    const itemId = gearItemInput.valueAsNumber;
    if (!current || !Number.isSafeInteger(itemId) || itemId < 1) return;
    gearRequest?.abort();
    gearRequest = new AbortController();
    const { signal } = gearRequest;
    gearResult.textContent = 'Loading item details…';
    const [before, after, prices, recipes] = await Promise.allSettled([
        itemMetadata(current.itemId), itemMetadata(itemId),
        requestGuild('/market/prices?itemId=' + itemId, signal),
        requestGuild('/crafters?outputItemId=' + itemId, signal)
    ]);
    if (signal.aborted || gearPanel.hidden) return;
    gearResult.replaceChildren();
    const equipped = parseGear(before.value);
    const candidate = parseGear(after.value);
    gearResult.append(textElement('p', (before.value?.name || 'Item #' + current.itemId) + ' → ' +
        (after.value?.name || 'Item #' + itemId)));
    if (!equipped?.slot || !candidate?.slot) {
        gearResult.append(textElement('p', 'Slot or base stats unavailable from Warcraft DB.', 'report-note'));
    } else if (!matchesGearSlot(candidate, current.slot)) {
        gearResult.append(textElement('p', 'The candidate is listed for ' + candidate.slot + ', outside this slot comparison.', 'report-note'));
    } else {
        const names = new Set([...equipped.stats.keys(), ...candidate.stats.keys()]);
        listReport(gearResult, [...names], 'No comparable base armor or primary stats.', (li, name) => {
            const from = equipped.stats.get(name) ?? 0;
            const to = candidate.stats.get(name) ?? 0;
            const delta = to - from;
            li.append(rowHeading(name, `${from} → ${to} (${delta > 0 ? '+' : ''}${delta})`));
        });
        if (candidate.level != null) gearResult.append(textElement('p', 'Requires level ' + candidate.level +
            (baseline.level != null && candidate.level > baseline.level ? ' · Above your observed level' : ''), 'report-note'));
        const requirements = candidate.lines.filter(line => /^(Classes:|Requires (?!Level))/i.test(line));
        for (const line of requirements) gearResult.append(textElement('p', line, 'report-note'));
        gearResult.append(textElement('p', 'Base item stats only. Check weapon effects, enchants and other requirements in game.', 'report-note'));
    }
    const quotes = prices.value?.filter(quote => quote.kind === 'lowest-listing') ?? [];
    listReport(gearResult, quotes, prices.status === 'rejected' ? 'Auction quotes unavailable.' : 'No shared listing quote.',
        (li, quote) => li.append(rowHeading(quote.market + ' · ' + quote.source,
            coinText(quote.copper) + ' · ' + (quote.priceObservedAt ? observed(quote.priceObservedAt) : 'Price age unknown'))));
    const crafters = recipes.value?.filter(row => row.result?.length) ?? [];
    const scan = textElement('button', 'Show scanned listings');
    scan.type = 'button';
    scan.addEventListener('click', () => openAuctionScans(itemId, 1));
    gearResult.append(scan);
    if (crafters.length) {
        gearResult.append(textElement('p', 'Learned recipe reported by ' + crafters.map(row => row.character).join(', ')));
        const estimate = textElement('button', 'Estimate reagent cost');
        const target = textElement('div', '', 'craft-estimate');
        estimate.type = 'button';
        estimate.addEventListener('click', () => renderCraftEstimate(target, itemId, signal));
        gearResult.append(estimate, target);
    }
});
