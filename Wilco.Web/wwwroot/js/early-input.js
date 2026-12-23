// Input typed before the circuit is connected: the page is first rendered server-side, then Blazor replaces it with the interactive page
// (the fields start empty again). We keep here what was typed into a text field during that time, and put it back into the
// field that takes its place (same page, same accessible name), with an "input" event so that Blazor filters the list. Nothing is
// kept more than a few seconds; input typed by hand afterwards replaces the kept value.
// Only before the first interactive render (data-interactive marker of Routes.razor): after that, nothing is kept or replayed (otherwise a
// removed field, a row of a list or a closed dialog, would see its text forced into a field that looks like it). Never in a
// dialog nor for a one-time code.
(function () {
    var WINDOW_MS = 15000;
    // After the text is put back, a page still loading its settings may empty the field: the text is put again as long as the person has
    // touched nothing (click, key) and at most SETTLE_MS.
    var SETTLE_MS = 4000;
    var pending = null;
    var timer = 0;
    var done = false;
    var observer = null;

    function interactive() {
        return document.querySelector('[data-interactive]') !== null;
    }

    // Interactive page and text put back (or nothing to put back): the script withdraws for the rest of the session.
    function finish() {
        done = true;
        pending = null;
        if (timer) {
            clearInterval(timer);
            timer = 0;
        }
        if (observer) {
            observer.disconnect();
        }
    }

    function keyOf(el) {
        return [location.pathname, el.getAttribute('aria-label'), el.getAttribute('placeholder'), el.name, el.id, el.className].join('|');
    }

    function isText(el) {
        if (!el || el.tagName !== 'INPUT') {
            return false;
        }
        var t = (el.getAttribute('type') || 'text').toLowerCase();
        var auto = (el.getAttribute('autocomplete') || '').toLowerCase();
        return (t === 'text' || t === 'search') && !el.closest('dialog') && auto !== 'one-time-code' && auto !== 'new-password';
    }

    // Input from before the connection: as long as the field is that of the server render (attached to the original page).
    // Already typed before this script ran (field filled by the browser or by hand): kept likewise.
    Array.prototype.forEach.call(document.querySelectorAll('input'), function (el) {
        if (isText(el) && el.value) {
            pending = { key: keyOf(el), value: el.value, el: el, at: Date.now() };
        }
    });

    document.addEventListener('input', function (e) {
        if (done || interactive() || !isText(e.target) || e.isTrusted === false) {
            return;
        }
        if (pending && pending.el !== e.target && pending.el.isConnected) {
            pending = null;
        }
        pending = { key: keyOf(e.target), value: e.target.value, el: e.target, at: Date.now() };
    }, true);

    // Called at each change of the page as long as some input is kept: if the original field is gone, the field of the same name that
    // replaced it receives the text (even if it appeared before the old one was removed: the check is redone at the next change).
    function restore() {
        if (done) {
            return;
        }
        var live = interactive();
        if (!pending || Date.now() - pending.at > WINDOW_MS) {
            pending = null;
            if (live) {
                finish();
            }
            return;
        }
        if (pending.el.isConnected) {
            // Field kept by the interactive render (or already put back and stable): nothing more to do.
            if (live && !pending.settleUntil) {
                finish();
            }
            return;
        }
        var inputs = document.querySelectorAll('input');
        for (var i = 0; i < inputs.length; i++) {
            var el = inputs[i];
            if (!isText(el) || keyOf(el) !== pending.key) {
                continue;
            }
            // Kept and followed on the new field: a page that is still redrawing (list loaded afterwards) replaces it a second time.
            var p = pending;
            p.el = el;
            if (el.value !== p.value) {
                el.value = p.value;
                el.dispatchEvent(new Event('input', { bubbles: true }));
            }
            if (!document.activeElement || document.activeElement === document.body) {
                el.focus();
            }
            if (el.setSelectionRange) {
                try { el.setSelectionRange(p.value.length, p.value.length); } catch (err) { }
            }
            p.settleUntil = Date.now() + SETTLE_MS;
            if (!timer) {
                timer = setInterval(settle, 100);
            }
            return;
        }
    }

    // The restored field lost its text without the person touching it: it gets it back.
    function settle() {
        if (!pending || !pending.settleUntil || Date.now() > pending.settleUntil) {
            clearInterval(timer);
            timer = 0;
            if (interactive()) {
                finish();
            }
            return;
        }
        var el = pending.el;
        if (el.isConnected && el.value !== pending.value) {
            el.value = pending.value;
            el.dispatchEvent(new Event('input', { bubbles: true }));
        }
    }

    // An action of the person (key, click) after the restoring: what they do next is no longer replayed.
    ['keydown', 'pointerdown'].forEach(function (name) {
        document.addEventListener(name, function (e) {
            if (e.isTrusted && pending && pending.settleUntil) {
                pending.settleUntil = 0;
            }
        }, true);
    });

    observer = new MutationObserver(restore);
    observer.observe(document.body, { childList: true, subtree: true });
})();
