// Input dialogs (form-dialog, detail-dialog action windows: New VM, Migrate, Restore…, or "unsaved-guard"): once something has been
// entered, Escape no longer closes (never a confirmation on top: a single dialog per action); the Cancel buttons / the cross always
// close. The mark is cleared at each opening; a search or a terminal (Docker console) is not an input.
function guardsUnsaved(dialog) {
    return dialog.classList.contains('unsaved-guard')
        || ((dialog.classList.contains('form-dialog') || dialog.classList.contains('detail-dialog'))
            && !dialog.matches('.arming-dialog, .job-detail-dialog, .task-log-dialog'));
}

function isEntry(target) {
    return !!(target && target.matches && target.matches('input:not([type=search]), textarea, select, [contenteditable]')
        && !target.closest('.xterm, .novnc-screen, .vnc-screen'));
}

// Primary button of the footer: the last enabled button that is neither "Cancel" nor secondary.
function primaryButton(dialog) {
    var buttons = Array.prototype.slice.call(dialog.querySelectorAll('.dialog-footer button.btn:not(.dialog-close-action):not(.btn-secondary):not(.btn-outline-secondary)'));
    var enabled = buttons.filter(function (b) { return !b.disabled && b.offsetParent !== null; });
    return enabled.length ? enabled[enabled.length - 1] : null;
}

function focusFirstField(dialog) {
    if (!dialog.open) {
        return;
    }
    var active = document.activeElement;
    if (active && active !== dialog && active !== document.body && dialog.contains(active) && !active.matches('.dialog-close-btn')) {
        return;
    }
    var content = dialog.querySelector('.dialog-content') || dialog;
    // First field designated by the dialog (choice list at the top, which the input search below does not see).
    var preferred = content.querySelector('[data-autofocus] input:not([disabled]), [data-autofocus] button:not([disabled]), [data-autofocus] textarea:not([disabled])');
    if (preferred && preferred.offsetParent !== null) {
        preferred.focus({ preventScroll: true });
        return;
    }
    var box = content.getBoundingClientRect();
    var fields = content.querySelectorAll('input:not([type=hidden]):not([type=checkbox]):not([type=radio]):not([type=search]):not([disabled]):not([readonly]), textarea:not([disabled]):not([readonly])');
    for (var i = 0; i < fields.length; i++) {
        var r = fields[i].getBoundingClientRect();
        // Only an already visible field: a field at the bottom (name to retype) does not scroll the dialog on opening.
        if (fields[i].offsetParent !== null && r.top >= box.top && r.bottom <= box.bottom) {
            fields[i].focus({ preventScroll: true });
            // Proposed value (name of the clone) selected: typing replaces it.
            if (fields[i].value && typeof fields[i].select === 'function' && fields[i].type !== 'number') {
                fields[i].select();
            }
            return;
        }
    }
}

function showEscHint(dialog) {
    var footer = dialog.querySelector('.dialog-footer');
    if (!footer || footer.querySelector('.dialog-esc-hint')) {
        return;
    }
    var hint = document.createElement('span');
    hint.className = 'dialog-esc-hint';
    hint.setAttribute('role', 'status');
    hint.textContent = dialog.dataset.escText || 'Échap encore pour abandonner la saisie';
    footer.insertBefore(hint, footer.firstChild);
}

function hideEscHint(dialog) {
    dialog.querySelectorAll('.dialog-esc-hint').forEach(function (hint) { hint.remove(); });
}

// Elements reachable by keyboard in a dialog, in page order (visible, not disabled).
function tabStops(dialog) {
    return Array.prototype.filter.call(
        dialog.querySelectorAll('a[href], button, input:not([type=hidden]), select, textarea, summary, [tabindex], [contenteditable]'),
        function (el) { return !el.disabled && el.tabIndex >= 0 && !el.closest('[inert], [hidden]') && el.getClientRects().length > 0; });
}

// Tab stays in the modal dialog: from the last element we return to the first (Shift+Tab: the reverse), instead of going out to the page
// behind or the browser. A key already taken (terminal) or coming from a window placed on top is not touched.
function trapTab(dialog, e) {
    if (e.key !== 'Tab' || e.defaultPrevented || e.ctrlKey || e.altKey || e.metaKey) {
        return;
    }
    if (e.target && e.target.closest && e.target.closest('dialog') !== dialog) {
        return;
    }
    var stops = tabStops(dialog);
    if (stops.length === 0) {
        e.preventDefault();
        return;
    }
    var first = stops[0];
    var last = stops[stops.length - 1];
    var at = document.activeElement;
    if (e.shiftKey && (at === first || at === dialog || !dialog.contains(at))) {
        e.preventDefault();
        last.focus();
    } else if (!e.shiftKey && (at === last || !dialog.contains(at))) {
        e.preventDefault();
        first.focus();
    }
}

// Accessible name of a dialog: without aria-label or aria-labelledby, the title of its header (h1 to h4) names it.
var dialogNameCount = 0;
function nameFromTitle(dialog) {
    if (dialog.hasAttribute('aria-label') || dialog.hasAttribute('aria-labelledby')) {
        return;
    }
    var title = dialog.querySelector('.dialog-header h1, .dialog-header h2, .dialog-header h3, .dialog-header h4');
    if (!title) {
        return;
    }
    if (!title.id) {
        dialogNameCount += 1;
        title.id = 'dialog-title-' + dialogNameCount;
    }
    dialog.setAttribute('aria-labelledby', title.id);
}

// A native <dialog>, ready to open or close (the element may have left the page in the meantime).
function nativeDialog(element, method) {
    return element !== null && element !== undefined && typeof element[method] === 'function';
}

window.dialogHelper = {
    // Panel unfolded inside an open window: brought on screen, its first field ready to type in.
    reveal: function (panel) {
        if (!panel || !panel.isConnected) {
            return;
        }
        panel.scrollIntoView({ block: 'nearest' });
        // Only when the form starts with it: never a value further down, which a key typed by mistake would change.
        var field = panel.querySelector('.dialog-content :is(input:not([type=hidden]), button, textarea):not([disabled])');
        if (field && field.matches('input:not([type=checkbox]):not([type=radio]):not([readonly])')) {
            field.focus({ preventScroll: true });
        }
    },
    // Panel closed: what was typed in it no longer holds Escape.
    settle: function (panel) {
        var dialog = panel && panel.closest ? panel.closest('dialog') : null;
        if (dialog) {
            delete dialog.dataset.dirty;
            hideEscHint(dialog);
        }
    },
    showModal: function (dialog) {
        if (!nativeDialog(dialog, 'showModal')) {
            return;
        }
        delete dialog.dataset.dirty;
        if (!dialog.dataset.guarded) {
            dialog.dataset.guarded = '1';
            dialog.addEventListener('keydown', function (e) { trapTab(dialog, e); });
            dialog.addEventListener('input', function (e) {
                if (e.isTrusted && isEntry(e.target)) {
                    dialog.dataset.dirty = '1';
                }
            });
            // Chromium does not let "cancel" be cancelled at the 2nd Escape in a row: the key itself is cancelled as long as the dialog is locked.
            dialog.addEventListener('keydown', function (e) {
                if (e.key === 'Escape' && dialog.dataset.escLock === '1') {
                    e.preventDefault();
                }
            });
            dialog.addEventListener('cancel', function (e) {
                // Dialog that only closes with its button (key shown only once): Escape never closes it.
                if (dialog.dataset.escLock === '1') {
                    e.preventDefault();
                    return;
                }
                if (dialog.dataset.dirty === '1' && guardsUnsaved(dialog)) {
                    // Input in progress: it is said in the dialog, a 2nd Escape within 4 s closes.
                    if (dialog.dataset.escArmed === '1') {
                        delete dialog.dataset.escArmed;
                        return;
                    }
                    e.preventDefault();
                    dialog.dataset.escArmed = '1';
                    showEscHint(dialog);
                    setTimeout(function () { delete dialog.dataset.escArmed; hideEscHint(dialog); }, 4000);
                }
            });
            // Escape that really closes (not the 1st Escape of an input in progress): typed secrets are erased, on the page side as in the field
            // (no Blazor event exists for the native closing: the value stayed in memory until reopening).
            dialog.addEventListener('cancel', function (e) {
                if (!e.defaultPrevented) {
                    dialog.dataset.escClosed = '1';
                }
            });
            dialog.addEventListener('close', function () {
                if (dialog.dataset.escClosed !== '1') {
                    return;
                }
                delete dialog.dataset.escClosed;
                dialog.querySelectorAll('input[type=password], input[data-secret]').forEach(function (field) {
                    if (field.value) {
                        field.value = '';
                        field.dispatchEvent(new Event('input', { bubbles: true }));
                        field.dispatchEvent(new Event('change', { bubbles: true }));
                    }
                });
            });
            // Enter in a field = the primary button of the footer, except a field that handles Enter itself (data-own-enter:
            // tags, search, renaming), a choice list or a text area. The typed value goes first (change), then the click.
            dialog.addEventListener('keydown', function (e) {
                if (e.key !== 'Enter' || e.isComposing || e.shiftKey || e.ctrlKey || e.altKey || e.metaKey || e.defaultPrevented) {
                    return;
                }
                var t = e.target;
                if (!t || !t.matches || !t.matches('input:not([type=search]):not([type=checkbox]):not([type=radio]):not([type=button]):not([type=submit]):not([type=file])')
                    || t.closest('[data-own-enter], [role=combobox], .select-menu')) {
                    return;
                }
                var primary = primaryButton(dialog);
                if (!primary) {
                    return;
                }
                e.preventDefault();
                t.dispatchEvent(new Event('change', { bubbles: true }));
                setTimeout(function () {
                    if (dialog.open && primary.isConnected && !primary.disabled) {
                        primary.click();
                    }
                }, 80);
            });
        }
        nameFromTitle(dialog);
        dialog.showModal();
        hideEscHint(dialog);
        delete dialog.dataset.escArmed;
        // Focus on the first visible field (otherwise it would go to the cross and the input would go nowhere); retried once, the
        // content often loading after the opening. Nothing moves if the person has already moved the focus.
        setTimeout(function () { focusFirstField(dialog); }, 0);
        setTimeout(function () { focusFirstField(dialog); }, 350);
        // Reopened dialog: its content starts again from the top (the <dialog> element otherwise keeps the scroll from last time).
        dialog.querySelectorAll('.dialog-content').forEach(function (content) {
            content.scrollTop = 0;
        });
    },
    close: function (dialog) {
        if (nativeDialog(dialog, 'close')) {
            dialog.close();
        }
    }
};

// Arming of an action: the target of a form is only armed if it is in the form that acts. "open": in the
// open dialog; "page": outside any dialog, none being open; "other": closed dialog, or page behind a dialog.
window.armingHelper = {
    place: function (element) {
        if (!element || !element.isConnected) {
            return 'other';
        }
        var dialog = element.closest('dialog');
        if (dialog) {
            return dialog.open ? 'open' : 'other';
        }
        return document.querySelector('dialog[open]') ? 'other' : 'page';
    }
};

// Validate on click: a submit button stays enabled; if it cannot go, the first field in error of its dialog or form takes focus.
window.formHelper = {
    focusFirstInvalid: function (button) {
        if (!button || !button.isConnected) {
            return;
        }
        var scope = button.closest('dialog') || button.closest('form') || document;
        var field = scope.querySelector('.is-invalid, [aria-invalid="true"]');
        if (field) {
            field.focus();
            field.scrollIntoView({ block: 'center' });
        }
    }
};

window.formHelper.revealError = function (element) {
    if (element && element.isConnected) {
        element.scrollIntoView({ behavior: window.scrollHelper.behavior(), block: 'nearest' });
    }
};

window.scrollHelper = {
    // Smooth scrolling, unless the system asks to reduce animations: the page then jumps straight to the element.
    behavior: function () {
        return window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches ? 'auto' : 'smooth';
    },
    // Brings the element to the top of the screen; an unknown identifier (element not drawn yet) does nothing.
    scrollToElement: function (elementId) {
        document.getElementById(elementId)?.scrollIntoView({ behavior: window.scrollHelper.behavior(), block: 'start' });
    },
    // Brings the element on screen only if it is not there (page under the list on a phone); next to the list, nothing moves.
    reveal: function (elementId) {
        var element = document.getElementById(elementId);
        if (!element) {
            return;
        }
        var r = element.getBoundingClientRect();
        if (r.top > window.innerHeight * 0.66 || r.bottom < 0) {
            element.scrollIntoView({ behavior: window.scrollHelper.behavior(), block: 'start' });
        }
    }
};

// Toast layer (manual popover): at the top of the top layer, hence above an open modal dialog; brought up again (hidden then
// shown again) at each new toast only when a modal dialog is open (otherwise the toasts would replay their animation).
window.toastLayer = {
    sync: function (element, raise) {
        if (!element || !element.showPopover) {
            return;
        }
        try {
            var open = element.matches(':popover-open');
            if (!element.children.length) {
                if (open) {
                    element.hidePopover();
                }
            } else if (!open) {
                element.showPopover();
            } else if (raise && document.querySelector('dialog:modal')) {
                element.hidePopover();
                element.showPopover();
            }
        } catch (e) {
            // Browser without popover: the container stays fixed above the page.
        }
    }
};

window.historyHelper = { back: function () { window.history.back(); } };

// Side panel (SidePanel): on opening it remembers the element that had focus (the clicked tile), cuts the curve tooltips left
// displayed, keeps Tab in the panel (close, pills, link) and, on closing, gives focus back to the tile.
window.sidePanel = {
    opener: null,
    open: function (panel) {
        if (!panel) {
            return;
        }
        var active = document.activeElement;
        if (active && active !== document.body && !panel.contains(active)) {
            window.sidePanel.opener = active;
        }
        document.querySelectorAll('.live-tip').forEach(function (tip) { tip.hidden = true; });
        document.querySelectorAll('.mouse-tip.show').forEach(function (tip) { tip.classList.remove('show'); });
        if (!panel.dataset.trap) {
            panel.dataset.trap = '1';
            panel.addEventListener('keydown', function (e) {
                if (e.key !== 'Tab') {
                    return;
                }
                var items = Array.prototype.filter.call(
                    panel.querySelectorAll('a[href], button, input, select, textarea, [tabindex]'),
                    function (el) { return !el.disabled && el.tabIndex >= 0 && el.offsetParent !== null; });
                if (items.length === 0) {
                    e.preventDefault();
                    return;
                }
                var first = items[0];
                var last = items[items.length - 1];
                var at = document.activeElement;
                if (e.shiftKey && (at === first || at === panel)) {
                    e.preventDefault();
                    last.focus();
                } else if (!e.shiftKey && at === last) {
                    e.preventDefault();
                    first.focus();
                }
            });
        }
        panel.focus();
    },
    close: function () {
        var opener = window.sidePanel.opener;
        window.sidePanel.opener = null;
        if (opener && document.body.contains(opener) && typeof opener.focus === 'function') {
            opener.focus();
        }
    }
};

// Copy to the clipboard. navigator.clipboard only exists in a secure context (HTTPS or localhost):
// served over HTTP on a network address, the application goes through a temporary text area and execCommand.
// origin (optional): the clicked element, to place the text area in its dialog box.
window.clipboardHelper = {
    copy: async function (text, origin) {
        if (window.isSecureContext && navigator.clipboard && navigator.clipboard.writeText) {
            try {
                await navigator.clipboard.writeText(text);
                return true;
            } catch (e) {
                // Permission refused: try the fallback method.
            }
        }
        // In a modal <dialog>, the rest of the page is inert: the text area must be in the open box. Two boxes
        // open on top of each other (log of a task opened from the details of a job): only the top one is active,
        // hence the box of the clicked element when it is known.
        var host = origin && typeof origin.closest === 'function'
            ? origin.closest('dialog[open]') || document.body
            : document.querySelector('dialog[open]') || document.body;
        var previous = document.activeElement;
        var area = document.createElement('textarea');
        area.value = text;
        area.setAttribute('readonly', '');
        area.style.position = 'fixed';
        area.style.top = '0';
        area.style.left = '0';
        area.style.opacity = '0';
        host.appendChild(area);
        area.focus();
        area.select();
        var ok = false;
        try {
            ok = document.execCommand('copy');
        } catch (e) {
            ok = false;
        }
        host.removeChild(area);
        // Focus goes back to the button: the keyboard stays in the dialog box.
        if (previous && previous !== document.body && typeof previous.focus === 'function') {
            previous.focus({ preventScroll: true });
        }
        return ok;
    }
};

// Help: the "link" button of a title (button.doc-anchor, set by DocsService) copies the full address of the section.
// The help HTML is injected as is (MarkupString): a single listener on the document, removed when the Help page closes.
window.docsHelper = {
    _handler: null,
    attach: function (dotnetRef) {
        window.docsHelper.detach();
        window.docsHelper._handler = async function (event) {
            var button = event.target && event.target.closest ? event.target.closest('button.doc-anchor') : null;
            if (!button) {
                return;
            }
            var url = window.location.href.split('#')[0] + '#' + button.getAttribute('data-anchor');
            var ok = await window.clipboardHelper.copy(url, button);
            dotnetRef.invokeMethodAsync('LinkCopied', ok);
        };
        document.addEventListener('click', window.docsHelper._handler);
        window.docsHelper._spy = function () { window.docsHelper.spy(); };
        window.addEventListener('scroll', window.docsHelper._spy, { passive: true });
        window.docsHelper.spy();
    },
    // "On this page": the last section whose title has passed the top of the screen is marked (a.active).
    spy: function () {
        var links = document.querySelectorAll('.help-outline a[data-target]');
        var current = null;
        links.forEach(function (link) {
            var heading = document.getElementById(link.getAttribute('data-target'));
            if (heading && heading.getBoundingClientRect().top <= 140) {
                current = link;
            }
        });
        links.forEach(function (link) {
            link.classList.toggle('active', link === current);
        });
    },
    detach: function () {
        if (window.docsHelper._handler) {
            document.removeEventListener('click', window.docsHelper._handler);
            window.docsHelper._handler = null;
        }
        if (window.docsHelper._spy) {
            window.removeEventListener('scroll', window.docsHelper._spy);
            window.docsHelper._spy = null;
        }
    }
};

// Double click on a button: the 2nd click (detail > 1) is stopped before Blazor, for all buttons of the app;
// otherwise, when sending lasts less than the gap between the two clicks, the handler's guard has already fallen and the action goes again.
// A button that must count each click carries data-repeat.
window.addEventListener('click', function (e) {
    var button = e.detail > 1 && e.target && e.target.closest ? e.target.closest('button') : null;
    if (button && !button.hasAttribute('data-repeat')) {
        e.stopImmediatePropagation();
        e.preventDefault();
    }
}, true);

// Space on a block activated by keyboard (role=button or group, data-own-space): the default action (scrolling the page) is
// stopped, the block's handler acts alone. Only when the block itself has focus: a field or button inside keeps Space.
window.addEventListener('keydown', function (e) {
    if (e.key === ' ' && !e.defaultPrevented && e.target && e.target.matches && e.target.matches('[data-own-space]')) {
        e.preventDefault();
    }
});
