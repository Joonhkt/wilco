// Buttons that must work without a circuit (error page, lost connection): the content security policy refuses handlers written in the
// page, so they carry an attribute and are heard here.
document.addEventListener('click', function (e) {
    var target = e.target instanceof Element ? e.target.closest('[data-page-reload], [data-page-reconnect]') : null;
    if (!target) {
        return;
    }
    if (target.hasAttribute('data-page-reload')) {
        window.location.reload();
    } else if (window.Blazor) {
        window.Blazor.reconnect();
    }
});

// Field whose whole value is selected when it takes the focus: typing replaces it.
document.addEventListener('focusin', function (e) {
    if (e.target instanceof HTMLInputElement && e.target.hasAttribute('data-select-on-focus')) {
        e.target.select();
    }
});

// Lists whose items are dragged by hand: without data, Firefox never starts the drag.
document.addEventListener('dragstart', function (e) {
    if (e.dataTransfer && e.target instanceof Element && e.target.closest('[data-drag-items]')) {
        e.dataTransfer.setData('text/plain', '');
    }
});
