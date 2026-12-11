# Perigee

Plans and runs your Cosmic Exploration day: efficiency through prediction, not brute force.

Perigee is built on [Ice's Cosmic Exploration (ICE)](https://github.com/LeontopodiumNivale14/Ices-Cosmic-Exploration) and keeps everything that makes ICE [great](https://github.com/LeontopodiumNivale14/Ices-Cosmic-Exploration#readme). What it adds:

- **Dailies mode:** today's Stellar Successes in three missions, picked across every class toward your own per-character priorities (relic, credits, gold, tokens, leveling).
- **Gold Completion that finishes the job:** works through every class's missions at once, takes rare windows and Red Alerts first, prioritizes the classes holding soul crystals so they can move on sooner, and stops wasting time on what can't gold yet — no endless accept-and-abandon loops.
- **Forecasts:** upcoming Red Alerts (pinned down over time from the Mech Ops schedule), weather and timed-mission windows, and Mech Ops, shown on the overlay and used to decide what to do next so you don't have to think about it.
- **Moon choice and travel:** a recommended moon for every mode, a Go button and, in Gold Completion, hops between moons when a window or Red Alert is coming elsewhere — checking the other moons while it waits instead of idling.
- **Overview on the overlay:** what's up on this moon, Red Alerts and Mech Ops at a glance, and Gold Progress per class with what's coming next and when each soul crystal can move on.

A bunch of other QoL changes and bug fixes.

`/perigee` opens the main window. `/perigee help` lists the commands.

## Install

1. In game, open `/xlsettings` → **Experimental** → **Custom Plugin Repositories**.
2. Add `https://raw.githubusercontent.com/HeyKupo/Perigee/heykupo/pluginmaster.json`, tick **Enabled**, and save.
3. Open `/xlplugins`, search for **Perigee** and install it.

Don't run Perigee and ICE at the same time: both automate Cosmic Exploration. Disable ICE before enabling Perigee.

## Requirements

### Crafting
- Artisan | Repo: `https://github.com/PunishXIV/Artisan`

### Fishing
- AutoHook | Repo: `https://github.com/PunishXIV/AutoHook`
- How to auto-accept collectables: `https://github.com/PunishXIV/AutoHook/blob/main/AcceptCollectable.md`

### Gathering
- vnavmesh | Repo: `https://github.com/awgil/ffxiv_navmesh`

The in-plugin help window covers each requirement and offers install buttons for missing plugins.

## Credits and license

Perigee is a modified version of [Ice's Cosmic Exploration (ICE)](https://github.com/LeontopodiumNivale14/Ices-Cosmic-Exploration) by Ice ([LeontopodiumNivale14](https://github.com/LeontopodiumNivale14) on GitHub) and [its contributors](https://github.com/LeontopodiumNivale14/Ices-Cosmic-Exploration/graphs/contributors), used under the GNU General Public License v3, and modified by HeyKupo since November 2026. Perigee is not affiliated with or supported by ICE; please report Perigee issues here, not to ICE.

Licensed under the GNU General Public License v3; see [LICENSE](LICENSE).
