// Page of a stack: if the left list scrolls (taller than the screen), the open stack is brought back into view within the list only.
export function reveal() {
    const side = document.querySelector('.dks-side');
    const row = side?.querySelector('.dks-side-row.active');
    if (!side || !row || side.scrollHeight <= side.clientHeight) {
        return;
    }
    side.scrollTop = row.offsetTop - side.clientHeight / 2 + row.offsetHeight / 2;
}
