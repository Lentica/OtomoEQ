# OtomoEQ

**A companion app for Equalizer APO: automatic EQ profiles for every game and program on Windows.**

OtomoEQ switches your equalizer when you switch programs: one sound for your shooter, another for music, and back to normal
when you're done. It works on top of [Equalizer APO](https://sourceforge.net/projects/equalizerapo/) and can also clean up
background noise on your microphone.

[![Latest release](https://img.shields.io/github/v/release/Lentica/OtomoEQ)](https://github.com/Lentica/OtomoEQ/releases/latest)
[![License: GPL v3](https://img.shields.io/github/license/Lentica/OtomoEQ)](LICENSE)

**[Download OtomoEQ for Windows](https://github.com/Lentica/OtomoEQ/releases/latest/download/OtomoEQ-Setup.exe)** ·
[Getting started](#getting-started) · [Features](#features) · [Troubleshooting](#troubleshooting)

![The OtomoEQ editor with a profile for Counter-Strike 2, showing the EQ curve and a slider row for each band](docs/images/editor.png)

## What's in the name

*Otomo* (お供) is Japanese for "companion". OtomoEQ is a companion app to Equalizer APO: Equalizer APO does the sound, and
OtomoEQ picks the right profile for it. It also follows you from game to game. It used to be called AppEQ.

## Highlights

- **Switches by itself.** Each profile is tied to one or more programs and turns on when you use them.
- **Finds your games.** Scan your PC and give games profiles in a few clicks.
- **Easy to edit.** Drag the curve, use the sliders or type exact values, and hear changes as you make them.
- **Noise suppression per profile.** RNNoise cleans up your microphone only when you want it.
- **Easy to share.** Export profiles to a small file that leaves out your devices and folders.
- **Keeps your own setup.** Your existing Equalizer APO settings, such as headphone corrections, stay in place underneath.
- **One switch for everything.** Turn all of OtomoEQ's EQ off and keep only your own settings.
- **Light on your PC.** Close to no CPU use in the background, no account and no extra services. See
  [the numbers](#light-on-resources).
- **Free and open source.**

## Requirements

- 64-bit Windows 10 or 11
- Equalizer APO 1.4.2 or newer. The installer includes it and adds it if needed.

## Getting started

### 1. Install

1. [Download `OtomoEQ-Setup.exe`](https://github.com/Lentica/OtomoEQ/releases/latest/download/OtomoEQ-Setup.exe) and run it. The
   installer isn't signed, so Windows may show a warning first.
2. If Equalizer APO is missing or older than 1.4.2, its installer opens too. When its **Device Selector** appears, tick the
   headphones or speakers you use, and your microphone if you want noise suppression.
3. If Equalizer APO asks you to restart, finish OtomoEQ's setup first, then restart.

OtomoEQ then lives in the system tray, near the clock. Double-click its icon to open the editor.

### 2. Make your first profile

1. Click **Scan for games**, tick a game and click **Add**. For any other program, click **Add profile**, then
   **Add program**.
2. Select the new profile and shape the sound: double-click the graph to add a band, then drag its point.
3. Start the game. A short note confirms that the profile is on.

There's no Save button: changes are heard and saved as you make them.

### 3. Start it with Windows

Right-click the tray icon and choose **Start with Windows**.

## Features

### Automatic switching

A profile turns on when its program comes to the front. It stays on until that program closes or you switch to another
program that has a profile, so checking your browser mid-game doesn't change your sound. Everything else uses the
**Default** profile.

The editor marks the profile in use as **Active** and tells you why. A short note also appears on screen when the profile
changes:

<img src="docs/images/toast.png" width="175" alt="On-screen note: Counter-Strike 2, EQ profile active">

It never takes focus or clicks away from your game. You can turn it off in the tray menu, where you can also pick a profile by
hand. **Switch automatically** goes back to normal.

### Scan for games

<img src="docs/images/scan.png" width="500" alt="Scan window listing games with their program names and launchers">

OtomoEQ looks for games from Steam, Epic, GOG, Ubisoft, EA, Riot and Xbox, plus games Windows has seen you play. Give each one
its own profile, or add several to the same one. If a game is missing, use **Scan a folder**.

> Epic, GOG, Riot and Xbox haven't been tested with real installs yet. If one isn't found, please
> [open an issue](https://github.com/Lentica/OtomoEQ/issues).

### The EQ editor

| To do this | Do this |
|---|---|
| Add a band | Double-click the graph, or click **Add band** |
| Change frequency and gain | Drag the band's point |
| Change the width (Q) | Scroll over the point, or use the Q slider |
| Set exact values | Type them in the boxes; gain can go beyond the slider's ±12 dB |
| Remove a band | Right-click its point, or click ✕ |
| Start over | **Flatten** sets all gains to 0 and **Clear** removes all bands; both can be undone until your next edit |

- **Band types:** a *peak* changes the area around one frequency. A *low shelf* changes everything below it, and a *high shelf*
  everything above.
- **Hear this profile while editing** plays the selected profile while you're in the editor. Your game gets its own profile
  back as soon as you return to it.
- **Outputs** limits a profile to certain headphones or speakers.
- **Volume** lowers the sound automatically to make room for boosts, which prevents distortion.
- **Extra EQ file** adds one of your own Equalizer APO files to a profile. It isn't drawn in the graph or counted in the
  automatic volume.

### Labels on the graph

Not sure which frequency does what? The graph can name the **tone ranges**, from sub-bass to treble, or show where typical
**game sounds** are:

![The graph with colored bars for footsteps, gunshots, voices, explosions and reloads](docs/images/game-sounds.png)

The solid part of each bar is where a sound is usually strongest. These are rough guides: sounds overlap and differ from game
to game.

### Tune from game sound (experimental)

<img src="docs/images/tune.png" width="560" alt="Tuning window comparing footsteps with gunshots and suggesting bands">

*Example made with generated sounds.*

This compares a sound you want to hear, such as footsteps, with one that covers it, and suggests bands that favor the first:

1. Join a custom match, and turn off music and voice chat.
2. In the editor, click **Tune from game sound** and leave that window open.
3. In the game, press **Ctrl+Alt+1**, walk around, and press it again to stop.
4. Press **Ctrl+Alt+2**, fire your weapon, and press it again to stop.
5. Go back to OtomoEQ, look at the result and click **Use these bands**.

To hear quiet steps when nobody is shooting, choose **Background noise** as the second sound. It needs no second recording.

**Limits:** it can miss very quiet steps, such as crouch walking, and an EQ can't separate sounds that use the same
frequencies. It records everything your default output plays. Recordings stay in memory unless you save one.

### Microphone noise suppression

Tick **Suppress background noise** in a profile and choose your microphone. RNNoise then filters it while that profile is
active. For it to work:

- Your microphone must be ticked in Equalizer APO's Device Selector and set to 48000 Hz in Windows.
- In Discord, turn off its own noise suppression so the two don't stack. Also turn off **Bypass System Audio Input
  Processing** under Voice & Video, or Discord skips Equalizer APO entirely.

It adds about 30 ms of delay to your voice, and each profile or EQ change drops about 30 ms of it. All profiles share one
microphone.

### Import and export

**Export** saves one or all profiles to an `.otomoeq` file, and **Import** adds them on another PC. The file holds profile names,
program names, bands and volume. It leaves out your devices, folders, extra EQ files and microphone settings.

An imported profile works with its game right away, unless another profile of yours already uses that game. Files exported by
AppEQ (`.appeq`) work too.

### Turn the EQ on or off

**EQ on**, at the top of the editor and in the tray menu, switches all of OtomoEQ's EQ off and on. **Ctrl+Alt+B** does the same,
also from inside a game, and you can change that hotkey in the editor. The setting stays as you left it after a restart.

Your own Equalizer APO settings, such as headphone corrections, keep working while it's off. Microphone noise suppression isn't
affected either.

### Light on resources

OtomoEQ only decides which EQ should be on. Equalizer APO applies it inside Windows' own audio system, so there's no virtual
sound card and no second audio program running alongside your game.

- **CPU:** no measurable use over 40 seconds in the background. It does a little work when you switch programs or edit a
  profile.
- **Memory:** about 60 MB in the tray after a fresh start. Opening the editor raises that, to 150 MB in one longer session, and
  it may stay higher until you restart OtomoEQ.
- **Noise suppression:** RNNoise runs only while a profile that uses it is active. When it's off, the filter isn't loaded.
- **Nothing extra:** no account and no background service of its own.

*Measured on a Ryzen 5 5600. The EQ and noise suppression run in Windows' audio process, so their own small
cost isn't included.*

## Troubleshooting

**I don't hear any difference.**
Your output is probably not ticked in Equalizer APO. OtomoEQ's tray menu shows a warning with a shortcut when none are. After
ticking one, restart your PC if Device Selector asks for it. Also check that
**EQ on** is ticked.

**The wrong profile is on.**
The editor's top left corner says which profile is active and why. If you picked one by hand, choose **Switch automatically** in
the tray menu.

**Noise suppression does nothing.**
Go through the [microphone checklist](#microphone-noise-suppression). Discord's bypass setting is the most common cause.

**I don't see the on-screen note in my game.**
Games in exclusive full screen usually cover it. Try borderless mode.

**Does OtomoEQ touch my games?**
No. It only checks which program is in front and whether it's still running. The EQ is applied by Equalizer APO in Windows'
audio system.

Something else? [Open an issue](https://github.com/Lentica/OtomoEQ/issues).

## Updating and uninstalling

**To update,** run the newer installer over the old version. Your profiles are kept.

**Coming from AppEQ?** Just run the OtomoEQ installer. It carries over your profiles and the Start with Windows setting, then
removes AppEQ.

**To uninstall,** use Windows Settings > Apps. It asks whether to keep your profiles and leaves Equalizer APO installed.

## What it changes on your PC

- It adds a marked block to the end of Equalizer APO's `config.txt`, after copying the original to
  `OtomoEQ\config.backup.txt`.
- It keeps its files in an `OtomoEQ` folder next to `config.txt`. Your profiles are in `profiles.json` there. You can also edit
  that file by hand; saving it applies it right away.

**Remove from Equalizer APO and quit** in the tray menu takes the block out again and keeps your profiles.

## Building from source

You need the .NET 10 SDK and Inno Setup 6.

```powershell
powershell -ExecutionPolicy Bypass -File installer\build.ps1
```

The first build downloads Equalizer APO and the RNNoise plugin into `installer\redist` and checks them against known
checksums. To run the tests:

```powershell
dotnet run --project tests/OtomoEQ.Tests
dotnet run --project tests/OtomoEQ.UiTests
```

## License and credits

Copyright (C) 2026 Lentica. OtomoEQ is free software under the [GNU General Public License, version 3](LICENSE), and comes with
no warranty.

It relies on [Equalizer APO](https://sourceforge.net/projects/equalizerapo/) and the
[RNNoise plugin](https://github.com/werman/noise-suppression-for-voice) by werman. The programs bundled in the installer have
their own licenses, listed in [THIRD-PARTY.txt](installer/THIRD-PARTY.txt).
