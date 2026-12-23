# Subspace Drive: energy model

This page describes the Survival energy balance in v0.2.0. In Creative, generators are still
required but their charge is unlimited.

## Units

- **SC** (Subspace Charge) is stored in Subspace Generators. 1 SC = 1 MJ (1,000 kW·s), the game's native container
  unit.
- A generator recharges at its full power input: 0.8 MW = 0.8 SC/s (1.5 m), 10 MW = 10 SC/s (2.5 m),
  40 MW = 40 SC/s (5 m).

| Subspace Generator | 1.5 m | 2.5 m | 5 m |
|---|---:|---:|---:|
| Capacity | 500 SC | 6,000 SC | 30,000 SC |
| Power input | 0.8 MW | 10 MW | 40 MW |
| Recharge, empty to full | 10.4 min | 10 min | 12.5 min |
| Mass | 1.5 t | 12 t | 50 t |

## Billed mass

Warp is priced on the **billed mass**:

```
billed mass = whole connected ship mass (generators included) + 500 t
mass factor = billed mass / 1,000 t
```

The 500 t baseline is the cost of establishing the subspace field. It applies to billing only; physics, movement and
collisions use the real mass. A docked ship counts towards the mass, and its generators join the pool only when their
**Share Subspace Charge** is on.

## Costs

Per 1,000 t of billed mass:

| | Warp I | Warp II | Warp III |
|---|---:|---:|---:|
| Speed | 3,000 m/s | 10,000 m/s | 30,000 m/s |
| Consumption | 2.5 SC/s | 18 SC/s | 150 SC/s |
| Engagement | 10 SC | 20 SC | 40 SC |

Multiply by the mass factor:

```
rate     = consumption × mass factor          (SC/s)
engage   = engagement  × mass factor          (SC, paid once at activation)
reserve  = rate × (braking 3 s + margin 2 s)  (SC, kept back for a safe stop)
```

- **Activation** needs the engagement cost, the braking reserve, and the charge for acceleration (1.5 s) plus one second
  of cruise. With less, warp shows **INSUFFICIENT CHARGE** and nothing is spent.
- **Switching up** pays only the difference between the engagement costs of the two levels. Switching down costs and
  refunds nothing, and going back up to a level already paid for this trip is free. Switching around is never cheaper
  than engaging at the highest level directly.
- **Billing level:** after switching down, consumption stays at the faster level until the ship has slowed into the
  lower level's speed band.
- **Auto-brake:** when the next step would leave no more than the reserve, the ship brakes on its own
  (**AUTO-BRAKE · RESERVE REACHED**).
- **Recharging pauses during warp** and resumes once the ship has stopped.

## Endurance and range

The HUD estimate, from rest with the engagement not yet paid:

```
cruise    = (stored − engage − reserve − rate × 1.5 s) / rate
endurance = 1.5 s + cruise + 3 s
range     = speed × (0.75 s + cruise + 1.5 s)
```

### Worked example

A 250 t ship with one full 2.5 m generator (6,000 SC):

- billed mass = 250 t + 500 t = 750 t, mass factor 0.75
- Warp II: rate = 18 × 0.75 = 13.5 SC/s, engage = 20 × 0.75 = 15 SC, reserve = 13.5 × 5 = 67.5 SC
- cruise = (6,000 − 15 − 67.5 − 13.5 × 1.5) / 13.5 ≈ 437 s
- endurance ≈ 1.5 + 437 + 3 ≈ 442 s (about 7.4 min); range ≈ 10,000 m/s × 439 s ≈ 4,390 km

### Tables

Endurance / range from one full generator, by ship mass:

**One 1.5 m generator (500 SC)**

| Ship mass | Warp I | Warp II | Warp III |
|---:|---:|---:|---:|
| 20 t | 6 min / 1,129 km | 50 s / 481 km | cannot engage |
| 50 t | 6 min / 1,066 km | 47 s / 451 km | cannot engage |
| 100 t | 5 min / 975 km | 43 s / 409 km | cannot engage |
| 250 t | 4 min / 775 km | 34 s / 317 km | cannot engage |
| 1,000 t | 2 min / 375 km | 15 s / 132 km | cannot engage |

**One 2.5 m generator (6,000 SC)**

| Ship mass | Warp I | Warp II | Warp III |
|---:|---:|---:|---:|
| 100 t | 67 min / 11,975 km | 9 min / 5,502 km | 64 s / 1,864 km |
| 250 t | 53 min / 9,575 km | 7 min / 4,391 km | 51 s / 1,464 km |
| 500 t | 40 min / 7,175 km | 6 min / 3,280 km | 38 s / 1,064 km |
| 1,000 t | 27 min / 4,775 km | 4 min / 2,169 km | 24 s / 664 km |
| 3,000 t | 11 min / 2,032 km | 92 s / 899 km | 9 s / 207 km |
| 10,000 t | 4 min / 661 km | 29 s / 264 km | cannot engage |

**One 5 m generator (30,000 SC)**

| Ship mass | Warp I | Warp II | Warp III |
|---:|---:|---:|---:|
| 100 t | 333 min / 59,975 km | 46 min / 27,724 km | 6 min / 9,864 km |
| 250 t | 267 min / 47,975 km | 37 min / 22,169 km | 4 min / 7,864 km |
| 500 t | 200 min / 35,975 km | 28 min / 16,613 km | 3 min / 5,864 km |
| 1,000 t | 133 min / 23,975 km | 18 min / 11,058 km | 2 min / 3,864 km |
| 3,000 t | 57 min / 10,261 km | 8 min / 4,708 km | 55 s / 1,579 km |
| 10,000 t | 19 min / 3,404 km | 3 min / 1,534 km | 17 s / 436 km |

Generators add up: two generators give twice the charge. Ranges assume an unobstructed straight route.

## Tuning

`subspace.json` holds the values above. To change them, copy it from the plugin folder to
`%APPDATA%\SpaceEngineers2\SubspaceDrive\subspace.json`, edit the copy and restart the game.

| Key | Default | Meaning |
|---|---|---|
| `referenceMassTonnes` | 1000 | Mass the per-tonne values refer to |
| `baselineTonnes` | 500 | Field baseline added to the ship mass |
| `reserveMarginSeconds` | 2 | Safety margin on top of the braking time |
| `rateSCps` | [2.5, 18, 150] | Consumption, Warp I–III |
| `engageCostSC` | [10, 20, 40] | Engagement cost, Warp I–III |

The capacity, power and mass keys in the file are informational: those values are part of the generator blocks.
