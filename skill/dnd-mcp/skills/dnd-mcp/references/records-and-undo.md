# Campaign records: create, find, change, undo

Tools: `campaign`, `campaign_search`, `campaign_get`, `campaign_write`, `campaign_history`.

## Contents

- Campaigns
- Handles and refs
- Finding and reading
- Writing a batch
- History and undo
- Argument traps

## Campaigns

`campaign` actions: `list`, `summary`, `get`, `create`, `update`, `use`. `create` needs `name`, `role` (`player`: the
user plays one character; `dm`: the user runs it) and `ruleset` (`2014`, `2024` or `mixed`); a player campaign also
takes `my_character`. `create` makes the new campaign current. `use` only changes which campaign is current. `update`
changes the campaign record itself (settings, in-game date), not its entries; with no change field it is refused.

Which campaign a call uses: the `campaign` it names; else the one chosen in this session (by `use`, `create`, a
`combat start` that names a campaign, or a `campaign_session` `start` or `end` that names one); else the one last
chosen; else the only one. With several campaigns and none chosen the call is refused. Any other call that names a
campaign uses it for that call only.

The campaign's `ruleset` is the default edition for `rules_*`, `encounter_difficulty` and the balance tools. A `mixed`
campaign gives no default, so 2024 applies. Pass `edition` whenever the question is about 2014 content.

## Handles and refs

| Form | Means |
|---|---|
| `character:belmakor` | an entry by kind and slug; the slug alone works where the kind is obvious |
| `e:3` | an entity by number; what a disguised entity is shown as to a non-author view |
| `f:12` | a fact by number; fact numbers are shared by every campaign in the file, so a new campaign's first fact is not necessarily `f:1` |
| `A1`, `Q22`, `F36` | a register code you or the server gave an entity or fact; a proposed invention with no code gets the next `F` code, to accept or strike |
| `session:3`, `session:live`, `session:last` | sessions |
| `character:<slug>` | also the perspective form for "what this character knows" |

Entry kinds: character, location, faction, item, lore, rule, homebrew, quest, thread, question, secret, arc, beat,
scene, session, event, handout, work, clock, front, note. `subtype` refines a kind (character: pc, npc, creature, deity,
companion; faction: party, band, organization).

## Finding and reading

- `campaign_search`: `query` (omit it to list by `kinds`, `statuses`, `tags`), `perspective`, `include_facts`,
  `as_of_session`, `limit`, `cursor`. It names the call that reads the results in full.
- `campaign_get`: `refs` (1 to 10), `include` (`relations`, `facts`, `knowledge`, `children`, `sessions`, `history`,
  `sheet`; the default is relations, facts and children; `[]` is none), `detail` (`concise` or `full`; only the author
  sees whole bodies and secret text), `perspective`, `as_of_session`.
- Neither takes an `action`.

## Writing a batch

`campaign_write` takes `ops` (at most 50), applied in order and together or not at all, one undo unit. `dry_run: true`
runs everything and writes nothing; it assigns the same codes the real call will. `reason` is kept in the history.
`session` defaults to the live session, else none.

Ops: `upsert` (a `ref`, or `kind` and `name`, which creates when nothing of that kind has the name), `delete` and
`restore` (soft), `link` and `unlink` (`from`, `rel`, `to`; `rel` in snake_case such as `member_of`, `ally_of`), `fact`
(`statement` creates; `ref` updates), `status` (`ref`, `status`), `tick` (a clock's `ref`; `amount` defaults to 1),
`answer` (a question's `ref`, `answer_md`) and `objective` (`ref`, `text` adds one; `objective` number updates it).
Every field's description says which ops take it, and a field the op does not take is refused with the op and field named.

- Reference a fact made earlier in the same batch by its `code` (`"A1"`).
- Visibility: `public`, `party`, `restricted` (only the knowers named in `known_by`, and the author) or `author`.
  `secret_md` and author-only text never reach another perspective.
- Text that players can read (`summary`, `body_md`, a fact's `statement`) is checked for
  forbidden words and for names those players do not use; a hit is a warning on an applied write. Read the warnings.
- Material you invent that the user did not state gets `canon_status: "proposed"` and an `F` code. Say which they are so
  the user can accept or strike them.

## History and undo

`campaign_history` is always the author's view.

- `since` (`session`, or `since` as a date), `entity` (`ref`), `as_of` (`session`, `refs`: entries as they stood at the
  end of that session), `batch` (`batch_id`), `undo` (`batch_id`).
- `undo` reverses exactly one batch as a new batch. Always `dry_run: true` first, show the user what would be reversed,
  and ask before applying.
- `batch_id` must be given in full, as a result printed it. Batches made within a minute share their first 8
  characters, and a short id that matches several is refused with the list.
- Undo is refused, naming the batches to undo first (newest first), when later changes build on the batch.
- Undoing the same batch twice is refused; to redo, undo the undo's own batch (its id is printed).
- A fight's steps and `campaign_session log` write no batch. A fight is one batch at `combat end`.

## Argument traps

- Action-dispatched tools (`campaign`, `campaign_knowledge`, `campaign_session`, `campaign_history`,
  `campaign_character`, `combat`) refuse an argument the action does not take; they do not ignore it. Send only what the
  action lists. `campaign_write`, `campaign_get`, `campaign_search`, the rules, dice, encounter and balance tools take no `action`.
- The same word means different things: `session` is a number everywhere; `targets` is a list of creature names in
  `combat` but of handles in `campaign_knowledge` and `campaign_history`; `amount` is HP, uses, XP or HP gained
  depending on the action; `edition: "both"` exists only for `rules_*` and `encounter_difficulty`.
- Names are snake_case: `dry_run`, `as_of_session`, `damage_type`, `slot_level`, `batch_id`, `from_state`.
- The same thing has different field names per tool. `balance_simulate` entries: `hp` (the maximum), `current_hp`,
  `temp_hp`, `uses_left`, `initiative_bonus`. Sheets (`campaign_character`): `hp` (current), `max_hp`, `temp_hp`,
  `slots`, `save_bonus`, `spell_save_dc`, and `resist`, `immune`, `vulnerable` inside `defenses`. `combat` combatants:
  `hp`, `init_bonus`, `resist`, `immune`, `vulnerable`, `uses`. `balance_dpr` targets: `resistances`, `immunities`,
  `vulnerabilities`. Damage: `amount` in `combat` (or `dice`) and `campaign_character`; `damage` and `damage_type` on
  a build's attack. A refusal suggests the right one: `(did you mean 'current_hp'?)`.
- A list or object sent as a JSON string, one object where a list goes, and `"true"`/`"false"` for a boolean are read
  as meant, each with a `Read as:` line at the end of the result: send the repaired form next time. A bare word where
  a list goes (`"resist": "fire"`, `"kinds": "spell"`) and JSON encoded twice are refused. Numbers sent as strings
  (`"20"`) are taken as they are.
- `attendance` on `end` and `record_past` replaces the recorded list; it does not merge.
