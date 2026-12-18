DRN.Onmount.register('[data-bs-toggle="tooltip"]', function (options) {
    options.disposable = new bootstrap.Tooltip(this, { animation: false });
});

DRN.Onmount.register('[data-js-sidebar-tooltips]', function (options) {
    const controller = new AbortController();
    const { signal } = controller;
    const hideTooltips = () => {
        for (const trigger of this.querySelectorAll('[data-bs-toggle="tooltip"][aria-describedby]'))
            bootstrap.Tooltip.getInstance(trigger)?.hide();
    };

    // A delayed hover or focus can request another tooltip after the overlay starts opening.
    const preventWhileOpen = (event: Event) => {
        if (document.querySelector('.dropdown-menu.show, .offcanvas.showing, .offcanvas.show')) event.preventDefault();
    };

    document.addEventListener('show.bs.dropdown', hideTooltips, { signal });
    document.addEventListener('show.bs.offcanvas', hideTooltips, { signal });
    this.addEventListener('show.bs.tooltip', preventWhileOpen, { signal });
    options.disposable = { dispose: () => controller.abort() };
});
