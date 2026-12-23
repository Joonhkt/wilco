// TV of a display link (/tv#jeton): the token, read after "#", is never in an address; it goes in the X-Wall-Token header.
// The wall rendered by the interface replaces the previous one at each rereading; link revoked or expired (401): the message, and a slow new
// attempt (an API restarting behind the proxy answers 404 for a moment; a reactivated link comes back without touching the TV).
(function () {
    'use strict';
    // A badly encoded fragment ("%E") gives an empty token: the "invalid link" message, not a white screen.
    const token = (function () {
        try {
            return decodeURIComponent(location.hash.replace(/^#/, ''));
        } catch (e) {
            return '';
        }
    })();
    const wall = document.getElementById('tv-wall');
    const invalid = document.getElementById('tv-invalid');
    // The token stays in the address after "#": a TV that reopens its last page finds it again (the browser never sends it).
    const kept = token;
    const refuse = function () {
        wall.replaceChildren();
        invalid.hidden = false;
    };
    // Wall of several pages: the TV rotates them (only one visible), the current page survives each rereading of the wall.
    let page = 0;
    let rotor = null;
    const show = function () {
        const grids = wall.querySelectorAll('[data-wall-page]');
        if (grids.length < 2) {
            return grids.length;
        }
        page = page % grids.length;
        grids.forEach(function (grid, index) { grid.hidden = index !== page; });
        const label = wall.querySelector('[data-wall-page-label]');
        if (label) {
            label.textContent = String(page + 1);
        }
        return grids.length;
    };
    // Rotation independent of the rereading: the interval is only restarted if the duration of a page changes (or at the first multiple
    // page), otherwise a rereading shorter than the page reset it and page 1 stayed displayed.
    let rotorSeconds = 0;
    const rotate = function (seconds) {
        const pages = show();
        const wanted = pages > 1 ? Math.max(5, seconds) : 0;
        if (wanted === rotorSeconds && (rotor !== null) === (wanted > 0)) {
            return;
        }
        clearInterval(rotor);
        rotor = null;
        rotorSeconds = wanted;
        if (wanted > 0) {
            rotor = setInterval(function () { page += 1; show(); }, wanted * 1000);
        }
    };
    const REFUSED_RETRY = 60;
    const load = async function () {
        let next = 30;
        try {
            const response = await fetch('/tv/view', { headers: { 'X-Wall-Token': kept }, cache: 'no-store', credentials: 'omit' });
            if (response.status === 401 || response.status === 404) {
                refuse();
                next = REFUSED_RETRY;
            } else if (response.ok) {
                invalid.hidden = true;
                wall.innerHTML = await response.text();
                next = parseInt(response.headers.get('X-Wall-Refresh') || '30', 10) || 30;
                rotate(parseInt(response.headers.get('X-Wall-Page-Seconds') || '30', 10) || 30);
            }
        } catch (e) {
            // Network down: the last wall stays displayed, new attempt at the usual pace.
        }
        setTimeout(load, Math.max(5, next) * 1000);
    };
    if (!kept) {
        refuse();
    } else {
        load();
    }
})();
