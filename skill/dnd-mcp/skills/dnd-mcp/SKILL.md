---
name: dnd-mcp
description: >-
  Operating manual for the dnd MCP server (tools like rules_get and balance_simulate, mcp__dnd__* in Claude Code):
  dice and odds, SRD rules lookup (2014 and 2024), encounter difficulty, damage per round, fight simulation, and
  campaign tracking (who knows what, sessions, character sheets, live combat). Use it whenever those tools are
  available and the user rolls dice or asks for odds, takes damage, heals, rests or spends a spell slot, runs
  initiative or a fight, asks "does X know this", records or recaps a session, tracks an NPC, secret, quest or clock,
  looks up a rule, spell or monster, asks how hard an encounter is, what a build's damage per round is, whether
  homebrew is balanced, or who wins a fight, even if the request never names the server. It carries what the server's
  short handshake has no room for: call order, dry_run first, perspectives, which tool takes a hit mid-fight, undo
  limits, and gaps in the rules data. Pair it with the campaign's own skill for canon and homebrew-balance for balance
  verdicts.
---

# dnd-mcp: operating the `dnd` server

The `dnd` server holds the user's real game state (`campaigns.db`) and does the maths: dice, rules text, encounter
budgets, exact damage per round and Monte Carlo fights. This skill is how to use it well. It does not repeat what each
tool is for (the server's handshake already says that); it covers order, habits and traps.

Written for dnd-mcp 0.8.0 (skill revision 2026-12-16b). If a tool or action differs from this file, trust the tool's own
description.

## Before the first call

- Know the tools by name, not by prefix: Claude Code calls them `mcp__dnd__balance_simulate` and so on, and other
  clients may use another prefix or none. If they are deferred, load the ones the job needs by name before the first
  call (in Claude Code, ToolSearch `select:mcp__dnd__balance_simulate`, with the prefix of whatever name the server was
  registered under; a keyword search returns only 5 tools unless `max_results` asks for more).
- If none of its tools exists under any prefix (no `balance_simulate`, `rules_get`, `campaign`, `combat` or other dnd
  tool named in this file), either every one of its tools is blocked in the client's tool settings or the server is
  not installed; from inside a chat the two look the same. Say so: ask the user to check the client's tool settings
  for dnd first (then to start a new chat: a chat keeps the tool list it started with), then point at the README
  section "Install for Claude Code" or "Install for Claude Desktop", whichever client is in use. Never invent a roll,
  a rules quote or an odds figure to cover for it.
- If some of its tools exist, loaded or deferred, but the one a job needs does not, the server is installed. A deferred
  tool is still listed by name: load it. One listed nowhere is hidden from this chat, and no loader brings it back:
  - If exactly the newest tools are missing (`campaign_character` and `combat`, which 0.7.0 added), the server is
    probably older than this file: ask the user to check which version is installed and to upgrade.
  - Otherwise (a chat that has only `campaign_character` and `combat`, say), the rest are most likely blocked in the
    client's tool settings, which are kept per tool. Name the missing tools and ask the user to allow all of dnd's
    tools there, not to reinstall, then start a new chat: a chat keeps the tool list it started with. In Claude
    Desktop that is dnd's permissions in Settings; in Claude Code, a deny rule under `/permissions` or a
    `--disallowedTools` flag.
  - Either way, cover the gap with neither the remaining tools nor a roll, a rules quote or an odds figure of your
    own. If the user asks for your own estimate anyway, say it is not the server's and quote no seed.
- Dice, rules, encounter difficulty, damage per round and fight simulation need no campaign: a party is a class and a
  level per member (`archetype` entries in `balance_simulate`, a list of levels in `encounter_difficulty`). The
  smallest simulation is `{"party": [{"archetype": "fighter", "level": 5}], "enemies": [{"monster": "ogre"}]}`. The
  user's sheets, a live fight in `combat` and the other campaign tools do need one. Asked to run a live fight with
  none, ask whether to create a campaign for it (see "Data safety"); `dice_roll` works meanwhile.
- With more than one campaign, check which is current (`campaign` action `list`, the marked row) and pass `campaign`
  on every call. An omitted `campaign` means the current one, which may not be the one the user means: `campaign`
  `use` or `create`, and a `combat start` or `campaign_session` `start` or `end` that names a campaign, change it.

## Seven habits

1. **Roll through `dice_roll`; never narrate a result.** Do not pass `seed` at the table: a seeded roll is a replay and
   is not logged to the live session. Use `secret: true` for rolls behind the DM's screen. An open roll's `label` shows
   in the players' views of the session, so name a creature as the players know it.
2. **Preview batches; apply single table actions directly.** Send `campaign_write`, `campaign_knowledge`
   `reveal`/`record`/`retract`, `campaign_session` `plan`/`start`/`end`/`record_past`, `combat end` and
   `campaign_history undo` with `dry_run: true` first, show the user what they would do, then send them again without
   (and ask before an undo). One hit, heal, slot, condition or roll at the table goes straight in: each prints its own
   undo call, and a preview there only slows the table. Always give the user the batch id and undo call a result prints.
   Combat steps have no `dry_run`, and `campaign_session log` is a scratchpad that is not undoable.
3. **Read through a perspective.** The default is `author`, which sees everything, secrets included. For anything a
   character or the players could see, pass `perspective` (`party`, `table`, `public`, `character:<slug>`). History and
   the `summary`, `entity` and `session` resources are author-only.
4. **Keep numbers on the sheet or in the fight, never in the chat.** HP, slots, conditions and initiative live in
   `campaign_character` and `combat`, which track durations and concentration and survive the conversation.
5. **Warnings are not refusals.** A reveal before its gate, or text using a forbidden word or a name players do not
   use, is applied with a warning. Read every warning and tell the user, because the table can already see the text.
6. **A refusal prints its own fix.** Run the call it prints. Do not re-derive it, and do not retry the same call. The
   exception is a fix that would create something just to answer a question: "There are no campaigns yet" prints
   `campaign create`, "No combat is running" prints `combat start`, and a member with no sheet prints a sheet update
   (in `balance_simulate` it also offers an `archetype` entry: take that). Fight odds, a roll and a rule need none of
   them. Create a campaign, a sheet or a fight only when the user wants it tracked, and ask first; fill a printed
   `campaign create` in from the user or the campaign's own skill (its ruleset is only an example) and preview it with
   `dry_run: true`. None of these messages means a tool is broken. `(did you mean 'saves'?)` names what to send
   instead; `('monster' is already given: remove 'type')` means drop the extra key, not rename it.
7. **Stop at a gap in the rules data.** A topic listed under "What the server does not have" is not in that edition's
   data: say so after one search at most, whatever it returns. The 2024 gaps are 2024 only: for a table on 2014 rules,
   search with `edition: "2014"`, where most of them are. Any other refusal or empty result is not a reason to give up:
   run its fix (habit 6), or ask the user for what the call needs.

## What the user says, and the call

| The user says | Call |
|---|---|
| "roll Stealth", "attack roll" | `dice_roll {"expression": "1d20+7", "label": "Stealth"}` |
| "what are the odds of ..." | `dice_odds` (dice arithmetic only: a natural 20 always hitting is not applied) |
| "Torch takes 14 fire damage", "heal Serif", "she casts at 3rd level", "we take a short rest" | `campaign_character` `damage`, `heal`, `use`, `rest`, with or without a fight running: it sends the hit to the live fight when there is one (`rest` is refused until the fight ends) |
| "hit the ogre for 2d6+5", "roll initiative", "the ogres are frightened until the end of Serif's turn", "next turn" | `combat` `damage`, `initiative`, `condition`, `next`. Monsters have no sheet, so only `combat` can hit them; it refuses when no fight is running |
| "end the fight" | `combat end` with `dry_run` first: it writes the sheets back as one batch |
| "record what happened tonight" | `campaign_session end` with `recap_md`. Not `campaign_knowledge record` |
| "record last week's session" | `campaign_session record_past`, before any write that names that session |
| "add an NPC", "that fact is now canon", "tick the clock", "the quest is done" | `campaign_write` (one batch of ops, `dry_run` first) |
| "who knows that?" | `campaign_knowledge ledger` |
| "does Belmakor know X?" | `campaign_get` or `campaign_search` with `perspective: "character:belmakor"`; a draft goes to `campaign_knowledge check` |
| "the party learns X" | `campaign_knowledge reveal` (`dry_run` first) |
| "she doesn't know X" | `campaign_knowledge record` with state `unaware`. `retract` deletes rows |
| "undo that" | `campaign_history undo` with the full `batch_id`, `dry_run` first, and ask before applying |
| "what changed since last session" | `campaign_history since {"session": N}` |
| "how hard is this fight" | `encounter_difficulty` (`party: "campaign"` takes the levels from the sheets) |
| "simulate my party", "use my character sheets" | Members with a sheet in the server go in as `character` entries (`"character:torch"`): `campaign_character` `get` lists a DM campaign's party sheets, and `campaign` `summary` names a player campaign's party. A member with no sheet, and everyone when the server answers "There are no campaigns yet", goes in as an `archetype` entry: class and level, with the campaign's ruleset as `edition`, from the campaign's own skill or from the user. If more than one party could be meant, run each or ask which; lead with what you can run, not with what is missing. Say they stand in for the sheets. Never create a campaign or a sheet for a simulation |
| "who wins" | `balance_simulate` with `archetype`, `monster`, `build` or `character` entries |
| "my homebrew boss", a monster not in the SRD (a mind flayer), "an ogre with 120 HP" | `balance_simulate` with the stat block in `custom_monsters` (`based_on` an SRD monster for a changed one) and a `monster` entry naming it: read `references/homebrew-monsters-and-features.md` first. What it cannot express goes in `not_modelled`: tell the user it was not simulated |
| "a Battle Master with Great Weapon Master", any subclass or feat | The class as `archetype`, the feature written out in that entry's `features` (never by name). Say which features you modelled and which you left out |
| "the boss goes after our caster", "they focus the healer" | `policies.creatures`, entry name to policy: `{"creatures": {"Boss": "break_concentration"}}`. Not a `targeting` field on the entry |
| "who wins from here", "should they run?" | The user gives the numbers: simulate from them. Put `current_hp` (and `temp_hp`) on each wounded entry, monsters included (`{"monster": "Ogre", "current_hp": 30}`), and spent slots and features in `uses_left`, by that entry's own keys (`{"slot:3": 0}` on a wizard, `{"Action Surge": 0}` on a fighter; a refusal lists the keys). These take count 1: give each wounded copy its own entry. `hp` is the maximum, not the HP left: never lower it to show wounds; give `hp` too when the user's maximum differs from the archetype's. A fight running in the server's `combat` tracker: `balance_simulate` `{"encounter": "current", "from_state": true}`, which refuses if none is running. Never call `combat` first to find out |
| "inside an antimagic field", "a dead-magic zone", "spells need a check to work here" | `balance_simulate` with `antimagic` (fields and creature traits): read "Anti-magic fields and Counterspell" in `references/balance-and-encounters.md` first. The SRD Antimagic Field spell (a field `carried_by` its caster) needs `"concentration": true`, which the parameter text does not mention |
| "is this feat overtuned", "what is its damage per round" | `balance_compare` (baseline = the official option) / `balance_dpr` |
| "what does grappled do", "an ogre's stat block" | `rules_get` by name or ref; `rules_search` to find a name |

## Silent traps

The server prints a fix for most mistakes. These it cannot see:

- **Mid-fight sheet edits.** `campaign_character update` writes the sheet at once while the fight keeps its own copy.
  To correct a creature in a fight use `combat set` (`hp`, `ac`, ...). Otherwise `combat end` refuses, and `force: true`
  overwrites the edit with the fight's numbers.
- **The night's order.** `campaign_session end` closes the session the writes belong to. Write the night's batch first and
  `end` last: a write after it belongs to no session, so what the party learned is undated.
- **Statements are shown as written.** A fact's `statement` reads verbatim to everyone who knows it. A hidden-name warning
  means the party can read the true name now: reword the statement in their words (`campaign_write` `fact` with `ref`).
- **Whose roll it is.** A roll made outside a creature's own turn (a reaction, a legendary action) needs `source`;
  without it the roll belongs to whoever's turn it is, and that decides whether it is logged open or secret.
- **One initiative per kind.** Identical monsters added together share one initiative value: give `Ogre` once, not
  `Ogre 2` as well. Their names are `Ogre`, `Ogre 2`, and so on.

## Jobs, and where to read next

This file is enough for most calls. Open a reference when you need its detail: a first-time setup, a job this file only
sketches, or a refusal it does not explain. The user can also type the matching server prompt (Claude Code:
`/mcp__dnd__<name>`, with the server's registered name in place of `dnd`); you cannot start one yourself, so follow the
same order without it.

| Job | Reference | Server prompt |
|---|---|---|
| A table night: session, rolls, sheets, a fight, the recap | `references/table-night.md` | `session_recap`, `session_prep` |
| Who knows what, a character's view, checking a draft | `references/knowledge-and-perspectives.md` | `knowledge_check`, `in_character`, `continuity_check` |
| Campaign records, handles, undo | `references/records-and-undo.md` | |
| Encounter difficulty, damage per round, homebrew, simulation | `references/balance-and-encounters.md` | `homebrew_review` |
| Homebrew or non-SRD monsters, feats and subclass features, targeting per creature, monster features in a simulation | `references/homebrew-monsters-and-features.md` | |
| Rules, spells, monsters, dice | `references/rules-and-dice.md` | |

## What the server does not have

Not in its data, in either edition: multiclassing rules; and in 2024, the Playing the Game, Character Creation (except
the advancement table) and Gameplay Toolbox (except the encounter budget) chapters, the Spells chapter's casting rules
and the Equipment chapter's prose. A search for these finds nothing on point: "no entries match" (with a hint to try the
other edition or a prefix) or, for several words, entries that match only some of them. That is a gap in the server's
data, not proof the rule does not exist. Tell the user it is not in this server's data. Do not keep searching, and do
not quote it from memory as if the server had returned it.

## Reading results

- **Balance band.** Under, On budget, Creeping, Over, Breaking, from the level-equivalent (damage gained divided by what
  one more level adds in that tier). A band read from a bare `feature` against the same build without it is not a
  verdict. For a verdict the baseline is the official option the homebrew should match (a feat at an ASI level is
  judged against the ASI it replaces). Quote the target, the horizon and the assumptions the result prints; they are
  part of the answer.
- **Fight odds.** `balance_simulate` gives win, defeat and death odds with 95% intervals. Quote the interval and the
  seed. For the risk to the party quote "A party member dies or is left dying", never "dies" alone (the dying's death
  saves are not rolled); "Party defeated" is every PC at 0 HP, a TPK unless the enemies leave. The line "With enemies
  on focus fire (the same fights)" reruns them with the other enemy targeting: when it is far from the headline,
  report both. Relay each `Caveat:` line under the headline and the line saying who starts how ("Everyone starts at
  full HP …", "Starting state from the entries: …" or "Resumed from a live fight: …"). It has no grid, no lair actions
  in an explicit call and no morale; the result lists what it left out.
- **Counterspell.** When the Assumptions say "a monster with Counterspell counters a spell", the enemies (a mage, a
  lich, a 2024 archmage) can counter the party's spells. Say so whenever the party has casters, beside the party's
  own counters.
- **`Read as:` lines** mean the server repaired the call; it ran unless the result is a refusal (a repair line can come
  with one). Send the repaired form next time, and when the repair changed what was simulated (a count, another
  edition's stat block, `hp` read as the maximum), say so and report what the line names.
- **Encounter difficulty.** The two editions use different methods (2014 DMG thresholds and multiplier; 2024 XP budget).
  With `edition: "both"` report both and do not average them.

## Pairing with the campaign's own skill

The server holds state and mechanics; a campaign skill holds canon, voice and the author's intent. Use both: read the
skill for who a character is and what the table has been told, and the server for what is recorded and who knows it.
When they disagree (a level, a name, a date), tell the user and change neither silently. When the server holds no
campaign, the party lives in the skill: read each member's class and level, and the campaign's ruleset, from it. Pass
that ruleset as `edition` to `balance_simulate` and `encounter_difficulty` (with no campaign both default to 2024), and
say which levels and edition you used. Moving a campaign from a skill into the server is a manual job in this
version: dry-run the writes, and keep the skill's own caveats on anything uncertain.

## Data safety

`campaigns.db` is the user's data, backed up automatically but not disposable. Put demos, tests and experiments that
write campaign data in a clearly named throwaway campaign, never in an existing one; a simulated fight, a roll or a
rules lookup needs no campaign at all. `restore` is a command-line command only: no tool does it, and you must not
offer to.
