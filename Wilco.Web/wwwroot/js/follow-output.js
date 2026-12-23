// Following a live output (like `tail -f`): every `.follow-output` area scrolls to the bottom at each refresh as long as the
// person has not scrolled up to read higher; back at the bottom (within 16 px), following resumes. Called after each render of the
// components that display a live output or log (FollowOutput.StickAsync).
(function () {
    var TOLERANCE = 16;

    function follow(el) {
        if (el._followOutput) {
            return;
        }
        el._followOutput = { stuck: true };
        el.addEventListener('scroll', function () {
            el._followOutput.stuck = el.scrollHeight - el.scrollTop - el.clientHeight <= TOLERANCE;
        }, { passive: true });
    }

    function stick(el) {
        follow(el);
        if (el._followOutput.stuck) {
            el.scrollTop = el.scrollHeight;
        }
    }

    window.followOutput = {
        follow: follow,
        stick: stick,
        stickAll: function () {
            document.querySelectorAll('.follow-output').forEach(stick);
        }
    };
})();
