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
    const node = this;
    if (!(node instanceof HTMLElement) || !window.bootstrap) return;
    if (node.dataset.bsToggle === 'dropdown') {
        const dropdown = bootstrap.Dropdown.getInstance(node);
        dropdown?.hide();
        dropdown?.dispose();
    } else if (node.classList.contains('offcanvas')) {
        hideOffcanvas(node, true);
    } else if (node.classList.contains('collapse')) {
        bootstrap.Collapse.getInstance(node)?.dispose();
    } else if (node.classList.contains('collapsing')) {
        const collapse = bootstrap.Collapse.getInstance(node);
        if (!collapse) return;
        const finish = (transition: Event) => {
            if (transition.target !== node) return;
            node.removeEventListener('shown.bs.collapse', finish);
            node.removeEventListener('hidden.bs.collapse', finish);
            collapse.dispose();
        };
        node.addEventListener('shown.bs.collapse', finish);
        node.addEventListener('hidden.bs.collapse', finish);
    }
}
