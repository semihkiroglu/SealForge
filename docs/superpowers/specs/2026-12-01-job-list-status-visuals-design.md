# Job List and Status Visuals

Status: Approved for implementation.

## Intent

Make user job rows match the compact Admin file/ID presentation, make status chips easier to scan, and give Admin job details slightly more room.

## Approaches

1. **Selected: mirror Admin’s stacked file and external job ID.** Remove the Type column from `/jobs`, while keeping artifact type in job details. This matches the requested Admin-to-user consistency.
2. Keep separate file and ID columns, remove Type, and retain the internal GUID. Rejected because it keeps a different, wider presentation from Admin.
3. Remove artifact type from both list and details. Rejected because only the list column needs removal.

## Decisions

- `/jobs` shows file name above muted, monospace `ExternalJobId` in one `File / Job ID` column.
- Remove Type column from `/jobs`; keep artifact type in its details dialog.
- Use shared status colors: Created/Queued `Info`, Processing `Primary`, AwaitingPin/PendingApproval `Warning`, ReadyForDownload `Success`, Failed/Rejected/BlockedByTokenState `Error`, Cancelled/Expired `Secondary`; unknown values remain `Info`.
- Increase desktop Admin job details width from 1100px to 1200px; preserve mobile width behavior.

## Constraints

- Keep the existing shared status-color helper used by both job lists.
- Do not change API, persistence, or job lifecycle behavior.
- Skip local tests and builds. Build the required Web and Worker images on the VM for deployment.
- Push and deploy the task changes as requested. Do not perform a post-deploy check; user will verify visually.
