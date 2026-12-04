# Signing Jobs Density Design

## Intent

Reduce visual crowding in the admin Signing Jobs table while keeping useful job metadata. Remove excess body padding from the user-facing Job Details modal without changing its content or title.

## Approved design

- `/admin/jobs`: remove the Type and Leased By fields from the list; show file name above a muted external job ID; keep Owner, Status, Created, and Actions. This five-column layout is preferred over retaining six columns or replacing rows with cards. Lease details in the modal are deferred; the current job timeline does not record lease events.
- `/jobs`: keep the standard shared body padding on Job Details. Do not change modal content or title; those are deferred.
- Admin job details dialog: remove outer dialog-content padding and use the shared tab-panel inset. Keep its inner cards, content, and title unchanged.

## Constraints

No build or tests. Commit and push are allowed. Do not deploy to the VM unless the user explicitly asks.
