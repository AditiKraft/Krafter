window.krafterPasskeys = (() => {
    const pending = new Map();

    function supported() {
        const credential = window.PublicKeyCredential;
        return window.isSecureContext && !!navigator.credentials &&
            typeof credential?.parseCreationOptionsFromJSON === "function" &&
            typeof credential?.parseRequestOptionsFromJSON === "function" &&
            typeof credential?.prototype.toJSON === "function";
    }

    async function prompt(owner, register, optionsJson) {
        const controller = new AbortController();
        pending.set(owner, controller);
        try {
            const options = JSON.parse(optionsJson);
            const credential = register
                ? await navigator.credentials.create({
                    publicKey: PublicKeyCredential.parseCreationOptionsFromJSON(options),
                    signal: controller.signal
                })
                : await navigator.credentials.get({
                    publicKey: PublicKeyCredential.parseRequestOptionsFromJSON(options),
                    signal: controller.signal
                });
            if (credential) return { credentialJson: JSON.stringify(credential.toJSON()) };
            return { error: "The passkey request was canceled." };
        } catch (error) {
            switch (error.name) {
                case "NotAllowedError":
                case "AbortError":
                    return { error: "The passkey request was canceled or timed out. You can try again." };
                case "InvalidStateError":
                    return { error: "This passkey is already registered. Choose a different passkey." };
                case "SecurityError":
                    return { error: "Passkeys are unavailable at this address. Open your account’s usual secure address and try again." };
                default:
                    return { error: "Your browser could not complete the passkey request. Try again or use another sign-in method." };
            }
        } finally {
            pending.delete(owner);
        }
    }

    return { supported, prompt, cancel: owner => pending.get(owner)?.abort() };
})();
