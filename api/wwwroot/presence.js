const presenceButton = document.querySelector('#presence-refresh');
const presenceStatus = document.querySelector('#presence-status');
const presenceResults = document.querySelector('#presence-results');
let presenceRequest;

connection.addEventListener('input', () => {
    presenceRequest?.abort();
    presenceStatus.textContent = '';
    presenceResults.replaceChildren();
});
connection.addEventListener('submit', loadGuildPresence);
presenceButton.addEventListener('click', loadGuildPresence);
if (local) loadGuildPresence();

async function loadGuildPresence() {
    if (!connection.reportValidity()) return;
    presenceRequest?.abort();
    presenceRequest = new AbortController();
    const { signal } = presenceRequest;
    presenceStatus.textContent = 'Loading guild presence…';
    try {
        const realms = await requestGuild('/presence', signal);
        if (signal.aborted) return;
        presenceResults.replaceChildren(...realms.map(renderRealmPresence));
        presenceStatus.textContent = realms.length ? '' : 'No guild presence report has been shared.';
    } catch (error) {
        if (!signal.aborted) {
            presenceResults.replaceChildren();
            presenceStatus.textContent = error.message;
        }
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
    panel.append(online, changes);
    return panel;
}
