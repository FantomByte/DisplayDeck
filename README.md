<img src="docs/icon.png" width="96" align="right" alt="">

# DisplayDeck

**A Smarter Display Profile Switcher.**

🌐 **[displaydeck.fantombyte.com](https://displaydeck.fantombyte.com/)** · [Download](../../releases/latest)

A portable Windows tray app that switches your whole setup with one press: which screens are on and how they're arranged, the sound output, the TV, and the programs on each screen. Switch from a hotkey, the tray, a **Stream Deck** or **Home Assistant**.

## AI notice

This project was built with AI, which did most of the work.

I don't care if something is built by AI, as long as it works. I'm not a programmer and I don't enjoy coding, but I had a need, and I was able to get a working tool to fill it with minimal programming knowledge.

If you don't like that, don't use the tool. It's free, so why should I care? Go live your life how you see fit.

## Features

| | |
|---|---|
| 🖥️ **Display profiles** | Save any arrangement of screens (all monitors, just the TV, a virtual display for headless streaming) and switch in one step. Resolution, refresh rate, position, main display, HDR, scaling, brightness and input per screen. |
| 🪟 **Virtual display** | One-click install of the open-source [Virtual Display Driver](https://github.com/VirtualDrivers/Virtual-Display-Driver) for a screen with no monitor attached, for streaming or headless use. Set its resolutions in DisplayDeck, and a profile adds any size it needs, such as your phone's. |
| 🔊 **Sound with the screens** | Each profile can set the sound output, its volume and the microphone. *Sound follows the window* sends a program's sound to the speakers of the screen it's on. |
| 📺 **TV on and off** | Turns the TV on before switching to a profile that uses it (Wake-on-LAN) and off, or just its screen, when switching to one that doesn't, and picks its input (LG webOS). |
| 🗂️ **Workspaces** | Named sets of programs, each started if needed and put on its screen: maximized, half, third or exactly where you saved it. Open one with a hotkey, a key, or with a profile. |
| 🎛️ **Stream Deck plugin** | Keys that light up for the active profile, plus Rescue, Sound follows, Open workspace, TV power, Mic mute and HDR. **Stream Deck+ dials** control the volume of each sound output, or of a single app (as in the volume mixer), and the brightness of each monitor, separately. |
| 🏠 **Home Assistant** | MQTT discovery: profile picker, buttons, the same controls as the Stream Deck (TV switch, workspace buttons, a volume slider and mute per output), sensors and switch events for automations. |
| ⌨️ **Hotkeys and automation** | A global hotkey per profile and workspace, switching when a game or streaming app starts or when Steam Remote Play streams, a fallback when no screen is on, and a command line for scripts. |
| 🛟 **Hard to get stuck** | "Keep this layout?" countdown that reverts automatically, and a rescue shortcut that always brings your screens back. |
| 📦 **Portable** | One exe, no installer, settings in `config.json` next to it. Updates itself from GitHub releases. |

The interface follows Windows 11's Fluent design: a Mica settings window, a tray flyout for one-click switching, and automatic light and dark themes. Switching uses the Windows display configuration API (`SetDisplayConfig`) and matches monitors by their EDID ID, so it keeps working when Windows renumbers displays.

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
- For headless mode: a virtual display driver. **Settings › Virtual display** installs [Virtual Display Driver](https://github.com/VirtualDrivers/Virtual-Display-Driver) for you (see [Virtual display](#virtual-display)).
- For Home Assistant: an MQTT broker, e.g. the Mosquitto broker app, with the MQTT integration set up.

## Getting started

1. Download `DisplayDeck-win-x64.zip` from [Releases](../../releases), unzip it to a folder you can write to (e.g. `C:\Tools\DisplayDeck`), and run the exe. Windows will probably warn you the first time; see [below](#windows-protected-your-pc).
2. On first run it saves your current layout as a profile called *Current layout* and opens Settings.
3. For each setup you want: arrange the screens in **Windows Settings › System › Display** (turn monitors on/off, drag them into place, pick the main display, set the refresh rate), then click the tray icon › **Save current layout** (or **Profiles › Save layout** in Settings)
4. In **Settings › Profiles**, open a profile's **…** menu › **Add hotkey** and press the key combination
5. Turn on **Start with Windows** in the tray's right-click menu or in **Settings › General**.

To change a profile later, arrange the screens and use **Update from current layout**.

### "Windows protected your PC"

Until code signing is set up (see [Code signing policy](#code-signing-policy)), the exe isn't signed, so the first time you run a download of it, Microsoft Defender SmartScreen may show **Windows protected your PC**. Click **More info**, check that the app is *DisplayDeck.exe*, then click **Run anyway**. Windows remembers that choice for this exe.

You can also clear the warning before running it: right-click the downloaded zip › **Properties** › tick **Unblock** › **OK**, then unzip. Updates installed from **Settings › About** don't show the warning.

If you'd rather not trust a prebuilt exe, [build it yourself](#building) from the source.

> **Headless tip:** in a profile with only the virtual display, all physical screens go dark. Give your "normal" profile a hotkey so you can get back without a screen, or switch back from Home Assistant.

## Profile options

Expand a profile on the **Profiles** page to change, without making a new profile (or use **⋯ › Duplicate** to start a variation of one):

- **Per screen**, each set or left as it is:
  - **HDR** on or off.
  - **Scale**: the size of text and apps, as in Windows display settings (for example 300% on the TV from the couch and 100% at the desk).
  - **Brightness** and **Input** over DDC/CI, the same channel the monitor's own buttons use. *Input* switches the monitor to another source, such as a console or a work laptop. DDC/CI must be turned on in the monitor's menu; most TVs don't support it.
  - **Resolution** and **Refresh** for a virtual screen: any size, including ones the driver doesn't offer yet. See [Virtual display](#virtual-display).
- **Sound output**: the playback device to switch to, for example the TV's HDMI audio for *TV only* and your speakers for the desk.
- **Volume**: the volume of that output after switching, for example lower for TV speakers.
- **Microphone**: the default recording device, for example your headset at the desk.
- **TV**: turn the TV on first (switching waits for its screen) or off afterwards, and switch it to an input. See [TV](#tv).
- **Open a workspace**: after switching, open a workspace's programs on their screens. See [Workspaces](#workspaces).
- **Programs**: something to run when switching to the profile (for example `steam://open/bigpicture`) and something to run when switching away (`steam://close/bigpicture`). **Use Steam Big Picture** fills both in. Alternatively, have the app close the program it started.
- **Switch automatically when a program starts**: list programs such as `moonlight.exe` or a game, and the app switches to the profile when one of them starts, and back to the previous profile when they all close (if you want). Only the start triggers a switch, so you can still switch away while the program runs.
- **Ask to keep this layout**: after a switch from a hotkey, the tray or Settings, a countdown goes back to the previous layout (screens, sound and programs) unless you click *Keep changes*, so a layout you can't see never leaves you stuck. Turn it off for layouts you don't watch from the desk, such as the virtual display. **Settings › General** sets when it asks (never, local switches only, or always) and for how long.

<p align="center">
  <img src="docs/screenshots/profile-options.png" width="640" alt="An expanded profile with per-screen HDR, scale, brightness and input, sound output, volume and microphone, TV power and a workspace to open">
</p>

## Workspaces

A workspace is a set of programs, each started if it isn't running and put on a screen: maximized, on a half, a third or two thirds, or exactly where it was. In **Settings › Workspaces**, arrange your windows and click **Save open windows**, or build one by hand with **Add program**. Open a workspace with its own hotkey, from Stream Deck or Home Assistant, with `DisplayDeck.exe --workspace <name>`, or automatically after switching to a profile (**Open a workspace** in the profile's options).

<p align="center">
  <img src="docs/screenshots/workspaces.png" width="640" alt="Workspaces page with a saved workspace and buttons to save open windows or start an empty one">
</p>

## Virtual display

A virtual display is a screen that exists only inside Windows. Stream it to a phone, tablet or TV at that device's resolution, or keep a desktop running with every monitor off.

**Settings › Virtual display › Install** sets up [Virtual Display Driver](https://github.com/VirtualDrivers/Virtual-Display-Driver) by MikeTheTech and contributors (MIT license, signed through SignPath Foundation). DisplayDeck doesn't include the driver: it downloads the signed driver-only package from that project's GitHub releases, checks it against the SHA-256 checksum GitHub publishes, and installs it after Windows asks for permission. If the driver is already installed, the page shows its version and offers **Update** when there's a newer one. **Remove** takes it out again.

- **Screens**: choose how many virtual screens Windows sees, their resolutions and refresh rates, then click **Apply**. The virtual screens flicker off for a moment while the driver restarts.
- **In a profile**: turn the virtual screen on in Windows display settings and save the layout as a profile, like any other screen. Its **Resolution** and **Refresh** can then be changed in the profile, to any size. When you switch, DisplayDeck adds that resolution to the driver first if it's missing.
- Streaming hosts such as Apollo make their own virtual screen while you stream. That one is separate, and DisplayDeck leaves it alone.

<p align="center">
  <img src="docs/screenshots/virtual-display.png" width="640" alt="Virtual display settings with the installed driver, number of screens, resolutions and refresh rates">
</p>

## TV

DisplayDeck can turn your TV on before switching to a profile that uses it, and off when switching to one that doesn't (**TV** in the profile's options). In **Settings › TV**, click **Find** to look for LG webOS TVs on your network, then **Pair** and accept the prompt on the TV.

- **Turning on** uses Wake-on-LAN, which most smart TVs support. On LG TVs, turn on *Turn on via Wi-Fi* (or *Mobile TV On*) under Settings › General › Devices. With *Quick Start+* the TV wakes faster.
- **Turning off** works with LG webOS TVs. Choose **Standby** (like the remote's power button) or **Screen off only**: the TV stays on with a dark screen, so it comes back instantly, which suits an OLED used as a monitor.
- **TV input**: a profile can also switch an LG TV to one of its inputs, for example the PC's HDMI port for *Steam TV*. The list shows the names set on the TV and fills in once the TV has been on.
- Also from the TV key on Stream Deck, the TV switch in Home Assistant, and `DisplayDeck.exe --tv on|off|toggle`.

<p align="center">
  <img src="docs/screenshots/tv.png" width="640" alt="TV settings with the TV's address, screen, pairing and on/off buttons">
</p>

## More settings

In **Settings › General**:

- **Rescue shortcut**: press **Ctrl+Alt+Win+Home** at any time to go back to the *Default* profile (or one you pick), without the keep-or-revert prompt. If that doesn't work, for example because a monitor is unplugged, every connected screen is turned on instead. It's also in the tray menu and on the command line (`--rescue`), and it wins over a profile that uses the same keys.
- **Sound follows the window**: leave the program list empty for every program, or list programs such as a browser or video player, and give a screen its own sound device, for example the TV's speakers for the TV. When a window of a listed program is on that screen, the program's sound plays there, while everything else stays on the default output; move the window back and its sound comes back too. Windows switches sound per program, not per window, so all of a browser's tabs and windows move together. To move only videos, use a second browser just for them. A program only switches once it plays something, and quitting the app puts every program back on the default output.
- **Put windows back**: turning screens off makes Windows pile their windows onto the screens that are left. When you switch back to a profile, the app moves each window that is still open back to the screen and position it had there.
- **When Steam streams**: when Steam Remote Play starts streaming from this PC (to a Steam Deck, Steam Link or another PC), switch to **only the virtual screen**, **only one screen** of your choice, or **a profile**, and put the screens back when the stream ends. With the virtual screen, it can also match the streaming device's resolution. Steam doesn't turn your other screens off itself, so without this, games can open on a monitor you can't see. DisplayDeck notices streams from Steam's own streaming log; Apollo and Sunshine aren't affected. Each device that has streamed once shows up below, and can have its own choice: for example, the virtual screen at 1280 × 800 for a Steam Deck, but the *Steam TV* profile for a Steam Link on the TV.
- **When no screen is on**: if every screen is off or unplugged for 10 seconds, switch to a profile of your choice, typically the virtual display, so remote streaming keeps working.
- **Export or import profiles**: save your profiles to a file as a backup, or import them on another PC. Monitors are matched by model, so profiles carry over when the monitors are the same. Home Assistant settings and the MQTT password aren't included. Import also accepts a `config.json`.

<p align="center">
  <img src="docs/screenshots/general.png" width="640" alt="General settings">
</p>

## Updates

The app checks GitHub for a new release twice a day and shows a notification. **Settings › About** shows what's new and installs the update with one click: it downloads the release, replaces the exe and restarts. Turn the automatic check off on the same page.

**Test versions:** turn on **Get test versions** in **Settings › About** to also get pre-releases (tags like `v0.9.0-beta.1`) and try new features before they're released. Turn it off to stay on regular releases: you move to the next one when it comes out.

<p align="center">
  <img src="docs/screenshots/about.png" width="640" alt="About page with update checks, the Get test versions switch, Copy diagnostics and the command line">
</p>

## Home Assistant

1. In Home Assistant, create a user for the app (Settings › People › Users). With the Mosquitto broker app, Home Assistant users work as MQTT logins.
2. In the app: **Settings › Home Assistant**, turn on *Connect to Home Assistant*, enter the broker host (your Home Assistant IP), port `1883`, the username and password, then **Save and connect**.
3. A device called **`<PC name> Displays`** appears with:
   - `select.<pc>_displays_display_profile`: choose a profile; shows the active one (or *unknown* for a layout that matches no profile)
   - `button.<pc>_displays_<profile>`: one per profile
   - `sensor.<pc>_displays_screens_on`: how many screens are on, with their names in the `screens` attribute
   - `sensor.<pc>_displays_sound_output`: the current sound output
   - `event.<pc>_displays_profile_switch`: fires on every switch (see below)
   - The same controls as the Stream Deck plugin:
     - `button.<pc>_displays_rescue`: the rescue shortcut
     - `switch.<pc>_displays_sound_follows_the_window`: turns *Sound follows the window* on or off
     - `button.<pc>_displays_workspace_<name>`: one per workspace
     - `switch.<pc>_displays_<tv name>`: the TV's power, once a TV is set up
     - `number.<pc>_displays_volume_<output>` and `switch.<pc>_displays_mute_<output>`: a volume slider and mute for each sound output. An output that isn't connected (say, a TV that's off) shows as unavailable.

Use them on dashboards, in automations (`select.select_option` / `button.press`), or by voice.

<p align="center">
  <img src="docs/screenshots/home-assistant.png" width="640" alt="Home Assistant settings with the MQTT broker, Sound controls and removal of old devices">
</p>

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
| `displayprofiles/<node>/cmd/rescue` | Any payload: the rescue shortcut |
| `displayprofiles/<node>/cmd/sound_follow` | `ON`, `OFF` or `toggle` |
| `displayprofiles/<node>/cmd/workspace` | A workspace id or name to open |
| `displayprofiles/<node>/cmd/tv` | `ON`, `OFF` or `toggle` (state in `.../tv`) |
| `displayprofiles/<node>/cmd/volume/<key>` | Volume 0–100 for a sound output (state in `.../volume/<key>`) |
| `displayprofiles/<node>/cmd/mute/<key>` | `ON`, `OFF` or `toggle` (state in `.../mute/<key>`) |
| `displayprofiles/<node>/cmd/app_volume/<app>` | Volume 0–100 for an app in the volume mixer (state in `.../app_volume/<app>`) |
| `displayprofiles/<node>/cmd/app_mute/<app>` | `ON`, `OFF` or `toggle` for an app (state in `.../app_mute/<app>`) |
| `displayprofiles/<node>/cmd/mic_mute[/<key>]` | `ON`, `OFF` or `toggle` for the default microphone, or one by key (state in `.../mic_mute[/<key>]`) |
| `displayprofiles/<node>/cmd/hdr[/<screen>]` | `ON`, `OFF` or `toggle` for every HDR screen, or one (state in `.../hdr[/<screen>]`) |
| `displayprofiles/<node>/cmd/brightness[/<screen>]` | Brightness 0–100 for every screen with DDC/CI, or one (state in `.../brightness[/<screen>]`) |
| `displayprofiles/<node>/cmd/input/<screen>` | An input name such as `HDMI 1` or `DisplayPort 1` (state in `.../input/<screen>`) |

Everything the Stream Deck plugin can do has a matching entity: the profile select and buttons, **Rescue**, **Sound follows the window**, a button per workspace, **TV power**, and, for each device, **Volume**/**Mute** sliders and switches for sound outputs and apps, **Mute microphone** (the default one, plus one per microphone), **HDR** (all screens, plus one per screen that supports it) and **Brightness** (all screens, plus one per monitor that answers over DDC/CI) and **Input** (a select for each such monitor). Apps get entities the first time they play sound while DisplayDeck runs. Devices that are unplugged, turned off or not playing show as unavailable, and are removed from Home Assistant once they haven't been connected for 30 days (change this, or remove them right away, under **Settings › Home Assistant › Remove old devices**). Entities of profiles and workspaces deleted while DisplayDeck was closed are removed the next time it connects. If you don't want the sound entities (volume and mute for outputs and apps, and microphone mute), turn off **Settings › Home Assistant › Sound controls**; the ones already there are removed.

## Stream Deck

**Settings › Stream Deck › Install plugin** adds a **DisplayDeck** category to the Stream Deck app:

- **Switch profile**: choose a profile for the key. The key turns blue with a check mark while that profile is active, however it was switched (hotkey, tray, Home Assistant, a program starting…), and shows *App not running* when the app isn't running.
- **Sound follows the window**: turns that setting on or off. The key lights up while it's on, and says *Set up in app* until a screen has a sound device.
- **Rescue**: the same as the rescue shortcut.
- **Open workspace**: opens a workspace's programs on their screens.
- **TV power**: turns the TV on, off, or the other way round; lit while the TV is on.
- **Volume**, for **Stream Deck+** dials (also works on keys): pick a sound output, or an app from the volume mixer, for each dial. Turn to change its volume; push the dial or tap the touch strip to mute. Each dial controls its own target, so speakers, headset, TV and, say, a game or Discord can sit side by side. Apps appear in the list while they're playing sound. On a key, pressing mutes.
- **Mic mute**: mutes or unmutes the default microphone, or one you pick; shows a struck-out mic while it is muted, however it was muted.
- **HDR**: turns HDR on or off for one screen, or every screen that is on and supports it; lit while HDR is on.
- **Brightness**, for **Stream Deck+** dials (also works on keys): one monitor, or all of them, over DDC/CI like the monitor's own buttons. Turn to change it; push to switch between full brightness and a level you choose. DDC/CI must be on in the monitor's menu; TVs and virtual screens usually don't support it.
- **Monitor input**: switches a monitor to another input over DDC/CI, for example to a console or a work laptop, and lights up while the monitor shows it. Optionally, pressing again goes back to another input. The list shows the inputs the monitor reports. To switch back from the key, the monitor has to stay connected to this PC while it shows the other input; most do over HDMI, some turn the PC's input off over DisplayPort.

After updating DisplayDeck, click **Reinstall plugin** on the Stream Deck page to get new keys.

The plugin talks to the app over `127.0.0.1` only, with a secret key that is written into the plugin when you install it. After moving `config.json` to another PC, click **Reinstall plugin**. If port `47821` is taken by another program, change `streamDeckPort` in `config.json`, restart the app and reinstall the plugin.

Without the plugin, keys can still switch profiles (but not light up) with a **Hotkey** action that sends the profile's shortcut, a shortcut from **Create shortcuts** dragged onto a key, or an **Open** action with the profile's command (all explained on that page).

<p align="center">
  <img src="docs/screenshots/stream-deck.png" width="640" alt="Stream Deck settings with the plugin and the other ways to put profiles on keys">
</p>

## Command line

```
DisplayDeck.exe               start in the tray (or open Settings if already running)
DisplayDeck.exe <profile>     switch by id or name (handled by the running app if there is one)
DisplayDeck.exe --rescue      back to the rescue profile, or every screen on if that fails
DisplayDeck.exe --workspace <name>   open a workspace (needs the app running)
DisplayDeck.exe --tv on|off|toggle   turn the TV on or off (needs the app running)
DisplayDeck.exe --list        list profiles, * marks the active one
DisplayDeck.exe --audio       list sound output devices and microphones
DisplayDeck.exe --status      list monitors and their current state
DisplayDeck.exe --diagnostics print the diagnostics report (same as Settings › About › Copy diagnostics)
```

## Files

| File | |
|---|---|
| `config.json` | Profiles, hotkeys, MQTT settings. Safe to edit by hand while the app is closed. |
| `switcher.log` | What happened and why, for troubleshooting. |
| `config.last-good.json` | The last settings that loaded fine. If `config.json` can't be read (say, after a hand edit), the app says what's wrong, keeps the broken file as `config.broken-<time>.json` and goes back to these. |

If the exe's folder isn't writable (e.g. Program Files), these go to `%APPDATA%\DisplayDeck` instead.

**Reporting a problem:** Settings › About › **Copy diagnostics** copies a report of your screens, graphics drivers, profiles, settings and the end of the log, ready to paste into a [GitHub issue](https://github.com/FantomByte/DisplayDeck/issues/new). Your user and PC name, local network addresses, the TV's address, passwords and keys are left out.

## Building

Requires the .NET 10 SDK.

```
dotnet publish src/DisplayDeck -c Release -o publish
```

This produces a self-contained single `DisplayDeck.exe` in `publish/`. Pushing a tag like `v1.0.0` builds it on GitHub Actions and attaches the zip to a release; a tag like `v1.0.0-beta.1` makes a pre-release, offered only to people who turned on **Get test versions**.

Tests run on every push and must pass before anything is built or released:

```
dotnet test tests/DisplayDeck.Tests
```

## Code signing policy

Free code signing for Windows releases is provided by [SignPath.io](https://about.signpath.io), with a certificate from the [SignPath Foundation](https://signpath.org).

- **Committers and reviewers:** [FantomByte](https://github.com/FantomByte)
- **Approvers:** [FantomByte](https://github.com/FantomByte)

Only releases built by this repository's GitHub Actions workflow from tagged source are signed; each signing request is approved by hand.

**Privacy:** DisplayDeck doesn't send information to any networked system unless you ask it to. It talks to the MQTT broker you configure (Home Assistant), to your TV on your local network, and to the Stream Deck app on this PC only, and it checks GitHub for new releases (which you can turn off in **Settings › About**).

## License

Copyright (C) 2026 FantomByte

This program is free software: you can redistribute it and/or modify it under the terms of the [GNU General Public License v3.0](LICENSE).

In short: you can use, change and share it, and even sell it, but anyone who distributes it or a modified version must release the full source code under the same license. It comes with no warranty.

The bundled libraries (WPF UI, MQTTnet, .NET) are MIT-licensed; see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
