# Modal layout

All application dialogs share three visually separated regions:

- **Header:** a concise, resource-specific title and a close control.
- **Body:** scrollable content; long content must not push the footer off-screen.
- **Footer:** auxiliary actions on the left, decisions on the right. Use short
  labels such as `Test`, `Back`, `Cancel`, `Create`, `Save`, and `Close`.
  Put explanations and safety warnings in the body, not in button labels.

Overlay dialogs use `sf-modal` on the paper and direct child regions named
`sf-modal__header`, `sf-modal__body`, and `sf-modal__footer`. Footer groups use
`sf-modal__secondary-actions` and `sf-modal__primary-actions`; keep their DOM
order left to right. Omit the secondary group when there are no auxiliary
actions. Record actions remain compact, small outlined buttons.

MudBlazor service dialogs also opt into `sf-modal`, with `TitleContent`,
`DialogContent`, and `DialogActions` providing the regions. The shared styles
apply the same dividers, spacing, and footer alignment to both implementations.

When a dialog body hosts tabs, add `sf-modal__body--tabs`: the body drops its
padding so the tab bar spans the dialog, and the tab panels supply the content
padding. Other dialogs keep the default body padding.

Keep loading locks, disabled conditions, confirmation steps, and callback
handlers unchanged when adjusting layout. Destructive admin actions open a
separate confirmation dialog; the parent detail dialog stays open until the
action succeeds. Do not morph the action button into an inline confirmation.
User Details remains content-height; do not assign a fixed dialog height.
