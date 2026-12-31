# Data model: the human answers in an agent's place

## Terms

| Term | Definition |
|---|---|
| Question between agents | A `question` sent by an agent, without `human` among its resolved recipients, whose id is not the `leadQuestionId` of a stored permission request |
| Answer in place | An `answer` from `human` to a question between agents |
| Notice | An `info` message from `human` with `inPlaceOf`, written by the server |

A question the human asked an agent is not a question between agents: its rules do not change.

## Message.inPlaceOf (new)

| | |
|---|---|
| Column | `messages.in_place_of`, TEXT, nullable: JSON list of agent names. Migration `0010_answer_in_place.sql` |
| In the envelope | `inPlaceOf`: list of addresses (`architect@default`); absent when null |
| Set by | The server only, on an answer in place and on its notices |
| On an answer | Every recipient of the question, except the asker |
| On a notice | The same list |

## Permission.leadQuestionId (changed)

Kept for ever once set. Today it is cleared when no lead can answer any more. It is not part of `PermissionDto`.

## Who may answer a question between agents

Checked in this order, inside the write. The first match decides.

| Sender | State of the question | Result |
|---|---|---|
| human | It is the question of a permission request to leads | 400 `validation_error`, naming `team permission approve <id>` or `deny` |
| human | The answer is not addressed to the asker | 400 `validation_error` |
| human | The asker has left the team | 404 `recipient_not_found`, saying that there is nobody to answer |
| human | It has an answer, from anyone | 409 `already_answered` |
| human | It has expired | 409 `question_expired` |
| human | Open | Recorded, with `inPlaceOf` |
| a recipient | It has an answer in place | 409 `already_answered`, with the human's answer |
| a recipient | Anything else | As today |
| any other agent | Anything | As today |

The first answer in id order is the one named in a refusal. An idempotent repeat returns the first result before any of
these checks, as today.

## Listed questions

A question between agents is listed when all of these hold:

1. nobody answered it;
2. it has not expired;
3. no recipient replied to it (`replyTo`) with a message of any type;
4. it was sent in the last 7 days.

Questions that meet 1 to 3 but not 4 are only counted, in `olderHidden`. The order is oldest first.

## What an answer in place writes

All in one write:

| Step | Slice |
|---|---|
| The answer, with `inPlaceOf`, and `message.sent` | 1 |
| `question.closed` with state `answered` | 1 |
| The question acknowledged for every recipient that had not done so, with `message.acked` from `system` | 3 |
| One notice to the recipients that are still in the team, with `message.sent` | 3 |

If no recipient is left in the team, there is no notice. The notice does not use the human's message quota.

A recipient that has already read the question is acknowledged too. Its turn goes on, and its own `ack` changes nothing.

## Notice

| Field | Value |
|---|---|
| `type`, `from` | `info`, `human` |
| `thread`, `replyTo` | Those of the answer |
| `body` | `The human answered in your place. Nothing to do. Answer: "<answer>". Question [<id>] from <asker>, in the asker's words: "<question>"` |

Both texts are put on one line and quoted. The answer is cut at 1000 characters and the question at 300; a cut text ends with
`…`, and the whole one is in the thread.

**States**, per recipient:

| State | Receipt | Shown by |
|---|---|---|
| Waiting | not delivered, not acknowledged | the notices endpoint, the inbox, the next batch of a wait |
| Told | delivered or acknowledged | `team inbox --all`, the thread, the feed |

A notice never ends a wait, is never in a managed inbox, and is never counted as unread.

## question.closed (extended)

Today it is recorded only for questions to the human. It is now also recorded for a question between agents, at its first
answer (`answered`) and at its expiry (`expired`, only for questions of the last 7 days). Never twice for the same question,
and never for a permission request to leads.
