// First launch (standalone page, without a Blazor circuit): the slide follows the typed name, "Next" is greyed out as long as the name is
// empty, a chosen file is named at once, and a chosen logo is displayed (refused on the spot if it is neither SVG nor PNG or exceeds 1 MB;
// the server rechecks).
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

    document.querySelectorAll('[data-fl-file]').forEach(function (file) {
        const note = file.closest('.fl-row').querySelector('[data-fl-file-text] > span');
        file.addEventListener('change', function () {
            const chosen = file.files && file.files[0];
            if (!chosen || !note) { return; }
            const refused = file.getAttribute('data-refused');
            if (refused && !(chosen.size > 0 && chosen.size <= parseInt(file.getAttribute('data-max'), 10) && /\.(svg|png)$/i.test(chosen.name))) {
                note.classList.replace('fl-hint', 'fl-error');
                note.setAttribute('role', 'alert');
                note.textContent = refused;
                file.value = '';
                return;
            }
            note.classList.replace('fl-error', 'fl-hint');
            note.removeAttribute('role');
            note.textContent = chosen.name;
            if (file.name !== 'logoFile') { return; }
            const reader = new FileReader();
            reader.onload = function () {
                document.querySelectorAll('[data-fl-logo]').forEach(function (img) { img.src = reader.result; });
            };
            reader.readAsDataURL(chosen);
        });
    });
})();
