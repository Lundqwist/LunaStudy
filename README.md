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
- New research is a Markdown file you import, or a zip of it with images: see [docs/FORMAT.md](docs/FORMAT.md).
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
Without Ollama the program uses the questions built from the research files. Nothing leaves your computer.

## Build

Needs the .NET 10 SDK and the WebView2 runtime (part of Windows 11).

```powershell
dotnet test
dotnet publish src/LunaStudy -c Release -r win-x64 --self-contained -o publish
```

Progress and imported research are kept in `%APPDATA%\LunaStudy`.

## Build for Android

The Android app (Android 10 or later) has the same screens. It is not part of `LunaStudy.slnx`, so the
commands above need no Android tools. It needs the .NET `maui-android` workload, the Android SDK and the JDK
in Android Studio; the script has parameters for other places.

```powershell
dotnet workload install maui-android
./scripts/build-android.ps1
```

The script prints the path of the signed APK. It is signed with the build tools' standard key on the PC that
built it. An APK built on another PC has another key, so Android refuses it as an update. Uninstalling first
erases progress and imported research.

On Android the app is in test-only mode unless Ollama answers on the same device. Research files are chosen
with the system's file picker, so the app asks for no access to storage.

## Disclaimer

The questions are written for practice. They are not real exam questions, and LunaStudy is not affiliated
with Microsoft.

## License

Copyright (c) 2026 Bjarne Lundqwist. All rights reserved, including the logo.
The Raleway font is under the SIL Open Font License ([OFL.txt](src/LunaStudy.UI/wwwroot/fonts/OFL.txt)).
