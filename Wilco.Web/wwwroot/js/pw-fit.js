// Big buttons of the VM page (PowerButtons Row: two groups of three): never on two lines.
// The two groups stay side by side, separated; if the row overflows: 1. tightened (pw-tight: reduced gaps and margins),
// 2. icons only (pw-icons: labels kept for screen readers and as title). The script only sets two classes on the
// row: no Blazor node moved, removed or replaced. Synchronous measurement (no paint between the test and the choice).
window.pwFit = (function () {
    var bars = new Map();

    function overflows(bar) {
        return bar.scrollWidth > bar.clientWidth + 1;
    }

    function apply(bar) {
        if (!bar.isConnected) {
            return;
        }
        bar.classList.remove('pw-tight', 'pw-icons');
        if (!overflows(bar)) {
            return;
        }
        bar.classList.add('pw-tight');
        if (overflows(bar)) {
            bar.classList.add('pw-icons');
        }
    }

    function schedule(bar) {
        var w = bars.get(bar);
        if (!w) {
            return;
        }
        cancelAnimationFrame(w.frame);
        w.frame = requestAnimationFrame(function () { apply(bar); });
    }

    function watch(bar) {
        if (bars.has(bar) || typeof ResizeObserver === 'undefined') {
            return;
        }
        var w = { frame: 0 };
        bars.set(bar, w);
        w.resize = new ResizeObserver(function () { schedule(bar); });
        w.resize.observe(bar);
        // A button that appears or disappears (Start, Resume, Force stop, Stop the backup): new computation.
        w.mutation = new MutationObserver(function () { schedule(bar); });
        w.mutation.observe(bar, { childList: true, subtree: true, characterData: true });
        apply(bar);
    }

    function scan() {
        bars.forEach(function (w, bar) {
            if (!bar.isConnected) {
                w.resize.disconnect();
                w.mutation.disconnect();
                cancelAnimationFrame(w.frame);
                bars.delete(bar);
            }
        });
        document.querySelectorAll('.pw.pw-row').forEach(watch);
    }

    var pending = 0;

    function start() {
        scan();
        new MutationObserver(function () {
            cancelAnimationFrame(pending);
            pending = requestAnimationFrame(scan);
        }).observe(document.body, { childList: true, subtree: true });
        if (document.fonts && document.fonts.addEventListener) {
            document.fonts.addEventListener('loadingdone', function () { bars.forEach(function (w, bar) { schedule(bar); }); });
        }
    }

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', start);
    } else {
        start();
    }

    return { apply: apply };
})();
