// Dashboard layout: during a drag, the drop target carries the dash-drop-target class (accent line on its left,
// drawn by proxmox.css). The script only adds and removes this class: the drop itself remains that of WidgetFrame (Blazor).
(function () {
    var target = null;

    function clear() {
        if (target) {
            target.classList.remove('dash-drop-target');
            target = null;
        }
    }

    document.addEventListener('dragover', function (e) {
        var w = e.target && e.target.closest ? e.target.closest('.dash-widget.dash-editing') : null;
        if (w === target) {
            return;
        }
        clear();
        if (w && !w.classList.contains('dash-dragged')) {
            target = w;
            w.classList.add('dash-drop-target');
        }
    });
    document.addEventListener('drop', clear);
    document.addEventListener('dragend', clear);
})();
