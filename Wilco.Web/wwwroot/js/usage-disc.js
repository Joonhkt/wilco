// Disc of the readings of a CPU or RAM tile (Shared/Components/Charts/UsageTile.razor). Without it, every second, the page
// would send again the area and, for each of the 60 readings, its hover strip, its point and its label (positions and ages changed). Like
// js/live-spark.js: the page sends the disc readings once (reset), then only the new ones (push); the script keeps the last ones
// (capacity of the "Measures in the disc" setting), redoes the area and the hover zones (same computation as UsageTileMath: Spread, AreaPath,
// HitBands, LabelSize, LabelOrigin, ClampInDisc) and the age of each reading. The elements created take the CSS scope attribute
// (b-…) of their container: the rules of UsageTile.razor.css (pure CSS hover) apply to them.
(function () {
    var SVG = 'http://www.w3.org/2000/svg';
    var states = new WeakMap();

    // Like UsageTileMath.N ("0.#", decimal point).
    function n(value) {
        var rounded = Math.round(value * 10) / 10;
        return rounded === 0 ? '0' : String(rounded);
    }

    function clamp(value, low, high) {
        return Math.min(Math.max(value, low), high);
    }

    function spread(values, left, width, top, bottom) {
        var count = values.length;
        return values.map(function (v, i) {
            return [count === 1 ? left + width / 2 : left + i * width / (count - 1), bottom - (bottom - top) * clamp(v, 0, 1)];
        });
    }

    // Catmull-Rom to Bézier, without the initial "M".
    function curveTail(pts) {
        var d = '';
        for (var i = 0; i < pts.length - 1; i++) {
            var p0 = i > 0 ? pts[i - 1] : pts[i];
            var p1 = pts[i];
            var p2 = pts[i + 1];
            var p3 = i + 2 < pts.length ? pts[i + 2] : p2;
            d += ' C' + n(p1[0] + (p2[0] - p0[0]) / 6) + ',' + n(p1[1] + (p2[1] - p0[1]) / 6) + ' ' + n(p2[0] - (p3[0] - p1[0]) / 6) + ','
                + n(p2[1] - (p3[1] - p1[1]) / 6) + ' ' + n(p2[0]) + ',' + n(p2[1]);
        }
        return d;
    }

    function areaPath(pts, left, right, bottom) {
        if (pts.length === 0) {
            return '';
        }
        var last = pts[pts.length - 1];
        return 'M' + n(left) + ',' + n(pts[0][1]) + ' L' + n(pts[0][0]) + ',' + n(pts[0][1]) + curveTail(pts) + ' L' + n(right) + ',' + n(last[1])
            + ' L' + n(right) + ',' + n(bottom) + ' L' + n(left) + ',' + n(bottom) + ' Z';
    }

    function clampInDisc(x, y, cx, radius) {
        var dx = x - cx;
        var dy = y - cx;
        var dist = Math.sqrt(dx * dx + dy * dy);
        return dist <= radius || dist === 0 ? [x, y] : [cx + dx * radius / dist, cx + dy * radius / dist];
    }

    function el(name, attrs, scope) {
        var node = document.createElementNS(SVG, name);
        Object.keys(attrs).forEach(function (key) {
            if (attrs[key] !== null && attrs[key] !== undefined) {
                node.setAttribute(key, attrs[key]);
            }
        });
        if (scope) {
            node.setAttribute(scope, '');
        }
        return node;
    }

    function scopeOf(node) {
        for (var i = 0; i < node.attributes.length; i++) {
            if (node.attributes[i].name.indexOf('b-') === 0) {
                return node.attributes[i].name;
            }
        }
        return null;
    }

    function draw(area, hits, state) {
        var g = state.g;
        var points = state.points;
        var pts = spread(points.map(function (p) { return p[1]; }), g.cx - g.r * 0.8, g.r * 1.6, g.top, g.base);
        if (area) {
            var d = areaPath(pts, g.cx - g.r, g.cx + g.r, g.base);
            if (d.length > 0) {
                area.setAttribute('d', d);
            } else {
                area.removeAttribute('d');
            }
        }
        var scope = scopeOf(hits);
        var frag = document.createDocumentFragment();
        if (g.dot && pts.length > 0) {
            var lastDot = clampInDisc(pts[pts.length - 1][0], pts[pts.length - 1][1], g.cx, g.r - 6.5);
            frag.appendChild(el('circle', { 'class': 'ut-pt' + (g.dotHover ? ' ut-pt-hover' : ''), cx: n(lastDot[0]), cy: n(lastDot[1]), r: '5' }, scope));
        }
        // One strip per reading, but ONE single label, filled on hover (fill); and not 60 labels redone every second.
        pts.forEach(function (p, i) {
            var left = i === 0 ? g.cx - g.r : (pts[i - 1][0] + p[0]) / 2;
            var right = i === pts.length - 1 ? g.cx + g.r : (p[0] + pts[i + 1][0]) / 2;
            frag.appendChild(el('rect', { 'class': 'ut-band', 'data-no-tip': '', 'data-i': String(i), x: n(left), y: n(g.cx - g.r), width: n(right - left),
                height: n(g.r * 2), 'clip-path': 'url(#' + g.clip + ')' }, scope));
        });
        state.pts = pts;
        state.scope = scope;
        state.tip = el('g', { 'class': 'ut-hit ut-tip' }, scope);
        frag.appendChild(state.tip);
        hits.replaceChildren(frag);
        if (state.hover !== null && state.hover !== undefined) {
            fill(state, state.hover);
        }
    }

    // The label of reading i (value, age) and its point, in the single .ut-tip group; i outside the readings: nothing lit.
    function fill(state, i) {
        var tip = state.tip;
        var pts = state.pts || [];
        if (!tip) {
            return;
        }
        if (i === null || i < 0 || i >= pts.length) {
            tip.setAttribute('class', 'ut-hit ut-tip');
            tip.replaceChildren();
            return;
        }
        var g = state.g;
        var points = state.points;
        var scope = state.scope;
        var latest = points.length > 0 ? points[points.length - 1][0] : 0;
        var dot = clampInDisc(pts[i][0], pts[i][1], g.cx, g.r - 6.5);
        var value = points[i][2] || '';
        var age = Math.max(0, Math.round((latest - points[i][0]) / 1000));
        var ageText = age === 0 ? g.now : g.ago.replace('{0}', String(age));
        var w = Math.max(value.length * 6.6, ageText.length * 5.8) + 12;
        var h = 28;
        var above = dot[1] > g.cx;
        var lx = clamp(dot[0] - w / 2, 2, Math.max(2, g.size - 2 - w));
        var ly = clamp(above ? dot[1] - 8 - h : dot[1] + 8, 2, Math.max(2, g.size - 2 - h));
        var lab = el('g', { 'class': 'ut-lab', style: 'transform-origin: ' + n(lx + w / 2) + 'px ' + n(above ? ly + h : ly) + 'px' }, scope);
        lab.appendChild(el('rect', { x: n(lx), y: n(ly), width: n(w), height: n(h), rx: '5' }, scope));
        var v = el('text', { 'class': 'ut-lab-v', x: n(lx + w / 2), y: n(ly + 12), 'text-anchor': 'middle', 'dominant-baseline': 'central' }, scope);
        v.textContent = value;
        var a = el('text', { 'class': 'ut-lab-a', x: n(lx + w / 2), y: n(ly + 23), 'text-anchor': 'middle', 'dominant-baseline': 'central' }, scope);
        a.textContent = ageText;
        lab.appendChild(v);
        lab.appendChild(a);
        tip.setAttribute('class', 'ut-hit ut-tip on c-' + (points[i][3] || 'ok'));
        tip.replaceChildren(el('circle', { 'class': 'ut-pt ut-hpt', cx: n(dot[0]), cy: n(dot[1]), r: '5' }, scope), lab);
    }

    function bandIndex(node) {
        var i = node && node.getAttribute ? node.getAttribute('data-i') : null;
        return i === null ? null : parseInt(i, 10);
    }

    // Listeners set once per disc: the hovered strip fills the label, leaving the strips turns it off.
    function listen(hits, state) {
        if (state.listening) {
            return;
        }
        state.listening = true;
        hits.addEventListener('pointerover', function (e) {
            var s = states.get(hits);
            var i = bandIndex(e.target);
            if (s && i !== null) {
                s.hover = i;
                fill(s, i);
            }
        });
        hits.addEventListener('pointerout', function (e) {
            var s = states.get(hits);
            if (s && bandIndex(e.relatedTarget) === null) {
                s.hover = null;
                fill(s, null);
            }
        });
    }

    function apply(area, hits, data, reset) {
        if (!hits || !data || !data.g) {
            return false;
        }
        var state = states.get(hits);
        if (!reset && !state) {
            return false;
        }
        if (reset) {
            state = { points: [], hover: state ? state.hover : null, listening: state ? state.listening : false };
            states.set(hits, state);
        }
        listen(hits, state);
        state.g = data.g;
        var points = reset ? (data.p || []) : state.points.concat(data.p || []);
        var cap = Math.max(1, data.g.cap || 1);
        state.points = points.length > cap ? points.slice(points.length - cap) : points;
        draw(area, hits, state);
        return true;
    }

    window.usageDisc = {
        // All the readings of the disc: first drawing, or settings changed.
        reset: function (area, hits, data) { return apply(area, hits, data, true); },
        // Only the new readings; false if the disc has no readings here (or no longer): the page then sends everything again.
        push: function (area, hits, data) { return apply(area, hits, data, false); }
    };
})();
