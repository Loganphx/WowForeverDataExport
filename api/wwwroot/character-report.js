const reportSections = [
    ['xp', 'Experience', renderExperience],
    ['professions', 'Professions', renderProfessions],
    ['quests', 'Active quests', renderQuests],
    ['recipes', 'Learned recipes', renderRecipes],
    ['travel', 'Location', renderTravel]
];

function renderCharacterReport(sections) {
    const equipment = document.querySelector('#equipment-report');
    const heading = textElement('h3', 'Equipped gear');
    heading.id = 'equipment-title';
    equipment.replaceChildren(heading);
    const gear = sections.get('equipment');
    if (gear) renderCharacterSection(equipment, gear, renderGear);
    else equipment.append(textElement('p', 'View your own equipped gear with your upload token.', 'inventory-empty'));

    const report = document.querySelector('#character-report');
    report.replaceChildren();
    for (const [category, title, render] of reportSections) {
        const section = sections.get(category);
        if (!section) continue;
        const card = textElement('section', '', 'inventory-panel report-card report-' + category);
        card.append(textElement('h3', title));
        renderCharacterSection(card, section, render);
        report.append(card);
    }
}

function renderCharacterSection(card, section, render) {
    if (section.status !== 'known') {
        card.append(textElement('p', section.status === 'unknown' ? 'No observation yet' : 'Not shared', 'inventory-empty'));
        return;
    }
    card.append(textElement('p', 'Observed ' + observed(section.observedAt) +
        ' \u00b7 Synced ' + new Date(section.syncedAt).toLocaleString(), 'inventory-time'));
    if (section.data.partial)
        card.append(textElement('p', 'Partial snapshot. Some entries were unavailable at capture.', 'report-note'));
    render(card, section.data);
}

const characterEquipment = document.querySelector('#character-equipment');
let armoryImage = document.querySelector('#armory-render');
let croppedArmoryImage;
const armoryLink = document.querySelector('#armory-link');
const armoryStatus = document.querySelector('#armory-status');
let armoryRequest;

function clearArmoryAppearance() {
    armoryRequest?.abort();
    armoryRequest = undefined;
    characterEquipment.hidden = true;
    armoryImage.hidden = armoryLink.hidden = true;
    croppedArmoryImage?.remove();
    croppedArmoryImage = undefined;
    armoryImage.removeAttribute('src');
    armoryLink.removeAttribute('href');
}

async function showArmoryAppearance(name) {
    if (armoryRequest) return;
    armoryRequest = new AbortController();
    const { signal } = armoryRequest;
    characterEquipment.hidden = false;
    armoryStatus.textContent = 'Loading Armory render…';
    armoryStatus.hidden = false;
    const unavailable = 'No current render available from Blizzard Armory.';
    try {
        const appearance = await requestGuild('/inventory/' + encodeURIComponent(characterSelect.value) + '/appearance', signal);
        if (signal.aborted) return;
        if (appearance.profile) {
            armoryLink.href = appearance.profile;
            armoryLink.hidden = false;
        }
        if (!appearance.image) {
            armoryStatus.textContent = unavailable;
            return;
        }
        const image = armoryImage.cloneNode();
        armoryImage.replaceWith(image);
        armoryImage = image;
        image.alt = name + ' in Blizzard Armory';
        image.crossOrigin = 'anonymous';
        image.onload = () => {
            if (signal.aborted) return;
            croppedArmoryImage = cropArmoryImage(image);
            if (croppedArmoryImage) image.after(croppedArmoryImage);
            else image.hidden = false;
            armoryStatus.hidden = true;
        };
        image.onerror = () => {
            if (signal.aborted) return;
            if (image.crossOrigin) {
                image.removeAttribute('crossorigin');
                image.src = appearance.image;
            } else armoryStatus.textContent = unavailable;
        };
        image.src = appearance.image;
    } catch {
        if (!signal.aborted) armoryStatus.textContent = unavailable;
    }
}

function cropArmoryImage(image) {
    if (!image.naturalWidth || !image.naturalHeight || !image.crossOrigin) return;
    const scale = Math.min(1, 768 / Math.max(image.naturalWidth, image.naturalHeight));
    const canvas = document.createElement('canvas');
    const width = canvas.width = Math.max(1, Math.round(image.naturalWidth * scale));
    const height = canvas.height = Math.max(1, Math.round(image.naturalHeight * scale));
    const context = canvas.getContext('2d');
    if (!context) return;

    context.drawImage(image, 0, 0, width, height);
    let pixels;
    try {
        pixels = context.getImageData(0, 0, width, height).data;
    } catch {
        return;
    }
    let left = width, top = height, right = 0, bottom = 0;
    for (let y = 0; y < height; y++) {
        for (let x = 0; x < width; x++) {
            if (pixels[(y * width + x) * 4 + 3] === 0) continue;
            left = Math.min(left, x);
            top = Math.min(top, y);
            right = Math.max(right, x + 1);
            bottom = Math.max(bottom, y + 1);
        }
    }
    if (right <= left || bottom <= top) return;
    canvas.width = right - left;
    canvas.height = bottom - top;
    context.drawImage(image, left * image.naturalWidth / width, top * image.naturalHeight / height,
        canvas.width * image.naturalWidth / width, canvas.height * image.naturalHeight / height,
        0, 0, canvas.width, canvas.height);
    canvas.setAttribute('role', 'img');
    canvas.setAttribute('aria-label', image.alt);
    return canvas;
}

function progressMeter(label, value, maximum) {
    const meter = document.createElement('progress');
    meter.max = maximum;
    meter.value = Math.max(0, Math.min(value, maximum));
    meter.setAttribute('aria-label', label);
    return meter;
}

function renderExperience(card, xp) {
    card.append(textElement('strong', 'Level ' + xp.level, 'xp-level'));
    const target = xp.maximum > 0;
    const summary = xp.current.toLocaleString() + (target ? ' / ' + xp.maximum.toLocaleString() : '') + ' XP';
    card.append(textElement('p', summary, 'report-value'));
    if (target) card.append(progressMeter(summary, xp.current, xp.maximum));
    if (xp.rested != null) card.append(textElement('p', xp.rested.toLocaleString() + ' rested XP', 'report-note'));
}

function listReport(card, entries, emptyMessage, render) {
    if (!entries.length) {
        card.append(textElement('p', emptyMessage, 'inventory-empty'));
        return;
    }
    const list = textElement('ul', '', 'report-list');
    for (const entry of entries) {
        const li = document.createElement('li');
        render(li, entry);
        list.append(li);
    }
    card.append(list);
}

function rowHeading(name, detail) {
    const line = textElement('div', '', 'report-row');
    line.append(textElement('strong', name), textElement('span', detail, 'report-value'));
    return line;
}

function renderProfessions(card, data) {
    listReport(card, data.entries, 'No professions observed', (li, profession) => {
        const maximum = profession.maximum;
        const balance = profession.rank + (maximum > 0 ? ' / ' + maximum : '');
        li.append(rowHeading(profession.name, balance));
        if (maximum > 0) li.append(progressMeter(profession.name + ' rank ' + balance, profession.rank, maximum));
    });
}

function renderRecipes(card, recipes) {
    const details = document.createElement('details');
    details.append(textElement('summary', recipes.length.toLocaleString() + ' learned recipes'));
    listReport(details, recipes, 'No learned recipes observed', (li, recipe) => {
        li.append(rowHeading(recipe.name, recipe.outputItemId ? 'Output #' + recipe.outputItemId : ''));
    });
    card.append(details);
}

function renderTravel(card, points) {
    if (!points.length) {
        card.append(textElement('p', 'No travel points in the last seven days', 'inventory-empty'));
        return;
    }

    const chronological = [...points].sort((a, b) => b.at - a.at);
    const latest = chronological[0];
    card.append(rowHeading(latest.zone || 'Map ' + latest.mapId, travelCoordinates(latest)));
    const zones = new Map();
    const days = new Map();
    for (const point of chronological) {
        if (!zones.has(point.mapId)) zones.set(point.mapId, []);
        zones.get(point.mapId).push(point);
        const day = new Date(point.at * 1000).toDateString();
        if (!days.has(day)) days.set(day, []);
        days.get(day).push(point);
    }
    const zone = document.createElement('select');
    for (const [id, entries] of zones)
        zone.add(new Option(entries[0].zone || 'Map ' + id, id));
    const picker = textElement('label', 'Zone', 'travel-picker');
    picker.append(zone);
    const view = textElement('div', '', 'travel-map-view');
    view.tabIndex = -1;
    const layout = textElement('div', '', 'travel-layout');
    const mapColumn = document.createElement('div');
    mapColumn.append(picker, view);
    const history = textElement('section', '', 'travel-history');
    history.setAttribute('aria-label', 'Location history');
    history.append(textElement('h4', 'Location history'));
    layout.append(mapColumn, history);
    card.append(layout);

    let selectedPoint;
    let selectedButton;
    for (const [day, entries] of days) {
        const date = textElement('details', '', 'travel-date');
        date.open = day === days.keys().next().value;
        date.append(textElement('summary', new Date(entries[0].at * 1000).toLocaleDateString(undefined,
            { weekday: 'short', month: 'short', day: 'numeric' }) + ' (' + entries.length + ')'));
        const records = textElement('ol', '', 'travel-records');
        for (const point of entries) {
            const record = document.createElement('li');
            const button = textElement('button', '', 'travel-record');
            button.type = 'button';
            button.append(textElement('time', new Date(point.at * 1000).toLocaleTimeString(undefined,
                { hour: 'numeric', minute: '2-digit', second: '2-digit' }), 'travel-time'),
                textElement('strong', point.zone || 'Map ' + point.mapId),
                textElement('span', travelCoordinates(point), 'report-note'));
            button.firstElementChild.dateTime = new Date(point.at * 1000).toISOString();
            button.addEventListener('click', () => {
                selectedButton?.removeAttribute('aria-current');
                selectedButton = button;
                button.setAttribute('aria-current', 'true');
                selectedPoint = point;
                zone.value = String(point.mapId);
                draw();
                if (window.matchMedia('(max-width: 800px)').matches) view.scrollIntoView({ block: 'nearest' });
            });
            record.append(button);
            records.append(record);
        }
        date.append(records);
        history.append(date);
    }

    function draw() {
        const entries = zones.get(Number(zone.value));
        const located = entries.filter(point => point.x != null && point.y != null);
        view.replaceChildren();
        if (located.length) {
            const map = textElement('div', '', 'travel-map');
            map.setAttribute('role', 'img');
            map.setAttribute('aria-label', 'Recorded travel in ' + zone.options[zone.selectedIndex].text);
            const art = entries.find(point => point.art)?.art;
            const state = textElement('p', art ? '' : 'Zone art unavailable. Showing the coordinate grid.', 'report-note');
            if (art) {
                map.style.aspectRatio = art.width + ' / ' + art.height;
                const columns = Math.ceil(art.width / art.tileWidth);
                art.tiles.forEach((id, index) => {
                    const tile = document.createElement('img');
                    tile.alt = '';
                    tile.referrerPolicy = 'no-referrer';
                    tile.style.left = ((index % columns) * art.tileWidth / art.width * 100) + '%';
                    tile.style.top = (Math.floor(index / columns) * art.tileHeight / art.height * 100) + '%';
                    tile.style.width = (art.tileWidth / art.width * 100) + '%';
                    tile.style.height = (art.tileHeight / art.height * 100) + '%';
                    tile.addEventListener('error', () => {
                        state.textContent = 'Some zone art is unavailable.';
                        tile.remove();
                    });
                    tile.src = safeIcon(id);
                    map.append(tile);
                });
            }
            if (art) {
                const explored = entries.find(point => point.explored)?.explored ?? [];
                for (const part of explored) {
                    const overlay = textElement('span', '', 'travel-overlay');
                    overlay.style.left = part.x / art.width * 100 + '%';
                    overlay.style.top = part.y / art.height * 100 + '%';
                    overlay.style.width = part.width / art.width * 100 + '%';
                    overlay.style.height = part.height / art.height * 100 + '%';
                    const image = document.createElement('img');
                    image.alt = '';
                    image.referrerPolicy = 'no-referrer';
                    image.addEventListener('load', () => {
                        image.style.width = image.naturalWidth / part.width * 100 + '%';
                        image.style.height = image.naturalHeight / part.height * 100 + '%';
                    });
                    image.addEventListener('error', () => {
                        state.textContent = 'Some explored map art is unavailable.';
                        overlay.remove();
                    });
                    image.src = safeIcon(part.id);
                    overlay.append(image);
                    map.append(overlay);
                }
            }
            const landmarks = entries.find(point => point.landmarks)?.landmarks ?? [];
            for (const point of landmarks) {
                const marker = textElement('span', '', 'travel-landmark');
                marker.style.left = point.x / 100 + '%';
                marker.style.top = point.y / 100 + '%';
                marker.title = point.name;
                marker.append(textElement('span', point.name, 'travel-landmark-label'));
                map.append(marker);
            }
            for (const [index, point] of [...located].reverse().entries()) {
                const emphasis = point === selectedPoint ? ' selected' :
                    index === located.length - 1 ? ' latest' : '';
                const marker = textElement('span', '', 'travel-marker' + emphasis);
                marker.style.left = point.x / 100 + '%';
                marker.style.top = point.y / 100 + '%';
                marker.title = travelCoordinates(point) + ' (' + new Date(point.at * 1000).toLocaleString() + ')';
                map.append(marker);
            }
            view.append(map, state);
        }
        if (selectedPoint) {
            const summary = new Date(selectedPoint.at * 1000).toLocaleString() + ' / ' + travelCoordinates(selectedPoint);
            const selection = textElement('p', summary, 'report-value travel-selection');
            selection.setAttribute('role', 'status');
            view.append(selection);
        } else if (!located.length) {
            view.append(textElement('p', 'Coordinates are unavailable for this zone.', 'report-note'));
        }
    }
    zone.addEventListener('change', () => {
        selectedButton?.removeAttribute('aria-current');
        selectedButton = undefined;
        selectedPoint = undefined;
        draw();
    });
    draw();
}

function travelCoordinates(point) {
    return point.x == null || point.y == null ? 'Coordinates unavailable' :
        (point.x / 100).toFixed(2) + ', ' + (point.y / 100).toFixed(2);
}

const equipmentSlots = [
    '', 'Head', 'Neck', 'Shoulders', 'Shirt', 'Chest', 'Waist', 'Legs', 'Feet',
    'Wrists', 'Hands', 'Ring 1', 'Ring 2', 'Trinket 1', 'Trinket 2', 'Back',
    'Main hand', 'Off hand', 'Ranged', 'Tabard'
];

function renderGear(card, data) {
    if (data.armor != null) card.append(textElement('p', data.armor.toLocaleString() + ' armor', 'report-value'));
    const entries = data.entries;
    if (!entries.length) {
        card.append(textElement('p', 'No equipped items observed', 'inventory-empty'));
        return;
    }
    const list = textElement('ul', '', 'gear-grid');
    for (const item of [...entries].sort((a, b) => a.slot - b.slot)) {
        const slotName = equipmentSlots[item.slot] || 'Slot ' + item.slot;
        const tile = itemTile(item, slotName);
        const li = textElement('li', '', 'gear-entry');
        const icon = textElement('ul', '', 'gear-icon');
        icon.append(tile);
        li.append(icon, textElement('span', slotName, 'gear-label'));
        list.append(li);
    }
    card.append(list);
}

const reputationNames = ['', 'Hated', 'Hostile', 'Unfriendly', 'Neutral', 'Friendly', 'Honored', 'Revered', 'Exalted'];

function renderReputations(card, data) {
    listReport(card, data.entries, 'No reputations observed', (li, faction) => {
        const standing = faction.standingName || reputationNames[faction.standing] || 'Standing ' + faction.standing;
        li.append(rowHeading(faction.name, standing));
        const maximum = faction.maximum - faction.minimum;
        const progress = Math.min(maximum, Math.max(0, faction.current - faction.minimum));
        if (maximum > 0) {
            const summary = progress.toLocaleString() + ' / ' + maximum.toLocaleString();
            li.append(progressMeter(faction.name + ' ' + summary, progress, maximum),
                textElement('span', summary, 'report-note'));
        }
    });
}

function renderQuests(card, data) {
    listReport(card, data.entries, 'No active quests observed', (li, quest) => {
        const status = quest.ready === true ? 'Ready to turn in' : quest.ready === false ? 'In progress' : 'Status unknown';
        if (!quest.objectives?.length) {
            li.append(rowHeading(quest.title, status));
            return;
        }
        const details = document.createElement('details');
        const summary = document.createElement('summary');
        summary.append(rowHeading(quest.title, status));
        const objectives = textElement('ul', '', 'quest-objectives');
        for (const objective of quest.objectives) {
            const counts = objective.required > 0 && objective.fulfilled != null
                ? objective.fulfilled + ' / ' + objective.required
                : objective.complete === true ? 'Complete' : '';
            const objectiveRow = document.createElement('li');
            objectiveRow.append(textElement('span', objective.text));
            if (counts) objectiveRow.append(textElement('span', counts, 'report-value'));
            objectives.append(objectiveRow);
        }
        details.append(summary, objectives);
        li.append(details);
    });
}
