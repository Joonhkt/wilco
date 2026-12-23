// Sign-in page (standalone document, without a Blazor circuit): "Show the password" button of the field it designates
// (data-reveal = id of the field). Without JavaScript, the button does nothing and the field stays masked.
(function () {
    document.querySelectorAll('[data-reveal]').forEach(function (button) {
        const input = document.getElementById(button.getAttribute('data-reveal'));
        const icon = button.querySelector('i');
        if (!input) {
            return;
        }

        button.addEventListener('click', function () {
            const show = input.type === 'password';
            input.type = show ? 'text' : 'password';
            if (icon) {
                icon.className = 'bi ' + (show ? 'bi-eye-slash-fill' : 'bi-eye-fill');
            }
            button.setAttribute('aria-pressed', show ? 'true' : 'false');
            // Labels set by the page in the person's language (data-label-*, data-title-*).
            button.setAttribute('aria-label', button.getAttribute(show ? 'data-label-hide' : 'data-label-show') || '');
            button.title = button.getAttribute(show ? 'data-title-hide' : 'data-title-show') || '';
            input.focus();
        });
    });
})();

// "or sign in with a local account": the form expanded, the cursor goes into "Username";
// if the username is already filled (after a refused password), it goes into "Password", empty, ready to retype.
(function () {
    document.querySelectorAll('details.login-local').forEach(function (details) {
        details.addEventListener('toggle', function () {
            if (!details.open) {
                return;
            }
            const user = details.querySelector('#username');
            const password = details.querySelector('#password');
            const field = user && user.value && password ? password : user;
            if (field) {
                field.focus();
            }
        });
    });
})();
