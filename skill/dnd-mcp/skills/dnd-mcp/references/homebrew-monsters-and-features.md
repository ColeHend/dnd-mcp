# Homebrew monsters, feats and subclass features, targeting per creature, monster features

All four are `balance_simulate` inputs or behaviour. The rest of the tool (entries, starting state, anti-magic
fields, reading a result) is in `balance-and-encounters.md`.

## Contents

- Homebrew and non-SRD monsters (`custom_monsters`)
- Feats and subclass features (`features`)
- Targeting per creature
- Monster features the simulator models

## Homebrew and non-SRD monsters (`custom_monsters`)

A creature the SRD lacks, or an SRD monster changed, goes in `custom_monsters` (up to 8 blocks), and an entry names it in
`monster` (the block's name; a count in the name or `count` as usual). Fields are listed in the parameter text; a
misspelt one gets a did-you-mean. Write one block per creature from the user's numbers:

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

- **Start from an SRD monster** with `based_on` and give only the changes. "An Ogre with 120 HP and fire resistance" is
  `{"name": "Ogre Brute", "based_on": "Ogre", "hp": 120, "resistances": ["fire"]}`. Scalars replace, lists add, an
  action named like the base's replaces it, and `remove` drops the base's actions or traits by name. `based_on` is the
  only way to give a block spells, spell immunity by level, auras, retaliation, Relentless or a death burst.
- **A creature from a book the server lacks** (a mind flayer): write what you know of it, and put what a block cannot
  express in `not_modelled` as "Name: what it does". The result lists each one under the block (the caveat names only
  the first); tell the user every one that was not simulated.

  ```json
  {"party": [{"archetype": "fighter", "level": 9}, {"archetype": "wizard", "level": 9}, {"archetype": "cleric", "level": 9},
             {"archetype": "rogue", "level": 9}],
   "enemies": [{"monster": "Mind Flayer"}],
   "custom_monsters": [{"name": "Mind Flayer", "cr": 7, "ac": 15, "hp": 71,
     "abilities": {"str": 11, "dex": 12, "con": 12, "int": 19, "wis": 17, "cha": 17}, "saves": {"int": 7, "wis": 6, "cha": 6},
     "traits": ["magic_resistance"],
     "actions": [{"name": "Mind Blast", "save": {"ability": "int", "dc": 15}, "damage": "4d8+4", "damage_type": "psychic",
                  "area": {"shape": "cone", "size": 60}, "condition": {"name": "stunned", "ends": "save", "rounds": 10},
                  "recharge": "5-6"},
                 {"name": "Tentacles", "to_hit": 7, "damage": "2d10+4", "damage_type": "psychic"}],
     "not_modelled": ["Extract Brain: kills a grappled, incapacitated humanoid", "Innate Spellcasting: Dominate Monster, Plane Shift"]}]}
  ```
- Give `cr` and `abilities` (or `saves`) when the user has them: without them a note says the CR was taken from the HP
  (it sets XP and proficiency) and every save is +0. Relay those notes.
- `traits` is a list of words (`["magic_resistance", "ignores_fields"]`), never an object (an object of `true` flags is
  read as its keys); `absorbs_spells`, `sneak_attack`, `martial_advantage` and `regeneration` are fields of their own.
  A condition's `ends` is one of `save`, `escape`, `rounds`, `start_of_turn`, `end_of_turn` or `fight` ("save_ends"
  is read as `save`; "never" and "until cured" as `fight`).
- The same block can sit on either side. An entry's `edition` beside a block is refused (put it in the block), and
  `features` on a block's entry is refused (a block's features are its own fields).
- A block's `custom/…` ref prints only where it has gaps; `rules_get` cannot show it, `from_state` takes no blocks, and
  the live `combat` tracker holds none (give the creature there with `hp`, `ac` and `cr`).

The anti-magic encounter as blocks (a boss carrying a check-field stone, six skirmishers, a second stone set in their
front line; the boss's traits sit on its block, so `antimagic` keeps only the fields), with the boss going for
concentrating casters while the skirmishers spread out:

```json
{"edition": "2024", "party": [{"archetype": "barbarian", "level": 8}, {"archetype": "monk", "level": 8},
   {"archetype": "fighter", "level": 8}, {"archetype": "bard", "level": 8}, {"archetype": "cleric", "level": 8}],
 "enemies": [{"monster": "Stone Bearer"}, {"monster": "Skirmisher", "count": 6}],
 "custom_monsters": [
  {"name": "Stone Bearer", "cr": 9, "ac": 17, "hp": 153, "initiative_bonus": 6,
   "abilities": {"str": 20, "dex": 14, "con": 18, "int": 14, "wis": 16, "cha": 12},
   "saves": {"str": 9, "dex": 2, "con": 8, "int": 2, "wis": 7, "cha": 1},
   "traits": ["ignores_fields", "hits_end_concentration"], "absorbs_spells": {"max_level": 3, "temp_hp": 15},
   "multiattack": [{"Greatsword": 3}],
   "actions": [{"name": "Greatsword", "to_hit": 9, "damage": "2d6+5", "damage_type": "slashing",
                "riders": [{"damage": "1d10", "damage_type": "force"}]}]},
  {"name": "Skirmisher", "cr": 3, "ac": 16, "hp": 65, "initiative_bonus": 6, "martial_advantage": "2d6",
   "abilities": {"str": 12, "dex": 18, "con": 14, "int": 12, "wis": 14, "cha": 10}, "multiattack": [{"Shortsword": 2}],
   "actions": [{"name": "Shortsword", "to_hit": 6, "damage": "1d6+4", "damage_type": "piercing"}]}],
 "antimagic": {"fields": [
  {"name": "Worn Stone", "kind": "check", "dc": 15, "converge": true, "carried_by": "Stone Bearer",
   "object": {"ac": 17, "hp": 45, "immune": ["spells", "poison", "psychic"], "burst": {"dice": "6d6", "type": "force", "save": "dex", "dc": 15}}},
  {"name": "Set Stone", "kind": "check", "dc": 15, "converge": true,
   "object": {"side": "enemies", "position": "front", "ac": 17, "hp": 45,
              "immune": ["spells", "poison", "psychic"], "burst": {"dice": "6d6", "type": "force", "save": "dex", "dc": 15}}}]},
 "policies": {"creatures": {"Stone Bearer": "break_concentration"}}}
```

"An extra 2d6 when an ally is next to the target" is `martial_advantage`: once a turn, with an ally engaged with the
target (a build's extra damage would land on every first hit). The stones' AC, HP and burst here are the example's: use
the user's. Give a stone a burst only when the user does, and then quote its burst figures from the result. With no
stats for a stone, say so and run it both ways: as an object with assumed `ac` and `hp`, and as an unbreakable field
(`covers`). The two can differ by 30 points. A stone is an `object`, never a creature entry.

## Feats and subclass features (`features`)

Archetypes have no subclasses or feats. Add one written out, as `balance_compare`'s feature (`name`, `attacks`,
`modifiers`, `abilities`, `fighting_style`), in the entry's `features` (up to 5; archetype, build or character
entries). A fighter 6 with Great Weapon Master in a party of a Battle Master, a Moon druid, a Swords bard and an Arcane
Trickster:

```json
{"party": [{"archetype": "fighter", "level": 6,
            "features": [{"name": "Great Weapon Master", "modifiers": [
              {"kind": "bonus_damage", "name": "Great Weapon Master", "amount": "pb", "attack_action_only": true},
              {"kind": "extra_attack", "name": "Hew", "attack": "Greatsword", "action": "bonus_action", "trigger": "crit_or_kill"}]}]},
           {"archetype": "druid", "level": 6}, {"archetype": "bard", "level": 6}, {"archetype": "rogue", "level": 6}],
 "enemies": [{"monster": "Hobgoblin Warrior", "count": 6}, {"monster": "Hobgoblin Captain"}]}
```

- **Say which you modelled**: the features you wrote out, and every subclass feature you left out (here the Battle
  Master's maneuvers, the bard's and rogue's subclass features). The result shows `+ Great Weapon Master` in From and a
  `Features:` line in the assumptions.
- A name alone (`"features": ["Great Weapon Master"]`) is refused: write it out, or leave it out and say so.
- The archetype keeps its ability score increases (a feat goes on top). `abilities` set a score (give the total); HP and
  AC follow, ally buffs and class features do not (a `Read as:` line says so).
- A Moon druid cannot be built: run a plain `druid` (base Wild Shape: Wolf, Ape, then Giant Spider or Brown Bear) and say
  it has no Moon forms. A druid's features apply out of beast form only.

## Targeting per creature

`policies.party` and `policies.enemies` set a side; `policies.creatures` overrides one entry by its name (every copy) or
one copy by its label: `{"creatures": {"Stone Bearer": "break_concentration"}}`. Both sides take `focus_fire`,
`spread`, `threat`, `healer_first` and `break_concentration` (the last two now work for the party too). A `targeting` field on an entry is refused with this map
as the fix. The focus-fire line reruns the fights with every enemy flipped, overrides included.

## Monster features the simulator models

Modelled: absorb-to-heal (golems, the shambling mound), the rakshasa's magic defences, conditions that end on damage,
charge and pounce (first turn only), hit point maximum drain, monster Counterspell, and Command, Fear, Charm Person,
Dominate, Power Word Stun and 2024 Sleep. Approximated, so say it when it decides the answer:
- Command, Fear and Dominate cost the target its turns but not its concentration, Rage or Wild Shape. Command is
  Grovel; Fear saves each turn and never makes anyone flee; Dominate saves on each hit and never turns the target on its
  allies; Charm Person ends on any damage. A monster values them up to the round cap, so in a short fight it may cast
  them more than a table would.
- 2024 Sleep's second save is not simulated; a drain is not counted when a monster picks its attack.
- Still warned and skipped: the 2014 swallow, breath control riders, Dispel Magic, Globe of Invulnerability, Silence,
  Invisibility. `rules_get` `format: "combatant"` shows how one monster is read.
