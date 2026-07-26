// SealForge — Admin UI helpers
window.SealForge = {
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
