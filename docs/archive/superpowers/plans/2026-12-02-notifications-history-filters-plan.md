# Notification History Filters — Implementation Plan

## Outcome and exclusions

Make unread items prominent and add server-side search, read-state, and display-time-zone date filters to `/notifications`. Add Filter, Refresh, and Clear controls.

Do not change notification visibility, ordering, persistence, schema, routes, or add source/kind filters.

## Ordered tasks

1. Add focused service coverage for case-insensitive message search, read-state, date bounds, and filtered totals.
2. Extend `INotificationService.GetHistoryAsync` and its implementations; apply filters before count and page in `NotificationService`.
3. Add Audit-style toolbar and filters to `Notifications.razor`; reset to page one on filter changes, preserve filters on refresh, and show date validation.
4. Style unread message bold with red dot; keep read messages regular. Preserve existing click and mark-read actions.
5. Run `git diff --check`, build the Web image on the VM, and inspect the final diff. Do not execute tests per user instruction.

## Risks and rollback

- Date boundaries must use the configured display time zone and an exclusive next-day UTC bound.
- No migration is required. Reverting source and Web image restores previous behavior.
