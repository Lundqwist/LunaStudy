# LunaStudy

A small study program for Windows and Android for certification exams, starting with Microsoft AZ-900 (Azure Fundamentals).

## How it works

- Random questions in sessions of 10 to 50, spread over the exam areas by their weight.
- Every session is a new draw: no session has the same set of questions as an earlier one.
- A research file can divide its questions into batteries. "Test on" draws from one battery or from all
  questions. A battery uses only the questions in the file.
- A wrong answer is explained at once: why your choice is wrong and what the right answer is.
- Every question has one extra answer that is ridiculously made up.
- Every session gets a score and a rank. 90 % is needed to pass.
- You are ready after 3 sessions (or 2, your choice) at 90 % or more. "Count passes" chooses how they are
  counted: in total, where a failed session takes nothing away, or in a row, where it sets the count back to 0.
- Questions can be written fresh for each session by a local model in [Ollama](https://ollama.com/download).
- A model can also make a large pool of questions once, saved as question batteries to test on.
- "Use a prepared question file" on the start screen loads new research: a Markdown file, or a zip of it with
  images, see [docs/FORMAT.md](docs/FORMAT.md). A file with finished questions needs no Ollama.
- Questions can be based on graphs and pictures. Tap or click one, or press Enter on it, to enlarge it; Esc or
  "Close" goes back.

## Fresh questions with Ollama (optional)

1. Install [Ollama](https://ollama.com/download) and start it.
2. `ollama pull qwen3:14b` (about 9 GB, for a graphics card with 12 GB), or `ollama pull qwen3:8b`.
3. Start LunaStudy. It finds Ollama by itself.

Making new questions needs Ollama on the same device as LunaStudy. The home screen shows what the device can do:

- Ollama not found: test-only mode, with the steps to install it.
- Installed but not running: "Start Ollama" starts it.
- Running without a model: how to get one.
- Ready: "Questions from" chooses the model.

Tests on the questions you have work in every case.

The model writes a question, then answers it without seeing the key; questions where the two disagree
are thrown away. A small model can still be wrong, so check Microsoft Learn when something looks odd.
Without Ollama the program uses the questions built from the research files.

## Your data

Questions are made on your own computer, and your notes, files and answers stay there. Models that Ollama runs in
the cloud are not used. The app goes to the internet only to fetch the web pages you ask for, and to open links you
click. Those sites see the visit, as with any browser.

## Making question batteries (needs Ollama)

"Make question batteries" on the start screen goes through all the notes of the chosen research, statement by
statement, in up to 3 passes that ask different kinds of questions. No new pass is started once there are 300 new
questions. How many there are in the end depends on the text: a short text gives fewer.

- A long text can take a long while. The work is saved after each round, so it can be stopped, or the app closed,
  and continued later. Keep the app open and in front while it works.
- When it is done, or with what is ready after a stop, "Save" writes a research file with the new questions divided
  into batteries. The same title in LunaStudy gets the new version, and your progress is kept.
- The result lists the statements that gave no question.

## New research from web pages and files (needs Ollama)

"New research" on the start screen makes questions from your own sources. It is shown when Ollama is ready.

1. Give it a title. A research file with the same title in LunaStudy is replaced when you save.
2. Add web addresses, one per line, and files, or both.
3. "Get the text" reads them and lists each with its length. A source that fails is shown with the reason and is left
   out. Nothing is made up in its place.
4. Each source can be opened to choose which of its parts get questions. All the text stays in the notes. Parts
   under headings such as "References" or "Credits" are not ticked from the start.
5. "Make questions" goes on as described above, from the ticked parts.

- Web pages: HTML, plain text, Markdown and PDF, up to 10 MB each. Pages that need a login or are built by scripts
  give no text. No links are followed.
- Files: .md, .markdown, .txt, .html, .htm, .pdf and .docx. Scanned pages hold pictures of text, which are not read.
- Under about 20,000 characters in all, the text may not be enough for 300 questions.
- Web pages may be protected by copyright. Saved research files hold their text, so keep them for your own studies.

## Build

Needs the .NET 10 SDK and the WebView2 runtime (part of Windows 11).

```powershell
dotnet test
dotnet publish src/LunaStudy -c Release -r win-x64 --self-contained -o publish
```

Progress and imported research are kept in `%APPDATA%\LunaStudy`.
"Remove research" in the settings removes research you have loaded, with its progress. AZ-900 came with the app and stays.

## Build for Android

The Android app (Android 10 or later) has the same screens for taking tests. It is not part of `LunaStudy.slnx`, so the
commands above need no Android tools. It needs the .NET `maui-android` workload, the Android SDK and the JDK
in Android Studio; the script has parameters for other places.

```powershell
dotnet workload install maui-android
./scripts/build-android.ps1
```

The script prints the path of the signed APK. It is signed with the build tools' standard key on the PC that
built it. An APK built on another PC has another key, so Android refuses it as an update. Uninstalling first
erases progress and imported research.

The Android app is only for taking tests: research and questions are made in the Windows app, and Ollama is never
used on Android. Files with questions are chosen with the system's file picker, so the app asks for no access to storage.

## Disclaimer

The questions are written for practice. They are not real exam questions, and LunaStudy is not affiliated
with Microsoft.

## License

Copyright (c) 2026 Bjarne Lundqwist. All rights reserved, including the logo.
The Raleway font is under the SIL Open Font License ([OFL.txt](src/LunaStudy.UI/wwwroot/fonts/OFL.txt)).

Libraries used:

- [AngleSharp](https://www.nuget.org/packages/AngleSharp) reads web pages: MIT License.
- [PdfPig](https://www.nuget.org/packages/PdfPig) reads PDF files: Apache License 2.0.
- [Open XML SDK](https://www.nuget.org/packages/DocumentFormat.OpenXml) reads Word files: MIT License.
