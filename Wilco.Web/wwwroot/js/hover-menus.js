// Hover menus.
// 1. "+N" badges (Shared/Components/MoreChip.razor): the list opens on hover, keyboard focus and click (which keeps it open),
// placed in fixed position under the badge (above if room is lacking), so never cut by a scrolling table. Escape, a click
// elsewhere or a scroll close it. Listeners delegated on the document: nothing to wire component by component.
(function () {
    var MARGIN = 8;

    function place(chip) {
        var button = chip.querySelector('.more-chip-btn');
        var pop = chip.querySelector('.more-chip-pop');
        if (!button || !pop) {
            return;
        }
        var r = button.getBoundingClientRect();
        pop.style.top = wilcoScale.px(r.bottom);
        pop.style.left = wilcoScale.px(r.left);
        var p = pop.getBoundingClientRect();
        var vw = wilcoScale.viewW();
        if (p.right > vw - MARGIN) {
            pop.style.left = wilcoScale.px(Math.max(MARGIN, vw - MARGIN - p.width));
        }
        if (p.bottom > window.innerHeight - MARGIN && r.top - p.height > MARGIN) {
            pop.style.top = wilcoScale.px((r.top - p.height));
        }
    }

    function show(chip, cls) {
        chip.classList.add(cls);
        chip.querySelector('.more-chip-btn').setAttribute('aria-expanded', 'true');
        place(chip);
    }

    function hide(chip, cls) {
        chip.classList.remove(cls);
        if (!chip.classList.contains('open') && !chip.classList.contains('hover')) {
            chip.querySelector('.more-chip-btn').setAttribute('aria-expanded', 'false');
        }
    }

    function closeAll(except) {
        document.querySelectorAll('.more-chip.open, .more-chip.hover').forEach(function (chip) {
            if (chip !== except) {
                hide(chip, 'open');
                hide(chip, 'hover');
            }
        });
    }

    document.addEventListener('pointerover', function (e) {
        var chip = e.target.closest && e.target.closest('.more-chip');
        if (chip && e.pointerType !== 'touch' && !chip.classList.contains('hover')) {
            show(chip, 'hover');
        }
    });

    document.addEventListener('pointerout', function (e) {
        var chip = e.target.closest && e.target.closest('.more-chip');
        if (chip && !(e.relatedTarget && chip.contains(e.relatedTarget))) {
            hide(chip, 'hover');
        }
    });

    // Capture: before the click of the table row (which would open the VM page).
    document.addEventListener('click', function (e) {
        var chip = e.target.closest && e.target.closest('.more-chip');
        closeAll(chip);
        if (chip && e.target.closest('.more-chip-btn')) {
            if (chip.classList.contains('open')) {
                hide(chip, 'open');
            } else {
                show(chip, 'open');
            }
        }
    }, true);

    document.addEventListener('focusin', function (e) {
        var chip = e.target.closest && e.target.closest('.more-chip');
        closeAll(chip);
        if (chip && e.target.matches(':focus-visible')) {
            show(chip, 'hover');
        }
    });

    document.addEventListener('keydown', function (e) {
        if (e.key === 'Escape' && document.querySelector('.more-chip.open, .more-chip.hover')) {
            closeAll(null);
        }
    });

    window.addEventListener('scroll', function () { closeAll(null); }, true);
    window.addEventListener('resize', function () { closeAll(null); });
})();

// 2. "…" circle of an inventory row (.inv-act): the bar opens on hover and with the keyboard (CSS); a click on the circle (or Enter /
// Space) keeps it open, a second click closes it (and it stays closed as long as the mouse or focus have not left).
(function () {
    function setOpen(scope, open) {
        scope.classList.toggle('open', open);
        scope.classList.toggle('shut', !open);
        var dots = scope.querySelector('.inv-act-dots');
        if (dots) {
            dots.setAttribute('aria-expanded', open ? 'true' : 'false');
        }
    }

    document.addEventListener('click', function (e) {
        var scope = e.target.closest && e.target.closest('.inv-act');
        document.querySelectorAll('.inv-act.open').forEach(function (other) {
            if (other !== scope) {
                setOpen(other, false);
                other.classList.remove('shut');
            }
        });
        if (scope && e.target.closest('.inv-act-dots')) {
            var open = !scope.classList.contains('open');
            setOpen(scope, open);
            // With the keyboard (Enter / Space: click without a pointer), focus moves to the first possible action.
            var first = open && e.detail === 0 && scope.querySelector('.inv-act-bar button:not([disabled]), .inv-act-bar a:not(.disabled)');
            if (first) {
                first.focus();
            }
        }
    }, true);

    // Only one bar at a time: hovering the circle of a row closes the others at once (without the 150 ms delay: "quiet" class),
    // including the one kept open by a click.
    // Row already handled as long as the pointer stays on it: each element hovered in the same row no longer goes over
    // all the rows of the table again (500 rows of the Inventory at each movement).
    var quietedFor = null;
    document.addEventListener('pointerover', function (e) {
        var scope = e.target.closest && e.target.closest('.inv-act');
        if (!scope || e.pointerType === 'touch') {
            return;
        }
        if (scope === quietedFor && scope.isConnected) {
            return;
        }
        quietedFor = scope;
        scope.classList.remove('quiet');
        document.querySelectorAll('.inv-act').forEach(function (other) {
            if (other !== scope) {
                if (other.classList.contains('open')) {
                    setOpen(other, false);
                    other.classList.remove('shut');
                }
                other.classList.add('quiet');
            }
        });
    });

    document.addEventListener('pointerout', function (e) {
        if (quietedFor && !(e.relatedTarget && quietedFor.contains(e.relatedTarget))) {
            quietedFor = null;
        }
        var scope = e.target.closest && e.target.closest('.inv-act.shut');
        if (scope && !(e.relatedTarget && scope.contains(e.relatedTarget))) {
            scope.classList.remove('shut');
        }
    });

    document.addEventListener('focusout', function (e) {
        var scope = e.target.closest && e.target.closest('.inv-act');
        if (scope && !(e.relatedTarget && scope.contains(e.relatedTarget))) {
            var hovered = scope.matches(':hover');
            setOpen(scope, false);
            if (!hovered) {
                scope.classList.remove('shut');
            }
        }
    });

    document.addEventListener('keydown', function (e) {
        if (e.key !== 'Escape') {
            return;
        }
        var scope = document.activeElement && document.activeElement.closest && document.activeElement.closest('.inv-act');
        document.querySelectorAll('.inv-act.open').forEach(function (s) { setOpen(s, false); });
        if (scope) {
            setOpen(scope, false);
            var dots = scope.querySelector('.inv-act-dots');
            if (dots) {
                dots.focus();
            }
        }
    });
})();

// 3. Right-click menu (Shared/Components/Layout/ContextMenuHost.razor): placed at the click point (under the focused element for
// Shift+F10 or the Menu key, which give no point), brought back into the window; focus on the first enabled item, arrows, Home and
// End to move from one to another, Escape or Tab close it and give focus back. A scroll, a resize or leaving the window
// close it. An input field or selected text keep the browser menu (copy, paste).
window.contextMenu = (function () {
    var MARGIN = 8;
    var FIELD = 'textarea, select, [contenteditable]:not([contenteditable="false"]), ' +
        'input:not([type="checkbox"]):not([type="radio"]):not([type="button"]):not([type="submit"]):not([type="reset"])';
    var state = null;

    function items(menu) {
        return Array.prototype.slice.call(menu.querySelectorAll('.vm-more-item:not([disabled])'));
    }

    function release() {
        if (!state) {
            return;
        }
        window.removeEventListener('scroll', state.dismiss, true);
        window.removeEventListener('resize', state.dismiss);
        window.removeEventListener('blur', state.dismiss);
        document.removeEventListener('keydown', onKeydown, true);
        state = null;
    }

    function close(restoreFocus) {
        var current = state;
        if (!current) {
            return;
        }
        release();
        if (restoreFocus && current.previous && current.previous.isConnected && current.previous.focus) {
            current.previous.focus({ preventScroll: true });
        }
        current.dotnet.invokeMethodAsync('CloseFromScript').catch(function () { });
    }

    function place(menu, x, y, previous) {
        if (x <= 0 && y <= 0 && previous && previous !== document.body) {
            var r = previous.getBoundingClientRect();
            x = r.left;
            y = r.bottom;
        }
        var vw = wilcoScale.viewW();
        var vh = window.innerHeight;
        var w = wilcoScale.width(menu);
        var h = wilcoScale.height(menu);
        // No room on the right or below: the menu opens on the other side of the pointer, never outside the window.
        var left = x + w > vw - MARGIN ? x - w : x;
        var top = y + h > vh - MARGIN ? y - h : y;
        menu.style.left = wilcoScale.px(Math.max(MARGIN, Math.min(left, vw - MARGIN - w)));
        menu.style.top = wilcoScale.px(Math.max(MARGIN, Math.min(top, vh - MARGIN - h)));
    }

    function onKeydown(e) {
        var menu = state && state.menu;
        if (!menu || !menu.isConnected) {
            release();
            return;
        }
        var list = items(menu);
        var index = list.indexOf(document.activeElement);
        var next = null;
        switch (e.key) {
            case 'Escape':
            case 'Tab':
                e.preventDefault();
                e.stopPropagation();
                close(true);
                return;
            case 'ArrowDown':
                next = list[(index + 1) % list.length];
                break;
            case 'ArrowUp':
                next = list[(index <= 0 ? list.length : index) - 1];
                break;
            case 'Home':
                next = list[0];
                break;
            case 'End':
                next = list[list.length - 1];
                break;
            case ' ':
                // Space on a link: like Enter.
                if (document.activeElement && document.activeElement.tagName === 'A' && menu.contains(document.activeElement)) {
                    e.preventDefault();
                    document.activeElement.click();
                }
                return;
            default:
                return;
        }
        e.preventDefault();
        if (next) {
            next.focus({ preventScroll: true });
        }
    }

    // Before Blazor (which listens on the document): in a field or on selected text, the browser menu stays.
    window.addEventListener('contextmenu', function (e) {
        var target = e.target;
        if (!(target instanceof Element)) {
            return;
        }
        var selection = window.getSelection();
        var selected = selection && !selection.isCollapsed && selection.toString().trim() !== '' && selection.containsNode(target, true);
        if (target.closest(FIELD) || selected) {
            e.stopPropagation();
        }
    }, true);

    return {
        open: function (menu, x, y, dotnet) {
            release();
            if (!menu) {
                return;
            }
            state = { menu: menu, dotnet: dotnet, previous: document.activeElement, dismiss: function () { close(false); } };
            place(menu, x, y, state.previous);
            window.addEventListener('scroll', state.dismiss, true);
            window.addEventListener('resize', state.dismiss);
            window.addEventListener('blur', state.dismiss);
            document.addEventListener('keydown', onKeydown, true);
            (items(menu)[0] || menu).focus({ preventScroll: true });
        },
        release: release
    };
})();

// Menu placed over the page (fixed position) under its button, right-aligned: never cut by a cell or a scrolling table
// (Services badge of the inventory, "…" of a Docker stack). Always downwards like the other menus (opened upwards, it
// would hide the view choice), its list scrolling if room is lacking; above when almost nothing remains below, or when it
// fits entirely above and not below ("…" of a container at the bottom of a phone: otherwise the menu is cut by the bottom of
// the screen). Scrolling the page closes it (click on its backdrop).
window.placeFixedMenu = function (button, menu, backdrop) {
    if (!button || !menu || !button.isConnected) {
        return;
    }
    var r = button.getBoundingClientRect();
    var vw = wilcoScale.viewW();
    var vh = window.innerHeight;
    var m = 8;
    menu.style.maxHeight = '';
    menu.style.overflowY = '';
    var height = wilcoScale.height(menu);
    var below = vh - m - (r.bottom + 4);
    var above = r.top - 4 - m;
    var top = r.bottom + 4;
    var room = below;
    if (height > below && above > below && (below < Math.min(height, 160) || height <= above)) {
        room = above;
        top = Math.max(m, r.top - 4 - height);
    }
    if (height > room) {
        menu.style.maxHeight = wilcoScale.px(room);
        menu.style.overflowY = 'auto';
    }
    menu.style.top = wilcoScale.px(top);
    menu.style.left = wilcoScale.px(Math.max(m, Math.min(r.right - wilcoScale.width(menu), vw - m - wilcoScale.width(menu))));
    menu.style.visibility = 'visible';
    // A single listener per menu backdrop: a reopened menu does not keep those of the previous openings.
    if (backdrop) {
        if (backdrop.hmScroll) {
            window.removeEventListener('scroll', backdrop.hmScroll, true);
        }
        backdrop.hmScroll = function () { backdrop.hmScroll = null; if (backdrop.isConnected) { backdrop.click(); } };
        window.addEventListener('scroll', backdrop.hmScroll, { once: true, capture: true });
    }
};

/** "…" menu opened in an area (rows of a table): placed over the page, like placeFixedMenu (content of a PBS datastore). */
window.placeOpenMenu = function (root) {
    var menu = root && root.querySelector ? root.querySelector('.dk-menu-fixed') : null;
    if (!menu) {
        return;
    }
    var wrap = menu.parentElement;
    window.placeFixedMenu(wrap.querySelector('button'), menu, wrap.querySelector('.vm-more-backdrop'));
};

// 5. Tooltip glued to the mouse: every [data-tip] element shows at once its name in bold (and [data-tip-sub] below), next to the
// pointer, brought back into the window; nothing on touch (the click acts). E.g.: the hosts of the DR capacity.
(function () {
    var tip = null;
    var last = null;

    function bubble() {
        if (!tip) {
            tip = document.createElement('div');
            tip.className = 'mouse-tip';
            tip.setAttribute('aria-hidden', 'true');
            document.body.appendChild(tip);
        }
        return tip;
    }

    function move(e) {
        var t = bubble();
        var x = e.clientX + 14;
        var y = e.clientY + 16;
        var vw = wilcoScale.viewW();
        if (x + wilcoScale.width(t) > vw - 8) {
            x = e.clientX - 14 - wilcoScale.width(t);
        }
        if (y + wilcoScale.height(t) > window.innerHeight - 8) {
            y = e.clientY - 16 - wilcoScale.height(t);
        }
        t.style.left = wilcoScale.px(Math.max(8, x));
        t.style.top = wilcoScale.px(Math.max(8, y));
    }

    function hide() {
        if (tip) {
            tip.classList.remove('show');
        }
    }

    function update(e) {
        var target = e.pointerType !== 'touch' && e.target.closest && e.target.closest('[data-tip], [data-no-tip]');
        // [data-no-tip]: area that cuts off its parent's tooltip (reading strips of the CPU and RAM tiles).
        if (target && target.hasAttribute('data-no-tip')) {
            target = null;
        }
        if (!target) {
            if (tip) {
                tip.classList.remove('show');
            }
            return;
        }
        var t = bubble();
        var name = target.getAttribute('data-tip');
        var sub = target.getAttribute('data-tip-sub') || '';
        if (t.dataset.name !== name || t.dataset.sub !== sub) {
            t.dataset.name = name;
            t.dataset.sub = sub;
            t.textContent = '';
            var b = document.createElement('b');
            b.textContent = name;
            t.appendChild(b);
            // One line per line break of data-tip-sub (CPU and RAM tiles: current, average, max).
            sub.split('\n').forEach(function (line) {
                if (line) {
                    var s = document.createElement('span');
                    s.textContent = line;
                    t.appendChild(s);
                }
            });
        }
        t.classList.add('show');
        last = { pointerType: e.pointerType, clientX: e.clientX, clientY: e.clientY };
        move(e);
    }

    // Text changed under the motionless mouse (click: "cancel the simulation"): tooltip reread at the same place.
    var pending = false;
    function refresh() {
        if (pending || !last || !tip || !tip.classList.contains('show')) {
            return;
        }
        pending = true;
        requestAnimationFrame(function () {
            pending = false;
            var el = document.elementFromPoint(last.clientX, last.clientY) || document.body;
            update({ pointerType: last.pointerType, target: el, clientX: last.clientX, clientY: last.clientY });
        });
    }

    // Keyboard (dashboard charts): a focusable [data-tip] element (Tab) shows its tooltip above it, Escape closes it.
    document.addEventListener('focusin', function (e) {
        var el = e.target.closest && e.target.closest('[data-tip]');
        if (el && e.target.matches && e.target.matches(':focus-visible')) {
            var r = el.getBoundingClientRect();
            update({ pointerType: 'keyboard', target: el, clientX: r.left + r.width / 2, clientY: r.top - 24 });
        }
    });
    document.addEventListener('focusout', hide);
    document.addEventListener('keydown', function (e) { if (e.key === 'Escape') { hide(); } });
    document.addEventListener('pointermove', update);
    new MutationObserver(refresh).observe(document.body, { subtree: true, attributes: true, attributeFilter: ['data-tip', 'data-tip-sub'] });
    // Mouse out of the window, window left, scrolling: tooltip hidden.
    document.addEventListener('pointerout', function (e) { if (!e.relatedTarget) { hide(); } });
    window.addEventListener('blur', hide);
    window.addEventListener('scroll', hide, true);
})();

// Task panel of the header: on opening it, the menus already open on the page ("⋯" of a row, power ▾,
// "⋯" of the bulk bar) close through their backdrop, like a click outside: the panel never covers them.
window.openMenus = {
    closeAll: function () {
        document.querySelectorAll('.vm-more-backdrop, .menu-backdrop').forEach(function (backdrop) {
            if (!backdrop.closest('.ops-menu')) {
                backdrop.click();
            }
        });
    }
};

// 6. Hover cards (.hover-card, e.g. 24 h curves of a Docker host VM of the inventory): the .hover-card-pop card opens on hover and
// on keyboard focus, never on click; placed in fixed position under the trigger (above if room is lacking), repositioned when its content
// arrives, so never cut by a scrolling table. Escape, a scroll or the mouse leaving close it.
(function () {
    var MARGIN = 8;
    var watched = null;

    function place(card) {
        var pop = card.querySelector('.hover-card-pop');
        if (!pop) {
            return;
        }
        var r = card.getBoundingClientRect();
        pop.style.top = wilcoScale.px(r.bottom);
        pop.style.left = wilcoScale.px(r.left);
        var p = pop.getBoundingClientRect();
        var vw = wilcoScale.viewW();
        if (p.right > vw - MARGIN) {
            pop.style.left = wilcoScale.px(Math.max(MARGIN, vw - MARGIN - p.width));
        }
        if (p.bottom > window.innerHeight - MARGIN && r.top - p.height > MARGIN) {
            pop.style.top = wilcoScale.px((r.top - p.height));
        }
    }

    function show(card) {
        card.classList.add('hover');
        place(card);
        var pop = card.querySelector('.hover-card-pop');
        if (watched) {
            watched.disconnect();
            watched = null;
        }
        if (pop && window.ResizeObserver) {
            watched = new ResizeObserver(function () {
                if (card.classList.contains('hover')) {
                    place(card);
                }
            });
            watched.observe(pop);
        }
    }

    function hideAll(except) {
        document.querySelectorAll('.hover-card.hover').forEach(function (card) {
            if (card !== except) {
                card.classList.remove('hover');
            }
        });
    }

    document.addEventListener('pointerover', function (e) {
        var card = e.target.closest && e.target.closest('.hover-card');
        if (card && e.pointerType !== 'touch' && !card.classList.contains('hover')) {
            hideAll(card);
            show(card);
        }
    });

    document.addEventListener('pointerout', function (e) {
        var card = e.target.closest && e.target.closest('.hover-card');
        if (card && !(e.relatedTarget && card.contains(e.relatedTarget))) {
            hideAll(null);
        }
    });

    document.addEventListener('focusin', function (e) {
        var card = e.target.closest && e.target.closest('.hover-card');
        hideAll(card);
        if (card && e.target.matches(':focus-visible')) {
            show(card);
        }
    });

    document.addEventListener('focusout', function (e) {
        var card = e.target.closest && e.target.closest('.hover-card');
        if (card && !(e.relatedTarget && card.contains(e.relatedTarget)) && !card.matches(':hover')) {
            hideAll(null);
        }
    });

    document.addEventListener('keydown', function (e) {
        if (e.key === 'Escape') {
            hideAll(null);
        }
    });

    window.addEventListener('scroll', function () { hideAll(null); }, true);
    window.addEventListener('resize', function () { hideAll(null); });
})();

// 7. Bulk action bar stuck at the bottom (BulkBar, .gbar.bottom-bar): it appears at the first checked box, over the list.
// The checked row fell under it (box checked at the bottom of the screen): it moves up just above the bar, by scrolling the table
// then the page. Listener delegated on the document: nothing to wire page by page (inventory, Docker).
(function () {
    var GAP = 8;

    function scrollable(el) {
        return el.scrollHeight > el.clientHeight && /(auto|scroll)/.test(getComputedStyle(el).overflowY);
    }

    function reveal(box) {
        var bar = document.querySelector('.gbar.bottom-bar');
        if (!bar || !box.isConnected || !box.checked) {
            return false;
        }
        var row = box.closest('tr, li') || box.parentElement;
        var r = row.getBoundingClientRect();
        var b = bar.getBoundingClientRect();
        var overlap = r.bottom - b.top + GAP;
        if (overlap <= 0 || r.top >= b.bottom) {
            return true;
        }
        for (var el = row.parentElement; el && overlap > 0; el = el.parentElement) {
            if (scrollable(el)) {
                var before = el.scrollTop;
                el.scrollTop += overlap;
                overlap -= el.scrollTop - before;
            }
        }
        return true;
    }

    document.addEventListener('change', function (e) {
        var box = e.target;
        if (!(box instanceof HTMLInputElement) || box.type !== 'checkbox' || !box.checked) {
            return;
        }
        // The bar arrives at the next render (Blazor): a few short attempts.
        [60, 200, 450].forEach(function (delay) {
            setTimeout(function () { reveal(box); }, delay);
        });
    }, true);
})();

// 8. "⋯" menus of rows (.vm-more-menu): in a scrolling table, the menu opened on the last row was cut by the
// bottom of the table (action planner). As soon as a menu appears, it switches to fixed position at the exact place where the stylesheet
// of its page puts it (under the button, beside it, aligned left or right), hence over the page; flipped to the other side of its
// button if room is lacking, its list scrolling if neither side is enough, always within the window. It follows scrolling and closes
// (click on its backdrop) when its button goes out of view. Only the menu styles change: no node moved (Blazor), keyboard and focus
// unchanged. Menus already placed by placeFixedMenu (.dk-menu-fixed) keep their placement.
(function () {
    var MARGIN = 8;
    var open = [];
    var seen = window.WeakSet ? new WeakSet() : null;

    function anchorOf(menu) {
        var wrap = menu.parentElement;
        return (wrap && wrap.querySelector(':scope > button, :scope > .btn')) || wrap;
    }

    function inView(el) {
        var r = el.getBoundingClientRect();
        if (r.width === 0 && r.height === 0) {
            return false;
        }
        for (var p = el.parentElement; p && p !== document.body; p = p.parentElement) {
            if (/(auto|scroll|hidden|clip)/.test(getComputedStyle(p).overflow)) {
                var c = p.getBoundingClientRect();
                if (r.bottom <= c.top || r.top >= c.bottom || r.right <= c.left || r.left >= c.right) {
                    return false;
                }
            }
        }
        return r.bottom > 0 && r.top < window.innerHeight;
    }

    // Writes top/left (screen pixels), then corrects the offset if a transformed parent serves as the reference of the fixed position.
    function put(menu, top, left) {
        menu.style.top = wilcoScale.px(top);
        menu.style.left = wilcoScale.px(left);
        var r = menu.getBoundingClientRect();
        if (Math.abs(r.top - top) > 0.5 || Math.abs(r.left - left) > 0.5) {
            menu.style.top = wilcoScale.px(top + (top - r.top));
            menu.style.left = wilcoScale.px(left + (left - r.left));
        }
    }

    function place(item) {
        var menu = item.menu;
        var a = item.anchor.getBoundingClientRect();
        var vw = wilcoScale.viewW();
        var vh = window.innerHeight;
        // The measurement puts the list back at the top (height freed): its scroll position is restored at the end.
        var scrolled = menu.scrollTop;
        menu.style.maxHeight = '';
        menu.style.overflowY = '';
        var h = wilcoScale.height(menu);
        var w = wilcoScale.width(menu);
        var top = a.top + item.dy;
        // On the other side of the button: the menu, mirrored around it (under the button -> above).
        var flipped = a.bottom - item.dy - h;
        if (top < MARGIN || top + h > vh - MARGIN) {
            if (flipped >= MARGIN && flipped + h <= vh - MARGIN) {
                top = flipped;
            } else {
                // Neither side is enough: the larger of the two, the list scrolling.
                var down = vh - MARGIN - Math.max(MARGIN, top);
                var up = flipped + h - MARGIN;
                var room = Math.max(MARGIN, Math.max(down, up));
                top = down >= up ? Math.max(MARGIN, top) : MARGIN;
                if (h > room) {
                    menu.style.maxHeight = wilcoScale.px(room);
                    menu.style.overflowY = 'auto';
                } else {
                    top = Math.max(MARGIN, Math.min(top, vh - MARGIN - h));
                }
            }
        }
        put(menu, top, Math.max(MARGIN, Math.min(a.left + item.dx, vw - MARGIN - w)));
        if (scrolled > 0) {
            menu.scrollTop = scrolled;
        }
    }

    function adopt(menu) {
        if (menu.classList.contains('dk-menu-fixed') || getComputedStyle(menu).position !== 'absolute') {
            return;
        }
        var anchor = anchorOf(menu);
        if (!anchor) {
            return;
        }
        // Place given by its page (before any change): offset from the button and width, kept in fixed position.
        var m = menu.getBoundingClientRect();
        var a = anchor.getBoundingClientRect();
        var item = { menu: menu, anchor: anchor, dy: m.top - a.top, dx: m.left - a.left };
        // With reduced motion, app.css gives every element a tiny transition: the place measured by place() would still be the old one.
        menu.style.transition = 'none';
        menu.style.position = 'fixed';
        menu.style.right = 'auto';
        menu.style.bottom = 'auto';
        menu.style.width = wilcoScale.px(m.width);
        place(item);
        if (window.ResizeObserver) {
            item.watch = new ResizeObserver(function () {
                if (menu.isConnected) {
                    place(item);
                }
            });
            item.watch.observe(menu);
        }
        open.push(item);
    }

    function prune() {
        open = open.filter(function (item) {
            if (item.menu.isConnected) {
                return true;
            }
            if (item.watch) {
                item.watch.disconnect();
            }
            return false;
        });
    }

    var menus = document.getElementsByClassName('vm-more-menu');
    new MutationObserver(function (records) {
        var added = records.some(function (r) { return r.addedNodes.length > 0; });
        prune();
        if (!added) {
            return;
        }
        for (var i = 0; i < menus.length; i++) {
            var menu = menus[i];
            if (seen ? !seen.has(menu) : !open.some(function (item) { return item.menu === menu; })) {
                if (seen) {
                    seen.add(menu);
                }
                adopt(menu);
            }
        }
    }).observe(document.body, { childList: true, subtree: true });

    var pending = false;
    function follow(e) {
        if (pending || open.length === 0) {
            return;
        }
        // Scrolling INSIDE a menu (list too long for the window): the menu does not move, otherwise it went back to the top at each notch.
        var target = e && e.target;
        if (target && target.nodeType === 1 && open.some(function (item) { return item.menu.contains(target); })) {
            return;
        }
        pending = true;
        requestAnimationFrame(function () {
            pending = false;
            prune();
            open.forEach(function (item) {
                if (inView(item.anchor)) {
                    place(item);
                    return;
                }
                var backdrop = item.menu.parentElement && item.menu.parentElement.querySelector(':scope > .vm-more-backdrop');
                if (backdrop) {
                    backdrop.click();
                } else {
                    place(item);
                }
            });
        });
    }

    window.addEventListener('scroll', follow, { capture: true, passive: true });
    window.addEventListener('resize', follow);
})();

// 9. "Button" elements that are not <button> ([role=button][tabindex], e.g. lanes of the Reverse proxy flow): Space activates them
// (handled by their page) without also scrolling the page. Only when focus is on the element itself, never on a field or a
// real button it contains. No node touched.
(function () {
    document.addEventListener('keydown', function (e) {
        if (e.key !== ' ' || e.defaultPrevented || e.altKey || e.ctrlKey || e.metaKey) {
            return;
        }
        var t = e.target;
        if (t && t.nodeType === 1 && t.getAttribute('role') === 'button' && t.hasAttribute('tabindex') && !/^(BUTTON|A|INPUT|SELECT|TEXTAREA)$/.test(t.tagName)
            && !t.isContentEditable) {
            e.preventDefault();
        }
    });
})();
