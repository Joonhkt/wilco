// Live logs and Docker terminal (xterm.js served locally from lib/xterm). The stream goes through /docker/ws/{session}:
// browser -> interface -> API -> SSH, each one authenticated. To the API: "i" + keystrokes, "r" + "columns x rows".
// Logs: the received text is kept (the last lines) for search (line filter), pause, download and
// "Explain".
let loading = null;

// Lines kept from a log: as many as the terminal history.
const maxLines = 5000;
// ANSI color sequences, removed from the kept text (search, downloaded file, explanation).
const ansi = /\x1b\[[0-9;?]*[A-Za-z]/g;

function load() {
    if (window.Terminal && window.FitAddon) {
        return Promise.resolve();
    }
    if (loading) {
        return loading;
    }
    const script = src => new Promise((resolve, reject) => {
        const tag = document.createElement('script');
        tag.src = src;
        tag.onload = resolve;
        tag.onerror = reject;
        document.head.appendChild(tag);
    });
    const css = document.createElement('link');
    css.rel = 'stylesheet';
    css.href = 'lib/xterm/xterm.css';
    document.head.appendChild(css);
    loading = script('lib/xterm/xterm.js').then(() => script('lib/xterm/addon-fit.js'));
    return loading;
}

const sessions = new Map();
// Opening in progress per element: a round number, the most recent wins.
const opening = new WeakMap();

// Theme colors (theme.css variables): background and text of code blocks.
function theme() {
    const style = getComputedStyle(document.documentElement);
    const background = style.getPropertyValue('--code-bg').trim() || '#1e293b';
    const foreground = style.getPropertyValue('--code-text').trim() || '#e2e8f0';
    return { background, foreground, cursor: foreground };
}

// Line that passes the search filter (case ignored; empty filter: all).
function matches(session, line) {
    return !session.filter || line.replace(ansi, '').toLowerCase().includes(session.filter);
}

// Text received from a log: split into kept lines, written to the screen unless paused or unless it does not pass the filter.
function receive(session, text) {
    const parts = (session.partial + text).split('\n');
    session.partial = parts.pop();
    for (const line of parts) {
        session.lines.push(line);
        if (session.lines.length > maxLines) {
            session.lines.shift();
        }
        if (!session.paused && matches(session, line)) {
            session.term.write(line + '\n');
        }
    }
}

// Rewrites the screen from the kept lines (filter changed, resumption after a pause).
function redraw(session) {
    session.term.reset();
    let shown = 0;
    for (const line of session.lines) {
        if (matches(session, line)) {
            session.term.write(line + '\n');
            shown++;
        }
    }
    // Search without result: say so, rather than an empty screen.
    if (shown === 0 && session.filter) {
        session.term.write(`\x1b[2m${session.none || 'Aucune ligne'}\x1b[0m\n`);
    }
}

// Loads xterm.js in advance: the automatic console calls it before opening the Proxmox session, which only waits for the connection a few
// seconds (termproxy); without it, the first terminal of the page lost that time loading the scripts.
export function preload() {
    return load();
}

// Terminal ready: text written once, from the first display of the shell, as keystrokes, without Enter. Refused if it has a
// control character (\r, \n, escape…): nothing can run it in the person's place.
function typable(text) {
    return typeof text === 'string' && text.length > 0 && text.length <= 300 && !/[\u0000-\u001f\u007f-\u009f]/.test(text);
}

// "path": relay of the interface (docker/ws by default; node-shell/ws for the shell of a node); "prefill": command to type
// without Enter (terminal ready), or nothing.
export async function open(element, sessionId, interactive, dotNet, path, prefill) {
    if (!element) {
        return false;
    }
    // Two openings of the same element while xterm is loading: only the last one opens, the other would never have been
    // closed (socket and observer lost).
    const turn = (opening.get(element) || 0) + 1;
    opening.set(element, turn);
    await load();
    if (opening.get(element) !== turn) {
        return false;
    }
    // Page or dialog left during the loading: no terminal without a screen.
    if (!element.isConnected) {
        return false;
    }
    close(element);
    const term = new window.Terminal({
        convertEol: !interactive,
        cursorBlink: interactive,
        disableStdin: !interactive,
        fontFamily: 'ui-monospace, SFMono-Regular, Menlo, Consolas, monospace',
        fontSize: 13,
        scrollback: maxLines,
        theme: theme()
    });
    const fit = new window.FitAddon.FitAddon();
    term.loadAddon(fit);
    term.open(element);
    fit.fit();

    const scheme = window.location.protocol === 'https:' ? 'wss' : 'ws';
    const socket = new WebSocket(`${scheme}://${window.location.host}/${path || 'docker/ws'}/${sessionId}`);
    socket.binaryType = 'arraybuffer';
    const session = { term, socket, observer: null, interactive, lines: [], partial: '', paused: false, filter: '', decoder: new TextDecoder() };
    const size = () => socket.readyState === WebSocket.OPEN && interactive && socket.send(`r${term.cols}x${term.rows}`);
    // Page or dialog left: the .NET object is already disposed when the stream closes; the failing call is swallowed (otherwise "exception
    // invoking 'OnTerminalStatus'" in the browser console at each exit).
    const notify = (status, detail) => {
        try {
            dotNet.invokeMethodAsync('OnTerminalStatus', status, detail).catch(() => { });
        } catch {
            // Circuit already closed.
        }
    };
    // Held input: sent at the first output of the shell, or after 2 s if the shell writes nothing before the first keystroke
    // (empty prompt): otherwise what is typed would stay held without ever being sent.
    const releaseTypedAhead = () => {
        if (!interactive || session.shellSeen) {
            return;
        }
        session.shellSeen = true;
        clearTimeout(session.typedAheadTimer);
        if (session.typedAhead && socket.readyState === WebSocket.OPEN) {
            socket.send(`i${session.typedAhead}`);
        }
        session.typedAhead = '';
    };
    socket.addEventListener('open', () => {
        if (interactive) {
            session.typedAheadTimer = setTimeout(releaseTypedAhead, 2000);
        }
        size();
        if (interactive) {
            term.focus();
        }
        notify('connected', '');
    });
    socket.addEventListener('message', e => {
        // Shell of a node: the API only relays after a recognized shell prompt; the first display says "ready".
        if (path && !session.ready) {
            session.ready = true;
            notify('ready', '');
            if (interactive && typable(prefill) && socket.readyState === WebSocket.OPEN) {
                socket.send(`i${prefill}`);
            }
        }
        // What is typed before the first output of the shell (the prompt) is held, then sent in one block: otherwise the terminal
        // echoes it a first time, and the shell displays it again a second time at the prompt (doubled input).
        releaseTypedAhead();
        if (interactive) {
            term.write(typeof e.data === 'string' ? e.data : new Uint8Array(e.data));
        } else {
            receive(session, typeof e.data === 'string' ? e.data : session.decoder.decode(new Uint8Array(e.data), { stream: true }));
        }
    });
    socket.addEventListener('close', e => !session.silent && notify('closed', e.reason || ''));
    if (interactive) {
        term.onData(data => {
            if (!session.shellSeen) {
                session.typedAhead = (session.typedAhead || '') + data;
            } else if (socket.readyState === WebSocket.OPEN) {
                socket.send(`i${data}`);
            }
        });
    }
    session.observer = new ResizeObserver(() => {
        fit.fit();
        size();
    });
    session.observer.observe(element);
    sessions.set(element, session);
    return true;
}

// Search in the logs: only the lines that contain the text stay on screen (the following ones too); "none": the text
// of a search without result, in the person's language.
export function search(element, text, none) {
    const session = sessions.get(element);
    if (!session || session.interactive) {
        return;
    }
    session.filter = (text || '').trim().toLowerCase();
    session.none = none;
    redraw(session);
}

// Pause: the received lines are kept without being written; on resumption, the screen is rewritten.
export function pause(element, paused) {
    const session = sessions.get(element);
    if (!session || session.interactive) {
        return;
    }
    session.paused = paused;
    if (!paused) {
        redraw(session);
    }
}

// Kept lines, without colors (download, "Explain"); only the last ones if "last" is given; "filtered": those of the
// search only (the download follows the displayed filter).
export function text(element, last, filtered) {
    const session = sessions.get(element);
    if (!session) {
        return '';
    }
    if (session.interactive) {
        // Interactive shell: nothing is kept line by line, the text is read back from the terminal buffer (scrollback included).
        // Normal screen first (complete history); a pager (less, journalctl) runs in the alternate screen, without scrollback: its current
        // screen is appended, otherwise the recording loses it.
        const buffers = session.term.buffer;
        const rows = [];
        for (const buffer of buffers.active === buffers.normal ? [buffers.normal] : [buffers.normal, buffers.active]) {
            for (let i = 0; i < buffer.length; i++) {
                rows.push(buffer.getLine(i)?.translateToString(true) ?? '');
            }
        }
        while (rows.length > 0 && rows[rows.length - 1] === '') {
            rows.pop();
        }
        return (last ? rows.slice(-last) : rows).join('\n');
    }
    const kept = filtered ? session.lines.filter(l => matches(session, l)) : session.lines;
    const lines = last ? kept.slice(-last) : kept;
    return lines.map(l => l.replace(ansi, '').replace(/\r$/, '')).join('\n');
}

// Downloads into a text file the displayed lines (those of the search, if there is one).
export function download(element, fileName) {
    const blob = new Blob([text(element, 0, true) + '\n'], { type: 'text/plain;charset=utf-8' });
    const link = document.createElement('a');
    link.href = URL.createObjectURL(blob);
    link.download = fileName;
    document.body.appendChild(link);
    link.click();
    link.remove();
    setTimeout(() => URL.revokeObjectURL(link.href), 1000);
}

// A terminal whose component has left the page: its element is no longer in the document, and .NET can only give null for it. Its
// session is found again here, otherwise the shell would stay open, out of sight, until its maximum duration.
function closeDetached() {
    for (const [element, session] of [...sessions]) {
        if (!element.isConnected) {
            end(element, session, true);
        }
    }
}

// "silent": the closing does not come back to the .NET object (automatic console: the replaced session must not speak for the next one).
export function close(element, silent) {
    closeDetached();
    if (!element) {
        return;
    }
    // Closed while xterm is loading: the pending opening (open) sees its round outdated and gives up, without opening a session.
    opening.set(element, (opening.get(element) || 0) + 1);
    const session = sessions.get(element);
    if (session) {
        end(element, session, silent);
    }
}

function end(element, session, silent) {
    sessions.delete(element);
    session.closed = true;
    session.silent = !!silent;
    session.observer?.disconnect();
    try {
        session.socket.close();
    } catch {
        // Already closed.
    }
    session.term.dispose();
}

// Full screen (shell of a node): the given block takes the screen; Escape or a second click leaves it. The terminal readjusts (ResizeObserver).
export function fullscreen(element) {
    if (document.fullscreenElement) {
        document.exitFullscreen();
        return;
    }
    element?.requestFullscreen?.();
    sessions.get(element)?.term.focus();
}

// "Paste the command": text typed as keystrokes, never followed by Enter; false if the terminal is not open or if the text has
// a control character (nothing can run it in the person's place).
export function type(element, text) {
    const session = sessions.get(element);
    if (!session || !session.interactive || !typable(text) || session.socket.readyState !== WebSocket.OPEN) {
        return false;
    }
    session.socket.send(`i${text}`);
    session.term.focus();
    return true;
}

// Gives focus to the terminal (after a click on a button).
export function focus(element) {
    sessions.get(element)?.term.focus();
}
