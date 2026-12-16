const enrollment = document.querySelector('#upload-access');
const enrollmentForm = document.querySelector('#request-upload-token');
const enrollmentStatus = document.querySelector('#upload-token-status');
const tokenOutput = document.querySelector('#upload-token-output');

if (!local) configureDashboard();

async function configureDashboard() {
    try {
        const response = await fetch('/api/dashboard');
        if (!response.ok) return;
        const configuration = await response.json();
        if (configuration.publicGuild === 'Stood In Fire')
            document.querySelector('#companion-download').hidden = false;
        if (configuration.publicGuild && connection.elements.guild.value === configuration.publicGuild) {
            const token = connection.elements.token;
            token.required = false;
            token.closest('label').firstChild.textContent = 'Upload token (optional) ';
            if (!token.value && !document.querySelector('#dashboard-access').contains(document.activeElement))
                document.querySelector('#dashboard-access').open = false;
            if (!token.value) connection.requestSubmit();
        }
        if (!configuration.tokenRequestsGuild) return;
        enrollment.hidden = false;
        enrollmentForm.addEventListener('submit', event => requestUploadToken(event, configuration.tokenRequestsGuild));
    } catch {
        // The connection form remains available when the server does not expose dashboard configuration.
    }
}

async function requestUploadToken(event, guild) {
    event.preventDefault();
    const button = enrollmentForm.querySelector('button');
    button.disabled = true;
    tokenOutput.hidden = true;
    const output = tokenOutput.querySelector('input');
    output.value = '';
    enrollmentStatus.textContent = 'Requesting token…';
    try {
        const response = await fetch('/api/guilds/' + encodeURIComponent(guild) + '/upload-tokens', {
            method: 'POST', headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify(Object.fromEntries(new FormData(enrollmentForm)))
        });
        if (!response.ok) throw new Error('Token request failed (HTTP ' + response.status + ').');
        const { token, characterName, realm } = await response.json();
        output.value = token;
        tokenOutput.hidden = false;
        output.focus();
        output.select();
        enrollmentStatus.textContent = `Token issued for ${characterName} (${realm}). Copy it into the companion and keep it private.`;
    } catch (error) {
        enrollmentStatus.textContent = error.message;
    } finally {
        button.disabled = false;
    }
}
