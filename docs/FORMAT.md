# Research file format

LunaStudy studies from Markdown files. Import one with **Import research (.md)**. A file with the same
title as an existing one replaces it. [`research/AZ-900.md`](../research/AZ-900.md) is a full example.

## Layout

```markdown
# Exam title

## Exam area (40%)

### Topic

Free text and lists. The local model writes questions from these notes.

- **Term**: a definition. Each such line also becomes a built-in question.

#### Q: A question you wrote yourself?
- [x] The right answer
- [ ] A wrong answer
  - Why this one is wrong.
- [ ] Another wrong answer
  - Why this one is wrong.
> Why the right answer is right.
Battery: Battery 1
Written by: qwen3:14b
```

## Rules

- `#` is the title. Progress is saved per title. Text between the title and the first `##` is an
  introduction, for source links and the like.
- `##` is an exam area. The percentage sets how much of a session it gets; without one, areas are equal.
  A second `##` with the same name continues the first one, and the first percentage counts.
- `###` is a topic. Put notes, terms and questions under it. Notes come before the first question.
- A question needs at least one `[x]` and at least one `[ ]`. Several `[x]` make a "choose 2" question.
- `Battery:` and `Written by:` are optional lines at the end of a question, after the options and the
  `>` explanation. The first puts the question in a battery, the second names the model that wrote it.
- A line in the notes or introduction that starts with `#` would be read as a heading. Put a backslash
  before it: `\# not a heading`. One backslash is removed when the file is read, so write `\\# x` to
  keep `\# x`.
- Question, option, reason and explanation texts are one line each.
- Term questions need at least three terms in the same exam area.
- Questions that break these rules are skipped, and the app says which line.

## What gives good questions

Write facts as full sentences, and say how similar things differ. The model may only use what the notes say.
Without Ollama, the terms and your own questions are what gets asked.
