// Tab bars and horizontal menus (pages, Administration, client, Ceph, Help, Tasks): never on two lines.
// Markup contract: the container carries data-tab-fit, each entry data-fit-item (label in .tab-fit-label, title and aria-label
// keeping the label), the "⋯" menu comes from the TabFitMore component (.tab-fit-more, data-fit-index entries). According to the actual room:
//   1. everything fits: everything in full;
//   2. otherwise: the entries that do not fit move into "⋯" (tab-fit-over hides them), the open entry always staying visible;
//   3. if fewer than 3 entries fit this way: icons only everywhere (tab-fit-icons), with "⋯" if even that does not fit.
// Stable bar (data-tab-fit-stable, Administration): the same visible entries on all pages, so the open entry is never
// promoted unless it is not among the visible ones (never hidden in "⋯"); same steps (labels, "⋯" with labels from 3 entries up, icons only last); at 1400 px, labels.
// The natural widths are measured on two hidden copies (in full, as icons), placed then removed in the same pass: no
// flicker. The script only sets classes: no Blazor node moved, removed or replaced.
window.tabFit = (function () {
    var MIN_LABELS = 3;
    var watchers = new Map();

    function sum(widths, shown) {
        return shown.reduce(function (a, i) { return a + widths[i]; }, 0);
    }

    function range(n) {
        var r = [];
        for (var i = 0; i < n; i++) {
            r.push(i);
        }
        return r;
    }

    // The first k entries, the open entry replacing the last one if it is further along.
    function firsts(k, n, active) {
        var r = range(k);
        if (active >= k && active < n && k > 0) {
            r[k - 1] = active;
        }
        return r;
    }

    // The largest number of entries that fit with "⋯" (at least one: the open entry).
    function fit(avail, widths, gap, pad, more, active) {
        var n = widths.length;
        for (var k = n - 1; k >= 1; k--) {
            var shown = firsts(k, n, active);
            if (pad + sum(widths, shown) + (k - 1) * gap + more <= avail + 0.5) {
                return shown;
            }
        }
        return firsts(Math.min(1, n), n, active);
    }

    // Stable bar: the same entries everywhere, unless the open entry is not one of them: it then takes the place of the last one
    // (never hidden in "⋯", always lit). Otherwise (ordinary bar): the open entry is always promoted if needed.
    function pick(avail, widths, gap, pad, more, active, stable) {
        var base = fit(avail, widths, gap, pad, more, stable ? -1 : active);
        if (stable && active >= 0 && base.indexOf(active) < 0) {
            return fit(avail, widths, gap, pad, more, active);
        }
        return base;
    }

    // Pure rule. m: natural widths (full, icons: each entry; gap: spacing; pad, padIcons: rest of the bar;
    // more: "⋯" and its spacing). Returns { icons, shown }: icons only or not, indexes of the visible entries (the rest in "⋯").
    function choose(avail, m, active, stable) {
        var n = m.full.length;
        var all = range(n);
        if (m.pad + sum(m.full, all) + Math.max(n - 1, 0) * m.gap <= avail + 0.5) {
            return { icons: false, shown: all };
        }
        var labels = pick(avail, m.full, m.gap, m.pad, m.more, active, stable);
        if (n > 1 && labels.length >= Math.min(MIN_LABELS, n)) {
            return { icons: false, shown: labels };
        }
        if (m.padIcons + sum(m.icons, all) + Math.max(n - 1, 0) * m.gap <= avail + 0.5) {
            return { icons: true, shown: all };
        }
        return { icons: true, shown: pick(avail, m.icons, m.gap, m.padIcons, m.more, active, stable) };
    }

    function items(root) {
        return Array.prototype.filter.call(root.querySelectorAll('[data-fit-item]'), function (e) {
            return !e.closest('.vm-more-menu');
        });
    }

    function isActive(e) {
        return e.classList.contains('active') || e.classList.contains('tab-active')
            || e.getAttribute('aria-current') === 'page' || e.getAttribute('aria-selected') === 'true';
    }

    // Off-screen copy, as wide as its content: width of each entry, average gap, rest of the bar, width of "⋯".
    function measure(bar, icons) {
        var clone = bar.cloneNode(true);
        clone.classList.remove('tab-fit-icons', 'tab-fit-more-on');
        clone.classList.add('tab-fit-measure');
        if (icons) {
            clone.classList.add('tab-fit-icons');
        }
        clone.removeAttribute('id');
        clone.setAttribute('aria-hidden', 'true');
        clone.setAttribute('inert', '');
        clone.querySelectorAll('[id]').forEach(function (e) { e.removeAttribute('id'); });
        clone.querySelectorAll('.vm-more-menu, .vm-more-backdrop').forEach(function (e) { e.remove(); });
        clone.querySelectorAll('.tab-fit-over').forEach(function (e) { e.classList.remove('tab-fit-over'); });
        bar.parentNode.insertBefore(clone, bar);
        var list = items(clone);
        var r = { widths: [], gap: 0, pad: 0, more: 0 };
        if (list.length > 0) {
            var rects = list.map(function (e) { return e.getBoundingClientRect(); });
            r.widths = rects.map(function (x) { return x.width; });
            var span = rects[rects.length - 1].right - rects[0].left;
            r.gap = list.length > 1 ? Math.max((span - sum(r.widths, range(list.length))) / (list.length - 1), 0) : 0;
            var more = clone.querySelector('.tab-fit-more');
            r.more = r.gap + (more ? more.getBoundingClientRect().width : 40);
            r.pad = Math.max(clone.getBoundingClientRect().width - span - (more ? r.more : 0), 0);
        }
        clone.remove();
        return r;
    }

    // Room the bar can take: the content of its parent, minus its fixed neighbors on the same line (not the spacers).
    function available(bar) {
        var parent = bar.parentElement;
        if (!parent) {
            return bar.getBoundingClientRect().width;
        }
        var pr = parent.getBoundingClientRect();
        var ratio = parent.offsetWidth > 0 ? pr.width / parent.offsetWidth : 1;
        var ps = getComputedStyle(parent);
        var avail = pr.width - (parseFloat(ps.paddingLeft) + parseFloat(ps.paddingRight) + parseFloat(ps.borderLeftWidth) + parseFloat(ps.borderRightWidth)) * ratio;
        var row = ps.display.indexOf('flex') >= 0 && ps.flexDirection.indexOf('column') < 0 && ps.flexWrap === 'nowrap';
        if (row) {
            var gap = (parseFloat(ps.columnGap) || 0) * ratio;
            Array.prototype.forEach.call(parent.children, function (c) {
                if (c === bar || c.classList.contains('tab-fit-measure')) {
                    return;
                }
                var cs = getComputedStyle(c);
                if (cs.display === 'none' || cs.position === 'absolute' || cs.position === 'fixed') {
                    return;
                }
                var grows = parseFloat(cs.flexGrow) > 0;
                avail -= (grows ? (parseFloat(cs.minWidth) || 0) * ratio : c.getBoundingClientRect().width) + gap;
            });
        }
        var bs = getComputedStyle(bar);
        avail -= ((parseFloat(bs.marginLeft) || 0) + (parseFloat(bs.marginRight) || 0)) * ratio;
        return Math.max(avail, 0);
    }

    // Sets a class without writing if nothing changes (the attribute observer must not loop).
    function toggle(el, cls, on) {
        if (el.classList.contains(cls) !== on) {
            el.classList.toggle(cls, on);
        }
    }

    function apply(bar) {
        if (!bar.isConnected) {
            return;
        }
        var list = items(bar);
        if (list.length === 0) {
            return;
        }
        var w = watchers.get(bar);
        if (w && w.sibs) {
            watchSiblings(bar, w);
        }
        var active = list.findIndex(isActive);
        var full = measure(bar, false);
        var icons = measure(bar, true);
        var m = { full: full.widths, icons: icons.widths, gap: full.gap, pad: full.pad, padIcons: icons.pad, more: full.more };
        var choice = choose(available(bar), m, active, bar.hasAttribute('data-tab-fit-stable'));
        // Minimum room (one entry as an icon and "⋯"): read by row-fit.js so that the parent row does not count the width of the moment.
        var minimum = Math.ceil(m.padIcons + (icons.widths[Math.max(active, 0)] || 0) + m.more) + 'px';
        if (bar.style.getPropertyValue('--tf-min') !== minimum) {
            bar.style.setProperty('--tf-min', minimum);
            document.dispatchEvent(new CustomEvent('tabfit-min'));
        }
        var shown = {};
        choice.shown.forEach(function (i) { shown[i] = true; });
        toggle(bar, 'tab-fit-icons', choice.icons);
        toggle(bar, 'tab-fit-more-on', choice.shown.length < list.length);
        toggle(bar, 'tab-fit-ready', true);
        list.forEach(function (e, i) { toggle(e, 'tab-fit-over', !shown[i]); });
        // The menu only lists the entries absent from the bar.
        bar.querySelectorAll('.vm-more-menu [data-fit-index]').forEach(function (e) {
            toggle(e, 'tab-fit-shown', !!shown[Number(e.getAttribute('data-fit-index'))]);
        });
    }

    // The neighbors of the bar on its line: when one changes width (row-fit.js folds buttons into icons after the first computation),
    // the room of the bar changes too, and its labels come back. Observe only (no node touched).
    function watchSiblings(bar, w) {
        if (!bar.parentElement) {
            return;
        }
        Array.prototype.forEach.call(bar.parentElement.children, function (c) {
            if (c !== bar && !c.classList.contains('tab-fit-measure') && !w.sibs.has(c)) {
                w.sibs.add(c);
                w.resize.observe(c);
            }
        });
    }

    function schedule(bar) {
        var w = watchers.get(bar);
        if (!w) {
            return;
        }
        cancelAnimationFrame(w.frame);
        w.frame = requestAnimationFrame(function () { apply(bar); });
    }

    function scheduleAll() {
        watchers.forEach(function (w, bar) { schedule(bar); });
    }

    // Font loaded after the first render, display size (wilcoScale) or window that changes: all the bars are recomputed.
    var global = false;

    function watchGlobal() {
        if (global) {
            return;
        }
        global = true;
        window.addEventListener('resize', scheduleAll);
        if (document.fonts && document.fonts.addEventListener) {
            document.fonts.addEventListener('loadingdone', scheduleAll);
        }
        new MutationObserver(scheduleAll).observe(document.documentElement, { attributes: true, attributeFilter: ['style', 'data-scale'] });
    }

    function barOf(el) {
        return el && el.closest ? el.closest('[data-tab-fit]') : null;
    }

    // el: the container (data-tab-fit) or a node inside (the "⋯" of TabFitMore).
    function observe(el) {
        var bar = barOf(el);
        if (!bar || typeof ResizeObserver === 'undefined') {
            return;
        }
        var w = watchers.get(bar);
        if (w) {
            w.count++;
            schedule(bar);
            return;
        }
        watchGlobal();
        w = { count: 1, frame: 0 };
        watchers.set(bar, w);
        w.resize = new ResizeObserver(function () { schedule(bar); });
        w.resize.observe(bar);
        if (bar.parentElement) {
            w.resize.observe(bar.parentElement);
        }
        w.sibs = new Set();
        watchSiblings(bar, w);
        // A counter that changes, an entry that appears, the menu that opens, an entry that becomes active: new computation.
        w.mutation = new MutationObserver(function () { schedule(bar); });
        w.mutation.observe(bar, { childList: true, subtree: true, characterData: true, attributes: true, attributeFilter: ['class', 'aria-current', 'aria-selected'] });
        apply(bar);
    }

    function release(bar, w) {
        w.resize.disconnect();
        w.mutation.disconnect();
        cancelAnimationFrame(w.frame);
        watchers.delete(bar);
    }

    function stop(el) {
        var bar = barOf(el);
        var w = bar && watchers.get(bar);
        if (w && --w.count <= 0) {
            release(bar, w);
        }
        // Bars gone from the page without an explicit stop: freed too.
        watchers.forEach(function (x, b) {
            if (!b.isConnected) {
                release(b, x);
            }
        });
    }

    return { observe: observe, stop: stop, choose: choose };
})();
