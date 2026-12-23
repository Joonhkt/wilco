// Big figures: on arriving on a page, the number counts from 0 to its value (600 ms, strong curve), only once per page and per session:
// a rereading of the data never redoes it, nor does a return to a page already seen. With "reduced motion": no counting.
// The script writes into the existing text node (nodeValue), never into a new element: Blazor keeps control of that node and the last write is the true value.
(function () {
    var SELECTOR = '.px-stat-value, .rpt-big, .dash-total, .health-count strong, .dcs-kpi strong';
    var VALUE = /^(\d{1,7})(\s?%)?$/;
    var DURATION = 600;
    // Elements already counted: the key is the element itself, plus "address|rank" (a reordered list skipped or
    // replayed the counting, and the table grew with all the pages seen); WeakSet: nothing is kept of a removed element.
    var seen = new WeakSet();
    var pending = false;

    function ease(t) { return 1 - Math.pow(1 - t, 4); }

    // Blazor writes a new value during the counting (fast rereading, live tile): the text is no longer the one the script
    // wrote, the counting stops and the new value stays (otherwise the old one would come back at the end and stay displayed).
    function animate(node, final, to, suffix) {
        var start = performance.now();
        var written = '0' + suffix;
        function frame(now) {
            if (!node.parentNode || node.nodeValue !== written) { return; }
            var t = Math.min(1, (now - start) / DURATION);
            written = t < 1 ? Math.round(to * ease(t)) + suffix : final;
            node.nodeValue = written;
            if (t < 1) {
                requestAnimationFrame(frame);
            }
        }
        node.nodeValue = written;
        requestAnimationFrame(frame);
    }

    function scan() {
        pending = false;
        if (window.matchMedia('(prefers-reduced-motion: reduce)').matches) { return; }
        document.querySelectorAll(SELECTOR).forEach(function (el) {
            if (seen.has(el) || el.childNodes.length !== 1 || el.firstChild.nodeType !== 3) { return; }
            var text = el.firstChild.nodeValue.trim();
            var m = VALUE.exec(text);
            if (!m || Number(m[1]) < 2) { return; }
            seen.add(el);
            animate(el.firstChild, el.firstChild.nodeValue, Number(m[1]), m[2] || '');
        });
    }

    function schedule() { if (!pending) { pending = true; requestAnimationFrame(scan); } }

    new MutationObserver(schedule).observe(document.documentElement, { subtree: true, childList: true });
    schedule();
})();
