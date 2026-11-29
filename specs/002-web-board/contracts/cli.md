# CLI additions (002)

| Command | REST | Effect |
|---|---|---|
| `team board --web [--no-open]` | `POST board/access` | creates a board token, prints the link and opens it in the default browser (`--no-open`: print only) |
| `team board --web --revoke` | `DELETE board/access` | revokes all board links of the project |
| `team task comment <T-n> "<text>"` | `POST tasks/{id}/comments` | adds a comment; prints the recipients |
| `team task comments <T-n>` | `GET tasks/{id}/comments` | lists the comments |

`team board` without `--web` keeps its current behaviour (text board). `--web` and `--revoke` are
allowed only for `human` (otherwise `human_only`, exit 3).

Human output:

```
$ team board --web
Board of project biblioteca: http://127.0.0.1:5199/board/01M8…#token=…
Opened in your browser. Revoke all board links with `team board --web --revoke`.

$ team task comment T-3 "Please also cover the empty ISBN case"
Comment on T-3 sent to dev-be, tech-lead.

$ team task comments T-3
[14:02] human: Please also cover the empty ISBN case
[14:09] dev-be: Done in a1b2c3d, test added.
```

`TEAM.md` gains a short section "Task comments": a `comment` message is a remark on a task you
are involved in; read the comments with `team task comments <T-n>`, act, reply with
`team task comment <T-n> "<text>"`.
