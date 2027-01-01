// Theme chosen by hand, set before the first paint (loaded in the head, without defer): the page does not switch from light to dark
// before your eyes. Storage blocked: the system theme applies.
try {
    var chosenTheme = localStorage.getItem('theme');
    if (chosenTheme) document.documentElement.setAttribute('data-theme', chosenTheme);
} catch (e) { }
