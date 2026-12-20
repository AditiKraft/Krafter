// Each document has one coordinator. The lock name is shared by all documents on this origin.
let releaseLock;

export function acquire() {
    // Older browsers retain the per-tab coordinator, credential recheck and session-scoped cookies.
    if (!navigator.locks?.request) return;

    const controller = new AbortController();
    releaseLock = () => controller.abort();
    return new Promise((acquired, reject) => {
        navigator.locks.request("krafter.credentials", { signal: controller.signal }, () =>
            new Promise(release => {
                releaseLock = release;
                acquired();
            })
        ).catch(reject);
    });
}

export function release() {
    releaseLock?.();
    releaseLock = undefined;
}
