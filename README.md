<img src="assets/logo.svg" width="72" alt="Padline logo">

# Padline

A simple open source soundboard for Windows. Play sounds into your microphone in Discord and games, with no virtual cable needed. Both you and the people you talk to hear them.

![Padline window](screenshot.png)

## Features

- Drop audio files into the window and click a tile to play or stop a sound.
- Trim a sound: right-click → **Trim**, then drag the edges on the waveform or type an exact time. The file itself is not changed.
- Right-click a tile for its hotkey, volume, category, favorites and renaming (also F2).
- Separate volume for the microphone and for yourself.
- Dark, light or system theme, and five accent colors.
- English and Ukrainian interface, keyboard control, scaling up to 150%.

![Trim editor](screenshot-trim.png)

## Install

1. Download `Padline-x.y.z.zip` from [Releases](https://github.com/ilka90/padline/releases) and unzip the whole folder. "Source code" does not contain the program.
2. Run `Padline.exe`.

Padline is not digitally signed, so Windows may show a warning. To switch the language, open Settings (**Налаштування**) → Language (**Мова**).

## Let others hear your sounds

1. Open Settings, choose your microphone and press **Connect**.
2. Confirm the Windows prompt. Sound in all apps stops for a few seconds.
3. Keep the same microphone selected in Discord or your game.

Not heard in Discord? Press **Test the microphone** in Settings: Padline shows whether the sounds arrive and lets you copy a report. If you connected the microphone with version 0.1.0, press **Update** first.

Padline adds its own audio effect (`apo/`) to the microphone. The effect passes your voice through and records nothing. **Disconnect from the microphone** restores the previous settings; do this before deleting Padline.

The effect is not signed by Microsoft. It has been tested on Windows 11 with a built-in Intel Smart Sound microphone and may not load on other systems. In that case you can use [VB-CABLE](https://vb-audio.com/Cable/): Padline finds it by itself, and in Discord you choose the microphone **CABLE Output**.

The same from the command line: `install.ps1` without parameters only shows what would change.

## Build

The compiler that ships with Windows builds the program:

    powershell -ExecutionPolicy Bypass -File apo\build.ps1   # the effect; needs g++ for x64, for example w64devkit
    powershell -ExecutionPolicy Bypass -File build.ps1

The result is `dist\Padline.exe`. Silent self-test:

    .\dist\Padline.exe --selftest log.txt C:\Windows\Media\Alarm01.wav

## Code

- `src/Audio.cs`: decoding, mixer, WASAPI
- `src/MainWindow.cs`, `src/*.xaml`: interface
- `src/MicEffect.cs`, `apo/`: the microphone effect and its test
- `src/TrimDialog.cs`, `src/WaveView.cs`: trimming
- `src/Theme.cs`, `src/Theme.xaml`: themes and colors
- `src/Model.cs`: library, settings, translations
- `assets/`: logo and the script that draws the icon

The library is stored in `%APPDATA%\Padline`. Audio files are not copied: Padline remembers where they are.

## License

[MIT](LICENSE)
