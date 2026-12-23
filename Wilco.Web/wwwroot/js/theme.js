// Browser storage blocked (strict private browsing, iframe): the choice is not kept, but nothing throws (an
// exception here would break the theme button, present on every page).
function themeStored() {
    try {
        return localStorage.getItem('theme');
    } catch (e) {
        // Unreadable: the theme set on the page serves as the choice.
        return document.documentElement.getAttribute('data-theme');
    }
}

function themeStore(theme) {
    try {
        if (theme === null) {
            localStorage.removeItem('theme');
        } else {
            localStorage.setItem('theme', theme);
        }
    } catch (e) {
        // Choice kept for this page only.
    }
}

// Light or dark theme. An explicit choice is set on <html> (data-theme) and kept in the browser; "system" erases the choice and
// lets the page follow the system setting.
window.themeManager = (function () {
    var root = document.documentElement;
    var prefersDark = function () { return window.matchMedia('(prefers-color-scheme: dark)').matches; };
    // The theme actually displayed: the kept choice, otherwise the system's.
    var shown = function () { return themeStored() || (prefersDark() ? 'dark' : 'light'); };

    return {
        setTheme: function (theme) {
            var explicit = theme !== 'system';
            themeStore(explicit ? theme : null);
            if (explicit) {
                root.setAttribute('data-theme', theme);
            } else {
                root.removeAttribute('data-theme');
            }
            return theme;
        },
        toggle: function () { return this.setTheme(shown() === 'dark' ? 'light' : 'dark'); },
        getEffectiveTheme: shown,
        isDark: function () { return shown() === 'dark'; }
    };
})();

// Collapsed sidebar (icons only): choice remembered per browser.
// Sidebar: reduced to icons by default on a small screen (less than 900 px high or 1280 px wide); expanded
// by hand, it stays so. One choice per screen size: that of the large screen does not apply to the laptop, and vice versa.
window.sidebarState = {
    key: function() {
        return window.innerHeight < 900 || window.innerWidth < 1280 ? 'sidebar-collapsed-small' : 'sidebar-collapsed';
    },

    isCollapsed: function() {
        // Phone (less than 768 px): the menu is a full-width drawer with its labels, never reduced to icons.
        if (window.innerWidth < 768) return false;
        var small = this.key() === 'sidebar-collapsed-small';
        try {
            var stored = localStorage.getItem(this.key());
            return stored === null ? small : stored === '1';
        } catch { return small; }
    },

    setCollapsed: function(collapsed) {
        try { localStorage.setItem(this.key(), collapsed ? '1' : '0'); } catch { /* stockage indisponible */ }
    }
};

// Escape closes the open menu (transparent backdrop .vm-more-backdrop or .menu-backdrop that catches clicks: "⋯", ▾, Bulk
// actions): like a click outside. No effect when a modal dialog is open (Escape closes that one).
document.addEventListener('keydown', function (e) {
    if (e.key !== 'Escape' || document.querySelector('dialog[open]')) {
        return;
    }
    var backdrops = document.querySelectorAll('.vm-more-backdrop, .menu-backdrop');
    if (backdrops.length === 0) {
        // Menu drawer on phone: its backdrop (.sidebar-overlay) closes it like a click outside.
        var overlay = document.querySelector('.sidebar-overlay');
        if (overlay) overlay.click();
    } else {
        backdrops[backdrops.length - 1].click();
    }
});

// Display preferences per browser (last datacenter of the inventory...).
window.uiPrefs = {
    get: function(key) {
        try { return localStorage.getItem('pref:' + key); } catch { return null; }
    },

    set: function(key, value) {
        try { localStorage.setItem('pref:' + key, value); } catch { /* stockage indisponible */ }
    }
};

// Tabs of a page (DetailTabs, "data-replace" links): a click replaces the address instead of stacking it (like the
// VM page); Previous goes back to the page one came from, the address follows the tab (F5, copied link). Middle click or Ctrl+click: new tab.
document.addEventListener('click', function(e) {
    var link = e.target instanceof Element ? e.target.closest('a[data-replace]') : null;
    if (!link || e.button !== 0 || e.ctrlKey || e.metaKey || e.shiftKey || e.altKey || !window.Blazor || !Blazor.navigateTo) return;
    e.preventDefault();
    e.stopPropagation();
    Blazor.navigateTo(link.getAttribute('href'), { replaceHistoryEntry: true });
}, true);

// Scroll position of the inventory, kept on the click that opens a VM page (before the page changes) and restored by the page's
// "Back" button. The list no longer has a separately scrolling frame: the only scrolling is that of the content area
// (main.content-area), failing that the window's. sessionStorage: specific to the browser tab.
window.inventoryScroll = {
    key: 'inventory-scroll',
    tracked: false,

    scroller: function() {
        return document.querySelector('main.content-area');
    },

    top: function() {
        var area = this.scroller();
        return area ? area.scrollTop : (window.scrollY || 0);
    },

    track: function() {
        if (this.tracked)
            return;
        this.tracked = true;
        var self = this;
        document.addEventListener('click', function(e) {
            if (e.target && e.target.closest && e.target.closest('.inv-list')) {
                var value = JSON.stringify({ page: self.top() });
                try { sessionStorage.setItem(self.key, value); } catch { /* stockage indisponible */ }
            }
        }, true);
    },

    restore: function() {
        var saved = { page: 0 };
        try { saved = JSON.parse(sessionStorage.getItem(this.key) || '{}'); } catch { return; }
        var self = this;
        var tries = 0;
        (function apply() {
            var area = self.scroller();
            if (area)
                area.scrollTop = saved.page || 0;
            else
                window.scrollTo(0, saved.page || 0);
            if (Math.abs(self.top() - (saved.page || 0)) > 2 && tries++ < 20)
                setTimeout(apply, 50);
        })();
    }
};

// Console of a VM in a separate window (inventory), like the Proxmox noVNC console: one window per VM, without tabs or bars;
// the same VM reopens (and brings to the front) its already open window.
window.consoleWindow = {
    open: function(url, name) {
        var width = Math.min(1100, screen.availWidth || 1100);
        var height = Math.min(820, screen.availHeight || 820);
        var win = window.open(url, name, 'popup=yes,toolbar=no,location=no,menubar=no,status=no,resizable=yes,width=' + width + ',height=' + height);
        if (win)
            win.focus();
        return !!win;
    }
};

// Application name changed in Settings (here or in another tab): the tab title takes it at once (MainLayout).
window.appIdentity = {
    rename: function(before, after) {
        if (before && document.title.indexOf(before) >= 0) {
            document.title = document.title.split(before).join(after);
        }
    }
};

// Themes: the theme stylesheet is set by the server in <style id="wilco-theme">; another chosen theme (My account, or
// found again on another device) replaces it without reloading the page, and the cookie keeps it for the following pages.
window.wilcoTheme = {
    current: function() {
        var style = document.getElementById('wilco-theme');
        return style ? style.getAttribute('data-id') : null;
    },

    remember: function(id) {
        try {
            document.cookie = 'wilco.theme=' + encodeURIComponent(id) + '; path=/; max-age=31536000; samesite=lax' +
                (location.protocol === 'https:' ? '; secure' : '');
        } catch { /* cookies refused: the theme applies to this page */ }
    },

    apply: function(id, css) {
        var style = document.getElementById('wilco-theme');
        if (!style) {
            style = document.createElement('style');
            style.id = 'wilco-theme';
            document.head.appendChild(style);
        }
        style.textContent = css;
        style.setAttribute('data-id', id);
        this.remember(id);
        this.icon();
    },

    // Tab icon: the theme logo when it has one (".sidebar-logo{content:url(...)}" rule of its stylesheet), otherwise that
    // of the application; set on load and at each theme change.
    icon: function() {
        var style = document.getElementById('wilco-theme');
        var match = style && /\.sidebar-logo[^{]*\{content:url\("([^"]+)"\)/.exec(style.textContent || '');
        var href = match ? match[1] : '/logo.svg';
        document.querySelectorAll('link[rel~="icon"]').forEach(function(link) {
            if (link.getAttribute('href') !== href) {
                link.setAttribute('href', href);
                link.setAttribute('type', /\.png($|\?)/.test(href) ? 'image/png' : 'image/svg+xml');
            }
        });
    }
};

if (document.readyState === 'loading')
    document.addEventListener('DOMContentLoaded', function() { window.wilcoTheme.icon(); });
else
    window.wilcoTheme.icon();

// Display size: the page is zoomed (--ui-scale on <html>, wilco.scale cookie set here); getBoundingClientRect and the
// mouse coordinates are in screen pixels, whereas a "left: 10px" style is multiplied by the zoom. Menus and tooltips placed
// by script therefore count in screen pixels and go through px() to write it.
window.wilcoScale = {
    current: function() {
        var z = parseFloat(getComputedStyle(document.documentElement).getPropertyValue('--ui-scale'));
        return z > 0 ? z : 1;
    },

    // Screen pixels -> style value to write ("120px" becomes 120 / zoom).
    px: function(screenPx) {
        return (screenPx / this.current()) + 'px';
    },

    // Width and height of an element in screen pixels.
    width: function(el) { return el.getBoundingClientRect().width; },
    height: function(el) { return el.getBoundingClientRect().height; },

    // Visible width of the page in screen pixels (clientWidth of <html> according to the browser, with or without the zoom).
    viewW: function() {
        var w = document.documentElement.clientWidth;
        var scaled = w * this.current();
        return Math.abs(scaled - window.innerWidth) < Math.abs(w - window.innerWidth) ? scaled : w;
    },

    // Chosen size: the factor goes onto <html> right away, the code into the cookie read by the server at the next display.
    apply: function(code, factor) {
        document.documentElement.style.setProperty('--ui-scale', factor);
        document.documentElement.setAttribute('data-scale', code);
        this.remember(code);
    },

    code: function() {
        return document.documentElement.getAttribute('data-scale');
    },

    remember: function(code) {
        try {
            document.cookie = 'wilco.scale=' + encodeURIComponent(code) + '; path=/; max-age=31536000; samesite=lax' +
                (location.protocol === 'https:' ? '; secure' : '');
        } catch { /* cookies refused: the size applies to this page only */ }
    }
};
