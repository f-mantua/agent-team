# T-44 · Board design proposal

The Kanban view uses a quiet background and a clear reading order. Scan the status headings, read the task titles, then check the owner and age. The blocked card puts the reason beside a warning symbol. Indigo marks the selected view and keyboard focus.

| Chromium viewport | Light | Dark |
| --- | --- | --- |
| 390 × 844 | [Phone](390-light.png) | [Phone](390-dark.png) |
| 1280 × 900 | [Desktop](1280-light.png) | [Desktop](1280-dark.png) |

Open [the static mockup](mockup.html) locally to scroll the sample project. It shows a read-only board with fictional data. The controls illustrate the layout only. The theme follows the device through `prefers-color-scheme`.

## Visual system

| Token | Light | Dark |
| --- | --- | --- |
| Canvas / lane / panel | #F8F9FC / #EEF0F6 / #FFFFFF | #10121B / #191C28 / #222635 |
| Text / secondary | #191F34 / #58637A | #F3F4FB / #B0B9CF |
| Focus / selected | #5843CB | #BAACFF |
| Doing / review | #225FC2 / #925604 | #8EBAFF / #FFC478 |
| Blocked / done | #B63447 / #127352 | #FF94A0 / #70E1B4 |

Use locally installed Ubuntu Sans when available, then system sans. Use monospace for IDs and logs. View titles are 27–30 px, card titles 16 px, controls 13–14 px and metadata 12–13 px. Use 16 px phone gutters, 32 px desktop gutters, 10–14 px gaps and 14–15 px card padding. Icons are inline SVG. No downloads or animation are required.

## How the design carries through

- **Header and navigation.** Keep the project switcher beside the brand and pair connection state with text. All five views stay visible. Phone navigation moves to a second row. The underline and label identify the current view.
- **Kanban and overview.** Keep the five states in order. Stack lanes on phones, use two at 768 px, three at 960 px and five from 1180 px when space permits. Overview retains team and feed alongside the task area or below it. Let long titles, dependency IDs and names wrap.
- **Task detail.** Use a side drawer on desktop and a full-width panel on phones. Keep the title and close action prominent above details, history, comments and related messages.
- **Feed and agents.** Use the same initials and names as task cards. Put time, type and thread above message text. Keep runner status, unread counts, usage, reservations and attention reasons legible in stacked rows.
- **Questions.** Keep the pending count in navigation. Show the asker and deadline with each question, followed by the available answer controls.
- **Writer.** With write access, give task creation and directives separate fieldsets. Stack fields on phones. Preserve the recipient summary, checkboxes, preview, confirmation, delivery warnings and keyboard order. Reserve red for urgent actions and errors.

On implementation, retain existing routes, hooks, permissions, textContent handling and keyboard paths. Give controls at least 44 px of touch height, a visible 3 px focus ring, and text or shape cues alongside color. Respect reduced motion. The mockup fits 360, 390, 768 and 1280 px in both themes. The lowest measured text contrast among the proposed label combinations is 4.65:1. Live data and browser tests follow design approval.
