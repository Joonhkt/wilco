// Page tabs (.sheet-tabs, DetailTabs): the marker of the open tab slides from one tab to another, like an iPhone segmented control.
// The script only sets two CSS variables (--ind-x, --ind-w) and the data-slide attribute on the bar; the marker is the ::before of DetailTabs.razor.css.
// First measurement without transition (data-slide="init"), then "on": the marker never slides from the edge on arriving on the page.
// With the system's "reduced motion", skin.css already freezes all transitions. No Blazor node is moved, added or removed.
(function () {
    var pending = false;

    // Written only when it changes: an identical write is still a style mutation for the observers.
    function set(nav, name, value) {
        if (nav.style.getPropertyValue(name) !== value) {
            nav.style.setProperty(name, value);
        }
    }

    function place(nav) {
        var active = nav.querySelector('.sheet-tab.active:not(.tab-fit-over)');
        if (!active || !active.offsetWidth) {
            nav.removeAttribute('data-slide');
            return;
        }
        set(nav, '--ind-x', active.offsetLeft + 'px');
        set(nav, '--ind-y', active.offsetTop + 'px');
        set(nav, '--ind-w', active.offsetWidth + 'px');
        set(nav, '--ind-h', active.offsetHeight + 'px');
        if (!nav.hasAttribute('data-slide')) {
            nav.setAttribute('data-slide', 'init');
            requestAnimationFrame(function () { requestAnimationFrame(function () { if (nav.hasAttribute('data-slide')) { nav.setAttribute('data-slide', 'on'); } }); });
        }
    }

    function run() {
        pending = false;
        document.querySelectorAll('.sheet-tabs').forEach(place);
    }

    function schedule() {
        if (!pending) {
            pending = true;
            requestAnimationFrame(run);
        }
    }

    new MutationObserver(schedule).observe(document.documentElement, { subtree: true, childList: true, attributes: true, attributeFilter: ['class'] });
    window.addEventListener('resize', schedule);
    if (document.fonts && document.fonts.ready) { document.fonts.ready.then(schedule); }
    schedule();
})();
