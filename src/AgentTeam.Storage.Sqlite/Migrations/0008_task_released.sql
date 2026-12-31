-- Released tasks (specs/011-task-pull-requests/data-model.md Task): when a task in done was released, else null.
-- Nullable and without a new task state, so an older server goes on reading and writing tasks in this database.
ALTER TABLE tasks ADD COLUMN released_at TEXT;
