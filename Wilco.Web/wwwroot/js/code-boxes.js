// Entry of a code in separate boxes (CodeBoxes component): one box = one digit. Typing → next box; Backspace on an empty
// box → previous one, which it clears; left / right arrows; pasting a whole code (spaces and dashes ignored); letters ignored.
// Each change goes through an "input" event that Blazor reads (oninput of each box).
(function () {
    function boxes(root) {
        return Array.prototype.slice.call(root.querySelectorAll('input'));
    }

    function setValue(input, value) {
        if (input.value === value) {
            return;
        }
        input.value = value;
        input.dispatchEvent(new Event('input', { bubbles: true }));
    }

    function onInput(e) {
        var input = e.target;
        var all = boxes(e.currentTarget);
        var digits = input.value.replace(/\D/g, '');
        if (digits.length > 1) {
            // Several digits entered at once (keyboard autofill): they are spread out from this box.
            fill(all, all.indexOf(input), digits);
            return;
        }
        if (input.value !== digits) {
            input.value = digits;
        }
        var index = all.indexOf(input);
        if (digits && index < all.length - 1) {
            all[index + 1].focus();
            all[index + 1].select();
        }
    }

    function fill(all, start, digits) {
        var last = start;
        for (var i = 0; i < digits.length && start + i < all.length; i++) {
            setValue(all[start + i], digits.charAt(i));
            last = start + i;
        }
        var target = all[Math.min(last + 1, all.length - 1)];
        target.focus();
        target.select();
    }

    function onKeyDown(e) {
        var all = boxes(e.currentTarget);
        var index = all.indexOf(e.target);
        if (e.key === 'Backspace' && !e.target.value && index > 0) {
            e.preventDefault();
            setValue(all[index - 1], '');
            all[index - 1].focus();
        } else if (e.key === 'ArrowLeft' && index > 0) {
            e.preventDefault();
            all[index - 1].focus();
            all[index - 1].select();
        } else if (e.key === 'ArrowRight' && index < all.length - 1) {
            e.preventDefault();
            all[index + 1].focus();
            all[index + 1].select();
        }
    }

    function onPaste(e) {
        var text = (e.clipboardData || window.clipboardData).getData('text') || '';
        var digits = text.replace(/\D/g, '');
        e.preventDefault();
        if (digits) {
            var all = boxes(e.currentTarget);
            // A whole code fills everything from the first box; a fragment, from the targeted box.
            fill(all, digits.length >= all.length ? 0 : all.indexOf(e.target), digits);
        }
    }

    function onFocus(e) {
        if (e.target.tagName === 'INPUT') {
            e.target.select();
        }
    }

    window.codeBoxes = {
        // Hooks the listeners and focuses the first box (opening of the step).
        init: function (root) {
            if (!root || root._codeBoxes) {
                return;
            }
            root._codeBoxes = true;
            root.addEventListener('input', onInput);
            root.addEventListener('keydown', onKeyDown);
            root.addEventListener('paste', onPaste);
            root.addEventListener('focusin', onFocus);
            var first = boxes(root)[0];
            if (first && !first.disabled) {
                first.focus();
            }
        },
        dispose: function (root) {
            if (!root || !root._codeBoxes) {
                return;
            }
            root._codeBoxes = false;
            root.removeEventListener('input', onInput);
            root.removeEventListener('keydown', onKeyDown);
            root.removeEventListener('paste', onPaste);
            root.removeEventListener('focusin', onFocus);
        }
    };
})();
