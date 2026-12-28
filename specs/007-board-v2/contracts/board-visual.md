# Web board appearance

## Visual system

| Token | Light | Dark |
| --- | --- | --- |
| Canvas / lane / panel | #F8F9FC / #EEF0F6 / #FFFFFF | #10121B / #191C28 / #222635 |
| Text / secondary | #191F34 / #58637A | #F3F4FB / #B0B9CF |
| Focus / selected | #5843CB | #BAACFF |
| Doing / review | #225FC2 / #925604 | #8EBAFF / #FFC478 |
| Blocked / done | #B63447 / #127352 | #FF94A0 / #70E1B4 |

The board follows the system theme. It uses locally installed Ubuntu Sans where available, a system sans-serif fallback and monospace for IDs and logs. View headings are 27–30 px, card titles 15–16 px and metadata 12–13 px. Gutters grow from 16 to 32 px. Controls have 44 px touch targets and a 3 px keyboard focus outline. The board needs no remote assets or animation.

## How the design carries through

- The header pairs the project name or switcher with connection status. Navigation moves to a second row on phones. An underline marks the current view.
- Kanban stacks the five states on phones and uses two, three and five columns from 650, 960 and 1180 px respectively. Overview combines compact task rows with team activity and messages.
- The task drawer expands to phone width. Its header stays above scrolling details, history, comments and related messages.
- The feed and agent views share initials, names and status labels. The agent detail groups questions, turns and terminal commands alongside logs and messages on wide screens. Offline agents and failed turns use the error colour as well as a text label.
- Questions show the asker and any deadline alongside the available answer controls.
- Write access reveals separate task and directive forms. The recipient list, confirmation and delivery notices stay with the directive. The urgent send button uses the error colour.
