"""Energy balance comparison: the current model (A) against model D (+250 t baseline), per mass, generator set and warp level.
Reproduces SubspaceBudget.Estimate / Rate / EngageCost / Reserve (planning/BALANCE_MODELS.md). Output: markdown on stdout.
    python tools/balance-table.py > planning/BALANCE_COMPARISON.md   (header text added by hand)
"""
SPEED = [3000, 10000, 30000]          # m/s
RATE = [1, 5, 20]                      # SC/s per 1,000 t
ENGAGE = [10, 20, 40]                  # SC per 1,000 t
ACCEL, BRAKE, MARGIN = 1.5, 3.0, 2.0
STD, CAP = 6000, 24000                 # SC
CONFIGS = [("1 Standard", STD), ("1 Capital", CAP), ("2 Standard", 2 * STD), ("Standard + Capital", STD + CAP), ("2 Capital", 2 * CAP)]
MASSES = [250, 500, 1000, 3327, 10000]
LEVELS = ["I", "II", "III"]
CROSSING_KM, HOP_KM = 3800, 85         # measured: cluster to cluster, within a cluster (research 21.1)


def k(model, t):
    return t / 1000 if model == "A" else 0.25 + t / 1000


def estimate(model, t, level, capacity):
    f = k(model, t)
    r, e = RATE[level] * f, ENGAGE[level] * f
    reserve = r * (BRAKE + MARGIN)
    cruise = (capacity - e - reserve - r * ACCEL) / r
    if cruise < 0:
        return None
    seconds = ACCEL + cruise + BRAKE
    metres = SPEED[level] * (ACCEL / 2 + cruise + BRAKE / 2)
    return seconds, metres / 1000


def trip_cost(model, t, level, km):
    f = k(model, t)
    seconds = km * 1000 / SPEED[level] + (ACCEL + BRAKE) / 2
    return ENGAGE[level] * f + RATE[level] * f * seconds


def minimum(model, t, level):
    f = k(model, t)
    return f * (ENGAGE[level] + RATE[level] * (BRAKE + MARGIN + ACCEL + 1))   # gate E8: engage + reserve + rate x (1.5 + 1) s


def fmt_time(s):
    return f"{s:.0f} s" if s < 180 else f"{s / 60:.1f} min" if s < 6000 else f"{s / 3600:.1f} h"


def cell(model, t, level, cap):
    r = estimate(model, t, level, cap)
    return "n/a" if r is None else f"{fmt_time(r[0])} · {r[1]:,.0f} km"


def main():
    print("## 1. Range and duration on one full charge (flown to the reserve auto-brake)\n")
    print("A = current model, D = +250 t baseline. Each cell: A / D.\n")
    for name, cap in CONFIGS:
        print(f"### {name} ({cap:,} SC)\n")
        print("| Mass | Warp I | Warp II | Warp III |")
        print("| --- | --- | --- | --- |")
        for t in MASSES:
            print(f"| {t:,} t | " + " | ".join(f"{cell('A', t, l, cap)}<br>**D** {cell('D', t, l, cap)}" for l in range(3)) + " |")
        print()
    print("## 2. Range ratio D / A (same ship, same generators; independent of the generator set and the level)\n")
    print("| Mass | D / A |\n| --- | --- |")
    for t in MASSES:
        print(f"| {t:,} t | {k('A', t) / k('D', t):.2f}x |")
    print("\n## 3. Cost of a trip, in SC and as a share of one Standard generator (6,000 SC)\n")
    print(f"A {CROSSING_KM:,} km crossing (cluster to cluster) and an {HOP_KM} km hop (within a cluster). Each cell: A / D.\n")
    for km in (CROSSING_KM, HOP_KM):
        print(f"### {km:,} km\n")
        print("| Mass | Warp I | Warp II | Warp III |")
        print("| --- | --- | --- | --- |")
        for t in MASSES:
            cells = []
            for l in range(3):
                a, d = trip_cost("A", t, l, km), trip_cost("D", t, l, km)
                cells.append(f"{a:,.0f} SC ({100 * a / STD:.1f} %)<br>**D** {d:,.0f} SC ({100 * d / STD:.1f} %)")
            print(f"| {t:,} t | " + " | ".join(cells) + " |")
        print()
    print("## 4. Minimum charge to engage (gate E8: engagement cost + reserve + rate x 2.5 s), SC and share of one Standard\n")
    print("| Mass | Warp I | Warp II | Warp III |\n| --- | --- | --- | --- |")
    for t in MASSES:
        cells = []
        for l in range(3):
            a, d = minimum("A", t, l), minimum("D", t, l)
            cells.append(f"{a:,.0f} ({100 * a / STD:.1f} %)<br>**D** {d:,.0f} ({100 * d / STD:.1f} %)")
        print(f"| {t:,} t | " + " | ".join(cells) + " |")
    print("\n## 5. Charging\n")
    print("Capacity / charging power is 600 s for every configuration (6,000 SC at 10 MW, 24,000 SC at 40 MW): a full recharge takes 10 minutes when the grid supplies the full charging power, and capacity / available power otherwise. Model D changes nothing here.\n")


if __name__ == "__main__":
    main()
