# DeckSim: a Monte Carlo simulator for a Terra, Herald of Hope Commander deck

DeckSim plays a Commander deck alone ("goldfishing") for 8 turns, many times, and scores it. It answers one question: does a change to the deck make it better at the Terra plan, and faster at closing a game?

It is also a worked Verifiable.NET sample. It shows the sandwich pattern: a small **proved kernel** decides every number, and an **unverified shell** owns the shuffles, the zones and the loop.

## Run it

```bash
dotnet run --project samples/DeckSim/DeckSim -c Release -- compare stock upgraded --trials 1000
dotnet run --project samples/DeckSim/DeckSim -c Release -- run my-deck.json --trials 5000 --seed 7
dotnet run --project samples/DeckSim/DeckSim -c Release -- trace upgraded --seed 3
```

| Command | What it does |
| --- | --- |
| `run <deck>` | Runs N trials and prints the mean scores. |
| `compare <a> <b>` | Runs both decks on the same N seeds (paired) and prints the differences. |
| `trace <deck>` | Plays one game and prints each action. |

`<deck>` is a JSON file, or `stock`, `upgraded` or `cantrip`. Options: `--trials N` (default 1000), `--seed S` (default 1), `--turns T` (default 8), `--no-disruption`. Exit code 3 means bad input.

Sample output (1,000 paired seeds):

```text
Terra stock (illustrative)      F 0.022   TTK40 8.40   kill rate 42 %
Terra upgraded (illustrative)   F 0.087   TTK40 8.29   kill rate 49 %
Paired over 1000 seeds: ΔF = +0.065, ΔTTK = -0.11 turns
```

## Deck files

```json
{ "name": "My Terra list",
  "commander": { "name": "Terra, Herald of Hope", "mv": 3, "type": "Creature", "power": 3, "tags": ["evasion"] },
  "cards": [
    { "name": "Plains", "count": 9, "type": "Land" },
    { "name": "Viscera Seer", "mv": 1, "type": "Creature", "power": 1, "tags": ["sac_outlet"] } ] }
```

The loader refuses a deck that is not exactly 99 cards plus the commander, and any unknown type or tag. Tags are the spec's identifiers: `mill`, `loot`, `sac_outlet`, `self_sac`, `fodder`, `ramp`, `reanimate`, `death_draw`, `death_drain`, `death_mana`, `etb_value`, `evasion`, `evasion_enabler`, `haste_enabler`, `removal`, `protection`.

The bundled `stock` and `upgraded` lists are **illustrative**, not a published decklist. They share 85 cards. Stock adds 8 big creatures with power above 3 and 6 single-target removal spells. Upgraded replaces those 14 with creatures and permanents of power 3 or less that do two jobs (for example removal plus a body to sacrifice). Tag your own list to test it.

## Layout

| Part | Where | Proved? |
| --- | --- | --- |
| Terra's rule, mana payment, TTK, S_close, S_int, S_syn, F | `DeckSim.Kernel/` (`[assembly: Verifiable]`) | Yes, by Z3 at build time |
| Zones, turn phases, greedy casting, disruption, Monte Carlo | `DeckSim/Simulator.cs`, `MonteCarlo.cs` | No: run-time checks and tests |
| Deck JSON, CLI | `DeckSim/DeckLoader.cs`, `Program.cs` | No |
| VC-1 to VC-5 tests | `tests/Verifiable.Samples.Tests/DeckSimTests.cs` | Tests and properties |

## Verification conditions

| Condition | How it is checked |
| --- | --- |
| VC-1 zone partition | The simulator checks the six zones hold exactly 100 distinct cards after every phase, in every trial. A breach throws. |
| VC-2 commander containment | Same check: the commander is never in the graveyard or exile. All moves to those zones go through one method that sends the commander to the command zone and adds 2 tax (INV-2). |
| VC-3 Terra's target | `TerraRules.IsTerraLegal` is proved to equal `Creature && power <= 3`. Terra picks targets only through it, and the shell checks again before the move. A test with only power-4 creatures shows zero returns. |
| VC-4 zero clock | **Proved for all inputs**: `CloseoutMilli` is 0 when final pressure is 0, and `FitnessMilli` is 0 when any pillar is 0. A test also runs the 37-land, 62-cantrip deck 1,000 times and sees F = 0 every time. |
| VC-5 upgrade sensitivity | A test runs 1,000 paired seeds: upgraded has higher mean F and lower mean TTK. |

## Model decisions

The spec leaves some formulas and policies open. These are the choices, all in one place:

| Topic | Choice |
| --- | --- |
| Mana (Phase 1) | Lands on the battlefield + ramp permanents + ramp spells already resolved. Treasures are separate and persist. |
| Combat clock | Damage = power × 1.4 for evasive attackers (plus the best k non-evasive ones, k = evasion enablers), × 1.0 otherwise. Stored in tenths, so it is exact. Tokens do not attack. |
| Drain | 3 damage per `death_drain` trigger (1 to each of 3 opponents), counted toward the 40 as the spec says. |
| S_syn per event | mean μ_strat of the triggered permanents × m^(1 + 0.35). Events: a death (payoffs plus the sacrifice source), a reanimation, an `etb_value` entry, and a mill or loot that puts a Terra target in the graveyard. |
| S_syn normalised | raw / (raw + 25 points), so it lies in [0, 1). Dead-draw turns cost 1.5 points each. |
| S_close | Half for speed, (T_max + 1 − TTK) / T_max, plus half for reach, min(P, 40) / 40. It is 0 exactly when the deck deals no damage. |
| S_int | Mean resilience of the checks faced; 1 when a trial faced none. |
| F | S_syn × S_close × S_int, each in [0, 1]. |
| Disruption pool | After each of turns 1 to 7: 60 % chance of one event; threat 50 %, wipe 25 %, graveyard hate 25 %. It uses its own random stream, so paired decks face the same events. Both streams use a small SplitMix64 generator (`SeededRng`), so a seed replays the same trial on any .NET version. |
| Held interaction | Instant and sorcery removal or protection is not cast in the main phase. It is cast from hand in answer to a threat or wipe, with the mana left open (INV-4). |
| Mill and loot size | `mill` mills 3, `loot` draws 2 and discards 2 (Terra targets first). Creatures with `mill` also mill when they attack. |
| Haste from the graveyard | A `haste_enabler` that is a creature (Anger) counts from the graveyard. |
| VC-4 commander | The cantrip deck's commander has power 0, so that P(T_max) = 0 holds as the spec states. |
