# Contract: web board project switcher

No REST change. `team board --web` builds:

```
<server>/board/<currentPid>#token=<currentToken>&p=<pid1>.<token1>,<pid2>.<token2>
```

- `p` lists the **other** known projects on the same origin as the current one (R7), each with a
  new board token (same `POST board/access`, 24 h validity). Projects on other servers are left
  out; the CLI prints `Switcher: N projects (M on other servers not included).` when M > 0.
- The page reads the fragment once, stores `{pid: token}` in `sessionStorage`, removes the fragment
  from the address bar (as today for `token`), and fetches each project's name with its
  `board/view` (failures → the entry is hidden). A link with a fragment **replaces** what the tab
  stored (the projects and tokens of an older link are dropped, also for a single-project link);
  the stored registry is restored only when the page is loaded without a fragment (reload).
  A link opened in a tab already on the same path changes only the hash (no document load): a
  `hashchange` carrying `token` or `p` loads the page again, so the same code path takes the
  fragment and replaces everything it carries.
- The switcher (a `<select>` in the header, hidden when there is one project) changes the current
  project: stop the event stream, load `board/view` with that project's token, restart the stream,
  `history.replaceState` to `/board/<pid>`.
- A token that gets `401` removes its project from the switcher.
- Browser tests (Playwright, existing suite): two projects, switch, kanban and feed change; a link
  with no `p` shows no switcher.
