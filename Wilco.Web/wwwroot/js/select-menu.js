// Drop-down lists (Shared/Components/Select/SelectMenu.razor): the menu is placed over the page (popover, top layer:
// never cut by a scrolling table nor hidden by a dialog box), placed under its button, above if room is lacking, at the bottom of
// the screen on a phone, and followed on scroll. Keyboard: navigation keys do not scroll the page, Escape does not close
// the surrounding dialog box, Tab closes the menu and moves to the next element of the page (Shift+Tab: back to the button).
window.selectMenu = (function () {
    var MARGIN = 8;   // minimum gap with the edges of the window
    var GAP = 4;      // gap between the button and the menu
    var MIN_HEIGHT = 120;
    var FOCUSABLE = 'a[href], button:not([disabled]), input:not([disabled]):not([type="hidden"]), select:not([disabled]), ' +
        'textarea:not([disabled]), [tabindex]:not([tabindex="-1"])';
    var menus = {};

    function isSheet() {
        return window.matchMedia('(max-width: 576px)').matches;
    }

    function place(state) {
        var menu = state.menu;
        var button = state.button;
        if (!menu.isConnected || !button.isConnected) {
            return;
        }
        menu.style.top = '';
        menu.style.left = '';
        menu.style.minWidth = '';
        menu.style.maxHeight = '';
        // Phone: sheet at the bottom of the screen (CSS), without computation.
        if (isSheet()) {
            menu.classList.add('select-menu-sheet');
            return;
        }
        menu.classList.remove('select-menu-sheet');

        var r = button.getBoundingClientRect();
        var vw = wilcoScale.viewW();
        var vh = window.innerHeight;
        // At least the width of the button (and the one the menu takes by itself), never more than the window.
        menu.style.minWidth = wilcoScale.px(Math.min(Math.max(r.width, wilcoScale.width(menu)), vw - 2 * MARGIN));

        var below = vh - r.bottom - GAP - MARGIN;
        var above = r.top - GAP - MARGIN;
        var up = wilcoScale.height(menu) > below && above > below;
        menu.style.maxHeight = wilcoScale.px(Math.max(MIN_HEIGHT, up ? above : below));

        var top = up ? r.top - GAP - wilcoScale.height(menu) : r.bottom + GAP;
        var left = Math.max(MARGIN, Math.min(r.left, vw - MARGIN - wilcoScale.width(menu)));
        menu.style.top = wilcoScale.px(top);
        menu.style.left = wilcoScale.px(left);

        // Browser without popover and transformed ancestor: the "fixed" menu is then placed relative to that ancestor; we correct the measured offset.
        var actual = menu.getBoundingClientRect();
        if (Math.abs(actual.left - left) > 0.5 || Math.abs(actual.top - top) > 0.5) {
            menu.style.left = wilcoScale.px((2 * left - actual.left));
            menu.style.top = wilcoScale.px((2 * top - actual.top));
        }
    }

    function scrollActive(activeId) {
        var active = activeId ? document.getElementById(activeId) : null;
        if (active) {
            active.scrollIntoView({ block: 'nearest' });
        }
    }

    function hide(state) {
        try {
            if (state.layer.hidePopover && state.layer.matches(':popover-open')) {
                state.layer.hidePopover();
            }
        } catch (e) {
            // Already removed from the page.
        }
        state.layer.style.display = 'none';
    }

    function isVisible(element) {
        return element.offsetWidth > 0 || element.offsetHeight > 0 || element.getClientRects().length > 0;
    }

    // Element following the button in tab order, outside the list itself; inside the open dialog box if there is one.
    function nextFocusable(button) {
        var root = button.closest('.select') || button;
        var scope = button.closest('dialog[open]') || document;
        var candidates = scope.querySelectorAll(FOCUSABLE);
        for (var i = 0; i < candidates.length; i++) {
            var candidate = candidates[i];
            if (!root.contains(candidate) && candidate.tabIndex >= 0 && isVisible(candidate)
                && (root.compareDocumentPosition(candidate) & Node.DOCUMENT_POSITION_FOLLOWING)) {
                return candidate;
            }
        }
        return null;
    }

    // Focus in the menu: the search if there is one, otherwise the list. On a touch screen, no virtual keyboard by default: the list,
    // the search can be tapped if needed.
    function focusInside(state) {
        var touch = window.matchMedia('(pointer: coarse)').matches;
        var target = state.search && state.search.isConnected && !touch ? state.search : state.list;
        if (target && target.isConnected) {
            target.focus({ preventScroll: true });
        }
    }

    function close(id) {
        var state = menus[id];
        if (!state) {
            return null;
        }
        delete menus[id];
        window.removeEventListener('resize', state.onMove);
        window.removeEventListener('scroll', state.onMove, true);
        state.menu.removeEventListener('keydown', state.onKey);
        if (state.frame) {
            cancelAnimationFrame(state.frame);
        }
        hide(state);
        return state;
    }

    // Button closed: down / up arrow opens the menu (Blazor side) without scrolling the page.
    document.addEventListener('keydown', function (e) {
        if ((e.key === 'ArrowDown' || e.key === 'ArrowUp') && e.target && e.target.classList && e.target.classList.contains('select-btn')) {
            e.preventDefault();
        }
    });

    return {
        open: function (id, layer, menu, button, list, search, dotNetRef, activeId) {
            close(id);
            if (!layer || !menu || !button) {
                return;
            }
            var state = { layer: layer, menu: menu, button: button, list: list, search: search, dotNetRef: dotNetRef, frame: 0, activeId: activeId };
            try {
                if (layer.showPopover) {
                    layer.showPopover();
                }
            } catch (e) {
                // Browser without popover: the backdrop and the menu stay in fixed position, above the page.
            }
            place(state);

            state.onMove = function (e) {
                // Scrolling in the menu itself: nothing to reposition.
                if (e && e.type === 'scroll' && e.target && e.target.nodeType === 1 && menu.contains(e.target)) {
                    return;
                }
                if (!state.frame) {
                    state.frame = requestAnimationFrame(function () {
                        state.frame = 0;
                        place(state);
                    });
                }
            };
            state.onKey = function (e) {
                var inSearch = e.target === state.search;
                switch (e.key) {
                    case 'ArrowDown':
                    case 'ArrowUp':
                    case 'Enter':
                    case 'Escape':
                        e.preventDefault();
                        break;
                    case 'Home':
                    case 'End':
                    case ' ':
                        if (!inSearch) {
                            e.preventDefault();
                        }
                        break;
                    case 'Tab':
                        e.preventDefault();
                        close(id);
                        var next = e.shiftKey ? null : nextFocusable(button);
                        (next || button).focus();
                        dotNetRef.invokeMethodAsync('CloseFromScript').catch(function () { /* composant deja libere */ });
                        break;
                }
            };
            window.addEventListener('resize', state.onMove);
            window.addEventListener('scroll', state.onMove, true);
            menu.addEventListener('keydown', state.onKey);
            menus[id] = state;

            focusInside(state);
            scrollActive(activeId);
        },

        update: function (id, activeId) {
            var state = menus[id];
            if (!state) {
                return;
            }
            place(state);
            // The active row is only brought into view if it has changed: a render of the page (task refresh, counters) does not
            // make the list being scrolled with the mouse jump.
            if (activeId !== state.activeId) {
                state.activeId = activeId;
                scrollActive(activeId);
            }
            // Focus stays in the menu (after a click on "Clear", for example).
            if (!state.menu.contains(document.activeElement)) {
                focusInside(state);
            }
        },

        close: function (id) {
            close(id);
        }
    };
})();
