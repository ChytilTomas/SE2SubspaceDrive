# Subspace Drive — First Public Alpha (v0.1.0-alpha)

**Redefine the distance.** The first public alpha of Subspace Drive, an experimental propulsion prototype for
Space Engineers 2.

▶ [Watch the cinematic showcase](https://www.youtube.com/watch?v=VQg9WZVI-KY)

## What's in it

- **Three warp levels:** Warp I 3,000 m/s, Warp II 10,000 m/s, Warp III 30,000 m/s, with smooth acceleration and
  deceleration and level changes in mid-transit.
- **Subspace Generator** in two native sizes, **2.5 m** (6,000 SC, 10 MW) and **5 m** (30,000 SC, 40 MW), with an
  animated plasma core.
- **Survival energy management:** consumption by ship mass and warp level, charge pooling across the ship's generators,
  a braking reserve, and recharging from the ship's power. **Creative:** unlimited charge.
- **Automatic emergency braking** for obstacles on the route, precautionary braking when the route cannot be verified,
  and auto-braking at the charge reserve or when a generator is lost.
- **Warp visuals and sound:** space distortion, streaks and a subspace field that differ per level, plus original
  generator, engage, travel and exit sounds, and spoken warnings from the ship's computer.
- **HUD and terminal:** countdown, level, charge, endurance and range; a Subspace Charge section in the generator's
  terminal.
- **Block content included:** no separate mod to install.

## Install

With the SE2 Plugin Loader ([Pulsar](https://github.com/SpaceGT/Pulsar)): enable **Subspace Drive** in the plugin list
and restart. Without it: download `SubspaceDrive-v0.1.0-alpha.zip`, verify it, unzip it and run `launch.cmd`.

Requires Space Engineers 2 build **4.1.1.97** on Windows (Steam).

## Controls

| Key | Action |
|---|---|
| Numpad 0 (hold 3 s) | Engage warp; release to cancel |
| Numpad 0 (in warp) | Disengage |
| Numpad . | Next warp level |
| Mouse | Free look during warp |

## Known limitations

- Single-player only (Creative and Survival). No multiplayer or dedicated servers.
- Made for game build 4.1.1.97; a game update can disable features until the plugin is updated.
- Warp needs open space outside gravity wells; dense asteroid fields can trigger precautionary braking.
- Obstacle detection makes collisions much less likely but cannot rule them out.
- Download size about 160 MB, mostly generator textures.

Back up your worlds before trying an experimental plugin. A world with Subspace Generators needs the plugin to load them.

## Checksums

| File | SHA-256 |
|---|---|
| `SubspaceDrive-v0.1.0-alpha.zip` | `ZIP_SHA256` |

Built from commit `RELEASE_COMMIT`. `SHA256SUMS.txt` inside the ZIP lists every file.
