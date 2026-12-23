// Keyboard shortcuts: Ctrl+K (Cmd+K on Mac) or F1 open the palette; outside an input field, Space opens it too, "/" opens the
// command palette, "G" then a letter opens a page, "?" the shortcut help.
window.commandPalette = {
    _handler: null,
    _go: 0,
    register: function (dotNetRef) {
        if (this._handler) {
            document.removeEventListener('keydown', this._handler);
        }
        var self = this;
        this._handler = function (e) {
            // In a console (noVNC, terminal), all keys go to the machine: Ctrl+K erases the line there.
            if (self._console(e.target)) {
                return;
            }
            if (((e.ctrlKey || e.metaKey) && (e.key === 'k' || e.key === 'K')) || (e.key === 'F1' && !e.ctrlKey && !e.altKey && !e.metaKey)) {
                e.preventDefault();
                dotNetRef.invokeMethodAsync('OpenFromShortcut');
                return;
            }
            if (e.ctrlKey || e.metaKey || e.altKey || e.defaultPrevented || self._typing(e.target) || document.querySelector('dialog[open]')) {
                return;
            }
            if (e.key === '?') {
                e.preventDefault();
                dotNetRef.invokeMethodAsync('ShowShortcuts');
            } else if (e.key === '/') {
                self._go = 0;
                e.preventDefault();
                dotNetRef.invokeMethodAsync('OpenCommands');
            } else if (e.key === ' ' && !e.shiftKey && !e.repeat && !self._interactive(e.target)) {
                // Space on the page (not on a focused button, link or checkbox): search, like F1.
                self._go = 0;
                e.preventDefault();
                dotNetRef.invokeMethodAsync('OpenFromShortcut');
            } else if (self._go && Date.now() - self._go < 1500 && /^[a-zA-Z]$/.test(e.key)) {
                self._go = 0;
                e.preventDefault();
                dotNetRef.invokeMethodAsync('GoShortcut', e.key.toLowerCase());
            } else if (e.key === 'g' || e.key === 'G') {
                self._go = Date.now();
            } else {
                self._go = 0;
            }
        };
        document.addEventListener('keydown', this._handler);
    },
    _console: function (target) {
        return !!(target && target.closest && target.closest('.novnc-screen, .vnc-screen, .xterm, canvas'));
    },
    // A keystroke in a field, a text area or the console is never a shortcut.
    _typing: function (target) {
        if (!target || !target.tagName) {
            return false;
        }
        var tag = target.tagName.toLowerCase();
        return tag === 'input' || tag === 'textarea' || tag === 'select' || target.isContentEditable || !!target.closest('.novnc-screen, .xterm, canvas');
    },
    // Space keeps its role on what can be checked, opened or clicked: button, link, checkbox, list, interactive element.
    _interactive: function (target) {
        if (!target || !target.closest) {
            return false;
        }
        return this._typing(target) || !!target.closest('button, a[href], summary, label, [role="button"], [role="link"], [role="checkbox"], '
            + '[role="switch"], [role="radio"], [role="tab"], [role="menuitem"], [role="option"], [role="slider"], [contenteditable="true"]');
    },
    unregister: function () {
        if (this._handler) {
            document.removeEventListener('keydown', this._handler);
            this._handler = null;
        }
    },
    // Opening in a single call: field emptied, window opened, focus. Nothing is emptied or selected afterwards: fast typing
    // right after opening is never replaced.
    open: function (dialog, input, value) {
        if (input) {
            input.value = value || '';
        }
        if (dialog && typeof dialog.showModal === 'function' && !dialog.open) {
            // A click outside the window (on the greyed backdrop) closes it, like Escape.
            if (!dialog._outsideClose) {
                dialog._outsideClose = true;
                dialog.addEventListener('mousedown', function (e) {
                    var box = dialog.getBoundingClientRect();
                    if (e.target === dialog && (e.clientX < box.left || e.clientX > box.right || e.clientY < box.top || e.clientY > box.bottom)) {
                        dialog.close();
                    }
                });
            }
            dialog.showModal();
        }
        if (input && document.activeElement !== input) {
            input.focus();
        }
    },
    scrollActive: function (list) {
        if (!list) {
            return;
        }
        var active = list.querySelector('.palette-item.active');
        if (active) {
            active.scrollIntoView({ block: 'nearest' });
        }
    }
};
