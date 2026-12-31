# Feature Specification: The human answers in an agent's place

**Feature Branch**: `docs/t91-answer-for-agent-spec` (spec only)

**Created**: 2026-12-30

**Status**: Approved by the human on 2026-12-30, with both decisions as recommended. Plan of 2026-12-31 waits for the architect's review

**Input**: T-91, "Board: human can answer a question an agent asked the architect, in the architect's place"

## Summary

An agent can be stopped waiting for an answer from another agent, usually the architect, who is busy, offline or out of
usage. The human often knows the answer, but the board lists only the questions addressed to the human.

With this feature the board also lists the open questions between agents, and the human can answer one in the
recipient's place. The answer is the human's, in the human's name. The recipient learns of it at its next turn, and no
turn starts only for that.

"Recipient" below means the agent, or agents, the question was sent to.

## What happens today

Read in the code of main `51fc89d`; nothing was run.

| Point of T-91 | Today |
|---|---|
| Can two different answers exist? | **Yes, confirmed.** The check that a question is answered once runs only when the human answers a question addressed to the human. For a question to an agent, the human and the recipient can both answer, and the asker takes the first it finds |
| Is the board told when such a question closes? | No. The closing event covers only questions addressed to the human |
| Can a board link answer it? | No. An answer link is limited to questions to the human, and a write link cannot answer questions at all |
| Can the recipient be told without a turn? | Not fully. A quiet message starts no turn, but it is also left out of the messages a managed agent gets at its next turn. It is refused if the recipient's runner has not connected since the server started |

## Decisions of the human

| # | Question | Decision | Why | Requirements |
|---|---|---|---|---|
| 1 | Which questions are listed? | Those of the **last 7 days** that nobody answered and the recipient has not replied to in any other way | Agents often reply with a normal message instead of an answer, and such a question stays formally open for ever. Without a limit the list fills with old questions | FR-002, FR-003 |
| 2 | You answer before the recipient has read the question. Does it still get the question? | **No**: the question is taken out of what it has to handle, and at its next turn it gets one line with the question and your answer | Otherwise the question alone starts a turn, which costs tokens for something already decided | FR-011, FR-012 |

## User Scenarios & Testing *(mandatory)*

### User Story 1 - See who is stopped waiting for another agent (Priority: P1)

The human opens the board and sees which agents asked another agent something and have no answer yet.

**Why this priority**: seeing the block is useful alone. The human can already answer from the terminal.

**Independent Test**: one agent asks another a question. It appears in its own list with asker, recipient and age, and
the count of what waits for the human does not change. When the recipient answers, it disappears without a reload.

**Acceptance Scenarios**:

1. **Given** be-dev asked the architect a question, **When** the human opens the board, **Then** the question is listed with its text, who asked, whom, since when and whether the recipient is at work.
2. **Given** questions for the human and questions between agents, **When** the human looks at them, **Then** they are in two separate lists, and only the first ones are counted as waiting for the human.
3. **Given** a listed question, **When** the recipient answers it or it expires, **Then** it leaves the list on every open board without a reload.
4. **Given** a permission request waiting for a lead, **When** the human looks at the list, **Then** it is not there: it stays with the permission requests.
5. **Given** a read or an answer link, **When** the human opens the list, **Then** the questions are visible, with the command to copy instead of the answer controls.

---

### User Story 2 - Answer in the recipient's place (Priority: P1)

The human answers from the board. The asking agent goes on with the human's answer.

**Why this priority**: it is what unblocks the agent.

**Independent Test**: with the recipient offline, answer its question from a write link. The asker receives one answer,
from the human, and a later answer from the recipient is refused.

**Acceptance Scenarios**:

1. **Given** an open question from be-dev to the architect, **When** the human answers from a write link, **Then** be-dev receives the answer, and everywhere it is shown as written by the human in the architect's place.
2. **Given** the architect answered a moment earlier, **When** the human sends an answer, **Then** nothing is sent, and the human sees the architect's answer and when it was given.
3. **Given** the human answered first, **When** the architect tries to answer, **Then** it is refused, and the error contains the human's answer.
4. **Given** the human and the architect answer at the same moment, **When** both arrive, **Then** exactly one is recorded, and the other is told which.
5. **Given** a question sent to two agents, **When** the human answers, **Then** neither of them can answer any more.
6. **Given** an expired question, **When** the human answers, **Then** nothing is sent and the human is told that it expired.

---

### User Story 3 - The recipient knows, at no cost (Priority: P2)

The architect learns at its next turn what the human decided in its place, and does not work on the question again.

**Why this priority**: the asker is already unblocked by story 2. This keeps the recipient informed and saves a turn.

**Independent Test**: answer a question whose recipient is idle and has not read it. No turn starts. Send the recipient
another message: that turn's messages include one line with the question and the human's answer.

**Acceptance Scenarios**:

1. **Given** the recipient has not read the question, **When** the human answers, **Then** no turn starts for the recipient, neither for the question nor for the notice.
2. **Given** the human answered in its place, **When** the recipient's next turn starts for another reason, **Then** it is told once: who asked, what, and what the human answered.
3. **Given** the recipient is in a turn with that question, **When** the human answers, **Then** the turn is not interrupted. If the recipient tries to answer, scenario 3 of story 2 applies.
4. **Given** the recipient's runner is stopped or was never connected, **When** the human answers, **Then** the answer is sent all the same, and the notice waits for the recipient.

### Edge Cases

- **A question sent to the human and to an agent**: it is a question for the human, as today, and is listed only there.
- **The recipient replied with a normal message, not an answer**: the question leaves the list, but it can still be answered.
- **An agent that is not a recipient answers**: as today, the asker receives it. The question counts as answered.
- **The same recipient answers twice**: allowed, as today. The new rule concerns only the human and the recipients.
- **Nobody waits any more** (the asker's wait ended): the answer reaches the asker as a new message, as today.
- **The asker left the team**: the human is told that there is nobody to answer, and nothing is sent.
- **The human is typing while the question closes**: the typed text stays readable, the controls turn off, and the page says who answered.
- **A question contains markup, or claims to come from the human**: it is shown as plain text, under the name of the agent that sent it.
- **An agent names an ordinary question's thread like a permission thread**: it is still an ordinary question. Only the server's own record makes a permission request.

## Requirements *(mandatory)*

### Functional Requirements

**The list**

- **FR-001**: The board MUST list the open questions between agents, oldest first, each with its text, asker, recipients, age and the recipients' status.
- **FR-002**: A question is open while it has no answer and has not expired. The list MUST leave out questions to which a recipient replied with any other message.
- **FR-003**: The list MUST show questions of the last 7 days, and say how many older ones are not shown.
- **FR-004**: These questions MUST be kept apart from those for the human, and MUST NOT be part of any count of what waits for the human.
- **FR-005**: Permission requests MUST NOT be listed or answered here. They MUST be recognized by the server's own record, never by the thread name or the text.
- **FR-006**: When such a question is answered or expires, whoever closes it, every open board MUST drop it without a reload.

**The answer**

- **FR-007**: The human MUST be able to answer an open question between agents. The answer MUST be recorded and shown as the human's, given in the recipient's place, and never as the recipient's.
- **FR-008**: The human's answer MUST be refused if the question already has an answer or has expired. The refusal MUST contain that answer, its author and its time, or the time of expiry.
- **FR-009**: After the human's answer, an answer from a recipient MUST be refused, with the human's answer in the refusal. When both arrive together, exactly one MUST be recorded.
- **FR-010**: FR-007 to FR-009 MUST hold on every surface: board, console, CLI and MCP. Answering a permission request this way MUST be refused, and the refusal MUST name the right command.

**Telling the recipient**

- **FR-011**: Once the human has answered, the question MUST NOT start a turn for a recipient that has not read it yet.
- **FR-012**: Each recipient MUST be told once, together with the messages of its next turn: the question, the asker and the human's answer. This MUST NOT start or extend a turn, and needs no acknowledgement.
- **FR-013**: If a recipient cannot be told now, for example because its runner is not connected, the human's answer MUST NOT fail or wait. The notice MUST survive a restart of the server or of the runner.

**Who may do it**

- **FR-014**: From the board, only a write link may answer a question between agents. An answer link MUST stay limited to questions for the human. Every link may read the list.
- **FR-015**: Nothing else that a write link may do changes. In particular it MUST NOT gain answers to questions for the human or to permission requests.

**Controls**

- **FR-016**: The answer controls MUST be those of the questions for the human (T-89: Yes, No or free text), with a label that names the recipient, such as "Answer in place of architect".
- **FR-017**: The list and its controls MUST be usable at 360 px, by keyboard, in light and dark. Focus and typed text MUST survive a refresh of the list.

### Relation to other work

- **T-59 (attention view)**: that view holds what waits for the human. Questions between agents are not part of it or of its count. It may link to this list.
- **T-89 (Yes, No or free text)**: this feature uses its controls and does not build others. Both tasks are in review now, so the board part is planned on top of them.
- **Feature 010 (permission delegation)**: its rules do not change. It already takes back a question from leads who can no longer answer, which is the model for FR-011.

### Key Entities

- **Question between agents**: a question with no human among its recipients, and that is not a permission request.
- **Answer in place**: the human's answer to such a question, with the recipients it replaces.
- **Notice**: what a recipient is told once at its next turn: question, asker and the human's answer.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: The human finds an agent that waits for another agent, and answers it, within 30 seconds of opening the board.
- **SC-002**: In 100 attempts with the human and the recipient answering at the same moment, each question ends with exactly one of the two answers.
- **SC-003**: An answer in place starts no turn for the recipient. Only the asker's turn starts.
- **SC-004**: The recipient's next turn contains the notice in every case, also after a restart of the server or of the runner.
- **SC-005**: An answered question leaves every open board within 2 seconds.
- **SC-006**: The number of things waiting for the human is the same with and without open questions between agents.

## Assumptions

These are choices made while writing, not decisions of the human.

1. The rule is the server's, so it also applies to the human's answers from the terminal, which today can add a second answer.
2. The asker does get a turn for the answer, as for any answer: that is the purpose.
3. The recipient does not have to agree. The human's word is final, as everywhere in the project.
4. An agent can still write its opinion in a normal message after the human's answer. Nothing stops that, and it is useful when the human was wrong.
5. New optional fields and the notice are a compatible change to the protocol, written in `docs/protocol/` before the code.
6. Number 011 is taken by the spec of T-88, not merged yet.
7. Out of scope: answering automatically, moving a question to another agent, and one agent answering in another's place.

## Slices

| Slice | Content | Needs |
|---|---|---|
| 1 | The server's rules: one answer, closing event, list, right of the write link (FR-001 to FR-010, FR-014, FR-015) | Nothing |
| 2 | The board: list and controls (FR-016, FR-017) | Slice 1, T-59 and T-89 |
| 3 | The recipient: no turn, and the notice (FR-011 to FR-013) | Slice 1 |
