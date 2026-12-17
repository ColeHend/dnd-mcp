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
- Who wins (`balance_simulate`), anti-magic fields and Counterspell, and reading a simulation (homebrew monsters,
  feats and subclass features, targeting per creature and monster features are in `homebrew-monsters-and-features.md`)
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
entries, each exactly one of: `archetype` (a subclass-free class at a `level`), `monster` (an SRD name or ref, or the
name of a block in the call's `custom_monsters`), `build`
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
    condition stays asleep until its save or its duration ends: a condition resumed from the tracker never ends on
    damage.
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
  - `uses_left`: `"slot:N"` for an archetype's level N slots left (a warlock's pact slots at its pact level, and
    `"arcanum:N"` for its Mystic Arcanum from 11), a feature (`"Action Surge"`, `"Second Wind"`, `"Lay on Hands"`), or a
    monster's limited action (`"Fire Breath": 0`: starts spent; its recharge is rolled as usual). An archetype's spells
    share its slot pools, so a spell name (`"Fireball"`, `"Healing Word"`, `"Spirit Guardians"`) is refused: give the
    slots left per level instead. An unknown key is refused with the entry's keys and their counts: copy one. Rage, and
    a build's slots, are refused with "leave uses_left out". The 2024 paladin's free smite and the 2024 ranger's free
    Hunter's Marks have no key, so a resumed fight gives them back.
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
    the creature (the SRD has only some of the Monster Manual), give its stat block in `custom_monsters`
    (`homebrew-monsters-and-features.md`);
  - with none close: the refusal ends with a `custom_monsters` block that runs as given, sized as a typical monster of
    a CR (from the entry's level, else its hp, else CR 5). Write the creature's own numbers into it before trusting
    the result (from the user, or say they are estimates), and keep the entry's `monster` name.
- A subclass given as an archetype ("battle master") is refused naming its class and what the plain archetype leaves
  out: give the class as the archetype and its features in `features` (`homebrew-monsters-and-features.md`), and say
  which you modelled.
- **What an archetype does.** Each fight is the first of the day. Casters start with a full day's slots, cast the
  best-value spell each turn (damage spells, setups such as Spirit Guardians, Hex or Call Lightning, heals), upcast
  when it pays, and keep one lowest slot for Shield or a heal, within the edition's spells-per-turn rule. The cleric
  casts Bless at levels 1-4 when it beats its Action (common in 2014, rare in 2024, where a damage spell usually wins);
  the bard gives Bardic Inspiration to the ally with the most attack-roll damage; the paladin's aura covers its own
  line (the whole party from 18); the druid takes Wild Shape when that beats two turns of spells, in practice once its
  slots run low; the barbarian goes Reckless when it pays (2024: Brutal Strike); the rogue has Uncanny Dodge and
  Evasion, the monk Evasion and Deflect (one reaction a round off the first qualifying hit: 2024 bludgeoning, piercing
  or slashing, any type from 13; 2014 ranged weapon attacks only; no redirect or catch-and-throw), the fighter
  Indomitable. A wizard, sorcerer or warlock from level 5 counters an enemy's
  levelled spell when that is worth its slot, with no input needed (see "Anti-magic fields and Counterspell"). Each
  archetype's line in the result's Assumptions ends "Not modelled: …": check it before saying a feature is in or out.
- `magic_weapons` (party archetype entries only, sheets that fall back to one included): `"by_level"` (the default: a
  +1 weapon from level 11), `"none"`, or `"+1"`, `"+2"`, `"+3"` from level 1, on each martial's one main weapon.
  Against 2014 golems and lycanthropes (and the Rakshasa) it decides whether martials can hurt them at all, and against
  most other 2014 fiends whether their weapon damage is halved; against 2024 monsters it moves only to-hit and damage. Builds mark a magic weapon with the `magical` attack property; monsters and enemy
  archetypes keep their own.
- A run too large for the work limit is refused with the largest `iterations` that fits (or, with `precision`, a
  round cap that fits): send that number.
- `seed` repeats a result exactly; without one a random seed is drawn and shown. `iterations` defaults to 10,000;
  `precision` runs until P(win) is known to a chosen half-width, and replaces `iterations` if both are given.
  `replay` shows one fight turn by turn. `compare` runs the same fights with and without a feature and reports the
  paired difference, which resolves much smaller changes than two separate runs.
- Monsters use greedy expected-damage tactics. There is no grid, no morale, no fleeing, and no lair actions in an
  explicit call. Chase or objective scenes (carrying something across the map while chased, say) are not simulated:
  the tool answers "who wins the fight". The result lists what it left out; quote that list when the answer depends on
  one of them.
- If an outcome looks wrong, read the monster as the simulator did: `rules_get` with `format: "combatant"`.

### Anti-magic fields and Counterspell

`antimagic` takes `fields` (at most 4) and `creatures` (at most 8). Names are entry names (else default labels) of
entries with count 1:

- `kind: "check"` with `dc`: every spell cast in the field, or at a creature in it, needs a check with the caster's
  spellcasting ability; a failure wastes the spell and its slot. `kind: "full"` (no `dc`): no spells, magical effects
  or magic items there. Magic weapons lose their bonus in either kind; a 2014 monk's Ki-Empowered Strike and a
  monster's Magic Weapons lose "counts as magical" only in a full field.
- One anchor each: `carried_by` (an entry; optionally with the `object` it drops when the carrier drops or is
  incapacitated), a free-standing `object` (`side`, `position`, `ac`, `hp`, optional `immune` with damage types or
  `"spells"`, optional `burst` with all four of `dice`, `type`, `save`, `dc`; the stone's name goes on the field
  beside `kind`, never inside `object`), or `covers` `"all"`, `"party"` or `"enemies"`.
  `concentration: true` on a carried field ends it when the carrier loses concentration; the parameter text does not
  mention it. A carried or object field covers its anchor, its own side's creatures in the same line,
  and the other side's front line while in melee contact. Two `converge: true` check fields that both cover a creature
  make a full field there.
- The SRD Antimagic Field on a party cleric: `{"fields": [{"kind": "full", "carried_by": "Cleric", "concentration":
  true}]}`. A dead-magic fight: `{"fields": [{"kind": "full", "covers": "all"}]}`.
- `creatures`: `ignores_fields` (its own magic ignores every field), `hits_end_concentration` (no save) and
  `absorbs_spells` `{max_level, temp_hp}` (a reaction against any spell that would affect it, areas included). On a
  `custom_monsters` block the same three go on the block and work on every copy (no count-1 limit there).
- Ongoing spells (Spirit Guardians, a Call Lightning bolt, Spiritual Weapon, Hex, Hunter's Mark, Bless) are tested
  once per field: a pass works there for the rest of the spell, a failure does nothing to that field's creatures, and
  a full field stops them with no test.
- Traps: a build's `save_effect` counts as a spell in a field unless it says `"magical": false` (the result notes
  it). A build's non-cantrip spell (an attack with the `spell` property) counts as level 1. In a run with a field,
  caster archetypes carry a Mace, Quarterstaff or Dagger and use it when their spells are refused or worth less, so a
  covered wizard stabbing is expected. Weapon attacks go at a reachable enemy object whose field covers a caster on
  the attacker's side, all fight: a stone the party cannot break makes the fight "break it or lose". A burst hits only
  the other side's nearest line, and only while the object is in melee contact; never its own side. Under `from_state` fields start fresh, objects at full HP.
- Not simulated: monster Dispel Magic, Globe of Invulnerability and Silence, a condition from a
  monster's spell being suppressed in a field (Hold Person stays), and a 2014 druid's beast form ending in a full
  field (it stays; a note says so).
- Counterspell needs no input. Archetypes never counter cantrips, heals, Shield or another Counterspell (a policy: the
  rules allow all of them), nor casts with no immediate value (setups, the 2024 smite, Spiritual Weapon's first cast,
  a build's spell attacks). Range, sight and components are assumed. A spell countered in 2024 gives its caster back a
  spell slot only (an X/Day use or a Mystic Arcanum stays spent). In 2024 a legendary caster spends Legendary
  Resistance on the save against a counter of a 3rd-level or higher spell under the default policy, so archetypes do
  not try while it has uses left. A monster with Counterspell (the mage and the lich in both editions, the 2024 archmage) counters the party's spells by
  the same never-list when the spell is worth more than the use, and keeps its last shared use for Shield; the
  assumptions say so whenever one is in the fight. Mention it when the party has casters.
- The `Antimagic:` note reads per fight: spells kept from being cast by a full field, failed checks (slot spent),
  each ongoing spell's suppressed share (out of all fights), objects destroyed (mean round) and carriers dropped,
  spells absorbed (temporary HP), hits that ended concentration, and per bursting object a group (see "Bursts"
  under Reading a simulation). "No spellcaster was ever inside a field." means the fields changed no spell.

### Reading a simulation

- The headline: "The party wins X%", then "A party member dies or is left dying: X%" beside "dies" and "left dying".
  Quote the dies-or-dying figure for the risk to the party, never "dies" alone: once a side has nobody above 0 HP the
  dying's death saves are not rolled. "Party defeated (every PC at 0 HP: a TPK unless the enemies leave)" is the
  wipe. When anyone was left dying, a `compare` table leads its death rows with the same dies-or-dying row.
- Under the rounds, "With enemies on focus fire (the same fights): the party wins X%" (or "spreading their attacks"
  when the call used focus_fire): the same fights with the other enemy targeting. When the two differ by much, the
  result rests on how the enemies pick targets: report both. A run that used over half the work limit skips it and
  says so.
- Up to three `Caveat:` lines under the headline say where the simulator is known to be off: a member who cannot hurt
  an enemy (with the `magic_weapons` fix when a +1 weapon would do), deals about 0 damage, is halved by a resistance to
  nonmagical weapons, or has one option that does hurt; enemies with a feature the simulator skips ("fights weaker
  than written"); 2 or more enemies per party member (harsher than the budget). Relay each with the figure.
- A note "One monster against a level 3-8 party: this fight is easier than its XP label" comes when one monster with
  no legendary actions fought a party of two or more and lost more easily than its label says. Relay it beside
  `encounter_difficulty`'s band.
- Resources show a caster's slots as pools, "spell slots used 1st 0.12 of 4, …" (a warlock adds "Mystic Arcanum
  6th …"), not per spell. A monster whose Counterspell and Shield share uses shows each against the same total.
- **Bursts.** Each bursting object's group in the `Antimagic:` note is per burst: `Set Stone's burst, each time: 3.9 of
  the party caught, 52.0 HP removed in all, 0.11 dropped to 0 HP` (caught: party members it reached; HP removed after
  saves and resistances; kills and concentrations ended only when not zero). A death-burst monster gets a note
  (`Magma Mephit's Death Burst went off 4.0 times a fight (4 creatures); each time: …`). Quote those figures for "what did
  the burst do". For what it cost in wins, run the same call again without `burst` (same seed) and compare the win rates.
- **Policies** lists a row per `policies.creatures` key and a row for a creature whose trait already narrows its targets
  (`Stone Bearer spread: concentrating enemies first (hits_end_concentration), then at random`). `spread` is per attack
  for a monster, per turn for a build or archetype.
- `Read as:` lines say how the server repaired the call. The simulator's own come first in Notes; repairs of the
  call's shape (a list sent as a JSON string, one object where a list goes, "true" as a boolean) come at the very end.
  Neither is an error: send the repaired form next time.

## Quoting a result

Name the edition and the target or horizon, give the number with its interval or its exactness ("exactly 11/20",
"95% interval 61 to 66%"), name the seed, and list the assumptions that matter. If the user's campaign skill has a
rule of thumb that disagrees with a tool's exact result, report the tool's number with its source and flag the
disagreement; do not quietly pick one.
