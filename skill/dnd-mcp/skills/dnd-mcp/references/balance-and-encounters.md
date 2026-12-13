# Encounters, damage per round, homebrew and fight simulation

Tools: `encounter_difficulty`, `balance_dpr`, `balance_compare`, `balance_simulate`. All four are read-only: none writes
the campaign. Each uses the active campaign's ruleset when no `edition` is given (else 2024) and says so. The user can
type `/mcp__dnd__homebrew_review` for a homebrew measurement; without it, follow "Judging homebrew" below. For the
verdict wording (targets, level-equivalent ranges, rarity, CR), use the user's `homebrew-balance` skill if it is
available: this server supplies the numbers, that skill supplies the judgment.

## Contents

- How hard is this fight (`encounter_difficulty`)
- Damage per round (`balance_dpr`)
- Judging homebrew (`balance_compare`)
- Who wins (`balance_simulate`), and reading a simulation
- Quoting a result

## How hard is this fight

`encounter_difficulty` takes `party` (a level per character, `[5, 5, 5, 5]`, or `"campaign"`: the current party's levels
from their sheets, naming who it counted; a member with no sheet or level is refused with the call that gives one) and
`monsters`, one item per kind with exactly one of `name`, `ref` or `cr`, and `count`.

- An SRD monster goes by `name` (looked up in both editions) or `ref` (`2014/monster/ogre`). A count in the name
  ("Ogre x3", "3 ogres") is read as `count`, with a `Read as:` line first in the notes; a different `count` beside it
  is refused naming both. A plural with no number (`"ogres"`) is read as its singular with a `Read as:` line: `count`
  of them, else one.
- A monster not in the SRD goes by `cr` (`"1/4"`, `"13"`) with `name` as its label.
- `edition`: `2014` (DMG thresholds Easy, Medium, Hard, Deadly, with the group multiplier and party-size shift), `2024`
  (SRD XP budget Low, Moderate, High, no multiplier), or `both` (side by side, with how the bands compare). Report both
  editions when asked for both. They measure different things; do not average them or call one the other's equivalent.
- `effective_level_offset` (a whole number) treats a strong party as that many levels higher; the result shows the book
  label and the effective one. It defaults to the campaign's setting.
- The result also gives the XP the party earns. `exclude` (2014) leaves a far weaker monster out of the multiplier's
  count; `lair` (2024) uses the stat block's in-lair XP.
- The tables behind it are `rules_get` ref `rules://tables`.

## Damage per round

`balance_dpr` takes a `build` in the feature DSL (a name, `level`, `abilities`, `attacks`, `modifiers`), an optional
`target`, and a `horizon`. Read the tool's schema for the modifier kinds. Rules of thumb:

- `horizon`: `fight` (the default: the mean per round of a fight, `rounds` long, default 3), `round1` (the nova, with the
  exact round-1 distribution) or `day` (limited resources spread over the adventuring day). Say which one you quote.
- Any number that changes with level takes a step map: `{"1": 1, "5": 2}`. `levels: [1, 5, 11, 17]` gives a curve and
  `ac_range` a level by AC table.
- The default target is the DMG's monster row for CR = level. `target.monster` fights an SRD monster by name instead
  (its AC, saves, resistances and hit points apply, so kill chances appear); `target.profile` picks the table
  (`dmg2014`, or the SRD medians `mm2024` and `mm2014`). Any other target field overrides the stat block, with a note.
- The table rulings the rules text does not settle (Hew and proficiency, Cleave and the Attack action, Great Weapon
  Fighting on rider dice, Savage Attacker on critical dice) are `rulings` flags, default false, echoed in every result.

## Judging homebrew

`balance_compare` takes `baseline` (a build) and exactly one of `feature` (only what to add to the baseline) or
`variant` (the whole changed build). Both together is refused.

- It reports the change in damage per round, the level-equivalent (damage gained divided by what one more level adds in
  that tier of play) and a band: Under, On budget, Creeping, Over, Breaking. It also flags Bonus Action and Reaction
  collisions.
- **For a verdict, the baseline is the official option the homebrew should match.** A bare `feature` against the same
  build without it measures what the feature is worth, not whether it is balanced: the result says so itself. A feat
  taken at an Ability Score Improvement level replaces the ASI, so judge it against the ASI (the result prints the ASI's
  value for scale). An origin feat, a class feature, an item or a boon replaces no ASI.
- A `feature` that changes ability scores SETS them: `{"str": 19}` for +1 on an 18. With a stepped baseline, give the
  whole step map.
- Say what the numbers cannot see (non-damage effects, out-of-combat utility) instead of folding them into the band.

## Who wins

`balance_simulate` fights a party against enemies thousands of times with every die rolled. Each side is a list of
entries, each exactly one of: `archetype` (a subclass-free class at a `level`), `monster` (an SRD name or ref), `build`
(a `balance_dpr` build, with `hp` and `ac`) or `character` (a campaign character with a sheet, `"character:torch"`),
with `count`, `name`, `position` (`front` or `back`) and more.

- **No campaign is needed.** A party of `archetype` entries, a class and a level each, is a complete call:
  `{"party": [{"archetype": "fighter", "level": 5}], "enemies": [{"monster": "ogre"}]}`. A `character` entry needs a
  sheet the server holds; with no campaign it is refused with "There are no campaigns yet", and that answer itself
  says fight odds need no campaign. Do not run its `campaign create` for a simulation: take the classes, the levels
  and the ruleset from the user or from the campaign's own skill instead (if more than one party could be meant, run
  each or ask which), and pass the ruleset as `edition` (with no campaign it defaults to 2024). An unknown handle, or
  a character with no sheet, is answered with an archetype entry to use in its place; the `Characters:` and
  `The party:` lists mark members with no sheet `(no sheet)`.
- A stored fight: `encounter` (`"current"`, `"last"`, or a fight's name) takes both sides from it. A planned fight also
  takes the campaign's current party members that `combat start` would add (a note names them); to simulate it without
  them, give the run as an explicit call. `from_state: true` resumes the live fight from its hit points, slots,
  conditions, concentration and turn: this is "who wins from here?" for a fight running in `combat`. Neither writes
  anything. Do not call `combat` to look for a fight the user has only described; simulate from their numbers.
  - A custom combatant (a name with no `srd` or sheet) that has a `cr` runs as a typical creature of that CR, with its
    own `hp` and `ac` and its resistances; its immunities and vulnerabilities are not simulated, and a note says so.
    One with no `cr` is left out, and the note prints the `combat set` call that gives it one.
  - Under `from_state`, an enemy asleep above 0 HP (unconscious from a condition, which the tracker counts as
    defeated) is left out, with the call that wakes it and the caveat "these odds assume it never wakes" ("they never
    wake" for several). If it can wake during the fight, remove `unconscious` first or simulate without `from_state`. A party member asleep from a
    condition stays asleep until its save or its duration ends: the simulator has no sleep that ends on damage.
- A `character` entry fights with the sheet's `sim_profile` build, else the archetype of its main class at its total
  level. A sheet with no classes, or a class with no archetype (an artificer), needs a `sim_profile` first
  (`campaign_character update`). It starts at the sheet's maximum HP unless the entry gives `current_hp`, or the fight
  is resumed `from_state`.
- **Starting state.** Every entry starts at full HP with every resource unless it says otherwise, on an entry of
  count 1 (give each wounded copy its own entry):
  - `current_hp` (0 to the maximum) and `temp_hp`. `hp` is the maximum, not the HP left: healing restores up to it.
    An archetype given `hp` below its own maximum runs with that `hp` as its maximum, and a `Read as:` line. If the
    number was the HP left, resend it as `current_hp`. If it is the member's real maximum (a sheet's), keep it and add
    `current_hp` for wounds: `{"archetype": "fighter", "level": 5, "hp": 44, "current_hp": 20}`.
  - `uses_left`: `"slot:N"` for an archetype's level N slots left, a feature (`"Action Surge"`, `"Second Wind"`,
    `"Divine Smite"`), or a monster's limited action (`"Fire Breath": 0`: starts spent; its recharge is rolled as
    usual). Give a slot key or the spell it pays for (`"Fireball"`), never both. An unknown key is refused with the
    entry's keys and their counts: copy one. Rage, and a build's slots, are refused with "leave uses_left out".
  - The result then says who starts how ("Starting state from the entries: Fighter at 20 of 49 HP; …") and its table
    shows "HP at start". Relay that line.
- **Monsters.** A count in a name ("Ogre x3", "3 ogres", "2 liches") runs as that count with a `Read as:` line; a
  different `count` beside it is refused. A plural with no number (`"ogres"`, `"liches"`, `"Pegasi"`) is read as its
  singular in both balance_simulate and encounter_difficulty, with a `Read as:` line. With `count` it is that many; with
  no `count` it is ONE, and the line says so, so give `count`. An SRD name that is itself plural (Swarm of Bats) is
  used as written. A slug works as a name (`vampire-vampire`; not in `rules_get`: pass the ref there). A 2014 name in a
  2024 fight ("Goblin", "Thug") runs as the 2024 stat block (Goblin Warrior, Tough); a name the fight's edition lacks
  ("Orc" in 2024) runs as the other edition's block ("the 2024 SRD has none"; "the entry's edition" when the entry
  gives its own `edition`); a ref from the other edition runs as that edition's block. Each has a `Read as:` line:
  report the stat block the line names. A name the SRD lacks is refused:
  - with close names: pass the listed ref (`2024/monster/dire-wolf` for "direwolfs"), not the name again; if none is
    the creature (the SRD has only some of the Monster Manual), give it as a build with `hp` and `ac`;
  - with none close: the refusal ends with a build that runs as given, sized as a typical monster of a CR (from the
    entry's level, else its hp, else CR 5). Change its `hp`, `ac`, `to_hit` and damage to the creature's own before
    trusting the result, and say they are estimates.
- A subclass given as an archetype ("battle master") is refused naming its class and what the plain archetype leaves
  out: give the class as the archetype, or model the subclass features with a build, and say which you modelled.
- A run too large for the work limit is refused with the largest `iterations` that fits (or, with `precision`, a
  round cap that fits): send that number.
- `seed` repeats a result exactly; without one a random seed is drawn and shown. `iterations` defaults to 10,000;
  `precision` runs until P(win) is known to a chosen half-width, and replaces `iterations` if both are given.
  `replay` shows one fight turn by turn. `compare` runs the same fights with and without a feature and reports the
  paired difference, which resolves much smaller changes than two separate runs.
- Monsters use greedy expected-damage tactics. There is no grid, no morale, no fleeing, and no lair actions in an
  explicit call. The result lists what it left out; quote that list when the answer depends on one of them.
- If an outcome looks wrong, read the monster as the simulator did: `rules_get` with `format: "combatant"`.

### Reading a simulation

- The headline: "The party wins X%", then "A party member dies or is left dying: X%" beside "dies" and "left dying".
  Quote the dies-or-dying figure for the risk to the party, never "dies" alone: once a side has nobody above 0 HP the
  dying's death saves are not rolled. "Party defeated (every PC at 0 HP: a TPK unless the enemies leave)" is the
  wipe. When anyone was left dying, a `compare` table leads its death rows with the same dies-or-dying row.
- Up to three `Caveat:` lines under the headline say where the simulator is known to be off: a member who cannot hurt
  an enemy or has one option that does, casters past their 3rd-level spells or low-level wizards, sorcerers and druids
  on cantrips (treat the win rate as a floor), many enemies per party member. Relay each with the figure.
- `Read as:` lines say how the server repaired the call. The simulator's own come first in Notes; repairs of the
  call's shape (a list sent as a JSON string, one object where a list goes, "true" as a boolean) come at the very end.
  Neither is an error: send the repaired form next time.

## Quoting a result

Name the edition and the target or horizon, give the number with its interval or its exactness ("exactly 11/20",
"95% interval 61 to 66%"), name the seed, and list the assumptions that matter. If the user's campaign skill has a
rule of thumb that disagrees with a tool's exact result, report the tool's number with its source and flag the
disagreement; do not quietly pick one.
