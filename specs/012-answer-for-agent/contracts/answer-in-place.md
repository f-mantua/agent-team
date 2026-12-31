# Contract: the human answers in an agent's place (protocol 2.2)

Paths are relative to `/api/v2/projects/{projectId}`. Rules and definitions: [data-model.md](../data-model.md).

## Protocol

Version 2.2 adds the optional `inPlaceOf` to the message envelope. It is a compatible addition (v1 section 9): older clients
ignore it. Stored messages keep their version. `message.schema.json` accepts `2.2` and the new field.

`docs/protocol/v2.md` gets a section "Answers in place (2.2)", and the "Board" section gains one right for the write link.

## GET /questions/open

Session of the human, or any board link. `questions` is unchanged. New:

```json
{
  "questions": [],
  "betweenAgents": {
    "questions": [
      {
        "question": { "id": "01...", "from": "be-dev@default", "body": "..." },
        "expiresAt": null,
        "recipients": [ { "address": "architect@default", "status": "offline", "left": false } ]
      }
    ],
    "olderHidden": 3
  }
}
```

`question` is a whole message. `status` is the agent's status as in the agents list.

## POST /questions/{questionId}/answer

Body and success (201 with the answer) do not change. Who may call it for which question:

| Credential | Question to the human | Question between agents | Permission request to leads |
|---|---|---|---|
| Human's session | as today | yes | refused, see below |
| Agent's session | as today | as today, but refused after an answer in place | as today |
| Answer link | yes | 403 `human_only` | 403 `human_only` |
| Write link (new here) | 403 `human_only` | yes | 403 `human_only` |
| Read link | 401, as today | 401, as today | 401, as today |

The write link needs the same origin and JSON checks as its other actions.

## Errors

No new code. The same errors come from `POST /messages` with type `answer`, from MCP and from the CLI.

| Code | Details | Message |
|---|---|---|
| 409 `already_answered` | `questionId`, `answeredBy`, `answeredAt`, **`answer`** (new: the whole text) | `question <id> was already answered by <who> at <time>: "<text>"`. In the message the text is on one line, at most 500 characters |
| 409 `question_expired` | as today | as today |
| 400 `validation_error` | `field`, and `permissionId` for a permission request | For a permission request: `This is permission request <id>: use team permission approve <id>, or deny.` |
| 404 `recipient_not_found` | `addresses` | `<asker> left the team: there is nobody to answer. Nothing was sent.` |

`answer` is also added when a question to the human was already answered, because the code is the same.

## GET /messages/notices

An agent's session. Returns the caller's waiting notices, oldest first, as a list of messages. It changes nothing: the caller
acknowledges them with the existing ack endpoint. The list stops before 16 KB of JSON, with at least one notice; the rest
comes the next time.

A server without this endpoint answers 404: the runner goes on without notices.

## CLI

`team answer`, `team send --type answer` and the console follow the same rule. Text:

```text
Answer [01...] sent to be-dev@default in place of architect  thread=01...
```

Wherever a message is printed, an answer in place says `human, in place of architect`.

## MCP

`answer` keeps its parameters. Its description says that an answer is refused when the human has already answered in the
agent's place. `read_inbox` returns waiting notices once.

## The runner's prompt

A turn's messages block does not change, except that a message with `inPlaceOf` shows it. When notices are waiting, a block
follows the messages:

```text
Already decided by the human in your place. Nothing to do, and nothing to acknowledge:
<notices>
{"question":"01...","thread":"01...","body":"The human answered in your place. ..."}
</notices>
```

One JSON object per line, escaped as in the messages block. The thread has the question and the answer. Notices are asked for
only when the turn already has messages, count in the size of the prompt, and are acknowledged when the turn ended with
success: after a failed, interrupted or crashed turn the next one shows them again, with the same question id. If asking
fails, the turn starts without them.

## The board

| Part | Content |
|---|---|
| Where | The Questions view, below the questions for the human, as its own section "Between agents" |
| Row | Asker, recipients with their status, age, text |
| Label of the controls | "Answer in place of architect"; with several recipients, "Answer in place of architect and tester" |
| Controls | Those of T-89: Yes, No, free text |
| Without a write link | The command to copy, as for the questions to the human |
| More than 7 days old | One line: "3 older questions are not shown" |
| Closed while typing | The text stays readable, the controls are off, and the page says who answered, or that it expired |
| Count in the menu, attention view | Unchanged |
| Feed and thread | "human, in place of architect" |
