# Quickstart: check permission delegation

Automatic checks: `./scripts/check.sh --browser`.

By hand, after slice 3, in a test project with a lead and a dev, both started with `team up`:

1. Add `"defaults": { "delegation": { "lead": true } }` to `.team/agents.json` and run `team restart`.
   The change must be shown and must wait for your confirmation.
2. Ask the dev to run a program outside its rules. The lead gets the request; you get no question.
3. The lead approves. Console and board show the action, the reason and the time left. Block it: the action
   does not run, and the dev says that you blocked it.
4. Repeat without blocking: the action runs after the window.
5. Ask the dev to push. You get the question, with the category `push`; the lead cannot answer it.
6. Stop the lead and repeat step 2: the question reaches you.
7. Turn delegation off: permissions work as before.

Expected states: [data-model.md](data-model.md).
