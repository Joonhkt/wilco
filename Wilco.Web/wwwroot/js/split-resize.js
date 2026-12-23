// Width handle of the "Side by side" view of the Inventory: dragged with the mouse, or with the arrows when it has focus
// (Shift: bigger step; Home: original width, End: maximum width); double click: original width.
// The width is set in the CSS variable --inv-list-w on <html> (CSS bounds it: list of at least 18 rem, page of at least 32 rem) and remembered
// per person in localStorage. No server call while dragging; without localStorage (private browsing), the setting holds for the session.
(function () {
    var KEY = 'wilco.inv.listWidth';
    var VAR = '--inv-list-w';
    var MIN_REM = 18;
    var SHEET_MIN_REM = 32;
    var DEFAULT_REM = 22;
    var STEP_REM = 1;
    var STEP_BIG_REM = 4;

    // Display zoom ("Very large": --ui-scale on <html>): the measurements (getBoundingClientRect, mouse) are in screen pixels,
    // the CSS variable and the rem in style pixels. Everything is computed in screen pixels; only writing the style goes through wilcoScale.px.
    function scale() {
        return window.wilcoScale ? window.wilcoScale.current() : 1;
    }

    // 1 rem in screen pixels.
    function rem() {
        return (parseFloat(getComputedStyle(document.documentElement).fontSize) || 16) * scale();
    }

    function stored() {
        try {
            var v = parseFloat(localStorage.getItem(KEY));
            return isFinite(v) && v > 0 ? v : null;
        } catch (e) {
            return null;
        }
    }

    // Width remembered in style pixels (that of the CSS variable), hence the same whatever the zoom.
    function store(px) {
        try {
            localStorage.setItem(KEY, String(Math.round(px / scale())));
        } catch (e) { /* storage refused: the setting stays valid for the session */ }
    }

    function clearStored() {
        try {
            localStorage.removeItem(KEY);
        } catch (e) { /* idem */ }
    }

    // Bounds in pixels for the handle's container: the list at least 18 rem, the page at least 32 rem (handle included).
    function bounds(grip) {
        var r = rem();
        var total = grip.parentElement.getBoundingClientRect().width;
        var min = MIN_REM * r;
        var max = Math.max(min, total - SHEET_MIN_REM * r - grip.getBoundingClientRect().width);
        return { min: min, max: max };
    }

    function clamp(px, b) {
        return Math.min(b.max, Math.max(b.min, px));
    }

    function apply(grip, px) {
        document.documentElement.style.setProperty(VAR, window.wilcoScale ? window.wilcoScale.px(px) : px + 'px');
        aria(grip);
    }

    function current(grip) {
        var list = grip.previousElementSibling;
        return list ? list.getBoundingClientRect().width : DEFAULT_REM * rem();
    }

    function aria(grip) {
        var b = bounds(grip);
        grip.setAttribute('aria-valuemin', String(Math.round(b.min)));
        grip.setAttribute('aria-valuemax', String(Math.round(b.max)));
        grip.setAttribute('aria-valuenow', String(Math.round(current(grip))));
    }

    function reset(grip) {
        document.documentElement.style.removeProperty(VAR);
        clearStored();
        aria(grip);
    }

    // Remembered width, set as soon as the script loads (before the first render of the view).
    var saved = stored();
    if (saved) {
        document.documentElement.style.setProperty(VAR, saved + 'px');
    }

    var drag = null;

    document.addEventListener('pointerdown', function (e) {
        var grip = e.target.closest ? e.target.closest('.inv-grip') : null;
        if (!grip || e.button !== 0) {
            return;
        }
        e.preventDefault();
        grip.focus();
        drag = { grip: grip, left: grip.parentElement.getBoundingClientRect().left, half: grip.getBoundingClientRect().width / 2, id: e.pointerId };
        grip.setPointerCapture(e.pointerId);
        grip.classList.add('inv-grip-drag');
        document.body.style.cursor = 'col-resize';
    });

    document.addEventListener('pointermove', function (e) {
        if (!drag || e.pointerId !== drag.id) {
            return;
        }
        apply(drag.grip, clamp(e.clientX - drag.left - drag.half, bounds(drag.grip)));
    });

    function end(e) {
        if (!drag || e.pointerId !== drag.id) {
            return;
        }
        var grip = drag.grip;
        drag = null;
        grip.classList.remove('inv-grip-drag');
        document.body.style.cursor = '';
        store(current(grip));
    }
    document.addEventListener('pointerup', end);
    document.addEventListener('pointercancel', end);

    document.addEventListener('dblclick', function (e) {
        var grip = e.target.closest ? e.target.closest('.inv-grip') : null;
        if (grip) {
            reset(grip);
        }
    });

    document.addEventListener('keydown', function (e) {
        var grip = e.target.closest ? e.target.closest('.inv-grip') : null;
        if (!grip) {
            return;
        }
        var r = rem();
        var step = (e.shiftKey ? STEP_BIG_REM : STEP_REM) * r;
        var b = bounds(grip);
        var next = null;
        if (e.key === 'ArrowLeft') {
            next = current(grip) - step;
        } else if (e.key === 'ArrowRight') {
            next = current(grip) + step;
        } else if (e.key === 'End') {
            next = b.max;
        } else if (e.key === 'Home') {
            e.preventDefault();
            reset(grip);
            return;
        }
        if (next === null) {
            return;
        }
        e.preventDefault();
        next = clamp(next, b);
        apply(grip, next);
        store(next);
    });

    // Window resized: CSS already bounds the width; we only update the values read by screen readers.
    window.addEventListener('resize', function () {
        var grip = document.querySelector('.inv-grip');
        if (grip) {
            aria(grip);
        }
    });
})();
