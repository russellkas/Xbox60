# Xbox60

[**Download Xbox60 3.2 for Windows x64**](https://github.com/russellkas/Xbox60/releases/download/v3.2.0/Xbox60-3.2-EN.exe) · [Release notes and SHA-256](https://github.com/russellkas/Xbox60/releases/tag/v3.2.0) · [Report a playback issue](https://github.com/russellkas/Xbox60/issues/new?template=playback.md)

The executable is unsigned. You can also [build it from source](#build).

**Watch an Xbox capture feed on a Windows PC and compare original frames with real-time motion interpolation.** Xbox60 targets a 60 Hz display when the game produces about 30 distinct frames per second. It runs locally on the PC. Your controller stays connected to the console.

**3.2 · Experimental · Windows x64 · Direct3D 11 · C# and HLSL**

The biggest trade-off is latency. The default USB timing mode schedules video two display ticks behind the input, about 33 ms at 60 Hz, to get the next frame for interpolation. Use **Original** when response time matters most. The console's rendering rate does not change.

## Try it

1. Launch `Xbox60-3.2-EN.exe` or your local build. Select **Motion test** to check rendering without a console or a capture card.
2. Connect the console's HDMI output to your capture card and plug the card into the PC. Choose one path below.
3. Start with **30 → 60 FPS** and **720p**. Pan slowly across a fence or a lamppost. Switch to **Original** with **M** and repeat the same pan.
4. Press **H** for statistics. **Esc** returns to the launcher.

| Source | Setup | Audio |
| --- | --- | --- |
| Direct USB | Close PotPlayer first. This build only selects the tested UVC device with VID `345F` and PID `2130`. It accepts YUY2 or BGRA8. | One enabled input matching `USB3.0 Audio` is required. Audio goes to the Windows playback device. Press **S** to toggle or retry. |
| PotPlayer window | Select the card in PotPlayer. Leave one window open, visible and unminimized. Choose **PotPlayer window** in Xbox60. Try this path for other cards. | PotPlayer handles audio. |

The direct path targets a 1080p60 capture stream. It does not automatically choose a webcam or the default microphone. If audio is missing, check both the USB input level and the playback volume in Windows. The player leaves those settings alone.

## Build

Use 64-bit Windows with a Direct3D 11 GPU, .NET Framework 4.8, a .NET SDK on `PATH` and a Windows SDK containing x64 `fxc.exe` and `Windows.winmd`. The build script searches the standard Windows Kits installation. The tested SDK combination is .NET SDK 10.0.201 and Windows SDK 10.0.22621.0.

Run these commands in PowerShell from the project directory.

```powershell
.\build.cmd
.\build.cmd test
.\Xbox60.exe
```

The build embeds the compiled shaders in one executable. The test command runs the latency meter against synthetic timestamps, including a two-hour simulation, a sustained 100 ms increase, a missing timestamp and a reset. It does not open a capture device.

## Controls

| Key | Action |
| --- | --- |
| M | Cycle between 30 → 60, Original and Auto. Auto looks for repeated frames. |
| Q | Switch processing resolution. USB offers 720p or 1080p. Window capture offers 540p or 720p. |
| T | Toggle the two-tick USB timing mode during interpolation. |
| A / B | Toggle smoothing / switch between adaptive motion and camera-only motion. |
| G / V | Toggle HUD protection / adaptive edge handling. |
| H / L | Toggle statistics / restart the latency measurement. |
| S / C | Toggle or retry USB audio / cycle PotPlayer cropping. |
| F or F11 / Esc | Toggle fullscreen / return to the launcher. |

## Read the overlay

- **Input** includes duplicates. **Output** counts displayed source and generated frames, excluding player repeats. The counter cannot establish the game's native frame rate. **>25 ms** counts long intervals between presentations.
- **Video latency** estimates the age of the image from the Windows capture timestamp to submission for presentation. Intermediate frames use a weighted time between their two source frames. **In player** starts at delivery to Xbox60. For window capture, the upstream PotPlayer delay is outside the measurement.
- **Change** compares the current one-second median to a fixed baseline. The first two seconds warm up the player. The next five medians establish the baseline. A sustained increase of 33 ms or more for three samples turns the strip orange. Compare readings in the same mode. Mode, quality, timing and crop changes reset the measurement.

These readings exclude controller input, console rendering, time before the source timestamp and display scanout. Source timestamps can drift. Measuring button-to-screen response requires a separate physical test.

## Help improve Xbox60

[Open a playback report](https://github.com/russellkas/Xbox60/issues/new?template=playback.md) or propose a focused pull request. Three things are especially useful right now.

1. **Reduce latency without adding stutter.** Compare both timing settings in the same scene. Report repeats, long frames and latency at startup and after 20 minutes.
2. **Improve object edges.** Try a turn past a moving car, a narrow pole or a character silhouette. Compare **B**, **G** and **V** one at a time. Look for halos and double images when the background becomes visible.
3. **Support more capture cards.** Share the card model and video format. A device picker should let the user explicitly select video and audio inputs and avoid opening unrelated devices.

| Code | Where to start |
| --- | --- |
| Capture, USB audio and mute detection | [Usb.cs](Usb.cs), [AudioStatus.cs](AudioStatus.cs) |
| Frame selection, pacing and interpolation scheduling | [Engine.cs](Engine.cs) |
| Motion estimation, warping and edge handling | [Flow.hlsl](Flow.hlsl) |
| Rendering and window capture | [Graphics.cs](Graphics.cs) |
| Latency statistics and tests | [Latency.cs](Latency.cs), [tests/TestMeter.cs](tests/TestMeter.cs) |
| Launcher and keyboard controls | [App.cs](App.cs) |

This is an independent experimental player. It includes no games, console software or capture drivers.

## License

Xbox60 is available under the [MIT License](LICENSE), including the source and executable for [v3.2.0](https://github.com/russellkas/Xbox60/releases/tag/v3.2.0). You can modify, share and sell your own builds. Keep the copyright and permission notice with copies or substantial portions of the software.
