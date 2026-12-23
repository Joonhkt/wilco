// Live curves (Shared/Components/Charts/LiveSpark.razor). The plot belongs to this
// script: the page sends the whole series once (reset), then at each reading only the new point (push); the script keeps the window,
// redoes the SVG paths here (same computation as LivePlot.Trace) and sets the hover tooltips (time, value, unit) from the text of
// each point, formatted once by the server (language and time zone of the application). Hidden tab: the page no longer redraws anything
// (watchVisibility). A single tooltip for the page, in fixed position; listeners delegated on the document.
(function () {
    var MARGIN = 8;
    var WIDTH = 100;
    var tip = null;
    var current = null;
    // Series kept per curve: end and width of the window (ms), top of the scale, height, points [t, value, tooltip] and [t, value].
    var states = new WeakMap();

    // Like LivePlot.Number ("0.##", InvariantCulture).
    function num(value) {
        var rounded = Math.round(value * 100) / 100;
        return rounded === 0 ? '0' : String(rounded);
    }

    // Like LivePlot.Trace: abscissa according to the time within the window, ordinate according to the top of the scale (1 px margin), a point without
    // a value breaks the line, a lone point becomes a short dash; the area closes at the bottom of the frame.
    function trace(points, end, win, top, height) {
        var start = end - win;
        var scale = top > 0 ? top : 1;
        var line = '';
        var area = '';
        var xs = [];
        var shown = [];
        var segment = [];

        function flush() {
            if (segment.length === 0) {
                return;
            }
            if (segment.length === 1) {
                segment.push([segment[0][0] + 0.5, segment[0][1]]);
            }
            segment.forEach(function (p, i) {
                line += (i === 0 ? (line.length === 0 ? 'M' : ' M') : ' L') + num(p[0]) + ',' + num(p[1]);
            });
            area += (area.length === 0 ? 'M' : ' M') + num(segment[0][0]) + ',' + num(height);
            segment.forEach(function (p) {
                area += ' L' + num(p[0]) + ',' + num(p[1]);
            });
            area += ' L' + num(segment[segment.length - 1][0]) + ',' + num(height) + ' Z';
            segment = [];
        }

        if (!(win > 0) || !(height > 0)) {
            return { line: '', area: '', xs: [], shown: [] };
        }
        points.forEach(function (p) {
            if (p[0] < start || p[0] > end) {
                return;
            }
            var x = (p[0] - start) / win * WIDTH;
            var value = p[1];
            if (value === null || value === undefined || !isFinite(value)) {
                flush();
                return;
            }
            var y = height - 1 - Math.min(1, Math.max(0, value / scale)) * (height - 2);
            segment.push([x, y]);
            xs.push(Math.round(x / WIDTH * 1000) / 10);
            shown.push(p);
        });
        flush();
        return xs.length === 0 ? { line: '', area: '', xs: [], shown: [] } : { line: line, area: area, xs: xs, shown: shown };
    }

    function attr(node, name, value) {
        if (node && node.getAttribute(name) !== value) {
            node.setAttribute(name, value);
        }
    }

    function draw(spark, state) {
        var main = trace(state.a, state.end, state.win, state.top, state.h);
        var second = trace(state.b, state.end, state.win, state.top, state.h);
        attr(spark.querySelector('.live-area'), 'd', main.area);
        attr(spark.querySelector('.live-line:not(.live-second)'), 'd', main.line);
        attr(spark.querySelector('.live-second'), 'd', second.line);
        var wait = spark.querySelector('.live-wait');
        if (wait) {
            wait.style.display = main.area.length > 0 ? 'none' : '';
        }
        state.xs = main.xs;
        state.tips = main.shown.map(function (p) { return p[2] || ''; });
        if (current === spark) {
            hide();
        }
    }

    // Keeps the points of the window and the last one before it (nothing useful is thrown away as long as the window does not move back).
    function prune(points, start) {
        var drop = 0;
        while (drop < points.length - 1 && points[drop + 1][0] < start) {
            drop++;
        }
        return drop > 0 ? points.slice(drop) : points;
    }

    function apply(spark, data, reset) {
        if (!spark || !data) {
            return false;
        }
        var state = states.get(spark);
        if (reset || !state) {
            if (!reset) {
                return false;
            }
            state = { a: [], b: [] };
            states.set(spark, state);
        }
        state.end = data.e;
        state.win = data.w;
        state.top = data.t;
        state.h = data.h;
        state.a = prune(reset ? (data.a || []) : state.a.concat(data.a || []), data.e - data.w);
        state.b = prune(reset ? (data.b || []) : state.b.concat(data.b || []), data.e - data.w);
        if (typeof data.l === 'string') {
            attr(spark, 'aria-label', data.l);
        }
        draw(spark, state);
        return true;
    }

    var watcher = null;

    function onVisibility() {
        if (!watcher) {
            return;
        }
        try {
            watcher.invokeMethodAsync('SetVisible', !document.hidden).catch(function () { });
        } catch (e) {
            // Circuit already closed.
        }
    }

    window.liveSpark = {
        // Whole series: first drawing, or series that is no longer the previous one plus new points.
        reset: function (spark, data) { return apply(spark, data, true); },
        // Only the new points; false if the curve has no series here (or no longer): the page then sends everything again.
        push: function (spark, data) { return apply(spark, data, false); },
        // Tab hidden or shown: tells the page (LiveStore) to stop redrawing, then to resume.
        watchVisibility: function (dotNet) {
            watcher = dotNet;
            document.addEventListener('visibilitychange', onVisibility);
            onVisibility();
        },
        unwatchVisibility: function () {
            document.removeEventListener('visibilitychange', onVisibility);
            watcher = null;
        }
    };

    function bubble() {
        if (!tip) {
            tip = document.createElement('div');
            tip.className = 'live-tip';
            tip.setAttribute('role', 'tooltip');
            tip.hidden = true;
            document.body.appendChild(tip);
        }
        return tip;
    }

    function hide() {
        if (current) {
            var cursor = current.querySelector('.live-spark-cursor');
            if (cursor) {
                cursor.style.display = 'none';
            }
            current = null;
        }
        if (tip) {
            tip.hidden = true;
        }
    }

    function nearest(xs, at) {
        var best = 0;
        var gap = Infinity;
        for (var i = 0; i < xs.length; i++) {
            var d = Math.abs(xs[i] - at);
            if (d < gap) {
                gap = d;
                best = i;
            }
        }
        return best;
    }

    function show(spark, e) {
        var state = states.get(spark);
        if (!state || !state.xs || state.xs.length === 0) {
            hide();
            return;
        }
        if (current && current !== spark) {
            hide();
        }
        current = spark;
        var xs = state.xs;
        var r = spark.getBoundingClientRect();
        if (r.width <= 0) {
            return;
        }
        var i = nearest(xs, (e.clientX - r.left) / r.width * 100);
        var cursor = spark.querySelector('.live-spark-cursor');
        if (cursor) {
            cursor.style.left = xs[i] + '%';
            cursor.style.display = 'block';
        }
        var b = bubble();
        b.textContent = '';
        (state.tips[i] || '').split('~').forEach(function (text, n) {
            var line = document.createElement(n === 0 ? 'small' : 'span');
            line.textContent = text;
            b.appendChild(line);
        });
        b.hidden = false;
        var x = r.left + r.width * xs[i] / 100;
        var w = wilcoScale.width(b);
        var h = wilcoScale.height(b);
        var vw = wilcoScale.viewW();
        var left = Math.min(Math.max(MARGIN, x - w / 2), vw - MARGIN - w);
        var top = r.top - h - 6;
        if (top < MARGIN) {
            top = r.bottom + 6;
        }
        b.style.left = wilcoScale.px(left);
        b.style.top = wilcoScale.px(top);
    }

    document.addEventListener('pointermove', function (e) {
        if (e.pointerType === 'touch') {
            return;
        }
        var spark = e.target.closest && e.target.closest('.live-spark');
        if (spark) {
            show(spark, e);
        } else if (current) {
            hide();
        }
    }, { passive: true });

    document.addEventListener('scroll', hide, { passive: true, capture: true });
})();
