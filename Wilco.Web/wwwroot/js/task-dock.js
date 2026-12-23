// Height of the "My tasks" banner for the bulk action bar: sets --tasks-dock-h (distance from the bottom of the screen
// to the top of the banner) on <html>, removed when there is no banner.
(function () {
    'use strict';
    var observed = null;
    var resize = typeof ResizeObserver === 'undefined' ? null : new ResizeObserver(schedule);
    var pending = false;

    function schedule() {
        if (pending) { return; }
        pending = true;
        requestAnimationFrame(function () { pending = false; update(); });
    }

    function update() {
        var root = document.documentElement;
        var tray = document.querySelector('.task-tray');
        if (tray !== observed) {
            if (resize) {
                if (observed) { resize.unobserve(observed); }
                if (tray) { resize.observe(tray); }
            }
            observed = tray;
        }
        // Written only when it changes: each write of the style of <html> restarted the measurement of all the tab
        // bars (tab-fit.js observes this style).
        if (!tray) {
            if (root.style.getPropertyValue('--tasks-dock-h') !== '') {
                root.style.removeProperty('--tasks-dock-h');
            }
            return;
        }
        // Height and bottom margin (not getBoundingClientRect: the opening animation moves the banner during the measurement).
        var gap = parseFloat(getComputedStyle(tray).bottom) || 0;
        var height = Math.round(tray.offsetHeight + gap) + 'px';
        if (root.style.getPropertyValue('--tasks-dock-h') !== height) {
            root.style.setProperty('--tasks-dock-h', height);
        }
    }

    new MutationObserver(schedule).observe(document.body, { childList: true, subtree: true, attributes: true, attributeFilter: ['class'] });
    window.addEventListener('resize', schedule);
    schedule();
})();
