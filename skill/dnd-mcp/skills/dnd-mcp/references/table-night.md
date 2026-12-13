# A table night: session, rolls, sheets, a fight, the recap

Tools: `campaign_session`, `dice_roll`, `campaign_character`, `combat`. The order below is the order a night runs. The
user can type `/mcp__dnd__session_prep` before and `/mcp__dnd__session_recap` after; without them, follow the same steps.

## Contents

- Before the night
- Start the session
- During play: rolls and sheets
- A fight
- End the night
- A session played earlier

## Before the night

- `campaign` `list` shows which campaign is current. Pass `campaign` explicitly from here on if there is more than one.
- `campaign_session plan` (`session`, `title`, `prep_md`) stores prep; `campaign_session list` and `get` read sessions.
- Party sheets must exist before a fight can play them. `campaign_character update` with a `sheet` creates one (classes
  and level, abilities, AC, `max_hp` and `hp`; slots and hit dice are filled from the class table). A character is in
  the party when it is `member_of` `faction:the-party` (`campaign_write` link). In a player campaign the user's own
  character is the default `character`; in a DM campaign every character call except `get` needs one (`get` with none
  lists the party).

## Start the session

`campaign_session start` (optional `attendance`, `ingame`, `title`). It makes the session live and the campaign current.
From then on every `campaign_write` without a `session` belongs to it, knowledge written defaults to it, and every
`dice_roll` is logged to it (the result's last line says so). A roll made while another campaign is current says which
campaign's session is live: `campaign use` that campaign so the night's rolls and writes go there.

`campaign_session log` appends notes to the live session's scratchpad. It is not undoable and not in the history, and
`end` reads the log back when it checks the recap, so it is cheap to use and safe to skip.

## During play: rolls and sheets

- Rolls: `dice_roll {"expression": "1d20+7>=15", "label": "Stealth"}`. `times` repeats; `adv`, `dis`, `kh`, `dl` and
  `[fire]`-style damage tags are in the expression. `secret: true` logs a roll as behind the DM's screen. No `seed`.
- A hit, a heal, a slot, a rest, a condition: `campaign_character` `damage` (`amount`, `damage_type`), `heal`, `temp_hp`,
  `use` (`slot_level`, `pact` or `resource`; a negative `amount` restores), `rest` (`kind` short or long; `hit_dice` to
  spend), `condition` (`add`, `remove`; `["concentration"]` ends the sheet's concentration; `level` for exhaustion).
  Each one is a batch with an undo call printed. Resistances apply and temp HP goes first.
- Other changes: `level_up`, `xp` (signed), `inventory` (`items`, signed `qty`), `currency` (`coins`, signed).
- Every one of these takes `dry_run`.

## A fight

1. `combat start` with `name` and `combatants` (`[{"srd": "Ogre", "count": 2}]`, or a character, or a custom `name` with
   `hp` and `ac`). The party joins from their sheets by default. `prepare` builds a fight for later; a prepared fight
   refuses every action until `start`. A `start` that names a campaign makes it the current one (the result says so);
   other actions use a named campaign for that call only.
   - A custom combatant (no `srd`, no sheet) also takes `resist`, `immune` and `vulnerable` (damage types or `"all"`,
     applied as a stat block's are), `cr` (`"1/2"` or a number: its XP at `end`, and how `balance_simulate` sizes it)
     and `uses` (`{"Stay Up, Soldier!": 2}`, 1 to 99 each, spent with `use` (name it in `resource`); once added, a use
     stays for the fight). `set` changes them (`[]` clears a list). On an `srd` monster or a sheet character they are
     refused with another way to get the same effect.
2. `combat initiative` with `rolls` for the creatures whose dice the table rolled (`face` for a d20 face, `total` for a
   final number); the server rolls the rest. Identical monsters added together share one value: give `Ogre` once, and
   `Ogre 2` as well is refused. Then `next` moves the turn. Give `from` (the creature whose turn it is)
   so a retried call is refused instead of skipping a turn.
3. Each step: `damage`, `heal`, `condition`, `concentration`, `use`, `legendary`, `death_save`. Each answers with what
   changed, the initiative table and any reminder (a concentration save and its DC, a condition ending, a creature
   dropping), and each reminder carries the call that resolves it.
4. `targets` is always a list, even for one creature. Use the names the initiative table prints: the first of two Ogres
   is `Ogre` and the second `Ogre 2`, and a trailing `*` (`Ogre*`) means every copy.
5. Damage: give `dice` as the normal dice (a critical doubles them) or `amount` as a fixed number the table rolled; the
   server rolls what you leave out. Give `source` for any roll made outside that creature's own turn (a reaction, a
   legendary action, an opportunity attack); without it the roll belongs to whoever's turn it is, which decides whose
   roll is logged and whether it shows to the players. `secret: true` overrides the default either way.
6. Conditions: give `source` (the grappler, the one causing the fear, the charmer, the concentrating caster) when
   another creature imposes one. With none, the turn-holder is assumed only where a source is needed, and the result
   gives the reason ("Source assumed: …"). Charmed, frightened, grappled or an until-escape duration on the
   turn-holder itself with no source is refused: give the source. A self buff (Rage, Shield until the start of its
   next turn) keeps the turn-holder. A concentration duration needs the concentrating creature as source; if the
   turn-holder is not concentrating, the refusal names who is (`Concentrating now: Misty (Sleep): give source
   "misty".`).
7. Sleep: a creature unconscious above 0 HP is struck out as defeated and skipped by `next`, but still gets its
   save-ends prompt at the end of its skipped turn. Damage does not wake it: when damage leaves it asleep, the result
   prints the call that removes `unconscious`; send it if the sleep ends on damage (the Sleep spell). However the
   sleep ends, the creature is "back in the fight (no longer defeated)".
8. `combat state` with `perspective: "party"` (or `character:<slug>`) is the players' board: no hidden creature, no
   secret name, no roll. Plain `state` is the DM's.
9. End: `combat end` with `dry_run: true` first, then without. It writes each sheet's HP, slots, resources, conditions
   and items back as one batch, with `outcome`, `xp`, `loot` and `currency` if given. A sheet with no XP total is not
   given XP; the result prints the `campaign_character xp` call that starts one. `discard: true` ends the fight and
   writes nothing.

### Mid-fight rules that surprise

- While a character is in a live fight, `campaign_character` `damage`, `heal`, `temp_hp`, `use` and `condition` go to
  the fight, not the sheet ("Applied to the live fight ...; written to the sheet when it ends"). A hit to a character is
  always right through `campaign_character`.
- The sheet's HP does not change until `combat end`. `campaign_character get` shows both.
- `campaign_character rest` is refused until the fight ends. The refusal names the `combat end` call.
- `campaign_character update` is not routed: it writes the sheet at once. If the fight also changed that field, `combat
  end` refuses ("these changed since the fight began") and names two ways out: `force: true`, which overwrites the sheet
  edit with the fight's numbers, or `discard: true`. Do not use `update` for HP, slots or conditions mid-fight: correct a creature in a fight with `combat set` (`hp`, `ac`,
  `max_hp_reduction`, ...), which reaches the sheet at `end`.
- `combat` with no fight running refuses and prints the `start` call, except `state`, which says no combat is running.
- Combat steps write nothing to `campaign_history`; the whole fight is one batch at `end`. Undo that batch to put the
  sheets back.

## End the night

For a session that is live, in this order:

1. Write what the table learned: one `campaign_write` batch (facts, who knows them, status changes, clock ticks),
   `dry_run` first, with no `session` (it joins the live one).
2. `campaign_session end` with `recap_md` last (`attendance`, `next_hooks` optional). Ending closes the session the writes
   belong to: a write sent after it belongs to no session, so what the party learned is not dated.
3. Read the checklist `end` returns (names in the recap that match nothing, clocks not ticked, facts nobody learned,
   gated reveals, inventions to accept or strike, attendance) and offer to fix each item.

`end` makes a backup of `campaigns.db` and is itself a batch that can be undone.

## A session played earlier

`campaign_session record_past` comes first (`session`, `played_on`, `recap_md`, `attendance`), because a write can only
name a session that exists: naming one that does not is refused with this fix, and a `dry_run` of `record_past` does not
create it, so dry-run the `campaign_write` batch only after `record_past` has been applied. Then the `campaign_write` batch with
`session` set to that number. `record_past` also corrects a session already recorded.
