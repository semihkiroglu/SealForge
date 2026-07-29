// SealForge — Admin UI helpers
const themeStorageKey = 'sealforge-theme-mode';
const themeCookieName = 'sealforge-theme-mode';

window.SealForge = {
    // ── Clipboard ───────────────────────────────────────
    // Copies text to the system clipboard.
    // Tries navigator.clipboard.writeText first (requires secure context —
    // HTTPS or localhost). Falls back to execCommand('copy') via a hidden
    // textarea for plain HTTP environments.
    // Returns a promise that resolves to true on success, false on failure.
    copyToClipboard: async function (text) {
        const value = String(text ?? '');

        // Path 1: modern async clipboard API (secure context only)
        if (navigator.clipboard && window.isSecureContext) {
            try {
                await navigator.clipboard.writeText(value);
                return true;
            } catch {
                // Fall through to the legacy fallback — clipboard API may reject
                // even in secure contexts (permission denied, etc.).
            }
        }

        // Path 2: legacy execCommand fallback
        let textarea;
        try {
            textarea = document.createElement('textarea');
            textarea.value = value;
            textarea.style.position = 'fixed';
            textarea.style.left = '-9999px';
            textarea.style.top = '-9999px';
            textarea.style.opacity = '0';
            textarea.setAttribute('readonly', '');
            document.body.appendChild(textarea);

            textarea.focus();
            textarea.select();
            textarea.setSelectionRange(0, value.length);
            return document.execCommand('copy');
        } catch {
            return false;
        } finally {
            textarea?.remove();
        }
    },

    theme: {
        get: function () {
            try {
                return window.localStorage.getItem(themeStorageKey) === 'dark';
            } catch {
                return false;
            }
        },

        set: function (isDarkMode) {
            const mode = isDarkMode ? 'dark' : 'light';

            try {
                window.localStorage.setItem(themeStorageKey, mode);
            } catch {
                // localStorage can be unavailable in privacy-restricted contexts.
            }

            window.document.documentElement.dataset.themeMode = mode;
            window.document.documentElement.style.colorScheme = mode;
            window.document.cookie = `${themeCookieName}=${mode}; path=/; max-age=31536000; samesite=lax`;
        },

        initialize: function () {
            const isDarkMode = window.SealForge.theme.get();
            window.SealForge.theme.set(isDarkMode);
            return isDarkMode;
        }
    },

    // Trigger a file download from a GET endpoint, with error handling.
    // Returns a promise that resolves on success or rejects with an Error.
    triggerDownload: async function (downloadUrl, filename) {
        const response = await fetch(downloadUrl, {
            credentials: 'same-origin',
            headers: { 'Accept': 'application/octet-stream' }
        });

        if (!response.ok) {
            let detail;
            try {
                const body = await response.json();
                detail = body.detail || body.title || body.error || response.statusText;
            } catch {
                detail = response.statusText;
            }
            throw new Error(detail || `HTTP ${response.status}`);
        }

        const blob = await response.blob();
        const disposition = response.headers.get('Content-Disposition');
        let name = filename;
        if (!name && disposition) {
            const match = disposition.match(/filename\*?=(?:UTF-8'')?([^;\s]+)/i);
            if (match) name = decodeURIComponent(match[1]);
        }
        if (!name) name = 'sealforge-backup.dump';

        const objectUrl = URL.createObjectURL(blob);
        const a = document.createElement('a');
        a.href = objectUrl;
        a.download = name;
        document.body.appendChild(a);
        a.click();
        a.remove();
        URL.revokeObjectURL(objectUrl);
    }
};

// Apply the persisted mode before the page's styles and components are rendered.
window.SealForge.theme.initialize();

window.sealForge = window.sealForge || {};
window.sealForge.copyToClipboard = window.SealForge.copyToClipboard;
window.sealForge.getTheme = function () {
    return window.SealForge.theme.get() ? 'dark' : 'light';
};

window.sealForge.setTheme = function (mode) {
    window.SealForge.theme.set(mode === 'dark');
};
