// Rows that never go on two lines: key figures, action buttons, filter bars.
// A page subscribes to it with a single attribute on the container (its direct children are the entries):
//   data-row-fit="kpi"     : the figures tighten (rf-tight), then the row scrolls as one block, without a visible bar;
//   data-row-fit="actions" : the buttons that do not fit move into "⋯" (rf-over), then icons only (rf-icons);
//   data-row-fit="filters" : the filters that do not fit go behind "Filters ▾", which unrolls them under the bar; with
//                            data-rf-icons, their labels (.rf-label) go first, icons only, before any folding.
// data-rf-keep on an entry: never folded (title, search, "⋯" menu of the page, Refresh); data-rf-fold-first: folded first. Entries fold from the
// last to the first. The "⋯" / "Filters ▾" button is a node added at the end of the container (.rf-more); the script only
// sets classes on the Blazor nodes: none is moved, removed or replaced. A click in the menu clicks the hidden button.
window.rowFit = (function () {
    var MIN_LABELS = 2;
    var bars = new Map();
    var en = (document.documentElement.lang || '').toLowerCase().indexOf('en') === 0;
    var TEXT = {
        actions: en ? 'More actions' : 'Autres actions',
        filters: en ? 'Filters' : 'Filtres'
    };

    function mode(bar) {
        return bar.getAttribute('data-row-fit') || 'actions';
    }

    function isSpacer(e) {
        return e.children.length === 0 && (e.textContent || '').trim() === '' && parseFloat(getComputedStyle(e).flexGrow) > 0;
    }

    // Entries: visible direct children, except the added button and the spacers.
    function entries(bar) {
        return Array.prototype.filter.call(bar.children, function (e) {
            if (e.classList.contains('rf-more') || isSpacer(e)) {
                return false;
            }
            var cs = getComputedStyle(e);
            return cs.position !== 'absolute' && cs.position !== 'fixed' && (cs.display !== 'none' || e.classList.contains('rf-over'));
        });
    }

    function foldable(e) {
        return !e.hasAttribute('data-rf-keep') && !e.classList.contains('search-wrapper') && !/^H[1-6]$/.test(e.tagName) && !e.hasAttribute('data-tab-fit') && !e.hasAttribute('data-row-fit');
    }

    // Folding a button can shorten the page: its scroll bar goes, the row widens, the button comes back, the scroll bar too, without end.
    // Seen by four widths in a row that alternate within a second: the row then keeps the narrower one, until its width really changes.
    var SCROLLBAR = 24;

    function steady(w, avail, now) {
        if (w.held !== undefined && Math.abs(avail - w.held) <= SCROLLBAR) {
            return Math.min(avail, w.held);
        }
        w.held = undefined;
        var seen = w.seen || (w.seen = []);
        if (seen.length === 0 || seen[seen.length - 1].avail !== avail) {
            seen.push({ avail: avail, at: now });
        }
        if (seen.length > 4) {
            seen.shift();
        }
        if (seen.length === 4 && now - seen[0].at < 1000 && seen[0].avail === seen[2].avail && seen[1].avail === seen[3].avail
            && Math.abs(seen[0].avail - seen[1].avail) <= SCROLLBAR) {
            w.held = Math.min(seen[0].avail, seen[1].avail);
            w.seen = [];
            return w.held;
        }
        return avail;
    }

    function toggle(el, cls, on) {
        if (el.classList.contains(cls) !== on) {
            el.classList.toggle(cls, on);
        }
    }

    function inner(bar) {
        var cs = getComputedStyle(bar);
        return bar.clientWidth - (parseFloat(cs.paddingLeft) || 0) - (parseFloat(cs.paddingRight) || 0);
    }

    // Natural widths of each entry, in one synchronous pass (no paint between the measurement and the choice).
    // A tab bar (data-tab-fit) folds on its own into "⋯": it counts for its minimum room (--tf-min, set by tab-fit.js), never
    // for its width of the moment, otherwise the row believes itself too narrow, turns its buttons into icons and widens beyond the screen (Inventory,
    // many datacenters).
    function naturalWidth(e) {
        var w = e.getBoundingClientRect().width;
        var min = e.hasAttribute('data-tab-fit') ? parseFloat(e.style.getPropertyValue('--tf-min')) : 0;
        return min > 0 ? Math.min(w, min) : w;
    }

    function widths(bar, list, icons) {
        toggle(bar, 'rf-icons', icons);
        return list.map(naturalWidth);
    }

    // "⋯" menu already in the row (PageMoreMenu, or a data-rf-more-host container): a single "⋯", the folded
    // entries are listed at its top, in a section added by the script, then a separator and the entries of the menu itself.
    function hostOf(bar) {
        if (mode(bar) === 'filters') {
            return null;
        }
        return Array.prototype.find.call(bar.querySelectorAll('.page-more, [data-rf-more-host]'), function (h) {
            var top = h;
            while (top.parentElement && top.parentElement !== bar) {
                top = top.parentElement;
            }
            return top.parentElement === bar && !(top.hasAttribute('data-row-fit'));
        }) || null;
    }

    function itemFor(target, close) {
        var item = document.createElement('button');
        item.type = 'button';
        item.className = 'vm-more-item';
        item.setAttribute('role', 'menuitem');
        item.disabled = !!target.disabled;
        var icon = target.querySelector('i.bi');
        if (icon) {
            item.appendChild(icon.cloneNode(false));
        }
        var span = document.createElement('span');
        span.textContent = labelOf(target);
        item.appendChild(span);
        item.addEventListener('click', function () {
            close();
            target.click();
        });
        return item;
    }

    function overTargets(bar) {
        return entries(bar).filter(function (e) { return e.classList.contains('rf-over'); }).map(function (e) {
            return e.matches('button, a') ? e : e.querySelector('button, a');
        }).filter(function (t) { return !!t; });
    }

    // Section of the folded entries at the top of the host's open menu; nothing when no entry is folded.
    function syncHost(bar) {
        var host = hostOf(bar);
        var menu = host && host.querySelector('.vm-more-menu');
        if (!menu) {
            return;
        }
        var targets = overTargets(bar);
        var section = menu.querySelector(':scope > .rf-host-section');
        var key = targets.map(labelOf).join('|');
        if (section && section.getAttribute('data-rf-key') === key) {
            return;
        }
        if (!section) {
            section = document.createElement('div');
            section.className = 'rf-host-section';
            menu.prepend(section);
        }
        section.setAttribute('data-rf-key', key);
        section.textContent = '';
        var trigger = host.querySelector('button');
        targets.forEach(function (t) {
            section.appendChild(itemFor(t, function () { if (trigger) { trigger.click(); } }));
        });
        if (targets.length > 0 && menu.children.length > 1) {
            var sep = document.createElement('span');
            sep.className = 'vm-more-separator';
            sep.setAttribute('role', 'separator');
            section.appendChild(sep);
        }
    }

    function moreButton(bar) {
        var more = bar.querySelector(':scope > .rf-more');
        if (more) {
            return more;
        }
        var filters = mode(bar) === 'filters';
        more = document.createElement('div');
        more.className = 'rf-more';
        var btn = document.createElement('button');
        btn.type = 'button';
        btn.className = filters ? 'btn btn-outline-secondary btn-sm rf-more-btn rf-more-filters' : 'btn btn-outline-secondary btn-sm btn-icon rf-more-btn';
        var label = bar.getAttribute('data-rf-label') || TEXT[filters ? 'filters' : 'actions'];
        btn.setAttribute('aria-haspopup', filters ? 'true' : 'menu');
        btn.setAttribute('aria-expanded', 'false');
        btn.title = label;
        btn.setAttribute('aria-label', label);
        btn.innerHTML = filters
            ? '<i class="bi bi-funnel" aria-hidden="true"></i><span class="rf-more-label"></span><span class="rf-more-count"></span><i class="bi bi-chevron-down" aria-hidden="true"></i>'
            : '<i class="bi bi-three-dots" aria-hidden="true"></i>';
        if (filters) {
            btn.querySelector('.rf-more-label').textContent = label;
        }
        btn.addEventListener('click', function (ev) {
            ev.stopPropagation();
            setOpen(bar, !bar.classList.contains('rf-open'));
        });
        more.appendChild(btn);
        if (!filters) {
            var menu = document.createElement('div');
            // Fixed position set at opening (placeFixedMenu, hover-menus.js): dk-menu-fixed keeps it out of the adoption of § 8, which
            // measured it hidden and placed it at the top left, under the sidebar.
            menu.className = 'vm-more-menu rf-menu dk-menu-fixed';
            menu.setAttribute('role', 'menu');
            menu.setAttribute('aria-label', label);
            more.appendChild(menu);
        }
        bar.appendChild(more);
        return more;
    }

    function labelOf(e) {
        var t = (e.querySelector('.tab-fit-label, .rf-label') || e).textContent.replace(/\s+/g, ' ').trim();
        return t || e.getAttribute('aria-label') || e.getAttribute('title') || '';
    }

    // "⋯" menu: one entry per folded button; it clicks the original button (its Blazor action), hidden but present.
    function fillMenu(bar, more) {
        var menu = more.querySelector('.rf-menu');
        if (!menu) {
            return;
        }
        menu.textContent = '';
        overTargets(bar).forEach(function (t) {
            menu.appendChild(itemFor(t, function () { setOpen(bar, false); }));
        });
    }

    function setOpen(bar, open) {
        var more = bar.querySelector(':scope > .rf-more');
        if (!more) {
            return;
        }
        if (open) {
            fillMenu(bar, more);
        }
        toggle(bar, 'rf-open', open);
        var button = more.querySelector('.rf-more-btn');
        button.setAttribute('aria-expanded', open ? 'true' : 'false');
        var menu = more.querySelector('.rf-menu');
        // A single scroll listener per bar, removed on closing: they no longer pile up from one opening to
        // the next to all fire at the first scroll (and close a menu reopened in the meantime).
        if (bar.rfScroll) {
            window.removeEventListener('scroll', bar.rfScroll, true);
            bar.rfScroll = null;
        }
        if (open && menu && window.placeFixedMenu) {
            window.placeFixedMenu(button, menu, null);
            bar.rfScroll = function () { bar.rfScroll = null; setOpen(bar, false); };
            window.addEventListener('scroll', bar.rfScroll, { once: true, capture: true });
        }
    }

    // The first k foldable entries stay; the following ones move into "⋯". Returns k (at least 0).
    // reserve (data-rf-reserve): the room of "⋯" is always counted, the row keeps its slot (::after) when nothing is folded;
    // the buttons of the rows of a list thus end at the same edge (column aligned from one row to the next).
    function fit(avail, w, list, gap, moreW, reserve) {
        var keepW = 0, keepN = 0, fold = [];
        list.forEach(function (e, i) {
            if (foldable(e)) {
                fold.push(i);
            } else {
                keepW += w[i];
                keepN++;
            }
        });
        // data-rf-fold-first (a help sentence): folded before the filters, whatever its place.
        fold.sort(function (a, b) { return (list[a].hasAttribute('data-rf-fold-first') ? 1 : 0) - (list[b].hasAttribute('data-rf-fold-first') ? 1 : 0) || a - b; });
        for (var k = fold.length; k >= 0; k--) {
            var withMore = k < fold.length || reserve ? 1 : 0;
            var n = keepN + k + withMore;
            var total = keepW + moreW * withMore + Math.max(n - 1, 0) * gap;
            for (var j = 0; j < k; j++) {
                total += w[fold[j]];
            }
            if (total <= avail + 0.5) {
                return { k: k, fold: fold, ok: true };
            }
        }
        return { k: 0, fold: fold, ok: false };
    }

    function applyKpi(bar) {
        toggle(bar, 'rf-tight', false);
        if (bar.scrollWidth > bar.clientWidth + 1) {
            toggle(bar, 'rf-tight', true);
        }
        toggle(bar, 'rf-scroll', bar.scrollWidth > bar.clientWidth + 1);
    }

    function apply(bar) {
        if (!bar.isConnected) {
            return;
        }
        if (mode(bar) === 'kpi') {
            applyKpi(bar);
            toggle(bar, 'rf-ready', true);
            return;
        }
        if (bar.classList.contains('rf-open')) {
            return;
        }
        var filters = mode(bar) === 'filters';
        var host = hostOf(bar);
        toggle(bar, 'rf-hosted', !!host);
        var more = host ? null : moreButton(bar);
        var list = entries(bar);
        var avail = steady(bars.get(bar) || {}, inner(bar), performance.now());
        var gap = parseFloat(getComputedStyle(bar).columnGap) || 0;
        // The counter of "Filters ▾" is measured filled: empty, the button was measured too narrow and stuck out of the bar once the number was set.
        var badge = more && more.querySelector('.rf-more-count');
        if (badge && !badge.textContent) {
            badge.textContent = '0';
        }
        toggle(bar, 'rf-measure', true);
        var full = widths(bar, list, false);
        // Filters as icons first (data-rf-icons, e.g. types of the planner): their labels go before a filter folds.
        var iconsFirst = filters && bar.hasAttribute('data-rf-icons');
        var icons = filters && !iconsFirst ? full : widths(bar, list, true);
        var moreW = more ? more.getBoundingClientRect().width : 0;
        toggle(bar, 'rf-measure', false);
        var reserve = bar.hasAttribute('data-rf-reserve');
        if (reserve) {
            bar.style.setProperty('--rf-more-w', Math.ceil(moreW) + 'px');
        }
        var choice = fit(avail, full, list, gap, moreW, reserve);
        var useIcons = false;
        // Icons only last: too few labels fit, or even everything folded (kept entries included) does not fit.
        if (iconsFirst ? choice.k < choice.fold.length
            : !filters && (!choice.ok || (choice.k < choice.fold.length && choice.k < Math.min(MIN_LABELS, choice.fold.length)))) {
            useIcons = true;
            choice = fit(avail, icons, list, gap, moreW, reserve);
        }
        toggle(bar, 'rf-icons', useIcons);
        if (useIcons) {
            list.forEach(function (e) {
                (e.matches('button, a') ? [e] : Array.prototype.slice.call(e.querySelectorAll(':scope > button, :scope > a'))).forEach(function (b) {
                    // Tooltip = current name of the button ("Test" turned into "Test again"), except a title set by hand.
                    var auto = b.hasAttribute('data-rf-auto-title');
                    if ((auto || !b.getAttribute('title')) && labelOf(b)) {
                        b.setAttribute('title', labelOf(b));
                        b.setAttribute('data-rf-auto-title', '');
                    }
                });
            });
        }
        var over = 0;
        choice.fold.forEach(function (i, j) {
            toggle(list[i], 'rf-over', j >= choice.k);
            if (j >= choice.k) {
                over++;
            }
        });
        toggle(bar, 'rf-more-on', over > 0);
        // "Filters ▾" right after the filters: the kept tools that follow them go behind it.
        var last = choice.fold.length > 0 ? Math.max.apply(null, choice.fold) : -1;
        list.forEach(function (e, i) { toggle(e, 'rf-after', filters && !foldable(e) && i > last); });
        var count = more && more.querySelector('.rf-more-count');
        if (count) {
            count.textContent = over > 0 ? String(over) : '';
        }
        // Minimum room (kept entries as icons, the rest in "⋯"): min-width of the bar, read by tab-fit.js and by a parent bar.
        var minW = moreW, kept = 1;
        list.forEach(function (e, i) {
            if (!foldable(e)) {
                minW += icons[i];
                kept++;
            }
        });
        bar.style.setProperty('--rf-min', Math.ceil(minW + (kept - 1) * gap) + 'px');
        syncHost(bar);
        toggle(bar, 'rf-ready', true);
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
        // A counter, an entry or a label that changes: new computation (not for the added menu nor the open lists).
        w.mutation = new MutationObserver(function (records) {
            syncHost(bar);
            if (records.some(function (r) { return !(r.target.closest && r.target.closest('.rf-more, .rf-host-section')); })) {
                schedule(bar);
            }
        });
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
        document.querySelectorAll('[data-row-fit]').forEach(watch);
    }

    var pending = 0;

    function start() {
        scan();
        new MutationObserver(function () {
            cancelAnimationFrame(pending);
            pending = requestAnimationFrame(scan);
        }).observe(document.body, { childList: true, subtree: true });
        window.addEventListener('resize', function () { bars.forEach(function (w, bar) { schedule(bar); }); });
        // tab-fit.js has set a new minimum room on a tab bar: the rows are recomputed.
        document.addEventListener('tabfit-min', function () { bars.forEach(function (w, bar) { schedule(bar); }); });
        if (document.fonts && document.fonts.addEventListener) {
            document.fonts.addEventListener('loadingdone', function () { bars.forEach(function (w, bar) { schedule(bar); }); });
        }
        // Click outside the open bar or Escape: "⋯" and "Filters ▾" close.
        document.addEventListener('click', function (ev) {
            bars.forEach(function (w, bar) {
                if (bar.classList.contains('rf-open') && !bar.contains(ev.target)) {
                    setOpen(bar, false);
                    schedule(bar);
                }
            });
        }, true);
        document.addEventListener('keydown', function (ev) {
            if (ev.key === 'Escape') {
                bars.forEach(function (w, bar) {
                    if (bar.classList.contains('rf-open')) {
                        setOpen(bar, false);
                        schedule(bar);
                    }
                });
            }
        });
    }

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', start);
    } else {
        start();
    }

    return { apply: apply, fit: fit, steady: steady };
})();
