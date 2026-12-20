DRN.Onmount.register('[data-bs-toggle="tooltip"]', function (options) {
    // Keep the tip reachable across the default 6px gap and outside the scroll clip.
    options.disposable = new bootstrap.Tooltip(this, {
        animation: false,
        container: this,
        offset: [0, 0],
        popperConfig: { strategy: 'fixed' },
    });
});

// Other overlays can originate outside the sidebars, including the navbar and footer.
DRN.Onmount.register('[data-js-sidebar-tooltips="true"]', function (options) {
    const controller = new AbortController();
    const { signal } = controller;
    const badges = this.querySelector('#ActionBarBadgeList');
    const activateBadge = (event: MouseEvent) => {
        if (!badges || !(event.target instanceof Element)) return;
        const item = badges.contains(event.target) ? event.target.closest('li') : null;
        for (const open of badges.querySelectorAll('li[aria-describedby]')) {
            if (open !== item) bootstrap.Tooltip.getInstance(open)?.hide();
        }
        if (!item) return;
        const button = event.target.closest('button');
        if (!button) return;

        // Taps may skip focus. After Escape, keyboard activation has no new focus event.
        button.focus({ preventScroll: true });
        if (!item.hasAttribute('aria-describedby')) bootstrap.Tooltip.getInstance(item)?.toggle();
    };
    const hideTooltips = (event: Event) => {
        if (event instanceof KeyboardEvent && event.key !== 'Escape') return;
        for (const trigger of this.querySelectorAll('aside [data-bs-toggle="tooltip"][aria-describedby]'))
            bootstrap.Tooltip.getInstance(trigger)?.hide();
    };
    const preventWhileOpen = (event: Event) => {
        if (!(event.target instanceof Element) || !event.target.closest('aside')) return;
        const overlay = '.dropdown-menu.show, .offcanvas.showing, .offcanvas.show, .modal.show, .modal-backdrop';
        if (document.querySelector(overlay)) event.preventDefault();
    };

    if (badges) document.addEventListener('click', activateBadge, { signal });
    for (const name of ['keydown', 'show.bs.dropdown', 'show.bs.offcanvas', 'show.bs.modal'])
        document.addEventListener(name, hideTooltips, { signal });
    this.addEventListener('show.bs.tooltip', preventWhileOpen, { signal });
    options.disposable = { dispose: () => controller.abort() };
});
