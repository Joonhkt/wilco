// "Edit" of the wall screen: visible on mouse movement, hidden after 3 s without movement (Pages/DashboardWall.razor).
(function () {
    var HIDE_MS = 3000;
    var timer = 0;

    function buttons() {
        return document.querySelectorAll('[data-wall-edit]');
    }

    // At most one pass per frame: the search for buttons across the whole page no longer follows every movement of the
    // mouse, on all pages of the application.
    var framed = false;
    document.addEventListener('mousemove', function () {
        if (framed) {
            return;
        }
        framed = true;
        window.requestAnimationFrame(function () {
            framed = false;
            show();
        });
    }, { passive: true });

    function show() {
        var list = buttons();
        if (list.length === 0) {
            return;
        }
        list.forEach(function (b) { b.classList.add('wall-edit-on'); });
        window.clearTimeout(timer);
        timer = window.setTimeout(function () {
            buttons().forEach(function (b) {
                // Keeps the button as long as the mouse is over it or it has keyboard focus.
                if (!b.matches(':hover') && document.activeElement !== b) {
                    b.classList.remove('wall-edit-on');
                }
            });
        }, HIDE_MS);
    }
})();
