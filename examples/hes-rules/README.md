# Experimental local mission rules (JSON v1)

**For evaluation on a test profile.** This branch builds on co-op reward delivery and objective-based mission payouts. It lets each player use different prices for the same mission. No launcher editor or native mod interface is included.

**Known limit.** If all 256 mission bindings are retained, a new binding can fail and prevent a payout. See the retention rules below.

This folder holds the experimental Local rules examples. The local backend reads one JSON overlay at session start and uses it for mission payouts, forecasts and reward rows. It is not a public SDK, a Host-consent feature or a Strict lobby policy.

## Scope: Local only

- **Local** applies one local document to one local profile's backend session. Each side in co-op keeps its own local rules.
- **Host** consent and **Strict** admission are not built in. They stay research models and are not enabled by this folder.
- No public ABI, launcher option, CLI command or JSON output is added. The setting is only the `HELLFORGE_HES_RULES` environment variable.

## Enable and disable

Start a backend session with a file path:

```powershell
$env:HELLFORGE_HES_RULES = "<repository>/examples/hes-rules/changed.json"
```

The backend reads the file once when the session starts. It builds `RewardEntries`, the operation forecast and the session snapshot from that document.

To disable the setting, remove the variable and start a new session:

```powershell
Remove-Item Env:HELLFORGE_HES_RULES
```

A new session without the variable uses normal HellForge Hmo5 rules for new missions. A clean profile with no saved state stays unchanged. Missions already bound to a saved snapshot keep that snapshot.

The backend never watches the file and never reloads it during a session. Restart the backend session to apply a new file.

## Document schema and ranges

| Field | Required | Type and range | Meaning |
| --- | --- | --- | --- |
| `version` | yes | integer `1` | Document schema version. |
| `civilianPenalty` | no | integer `0..10000` | Requisition deducted per civilian before the difficulty multiplier. |
| `rows` | no | object, at most 64 entries | Overrides for existing non-step Hmo5 row ids. |
| `rows.<id>.xp` | yes | integer `0..1000000` | Experience for that row. |
| `rows.<id>.r` | yes | integer `0..1000000` | Requisition for that row. |
| `steps` | no | object, at most 64 entries | Overrides for existing operation step medals, D1 to D10. |
| `steps.<id>` | yes | integer `0..100` | Medals for that step row. |

File size is limited to 16,384 bytes. Row and step keys are canonical decimal id32 strings from the Hmo5 tables. Unknown fields, unknown ids, duplicate keys, negative or fractional numbers, wrong types and overflows reject the whole document. Error codes are `empty`, `too_large`, `invalid_json`, `invalid_shape`, `duplicate_key`, `unknown_field`, `missing_field`, `unsupported_version`, `unknown_id`, `not_integer`, `negative`, `overflow`, `missing_file` and `unreadable_file`.

The compiler sorts rows and steps by numeric id and writes a canonical normalized overlay. It computes a stable lowercase SHA-256 `rulesId` from the compiled rules. Key order, whitespace and equivalent empty objects produce the same `rulesId`.

Priorities and fallbacks:

- `rows` changes only XP and requisition for listed row ids.
- `steps` changes only medals for listed operation step ids.
- `civilianPenalty` changes only the per-civilian requisition deduction.
- Omitted fields, all other rows, multipliers, base difficulty values, objective XP and defeat rules stay as Hmo5.
- A no-badge win uses the standard difficulty fallback. Partial reports keep separate fallbacks for XP/R and medals.

## When rules are fixed

At backend start, a valid file is compiled into one session snapshot. The snapshot is stored in the hidden `progression.hesRulesV1` section and is not returned by `GET /Progression`.

- A local `Mission/Start` binds its mission id to the session snapshot before the reply is returned.
- A guest without a local Start binds at its first valid relay delivery, before the first credit.
- An already bound mission never re-evaluates against a later file or session.
- A changed file during an open session changes nothing until a new session starts.
- A copied or restored profile keeps its profile identity and saved snapshots.
- Two different profiles keep separate snapshots and mission bindings.

If a guest has no local event before its first delivery, old rules from before a file change or restart are unknown. First credit binds the current active session rules, or Hmo5 when the setting is absent in recovery-only mode. No historical recovery is promised in that case.

## Repeats, errors and recovery

- A repeated `End` or relay frame pays zero. Existing mission receipts, 60-day coop receipts, the 64-entry paid list and the host outbox still prevent a second payout.
- A missing, unreadable, invalid or oversized configured file applies no fragments and does not create or overwrite state.
- A refused local `End` pays zero and does not mark the mission paid. A refused guest delivery pays zero, sends no ACK and leaves the host queue intact.
- Bound missions keep working when the file changes, disappears, becomes unreadable or the variable is cleared. They use their saved snapshot.
- A damaged hidden state or snapshot fails closed: zero payout, no ACK and no profile write. Fix the file and start a new session, or restore a profile backup. The backend does not auto-repair state.
- A local-Start binding survives restarts and disabled settings. New missions after a disabled setting use Hmo5 and stay unbound.
- Up to 256 active mission bindings are kept. Old unreferenced bindings older than 60 days are pruned only when no pending outbox, receipt or paid entry references them. A full table refuses the new binding instead of silently evicting a protected one.

## Screens and limits

The backend provides the data responses for end-of-mission screens: `GET /Mission/RewardEntries` has 45 badge rows, `Operation/Create` carries the operation medal forecast, and `Mission/end` carries rewards and the difficulty multiplier.

This does not prove in-game screen rendering. The client can cache `RewardEntries` until a new login, and the four summary screens were not verified live. There is no hot reload, no D11 price table, and no claim for live two-PC co-op. A defeat pays half base XP plus objective XP with no requisition or medals.

## Comparison with `mission-rewards.json`

The comparison uses [the settings proposal in PR #1](https://github.com/LLSWeeD/HellForge/pull/1) at `922d200f`. It describes that revision only. Local v1 does not import this file.

| Area | What transfers exactly | What is lost or unsupported |
| --- | --- | --- |
| Default D5 data | Both produce the same XP and medals for the three known D5 fixtures. Main objective `120/600` maps to row `889185878` with the same XP/R difference. | HellForge default adds different base values. HD2-style R differs by 307 on fixture 3 because `mission-rewards.json` has no civilian penalty. |
| Prices | Existing Hmo5 id32 row prices map directly to `rows.<id>.xp` and `rows.<id>.r`. Existing step ids map to `steps.<id>` medals for D1 to D10. | Named objective types (`mainObjective`, `sideObjective`, outposts and others) are not accepted. Several HES ids can share one named type. D11 prices do not exist. |
| Style and bases | Nothing beyond the Hmo5 baseline. | `style`, per-difficulty base experience/requisition/medals, `objectiveExperience`, `lostMissionPercent` and difficulty multipliers are unsupported. |
| Civilian penalty | HES has `civilianPenalty` (default 25), deducted before the multiplier. | The proposal has no penalty and prices civilian kills at zero. |
| Validation | Both reject broken JSON. HES reports structured codes. | The proposal clamps individual fields (64 KiB, higher caps). HES is strict and rejects the whole 16 KiB document. |
| Timing | Both use mission IDs to detect repeats. | The proposal re-reads the file on `End`. HES fixes a session snapshot at start and binds at `Start` or first guest credit. There is no hot reload in Local. |
| Input source | One JSON path per backend session. | The proposal uses `--mission-rewards` or `mission-rewards.json` in the host root. Local uses only `HELLFORGE_HES_RULES`. |

D5 totals for the three synthetic fixtures (XP / requisition / medals)

| Rules | Fixture 1 | Fixture 2 | Fixture 3 | Total |
| --- | --- | --- | --- | --- |
| Proposal HellForge default | 400/1000/4 | 400/1000/4 | 400/1000/4 | 1200/3000/12 |
| Proposal HD2 default | 350/1838/4 | 455/2223/6 | 501/2615/8 | 1306/6676/18 |
| Local v1 default | 350/1838/4 | 455/2223/6 | 501/2308/8 | 1306/6369/18 |
| Proposal HD2 main 120/600 | 350/1838/4 | 490/2398/6 | 536/2790/8 | 1376/7026/18 |
| Local v1 main 120/600 | 350/1838/4 | 490/2398/6 | 536/2483/8 | 1376/6719/18 |

## Minimal working examples

- `default.json`: `{"version":1}` is the empty overlay and gives the Hmo5 baseline.
- `changed.json`: `{"version":1,"rows":{"889185878":{"xp":120,"r":600}}}` changes the main objective row only.
- `mod-export.json`: `{"version":1,"civilianPenalty":50}` changes the civilian penalty only.

A step example changes D5 step 2 medals:

```json
{"version":1,"steps":{"280848384":10}}
```

With that example alone, the D5 three-mission forecast is 22 and fixture 2 pays `455/2223/10`.
