# dnd-mcp

A local [MCP](https://modelcontextprotocol.io) server for D&D 5e, **2014 and 2024 rules**, written in C# on .NET 10.
Claude Code and Claude Desktop launch it over stdio.

| Area | Status |
|---|---|
| Dice rolling (cryptographic RNG) | Done (Phase 1): keep/drop, rerolls, exploding dice, min/max, success counts, `adv`/`dis`/`ea`, labels, pass/fail checks, optional `seed` |
| Exact dice odds | Done (Phase 1): exact fractions, floating point for large pools, seeded Monte Carlo when no exact form exists |
| Rules lookup (SRD 5.1 / 5.2.1 via the dnd5eapi dataset, offline) | Done (Phase 2): `rules_search` (full text, either edition or both) and `rules_get` (by ref or name; `edition: "both"` puts 2014 and 2024 side by side), plus the `rules://attribution` resource |
| Encounter difficulty (2014 + 2024) | Done (Phase 3): `encounter_difficulty` (2014 DMG thresholds and multipliers, 2024 XP budget, or both side by side; SRD monsters by name or ref, any other by CR; effective-level offset), plus the `rules://tables/*` resources (XP by CR, both editions' encounter tables, DMG monster statistics by CR), also served by `rules_get` |
| DPR maths + feature deltas for homebrew | Done (Phase 4): `balance_dpr` (exact damage per round of a build in the feature DSL: per-attack and per-rider breakdown, round-1 damage percentiles, power-attack choices, save effects with kill chances; round 1, fight or adventuring-day horizon; level curves and level × AC grids) and `balance_compare` (a feature's ΔDPR against a baseline, its level-equivalent and balance band, Bonus Action and Reaction collisions), plus the `rules://tables/{dpr-targets-by-level, gwf-expected-values, aoe-targets}` resources |
| Monte Carlo combat simulation | Done (Phase 5): `balance_simulate` (a party of class archetypes, feature-DSL builds or SRD monsters against SRD monsters or builds, fought 10,000 times with the dice rolled: win, defeat, draw and death odds with 95% intervals, rounds, per-combatant damage and resources, a replay of any fight, a paired comparison with and without a feature, reproducible by seed), `rules_get` format `combatant` (a monster as the simulator reads it), plus the `rules://tables/monster-stats-by-cr-empirical` resource |
| Campaign tracking (SQLite: who knows what, sessions, undo) | Done (Phase 6): `campaign`, `campaign_search`, `campaign_get`, `campaign_write`, `campaign_knowledge`, `campaign_session` and `campaign_history` over one local `campaigns.db` (people, places, quests, secrets and facts with their provenance; what each character, the party and the table know, and under which names; reads from a character's perspective that show only what they know; reveal gates and forbidden words; sessions with a live log and an end-of-session checklist; every write one undoable batch; entries as they stood after any session), six prompts, the `campaign://` resources, `dice_roll` logging to a live session, the rules, encounter and balance tools defaulting to the active campaign's ruleset, and the `backup` and `restore` commands |
| Character sheets and live combat tracking | Done (Phase 7): `campaign_character` (a campaign character's sheet: HP and temporary HP, spell slots and Pact Magic, resources, conditions and exhaustion, death saves, short and long rests with Hit Dice, level-ups, XP, inventory and coins, and the build the simulator fights it with; every change out of a fight one undoable batch) and `combat` (a live fight: initiative, turns and rounds, damage with resistances, healing, conditions and their durations, concentration saves, legendary actions, death saves, reminders that carry the call resolving them, a board for the players; `end` writes the sheets back as one undoable batch, with XP, loot and coins), `balance_simulate` fighting a stored fight or resuming the live one and playing characters from their sheets, `encounter_difficulty` with the campaign's party, the `campaign://<slug>/party` and `/combat/current` resources, and the `rules://tables/character-advancement` table |
| Simulator usability (0.7.1) | Done (simulator Stage 1): `balance_simulate` says it needs no campaign (class and level are enough) and so does the no-campaign answer of every campaign tool; entries take a starting state (`current_hp`, `temp_hp`, `uses_left`); results lead with "a party member dies or is left dying", say who starts how, and carry up to three `Caveat:` lines; inputs a model often gets slightly wrong are repaired with a `Read as:` line ("Ogre x3", a list sent as a JSON string, a 2014 name in a 2024 fight) or refused with "did you mean"; the work-limit refusal names the largest count that fits; an unknown monster's refusal offers a build that runs; custom `combat` combatants take resistances, immunities, vulnerabilities, a CR and limited uses, and `balance_simulate` runs those with a CR; a creature that wakes from sleep is no longer counted as defeated; a condition's source is no longer guessed where none is needed; the log names each call's argument keys; the handshake says what a blocked tool means |
| Simulator accuracy (0.7.2) | Done (simulator Stage 2): class archetypes fight like characters (casters cast their slot spells from a full day's slots and upcast; Bless, Bardic Inspiration and Aura of Protection; the druid's Wild Shape; Reckless Attack, Brutal Strike, Uncanny Dodge, Evasion and Indomitable; archetype Counterspell from level 5), `magic_weapons` and `antimagic` (anti-magic fields: a DC check to cast, or no magic; creature traits), a sensitivity line on every result (the same fights with the enemies' other targeting), new caveats (enemies with a feature the simulator skips, damage halved by a resistance to nonmagical weapons, many enemies from 2 per party member), a calibration battery that guards the numbers; campaign writes are refused when a setting for where campaigns are kept was ignored |
| Simulator coverage (0.8.0) | Done (simulator Stage 3): `custom_monsters` (homebrew and non-SRD stat blocks, written out or `based_on` an SRD monster, with exact recharge, legendary resistance and what could not be expressed listed as not modelled), `features` on archetype, build and character entries (a feat or subclass feature written out, merged as `compare` merges one), per-creature targeting (`policies.creatures`), a burst report (what each anti-magic object's burst and each death burst did to the other side), monster features that were skipped (absorb-to-heal, the rakshasa's magic defences, conditions that end on damage, Command, Fear, Charm, Dominate, Power Word Stun and 2024 Sleep, charge and pounce, monster Counterspell, hit point maximum drain), and the monk's Deflect |
| Markdown export and import (an Obsidian vault, a player-safe export, the PWA's campaign bundles) | Phase 8 |

The design, decisions and phase plan are in [PLAN.md](PLAN.md).

## Tools

| Tool | What it answers |
|---|---|
| `rules_search` | Which SRD entries mention these words (2014 SRD 5.1, 2024 SRD 5.2.1, or both). |
| `rules_get` | One SRD entry in full by ref or name, or both editions side by side; format `combatant` shows a monster as the simulator reads it; also the rules tables and the attribution. |
| `dice_roll` | A roll made for the user, with every die shown. While a campaign session is live the roll is logged to it; `secret` marks a roll behind the DM's screen. |
| `dice_odds` | Exact probabilities for a dice expression. |
| `encounter_difficulty` | How hard a fight is for a party, by the 2014 DMG method, the 2024 XP budget, or both; `party: "campaign"` takes the levels from the campaign's current party sheets. A count in a monster's name ("Ogre x3", "3 ogres") is read as its count, and a plural name ("ogres") as its singular, each with a `Read as:` line; give `count` for more than one. |
| `balance_dpr` | A build's damage per round, computed exactly over every die outcome (not simulated). |
| `balance_compare` | What a homebrew feature adds to a baseline build, in damage and in character levels. |
| `balance_simulate` | Who wins a whole fight, how often, and at what cost: a Monte Carlo simulation of a party against enemies (no campaign needed: a class and a level per member are enough), of a fight stored in a campaign (`encounter`), or of the live fight from where it stands (`from_state`); a party member can be a campaign character played from its sheet. Read-only: it writes nothing. |
| `campaign` | Your campaigns: create one (you play in it or you run it; 2014, 2024 or mixed rules), choose the one the other tools use, change its record, or see where things stand. |
| `campaign_search` | What a campaign holds, found by words or listed by kind, status and tag, as one perspective sees it: a character's view finds only what they know, under the names they know. |
| `campaign_get` | Up to ten entries in full (people, places, quests, secrets, facts, sessions), with their relations, facts, who knows them and their history. |
| `campaign_write` | Any change to a campaign, as one batch of ops applied together or not at all: entities, links, facts (who knows them, what they rest on, reveal gates), status, objectives, clocks, answers. `dry_run` previews it; invented material gets a register code (`F7`) to accept or strike. |
| `campaign_knowledge` | Who knows what: record it, reveal facts at the table (a reveal before its gate is met warns and is applied), check a draft (a lyric, a journal, a line of dialogue) against what its speaker knows, and the ledger of who knows each fact. |
| `campaign_session` | Sessions: plan one, start it (writes then belong to it), log notes, end it with the recap and a checklist of loose ends, record one played earlier, read them back. |
| `campaign_history` | What changed and when, entries as they stood after a given session, and undo of one batch (an undo is itself a batch, so it can be undone). |
| `campaign_character` | A character's sheet: read it (another perspective sees only a public line), create or patch it, and the table's changes to it: damage, healing, temporary HP, slots and resources spent, rests, conditions, level-ups, XP, inventory and coins, each one undoable batch (while the character is in a live fight from its sheet, its damage, healing, temporary HP, uses and conditions go to the fight instead, with no batch, and reach the sheet at the fight's `end`). |
| `combat` | A live fight at the table, step by step: initiative, turns, damage, healing, conditions, concentration, legendary actions and death saves, each step answered with the initiative table and the reminders it raised; `state` with a perspective is the players' board; `end` writes the fight back to the sheets as one undoable batch. |

**The balance tools.** A build is written in a small JSON feature DSL: attacks (dice, damage type, to-hit, properties,
weapon mastery, cantrip scaling) and modifiers (`to_hit`, `extra_damage` for smites and Sneak Attack, `bonus_damage`,
`crit_range`, `advantage`, `lucky`, `elven_accuracy`, `damage_die_remap` for Great Weapon Fighting, `reroll_damage_take_best`
for Savage Attacker, `extra_attack` for Action Surge and bonus or reaction attacks, `power_attack`, `save_effect` for
Fireball-style effects, `condition_on_hit`, `ignore_cover`, and the defensive `ac`, `resistance` and `temp_hp`). Any
number can change with level through a step map such as `{"1": 1, "5": 2}`. `balance_dpr` reports:

- the damage per round on three horizons: round 1 (the nova), a fight of R rounds, and an adventuring day (the 2014 DMG's
  6–8 encounters and 2 short rests, a "light day" that is labelled unofficial, or a custom one);
- per attack and rider: hit and crit chances, uses per round and damage per use;
- the exact round-1 damage distribution;
- the power-attack decision;
- save effects over a shared damage roll (Fireball on four goblins: raw 89.2, effective 28.00, all four die 99.93%).

`balance_compare` measures ΔDPR under identical assumptions. It turns the delta into a level-equivalent (Δ ÷ the damage
per round the baseline gains per level in that tier, or RPGBOT's reference slope when the baseline does not scale) and a
band: Under, On budget, Creeping, Over or Breaking.

The default target at level L is the 2014 DMG's monster row for CR = L, with a typical save bonus from The Finished
Book. Table rulings the rules text does not settle (Hew and +PB, Cleave and the Attack action, GWF on rider dice, Savage
Attacker on crit dice) are flags, echoed in every result.

**Choosing the target.** Every target field is optional (`ac`, `cr`, `saves`, `hp`, resistances, a starting condition,
cover, …), and two fields change where the rest comes from:

- `target.monster`: an SRD monster by name (`"ogre"`) or ref (`"2014/monster/ogre"`), resolved like `encounter_difficulty`'s
  monsters. A name is looked up in the build's edition (the baseline's for `balance_compare`), so a 2014 build fights the
  2014 ogre; a ref is used as given. Its stat block supplies the AC, all six saves, its hit points (so kill chances
  appear), its resistances and immunities with their qualifiers, Magic Resistance, Evasion, Legendary Resistance (the
  count outside its lair) and its condition immunities. "From nonmagical attacks" applies unless the attack is a spell
  or has the property `magical` (`silvered` and `adamantine` likewise), and the notes say which attacks it applied to; a
  condition it is immune to is never attempted. Any other target field overrides the stat block, with a note, e.g.
  `{"monster": "ogre", "ac": 13}`.
- `target.profile`: the table behind the default AC and saves. `"dmg2014"` (default) is the DMG row above; `"mm2024"`
  and `"mm2014"` are the medians of that edition's SRD monsters of the CR (`rules_get` ref
  `rules://tables/monster-stats-by-cr-empirical`), rounded half up, with the warlock reference curve measured against
  the same profile.

`monster` takes neither `cr` nor `profile`: a stat block has its own numbers.

**Simulating a fight.** `balance_simulate` fights a party against enemies thousands of times with every die rolled
and reports what the averages hide: how often the party wins, loses everyone or loses someone, with 95% intervals; how
many rounds a fight takes; and per combatant how often it drops, the hit points it loses, the damage it deals and takes,
and the limited resources it spends. Each side is a list of entries, each exactly one of:

- `archetype` with `level` (and `edition`): a simple, subclass-free fighter, barbarian, paladin, ranger, rogue, monk,
  cleric, druid, wizard, sorcerer, warlock or bard, so "four level 5 characters" needs no builds (a feat or subclass
  feature goes in the entry's `features`, below);
- `monster`: any SRD monster by name or ref, normalized from its stat block (`rules_get` with `format: "combatant"`
  shows exactly what the simulator reads, and every result lists what a stat block's simulation leaves out), or the
  name of a stat block given in the call's `custom_monsters` (below);
- `build` with `hp` and `ac`: any feature-DSL build, for a real character sheet or a homebrew creature;
- `character`: a campaign character with a sheet (`"character:torch"`), fought with its sheet's `sim_profile` build (the
  sheet then needs a level, AC and maximum HP), else the archetype of its main class at its total level; a sheet with no
  classes, or whose class has no archetype (an artificer), needs a `sim_profile`, and is refused as an entry (an
  encounter run leaves that member out and says so). It starts at the sheet's maximum HP (less any reduction), not its
  current HP, unless the entry gives `current_hp` (`{"character": "character:torch", "current_hp": 10}` starts Torch at
  10 of 44 HP), with the sheet's AC and save proficiencies. A character with no sheet, or a handle that names nobody, is
  refused with an archetype entry to use in its place (`{"archetype": "fighter", "level": 5}`).

None of this needs a campaign: archetype, monster and build entries are a complete call, and the smallest is
`{"party": [{"archetype": "fighter", "level": 5}], "enemies": [{"monster": "ogre"}]}`. A larger one:

```json
{"party": [{"archetype": "fighter", "level": 5, "count": 2}, {"archetype": "cleric", "level": 5},
           {"archetype": "wizard", "level": 5}],
 "enemies": [{"monster": "ogre", "count": 3}], "seed": 42}
```

Every combatant starts at full HP with every resource, as in a fresh fight after a long rest, unless an entry of count 1
says otherwise, which is how to ask "who wins from here?" about a fight the tracker does not hold:

- `current_hp` (0 to the maximum) and `temp_hp`. `hp` stays the maximum, and healing restores up to it. An archetype
  given an `hp` below its own maximum and no `current_hp` runs with `hp` as its maximum and a `Read as:` line saying to
  send `current_hp` instead if that number is the HP left. When the user's maximum really differs from the archetype's
  (a sheet's), give both: `{"archetype": "fighter", "level": 5, "hp": 44, "current_hp": 20}`.
- `uses_left`, by name: `"slot:3"` for an archetype's 3rd-level slots left (from its class table at its level; a
  warlock's pact slots at the pact level, and `"arcanum:6"` for its 6th-level Mystic Arcanum from level 11), a feature
  such as `"Action Surge"` or `"Lay on Hands"`, or a monster's limited action (`"Fire Breath": 0`: starts spent; its
  recharge is rolled as usual). An archetype's spells share its slot pools, so a spell name is refused (`uses_left
  "Fireball" names a spell; archetype casters share slot pools, so give the slots left per level, e.g. "slot:3": 1.`;
  0.7.1 took per-spell keys such as `"Fireball"`, `"Healing Word"` or `"Spirit Guardians"`). A key the entry does not
  have is refused with the entry's keys and their counts (`its keys are "Lay on Hands" (1), "slot:1" (4), "slot:2"
  (2).`); something the simulation does not count, such as a barbarian's Rage or a build's slots, is refused with
  "leave uses_left out". The 2024 paladin's free Divine Smite and the 2024 ranger's free Hunter's Marks have no key,
  so a resumed fight always gives them back.

The result then says who starts how (`Starting state from the entries: Fighter at 20 of 49 HP; Wizard at 10 of 37 HP,
with 5 temporary HP, with uses left slot:3 0. …`) and its table shows each one's HP at start. A character fought as an
archetype from a sheet takes the sheet's slots as its pools (Pact Magic included; a level the sheet does not record is
empty, and a sheet with no slots gets a note); Mystic Arcanum starts full.

The headline reads "**The party wins X%**", then "A party member dies or is left dying: X% · dies Y% · left dying Z%"
(each with its 95% interval), then "Party defeated (every PC at 0 HP: a TPK unless the enemies leave)". A fight stops
once a side has nobody above 0 HP, and the dying's death saves are not rolled, so the dies-or-dying figure is the risk
to quote; a `compare` table leads its death rows with it whenever anyone was left dying. Under the rounds line,
`With enemies on focus fire (the same fights): the party wins X%` reruns the same fights with the enemies on the other
targeting policy (spreading their attacks, when the call chose focus_fire); a large gap means the result rests on how
the enemies pick targets. It is skipped, with a line saying so, only when the run used more than about half the work limit (with `compare`, later).
Up to three `Caveat:` lines under the headline flag where the simulator is known to be off, in this order: a member who
cannot hurt an enemy (named, with the immunity, and with the `magic_weapons` fix when a magic weapon would do), one who
deals about 0 damage a fight, one whose every attack is halved by a resistance to nonmagical weapons or who has only
one option that hurts; up to two enemies with a feature the simulator skips (`Caveat: Iron Golem (fire heals it): a
feature the simulator skips, so this enemy fights weaker than written.`); and 2 or more enemies per party member (from
the calibration battery's parties of 3 to 5). A note, `One monster against a level 3-8 party: this fight is easier than
its XP label (the party's turns outnumber the monster's).`, is added when a single monster with no legendary actions,
at full HP in a fresh fight, faces a party of two or more at levels 3-8 and comes out at least one band easier than its
XP label (Low under 2% party defeat, Moderate under 15%, High to 40%, Deadly above). Resources list a caster's slots as
pools: `spell slots used 1st 0.12 of 4, 2nd 0.04 of 3, 3rd 0.78 of 2` (level 5 wizards against three ogres), and `Mystic Arcanum 6th …` for a warlock.

Archetypes play their class's core features. Each fight is the first of the day: casters start with a full day's
slots, cast the best-value spell each turn (damage spells, setups such as Spirit Guardians, Hex and Call Lightning, and
heals), upcast when it pays, never spend a big slot where a smaller one or a cantrip kills too, and keep one lowest
slot for Shield or a heal when they have one. They follow the edition's spells-per-turn rule (2024: one spell slot a
turn; 2014: after a bonus-action spell only an Action cantrip). The cleric casts Bless at levels 1-4 when two rounds of
it beat its Action (in 2024 a damage spell usually wins, so Bless is rare there); the bard gives Bardic Inspiration to
the ally who deals the most attack-roll damage (else the likeliest to fail a save, else no one); the paladin's Aura of
Protection covers its own line, the whole party from 18; the druid takes Wild Shape when two turns in beast form beat
two turns of spells, in practice once its slots run low; the barbarian goes Reckless when the gain beats the extra
damage taken, and in 2024 uses Brutal Strike; Rage's resistance starts when it rages; the rogue has Uncanny Dodge and
Evasion, the monk Evasion and Deflect (below) and the fighter Indomitable; a wizard, sorcerer or warlock from level 5 counters an enemy's
levelled spell when that is worth its slot. Each archetype's line in the result's assumptions ends with what it leaves
out.

`magic_weapons` sets the party archetypes' weapons: `"by_level"` (the default: a +1 weapon from level 11), `"none"`, or
`"+1"`, `"+2"` or `"+3"` from level 1 (case, spaces and hyphens are ignored: `"by level"` is `by_level`). It changes one
weapon per martial character (the fighter's greatsword, barbarian's greataxe, paladin's longsword, ranger's longbow,
rogue's shortsword); the monk and the casters are unchanged, and so are builds (give a magic attack the `magical`
property), monsters and enemy archetypes. Against 2014 golems and lycanthropes (and the Rakshasa) it decides whether
martials can hurt them at all, and against most other 2014 fiends whether their weapon damage is halved; against 2024 monsters it moves only to-hit and damage. A value other than the default is echoed in the
result's header (`party magic weapons +2`).

`antimagic` adds anti-magic fields and the creature traits that go with them. Names are entry names (else default
labels) of entries with count 1, so this example needs an enemy entry named Guard; a run without `antimagic` is
unchanged:

```json
{"fields": [{"name": "Ward Stone", "kind": "check", "dc": 15,
             "object": {"side": "enemies", "ac": 17, "hp": 45, "immune": ["spells"],
                        "burst": {"dice": "4d6", "type": "force", "save": "dex", "dc": 14}}}],
 "creatures": [{"name": "Guard", "ignores_fields": true, "hits_end_concentration": true,
                "absorbs_spells": {"max_level": 3, "temp_hp": 15}}]}
```

- A `check` field (with `dc`) makes every spell cast in it, or at a creature in it, need a check with the caster's
  spellcasting ability; a failure wastes the spell and its slot. A `full` field allows no spells, magical effects or
  magic items. Magic weapons lose their bonus in either kind; the 2014 monk's Ki-Empowered Strike and a monster's Magic
  Weapons lose "counts as magical" only in a full field. Two `converge: true` check fields covering one creature make
  a full field there. Ongoing spells (Spirit Guardians, a Call Lightning bolt, Spiritual Weapon, Hex, Hunter's Mark,
  Bless) are tested once per field.
- Each field has one anchor: `carried_by` an entry's name (count 1; optionally the `object` it drops when the carrier
  drops or is incapacitated), a free-standing `object` (`side`, `position`, `ac`, `hp`, `immune`, `burst`), or `covers`
  `"all"`, `"party"` or `"enemies"`. `concentration: true` ends a carried field with the carrier's concentration: the
  SRD Antimagic Field on a party cleric is `{"kind": "full", "carried_by": "Cleric", "concentration": true}`, a
  dead-magic fight `{"kind": "full", "covers": "all"}`. A carried or object field covers its anchor, its own side's
  creatures in the same line and, while in melee contact, the other side's front line. A downed creature stays inside.
- Objects have AC and HP, are never healed, buffed or caught in areas, and are not counted for victory. At 0 HP an
  object ends its field and its burst hits the other side's front line (its back line when no front-liner stands),
  never its own side, and only while the object is in melee contact. Weapon attacks go at a reachable enemy object
  whose field covers a caster on the attacker's side, all fight: a stone the party cannot break turns the fight into
  "break it or lose".
- Creature traits: `ignores_fields` (its own spells and items ignore every field), `hits_end_concentration` (every hit
  ends concentration, no save), `absorbs_spells` (a reaction: a spell up to `max_level` that would affect it, area
  spells included, does nothing to it and gives `temp_hp`; a lone target's spell fails).
- In a run with a field, caster archetypes carry a fallback weapon (cleric Mace, druid Quarterstaff, the others a
  Dagger) and use it only when their spells are refused or worth less. A build's `save_effect` counts as a spell in a
  field unless it says `"magical": false`, and a build's non-cantrip spell (an attack with the `spell` property) counts
  as level 1. Under `from_state`, fields start fresh and objects at full HP.
- The result's `Antimagic:` note gives, per fight, the spells kept from being cast by a full field, failed checks,
  each ongoing spell's share of fights suppressed, objects destroyed and carriers dropped, each bursting object's burst
  (below), spells absorbed and hits that ended concentration.
- Not simulated: chase or objective scenes, such as carrying an object across the map while chased (the simulator
  answers who wins the fight); monster Dispel Magic; Globe of Invulnerability and Silence; a condition
  from a monster's spell being suppressed when its target is in a field; a 2014 druid's beast form ending in a full
  field (it stays, and a note says a table may rule otherwise).

Archetype Counterspell needs no input. It never counters a cantrip, a heal, Shield or another Counterspell (a policy:
both editions' rules allow all of them), nor a cast that has no immediate value (Spirit Guardians, Hex, Hunter's Mark,
the 2024 Divine Smite, Spiritual Weapon's first cast, a build's spell attacks); range, sight and components are
assumed. A spell countered under the 2024 rules gives its caster back a spell slot only (an X/Day use, a recharge or a
Mystic Arcanum stays spent). In a 2024 fight, the default `legendary_resistance` policy also spends a use on the save
against a counter of a 3rd-level or higher spell, so archetypes do not try that while uses are left. A monster with
Counterspell (the mage and the lich in both editions, the 2024 archmage) counters a party spell worth more than the use costs it, on the
same never-list, and keeps its last use for Shield when the two share uses; the assumptions then add `Besides Parry and
Shield, a monster with Counterspell counters a spell worth more than the use costs it; it keeps its last shared use for
Shield.` (2014: a d20 check against 10 + the spell's level, outright at its own level or lower; 2024: the caster's Con
save.)

**Bursts.** Each bursting object gets its own group in the `Antimagic:` note, per burst: `Set Stone's burst, each time:
3.9 of the party caught, 52.0 HP removed in all, 0.11 dropped to 0 HP` (or `Set Stone's burst caught no one`). "Caught"
is the other side's creatures it reached; HP removed is after saves, Evasion, resistance and immunity, with temporary HP
counted; a creature left at 1 HP (Relentless, Undead Fortitude) is not a drop; kills and concentrations ended print only
when not zero. A monster with a death burst gets a note (`Magma Mephit's Death Burst went off 4.0 times a fight (4
creatures); each time: 1.0 of the party caught, 4.5 HP removed in all, 0.07 dropped to 0 HP, 0.02 concentrations
ended.`). A replay shows each object's burst, its total and a summary line per object. To price a burst in wins, run
the call again without `burst` and compare the win rates: no paired run is built in.

**Homebrew and non-SRD monsters.** `custom_monsters` takes up to 8 stat blocks, and `monster` entries name them (by
name, case ignored, with a count in the name or a plural as for SRD names, or by the block's `custom/…` ref). A block is
written out or starts from an SRD monster with `based_on` and lists only the changes: scalars replace, lists such as
resistances add, an action named like the base's replaces or edits it, and `remove` drops the base's actions or traits by
name. "An Ogre with 120 HP and fire resistance":

```json
{"party": [{"archetype": "fighter", "level": 5}, {"archetype": "cleric", "level": 5},
           {"archetype": "wizard", "level": 5}, {"archetype": "rogue", "level": 5}],
 "enemies": [{"monster": "Ogre Brute"}],
 "custom_monsters": [{"name": "Ogre Brute", "based_on": "Ogre", "hp": 120, "resistances": ["fire"]}]}
```

A homebrew boss written out, with a recharge breath, resistance to nonmagical weapons and Legendary Resistance:

```json
{"party": [{"archetype": "paladin", "level": 7}, {"archetype": "ranger", "level": 7}, {"archetype": "bard", "level": 7},
           {"archetype": "sorcerer", "level": 7}, {"archetype": "monk", "level": 7}],
 "enemies": [{"monster": "Ash Revenant"}],
 "custom_monsters": [{"name": "Ash Revenant", "ac": 16, "hp": 150, "resistances": ["fire", "nonmagical"],
   "legendary_resistance": 2, "multiattack": [{"Claw": 3}],
   "actions": [{"name": "Claw", "to_hit": 8, "damage": "2d8+5", "damage_type": "slashing"},
               {"name": "Cinder Breath", "save": {"ability": "dex", "dc": 16}, "damage": "12d6", "damage_type": "fire",
                "area": {"shape": "cone", "size": 30}, "recharge": "5-6"}]}]}
```

- Repairs, each with a `Read as:` line: `traits` sent as an object of flags (`{"ignores_fields": true}`) is its true keys, with
  a field word such as `sneak_attack` or `absorbs_spells {…}` moved to its own field; a condition's `ends` of "save_ends",
  "save ends" or "until_save" is `save`, and "never", "permanent" or "until_cured" is `fight`.
- Fields: `name`, `based_on`, `edition`, `cr`, `size`, `type`, `ac`, `hp`, `hit_dice`, `abilities`, `saves`,
  `initiative_bonus`, `speed`, `resistances`, `immunities` and `vulnerabilities` (damage types or `nonmagical`),
  `condition_immunities`, `traits` (`magic_resistance`, `pack_tactics`, `evasion`, `magic_weapons`, `reckless`,
  `blood_frenzy`, `advantage_while_bloodied`, `undead_fortitude`, `greater_magic_resistance`, `ignores_fields`,
  `hits_end_concentration`), `sneak_attack` and `martial_advantage` (dice), `regeneration`, `absorbs_spells`,
  `absorb_damage` (types that heal it), `legendary_actions` (uses a round), `legendary_resistance` (uses a day),
  `multiattack`, up to 16 `actions` and `not_modelled`. An action is one of `to_hit`, `save`, `heal`, `parry` or `use`,
  with damage, riders, an area, a condition (`ends`: save, escape, rounds, start_of_turn, end_of_turn or fight), a
  charge, a drain, `recharge`, `per_day` or `legendary_cost`.
- What a block cannot express goes in `not_modelled` (`"Extract Brain: kills a grappled, incapacitated humanoid"`): the
  result lists it under the block and names it in the "features the simulator skips" caveat. Spells by name, spell
  immunity by level, auras, retaliation, Relentless, death bursts and the 2024 once-per-round legendary actions come
  only from `based_on` an SRD monster that has them.
- `ignores_fields`, `hits_end_concentration` and `absorbs_spells` on a block work on every copy, with no `antimagic`
  input.
- The result's From column reads `custom block` (or `custom block (from 2024/monster/ogre)`); notes say when a CR was
  estimated from the HP (it sets XP and proficiency) and when no abilities or saves were given (every save +0). A block's
  ref, `custom/` and a hash of the block, changes whenever the block does and prints only where the block has gaps.
  `rules_get` cannot show a block (it is not stored), `from_state` takes none, and the live `combat` tracker holds none.
- An entry's `edition` beside a block is refused (give it in the block), and so is a block no entry names.

**Features on entries.** `features` adds up to five feats or subclass features to an archetype, build or character
entry of either side, each written out as `balance_compare`'s feature (`name`, `attacks`, `modifiers`, `abilities`,
`fighting_style`) and merged in order before a `compare` feature. A fighter 6 with Great Weapon Master:

```json
{"party": [{"archetype": "fighter", "level": 6,
            "features": [{"name": "Great Weapon Master", "modifiers": [
              {"kind": "bonus_damage", "name": "Great Weapon Master", "amount": "pb", "attack_action_only": true},
              {"kind": "extra_attack", "name": "Hew", "attack": "Greatsword", "action": "bonus_action", "trigger": "crit_or_kill"}]}]},
           {"archetype": "druid", "level": 6}, {"archetype": "bard", "level": 6}, {"archetype": "rogue", "level": 6}],
 "enemies": [{"monster": "Hobgoblin Warrior", "count": 6}, {"monster": "Hobgoblin Captain"}]}
```

The archetype keeps its ability score increases; a feature's `abilities` set a score (give the total), and HP and AC
follow it unless the entry gives `hp`, `ac` or `saves`, while ally buffs and class features keep the archetype's scores
(a `Read as:` line says so). A feature named like something the archetype already has, a concentration feature on an
archetype that concentrates, and a feature given by name alone (`"features": ["Great Weapon Master"]`: the server has no
feat or subclass catalogue) are refused with the fix; so is `features` on a monster entry (a homebrew monster's features
go in `custom_monsters`). A paladin's or ranger's `fighting_style` replaces its class style; a reaction attack takes the
reaction before Shield, Uncanny Dodge or Deflect. The result's From column reads `archetype fighter (level 6, 2024) +
Great Weapon Master`, and the assumptions add `Features: Fighter: Great Weapon Master`. A druid's features apply out of
beast form only, and a Circle of the Moon druid is refused: it runs as a plain druid with base Wild Shape.

**Targeting per creature.** `policies.creatures` overrides a side's targeting for one entry (every copy) or one copy
(its label, which beats the entry's name): `{"creatures": {"Stone Bearer": "break_concentration"}}`. Both sides take the
same five values, `focus_fire`, `spread`, `threat`, `healer_first` and `break_concentration`; the last two now work
for the party too. A per-entry `targeting` field is refused with a pointer to the map. The Policies section gains a row
per key (`Stone Bearer break_concentration: concentrating enemies first, then at random`) and a row for a creature whose
trait already narrows its targets (`Stone Bearer spread: concentrating enemies first (hits_end_concentration), then at
random`). `spread` picks a target per attack for a stat-block monster and per turn for a build or archetype: the side
rows still say "for each attack", the per-creature rows of builds and archetypes "for each turn". The focus-fire line
reruns the fights with every enemy on the other policy, overrides included.

**Monster features.** Absorb-to-heal (the golems and the shambling mound heal from their absorbed type); the rakshasa's
defences (2014: spells of 6th level or lower do not affect it; 2024: it succeeds on every save against spells and spell
attacks miss it); conditions that end when the creature takes damage; charge and pounce riders on the monster's first
turn; hit point maximum drain (a 2014 target dies at maximum 0, a 2024 one stays at 0 HP); and monster Command,
Fear, Charm Person, Dominate, Power Word Stun and 2024 Sleep. Command, Fear and Dominate cost the target its turns
without making it Incapacitated, so its concentration, Rage and Wild Shape stay; Command is Grovel, Fear saves at the
end of each turn and never makes its target flee, Dominate saves whenever the target takes damage, and Charm Person ends
on any damage. A monster values these by the target's expected turns lost, up to the round cap, which can overvalue them
in a short fight. The rest stays warned: the 2014 swallow, control riders on breaths, Dispel Magic, Globe of
Invulnerability, Silence and Invisibility.

**Deflect.** The monk spends its reaction on the first hit after its own turn that qualifies, removing 1d10 + Dex +
monk level, from the qualifying damage first, before resistance: 2024 Deflect Attacks from level 3 against an attack
roll that hits with bludgeoning, piercing or slashing damage (any type from 13); 2014 Deflect Missiles against ranged
weapon attacks only. The 2024 redirect and the 2014 catch-and-throw are not modelled.

Inputs a model often gets slightly wrong are read as meant, each with a `Read as:` line at the top of the result's
Notes: a count in a monster's name ("Ogre x3", "3 ogres", "2 liches"; a different `count` beside it is refused), a
plural with no number (`"ogres"`, `"liches"`, `"Pegasi"`; read as its singular, here and in `encounter_difficulty`,
keeping `count`, else as one, which the line says: give `count` for more; an SRD name that is itself plural, Swarm of
Bats, is used as written), a value in extra quotes, a 2014 name in a 2024 fight or the other way round ("Goblin" → the
2024 Goblin Warrior, "Thug" → Tough), a name the fight's edition lacks ("Orc" in a 2024 fight → the 2014 Orc stat block,
"the 2024 SRD has none"; "the entry's edition" when the entry gives its own `edition`), a ref from the other edition, an
`extra_attack` that names no attack in a build with one attack (also in `balance_dpr` and `balance_compare`), and
`precision` given with `iterations`. A monster's slug works as its name (`vampire-vampire`, here, in
`encounter_difficulty` and in a `balance_dpr` target; not in `rules_get`: pass the ref there). A leading article works
in every lookup (`"the Rust Monster"`, `"the Mage Armor"` in `rules_get`), and a monster name followed by `spell`
(`"ogres spell"`) is refused with close names instead of being read as the monster. Other mistakes are
refused with the fix: an unknown value names the nearest one (`surprise "players" is not a surprise (did you mean
party?)`, `edition "2024 rules"` → 2024); a subclass given as an archetype ("battle master") names its class and what
the plain archetype leaves out, and says to add the subclass features as `features` and say which were modelled; a run over the work limit names the
largest `iterations` that fits ("At most 90,900 fights fit: 11 combatants at round cap 20"), or with `precision` a round
cap that fits. A monster the SRD lacks is refused with its close SRD names and refs when there are any (pass the ref,
e.g. `2024/monster/dire-wolf` for "direwolfs"); when there are none, the refusal ends with a `custom_monsters` block
that runs as given, sized as a typical monster of the entry's level as CR (else of its `hp`, else CR 5), whose numbers
are to be changed to the creature's own; near the name of a block given in the call, it asks whether that block was
meant. A bare slug of a 2014 creature with several forms (`2014/monster/werewolf`, `2014/monster/vampire`) is read as
its main form in every tool that looks monsters up.

With `encounter` a fight stored in a campaign is the two sides (`"current"`, the one running now; `"last"`, the last one
ended; or a stored fight's name, planned, running or ended; a planned fight is fought as `combat start` would seat it:
its own combatants plus every current party member not in it yet (start's `add_party`, on unless the start call gives
`add_party: false`), named in a note; a member with no sheet is left out with the fix and the archetype way out), and
`from_state: true` (once initiative is rolled) resumes the running fight from its hit points, slots, conditions,
concentration and turn, so "who wins from here?" has an answer mid-fight. Neither writes anything. A custom combatant (a
name with no SRD monster or sheet behind it) that has a `cr` runs as a typical creature of that CR (the to-hit and
damage of the not-found template above), with its own HP and AC (else the typical ones) and its resistances; its
immunities and vulnerabilities are not simulated, and a note says so. One with no `cr` is left out, and the note gives
the `combat` `set` call that gives it one, or says to give it in the call's party or enemies as a build. Under
`from_state`, an enemy asleep above 0 HP (unconscious from a condition, which the tracker counts as defeated) is left
out: the notes name it with the call that wakes it, and a caveat says the odds assume it never wakes. If it can wake
during the fight, remove `unconscious` first or simulate without `from_state`. A party member asleep from a condition
stays asleep until its save or its duration ends, since a condition resumed from the tracker never ends on damage.

Monsters use greedy expected-damage tactics; there is no grid (a front line and a back line per side), no lair actions
(a stored fight in a lair uses the in-lair legendary action and Legendary Resistance counts), no fleeing, no morale and
no chase or objective scene, and every result lists its assumptions and the targeting and resource policies in force. A seed reproduces a result
exactly (without one, a random seed is drawn and shown); `replay` shows one fight turn by turn; `precision` runs until
P(win) is known to a chosen half-width; `compare` runs the same fights with and without a feature and reports the paired
difference, which resolves far smaller changes than two separate runs.

**Campaigns.** One `campaigns.db` holds every campaign, each a player campaign (you play one character in it) or a DM
campaign (you run it). Every campaign tool takes `campaign` (a slug); left out, it is the one chosen in this session
(with `campaign` `use` or `create`, a `combat` `start` that names a campaign, or a `campaign_session` `start` or `end`
that names its campaign), else the last one chosen with `use` or `create`, else the only one. Any other call that names
a campaign uses it for that call only. With no campaign at all, every campaign tool (and `balance_simulate` given a
`character` or `encounter`) answers `There are no campaigns yet. Create one with campaign {…}. Fight odds, encounter
difficulty and DPR need no campaign: e.g. balance_simulate with {"archetype": "fighter", "level": 5}
entries.` `campaign` `list` shows each player campaign's character handle (the
`character:<slug>` its perspective takes). A campaign holds entities (characters,
locations, factions, items, quests, threads, questions, secrets, beats, clocks, sessions and more), the relations between
them, and facts, each with who knows it and how (knows, suspects, believes, heard, met, unaware, …), the session they
learned it in and the name they know a thing by.

- **Perspectives.** `campaign_search`, `campaign_get` and the knowledge resource read as `author` (the default:
  everything), `dm`, `table`, `party`, `public` or `character:<slug>`. Every view but the author's sees only what it
  knows, under the names it knows: no secret text, no author-only names, not even a count of what is hidden. A party
  that knows a villain only as "the old king" gets "the old king" and a neutral ref (`e:12`), never his true name, even
  by searching for it.
- **Reveal gates and forbidden words.** A fact can be gated (not before these facts, together with those, or once enough
  clues of a route are known) and carry words no player-facing text may use until it is revealed. `campaign_knowledge`
  `check` runs a draft (a song, a journal entry, an NPC's line) against its speaker's knowledge, those words and its
  audience. A write is applied with a warning, never refused, when it reveals a fact before its gate is met or when text
  players can read uses a forbidden word or a name they do not use: what happened at the table stands.
- **Sessions.** `campaign_session start` makes a session live: until `end`, writes without a session belong to it and
  `dice_roll` logs every roll to it. A `start` that names its campaign makes that campaign the current one, so the
  night's rolls and writes go there; a roll made while another campaign is current says which campaign's session is
  live. `end` stores the recap and returns a checklist of loose ends (names in the recap that match nothing, clocks not
  ticked, facts nobody learned, inventions to accept or strike). An open roll's label is shown with it in the players'
  views of the session; roll `secret` for one they must not see.
- **History and undo.** Every call that writes the campaign's record is one batch, and its id is printed with the call
  that reverses it (a fight's steps, and the sheet changes `campaign_character` sends to a live fight, write none: the
  fight's `end` is the batch): `campaign_history` `undo` reverses exactly one batch, and refuses (naming the later
  batches in the way) when later changes build on it. `as_of` shows entries as they stood at the end of a session.
- **Defaults for the other tools.** With a campaign chosen, `rules_search`, `rules_get`, `encounter_difficulty` and the
  balance tools use its ruleset when a call names no edition (and say so), and `encounter_difficulty` takes its
  `effective_level_offset` setting. `encounter_difficulty` with `party: "campaign"` takes the levels from the current
  party's sheets (and says who it counted); a member without a sheet or a level is refused with the call that gives one.

**Character sheets and combat.** Any campaign character can have a sheet, made and patched with `campaign_character`
`update` (classes and level, abilities, AC, maximum and current HP, slots, resources with their recharge, defenses,
features, notes, and a `sim_profile` build for the simulator). Every sheet change out of a fight is one batch, undone
like any other. Read from another perspective (`perspective`, or `campaign_get` with `include: ["sheet"]`), a sheet is
one public line: a current party member's name as that view knows it, level, classes, species, HP, AC, exhaustion and
conditions, nothing more; other characters read as having no sheet.

`combat` runs a fight at the table. `start` adds the current party, played from their sheets, and `add` brings in SRD
monsters by name (their stat blocks snapshotted), campaign characters and anything else by name with its HP and AC. Such
a custom combatant also takes `resist`, `immune` and `vulnerable` (damage types, or `"all"`), applied by the damage path
as a stat block's are (`10 fire ½ (resistant) → 5 + 10 cold ×2 (vulnerable) → 20 + 10 poison ×0 (immune) → 0`);
a `cr` (`"1/2"` or a number), which gives its XP at `end` and lets `balance_simulate` run it; and limited `uses`
(`{"Stay Up, Soldier!": 2}`, 1 to 99 each), spent with `use` and refused past the maximum. `set` changes them (`[]`
clears a list); on an SRD monster or a sheet character they are refused with another way to the same effect. Each
step (`initiative`, `next`, `damage`, `heal`, `condition`, `concentration`, `use`, `legendary`, `death_save`, …) answers
with what changed, the initiative table and the reminders it raised: a concentration save and its DC, a condition
ending, a save to repeat, a legendary action reset, a creature dropping or dying, each with the call that resolves it.
A hit that leaves an unconscious or paralyzed creature alive adds "a hit from within 5 ft is a Critical Hit"; one that
kills it does not.

A condition's `source` is the creature that imposes it. Left out, it is the creature whose turn it is only where a
source is needed (charmed, frightened, grappled and a restrained sent with it, a duration that ends on the source's
turn, concentration or an escape), and the result says so with the reason (`Source assumed: Hero, whose turn it is, for
grappled (it needs a source); …`). When the turn-holder adds an effect to itself alone (Rage, Shield), it is the source,
and the result simply names it, with no such line (`Hero: shield (Hero), …`). Charmed, frightened, grappled or an
until-escape duration on the turn-holder itself, with no source, is refused with a question naming what is missing ("who
frightens Hero?"), and a concentration duration whose assumed source is not concentrating names who is. A creature put
to sleep (unconscious above 0 HP) is struck out as defeated and skipped by `next`, but still gets its save prompt at the
end of the turn it skips; damage does not wake it, so when damage leaves it asleep the result prints the call that
removes the condition, for a sleep that ends on damage (the Sleep spell). However the condition ends, the creature is
back in the fight and no longer defeated.

The server rolls only what a call does not give (initiative, damage and healing dice, concentration and death saves,
rolled hit points) and logs those rolls with the fight. A roll belongs to the creature it is rolled for: a damage roll
to its `source`, else to the creature whose turn it is (before the first turn, to its one target); a healing or
temporary-HP roll to its `source`, else to its one target, the creature healed. It is secret, left out of the players'
views of the session, when that creature is hidden; when it rolls the hit points of anything not on the party's side
(allies included); when the creature is not on the party's side and is a campaign character the party does not know as
itself (unseen, or known only in disguise); and, in a DM campaign, whenever the creature is an enemy or neutral. A roll
that belongs to no one (several targets, no source, and for damage no turn running) is secret when any one target's
would be. `damage`, `heal`, `initiative`, `concentration` and `death_save` take `secret`, which overrides all of this
either way.

The fight's hit points change turn by turn outside the campaign's history: no batch per hit, nothing for
`campaign_history` to list or undo. `end` writes the fight back as one batch: each sheet's HP, slots, resources,
conditions, exhaustion and items used, and any XP, loot and coins awarded. That batch is undone like any other (the undo
is refused, naming the later batch in the way, when a later sheet edit builds on it); `dry_run` previews it. While a
character is in the fight from its sheet (until the fight ends, even after it leaves), `campaign_character`'s damage,
healing, temporary HP, use and conditions go to the fight instead (the sheet gets them at `end`), and a rest is refused
until the fight is over. `state` with a `perspective` is the players' board: the order, the party's numbers, every
other creature's state as one word (unhurt, hurt, bloodied, down), conditions by name, and no hidden creature, secret
name or roll. A name you type that only starts like a word your hidden notes capitalise ("Baalite cultist" where only a
secret says Baal) is shown, and the step that typed it warns you, so you decide.

**Prompts.** In Claude Code each is a command, `/mcp__dnd__<name>` for the server registered as `dnd`; its arguments
are single words, and the draft or notes it works on come from the conversation.

| Command | What it does |
|---|---|
| `/mcp__dnd__session_recap [campaign] [session]` | Records a played session from your account of it: facts and who learned them, progress, new people and places, inventions to accept or strike, as dry runs you approve. |
| `/mcp__dnd__session_prep [campaign] [session]` | Prepares the next session as a run-sheet: reachable beats, clocks, what the NPCs want, open questions and gates, each fight's difficulty; saved as the session's prep once you approve. |
| `/mcp__dnd__knowledge_check <character> [campaign]` | Checks the latest draft against what that character knows: names they would not use, things they cannot know, forbidden words, secrets a song would reveal. |
| `/mcp__dnd__continuity_check [campaign]` | The DM's five-step continuity pass over a draft: its canon objects, what was played, who could know it, gates and forbidden words. Flags, never fixes. |
| `/mcp__dnd__in_character <character> [campaign]` | Writes the piece you ask for in a character's voice from only what they know, and checks it before showing it. |
| `/mcp__dnd__homebrew_review [campaign]` | Measures homebrew with `balance_compare` against the official option it replaces and reports its balance band, with the smallest fix. |

**Resources.** `campaign://list` (every campaign and its resources) and, per campaign, `campaign://<slug>/summary`,
`campaign://<slug>/threads` and `campaign://<slug>/party` (every current party member's sheet line): in Claude Code,
`@dnd:` mentions. Readable by URI though not listed: `campaign://<slug>/entity/<ref>`, `campaign://<slug>/session/<n>`
(or `live`, `last`), `campaign://<slug>/knowledge/<perspective>`, everything one view knows (e.g.
`knowledge/character:belmakor`), and `campaign://<slug>/combat/current`, the fight running now as `combat` `state`
shows it. The rules tables include `rules://tables/character-advancement` (XP and proficiency bonus by level, the same
in both editions). The tools reach everything the resources show.

**Arguments.** A tool refuses an argument or field it does not take, and names the one it most likely meant
(`argument 'party' item 1 has unknown field 'cuont' (did you mean 'count'?)`, `('monster' is already given: remove
'type')`), else lists the valid ones; it never quietly ignores one. Three shapes are repaired instead, for every tool:
an array or object sent as a JSON string (only where the schema takes an array or object, never in a text field), one
object where a list goes, and `"true"` or `"false"` where a boolean goes. Each repair adds a line at the end of the
result, on success and refusal alike (`Read as: argument 'party' was a JSON string; read it as the array it holds.`; at
most five, then `Read as: … and N more.`). These lines count toward the result's size limit (24,000 characters for
`balance_simulate`, the campaign tools and `combat`; 32,000 for `rules_get`): a result cut to fit keeps its own cut note
before them, and one that had to be cut to make room ends with `*[Cut to make room for the Read as lines below: N more
characters not shown.]*`. The argument checks' own refusals (an unknown argument or field, a missing required
argument, or a value of the wrong type) show a control character they quote as an escape (`\n`, `\u0000`); other
refusals do not always escape it. In `balance_simulate` those refusals end at the problem (an unknown name with no
close match lists the bare argument or field names); in the other tools they end with `<tool> accepts:` and every
argument with its type.

## Install for Claude Code

```bash
dotnet publish DndMcp -c Release -r linux-x64 --self-contained \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true \
  -o ~/.local/share/dnd-mcp/bin
claude mcp add --transport stdio --scope user dnd -- ~/.local/share/dnd-mcp/bin/DndMcp
claude mcp list        # dnd should show as connected
```

Register a **published binary**, not `dotnet run`: build output on stdout corrupts the MCP stream.
If `claude mcp list` shows dnd connected but a session lacks some of its tools, look for a deny rule (`/permissions`)
or a `--disallowedTools` flag: a client can hide single tools.

**The skill.** `skill/dnd-mcp` is a Claude skill that teaches a model how to use these tools well: the call order for
a table night, which tool takes a hit in the middle of a fight, perspectives, `dry_run` and undo, that a simulated fight
needs no campaign, and what the rules data lacks. It is a plugin folder in the same layout as an uploaded skill. Install it one
way, not both, so that no client loads two versions of it:

- Upload it to claude.ai, which syncs it into Claude Code and Claude Desktop's agent mode. The zip holds the skill
  folder itself: `cd skill/dnd-mcp/skills && rm -f ~/dnd-mcp.zip && zip -r ~/dnd-mcp.zip dnd-mcp` (a fresh zip, so a
  renamed or deleted file does not linger in it). After an edit, upload the new zip in place of the old one.
- Or copy `skill/dnd-mcp/skills/dnd-mcp` to `~/.claude/skills/dnd-mcp`, for Claude Code only.

SKILL.md's "Written for dnd-mcp … (skill revision …)" line says which version a client has loaded.

The publish directory holds the executable **and a `content/` directory** (the vendored SRD data, the 2024 Rules
Glossary, the licences and the monster and spell overrides the simulator reads). The server reads `content/` from beside the executable, so copy or move the whole
directory, never the binary alone. To check an install, and to build the rules index before the first session:

```bash
~/.local/share/dnd-mcp/bin/DndMcp srd-build     # exit 0 and a summary; the reason on stderr and exit 1 if broken
```

To upgrade, first quit everything that runs the server: every Claude Code session, and Claude Desktop with its tray
icon. A running server reads files from `content/` as it needs them, so one still running when that directory is
deleted can fail its next simulation; and an older server still running refuses a `campaigns.db` the new version has
migrated (a 0.6.0 process says a newer version of dnd-mcp wrote it, and changes nothing). Then delete
`~/.local/share/dnd-mcp/bin` and publish into the empty directory (`dotnet publish` never removes files an older
version left behind), run `srd-build` to check the install, and start Claude again. The new version may migrate
`campaigns.db` the first time it opens it (0.7.0 adds the tables for sheets and fights, after a pre-migration backup;
0.7.1, 0.7.2 and 0.8.0 change no table).

Going back from 0.7.1 to 0.7.0: a fight holding a custom combatant with stats (`resist`, `immune`, `vulnerable` or `cr`)
cannot be read by 0.7.0, which says the value was written by something else or the file is damaged, and offers to
discard the fight or restore a backup. Do neither unless you mean to: the file is not damaged, and 0.7.1 reads the
fight again. Other campaign calls, and fights in other campaigns, still work in 0.7.0. From 0.7.1 on, a stored stat
block value this build cannot read (a snapshot or custom stats of any shape) is reported as possibly written by a newer
build, with "restoring a backup is not needed".

The rules index (`srd.db`) is a disposable cache in `$DND_MCP_CACHE_DIR`, else `$XDG_CACHE_HOME/dnd-mcp`, else
`~/.cache/dnd-mcp`. Set `DND_MCP_CACHE_DIR` to an absolute path: MCP configs are JSON, which expands nothing, so the
server expands a leading `~/` itself and ignores any other relative value. The server rebuilds the index by itself
(about a second) whenever the content, the curated corrections or the importer changes; `srd-build --force` rebuilds it
on demand. Deleting it is always safe, even while a session is running: the next rules call reopens or rebuilds it.

The campaigns (`campaigns.db`) are your data, not a cache. The file is `$DND_MCP_DB` when that is set (the file itself,
absolute or starting `~/`), else `campaigns.db` in the data directory: `$DND_MCP_DATA_DIR`, else `$XDG_DATA_HOME/dnd-mcp`,
else `~/.local/share/dnd-mcp`. The first campaign write creates it, never the server's start, so a server used only for
dice and rules never makes one. When `DND_MCP_DATA_DIR` or `DND_MCP_DB` is set but ignored (a relative path, or `~/`
with no home directory), the server refuses every campaign write and `restore`, saying which setting was ignored and
which file it would otherwise use, so it never writes campaigns you did not mean; `campaign list` shows the same as a
note, and dice, rules, balance and read calls keep working. Fix the setting and restart the server. Several Claude sessions can use it at once, each with its own current campaign. The
server backs it up by itself into `backups/` beside it: before the first write of each UTC day, at the end of every
session, and before every schema migration and every restore. It keeps every pre-migration backup, the newest 10 of the
others, and the newest of each day for the last 30 days. By hand:

```bash
~/.local/share/dnd-mcp/bin/DndMcp backup                 # a backup now; prints its path (--reason names it: manual by default)
~/.local/share/dnd-mcp/bin/DndMcp restore <backup file>  # replace campaigns.db with a backup
```

`restore` is a command only, never a tool: other Claude sessions' servers may have campaigns.db open, so no model can
replace it in the middle of a conversation. It checks the backup first, saves the current campaigns.db as a
`pre-restore` backup (restore that file to undo the restore) and prints where; restart any running dnd-mcp servers
afterwards so they read the restored file.

For development against a local build, give the dev server its own cache and data, so it and the installed server never
replace each other's `srd.db` when their content differs, and a development build's schema migration never reaches the
campaigns the installed server uses (an older build refuses a campaigns.db a newer one has migrated). Set `DND_MCP_DB`
for it as well: it outranks the data directory, so a `DND_MCP_DB` you export for daily use would otherwise point the dev
server at your real campaigns.db:

```bash
dotnet build DndMcp.sln
claude mcp add --transport stdio --scope local --env DND_MCP_CACHE_DIR="$HOME/.cache/dnd-mcp-dev" \
  --env DND_MCP_DATA_DIR="$HOME/.local/share/dnd-mcp-dev" \
  --env DND_MCP_DB="$HOME/.local/share/dnd-mcp-dev/campaigns.db" dnd-dev \
  -- dotnet run --project DndMcp --no-build --no-launch-profile
```

The dev server's prompts are `/mcp__dnd-dev__<name>`. A prompt names its tools without a server prefix (the server
cannot know the name it was registered under) and tells the model they are the tools of the server the prompt came from,
so `/mcp__dnd-dev__session_recap` asks for the dev server's tools. With both servers connected the bare names match both,
and only that sentence steers the model: check which server's tools it calls, or connect one of the two at a time.

Server logs go to stderr; `claude --debug=mcp` captures them. Each tool call logs one line naming its argument keys,
never their values (`Tool call "balance_simulate" argument keys: party, enemies`, category `DndMcp.ToolCalls`), beside
the SDK's own line for the outcome (`"balance_simulate" completed. IsError = False.`). A refused call (a wrong or
unknown argument, an unknown name) goes back to the model as the error result; the log gets only its keys and
`IsError = True`, never the refusal's text. A campaigns.db or rules-index problem, and a failure the server did not
expect, are still logged by the SDK.

## Install for Claude Desktop

Publish the server as in Install for Claude Code, then add it to Claude Desktop's config file. That publish targets
Linux (`-r linux-x64`); on macOS or Windows, use that platform's runtime identifier (such as `osx-arm64` or `win-x64`,
untested) and point Desktop at the executable it writes. Quit Desktop fully before editing the file, including its tray
icon: Desktop keeps its own settings in the same file and rewrites it while it runs, so an edit made while it is open
can be lost.

| OS | Config file | Server log |
|---|---|---|
| Linux | `~/.config/Claude/claude_desktop_config.json` | `~/.config/Claude/logs/mcp-server-dnd.log` |
| macOS | `~/Library/Application Support/Claude/claude_desktop_config.json` | `~/Library/Logs/Claude/mcp-server-dnd.log` |
| Windows | `%APPDATA%\Claude\claude_desktop_config.json` | `%APPDATA%\Claude\logs\mcp-server-dnd.log` |

Add a `dnd` entry to `mcpServers`, keeping everything else the file holds. Give the published binary's absolute path:
the file is JSON, so `~` is not expanded.

```json
{
  "mcpServers": {
    "dnd": { "command": "/home/you/.local/share/dnd-mcp/bin/DndMcp" }
  }
}
```

Relaunch Desktop and check that the file still holds the entry. The server log should gain a `Server (dnd …)` line
naming the version you published. In a new chat, ask for a simulation (four level 5 characters against two owlbears),
then look for a `"balance_simulate" completed` line in the log (from 0.7.1, after a `Tool call "balance_simulate"
argument keys: …` line naming what the call sent). That line, not a seed or a 95% interval in the answer, shows the
server ran it: a model without the tool may run a simulation of its own and quote both.

If the server log shows the server connected but the chat says none or only some of the dnd tools reached it, the rest
are blocked in Desktop's tool settings, not missing from the server. Open dnd's permissions in Desktop's Settings and
allow the blocked tools, then start a new chat: a chat keeps the tool list it started with, so one begun while tools
were blocked still lacks them after you allow them. The setting is kept per tool, so a tool that a release adds can
arrive allowed while older ones stay blocked; if exactly the newest tools are missing, check first that the
`Server (dnd …)` line names the version you published. From 0.7.1 the server's handshake tells the model the same:
a tool missing from its list is blocked in the client, to be allowed in its tool settings before a new chat.

Point Desktop at the published binary, never at `dotnet run`. `dotnet run` runs whatever build the source tree holds,
which may be older or newer than the installed server, against your real `campaigns.db` unless the entry also sets
the development environment shown above; without `--no-build` it builds first, and build output on stdout corrupts
the MCP stream. With the same binary and no `env`, Desktop and Claude Code share `campaigns.db` and `srd.db`: upgrade
both together, in the order under Install for Claude Code. Desktop's agent mode gets the skill from the claude.ai
upload; a hand copy in `~/.claude/skills` reaches Claude Code only.

## Build and test

```bash
dotnet build DndMcp.sln
dotnet test  DndMcp.sln
```

The simulator's calibration battery (`DndMcp.IntegrationTests/Calibration/`) guards its numbers against regressions:
648 fixed fights and test-dummy cells at seed 42, compared with the committed `snapshot.json` (a move of more than 3
points in a win or defeat rate, or more than 3% and at least 0.3 in a damage per round, fails). Its smoke set of 12
cells runs in every `dotnet test`, or alone in a few seconds; the full set and the exit measurement need
`DND_MCP_CALIBRATE` and take about 15 seconds in Release (about a minute in Debug):

```bash
dotnet test DndMcp.IntegrationTests -nodeReuse:false --filter Category=Calibration    # the smoke set
DND_MCP_CALIBRATE=1 dotnet test DndMcp.IntegrationTests -c Release -nodeReuse:false --filter Category=Calibration
```

With `DND_MCP_CALIBRATE=update` the full run also writes `snapshot.new.json` and `calibration-moves.md` (every cell, old
→ new) to the test output directory: explain each move before copying the new snapshot over the committed one. The exit
measurement writes `calibration-report.md` there too.

## Attribution

The statements below are also served to MCP clients as the `rules://attribution` resource (and by `rules_get` with
ref `rules://attribution`), with the exact data versions and the 5e-database licence, and every rules result names the
SRD it comes from.

This work includes material taken from the System Reference Document 5.1 ("SRD 5.1") by Wizards of the Coast LLC
and available at https://dnd.wizards.com/resources/systems-reference-document. The SRD 5.1 is licensed under the
Creative Commons Attribution 4.0 International License available at
https://creativecommons.org/licenses/by/4.0/legalcode.

This work includes material from the System Reference Document 5.2.1 ("SRD 5.2.1") by Wizards of the Coast LLC,
available at https://www.dndbeyond.com/srd. The SRD 5.2.1 is licensed under the Creative Commons Attribution 4.0
International License, available at https://creativecommons.org/licenses/by/4.0/legalcode.

SRD content is taken from the [5e-bits 5e-database](https://github.com/5e-bits/5e-srd-api/tree/main/packages/5e-database)
dataset (MIT licensed; see `content/LICENSES/`), and the 2024 rules from the SRD 5.2.1 Rules Glossary as structured JSON
from the [serving-solid-characters](https://github.com/ColeHend/serving-solid-characters) project.

Curated corrections: 308 of the served records (257 from 2024, 51 from 2014) had damaged upstream text or data (text
spliced from another entry, words run together, rows missing, text cut short or back-translated, XP that contradicts
the stat block's challenge rating). Their text is replaced with the SRD's own words, copied from the SRD 5.2 markdown for 2024 and the SRD 5.1 markdown for 2014, as listed
in `content/srd-corrections.json` and explained in `content/srd-corrections.md`. Every corrected entry says so under
its title ("Corrected from the upstream data: …"), and `rules://attribution` gives the file's sha256.

Not SRD text: the 2014 encounter-building tables (XP thresholds, encounter multipliers, adventuring-day XP) and the
Monster Statistics by Challenge Rating table come from the Dungeon Master's Guide (2014), the first three also from the
free 2014 Basic Rules, not from SRD 5.1, so the CC-BY licence above does not cover them. The DPR tools add the DMG
2014's Targets in Areas of Effect (p. 249), a typical monster save bonus by CR from The Finished Book (tomedunn), and two
community reference curves: RPGBOT's DPR target and the Warlock Baseline (Form of Dread). They are included for personal
use (PLAN.md, open question 1), and every result that uses them names that source.

This project is unofficial Fan Content, compatible with fifth edition.
