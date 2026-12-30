import 'virtual:fixture-bootstrap.css';
import '../../app/css/app.css';
import '../../app/ts/appPreload.ts';
import '../../lib/htmx/htmx.ts';
import '../../lib/bootstrap/bootstrapBundle.ts';
import onmount from 'onmount';

window.onmount = onmount;
await import('../../app/ts/appPostload.ts');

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
