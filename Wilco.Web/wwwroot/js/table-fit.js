// Tables that tighten up (Shared/Components/SortableTable): gives the server the width of the list at each change
// (the server then chooses the columns shown, ColumnFit.Layout) and stores the column choice in the browser, per person.
// Nothing goes anywhere else; a browser that refuses storage (private window) keeps the choice for the life of the page.
window.tableFit = (function () {
    var watchers = new WeakMap();

    function observe(element, callback) {
        stop(element);
        if (!element || typeof ResizeObserver === 'undefined') {
            return;
        }
        var frame = 0;
        var last = -1;
        var observer = new ResizeObserver(function () {
            cancelAnimationFrame(frame);
            frame = requestAnimationFrame(function () {
                var width = Math.floor(element.clientWidth);
                if (width !== last) {
                    last = width;
                    callback.invokeMethodAsync('WidthChanged', width);
                }
            });
        });
        observer.observe(element);
        watchers.set(element, observer);
    }

    function stop(element) {
        var observer = element && watchers.get(element);
        if (observer) {
            observer.disconnect();
            watchers.delete(element);
        }
    }

    function load(key) {
        try {
            return window.localStorage.getItem(key);
        } catch (e) {
            return null;
        }
    }

    function save(key, value) {
        try {
            if (value) {
                window.localStorage.setItem(key, value);
            } else {
                window.localStorage.removeItem(key);
            }
        } catch (e) {
            // Storage refused: the choice holds for this page only.
        }
    }

    return { observe: observe, stop: stop, load: load, save: save };
})();
