# Subspace Drive v0.2.0: Visual Overhaul

New warp effects, redesigned generators, a new 1.5 m generator for small ships, and new generator sounds.

![Warp I, II and III, the three Subspace Generators](https://raw.githubusercontent.com/ChytilTomas/SE2SubspaceDrive/v0.2.0/docs/images/hero.jpg)

## New look

**Warp:** streams of energy run along the ship and close ahead of it, in a different colour for each level. Engaging breaks
through a rippling boundary that sweeps past the hull and the cockpit windows.

![Warp before and after](https://raw.githubusercontent.com/ChytilTomas/SE2SubspaceDrive/v0.2.0/docs/images/warp-before-after.webp)

**Generators:** the 2.5 m and 5 m are redesigned, with copper windings, moving rings and a small singularity at the core.
Generators you have already built get the new look by themselves and keep their charge.

![Generators before and after](https://raw.githubusercontent.com/ChytilTomas/SE2SubspaceDrive/v0.2.0/docs/images/generator-evolution.webp)

## Added

- **Subspace Generator 1.5 m:** 500 SC, 0.8 MW, 1.5 t. It attaches by its two ends. One alone reaches Warp II; Warp III
  needs at least two.
- **Own sound for each generator size:** starting up, running and shutting down.
- **Generator damage:** a destroyed generator explodes and damages blocks around it, more strongly the more charge it
  holds. Grinding one down is safe.
- **New build menu icons** for all three sizes.

## Changed

- **Recipes** of the 2.5 m and 5 m generators now use copper wire, motors and glass in place of some of the plates.
  Mass, capacity and charging are unchanged.
- **Warp keys** react only while you pilot a ship with a working Subspace Generator. Leaving warp always works from the
  cockpit.

## Fixed

- NPCs elsewhere in the world no longer stop warp. An NPC on or inside your ship still prevents it from starting. Based on
  a contribution by [LordXaosa](https://github.com/LordXaosa), thank you!
- Quitting the game during warp could crash it.

Warp speeds, energy use, the HUD, emergency braking and the voice warnings are the same as in v0.1.0-alpha.

## Install or update

- **With the SE2 Plugin Loader ([Pulsar](https://github.com/SpaceGT/Pulsar)):** enable **Subspace Drive** in the plugin
  list and restart. An existing installation updates once the plugin list has the new version.
- **Without it:** download `SubspaceDrive-v0.2.0.zip`, check it against the `.sha256` file, unzip it into a new folder and
  run `launch.cmd`.

Requires Space Engineers 2 build **4.1.1.97** on Windows (Steam). The download is about 230 MB, mostly generator textures.

## Known limitations

- Single-player only (Creative and Survival). No multiplayer or dedicated servers.
- Made for game build 4.1.1.97; a game update can disable features until the plugin is updated.
- Warp needs open space outside gravity wells; dense asteroid fields can trigger precautionary braking.
- Obstacle detection makes collisions much less likely but cannot rule them out.

Back up your worlds before trying an experimental plugin. A world with Subspace Generators needs the plugin to load them.
