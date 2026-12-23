// Settings page: the editing panel goes above the results on a narrow screen; a click on a card brings it back into view
// if it went off screen (nothing to do on a large screen, where the panel stays stuck next to the results).
export function reveal(id) {
    const element = document.getElementById(id);
    if (!element) {
        return;
    }
    const rect = element.getBoundingClientRect();
    if (rect.top < 0 || rect.top > window.innerHeight * 0.6) {
        // Smooth scrolling, unless the system asks to "reduce motion".
        const reduced = window.matchMedia('(prefers-reduced-motion: reduce)').matches;
        element.scrollIntoView({ behavior: reduced ? 'auto' : 'smooth', block: 'start' });
    }
}
