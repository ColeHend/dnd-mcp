# Rules lookup and dice

Tools: `rules_search`, `rules_get`, `dice_roll`, `dice_odds`.

## Contents

- Finding and quoting a rule
- What is not in the data
- The rules tables
- Rolling
- Odds

## Finding and quoting a rule

- `rules_get` by `name` when you know it ("Fireball", "Adult Red Dragon", "Grappled"; case and punctuation do not
  matter, and a renamed entry's other-edition name works: "Thug" finds the 2024 Tough). By `ref` when a search or an
  earlier result gave one (`2024/spell/fireball`; `spell/fireball` uses the edition default). Exactly one of the two;
  both is refused.
- `rules_search` to find entries by words: every word must match, `fire*` is a prefix, an entry named by the query comes
  first, and if no entry has every word the result falls back to any word and says so. `kinds` narrows (`["spell"]`,
  `["rule", "condition"]`), `edition: "both"` searches both SRDs, `limit` is 1 to 50 (default 10).
- A name several entries share ("Shield": a spell, a magic item and armour) shows the likeliest (the spell) and lists
  the others. Pass `kind` or the other entry's `ref`.
- `edition: "both"` on `rules_get` puts 2014 and 2024 side by side, with a comparison table for spells and monsters.
- `format: "combatant"` shows a monster as `balance_simulate` reads it (see `balance-and-encounters.md`). `"full"` adds
  the raw SRD record.
- A miss lists close names and says whether the other edition has the entry.
- Quote from the result, not from memory, and say which SRD and edition it is (every result names its source: 2014 is
  SRD 5.1, 2024 is SRD 5.2.1). An entry corrected from damaged upstream data says so under its title; keep that note.

## What is not in the data

Never search for these a second time, and never quote them from memory as the server's answer:

- 2024: the Playing the Game chapter, the Character Creation chapter (except its advancement table, which is
  `rules://tables/character-advancement`), the Gameplay Toolbox (except the encounter budget, `rules://tables/xp-budget-2024`
  and `encounter_difficulty`), the Spells chapter's casting rules, the Equipment chapter's prose.
- Multiclassing, in either edition (a class entry shows only its prerequisites).

A search for one of these finds nothing on point: "no entries match" with a hint to try the other edition, or, for
several words, entries that match only some of them. That is the data gap, not the rule's absence. Say it is not in this
server's data. If you then answer from general knowledge because the user needs an answer, label it plainly as not from
the server.

## The rules tables

`rules_get` with `ref: "rules://tables"` lists them; each is also `rules://tables/<slug>`. Tables are not searched by
`rules_search`. Slugs include `cr-xp`, `xp-budget-2024`, `xp-thresholds-2014`, `encounter-multipliers-2014`,
`adventuring-day-xp-2014`, `character-advancement`, `dpr-targets-by-level`, `aoe-targets`, `gwf-expected-values` and
`monster-stats-by-cr-empirical`. The 2014 encounter tables and the monster statistics by CR come from the DMG, not the
SRD; the result says so. `rules://attribution` is the licence text.

## Rolling

`dice_roll {"expression": "1d20+7>=15", "label": "Stealth"}`. The result shows every die, including dropped, rerolled
and exploded ones, so the user can check it.

- Syntax: `NdM`, `+ - * /` (a whole-number divisor, rounded down), parentheses; `adv`, `dis` and `ea` are `2d20kh1`,
  `2d20kl1` and `3d20kh1`. Modifiers go straight after the dice with no space: `kh3` `kl1` (keep), `dh1` `dl1` (drop),
  `r1` `r<3` (reroll until it no longer matches), `ro<=2` (reroll once), `!` (explode), `min10` `max5`, `cs>=8` (count
  successes). Label a term with `[text]`: `8d6[fire]+2d6[radiant]`. A trailing comparison answers yes or no.
- Examples: `4d6dl1` (an ability score; `times: 6` for a set), `adv+7`, `2d6ro<=2+5` (2014 Great Weapon Fighting),
  `1d20min10+9` (Reliable Talent), `10d10cs>=8`.
- `times` repeats the roll (1 to 100). Limits: 1000 dice and 1000 sides per expression.
- While a campaign session is live the roll is logged to it, and the result's last line says so. `secret: true` logs it as
  a roll behind the DM's screen. Open rolls, and their `label`, show in the players' views of the session: label a roll
  with the name the players know, or roll it `secret`.
- Never pass `seed` for a table roll: a seeded roll is reproducible, so it is treated as a replay and not logged.
- Roll the dice when the user wants a roll made. Do not roll many times to estimate a probability: use `dice_odds`.

## Odds

`dice_odds {"expression": "adv+5>=15"}` gives exact probabilities (exact fractions where it can, floating point for
very large pools, a seeded simulation only when no exact form exists), with the mean, spread and percentiles. It is dice
arithmetic only: table rules such as a natural 20 always hitting, or a natural 1 always missing, are not applied, so say
so when the comparison is an attack roll.
