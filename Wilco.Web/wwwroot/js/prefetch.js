// Reading ahead of the next click (performance): reports to the interface the visible page links (VMs on the inventory only,
// datacenters and nodes everywhere), once per page (during its loading and after a scroll), and the hovered or selected link.
// Never modifies the page.
window.wilcoPrefetch = (() => {
    const pattern = /^\/datacenters\/[^/]+(\/(vms|nodes)\/[^/]+)?\/?$/;
    let ref = null, max = 20, windowMs = 30000, timer = null, hoverTimer = null, observer = null;
    let page = '', pageAt = 0;
    const sent = new Map(), focused = new Map();

    const pathOf = a => {
        try {
            const url = new URL(a.getAttribute('href'), location.origin);
            return url.origin === location.origin && pattern.test(url.pathname) ? url.pathname : null;
        } catch { return null; }
    };
    const fresh = (map, key) => { const at = map.get(key); return at !== undefined && Date.now() - at < windowMs; };
    const onInventory = () => /(^|\/)inventory$/.test(location.pathname);

    function newPage() {
        if (location.pathname === page) return;
        page = location.pathname; pageAt = Date.now(); sent.clear();
    }

    function scan() {
        timer = null;
        if (!ref) return;
        newPage();
        const vms = onInventory(), height = window.innerHeight, found = [];
        for (const a of document.querySelectorAll('main a[href^="/datacenters/"]')) {
            const path = pathOf(a);
            if (!path || fresh(sent, path) || found.includes(path) || (!vms && path.includes('/vms/'))) continue;
            const r = a.getBoundingClientRect();
            if (r.width === 0 || r.bottom < 0 || r.top > height) continue;
            found.push(path);
            if (found.length >= max) break;
        }
        if (found.length === 0) return;
        const now = Date.now();
        found.forEach(p => sent.set(p, now));
        ref.invokeMethodAsync('Visible', found).catch(() => { });
    }

    const schedule = () => { if (!timer) timer = setTimeout(scan, 500); };
    // Renders of the page: only during its loading (5 s), not the live refreshes of a page left open.
    const onMutation = () => { if (location.pathname !== page || Date.now() - pageAt < 5000) schedule(); };

    function onHover(e) {
        const a = e.target instanceof Element ? e.target.closest('a[href^="/datacenters/"]') : null;
        const path = a ? pathOf(a) : null;
        clearTimeout(hoverTimer);
        if (!path || fresh(focused, path)) return;
        hoverTimer = setTimeout(() => {
            focused.set(path, Date.now());
            ref?.invokeMethodAsync('Focus', path).catch(() => { });
        }, 120);
    }

    return {
        init(dotnet, maxItems, windowMilliseconds) {
            ref = dotnet; max = maxItems; windowMs = windowMilliseconds;
            observer = new MutationObserver(onMutation);
            observer.observe(document.body, { childList: true, subtree: true });
            document.addEventListener('scroll', schedule, { capture: true, passive: true });
            document.addEventListener('mouseover', onHover, { passive: true });
            document.addEventListener('focusin', onHover);
            schedule();
        },
        stop() {
            ref = null;
            observer?.disconnect();
            document.removeEventListener('scroll', schedule, { capture: true });
            document.removeEventListener('mouseover', onHover);
            document.removeEventListener('focusin', onHover);
        }
    };
})();
