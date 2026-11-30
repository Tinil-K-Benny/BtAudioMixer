# Known Issues

Bugs and problems reported 2026-11-30. Feature ideas are at the bottom.
Each entry has the reported symptom, what the code shows, and a proposed fix.

---

### 1. "Start with Windows" does not work — FIXED (real cause: registry virtualization; now a package startup task)
**Actual root cause (found 2026-11-30):**
- The app runs with package identity, so Windows redirects its HKCU writes, the `Run` key included, into the package's private registry hive (`%LOCALAPPDATA%\Packages\<family>\SystemAppData\Helium\User.dat`).
- The startup entry was being written, just never where Windows looks.
- Confirmed by writing a test value from inside the package context: it never appeared in the real registry.

**Fix:** `windows.startupTask` in the package manifest, plus `Windows.ApplicationModel.StartupTask` in `StartupRegistration`. It now also shows in Task Manager → Startup apps.

_Original notes below._

**Symptom:** The app does not launch at logon.

**Findings:**
- `config.json` has `"StartWithWindows": true`, but `HKCU\...\CurrentVersion\Run` has **no `BtAudioMixer` value**. The saved config and the registry disagree, and nothing reconciles them on launch.
- `StartupRegistration.BuildLaunchCommand()` writes `explorer.exe shell:AppsFolder\<family>!BtAudioMixer` when the app has package identity. That goes through Explorer's AppsFolder activation during logon, which is fragile. It isn't needed either: launching a sparse-package exe from its registered external location already gives it identity. `Program.HasPackageIdentity()` relies on exactly that.

**Fix:**
- Write the exe path straight to the `Run` key: `"<Environment.ProcessPath>" --minimized`.
- On every launch, if `config.StartWithWindows` is true, re-write the entry so it heals itself if removed and follows the exe to a new location after reinstall.
- Optional, better: declare `windows.startupTask` in `SparsePackage/AppxManifest.xml` and use the `Windows.ApplicationModel.StartupTask` API. It shows up properly in Settings → Apps → Startup.

---

### 2. Default output device not restored on Alt+F4 / tray Exit — FIXED (full teardown on Exit, HRESULT checked, tray tip on close)
**Symptom:** After closing the app, Windows stays on the device the app switched to.

**Findings:**
- The temp-file idea already exists: `AppConfiguration.PendingDefaultDeviceRestoreId` is saved before switching, and `HealPendingDefaultDeviceRestore()` restores it on the **next launch**. But issue 1 means there often is no next launch, so the heal never runs.
- **Alt+F4 does not exit.** `MainWindow_Closing` cancels the close and hides to tray unless `_isExiting` is set. The app keeps running with the default still switched. That is close-to-tray by design, but nothing tells the user.
- **Tray Exit** calls `OnClosing()` → `RestoreOriginalDefaultDevice()`, but:
  - Unlike Stop Mixing, it doesn't stop the mixer or disconnect the phone first, so the BT stream and capture are still live while the default is being switched back.
  - `IPolicyConfig.SetDefaultEndpoint` is `[PreserveSig]` and its HRESULT is ignored, so a failed restore still logs "Restored…" and clears the pending ID. The failure is silent and can't be healed later.
- Only the default *device* is saved. Per-app routing and the endpoint volume/mute of the devices the app touches are not.

**Fix:**
- Make tray Exit run the same teardown as Stop Mixing (stop mixer → disconnect phone → restore default), then dispose.
- Check the HRESULT from `SetDefaultEndpoint` with `Marshal.ThrowExceptionForHR`. Only clear `PendingDefaultDeviceRestoreId` on success.
- Show a one-time balloon on Alt+F4: "Still running in the tray — right-click → Exit to quit." Or add a setting: "Closing the window exits the app".
- Hard kills (Task Manager, crash) still depend on the next-launch heal, so fixing issue 1 also covers this. A tiny watchdog process isn't worth it.

---

### 3. Windows volume slider has no effect while mixing
**Symptom:** While mixing, the Windows volume flyout/slider doesn't change what you hear.

**Findings:** While mixing, the Windows default is switched to the **system source device** (the virtual cable). The slider then changes the *cable's* endpoint volume. Loopback capture from a virtual cable is taken before that volume is applied, so the mix ignores it. The real output (headphones) is driven by `WasapiOut` and never sees the slider.

**Fix:** Subscribe to the system source device's `AudioEndpointVolume.OnVolumeNotification` (NAudio already provides this) and apply its `MasterVolumeLevelScalar` and `Mute`:
- **Option A (simplest):** mirror it onto the output device's endpoint volume. The slider then behaves exactly as normal.
- **Option B:** apply it as a master gain stage in `MixerEngine` after the soft clipper. This keeps the headphones' own volume independent.

Recommend A. Restore the output device's original volume on stop, the same way the default device is restored.

---

### 4. UI looks bland — REDESIGNED (studio console theme, new logo; built, needs a test run)
**Symptom:** The UI is visually plain.

**Fix:** Redesign pass (mock it up first, e.g. with Claude Design, then port to WPF). Scope:
- dark theme with an accent colour
- big phone/system channel cards with level meters and mute
- a clear mixing on/off state
- a tray icon that shows that state (it's currently `SystemIcons.Application`)
- settings moved into a separate tab or flyout

Keep it in plain WPF styles/resources rather than adding a UI library.

---

### 5. Windows volume doesn't work when NOT mixing (e.g. Valorant → headphones directly)
**Symptom:** With the mixer off and the game outputting straight to the headphones, the Windows volume control does nothing.

**Findings (needs repro to confirm):**
- Most likely the same root cause as issue 2. If the default device was never restored, the flyout/slider is controlling the virtual cable, not the headphones. The game still plays on the headphones because it picked that device itself.
- **Check when it happens:** open the volume flyout and look at which device it names. If it says the cable, this is issue 2. If it names the headphones and the volume still doesn't change, it's a Bluetooth absolute-volume problem in the driver, not this app.

**Fix:** Covered by issue 2. Also consider auto-pausing mixing for chosen games (see Feature Ideas).

---

### 6. Optimise connection, size, resources — DONE (code); .NET 10 build pending SDK install
**Done 2026-11-30:**
- Log flood: 10 s summaries, 5 MB rollover.
- MMCSS: priority constant was 4 (valid range is -2..2) → error 87. Error 1552 was "thread already in task": both channels read on the same render thread, and the second call wiped the shared handle. Now once per thread, 1552 treated as fine, and capture threads boosted too.
- Size: moved to .NET 10 (8 went out of support 2026-11-10). Framework-dependent publish; NAudio meta-package replaced by NAudio.Wasapi + NAudio.Core.
- Auto-reconnect: on a BT drop while mixing, the mixer keeps running and the app retries every 3 s for 2 min, then stops.
- Latency: output buffer 40 → 30 ms. Ring buffer (worst-case added delay) 120 → ~55 ms.

_Original notes below._
**Findings:**
- **Log file is 492 MB** (`%APPDATA%\BtAudioMixer\error_log.txt`). About 99.9% of recent lines are `Underrun on channel 'phone': 10.0ms shortfall`, written every 10 ms while the phone is silent. That's 100 synchronous `File.AppendAllText` open/write/close calls per second, from the audio render thread. It wastes disk and CPU and probably causes some of the glitches it reports.
  - Fix: don't log per-underrun. Count them (`UnderrunCount` already exists) and log a summary at most once every 10 s. Treat "source is silent / not streaming" as normal, not an underrun. Cap the log (e.g. roll over at 5 MB, keep one old file).
- **MMCSS boost fails on every start:** `AvSetMmThreadCharacteristicsW` error 1552 and `AvSetMmThreadPriority` error 87. The boost probably never takes effect. Check the task name and handle use in `MmcssThreadBooster`.
- **Size:** `publish/` is 206 MB and `dist/` is 339 MB. Probably self-contained .NET plus WPF *and* WinForms (WinForms is only used for the tray icon). Options:
  - framework-dependent publish (~5 MB, needs the .NET 8 Desktop Runtime)
  - or self-contained with `PublishReadyToRun` + compression
  - reference only `NAudio.Wasapi` + `NAudio.Core` instead of the `NAudio` meta-package; that drops the Asio, Midi and WinForms DLLs
- **Connection:** add auto-reconnect on an unexpected BT drop (ROADMAP #5). Revisit `_targetLatencyMs` and ring-buffer depth once underrun logging no longer distorts timing.

---

## Feature ideas (worth building)
1. **Game mode / auto-pause by process.** The user picks exes (e.g. `VALORANT-Win64-Shipping.exe`). When one starts, the app stops mixing and restores the default device. When it exits, mixing resumes. Fixes the competitive-latency problem without manual toggling.
2. **Ducking.** Lower the phone audio automatically when system audio (Discord voice, game callouts) is loud, and restore it after. A simple envelope follower on the system channel's peak meter, which already exists.
3. **Tray quick controls.** Scroll on the tray icon for volume, middle-click to mute phone, and an icon that shows mixing/idle/disconnected.
4. **Auto-reconnect on BT drop** (already ROADMAP #5). Probably the most useful day-to-day reliability win.

---

### 7. Setup trusts a self-signed certificate machine-wide and leaves its private key behind (security) — FIXED (TrustedPeople only, single-use key deleted after signing; key was also being packed into the .msix)
**Symptom:** None visible, but it weakens the PC's security.

**Findings:** `Register-SparsePackage.ps1` creates `CN=BtAudioMixer` and adds it to **LocalMachine\Root** and TrustedPeople. It also exports a **password-less `.pfx`** next to the package. Anything that can read that file can sign code this PC fully trusts.

**Fix:**
- Trust the certificate in TrustedPeople only; that's enough for package install.
- Delete the `.pfx` after signing, and remove the private key from LocalMachine\My.
- Long term: sign once with a real certificate (Azure Trusted Signing), or ship through the Microsoft Store. Users then need no certificate step at all.
