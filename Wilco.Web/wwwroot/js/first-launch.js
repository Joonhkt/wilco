// First launch (standalone page, without a Blazor circuit): the preview follows the typed name, the chosen logo is displayed at once
// (refused on the spot if it is neither SVG nor PNG or exceeds 1 MB; the server rechecks), "Next" greyed out as long as the name is empty.
(function () {
    const name = document.querySelector('[data-fl-name]');
    const next = document.querySelector('[data-fl-next]');
    const shown = document.querySelectorAll('[data-fl-name-text]');
    const empty = shown.length ? shown[0].textContent : '';
    function syncName() {
        const value = name.value.trim();
        shown.forEach(function (el) { el.textContent = value || empty; });
        if (next) { next.disabled = value.length === 0; }
    }
    if (name) {
        const initial = name.value.trim();
        name.addEventListener('input', syncName);
        if (next) { next.disabled = initial.length === 0; }
    }

    const file = document.querySelector('[data-fl-file]');
    if (file) {
        file.addEventListener('change', function () {
            const chosen = file.files && file.files[0];
            if (!chosen) { return; }
            const nameEl = document.querySelector('[data-fl-logo-name]');
            const hint = document.querySelector('[data-fl-logo-hint]');
            if (nameEl) { nameEl.textContent = chosen.name; }
            const max = parseInt(file.getAttribute('data-max'), 10);
            const ok = chosen.size > 0 && chosen.size <= max && /\.(svg|png)$/i.test(chosen.name);
            if (!ok) {
                if (hint) { hint.textContent = file.getAttribute('data-refused'); hint.className = 'fl-error'; hint.setAttribute('role', 'alert'); }
                file.value = '';
                return;
            }
            const reader = new FileReader();
            reader.onload = function () {
                document.querySelectorAll('[data-fl-logo]').forEach(function (img) { img.src = reader.result; });
            };
            reader.readAsDataURL(chosen);
        });
    }
})();
