export function hideOffcanvas(node: HTMLElement, dispose = false) {
    const instance = window.bootstrap?.Offcanvas.getInstance(node);
    if (!instance) return;
    if (!node.matches('.show, .showing, .hiding')) {
        if (dispose) instance.dispose();
        return;
    }
    // Bootstrap's queued transitions still need the instance, even after the node is detached.
    if (dispose) node.addEventListener('hidden.bs.offcanvas', () => instance.dispose(), { once: true });
    if (node.classList.contains('showing'))
        node.addEventListener('shown.bs.offcanvas', () => instance.hide(), { once: true });
    else if (!node.classList.contains('hiding')) instance.hide();
}

// Bootstrap's data API retains opened controls until disposal.
export function cleanupBootstrap(this: Element) {
    if (!(this instanceof HTMLElement) || !window.bootstrap) return;
    if (this.dataset.bsToggle === 'dropdown') {
        const dropdown = bootstrap.Dropdown.getInstance(this);
        dropdown?.hide();
        dropdown?.dispose();
    } else if (this.classList.contains('offcanvas')) {
        hideOffcanvas(this, true);
    } else if (this.classList.contains('collapse')) {
        bootstrap.Collapse.getInstance(this)?.dispose();
    } else if (this.classList.contains('collapsing')) {
        const collapse = bootstrap.Collapse.getInstance(this);
        if (!collapse) return;
        const finish = (transition: Event) => {
            if (transition.target !== this) return;
            this.removeEventListener('shown.bs.collapse', finish);
            this.removeEventListener('hidden.bs.collapse', finish);
            collapse.dispose();
        };
        this.addEventListener('shown.bs.collapse', finish);
        this.addEventListener('hidden.bs.collapse', finish);
    }
}
