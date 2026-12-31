# Research: the human answers in an agent's place

Read in the code of `c1115f5` (main `7de193d` plus T-88). Nothing was run.

## R1. Where the rule goes

**Decision**: in the insert of a message (`MessagingService.InsertAsync`), beside today's rule for questions to the human.

**Why**: `team answer` does not call the answer endpoint. It sends an ordinary message of type `answer`, as `team send`
does. Only the insert sees every answer, and it runs inside the store's single write.

**Rejected**: a check in `QuestionService.AnswerAsync`, which covers MCP and the board only. A unique index in the database,
because the same recipient may answer twice (spec, edge cases).

## R2. How an answer in place is recognized

**Decision**: a stored optional field `inPlaceOf` on the message, set by the server.

**Why**: the feed, the thread, the terminal and the asker's prompt each show a message alone. Without the field each would
have to load the question to know that the human replaced someone.

**Rejected**: a phrase in the body, which anyone can write. A new message type, which older clients do not know.

## R3. How a permission request is recognized

**Fact**: the request sent to leads is a `question` whose id is kept as `leadQuestionId` in the stored permission.
`PermissionService.SaveAsync` clears it when no lead can answer any more, to avoid acknowledging twice.

**Decision**: do not clear it. `AckAsync` returns only what it acknowledged now, so a repeat records nothing. The list and
the rule look for the question's id among the project's permissions.

**Rejected**: the thread name `perm-...`, forbidden by FR-005: any agent can write it.

## R4. How the recipient is told

**Facts**:

- A quiet message is refused unless every recipient's runner has connected since the server started, and a managed read leaves it out for ever.
- The runner reads its messages in five places (wait, recovery, before a turn, after a failure, after a session retry). Whatever is in that list can start a turn, or be left for a later turn when the prompt is full.

**Decision**: notices stay out of that list. The runner asks for them once, when a turn with messages is about to start, and
acknowledges them after it ended well. The size check already measures the whole prompt, so notices are part of it.

**Rejected**:

- *Notices inside the wait and the inbox of the runner*: when the other messages are acknowledged or deferred, a notice stays alone in the batch and starts a turn. Each of the five places would need its own exception.
- *The server acknowledges a notice when it hands it out*: a crash before the turn loses it (SC-004).
- *Making every quiet message arrive at the next turn*: useful, but it changes an existing feature and nobody asked for it.

## R5. Agents without a runner

**Decision**: a notice never ends a wait. It is returned with the next messages, or by reading the inbox, and after that it is
no longer among the unread ones. Protocol v1 section 5 forbids acknowledging by reading, so it is not acknowledged: for a
notice, delivered is enough to leave the unread list.

A managed agent that runs `team inbox` in a turn gets the notice there, and its runner does not repeat it.

## R6. Unread counts

**Decision**: notices are left out of the unread count. Otherwise the architect would appear with unread messages, and in
the board's attention mark, for something that needs no action.

## R7. The board's list

**Decision**: a second field, `betweenAgents`, in the answer of `GET /questions/open`. `questions` does not change, so every
count made from it stays the same (FR-004, SC-006), also on an older page.

**Fact**: the page already asks for the open questions again after every `message.*` and `question.*` event. A new question, an
answer and an ordinary reply from a recipient therefore update it without a new event. Only expiry needs one.

**Rejected**: a separate endpoint, which would mean a second request at each of those events.

## R8. Expiry events after the upgrade

`question.closed` for expired questions is recorded once per question. Extending it to questions between agents would record
one for every old question at the first start. **Decision**: only for questions of the last 7 days, the same limit as the list.
