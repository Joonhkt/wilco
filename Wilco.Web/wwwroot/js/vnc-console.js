// Built-in VNC console (noVNC, served locally from lib/novnc). The stream goes through /console/ws/{session}:
// browser -> interface -> API -> Proxmox, each one authenticated; the VNC password is the vncproxy ticket of the session.
import RFB from '../lib/novnc/core/rfb.js';

// One session per connection: two consoles of the same page (side-by-side windows, new screen mounted before the old one
// is freed) no longer cut each other off. connect returns the marker that each following call gives back.
const sessions = new Map();
let next = 0;

export function connect(target, sessionId, password, dotNet, previous) {
    disconnect(previous);
    const scheme = window.location.protocol === 'https:' ? 'wss' : 'ws';
    const url = `${scheme}://${window.location.host}/console/ws/${sessionId}`;
    // WebSocket opened here (noVNC accepts an already created channel) to read the close reason sent by the API: maximum duration
    // reached, rights removed... Listener set before noVNC hooks its own: the reason is known when "disconnect" arrives.
    const socket = new WebSocket(url, ['binary']);
    let closeReason = '';
    socket.addEventListener('close', e => { closeReason = e.reason || ''; });
    // Session of this call: the close event of a replaced or manually cut session arrives afterwards (noVNC gives it when the
    // socket closes) and must neither erase the next session nor lend it its state (automatic console, VNC / terminal switch).
    const mine = new RFB(target, socket, { credentials: { password: password } });
    const handle = ++next;
    sessions.set(handle, mine);
    mine.scaleViewport = true;
    mine.resizeSession = false;
    mine.focusOnClick = true;
    // Tab or page left, the .NET object is already disposed when noVNC announces the closing: the call fails with nothing to notify,
    // so the error is swallowed (otherwise "exception invoking 'OnConsoleStatus'" in the browser console at each exit).
    const notify = (status, detail) => {
        try {
            dotNet.invokeMethodAsync('OnConsoleStatus', status, detail).catch(() => { });
        } catch {
            // Circuit already closed.
        }
    };
    mine.addEventListener('connect', () => notify('connected', ''));
    mine.addEventListener('disconnect', e => {
        if (sessions.get(handle) !== mine) {
            return;
        }
        sessions.delete(handle);
        leavePaste(handle);
        notify(e.detail && e.detail.clean ? 'disconnected' : 'failed', closeReason);
    });
    mine.addEventListener('securityfailure', e => notify('failed', (e.detail && e.detail.reason) || ''));
    mine.addEventListener('credentialsrequired', () => sessions.get(handle) === mine && mine.sendCredentials({ password: password }));
    mine.addEventListener('desktopname', e => notify('name', (e.detail && e.detail.name) || ''));
    return handle;
}

export function disconnect(handle) {
    leavePaste(handle);
    const current = sessions.get(handle);
    if (current) {
        sessions.delete(handle);
        current.disconnect();
    }
}

export function ctrlAltDel(handle) {
    const rfb = sessions.get(handle);
    if (rfb) {
        rfb.sendCtrlAltDel();
    }
}

// Ctrl+Alt+F1 to F6: the browser keeps these keys, we send them to the VM (switch to a text console of a Linux VM).
export function ctrlAltFn(handle, n) {
    const rfb = sessions.get(handle);
    if (rfb && n >= 1 && n <= 6) {
        const f = 0xffbd + n; // F1 = 0xffbe
        rfb.sendKey(0xffe3, 'ControlLeft', true);
        rfb.sendKey(0xffe9, 'AltLeft', true);
        rfb.sendKey(f, 'F' + n, true);
        rfb.sendKey(f, 'F' + n, false);
        rfb.sendKey(0xffe9, 'AltLeft', false);
        rfb.sendKey(0xffe3, 'ControlLeft', false);
    }
}

// "Capture": the VNC screen as PNG, downloaded under the given name. False: no console connected or empty screen.
export function capture(handle, fileName) {
    const rfb = sessions.get(handle);
    if (!rfb) {
        return false;
    }

    const url = rfb.toDataURL('image/png');
    if (!url || url === 'data:,') {
        return false;
    }

    const link = document.createElement('a');
    link.href = url;
    link.download = fileName;
    document.body.appendChild(link);
    link.click();
    link.remove();
    return true;
}

export function fullscreen(element) {
    if (element && element.requestFullscreen) {
        element.requestFullscreen();
    }
}

export function focus(handle) {
    const rfb = sessions.get(handle);
    if (rfb) {
        rfb.focus();
    }
}

// "Paste": the last copied text, given to the VM as key presses. Read in the click itself (data-console-type), not after the round trip to
// the server: a browser only offers its "Paste" button, or asks for its permission, right after a click.
let reading = null;
let typing = false;
// Ctrl+V still held: its V would repeat into the VM as soon as the keyboard goes back.
let pasteReleased = null;
document.addEventListener('click', e => {
    // Second click of a double click: only useful if the first one is still waiting. While a text is typed, nothing else is read.
    if (!typing && e.target.closest && e.target.closest('[data-console-type]') && (reading || e.detail < 2)) {
        reading = readNow();
    }
}, true);

// More would not fit in one message to the server, and would take minutes to type.
const longest = 4000;

function given(text) {
    return !text ? { state: 'empty' } : text.length > longest ? { state: 'long' } : { state: 'text', text };
}

async function readNow() {
    try {
        return given(await navigator.clipboard.readText());
    } catch {
        // Refused (Escape on the button of the browser too), or no clipboard (application served over HTTP).
        return { state: 'refused' };
    }
}

// Answer of the browser within "wait" ms, "waiting" otherwise: its button is still displayed. A second click closes the first button: what
// counts is the last reading.
export async function readClipboard(wait) {
    reading = reading || readNow();
    const last = async () => {
        for (;;) {
            const mine = reading;
            const answer = await mine;
            if (mine === reading || answer.state !== 'refused') {
                return answer;
            }
        }
    };
    const answer = await Promise.race([last(), new Promise(resolve => setTimeout(() => resolve({ state: 'waiting' }), wait))]);
    if (answer.state !== 'waiting') {
        reading = null;
    }

    return answer;
}

// Ctrl+V needs no permission in any browser: it goes to a hidden field, not to the VM, until the text is there, Escape, a click elsewhere
// or 20 seconds. The keyboard then goes back to the screen, except after a click elsewhere.
let leavePaste = () => { };

export function waitPaste(handle) {
    return new Promise(resolve => {
        const field = document.createElement('textarea');
        field.className = 'visually-hidden';
        const end = (answer, back) => {
            clearTimeout(timer);
            leavePaste = () => { };
            document.removeEventListener('pointerdown', leave, true);
            field.remove();
            if (back) {
                focus(handle);
            }

            resolve(answer);
        };
        const leave = () => end({ state: 'left' }, false);
        // Screen closed meanwhile: the keyboard is not taken from what replaces it.
        leavePaste = closed => closed === handle && leave();
        const timer = setTimeout(() => end({ state: 'left' }, document.activeElement === field), 20000);
        field.addEventListener('paste', e => {
            e.preventDefault();
            // A text: the keyboard goes back once it is typed, a Ctrl+V still held does not add to it.
            const answer = given(e.clipboardData.getData('text/plain'));
            pasteReleased = new Promise(resolve => {
                const up = key => {
                    if (!key || key.key.toLowerCase() === 'v') {
                        document.removeEventListener('keyup', up, true);
                        resolve();
                    }
                };
                document.addEventListener('keyup', up, true);
                setTimeout(up, 1500);
            });
            end(answer, answer.state !== 'text');
        });
        field.addEventListener('keydown', e => {
            if (e.key === 'Escape') {
                e.preventDefault();
                e.stopPropagation();
                end({ state: 'left' }, true);
            }
        });
        document.addEventListener('pointerdown', leave, true);
        (document.fullscreenElement || document.querySelector('dialog[open]') || document.body).appendChild(field);
        field.focus();
    });
}

const shiftKey = { keysym: 0xffe1, code: 'ShiftLeft' };
const altGrKey = { keysym: 0xfe03, code: 'AltRight' };

// Presses each key with its Shift or AltGr, released right away: nothing waits between the two, a session cut on the way leaves none held
// (QEMU also releases every key of a client that leaves). False: the session was cut before the end.
export async function typeKeys(handle, keys) {
    // The keyboard of the person is let go meanwhile: a key still held (Ctrl) is released in the VM, and nothing typed mixes with the text.
    if (typing) {
        return false;
    }

    const keyboard = sessions.get(handle)?._keyboard;
    typing = true;
    keyboard?.ungrab();
    try {
        const done = await pressAll(handle, keys);
        await pasteReleased;
        return done;
    } finally {
        pasteReleased = null;
        typing = false;
        if (sessions.has(handle)) {
            keyboard?.grab();
            // The person may have gone to write in another field: the rest of it must not go to the VM.
            const active = document.activeElement;
            if (!active || active === document.body || active.matches('canvas, [data-console-type]')) {
                focus(handle);
            }
        }
    }
}

async function pressAll(handle, keys) {
    let events = 0;
    for (const [i, key] of keys.entries()) {
        const rfb = sessions.get(handle);
        if (!rfb) {
            return false;
        }

        if (i === 0 && key.code && rfb._remoteCapsLock) {
            // Caps Lock on in the VM: every letter would be inverted. noVNC does the same before a key of the person.
            rfb.sendKey(0xffe5, 'CapsLock');
            rfb._remoteCapsLock = null;
            events += 2;
        }

        const held = [key.shift && shiftKey, key.altGr && altGrKey].filter(Boolean);
        try {
            held.forEach(k => rfb.sendKey(k.keysym, k.code, true));
            rfb.sendKey(key.keysym, key.code, true);
        } finally {
            rfb.sendKey(key.release, key.code, false);
            held.reverse().forEach(k => rfb.sendKey(k.keysym, k.code, false));
        }

        // QEMU plays one event every 10 ms and drops, without a word, those that no longer fit in its queue (about 340).
        events += 2 + 2 * held.length;
        if (events >= 40) {
            const pause = key.code ? events * 10 : 10;
            events = 0;
            await new Promise(resolve => setTimeout(resolve, pause));
        }
    }

    return sessions.has(handle);
}
