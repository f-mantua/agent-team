# Review checklist

Every pull request gets two reviews: a **correctness** review (does it do what the task asks,
safely, with tests that prove it) and a **structural** review (will the next person be able to
change it). This file is the structural part; it implements principle VIII of the constitution.

The reviewer answers each point for the diff, not for the whole repository. Each finding is
marked:

- **BLOCKING**: fix it before the pull request is opened or merged, like a failing test;
- **FOLLOW-UP**: real, but out of the scope of this change; the lead turns it into a task.

Give `file:line` and one sentence for each finding. No finding is a valid answer.

## 1. Size

- Does the diff make a source or test file over 400 lines longer, or a method over 60 lines
  longer? BLOCKING, unless the growth is a few lines of wiring and the new behaviour itself lives
  in a new type. The gate's size ratchet catches the numbers; the reviewer judges the shape.
- Does a new file start near the limit? Ask whether it already holds two responsibilities.

## 2. Responsibility

- Does the change add a new responsibility to an existing class (a new reason for it to change)?
  Name it and say where it should live instead.
- Does a class now know about a concrete implementation it could receive as an abstraction
  (file system, clock, process, network, a specific CLI)? BLOCKING when it makes the code
  untestable without real side effects.

## 3. Duplication

- Before approving new code, search for what already does the same: a helper, a parser, a rule
  list, a convention (naming, error text, path handling). New code that repeats an existing rule
  is BLOCKING: reuse or extend the existing one.
- The same block (about 10 lines or more) copied into two places in the diff is BLOCKING.

## 4. Tests

- Tests are named after the behaviour they prove (`GitAddCountsOnlyTrackedFiles`), not after a
  review round, a task id or a person (`Review76Tests`, `QaClassifier81Tests`, `Probe`). A new
  file named that way is BLOCKING; the reviewer's and tester's probes are moved into the test file
  of the behaviour before the merge.
- Setup repeated across test files (temporary folders, fake runners, sample JSON) goes into a
  shared fixture or builder. A new copy of existing setup is BLOCKING.
- Each test checks one behaviour and says why it fails.

## 5. Readability

- Public names say what a thing does; no abbreviations that only the author knows.
- A comment explains *why*, not *what*; a rule copied from a security report names the risk it
  closes.
- Someone new to the code can find the entry point of the change from the task description.

## 6. Boy-scout

- The code the diff touches is at least as clean as before. Small clean-ups in the touched code
  are welcome; a large clean-up is a FOLLOW-UP task, not part of a fix.

## Report format

```
Structural review <branch> <commit>: PASS | CHANGES
BLOCKING
- path/File.cs:120 grows ShellClassifier (1077 lines) with the wildcard rules; move them to ShellWildcards.
FOLLOW-UP
- tests/.../Review76LinksTests.cs: setup copied from ShellLinksTests; extract a fixture.
```
