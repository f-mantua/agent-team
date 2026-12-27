# T-44 · Board design proposal

Open [the offline prototype](mockup.html) to explore the whole web frontend. The five navigation links switch views. Select a task or agent for details. The preview links at the foot of the page also open the write panel and example details. All data is fictional. Filters, project selection and write actions are visual examples only. No requests are sent.

Overview groups tasks into compact rows beside team activity. Kanban uses cards to compare the five states. The blocked card includes the reason alongside a warning symbol. The same agent initials, status labels and activity times carry into the feed, questions and details.

| View | Phone · 390 × 844 | Desktop · 1280 × 900 |
| --- | --- | --- |
| [Overview](mockup.html#overview) | [Light](overview-390-light.png) · [Dark](overview-390-dark.png) | [Light](overview-1280-light.png) · [Dark](overview-1280-dark.png) |
| [Kanban](mockup.html#kanban) | [Light](390-light.png) · [Dark](390-dark.png) | [Light](1280-light.png) · [Dark](1280-dark.png) |
| [Questions](mockup.html#questions) | [Light](questions-390-light.png) · [Dark](questions-390-dark.png) | [Light](questions-1280-light.png) · [Dark](questions-1280-dark.png) |
| [Agents](mockup.html#agents) | [Light](agents-390-light.png) · [Dark](agents-390-dark.png) | [Light](agents-1280-light.png) · [Dark](agents-1280-dark.png) |
| [Agent detail](mockup.html#agent-fe-dev) | [Light](agent-fe-dev-390-light.png) · [Dark](agent-fe-dev-390-dark.png) | [Light](agent-fe-dev-1280-light.png) · [Dark](agent-fe-dev-1280-dark.png) |
| [Feed](mockup.html#feed) | [Light](feed-390-light.png) · [Dark](feed-390-dark.png) | [Light](feed-1280-light.png) · [Dark](feed-1280-dark.png) |
| [Task detail](mockup.html#task-44) | [Light](task-44-390-light.png) · [Dark](task-44-390-dark.png) | [Light](task-44-1280-light.png) · [Dark](task-44-1280-dark.png) |
| [New task & directives](mockup.html#writer) | [Light](writer-390-light.png) · [Dark](writer-390-dark.png) | [Light](writer-1280-light.png) · [Dark](writer-1280-dark.png) |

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
