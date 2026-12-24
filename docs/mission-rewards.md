# Mission rewards: set what your missions pay

<!-- diataxis: how-to -->

**Mission Rewards** on the launcher's **Settings** page sets the medals, XP and requisition a finished mission pays. It
has two pages, and your missions pay by the one you choose:

| Page | How a mission pays |
| --- | --- |
| HellForge Style Rewards (the default) | a set amount for each difficulty |
| Helldivers II Style Rewards | worked out from what the squad did, as the live game does |

Each page keeps its own values, so you can switch between them without losing any.

## Change a reward

1. Open **Settings** and find **MISSION REWARDS**, under **MULTIPLAYER**.
2. Choose a page.
3. Type a new value in a box. It is saved at once. An emptied box goes back to its default.
4. Start a session. A change applies to the missions you finish in it.

The section is locked while a session runs. Stop the session to change a value.

Your weapon earns the same XP as you do, on both pages. Samples are paid as you collect them.

## HellForge style

| Value | Pays |
| --- | --- |
| Medals | medals for a won mission, shown on the war table |
| Mission XP | your level's XP for a won mission |
| Requisition | requisition slips for a won mission |
| XP for each completed objective | added to the mission's XP, won or lost, for up to 20 objectives (50) |
| Mission XP a lost mission pays, in % | the share of the mission's XP that a lost mission pays (50) |

**Standard** puts HellForge's own values back. **Accelerated** pays two to three times the medals and XP from D2 on, and
at least four times the requisition. D1 pays 2 medals, 200 XP and 800 requisition; D11 pays 40, 5,000 and 20,000. You can
still edit any box after either one.

## Helldivers II style

The mission's XP and requisition are the sum of these rows, times the difficulty's multiplier:

| Row | XP | Requisition |
| --- | --- | --- |
| Main objective completed | 100 | 500 |
| Each side objective | 50 | 200 |
| Eradicate objective, per difficulty level | 20 | 100 |
| Each 1% of mission time left | 1 | 4 |
| Each Helldiver extracted | 20 | 50 |
| Each light, medium, heavy outpost, mega nest or fortress | 5, 10, 20, 40 | 50, 100, 150, 200 |

Medals are not multiplied. They depend on the difficulty and on how many missions of the operation you have won:

| Difficulty | Multiplier | Medals for missions 1, 2 and 3 |
| --- | --- | --- |
| 1 | 1 | 1 |
| 2 | 1 | 2 |
| 3 | 1.25 | 2, 4 |
| 4 | 1.5 | 3, 5 |
| 5 | 1.75 | 4, 6, 8 |
| 6 | 2 | 5, 7, 9 |
| 7 | 2.5 | 6, 8, 10 |
| 8 | 3 | 7, 10, 12 |
| 9 | 3.5 | 8, 11, 14 |
| 10 | 4 | 9, 12, 15 |
| 11 | 6 | 14, 17, 20 |

A won D10 mission with four side objectives, four Helldivers extracted, 40% of the time left and eight outposts (two
light, three medium, two heavy, one mega) adds up to 540 XP and 2,560 requisition. Times 4, it pays 2,160 XP and 10,240
requisition.

- A lost mission still pays for what the squad did. It has no time bonus and no medals.
- The time bonus needs at least one Helldiver to extract.
- Difficulty 11 is not in the live game, so its values are HellForge's own.

**Real game** puts every box of this page back to the values above. **Accelerated** fills the page with these, and you can
still edit any box after either one:

| Difficulty | Multiplier | Medals for missions 1, 2 and 3 |
| --- | --- | --- |
| 1 | 1 | 2 |
| 2 | 1.5 | 4 |
| 3 | 2 | 6, 8 |
| 4 | 2.5 | 8, 10 |
| 5 | 3 | 10, 12, 14 |
| 6 | 3.5 | 13, 15, 18 |
| 7 | 4 | 16, 19, 22 |
| 8 | 5 | 20, 24, 28 |
| 9 | 6 | 25, 30, 35 |
| 10 | 8 | 30, 35, 40 |
| 11 | 10 | 40, 50, 60 |

It also changes four XP prices: a light outpost gives 10, a medium one 20, a heavy one 30, and each Helldiver extracted
10. The requisition prices stay the live game's. The game's results screen shows the prices and the multiplier you set.

HellForge has no contact with the live game's server. The prices of time, extraction and outposts are in the game
itself. The others are what players recorded from the live game.

## Limits

A mission pays at most what a profile holds: 250 medals and 50,000 requisition.

## The file

The installation's `mission-rewards.json` holds only the values you changed. Deleting it restores the defaults. `style`
is `hellforge` or `helldivers2`.

```json
{
  "style": "helldivers2",
  "difficulties": { "10": { "medals": 12, "experience": 1800 } },
  "objectiveExperience": 75,
  "lostMissionPercent": 25,
  "helldivers2": {
    "prices": { "timeLeft": { "experience": 2 } },
    "multipliers": { "11": 4.5 },
    "medals": { "11": [10, 13, 16] }
  }
}
```

The names in `prices` are `mainObjective`, `sideObjective`, `scaledObjective` (Eradicate), `timeLeft`, `diverExtracted`,
`smallOutpost`, `mediumOutpost`, `largeOutpost` and `megaOutpost`.

Each session's `backend/mission-rewards.log` says what each mission paid. A line that names rows with no known price
means the mission reported something HellForge cannot price: please open an issue with that line.
