// Lists of the wall blocks (failed backups, failed tasks, certificates, probes…): only the lines that fit in the block height
// remain, then an "and N others" line (a link to the page that lists them, when the wall is that of a signed-in user). The content
// grows with the data, the block height does not follow it: so we count what fits instead of reserving a height.
// Markup: data-wall-fit on the card; data-wall-item on each line; data-wall-more on the "and N others" line (rendered by Blazor, with
// data-extra = lines already removed by the server, data-one / data-many = the text in singular and plural, "{0}" for the number).
// The script only sets the hidden attribute and the text of the existing node: no Blazor node is moved or replaced.
var wallFitApi = (function () {
    'use strict';

    // Pure rule: how many lines kept for a given height (same units everywhere). If nothing is removed (neither by the server, extra = 0,
    // nor here), all fit in `available`; otherwise the "and N others" line (moreHeight) takes its room first.
    function fitCount(available, heights, moreHeight, extra) {
        var total = heights.reduce(function (sum, h) { return sum + h; }, 0);
        if (extra === 0 && total <= available) {
            return heights.length;
        }
        var used = moreHeight;
        var kept = 0;
        for (var i = 0; i < heights.length; i++) {
            if (used + heights[i] > available) {
                break;
            }
            used += heights[i];
            kept++;
        }
        return kept;
    }

    if (typeof document === 'undefined') {
        return { fitCount: fitCount };
    }

    function px(value) {
        return parseFloat(value) || 0;
    }

    function setText(more, extra) {
        var text = (extra === 1 ? more.getAttribute('data-one') : (more.getAttribute('data-many') || '').replace('{0}', String(extra))) || '';
        var node = more.firstChild;
        if (node && node.nodeType === 3) {
            if (node.nodeValue !== text) {
                node.nodeValue = text;
            }
        } else if (more.textContent !== text) {
            more.textContent = text;
        }
    }

    function fit(card) {
        var items = Array.prototype.slice.call(card.querySelectorAll('[data-wall-item]'));
        var more = card.querySelector('[data-wall-more]');
        if (!items.length || !more) {
            return;
        }
        var style = getComputedStyle(card);
        var gap = px(style.rowGap);
        var extra = parseInt(more.getAttribute('data-extra') || '0', 10) || 0;
        // Everything shown to measure, in a single synchronous pass (no paint between the measurement and the choice).
        items.forEach(function (item) { item.hidden = false; });
        more.hidden = false;
        setText(more, Math.max(1, extra));
        var outer = function (e) { return e.getBoundingClientRect().height + gap; };
        var others = Array.prototype.filter.call(card.children, function (e) {
            return items.indexOf(e) < 0 && e !== more && !e.hidden;
        }).reduce(function (sum, e) { return sum + outer(e); }, 0);
        var available = card.clientHeight - px(style.paddingTop) - px(style.paddingBottom) - others + gap;
        var kept = fitCount(available, items.map(outer), outer(more), extra);
        var apply = function (count) {
            items.forEach(function (item, i) { item.hidden = i >= count; });
            var hidden = items.length - count + extra;
            more.hidden = hidden === 0;
            if (hidden > 0) {
                setText(more, hidden);
            }
        };
        apply(kept);
        // Safeguard: a measurement off by one pixel (lines that wrap) never lets anything overflow.
        while (kept > 0 && card.scrollHeight > card.clientHeight + 1) {
            kept--;
            apply(kept);
        }
    }

    var pending = false;
    var watched = new WeakSet();
    var resizer = typeof ResizeObserver === 'undefined' ? null : new ResizeObserver(schedule);

    function schedule() {
        if (pending) {
            return;
        }
        pending = true;
        requestAnimationFrame(function () {
            pending = false;
            run();
        });
    }

    function run() {
        document.querySelectorAll('[data-wall-fit]').forEach(function (card) {
            if (resizer && !watched.has(card)) {
                watched.add(card);
                resizer.observe(card);
            }
            fit(card);
        });
    }

    // Blazor (or the TV) puts the lines afterwards: we reread at each node change, except our own (the text of "and N others").
    new MutationObserver(function (records) {
        if (records.some(function (r) {
            var element = r.target.nodeType === 1 ? r.target : r.target.parentElement;
            return !element || !element.closest('[data-wall-more]');
        })) {
            schedule();
        }
    }).observe(document.documentElement, { childList: true, subtree: true, characterData: true });
    window.addEventListener('resize', schedule);
    schedule();
    return { fitCount: fitCount, run: run };
})();

if (typeof window !== 'undefined') {
    window.wallFit = wallFitApi;
}
if (typeof module !== 'undefined') {
    module.exports = wallFitApi;
}
