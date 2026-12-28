// Subscribe after WebAssembly mounts Routes. During startup .NET cannot receive events yet.
window.observeKrafterDisplay = function (routes, application, overlays) {
    const mobile = window.matchMedia('(max-width: 768px), (max-width: 40em)');
    const dark = window.matchMedia('(prefers-color-scheme: dark)');
    const events = new AbortController();
    const dialogs = observeDialogs(application, overlays);
    setupHeader(application, events.signal);

    mobile.addEventListener('change', () => routes.invokeMethodAsync('UpdateIsMobileDevice', mobile.matches), { signal: events.signal });
    dark.addEventListener('change', () => routes.invokeMethodAsync('OnSystemThemeChanged', dark.matches ? 'dark' : 'light'), { signal: events.signal });

    return {
        isMobile: () => mobile.matches,
        dispose() {
            events.abort();
            dialogs.disconnect();
        }
    };
};

window.hideKrafterLoader = function () {
    delete document.documentElement.dataset.initialTheme;
    document.getElementById('webassembly-loading-spinner')?.remove();
};

window.detectSystemTheme = function () {
    return window.matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light';
};

// Storage can be disabled. Keep changes usable during the current visit.
const displayPreferences = new Map();
function getDisplayPreference(name) {
    if (displayPreferences.has(name)) return displayPreferences.get(name);
    try { return localStorage.getItem(name); } catch { return null; }
}

function setDisplayPreference(name, value) {
    try { localStorage.setItem(name, value); } catch { displayPreferences.set(name, value); }
}

window.getStoredThemePreference = () => getDisplayPreference('themePreference') || 'auto';
window.setStoredThemePreference = theme => setDisplayPreference('themePreference', theme);

// Radzen persists the theme name only. Keep direction and contrast on this device too.
window.getStoredDisplayOptions = function () {
    const rightToLeft = getDisplayPreference('readingDirection') === 'rtl';
    document.documentElement.dir = rightToLeft ? 'rtl' : 'ltr';
    return { rightToLeft, wcag: getDisplayPreference('wcagColors') === 'true' };
};

window.setStoredDisplayOptions = function (rightToLeft, wcag) {
    document.documentElement.dir = rightToLeft ? 'rtl' : 'ltr';
    setDisplayPreference('readingDirection', document.documentElement.dir);
    setDisplayPreference('wcagColors', String(wcag));
};

window.focusFirstInvalidField = function (form) {
    const invalid = form.querySelector('[aria-invalid="true"]:not(:disabled)');
    (invalid?.closest('.rz-chkbox') ?? invalid)?.focus();
};

// Radzen 8.3 handles opening and trapping focus. It recreates its title-bar
// button after a failed save and does not restore focus when a dialog closes.
function observeDialogs(application, overlays) {
    const open = new Map();
    const update = () => {
        const dialogs = overlays.querySelectorAll('.rz-dialog[role="dialog"]');
        const top = dialogs[dialogs.length - 1];
        let closed;
        for (const [dialog, opener] of open) {
            if (!overlays.contains(dialog)) {
                closed = opener;
                open.delete(dialog);
            }
        }
        for (const dialog of dialogs) {
            if (!open.has(dialog)) {
                open.set(dialog, { element: document.activeElement, url: location.href });
                dialog.setAttribute('aria-modal', 'true');
                dialog.querySelector('.kr-destructive .rz-dialog-confirm-buttons .rz-base')?.focus();
            }
            dialog.inert = dialog !== top;
            dialog.querySelector('.rz-dialog-titlebar-close')?.setAttribute('aria-label', 'Close dialog');
        }
        application.inert = !!top;
        if (closed && closed.url === location.href) {
            const target = closed.element;
            if (target.isConnected && target !== document.body && !target.disabled) {
                target.focus();
            } else {
                const fallback = top?.querySelector('button') ?? application.querySelector('.kr-page-heading button')
                    ?? application.querySelector('.kr-search input') ?? application.querySelector('main');
                fallback?.focus();
            }
        }
    };
    const observer = new MutationObserver(update);
    observer.observe(overlays, { childList: true, subtree: true });
    update();
    return observer;
}

// Native popovers provide light dismissal and Escape. Only browsers without
// the API need the fallback for these non-modal header panels.
function setupHeader(application, signal) {
    const native = 'popover' in HTMLElement.prototype;
    const trigger = panel => application.querySelector('[popovertarget="' + panel.id + '"]');
    const items = panel => [...panel.querySelectorAll('[role="menuitem"]')];
    let last = false;

    function toggle(panel, open) {
        const button = trigger(panel);
        button?.setAttribute('aria-expanded', String(open));
        if (!native) panel.classList.toggle('is-open', open);
        if (open && panel.matches('[role="menu"]')) {
            items(panel).at(last ? -1 : 0)?.focus();
            last = false;
        }
    }

    function close(panel) {
        if (native) panel.hidePopover();
        else toggle(panel, false);
    }

    if (native) {
        application.addEventListener('toggle', event => {
            if (event.target.matches('.kr-popover')) toggle(event.target, event.newState === 'open');
        }, { capture: true, signal });
    } else {
        document.addEventListener('click', event => {
            const button = event.target.closest('.kr-tools [popovertarget]');
            const active = application.querySelector('.kr-popover.is-open');
            if (active && !active.contains(event.target)) close(active);
            if (!button) return;
            event.preventDefault();
            const panel = document.getElementById(button.getAttribute('popovertarget'));
            if (panel && active !== panel) toggle(panel, true);
        }, { signal });
        document.addEventListener('keydown', event => {
            const panel = application.querySelector('.kr-popover.is-open');
            if (event.key === 'Escape' && panel) {
                close(panel);
                trigger(panel)?.focus();
            }
        }, { signal });
    }

    application.addEventListener('click', event => {
        const menu = event.target.closest('[role="menuitem"]')?.closest('.kr-account');
        if (menu) {
            close(menu);
            trigger(menu)?.focus();
        }
    }, { signal });
    application.addEventListener('keydown', event => {
        // In the mobile drawer, keep reverse tabbing inside the Escape handler.
        if (event.key === 'Tab' && event.target.matches(event.shiftKey ? '[aria-controls="navigation"]' : '.kr-scrim')) {
            const next = application.querySelector(event.shiftKey ? '.kr-scrim' : '[aria-controls="navigation"]');
            if (next) {
                event.preventDefault();
                next.focus();
                return;
            }
        }
        const button = event.target.closest('[popovertarget="account"]');
        if (button && (event.key === 'ArrowDown' || event.key === 'ArrowUp')) {
            event.preventDefault();
            last = event.key === 'ArrowUp';
            button.click();
            return;
        }
        const menu = event.target.closest('.kr-account');
        if (!menu) return;
        const commands = items(menu);
        const index = commands.indexOf(event.target);
        switch (event.key) {
            case 'ArrowDown': commands[(index + 1) % commands.length].focus(); break;
            case 'ArrowUp': commands.at(index - 1).focus(); break;
            case 'Home': commands[0].focus(); break;
            case 'End': commands.at(-1).focus(); break;
            case ' ': event.target.click(); break;
            case 'Tab':
                close(menu);
                trigger(menu)?.focus();
                return;
            default: return;
        }
        event.preventDefault();
    }, { signal });
}

// Recovery codes are downloaded locally; they are never sent to a service or put in a URL query.
window.krafterDownloadRecoveryCodes = function (codes) {
    const blob = new Blob([codes], { type: 'text/plain;charset=utf-8' });
    const url = URL.createObjectURL(blob);
    const link = document.createElement('a');
    link.href = url;
    link.download = 'recovery-codes.txt';
    link.click();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
};
