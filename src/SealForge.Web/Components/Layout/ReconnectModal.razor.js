// Blazor 10 default ReconnectModal JS — handles show/hide/failed/rejected states.

const dialog = document.getElementById('components-reconnect-modal');

if (dialog) {
    dialog.addEventListener('components-reconnect-state-changed', function (event) {
        const state = event.detail.state;

        switch (state) {
            case 'show':
                dialog.showModal();
                break;
            case 'hide':
                dialog.close();
                break;
            case 'failed':
                // On failed, reload the page when the user comes back
                document.addEventListener('visibilitychange', function () {
                    if (document.visibilityState === 'visible') {
                        location.reload();
                    }
                });
                break;
            case 'rejected':
                location.reload();
                break;
        }
    });
}
