# Quickstart / validation: Board v2 (007)

Prerequisites: built `team` (this branch), a project with `team serve` running, two agents run by
runners with the FakeCli (`AGENT_TEAM_FAKE_CLI`) or real CLIs, Playwright browsers installed for
the automated part (`./scripts/check.sh --browser`).

| # | Scenario | Steps | Expected |
|---|---|---|---|
| Q1 | Read-only questions | `team board --web`; open Questions; an agent runs `team ask human "which DB?"` | row appears ≤2 s with asker, age, text, `team answer` command; no answer controls; readonly banner |
| Q2 | Answer link | `team board --web --answer` | prints validity; page shows Yes/No and text inputs; address bar has no token |
| Q3 | Permission yes | runner tool outside allow → permit question | row with countdown; Yes → tool runs, row gone in every open page ≤2 s, feed shows answer from human |
| Q4 | Free-text answer | Q1 question → type, Enter | asker receives `answer` from human in the thread |
| Q5 | Answer once | answer in terminal while the page shows it; then click on the page | page row disappears; a late click shows `already_answered`; `team answer` twice → `error[already_answered]` |
| Q6 | Expiry | permit with `permissionTimeoutMinutes: 1`, wait | row disappears at expiry; late click → `question_expired` |
| Q7 | Token rules | board token on `POST …/answer` from curl with Origin of the server; answer token with `Origin: http://evil` ; answer token on `GET /tasks`; answer token on a question not addressed to `human` | refused (403/401) each time; nothing sent. An agent session token keeps its normal right to answer questions addressed to it (201), but its answer to a question addressed to `human` does not close it and never approves a permission (only `From=human` does; `PermitDecision`); no agent can create or use an answer token |
| Q8 | Revoke / expire | `team board --web --revoke`; `--answer-hours 1` and advance clock (test) | answering refused with "answer link expired or revoked" |
| Q9 | Navigation | click every menu item, reload each, back/forward | same view after reload; counts live |
| Q10 | Agent view live log | open `agents/fe-dev`, trigger a turn | lines appear ≤2 s with the same text as `team logs fe-dev`; new turn in `av-turns` |
| Q11 | Server outage | stop server during a turn, restart | turn not slowed; lines arrive after restart, `gap` row if >1000 dropped |
| Q12 | Old server | runner against a 1.1 server | runner works, log entry `log_upload disabled`; permit works without countdown |
| Q13 | Hostile text | agent sends the 006 hostile corpus; log lines with control chars | shown escaped, one line, nothing interpreted |
| Q14 | Two projects | 006 switcher; switch on Questions | Questions of the other project |
| Q15 | Phone | open the answer link on a phone on the LAN | Q3 answered in <15 s (SC-001) |
