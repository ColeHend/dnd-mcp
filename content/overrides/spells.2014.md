# spells.2014.json

Combat facts for SRD 5.1 (2014) spells that the spell record's structure leaves out or states in a way a fight cannot
use. Read by `SpellOverlay`; `SpellNormalizer` derives each 2014 spell's profile from the record (attack type, save,
area, damage and healing tables) and the entry's fields then win. Every value is from the spell's own SRD 5.1 text (the
record's `desc` and `higher_level`, which ship in the data); `SpellOverlayTests.Entries_2014_EveryValueIsInTheSpellsOwnText`
holds each entry to that text.

## Format

An object keyed by spell index. Fields (all optional): `kind` (`attack` | `save` | `auto_hit` | `heal` | `parry` | `counter`),
`attack` (`melee` | `ranged`), `save` (ability key), `on_success` (`half` | `none`), `damage` and `upcast`
(`[{"dice", "type"}]`, at the spell's level and per slot level above), `damage_adds_modifier`, `cantrip`
(`dice` | `beams`), `targets` / `upcast_targets`, `area` / `no_area`, `condition`
(`{"condition", "duration", "rounds"?, "ends_on_damage"?, "loses_turns"?, "save_on_damage"?}` in the stat block vocabulary), `heal` / `heal_modifier` / `upcast_heal`,
`ac_bonus`, `kill_at_or_below_hp` (a target with at most that many hit points dies outright), `save_advantage` (the target has Advantage on the first save), `condition_at_or_below_hp` (a target with at most that many hit points gets the condition; Power Word Stun), `approximation` (how a
lingering effect is simplified: an `approximated` warning on every caster) and `note`. Counts and sizes are range
checked at load (targets 1–20, upcast targets 0–10, area size 1–1000, AC bonus 1–10, kill threshold 1–1000, condition threshold 1–1000).

## What is here

- Scorching Ray (three rays, one attack each), Magic Missile (three auto-hitting darts, not one 3d4+3 roll), Eldritch
  Blast (beams by caster level): counts the record's tables cannot express.
- Hold Person, Hold Monster (paralyzed, save ends, 1 minute), Blindness/Deafness (blinded), Entangle and Web
  (restrained until a Strength check escapes): the record has the save but no condition.
- Acid Arrow's delayed 2d4, Flame Strike's area (the record's 40 is the cylinder's height, the radius is 10),
  Disintegrate (one creature: the recorded cube is for objects), Spirit Guardians (no damage in the record), Shield
  (+5 AC as a parry).
- Power Word Kill: a creature with 100 hit points or fewer dies; the record has no damage, so without the entry the
  spell is not cast at all.
- Approximations for areas that linger (Cloudkill, Insect Plague, Wall of Fire, Blade Barrier): their damage is dealt
  once, when cast.
- Notes only, on what the cast leaves out: Guiding Bolt (the Advantage it grants on the next attack roll) and Spiritual
  Weapon (cast as a Bonus Action; its attacks on later turns).

Which spells have no combat effect or are not modelled is a judgment, not a fact of the text: that catalogue is code
(`SpellNormalizer.NoCombatEffect` / `NotModelled`), pinned by `SpellCatalogueTests`.

## Monster control spells and Counterspell (Stage 3)

Command, Fear, Charm Person, Dominate Person, Dominate Monster, Power Word Stun and Counterspell, so the stat blocks
that cast them simulate the cast. New fields: `save_advantage` (Charm Person and Dominate: "Advantage on the save if you or
your allies are fighting it"; it applies to the first save only), `condition_at_or_below_hp` (Power Word Stun: "If the target
has 150 hit points or fewer, it is stunned"), and on a condition `ends_on_damage` (Charm Person; Sleep), `loses_turns` (the
holder skips its turns without being Incapacitated: Command, Fear, Dominate) and `save_on_damage` (Dominate: a new save each
time it takes damage). `kind` `counter` is Counterspell, which the engine resolves from the caster's own numbers. The
approximations say what is simplified: Command is Grovel, Fear does not make the creature flee, a dominated creature is not
turned against its allies.
