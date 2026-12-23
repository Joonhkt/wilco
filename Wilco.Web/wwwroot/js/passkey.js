"use strict";

// Passkeys (WebAuthn) without a library: the server sends options as JSON (challenge and identifiers in base64url) and waits for the
// browser response as JSON (same fields, base64url). Always returns a JSON text { ok, response } or { ok:false, cancelled, error }.
// Simulated passkey (demo): the options carry "simule", the response returns the challenge as is, no key is asked for.
window.passkeyHelper = (function () {
    const b64uToBytes = function (text) {
        const pad = "=".repeat((4 - (text.length % 4)) % 4);
        const raw = atob((text + pad).replace(/-/g, "+").replace(/_/g, "/"));
        return Uint8Array.from(raw, c => c.charCodeAt(0));
    };
    const bytesToB64u = function (buffer) {
        const bytes = new Uint8Array(buffer);
        let raw = "";
        for (const b of bytes) raw += String.fromCharCode(b);
        return btoa(raw).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");
    };
    const descriptors = list => (list || []).map(d => ({ ...d, id: b64uToBytes(d.id) }));

    const outcome = function (error) {
        const cancelled = error && (error.name === "NotAllowedError" || error.name === "AbortError");
        return JSON.stringify({ ok: false, cancelled: !!cancelled, error: error && error.name ? error.name : "Error" });
    };

    const run = async function (optionsText, create) {
        try {
            const options = JSON.parse(optionsText);
            if (options.simule) {
                const first = (options.allow || [])[0];
                return JSON.stringify({ ok: true, response: JSON.stringify({ simule: true, challenge: options.challenge, id: first || null }) });
            }
            if (!window.PublicKeyCredential || !navigator.credentials) {
                return JSON.stringify({ ok: false, cancelled: false, error: "Unsupported" });
            }
            const publicKey = { ...options, challenge: b64uToBytes(options.challenge) };
            if (create) {
                publicKey.user = { ...options.user, id: b64uToBytes(options.user.id) };
                publicKey.excludeCredentials = descriptors(options.excludeCredentials);
            } else {
                publicKey.allowCredentials = descriptors(options.allowCredentials);
            }
            const credential = create ? await navigator.credentials.create({ publicKey }) : await navigator.credentials.get({ publicKey });
            if (!credential) return JSON.stringify({ ok: false, cancelled: true, error: "NotAllowedError" });
            const r = credential.response;
            const response = create
                ? { attestationObject: bytesToB64u(r.attestationObject), clientDataJSON: bytesToB64u(r.clientDataJSON),
                    transports: r.getTransports ? r.getTransports() : [] }
                : { authenticatorData: bytesToB64u(r.authenticatorData), clientDataJSON: bytesToB64u(r.clientDataJSON),
                    signature: bytesToB64u(r.signature), userHandle: r.userHandle ? bytesToB64u(r.userHandle) : null };
            return JSON.stringify({
                ok: true,
                response: JSON.stringify({
                    id: credential.id, rawId: bytesToB64u(credential.rawId), type: credential.type, response,
                    extensions: credential.getClientExtensionResults ? credential.getClientExtensionResults() : {}
                })
            });
        } catch (error) {
            return outcome(error);
        }
    };

    return { create: options => run(options, true), get: options => run(options, false) };
})();
