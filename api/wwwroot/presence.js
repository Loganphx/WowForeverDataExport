const presenceButton = document.querySelector('#presence-refresh');
const presenceStatus = document.querySelector('#presence-status');
const presenceResults = document.querySelector('#presence-results');
let presenceRequest;
let presenceLoaded = local;
let lastPresenceRender;

connection.addEventListener('input', () => {
    presenceRequest?.abort();
    presenceLoaded = local;
    lastPresenceRender = undefined;
    presenceStatus.textContent = '';
    presenceResults.replaceChildren();
});
connection.addEventListener('submit', loadGuildPresence);
presenceButton.addEventListener('click', loadGuildPresence);
if (local) loadGuildPresence();
window.setInterval(() => {
    if (presenceLoaded && !document.hidden && !presenceRequest) loadGuildPresence(true);
}, 10000);

async function loadGuildPresence(quiet = false) {
    if (!connection.reportValidity()) return;
    presenceRequest?.abort();
    presenceRequest = new AbortController();
    const { signal } = presenceRequest;
    presenceLoaded = true;
    if (quiet !== true) presenceStatus.textContent = 'Loading guild presence…';
    try {
        const realms = await requestGuild('/presence', signal);
        if (signal.aborted) return;
        const renderKey = JSON.stringify([realms, realms.map(realm => Math.floor((Date.now() - Date.parse(realm.observedAt)) / 60000))]);
        if (renderKey !== lastPresenceRender) {
            const expanded = Array.from(presenceResults.querySelectorAll('details'), section => section.open);
            presenceResults.replaceChildren(...realms.map(renderRealmPresence));
            if (quiet === true) presenceResults.querySelectorAll('details').forEach((section, index) => {
                if (expanded[index] !== undefined) section.open = expanded[index];
            });
            lastPresenceRender = renderKey;
        }
        presenceStatus.textContent = realms.length ? '' : 'No guild presence report has been shared.';
    } catch (error) {
        if (!signal.aborted) {
            if (quiet !== true) {
                presenceResults.replaceChildren();
                lastPresenceRender = undefined;
            }
            presenceStatus.textContent = error.message;
        }
    } finally {
        if (presenceRequest?.signal === signal) presenceRequest = undefined;
    }
}

function renderRealmPresence(realm) {
    const panel = textElement('section', '', 'inventory-panel');
    panel.append(textElement('h3', realm.realm), textElement('p', 'Observed ' + observed(realm.observedAt) +
        ' · Synced ' + new Date(realm.syncedAt).toLocaleString(), 'inventory-time'));
    if (Date.now() - Date.parse(realm.observedAt) > 180000)
        panel.append(textElement('p', 'Last known roster. Current online status is unknown.', 'report-note'));
    const online = document.createElement('details');
    online.open = true;
    online.append(textElement('summary', realm.online.length + ' online at last observation'));
    listReport(online, realm.online, 'No online characters in the snapshot.', (li, name) => { li.textContent = name; });
    const changes = document.createElement('details');
    changes.open = true;
    changes.append(textElement('summary', 'Observed logons and logoffs · Last 24 hours'));
    listReport(changes, realm.changes, 'No changes observed.', (li, change) => {
        li.append(rowHeading(change.name + (change.online ? ' logged on' : ' logged off'),
            new Date(change.at * 1000).toLocaleString()));
    });
    if (!realm.members || realm.rosterObservedAt !== realm.observedAt) panel.append(online);
    if (realm.members) {
        const roster = document.createElement('details');
        roster.open = true;
        const count = realm.members.filter(member => member.online).length;
        roster.append(textElement('summary', `${realm.members.length} guild members · ${count} online at roster check`),
            textElement('p', 'Roster observed ' + observed(realm.rosterObservedAt), 'inventory-time'));
        const sorted = [...realm.members].sort((a, b) => Number(b.online) - Number(a.online) || a.name.localeCompare(b.name));
        const table = tableOf(['Character', 'Level', 'Class', 'Status'], sorted.map(member =>
            [member.name, member.level ?? 'Unknown', member.class ?? 'Unknown', member.online ? 'Online' : 'Offline']));
        table.classList.add('guild-roster-table');
        table.tabIndex = 0;
        table.setAttribute('aria-label', 'Guild roster');
        roster.append(table);
        panel.append(roster);
    } else {
        panel.append(textElement('p', 'The full roster will appear after an updated addon shares it.', 'report-note'));
    }
    panel.append(changes);
    return panel;
}
