<img src="docs/icon.png" width="96" align="right" alt="">

# DisplayDeck

**A Smarter Display Profile Switcher.** Formerly *Smart Display Profile Switcher*.

A small portable Windows tray app that switches between sets of monitors: all screens, just the TV, the main three, everything except one, or a virtual display only (headless). Each profile can have a global hotkey, and the profiles show up in **Home Assistant** over MQTT so you can switch remotely.

The interface follows the Windows 11 Fluent design: a Mica settings window with a navigation pane and Settings-style cards, a tray flyout for one-click switching, and automatic light/dark theme.

- **One exe, no installer.** Settings live in `config.json` next to the exe.
- **Reliable switching.** Uses the Windows display configuration API (`SetDisplayConfig`) to apply the whole layout in one step: which monitors are on, their positions, resolution, refresh rate and the primary monitor. Monitors are matched by their EDID ID, not by `\\.\DISPLAYn` numbers, which change whenever a monitor is turned off.
- **Profiles are captured, not written by hand.** Arrange your screens in Windows Settings, then click *Save current layout as new profile*.
- **Global hotkeys** per profile, e.g. `Ctrl+Alt+Win+1`.
- **More than screens.** A profile can also set HDR, scaling, brightness and input per screen, the sound output, volume and microphone, and start or close programs.
- **Home Assistant** via MQTT discovery: a *Display profile* dropdown that shows the current profile, a button per profile, and sensors for the screens that are on and the sound output.
- **Stream Deck plugin** whose keys light up for the active profile, and a **command line** for scripts.

<p align="center">
  <img src="docs/screenshots/profiles.png" width="640" alt="Settings window with the list of profiles">
</p>
<p align="center">
  <img src="docs/screenshots/tray.png" width="300" alt="Tray flyout for switching profiles">
  &nbsp;
  <img src="docs/screenshots/keep-layout.png" width="300" alt="Keep this display layout? countdown">
</p>

## Requirements

- Windows 10 or 11, x64
- For headless mode: a virtual display driver, such as [Virtual Display Driver (MttVDD)](https://github.com/VirtualDrivers/Virtual-Display-Driver). It needs a one-time admin install; after that it behaves like any other monitor in a profile.
- For Home Assistant: an MQTT broker, e.g. the Mosquitto broker app, with the MQTT integration set up.

## Getting started

1. Download `DisplayDeck-win-x64.zip` from [Releases](../../releases), unzip it to a folder you can write to (e.g. `C:\Tools\DisplayDeck`), and run the exe. Windows will probably warn you the first time; see [below](#windows-protected-your-pc).
2. On first run it saves your current layout as a profile called *Current layout* and opens Settings.
3. For each setup you want: arrange the screens in **Windows Settings › System › Display** (turn monitors on/off, drag them into place, pick the main display, set the refresh rate), then click the tray icon › **Save current layout** (or **Profiles › Save layout** in Settings)
4. In **Settings › Profiles**, open a profile's **…** menu › **Add hotkey** and press the key combination
5. Turn on **Start with Windows** in the tray's right-click menu or in **Settings › General**.

To change a profile later, arrange the screens and use **Update from current layout**.

### "Windows protected your PC"

The exe isn't code-signed, so the first time you run a download of it, Microsoft Defender SmartScreen may show **Windows protected your PC**. Click **More info**, check that the app is *DisplayDeck.exe*, then click **Run anyway**. Windows remembers that choice for this exe.

You can also clear the warning before running it: right-click the downloaded zip › **Properties** › tick **Unblock** › **OK**, then unzip. Updates installed from **Settings › About** don't show the warning.

If you'd rather not trust a prebuilt exe, [build it yourself](#building) from the source.

> **Headless tip:** in a profile with only the virtual display, all physical screens go dark. Give your "normal" profile a hotkey so you can get back without a screen, or switch back from Home Assistant.

## Profile options

Expand a profile on the **Profiles** page to change, without making a new profile (or use **⋯ › Duplicate** to start a variation of one):

- **Per screen**, each set or left as it is:
  - **HDR** on or off.
  - **Scale**: the size of text and apps, as in Windows display settings (for example 300% on the TV from the couch and 100% at the desk).
  - **Brightness** and **Input** over DDC/CI, the same channel the monitor's own buttons use. *Input* switches the monitor to another source, such as a console or a work laptop. DDC/CI must be turned on in the monitor's menu; most TVs don't support it.
- **Sound output**: the playback device to switch to, for example the TV's HDMI audio for *TV only* and your speakers for the desk.
- **Volume**: the volume of that output after switching, for example lower for TV speakers.
- **Microphone**: the default recording device, for example your headset at the desk.
- **Programs**: something to run when switching to the profile (for example `steam://open/bigpicture`) and something to run when switching away (`steam://close/bigpicture`). **Use Steam Big Picture** fills both in. Alternatively, have the app close the program it started.
- **Switch automatically when a program starts**: list programs such as `moonlight.exe` or a game, and the app switches to the profile when one of them starts, and back to the previous profile when they all close (if you want). Only the start triggers a switch, so you can still switch away while the program runs.
- **Ask to keep this layout**: after a switch from a hotkey, the tray or Settings, a countdown goes back to the previous layout (screens, sound and programs) unless you click *Keep changes*, so a layout you can't see never leaves you stuck. Turn it off for layouts you don't watch from the desk, such as the virtual display. **Settings › General** sets when it asks (never, local switches only, or always) and for how long.

<p align="center">
  <img src="docs/screenshots/profile-options.png" width="640" alt="An expanded profile with per-screen HDR, scale, brightness and input, plus sound output, volume and microphone">
</p>

## More settings

In **Settings › General**:

- **Rescue shortcut**: press **Ctrl+Alt+Win+Home** at any time to go back to the *Default* profile (or one you pick), without the keep-or-revert prompt. If that doesn't work, for example because a monitor is unplugged, every connected screen is turned on instead. It's also in the tray menu and on the command line (`--rescue`), and it wins over a profile that uses the same keys.
- **Sound follows the window**: leave the program list empty for every program, or list programs such as a browser or video player, and give a screen its own sound device, for example the TV's speakers for the TV. When a window of a listed program is on that screen, the program's sound plays there, while everything else stays on the default output; move the window back and its sound comes back too. Windows switches sound per program, not per window, so all of a browser's tabs and windows move together. To move only videos, use a second browser just for them. A program only switches once it plays something, and quitting the app puts every program back on the default output.
- **Put windows back**: turning screens off makes Windows pile their windows onto the screens that are left. When you switch back to a profile, the app moves each window that is still open back to the screen and position it had there.
- **When no screen is on**: if every screen is off or unplugged for 10 seconds, switch to a profile of your choice, typically the virtual display, so remote streaming keeps working.
- **Export or import profiles**: save your profiles to a file as a backup, or import them on another PC. Monitors are matched by model, so profiles carry over when the monitors are the same. Home Assistant settings and the MQTT password aren't included. Import also accepts a `config.json`.

<p align="center">
  <img src="docs/screenshots/general.png" width="640" alt="General settings">
</p>

## Updates

The app checks GitHub for a new release twice a day and shows a notification. **Settings › About** shows what's new and installs the update with one click: it downloads the release, replaces the exe and restarts. Turn the automatic check off on the same page.

## Home Assistant

1. In Home Assistant, create a user for the app (Settings › People › Users). With the Mosquitto broker app, Home Assistant users work as MQTT logins.
2. In the app: **Settings › Home Assistant**, turn on *Connect to Home Assistant*, enter the broker host (your Home Assistant IP), port `1883`, the username and password, then **Save and connect**.
3. A device called **`<PC name> Displays`** appears with:
   - `select.<pc>_displays_display_profile`: choose a profile; shows the active one (or *unknown* for a layout that matches no profile)
   - `button.<pc>_displays_<profile>`: one per profile
   - `sensor.<pc>_displays_screens_on`: how many screens are on, with their names in the `screens` attribute
   - `sensor.<pc>_displays_sound_output`: the current sound output
   - `event.<pc>_displays_profile_switch`: fires on every switch (see below)

Use them on dashboards, in automations (`select.select_option` / `button.press`), or by voice.

### Automations on a switch

The **Profile switch** event fires `switching` when a switch starts, then `switched` or `failed` (with an `error`), and `reverted` if a new layout wasn't kept. Each event carries `profile`, `profile_id`, `previous`, `previous_id` and `source` (`hotkey`, `tray`, `settings`, `Home Assistant`, `command line`, `no screen on`, or `<program> starting`). For example, dim the lights when Steam TV is on:

```yaml
triggers:
  - trigger: state
    entity_id: event.fantombox_displays_profile_switch
conditions:
  - condition: template
    value_template: >
      {{ trigger.to_state.attributes.event_type == 'switched'
         and trigger.to_state.attributes.profile_id == 'steam-tv' }}
actions:
  - action: light.turn_on
    target: { entity_id: light.living_room }
    data: { brightness_pct: 20 }
```

The password is encrypted with Windows DPAPI for your user account, so it isn't stored in plain text. If you move `config.json` to another PC or user, enter the password again.

MQTT topics (node ID defaults to the lowercase computer name):

| Topic | Purpose |
|---|---|
| `displayprofiles/<node>/set` | Send a profile name or id to switch |
| `displayprofiles/<node>/state` | Current profile name (retained), `None` if no match |
| `displayprofiles/<node>/availability` | `online` / `offline` |
| `displayprofiles/<node>/screens` | Number of screens on (attributes in `.../screens/attributes`) |
| `displayprofiles/<node>/sound_output` | Current sound output |
| `displayprofiles/<node>/event` | JSON event on every switch (not retained) |

## Stream Deck

**Settings › Stream Deck › Install plugin** adds a **DisplayDeck** category to the Stream Deck app:

- **Switch profile**: choose a profile for the key. The key turns blue with a check mark while that profile is active, however it was switched (hotkey, tray, Home Assistant, a program starting…), and shows *App not running* when the app isn't running.
- **Sound follows the window**: turns that setting on or off. The key lights up while it's on, and says *Set up in app* until a screen has a sound device.
- **Rescue**: the same as the rescue shortcut.

The plugin talks to the app over `127.0.0.1` only, with a secret key that is written into the plugin when you install it. After moving `config.json` to another PC, click **Reinstall plugin**. If port `47821` is taken by another program, change `streamDeckPort` in `config.json`, restart the app and reinstall the plugin.

Without the plugin, keys can still switch profiles (but not light up) with a **Hotkey** action that sends the profile's shortcut, a shortcut from **Create shortcuts** dragged onto a key, or an **Open** action with the profile's command (all explained on that page).

## Command line

```
DisplayDeck.exe               start in the tray (or open Settings if already running)
DisplayDeck.exe <profile>     switch by id or name (handled by the running app if there is one)
DisplayDeck.exe --rescue      back to the rescue profile, or every screen on if that fails
DisplayDeck.exe --list        list profiles, * marks the active one
DisplayDeck.exe --audio       list sound output devices and microphones
DisplayDeck.exe --status      list monitors and their current state
```

## Files

| File | |
|---|---|
| `config.json` | Profiles, hotkeys, MQTT settings. Safe to edit by hand while the app is closed. |
| `switcher.log` | What happened and why, for troubleshooting. |

If the exe's folder isn't writable (e.g. Program Files), these go to `%APPDATA%\DisplayDeck` instead.

## Building

Requires the .NET 10 SDK.

```
dotnet publish src/DisplayDeck -c Release -o publish
```

This produces a self-contained single `DisplayDeck.exe` in `publish/`. Pushing a tag like `v1.0.0` builds it on GitHub Actions and attaches the zip to a release.

## License

Copyright (C) 2026 FantomByte

This program is free software: you can redistribute it and/or modify it under the terms of the [GNU General Public License v3.0](LICENSE).

In short: you can use, change and share it, and even sell it, but anyone who distributes it or a modified version must release the full source code under the same license. It comes with no warranty.

The bundled libraries (WPF UI, MQTTnet, .NET) are MIT-licensed; see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
