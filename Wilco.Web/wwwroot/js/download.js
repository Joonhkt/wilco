"use strict";

// Download of content produced server-side (CSV export read through the authenticated API).
// One file per action: the same content requested again within a second and a half (double click on a download button) is not
// saved a second time. Applies to all buttons (CSV, .rdp, certificate, theme, audit).
let lastDownload = null;
window.downloadFileFromBytes = function (fileName, contentType, base64) {
    if (lastDownload !== null && lastDownload.base64 === base64 && lastDownload.contentType === contentType) {
        return;
    }
    const mine = { base64: base64, contentType: contentType };
    lastDownload = mine;
    setTimeout(() => {
        if (lastDownload === mine) {
            lastDownload = null;
        }
    }, 1500);
    const bytes = Uint8Array.from(atob(base64), c => c.charCodeAt(0));
    const url = URL.createObjectURL(new Blob([bytes], { type: contentType }));
    const link = document.createElement('a');
    link.href = url;
    link.download = fileName;
    link.rel = 'noopener';
    link.click();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
};

// Opens an address in a new tab (Guacamole session of the Lab), without a link to this page (opener cut).
// False if the browser blocked it (popup blocker): the page then displays a link to click.
window.openInNewTab = function (url) {
    // Web address only: nothing else (javascript:, data:…) is opened, even if the API returned it one day.
    let parsed = null;
    try {
        parsed = new URL(url, window.location.href);
    } catch (e) {
        parsed = null;
    }
    if (!parsed || (parsed.protocol !== 'https:' && parsed.protocol !== 'http:')) {
        return false;
    }
    const tab = window.open(parsed.href, '_blank');
    if (!tab) {
        return false;
    }
    try {
        tab.opener = null;
    } catch (e) {
        // Tab already gone to another origin: nothing to cut.
    }
    return true;
};

// Files of a backup: download relayed by the interface, left to the browser: it writes it to disk
// as it comes and shows the progress itself, instead of keeping the whole file in the tab's memory (folder of several GB:
// tab crashed at the end). False if the link could not be followed.
window.downloadNative = function (url, fileName) {
    const link = document.createElement('a');
    link.href = url;
    link.download = fileName || '';
    link.rel = 'noopener';
    link.hidden = true;
    document.body.appendChild(link);
    link.click();
    link.remove();
    return true;
};
