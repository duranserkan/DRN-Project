import 'bootstrap/dist/css/bootstrap.css';
import 'bootstrap-icons/font/bootstrap-icons.css';
import '../../app/css/site.css';
import '../../app/ts/appPreload.ts';
import '../../lib/htmx/htmx.ts';
import '../../lib/bootstrap/bootstrapBundle.ts';
import onmount from 'onmount';
import triggerMarkup from '../../../Pages/Shared/_NotificationTrigger.cshtml?raw';
import panelMarkup from '../../../Pages/Shared/_SidebarActionbarItemNotifications.cshtml?raw';
import badgeMarkup from '../../../Pages/Shared/_SidebarActionbarBadges.cshtml?raw';

document.getElementById('notification-trigger')!.innerHTML = triggerMarkup;
document.getElementById('notification-content')!.innerHTML = panelMarkup;

// Keep the Razor list and RenderBadge markup, supplying only the server-side values.
const template = document.createElement('template');
template.innerHTML = badgeMarkup.replaceAll('@label', 'Development environment').replaceAll('@icon', 'bi-info-circle');
const badges = template.content.querySelector('#ActionBarBadgeList')!;
badges.replaceChildren(badges.querySelector('li')!);
document.getElementById('status-badges')!.append(badges);

window.onmount = onmount;
await import('../../app/ts/appPostload.ts');
await import('../../app/ts/layoutBehaviors.ts');

// Observe completion without timing sleeps or replacing HTMX's response handling.
document.documentElement.dataset.completedRequests = '0';
document.addEventListener('htmx:afterRequest', () => {
    document.documentElement.dataset.completedRequests = String(
        Number(document.documentElement.dataset.completedRequests) + 1,
    );
});
document.addEventListener('htmx:beforeOnLoad', (event) => {
    if (event.detail.requestConfig.path === '/operations/pending')
        document.documentElement.dataset.pendingResponseRejected = String(event.defaultPrevented);
});
document.documentElement.dataset.fixtureReady = 'true';
