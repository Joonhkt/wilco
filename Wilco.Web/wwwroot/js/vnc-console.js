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
        notify(e.detail && e.detail.clean ? 'disconnected' : 'failed', closeReason);
    });
    mine.addEventListener('securityfailure', e => notify('failed', (e.detail && e.detail.reason) || ''));
    mine.addEventListener('credentialsrequired', () => sessions.get(handle) === mine && mine.sendCredentials({ password: password }));
    mine.addEventListener('desktopname', e => notify('name', (e.detail && e.detail.name) || ''));
    return handle;
}

export function disconnect(handle) {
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

// "Type": the clipboard text, read on click (browser permission), given to the VM as keystrokes. Null: reading refused
// or clipboard unavailable (application served over HTTP).
export async function readClipboard() {
    try {
        if (window.isSecureContext && navigator.clipboard && navigator.clipboard.readText) {
            return await navigator.clipboard.readText();
        }
    } catch {
        // Refusal by the user.
    }

    return null;
}

// One keystroke (press then release) per keysym, in batches so as not to saturate the VNC link.
export async function typeKeys(handle, keysyms) {
    for (let i = 0; i < keysyms.length; i++) {
        const rfb = sessions.get(handle);
        if (!rfb) {
            return;
        }

        rfb.sendKey(keysyms[i], null);
        if (i % 20 === 19) {
            await new Promise(resolve => setTimeout(resolve, 10));
        }
    }
}
