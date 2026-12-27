# Research file format

LunaStudy studies from Markdown files. Import one with **Import research (.md, .zip)**. A file with the same
title as an existing one replaces it. [`research/AZ-900.md`](../research/AZ-900.md) is a full example.
Research with images is one zip file, see [Images](#images).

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

## Images

A question or the notes can show images. An image is a line of its own with the usual Markdown:

```markdown
#### Q: In which month were sales highest?
![Bar chart of sales per month](images/sales.png)
- [x] May
- [ ] June
> The bar for May is the tallest.
```

- In a question, put image lines between the question text and the first option. Several are allowed.
- The text in `[ ]` describes the image. It must not give the answer away: write "Bar chart of sales per
  month", not "Chart showing that sales peak in May". Put a backslash before a `]` in it.
- An image line in the notes stays part of the notes. Images in the introduction are not read.
- Types: png, jpg, gif, webp and svg, told by both the file ending and the content.
- The path is relative to the `.md` file, with `/` between folders. It cannot lead out of that folder, and
  addresses such as `https:` or `data:` are not fetched.

Zip the `.md` together with its images, and import the zip:

```
exam.zip
  exam.md
  images/sales.png
```

- A zip holds exactly one `.md`, at the top or in a single folder.
- An image can be at most 10 MB, and what is used from the zip at most 100 MB unpacked.
- A question with an image that is missing or broken is skipped, and the app says which line. A plain `.md`
  with image lines has no images to show, so the same happens there.
- Two questions with the same text and answers but different images are different questions. Renaming an
  image file does not change the question.

## What gives good questions

Write facts as full sentences, and say how similar things differ. The model may only use what the notes say.
Without Ollama, the terms and your own questions are what gets asked.
