# Research file format

LunaStudy studies from Markdown files. Load one with **Use a prepared question file** on the start screen. A
file with finished questions needs no Ollama. If the title is already there, the app asks before it replaces
that research. [`research/AZ-900.md`](../research/AZ-900.md) is a full example of notes, and there is a short
[example with finished questions](#example-with-two-batteries) below. Research with images is one zip file,
see [Images](#images).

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

## The file

- Save it as UTF-8, with or without a byte order mark (UTF-16 with one also works). A file in an older
  encoding, such as ANSI or Windows-1252, loads with letters like å, ä and ö broken.
- Any line endings. A line can be as long as you like, and a `.md` file has no size limit of its own. For
  zips, see [Images](#images).
- The file needs at least one topic with notes, or one question that is not skipped.

## Headings and notes

- `#` is the title. The first one counts; without one the file name is the title. Progress is saved per title.
  Titles that differ only in upper and lower case are the same research.
- Text between the title and the first `##` is an introduction, for source links and the like.
- `##` is an exam area. The percentage, such as `(40%)` or `(12.5%)` with a dot, sets how much of a session it
  gets; without one, the area weighs 1, so either give all areas a percentage or none. A second `##` with the
  same name continues the first one, and the first percentage counts.
- `###` is a topic. Put notes, terms and questions under it. Notes come before the first question. Without
  `##` and `###`, questions go to an area and topic called "General".
- `Questions: none` on the line straight after a `###` heading, with no blank line between, means that no
  questions are made from that topic's notes and terms, as for a list of references. Finished questions under it
  are still asked.
- A line in the notes or introduction that starts with `#` would be read as a heading, also inside a code
  block. Put a backslash before it: `\# not a heading`. One backslash is removed when the file is read, so
  write `\\# x` to keep `\# x`.
- A term is a line `- **Term**: a definition`, not indented. Term questions need at least three different
  terms in the same exam area.

## Questions

A question starts with `####` and a space (`Q:` is optional) and ends at the next heading.

- The text can go on over several lines, up to the first option. They are joined with a space.
- An option is a line that starts with `- [x]` (right) or `- [ ]` (wrong), **not indented**, with the whole
  option on that line. `*` works as `-`. A second line of an option is dropped without a message.
- An indented list line under an option is the reason shown when that option is chosen wrongly. One line; an
  indented `- [x]` is read as a reason, not as an option.
- A question needs at least two options, at least one `[x]` and at least one `[ ]`.
- Several `[x]` make a "Choose 2 answers" question (or 3, and so on). All of them, and no other, must be
  chosen. The app adds one made-up wrong option to every question, so do not write one.
- `>` lines are the explanation. Several are joined with a space.
- `Battery:` and `Written by:` are optional lines, after the options and the explanation. `Written by:`
  names the model that wrote the question.
- No backslashes are needed in questions, options, reasons or explanations: `#`, `[`, `*` and `\` are shown as
  they are. Markdown such as `**bold**` or `` `code` `` is not formatted there, so leave it out.
- Any other line after the first option is ignored, apart from [image lines](#images).

## Batteries

`Battery: Networks` puts a question in the battery "Networks". Any name works; upper and lower case make
different batteries, and numbers sort as numbers ("Battery 9" before "Battery 10"). "Test on" under Settings
draws from one battery. Questions without the line are only in "All questions". No two sessions have the same
set of questions, so a battery no larger than "Questions per session" (30 unless changed) gives only one
session.

## Skipped and repeated questions

- A question is skipped if it has fewer than two options, no `[x]` or no `[ ]`, or an image that is missing or
  broken. The app says how many and why, with line numbers; Settings lists them all.
- Two questions with the same text and the same right answers (and images) are one question, asked once. This
  is exact, also for upper and lower case. Different wrong options or explanations do not make them differ.
- Progress for a question is kept when a file is replaced, as long as its text, right answers and images are
  unchanged.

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
- In research made by the app, the line after an image in the notes is `Image source:` with its address or file name,
  and a drawing may then have a line `Text in the image:` with its words. Both are ordinary lines of notes.
- Types: png, jpg, gif, webp and svg, told by both the file ending and the content.
- The path is relative to the `.md` file, with `/` between folders. It cannot lead out of that folder, and
  addresses such as `https:` or `data:` are not fetched.

Zip the `.md` together with its images, and load the zip:

```
exam.zip
  exam.md
  images/sales.png
```

- A zip holds exactly one `.md`, at the top or in a single folder. Hidden files and `__MACOSX` do not count.
- An image can be at most 10 MB, and what is used from the zip at most 100 MB unpacked.
- A path cannot hold `\ : < > " | ? *`, and no folder or file in it can end with a dot or a space or have a
  name Windows reserves, such as `CON`. Two images whose names differ only in upper and lower case are not
  accepted.
- A question with an image that is missing or broken is skipped, and the app says which line. A plain `.md`
  with image lines has no images to show, so the same happens there.
- Two questions with the same text and answers but different images are different questions. Renaming an
  image file does not change the question.

## Example with two batteries

```markdown
# Solar system quiz

## Planets (60%)

### The inner planets

#### Q: Which planet is closest to the Sun?
- [x] Mercury
- [ ] Venus
  - Venus is second from the Sun.
- [ ] Mars
> Mercury orbits closest to the Sun.
Battery: Battery 1

#### Q: Which of these planets have no moon?
- [x] Mercury
- [x] Venus
- [ ] Earth
  - The Earth has one moon.
- [ ] Mars
  - Mars has two moons.
> Only Mercury and Venus have none.
Battery: Battery 2

## Other bodies (40%)

### The Sun and the Moon

#### Q: What is the Sun?
- [x] A star
- [ ] A planet
- [ ] A moon
> The Sun makes its own light by fusion.
Battery: Battery 1

#### Q: What makes the Moon shine?
- [x] It reflects sunlight
- [ ] It burns
- [ ] It makes light by fusion
> The Moon gives no light of its own.
Battery: Battery 2
```

## What gives good questions

Write facts as full sentences, and say how similar things differ. The model may only use what the notes say.
Without Ollama, the terms and your own questions are what gets asked.
