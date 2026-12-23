<p align="center">
  <img src="docs/images/hero.jpg" width="100%" alt="Subspace Drive: the three warp levels and the three Subspace Generators">
</p>

# Subspace Drive

**Redefine the distance.**

An experimental propulsion prototype for **Space Engineers 2**.

Subspace Drive adds three high-speed warp levels, up to **30,000 m/s**, powered by a new block: the **Subspace Generator**.
It comes with Survival energy management, real-time space distortion, animated generator cores, its own HUD and
automatic emergency braking: a new way to cross the space between planets.

> **v0.2.0: Visual Overhaul.** New warp effects, redesigned generators, a new 1.5 m generator and new generator sounds.
> Subspace Drive is an independent community plugin, not an official Space Engineers 2 feature, and it runs on a game
> that is itself in Early Access. Back up the worlds you care about.

## What's new in v0.2.0

### Warp

<p align="center"><img src="docs/images/warp-before-after.webp" width="100%" alt="Animation: Warp I, II and III, before and after the visual overhaul"></p>

Streams of energy now run along the ship and close ahead of it, in a different colour for each warp level. Engaging breaks
through a rippling boundary that sweeps past the hull, and past the cockpit windows.

<details>
<summary>Warp I, II and III, before and after (still picture)</summary>
<p align="center"><img src="docs/images/warp-evolution.webp" width="100%" alt="Warp I, II and III: before and after"></p>
</details>

### Generators

<p align="center"><img src="docs/images/generator-evolution.webp" width="100%" alt="Subspace Generator 2.5 m and 5 m: before and after; the new 1.5 m"></p>

- **New 1.5 m generator** for small ships.
- **2.5 m and 5 m redesigned:** copper windings, moving rings and a small singularity at the core.
  Generators you have already built get the new look by themselves and keep their charge.
- **Own sound for each size:** starting up, running and shutting down.
- **Damage matters:** a destroyed generator explodes, and more strongly the more charge it holds. Grinding one down is safe.
- **New recipes** with copper wire, motors and glass, and **new build menu icons**.

The full list, with the fixes, is in the [release notes](release/RELEASE_NOTES_v0.2.0.md).

## Cinematic showcase

<p align="center">
  <a href="https://www.youtube.com/watch?v=VQg9WZVI-KY"><img src="docs/images/showcase.jpg" width="100%" alt="Watch the Subspace Drive cinematic showcase on YouTube"></a>
  <br>
  <a href="https://www.youtube.com/watch?v=VQg9WZVI-KY"><b>▶ Watch the cinematic showcase</b></a>
  <br>
  <sub>Filmed with v0.1.0, before the visual overhaul.</sub>
</p>

## Features

- **Three warp levels** with smooth acceleration and deceleration, and level changes in mid-transit.
- **Subspace Generator** in three sizes, **1.5 m**, **2.5 m** and **5 m**, with an animated singularity at its core.
- **Charge pooling:** every generator on the ship adds to one pool. Docked ships can share theirs (optional).
- **Survival energy:** consumption grows with ship mass and warp level; generators recharge from the ship's power.
  **Creative:** unlimited charge.
- **Warp visuals:** real-time space distortion, streaks and a flowing subspace field, different for each level.
- **Sound:** a set of generator sounds for each size, engage, travel and exit sounds, and spoken warnings from the ship's computer.
- **HUD:** countdown, warp level, charge, endurance and estimated range, plus a Subspace Charge section in the
  generator's terminal.
- **Free look** with the mouse during warp.
- **Safety:** obstacle detection with emergency braking, precautionary braking when the route cannot be verified, and
  automatic braking before the charge runs out or when a generator is lost.
- **Persistent charge:** stored Subspace Charge is saved with the world.

## Warp levels

| | Speed | Equivalent | Role |
|---|---:|---:|---|
| **Warp I** | 3,000 m/s | 10,800 km/h | Economical everyday travel |
| **Warp II** | 10,000 m/s | 36,000 km/h | Balanced interplanetary travel |
| **Warp III** | 30,000 m/s | 108,000 km/h | Fastest, with much higher energy use |

| Warp I | Warp II | Warp III |
|:---:|:---:|:---:|
| <img src="docs/images/warp-1.jpg" width="100%" alt="Warp I"> | <img src="docs/images/warp-2.jpg" width="100%" alt="Warp II"> | <img src="docs/images/warp-3.jpg" width="100%" alt="Warp III"> |

The ship flies straight along the heading it had when you engaged. It speeds up and slows down smoothly, and you can
switch levels while travelling: the ship eases to the new speed.

## Subspace Generator

One block, three sizes, chosen with the build menu's native size selector, like other vanilla blocks.

| 1.5 m | 2.5 m | 5 m |
|:---:|:---:|:---:|
| <img src="docs/images/generator-1.5m.webp" width="100%" alt="Subspace Generator 1.5 m running, in game"> | <img src="docs/images/generator-2.5m.webp" width="100%" alt="Subspace Generator 2.5 m running, in game"> | <img src="docs/images/generator-5m.webp" width="100%" alt="Subspace Generator 5 m running, in game"> |
| <img src="docs/images/icon-1.5m.png" width="96" alt="1.5 m build menu icon"> | <img src="docs/images/icon-2.5m.png" width="96" alt="2.5 m build menu icon"> | <img src="docs/images/icon-5m.png" width="96" alt="5 m build menu icon"> |

| Specification | 1.5 m | 2.5 m | 5 m |
|---|---:|---:|---:|
| Capacity | 500 SC | 6,000 SC | 30,000 SC |
| Maximum power input | 0.8 MW | 10 MW | 40 MW |
| Nominal recharge time | 10.4 minutes | 10 minutes | 12.5 minutes |
| Mass | 1.5 t | 12 t | 50 t |
| Best for | Small ships, short trips | Small and medium ships | Large ships and long expeditions |

The 1.5 m generator is 1 × 1 × 1.5 m and attaches by its two ends. One alone reaches Warp II; Warp III needs at least two.

Recharge times assume the ship can supply the generator's full power. With less power, charging is slower and the
available power is shared between generators.

*Generator and warp animations are game recordings; the generator before/after picture is rendered from the block models.*

## Energy: how much warp you get

**SC** is Subspace Charge, stored in the generators.

- **Heavier ships use more charge**, and **higher levels use much more.** The calculation uses the whole connected
  ship's mass plus a fixed **500 t** for establishing the subspace field.
- **Engaging costs an initial amount** of charge, and **switching up** a level pays the difference.
- **Some charge is held back** so the ship can always brake safely.
- **Generators recharge** from the ship's electrical supply. Charging **pauses during warp** and resumes afterwards.
- **More generators, more charge:** all of the ship's generators form one pool. Docked ships join it only if their
  generator's **Share Subspace Charge** is switched on.

Consumption per 1,000 t of billed mass (ship mass + 500 t):

| | Warp I | Warp II | Warp III |
|---|---:|---:|---:|
| Charge per second | 2.5 SC/s | 18 SC/s | 150 SC/s |
| To engage | 10 SC | 20 SC | 40 SC |

**Small ship:** 20 t with one full 1.5 m generator (500 SC) lasts about 6 min and 1,100 km in Warp I, or 50 s and 480 km in
Warp II.

**Medium ship:** a 250 t ship with one full 2.5 m generator (6,000 SC) is billed for 750 t.

| | Uses | Lasts about | Reaches about |
|---|---:|---:|---:|
| Warp I | 1.9 SC/s | 53 min | 9,500 km |
| Warp II | 13.5 SC/s | 7.5 min | 4,400 km |
| Warp III | 112.5 SC/s | 50 s | 1,450 km |

Afterwards the generator needs about 10 minutes at full power to refill. These are estimates: the HUD shows the live
endurance and range for your ship. The full balance model is in [docs/ENERGY.md](docs/ENERGY.md).

## Installation

**You need:** Space Engineers 2 on Steam, build **4.1.1.97** (the build this release was made and tested on), on
Windows, and the **SE2 Plugin Loader** ([Pulsar](https://github.com/SpaceGT/Pulsar)).

1. Install the plugin loader with [Pulsar-Installer](https://github.com/StarCpt/Pulsar-Installer) and start the game
   through it.
2. In Pulsar's plugin list, find **Subspace Drive** and enable it.
3. Restart the game when Pulsar asks. On the first start, Pulsar downloads and builds the plugin (about 250 MB with the
   block content), which takes a little while.

That is all: the generator blocks, models, textures, effects and sounds are included. There is no separate mod to
install.

**Check that it works:** the build menu (G) has **Movement > Subspace Drive > Subspace Generator**. The plugin log in
`%APPDATA%\SpaceEngineers2\SubspaceDrive\` says `Block content registered`.

**Update:** Pulsar updates the plugin when a new version is published; restart the game.

**Uninstall:** disable Subspace Drive in Pulsar. A world that contains Subspace Generators needs the plugin to load, so
grind the generators away first, or keep the plugin for that world.

**Existing worlds** can add the plugin at any time. Make a backup copy of a world before you try an experimental plugin
in it.

<details>
<summary>Without the plugin loader (release ZIP)</summary>

Download `SubspaceDrive-v0.2.0.zip` from [Releases](../../releases), check it against the `.sha256` file, unzip it
anywhere and double-click `launch.cmd`. It finds the game through Steam and starts it with the plugin. Use either the ZIP
or Pulsar, not both at once.
</details>

## How to use it

1. **Build** a Subspace Generator: build menu (G) > Movement > Subspace Drive > Subspace Generator, then choose
   **1.5 m**, **2.5 m** or **5 m**.
2. Put it on a **powered ship** and let it **charge**. Its terminal shows the Subspace Charge: stored charge, status,
   charge rate and time to full.
3. **Sit in a cockpit** of that ship, away from planets and out of any gravity well.
4. **Pick a warp level** with **Numpad .** (Warp I → II → III).
5. **Point the ship** where you want to go and fly straight ahead.
6. **Hold Numpad 0** through the 3-second countdown. Releasing the key cancels.
7. **Travel.** Look around with the mouse. **Numpad .** changes the level on the way.
8. **Press Numpad 0** again to drop out of warp. The ship slows down and stops.
9. Let the generators **recharge** before the next jump.

| Countdown | In warp |
|:---:|:---:|
| <img src="docs/images/countdown.jpg" width="100%" alt="Cockpit countdown"> | <img src="docs/images/cockpit-warp.jpg" width="100%" alt="Cockpit in Warp III"> |

### Controls

| Key | Action |
|---|---|
| **Numpad 0** (hold 3 s) | Engage warp; release to cancel the countdown |
| **Numpad 0** (press in warp) | Disengage |
| **Numpad .** | Next warp level (before or during warp) |
| **Mouse** | Free look during warp |

The warp keys work only while you pilot a ship with a working Subspace Generator. Leaving warp always works from the cockpit.

Keys can be changed: see [Configuration](#configuration). The terminal and inventory stay usable during warp.

### The HUD

<img src="docs/images/hud-panel.jpg" width="420" alt="Subspace Drive HUD panel">

The panel shows the stored charge (**SC**), the selected **warp level**, the **endurance** (how long you can stay in
warp) and the **estimated range**. In Creative they read ∞. During the countdown the cockpit shows 3, 2, 1, and the
corner of the screen shows short notices such as "Subspace engaged".

**Active pool rule:** the generators that are working when you engage form the pool for that trip. A generator that
drops out during warp (switched off, unpowered, damaged) does not rejoin until you disengage.

## Automatic emergency braking

<p align="center"><img src="docs/images/collision-threat.jpg" width="100%" alt="COLLISION THREAT, emergency braking"></p>

Before and during warp, Subspace Drive checks the route ahead. When something is in the way, it brakes on its own.

| Warning | What happened |
|---|---|
| **COLLISION THREAT** · Emergency braking | An obstacle (asteroid, ship, station) was found on the route; the ship stops before it |
| **ROUTE UNVERIFIED** · Precautionary braking | The route could not be checked in time, for example in a dense asteroid field; the ship stops to be safe |
| **INSUFFICIENT CHARGE** | Not enough charge to engage at this level; nothing is spent. Try a lower level or recharge |
| **AUTO-BRAKE · RESERVE REACHED** | The charge reached the braking reserve; the ship stops on its own |
| **Generator unavailable** · Subspace Generator lost | A generator failed during warp (off, unpowered, destroyed); the ship stops |

Obstacle detection is experimental and runs on an engine in development: it makes collisions much less likely, but it
cannot guarantee that a collision never happens.

## Survival notes

- The 1.5 m generator is the easiest to build; the 2.5 m needs more advanced components and the 5 m fabricator-tier ones.
- The generators draw up to 0.8 MW / 10 MW / 40 MW while charging. A ship with a small power supply charges slowly, and
  batteries alone can be drained by it.
- Warp needs open space: it is unavailable inside a gravity well or with a planet in the way.
- A save made during warp stores the ship at rest at its position on the route.
- A partly built or damaged generator is not part of the pool.
- A destroyed generator damages blocks around it: up to about 3 m away for the 1.5 m, 6 m for the 2.5 m and 10 m for the
  5 m. Empty or switched off, it does less harm.

## Configuration

Optional. Copy a file from the plugin folder into `%APPDATA%\SpaceEngineers2\SubspaceDrive\` and edit the copy there;
it is read when the game starts.

`warp.json`:

| Key | Default | Meaning |
|---|---|---|
| `accelerationSeconds` | 1.5 | Time to reach warp speed (1.5 is the minimum) |
| `decelerationSeconds` | 3 | Time to stop |
| `enableWarpIII` | true | `false` limits the selector to Warp I and II |
| `visualIntensity` | 1 | Strength of the warp visuals, 0–1 |
| `audioVolume`, `voiceVolume`, `generatorVolume` | 0.45, 0.8, 0.6 | Sound levels, 0–1 |

`keys.json` rebinds the keys, using the game's key names: `{"toggle": "Keyboard::F6", "cycle": "Keyboard::F7"}`.

`subspace.json` holds the energy balance (consumption, engage cost, reserve); see [docs/ENERGY.md](docs/ENERGY.md).
Generator capacity, power and mass are part of the block and are not changed by this file.

## Known limitations

- **Single-player only** (Creative and Survival). Multiplayer and dedicated servers are not supported.
- **Game build coupling:** made for build 4.1.1.97. A game update can disable features until the plugin is updated;
  the plugin then logs which ones and leaves the game running normally.
- **No warp near planets:** warp needs to start outside gravity, and a planet in the route ends it early.
- **Asteroid fields:** where the route cannot be confirmed in time, the drive brakes as a precaution, which can
  interrupt warp in dense fields.
- **Ships only:** loose objects and characters outside the ship are not carried along. An NPC on or inside your ship
  prevents warp from starting; NPCs elsewhere do not matter.
- **First install size:** about 250 MB, mostly generator textures.

## Reporting bugs

Open an issue on [GitHub](../../issues) with what you did, what happened and your game build. Please attach:

- the newest `SubspaceDrive_*.log` and the newest folder under `diag\` from `%APPDATA%\SpaceEngineers2\SubspaceDrive\`;
- the game log from `%APPDATA%\SpaceEngineers2\Temp\Logs\` if the game crashed.

The plugin keeps its last 20 diagnostic sessions there (a few MB each) and sends nothing anywhere.

## Licence and credits

Code and original content: [MIT](LICENSE) © 2026 Tomáš Chytil. Third-party components and the parts that are not
covered by the MIT licence: [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

Thanks to [LordXaosa](https://github.com/LordXaosa) for the fix that keeps distant NPCs from stopping warp.

Built with [Harmony](https://github.com/pardeike/Harmony) and loaded by [Pulsar](https://github.com/SpaceGT/Pulsar).
Space Engineers 2 is a trademark of Keen Software House; this project is not affiliated with or endorsed by Keen
Software House.

Building from source and the development notes: [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md).
