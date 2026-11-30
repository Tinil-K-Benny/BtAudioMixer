# Bluetooth Audio Mixer

Mix your **phone's Bluetooth audio** and your **PC's system audio** into a single stream, each with its own independent volume, and send the blend to your real Bluetooth headphones — so nothing on your phone ever mutes what's playing on your PC, and nothing on your PC ever mutes your phone.

<p align="center">
  <img src="docs/images/demo.gif" alt="Phone and PC audio both live in the mixer, each with its own level meter and volume" width="420">
</p>

**Earbuds without multipoint?** Pair them to your PC only. Your phone plays through the PC, and both mix into the same earbuds, with a volume slider and mute for each. Windows 10 (2004+) and 11, free and open source.

[**Download the latest release**](https://github.com/Tinil-K-Benny/BtAudioMixer/releases/latest)

<p align="center">
  <img src="docs/images/mixer-live.png" alt="Mixer tab while mixing" width="300">
  <img src="docs/images/settings.png" alt="Settings tab with shortcuts" width="300">
  <img src="docs/images/advanced-settings.png" alt="Advanced settings window" width="300">
</p>

## Table of contents

- [The problem](#the-problem)
- [The idea](#the-idea)
- [Features](#features)
- [Requirements](#requirements)
- [How it works under the hood](#how-it-works-under-the-hood)
- [Volume, codec, latency, and buffering](#volume-codec-latency-and-buffering)
- [Performance](#performance)
- [Compatibility](#compatibility)
- [Setup](#setup)
- [Using the app](#using-the-app)
- [Troubleshooting](#troubleshooting)
- [Building from source](#building-from-source)
- [Building the installer](#building-the-installer)
- [Project structure](#project-structure)
- [Configuration and logs](#configuration-and-logs)
- [Contributing](#contributing)
- [Credits](#credits)
- [License](#license)

## The problem

Bluetooth's audio profile (A2DP) only carries **one active stream at a time**. Multipoint earbuds paired to both your phone and your PC will happily switch between them — but the moment the second source starts playing, the first one gets muted. Whatever you're doing on the PC — gaming, watching a video, on a call — a phone notification, podcast, or incoming call cuts it off, and vice versa. Anyone routinely using the same earbuds for both devices at once runs into this; gaming while waiting on a phone notification is just one common case of it.

## The idea

Bypass multipoint entirely. Connect the earbuds to the **PC only**. Bring the phone's audio **into** the PC over Bluetooth using Windows' built-in A2DP-sink support, mix it with system audio in real time — independent gain per source, soft-clipped so a loud mix never distorts — and send one combined stream out to the earbuds. From the earbuds' point of view there's only ever one source, so nothing can mute anything.

```
 PHONE ──(Bluetooth A2DP)──► AudioPlaybackConnection ──► Virtual Cable ──► capture ──┐
                                                                                      │
 PC / system audio ─────────────────────────────────────────────────────► capture ──┤
                                                                                      ▼
                                                                              ┌───────────────┐
                                                                              │     MIXER     │
                                                                              │ per-source gain│
                                                                              │  sum + soft-clip│
                                                                              └───────┬───────┘
                                                                                      ▼
                                                                          Real Bluetooth Earbuds
```

## Features

- **Independent volume** for phone audio and system audio, adjusted live while mixing, shown as a percentage next to each slider and persisted between runs.
- **Per-channel level meters** — a small bar under each volume slider shows that channel's live peak level (post-gain, post-mute) while mixing, sampled directly from the audio pipeline. Turns "is this channel even receiving audio" from a guessing game into a glance.
- **Test tone per channel** — a "Test tone" button next to "Phone lands on" and "System audio device" plays a short 440Hz tone directly to that device, independent of having a phone connected or anything else playing. Confirms the device itself accepts a render and (if mixing is already running) that the loopback capture on it is actually wired through to your output.
- **Inline device-conflict warnings** — flags it immediately, right under the device pickers, if the same device is selected for more than one role (e.g. "Phone lands on" and "Output" pointing at the same cable) — the exact class of misconfiguration behind some of the harder-to-diagnose bugs this app has had.
- **Real-time mixing** via WASAPI loopback capture on two arbitrary render devices simultaneously (not just "the" system default — each channel captures a specific device you pick), resampled to a common 48kHz/stereo float format, summed with NAudio's `MixingSampleProvider`, and soft-clipped (`tanh` saturation) so two loud sources together saturate gracefully instead of hard-clipping into harsh distortion.
- **Bluetooth phone connection built in** — no separate helper app required. Talks to `Windows.Media.Audio.AudioPlaybackConnection` directly to accept the phone's A2DP stream, with Connect/Disconnect buttons and a three-state status indicator (see [Using the app](#using-the-app)). Connecting only prepares the link — audio doesn't start flowing until you click Start Mixing, so nothing plays before you're ready for it.
- **System tray** — closing the window minimizes to tray instead of quitting; double-click the tray icon (or minimizing the window) to hide/restore; the tray context menu offers Show, Start/Stop Mixing, and Exit. Only Exit actually terminates the process.
- **Single-instance guard** — a named `Mutex` prevents a second copy from launching. Two instances would each independently grab the same WASAPI devices, and whichever won the race is what you'd actually hear — the other instance's sliders would silently control nothing you can hear. Launching a second copy just shows a message box and exits.
- **Virtual-cable detection and auto-assignment** — recognizes common virtual audio cable products (VB-CABLE, Virtual Audio Cable, Voicemeeter) by their endpoint name and warns you on startup if none is installed, since the phone's raw audio needs somewhere silent to land. On first run (i.e. while "Phone lands on"/"System audio device" haven't been set yet), it auto-selects detected cables into those roles for you — one cable found → assigned to Phone lands on (the harder constraint); two or more found → split between Phone and System — rather than making you hunt through the dropdowns yourself. Never overrides a selection you've already made.
- **Automatic default-device switching (opt-in)** — the "Set 'Phone lands on' as the Windows default output while mixing" checkbox (Settings tab) switches the Windows-wide default playback device to your virtual cable the moment you click **Start Mixing**, and restores your previous default the moment you click **Stop Mixing** (or disconnect, or close the app), so you don't have to do it by hand every session (see [Setup](#setup) step 7). It's scoped to mixing rather than the whole app session on purpose — leaving the system default hijacked while not mixing would silence every other app on your PC that just uses "the default device," not only phone audio. Requires one-time confirmation the first time you enable it, since it's a system-wide change; uses the same undocumented `IPolicyConfig` COM interface most third-party audio-switcher utilities rely on, since Windows has no public API for setting the default device. The pending restore is persisted to disk the instant the switch happens (not just held in memory) and also attempted on Windows logoff/shutdown — so if the app is ever force-killed or crashes while switched away, it self-heals and restores your real default the next time it launches, instead of leaving your PC silent until you fix it by hand.
- **Config persistence** — remembers your device selections (phone Bluetooth device, phone-lands-on device, system source, output device) and both volume levels between runs, stored as JSON under `%AppData%\BtAudioMixer\config.json`.
- **Mute toggles** for each channel, independent of its volume slider — muting sets that channel's gain to 0 without moving the slider, so your level is right there waiting when you unmute. Mute state is remembered across restarts.
- **Configurable global keyboard shortcuts** for Mute phone, Mute system, Start/Stop mixing, and phone/system volume up/down (5% per press) — set from the Settings tab, and work system-wide (even when the window isn't focused or is minimized to tray) via the Win32 `RegisterHotKey` API. Saved to disk the moment you set or clear one, so a shortcut you just bound survives even if the app is later force-killed rather than exited normally.
- **Start/stop sound cues** — a short high beep when mixing starts and a lower one when it stops, played through your output device. Handy when toggling via shortcut with the window hidden. Can be turned off in Settings.
- **Launch minimized / Start with Windows** — Settings options to start straight into the tray, and to launch automatically at sign-in. Startup uses the package's own startup task (it shows in Task Manager → Startup apps). Not the `Run` registry key: a packaged app's registry writes go to its private copy of the registry, which Windows never reads at sign-in.
- **Inline help** — hover "Phone lands on", "System audio device", or the Output box for an explanation of what each one actually controls.
- **Settings tab** — separates configuration (default-device switch, behaviour options, shortcuts) from the day-to-day Mixer tab.
- **Advanced settings** (Settings → Advanced) — output delay, buffer safety margin, volume slider maximum, shortcut volume step, reconnect timing, meter refresh and log limits, editable in the app with no file editing or rebuilding. Hover the **?** next to a setting for a description, or open **More info** for the details. Changes apply when you press **Apply**; settings marked *Needs restart* prompt to restart the app. **Back up…** / **Restore…** save and load all settings as a JSON file.
- **MMCSS thread boosting** — the audio capture/render callback threads register with Windows' Multimedia Class Scheduler Service ("Pro Audio" task, critical priority) for glitch-resistant real-time scheduling, the same mechanism Windows' own audio engine uses.
- **Buffering telemetry** — an internal ring buffer per capture channel tracks underruns and overruns and logs them, so a crackling mix leaves a diagnosable trail instead of a silent mystery.
- **Structured file logging** — every run appends timestamped `INFO`/`WARN`/`ERROR` lines to a persistent log file, independent of the in-app Activity Log (which only shows the current session, but is timestamped and color-coded by severity for quick scanning).

## Requirements

- Windows 10 version 2004+ or Windows 11 (needed for `AudioPlaybackConnection`, the API that lets Windows act as a Bluetooth A2DP sink).
- A Bluetooth adapter that supports the A2DP **Sink** role. Not all adapters do — some only support Source (sending audio out). Built-in Intel adapters are generally reliable; some cheaper USB/MediaTek combo adapters are not. If your phone's "Media audio" toggle for the PC won't stay enabled, this is the most likely cause and isn't fixable in software.
- A virtual audio cable (e.g. [VB-CABLE](https://vb-audio.com/Cable/), free) so the phone's raw audio has a silent device to land on instead of playing out loud twice.
- [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (x64) to run it. If it's missing, Windows shows a prompt with the download link on first launch. The .NET 10 SDK if building from source.
- Windows 10 SDK (for `MakeAppx.exe` / `SignTool.exe`), only needed once to register the sparse package — see [Setup](#setup).

## How it works under the hood

`AudioPlaybackConnection.OpenAsync()` — the WinRT API that accepts the phone's incoming stream — is gated behind **Package Identity** and returns `DeniedBySystem` (HRESULT `0x8007139F`) when called from a plain unpackaged `.exe`. This app registers itself as a **sparse package with an external location**, which grants Package Identity without requiring a full MSIX install or locking the app into the package store. `Program.cs` checks for Package Identity at startup (`Windows.ApplicationModel.Package.Current`) and shows a setup prompt instead of a cryptic Bluetooth error if it's missing. See [Setup](#setup) below.

Once mixing is running, `MixerEngine` opens two independent `WasapiLoopbackCapture` sessions (one per source device), each feeding a lock-free single-producer/single-consumer ring buffer (`SpscRingBuffer`) that decouples the audio driver's callback thread from the mixer's read thread. Each channel is resampled to a common format, gain-scaled (`VolumeSampleProvider`), summed via `MixingSampleProvider`, soft-clipped, and rendered to the output device with `WasapiOut` in shared mode (event-driven by default, falling back to timer-driven if event-sync `Init` fails on a given device).

Exclusive WASAPI mode was tried for the output device to stop Windows' own native Bluetooth A2DP render session from also competing for the same earbuds — it locked the device successfully but produced no audible output on the test hardware (the driver accepted the format handshake without actually rendering), a known WASAPI exclusive-mode risk. Shared mode is what reliably renders; the "raw audio leaking around the mixer" problem is instead solved by making sure the **system-wide default output device** isn't the earbuds (see step 7 in [Setup](#setup)).

## Volume, codec, latency, and buffering

- **Phone-side volume is not bypassed.** A2DP transmits audio already scaled by the *source* device's own volume level — the phone applies its own volume before encoding and sending the stream, the same as it would to a pair of wired headphones. The app's **Phone volume** slider is an *additional* gain stage on top of whatever the phone already sent, not a substitute for it. Turning the phone's own volume all the way down means no amount of app-slider gain brings it back (0 × anything is still 0); turning both up together is what the soft-clipper exists to protect against.
- **Codec negotiation (SBC / AAC / etc.) is entirely out of the app's hands.** A2DP codec selection happens between the phone and Windows' own Bluetooth stack/driver during pairing and connection, before any audio reaches this app. `Windows.Media.Audio.AudioPlaybackConnection` hands this app already-decoded PCM — there's no API surface to query or choose the codec from here, so the app can't tell you (or control) whether a given session negotiated SBC, AAC, or something else.
- **Latency:** the mixer's own target buffer is **40ms** (`MixerEngine`'s `targetLatencyMs` default), used both as the requested `WasapiOut` render latency and as the floor for each capture channel's ring buffer sizing. The actual capture ring buffer is sized to `max(devicePeriod + 20ms, devicePeriod × 3)` in `CaptureChannel` — effectively **~120ms** of headroom at default settings, larger if a given device's own default WASAPI period exceeds 40ms. This is the app's *own* processing budget, not an end-to-end measurement — total perceived latency (phone tap → your ears) also includes the Bluetooth radio/codec latency on the phone-to-PC hop, which A2DP is inherently not low-latency about (commonly 100–300ms depending on codec and hardware) and which this app has no control over. No end-to-end latency has been measured for this project; if you benchmark it, a PR to fill this in would be welcome.

## Performance

Measured with a standalone harness that drives the real `MixerEngine`/`CaptureChannel` pipeline exactly as the app does (two capture channels + mix + soft-clip + render, all routed through a virtual cable so it's silent), sampled over ~15 seconds on the hardware listed in [Compatibility](#compatibility):

- **Memory:** steady ~34MB working set for the mixing engine itself (the full WPF app adds its own baseline UI/framework overhead on top of this — not separately measured yet).
- **CPU:** effectively negligible — averaged under 0.1% of total CPU across all 16 logical cores during continuous mixing. This tracks with the architecture: MMCSS-boosted, event-driven WASAPI callbacks doing simple per-sample float math (resample, gain, sum, soft-clip) on a 48kHz stereo stream is a small amount of work per callback.
- Not measured: the full WPF app's own baseline footprint (window, tray icon, WinForms interop), and behavior under real Bluetooth/A2DP load specifically (the harness used a virtual cable as the "phone" source, not a live connection) — though the per-sample processing cost is content-independent, so it should generalize. PRs with real end-to-end numbers welcome.

## Compatibility

- **Tested hardware:** AMD Ryzen 7 7840HS (8-core/16-thread), 16GB RAM, Windows 11 Home Single Language (build 10.0.26200), MediaTek Bluetooth Adapter — notably one of the chipsets called out above as sometimes unreliable for the A2DP Sink role; it has worked for the maintainer's testing.
- **iPhone / iOS as the source device:** not verified by the maintainer. A2DP is a standard, platform-agnostic Bluetooth profile and iOS does support pairing with a PC as an audio destination in principle, so this should work the same way an Android phone does — but the exact pairing UX and reliability on iOS hasn't been tested against this app, and iOS doesn't have the same explicit "Media audio" per-device toggle that Android's Bluetooth settings expose (see [Troubleshooting](#troubleshooting)), so the failure mode if something's wrong may look different. Reports from anyone who's tried it are welcome.

## Setup

### Option A — Installer (no build tools required)

1. Download the latest `BtAudioMixer-Setup.zip` from [Releases](../../releases), and extract it anywhere.
2. Run `BtAudioMixer.Installer.exe` from the extracted folder. Windows SmartScreen will likely warn "Windows protected your PC" since the installer is self-signed rather than commercially signed — click **More info → Run anyway**. It also prompts for admin (UAC) — that's expected, needed to trust the certificate and register the app; nothing else on your system is touched.
3. Once it reports "Install Complete," continue at [step 5 below](#first-time-configuration) — don't launch it from the extracted folder, only from the Start Menu from now on.

### Option B — Build from source

1. **Install a virtual audio cable** (e.g. [VB-CABLE](https://vb-audio.com/Cable/)) if you don't already have one.
2. **Build the project** (see [Building from source](#building-from-source)). By default this produces a Debug build.
3. **Register the sparse package**, run from the repo root (a UAC prompt appears once, to install and trust a self-signed certificate — this is expected and required):
   ```powershell
   .\SparsePackage\Register-SparsePackage.ps1
   ```
   By default the script looks for `BtAudioMixer.exe` in `bin\Debug\net10.0-windows10.0.19041.0`. If you built Release instead, pass the output folder explicitly:
   ```powershell
   .\SparsePackage\Register-SparsePackage.ps1 -ExeDir "bin\Release\net10.0-windows10.0.19041.0\win-x64"
   ```
   This only needs to be run once per machine (or again after a version bump in `SparsePackage\AppxManifest.xml`) — not on every rebuild.
4. **Launch the app via Start Menu search** ("Bluetooth Audio Mixer") — not by double-clicking the `.exe` directly. Only the packaged launch path carries Package Identity; running the raw `.exe` will show a "Setup Required" prompt instead of trying (and failing) to connect.

### First-time configuration

5. **Pair your phone** with the PC as a normal Bluetooth device first, via Windows Settings.
6. In the app: pick your phone from the **Phone (Bluetooth)** dropdown and click **Connect**.
7. **Set the Windows default playback device to your virtual cable** (Settings → System → Sound → Output), or check **"Set 'Phone lands on' as the Windows default output while mixing"** in the app to have it do this automatically for you whenever you click Start Mixing (see step 8). This matters more than it sounds — the actual Bluetooth A2DP audio decode is handled by a Windows system service that follows the *system-wide default device*, not any per-app routing you set for this app specifically. If the default stays on your real speakers/earbuds, the phone's raw audio will leak straight through, bypassing the mixer and its volume sliders entirely.
8. Back in the app, set:
   - **Phone lands on** → your virtual cable
   - **System audio device** → whatever your PC normally plays through
   - **Earbuds (output)** → your real Bluetooth headphones
9. Click **Start Mixing**. Adjust the two volume sliders live.

## Using the app

- **Activity Log** at the bottom of the window shows this session's events (connection state changes, mixer start/stop, errors), timestamped and color-coded by severity (black = info, amber = warning, red = error) — it doesn't persist across restarts. For a persistent history, see [Configuration and logs](#configuration-and-logs).
- **Phone status dot** reflects app-level state, not just the raw Bluetooth connection state, since "connected" and "audible" aren't the same thing here:
  | Dot | Text | Meaning |
  |---|---|---|
  | Red | Not connected | No `AudioPlaybackConnection` prepared |
  | Orange | Prepared, not mixing | This app has a connection object and called `StartAsync()`, but that only means *our side* is ready — it's not proof the phone actually accepted a real Bluetooth media session. That only gets verified when `OpenAsync()` runs, which happens at Start Mixing |
  | Green | Connected, mixing | Audio is actually flowing through the mix — the one state that's a real, verified confirmation |
- **Connect / Disconnect** — Connect prepares the Bluetooth link but doesn't start streaming audio until you click Start Mixing (so nothing is audible in between). Disconnect closes the link immediately and stops mixing too if it was running, since a phone capture channel with no phone behind it isn't doing anything useful. **Start Mixing stays disabled until the phone is at least prepared** (orange or green status) — connect first.
- **Mute** checkboxes next to each volume slider zero that channel's gain without touching the slider position, so your last level is preserved for when you unmute. Mute state is saved, so it's still muted after a restart.
- **Level meters and Test tone** — the thin bar under each slider shows that channel's live level while mixing; "Test tone" next to each source picker plays a short 440Hz beep directly to that device so you can confirm it's wired correctly without needing a live phone or system audio playing.
- **Device-conflict warning** — a red line appears under "Audio Sources" if any two of Phone lands on / System audio device / Output are set to the same device; resolve it before starting.
- **Keyboard shortcuts** (Settings tab) — bind Mute phone, Mute system, and Start/Stop mixing to any modifier+key combination. Click **Set**, then press the combination (Esc cancels); **Clear** removes it. These are true system-wide shortcuts — they fire even when the window is minimized to tray or a different app has focus, since they're registered with Windows directly rather than only listening while the window itself has keyboard focus.
- **Audio source dropdowns lock while mixing** — Phone lands on / System audio device / Output, plus Refresh, are disabled while the mixer is running, to stop a mid-session device swap from pointing the pipeline at a device it never opened. Stop mixing to change them.
- **Stopping the mixer** tears down the phone/system capture and render pipeline. Your PC's normal audio was never routed through the mixer to begin with (loopback capture is a non-destructive tap, not a hijack), so it's unaffected either way. If you've enabled the auto default-device switch, stopping also restores your original Windows default output — and *also* disconnects the phone if it's still connected. That second part isn't optional: `AudioPlaybackConnection` has no "pause," only open or fully closed, so the instant the default device switches back, a still-open phone connection would start rendering raw, unmixed audio straight to it. Disconnecting first is what prevents that leak. You'll need to click Connect again before the next Start Mixing.
- **Closing the window** minimizes to the system tray rather than quitting — the mixer keeps running in the background. Use the tray icon's context menu (or double-click it to reopen the window) to stop mixing or fully exit.
- **Refresh** re-enumerates render devices, useful after plugging in a new virtual cable or re-pairing Bluetooth hardware without restarting the app.

## Troubleshooting

**`DeniedBySystem` / `0x8007139F` when connecting.** Almost always Package Identity — make sure you registered the sparse package and launched via Start Menu, not the raw `.exe`. If that's already right, confirm your phone's Bluetooth entry for this PC has **Media audio** enabled (Android often splits Bluetooth into separate "Phone calls" and "Media audio" toggles per device — only the calls one being on produces this exact error). See `Docs/troubleshooting_denied_by_system.md` in the maintainer's local working copy for the full debugging log, including a WinRT API lifecycle bug (`StartAsync()` must be called *before* `OpenAsync()`, not after) that also produces this same error.

**Phone's "Media audio" toggle won't stay on / reverts after a few seconds.** Usually means your Bluetooth adapter doesn't support the A2DP Sink role at the driver level — a hardware/driver limitation, not something fixable in this app. Try updating the adapter's driver first; if that doesn't help, the adapter likely can't do sink mode at all.

**Volume slider doesn't seem to change anything.** Check the Mixer section's status dot actually says "Running" — the sliders are no-ops while stopped. If it is running and still silent, make sure you don't have two copies of the app running (the single-instance guard should prevent this, but confirm via Task Manager) — with two instances, one holds the real output device and the other's sliders control a session you can't hear.

**Volume slider has no effect even though the mixer is running and it's the only instance.** Check whether the raw phone audio is bypassing the mixer entirely — see step 7 in [Setup](#setup). Windows' native Bluetooth audio handling doesn't respect per-app output routing the way most apps do; only changing the *system-wide* default output device reliably redirects it.

**System volume slider does nothing, but the phone volume slider seems to control everything.** This means the system channel is capturing silence, not that the sliders are cross-wired — each slider only controls its own channel's gain (verified in code), but a silent input scaled by any gain is still silence. The usual cause: the Windows-wide default playback device is set to your virtual cable (for the phone's sake — see step 7), but "System audio device" points at a *different* device (e.g. your real speakers) that nothing is actually routed to anymore, since most apps just play to "whatever the default is." Fix: pin whichever app produces your system audio (game, browser, music player, etc.) directly to that device via Settings → System → Sound → Volume mixer, instead of leaving it on "Default" — that keeps it landing there regardless of what the default is doing for the phone.

**System audio leaks raw/uncontrolled to your speakers after Stop Mixing, the same way phone audio used to.** Same root cause as the phone leak this app guards against, but this one the app *can't* fix for you: whatever app produces your system audio is also just following "the Windows default device," same as the phone was. Stopping the mixer restores your original default (if auto-switch is on), and the instant it does, that other app — which the app has no handle to, unlike the phone's own `AudioPlaybackConnection` it can close — immediately starts playing raw and uncontrolled on the restored device. There's no in-app fix for this one; the only real fix is the same pin described just above: give that app a fixed output device via Volume Mixer instead of leaving it on "Default," so it's never tied to what this app does with the system-wide default in either direction.

**Status still shows "Connected, mixing" after the phone's Bluetooth actually dropped** (turned off, walked out of range, etc.). Fixed — the phone status only ever tracked whether the app still held a connection *object*, not whether that connection's real state was still `Opened`. Now the app both reacts to the connection's own state-changed event and, while mixing, polls the live state every ~80ms (piggybacking on the level-meter timer) as a backup in case the event doesn't fire for every kind of drop — either path stops mixing and tears down the connection on this side the moment it notices. Note this doesn't auto-reconnect; see `ROADMAP.md`.

**Registering the sparse package fails to find `makeappx.exe` / `signtool.exe`.** Install the Windows 10 SDK component via the Visual Studio Installer (Individual Components → "Windows 10 SDK"). The script searches `C:\Program Files (x86)\Windows Kits\10\bin` for the newest versioned subfolder.

**App is already running / won't launch a second time.** That's the single-instance guard working as intended — check the system tray, the app is likely already there.

## Building from source

This repository's root **is** the `BtAudioMixer` project folder — cloning it gives you `Core/`, `UI/`, `Program.cs`, `SparsePackage/`, and the `.csproj` directly, with no top-level solution file.

```powershell
git clone <this-repo> BtAudioMixer
cd BtAudioMixer
dotnet build BtAudioMixer.csproj -c Release
```

Publish a single-file build (needs the .NET 10 Desktop Runtime installed):
```powershell
dotnet publish BtAudioMixer.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish
```
Note: a build run directly from `publish\` won't have Package Identity (see [How it works](#how-it-works-under-the-hood)) — it's useful for testing the mixer/UI, but Bluetooth connection requires the sparse-package-registered build launched via Start Menu.

## Building the installer

`Installer/` is a separate small project (`BtAudioMixer.Installer.csproj`) that end users run instead of the manual sparse-package registration steps — it copies the app to `%LocalAppData%\Programs\BtAudioMixer` and runs the same `Register-SparsePackage.ps1` logic against that location, using a bundled copy of `makeappx.exe`/`signtool.exe` (via the redistributable `Microsoft.Windows.SDK.BuildTools` NuGet package) so end users don't need the Windows SDK installed.

It also checks (via NAudio's device enumeration, same keyword match as `VirtualCableDetector`) whether a virtual cable is already present, and if not, asks before downloading VB-CABLE's real installer from `download.vb-audio.com` and launching it — with VB-CABLE's own setup window, so the user reviews and accepts *their* license themselves. Deliberately **not bundled**: freeware audio-driver vendors like VB-Audio typically license free-for-personal-use, not free-to-redistribute-inside-another-installer, so this installer only ever fetches their binary live rather than shipping a copy of it.

To build the full distributable:
```powershell
.\Build-Distribution.ps1
```
This publishes both `BtAudioMixer.exe` and `BtAudioMixer.Installer.exe` as single-file builds (they use the installed .NET 10 runtime) into `dist\` (gitignored):
```
dist/
├── BtAudioMixer.Installer.exe   ← what end users run
├── App/                          the app payload the installer copies into place
│   ├── BtAudioMixer.exe
│   └── SparsePackage/
└── Tools/                        bundled makeappx.exe / signtool.exe
```
Zip the *contents* of `dist\` (not the folder itself) and attach it to a [GitHub Release](../../releases) — that's `BtAudioMixer-Setup.zip` referenced in [Setup](#setup) above.

> **Note on the maintainer's working copy:** locally, this project folder sits alongside a `BtAudioMixer.sln` (referencing this project plus an xUnit test project, `BtAudioMixer.Core.Tests`), a `Docs/` folder with planning and debugging notes, and a folder of reference projects credited below. None of that lives inside this git repository — it's one level up in the maintainer's checkout, used for whole-solution builds and testing but not published here.

## Project structure

```
BtAudioMixer/                (repository root)
├── Core/
│   ├── Bluetooth/       AudioPlaybackConnectionManager — wraps Windows.Media.Audio.AudioPlaybackConnection
│   ├── Capture/         CaptureChannel — loopback-captures one arbitrary render device; RingBufferWaveProvider
│   ├── Mixing/          MixerEngine — mixes two capture channels with independent gain + soft clip; SoftClipSampleProvider; PeakMeterSampleProvider (level metering tap)
│   ├── Buffering/       SpscRingBuffer — lock-free buffer between a capture callback and the render pull
│   ├── Devices/         AudioDeviceRepository (enumeration), AudioDevice, VirtualCableDetector
│   ├── Diagnostics/     FileAppLogger, LatencyTelemetry (underrun/overrun tracking)
│   ├── Output/          SampleFormatConverter — resampling/channel matching to the mixer's common format
│   ├── Platform/        MmcssThreadBooster (MMCSS thread priority), DefaultAudioDeviceSwitcher (IPolicyConfig COM interop), GlobalHotKeyManager (RegisterHotKey wrapper)
│   └── AppConfiguration.cs   Persisted settings (JSON under %AppData%\BtAudioMixer)
├── UI/                  MainWindow (WPF, Mixer/Settings tabs) + tray icon (WinForms NotifyIcon), LogEntry (Activity Log model), App.xaml
├── SparsePackage/       Package-identity registration (AppxManifest.xml, Assets, Register/Unregister PowerShell scripts)
├── Installer/           BtAudioMixer.Installer.csproj — end-user setup exe (see Building the installer)
├── Program.cs           Entry point — single-instance guard + Package Identity check
├── BtAudioMixer.csproj
├── Build-Distribution.ps1   Builds the dist\ folder that ships in GitHub Releases
├── LICENSE
└── .gitignore
```

## Configuration and logs

- **Settings:** `%AppData%\BtAudioMixer\config.json` — device selections and volume levels, written on close and read on next launch.
- **Log file:** `%AppData%\BtAudioMixer\error_log.txt` — timestamped `INFO`/`WARN`/`ERROR` lines appended across runs, useful for diagnosing issues after the fact since the in-app Activity Log doesn't persist.
- Deleting `config.json` resets the app to defaults; it's recreated automatically on next save.

## Contributing

Contributions are welcome — bug reports, PRs, and testing on hardware/setups the maintainer hasn't tried are all useful, especially the open items in [Compatibility](#compatibility) and [Performance](#performance) (tested hardware list, iPhone/iOS as a source, CPU/memory numbers, screenshots or a demo clip). Open an issue or PR on this repo.

## Credits

- [NAudio](https://github.com/naudio/NAudio) — WASAPI capture/render, resampling, and mixing primitives.
- Buffering, MMCSS thread-priority, and device-enumeration patterns adapted from [WindowsDualAudioManager](https://github.com/MaheshSharan/WindowsDualAudioManager).
- `AudioPlaybackConnection` call-pattern (device selector, connect/open/start lifecycle) adapted from [AudioPlaybackConnector2](https://github.com/N0ahTM/AudioPlaybackConnector2)'s C++/WinRT implementation, ported to C#.

## License

[MIT](LICENSE) — see the `LICENSE` file. Use it, fork it, ship it.
