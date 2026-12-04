# Notification History Filters Design

Status: Approved for implementation.

## Intent

Make `/notifications` easier to scan and find while preserving its server-side pagination and current-user visibility.

## Approaches

1. **Selected: filter in the notification history query.** Apply search, read state, and date bounds before counting and paging. This keeps result counts and pagination accurate.
2. Filter only the current page. Rejected because matching notifications on other pages would be hidden.
3. Load all history into the browser and filter locally. Rejected because history can grow without bound and the page already uses database paging.

## Decisions

- Unread notification messages render bold and show the existing red unread dot. Read messages stay regular. Clicking the message keeps the current mark-read-and-navigate behavior.
- Add an Audit-style collapsible Filter button, Refresh button, and Clear action.
- Filter by message text, read state (`All`, `Unread`, `Read`), and optional `From`/`To` dates. Do not add source, kind, or other filters.
- Convert date boundaries using the configured display time zone. Include the full `To` date through an exclusive next-day UTC bound, matching Audit behavior.
- Apply filters before server-side count and paging. Search and filter changes return to page one; Clear resets all filters and the page.
- Refresh notification state, then reload the current filtered page.
- Preserve existing user scoping, newest-first ordering, read-state actions, and error handling. No database schema or route changes.

## Verification

- Add focused coverage for server-side search, read-state, and date filtering.
- Do not execute tests per user instruction. Build the Web image on the VM.
- User owns final visual acceptance.
