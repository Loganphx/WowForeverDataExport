const dashboardViews = new Map(Array.from(document.querySelectorAll('[data-dashboard-view]'), view => [view.id, view]));
const dashboardLinks = document.querySelectorAll('.site-header nav a');
let dashboardView;

function showDashboardView(id, focusHeading = false) {
    const view = dashboardViews.get(id) ?? dashboardViews.get('inventory');
    if (view === dashboardView && !focusHeading) return;
    dashboardView = view;
    for (const section of dashboardViews.values()) section.hidden = section !== view;
    for (const link of dashboardLinks) {
        if (link.hash === '#' + view.id) link.setAttribute('aria-current', 'page');
        else link.removeAttribute('aria-current');
    }
    document.dispatchEvent(new CustomEvent('dashboard-view-change', { detail: view.id }));
    if (focusHeading) {
        const heading = document.getElementById(view.getAttribute('aria-labelledby'));
        heading.tabIndex = -1;
        heading.focus({ preventScroll: true });
        view.scrollIntoView({ block: 'start' });
    }
}

function openDashboardView(id) {
    if (location.hash !== '#' + id) history.pushState(null, '', '#' + id);
    showDashboardView(id, true);
}

for (const link of document.querySelectorAll('.site-header a[href^="#"]')) {
    link.addEventListener('click', event => {
        if (event.button !== 0 || event.altKey || event.ctrlKey || event.metaKey || event.shiftKey) return;
        event.preventDefault();
        openDashboardView(link.hash.slice(1));
    });
}
window.addEventListener('hashchange', () => showDashboardView(location.hash.slice(1), true));
showDashboardView(location.hash.slice(1), Boolean(location.hash));
