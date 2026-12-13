# Who knows what: perspectives, reveals, checking a draft

Tools: `campaign_search`, `campaign_get`, `campaign_knowledge`, and `campaign_write` for the facts themselves. The user
can type `/mcp__dnd__knowledge_check <character>`, `/mcp__dnd__in_character <character>` or
`/mcp__dnd__continuity_check`; without them, follow the steps below.

## Contents

- Perspectives
- "Does X know this?"
- Revealing a fact
- Recording knowledge
- Checking a draft
- Writing in a character's voice
- Gates and forbidden words

## Perspectives

`perspective` is `author` (the default: everything, secrets and true names included), `dm`, `table`, `party`, `public`
or `character:<slug>`. Every view but the author's sees only what it knows, under the names it knows. Hidden things are
not counted or hinted at: there is no "N results hidden" and no "nothing visible".

- A creature the view knows only as "the old king" reads as "the old king" with a neutral ref (`e:3`), never by its true
  name. Asking that view for the true handle (`character:keras`) is refused as "nothing by that handle for this
  perspective", the same as for a handle that does not exist.
- The author view is for you and the user. Anything you write that players, the party or a character will read comes
  from a non-author view, or from the author view only after you have checked it against one.
- Read as author by design, whatever you ask: `campaign_history`, the `campaign://<slug>/summary`, `entity/<ref>` and
  `session/<n>` resources, and `campaign_knowledge check` output. Only `campaign://<slug>/knowledge/<perspective>`
  filters by view.
- `campaign_session` `get` and `list` also take a `perspective`; the dice log shows only open rolls to a non-author view.

## "Does X know this?"

1. `campaign_search` with `query` and `perspective: "character:<slug>"` finds what they know, by the names they know.
2. `campaign_get` with `refs` and `include: ["knowledge"]` and the same perspective reads it in full.
3. For a fact: `campaign_knowledge ledger` with `facts` (and `perspectives` if you want specific views) is a grid of who
   knows it. "no record", "not met", "not in play" and "unaware" are different cells; do not merge them.
4. Answer from what the view returned. If the conversation holds an author-only name or fact, do not let it leak into
   the answer.

## Revealing a fact

`campaign_knowledge reveal` with `facts` (or `secret`, or `handout`), `to` (default `["party"]`) and `how`, `dry_run`
first. It writes `knows` in the live session (pass `session` for another). A reveal before its gate is met is applied
anyway with warnings, and so is a statement that uses a name or word the receiving view must not have.

When a reveal warns:

- **Gate (after/with/routes) not met.** Tell the user which fact is missing and let them decide: leave it, or play the
  missing fact first.
- **Hidden name.** The fact's `statement` is shown to everyone who knows it, so the party can now read the true name.
  Fix it before the table does: rewrite the statement in the party's own words (`campaign_write` `fact` with `ref` and a
  new `statement`), give the knower a `known_as`, or, if they now know the name, record it as learned.
- **Not in play.** A fact set to canon with no established session is not "in play" for a gate that waits on it. Give it
  an `established_session` (or mark it played).

An undo of a reveal is one batch (`campaign_history undo`, `dry_run` first).

## Recording knowledge

`campaign_knowledge record` takes `targets` (fact or entity handles) and `knowers`, a list of `{who, state, known_as,
how, via, session, note}`. `who` is `party`, `table`, `public`, `dm`, `author` or `character:<slug>`. `state` is `knows`
(default), `suspects`, `believes`, `misbelieves`, `heard`, `met`, `aware`, `unrecognized`, `unaware` or `forgot`.

- To say someone does not know, record `unaware`. `retract` deletes the rows, which erases the history that they were
  ever on record. `retract` needs `targets` and `who` (a list).
- A suspicion is not knowledge: record `suspects`, not `knows`.
- `known_as` is the name this knower uses for an entity ("the old king"). When they learn the true name, record it as
  `known_as` with the true name; that ends the disguise.

## Checking a draft

`campaign_knowledge check` with `text` (required), `perspective` (the speaker, `character:<slug>`), `diegetic: true`
for a song, a letter or anything said aloud in the world, and `audience` (default `party`; only with `diegetic: true`,
otherwise it is refused). `as_of_session` checks against what they knew then.

- It returns hard flags first (names the speaker does not use, unknown entities, other campaigns' names, forbidden
  words, secrets the audience must not hear), then facts to review.
- The result is author-facing: it names the true names and secrets so you can avoid them. Never paste its words, or
  the names it flags, into the draft or into text for the players.
- Report the flags. Fix them only if the user asked you to write or revise the piece. `continuity_check`'s rule is
  "flag, never fix".

## Writing in a character's voice

1. Read their view first: `campaign_search` / `campaign_get` with their perspective, or the resource
   `campaign://<slug>/knowledge/character:<slug>`.
2. Draft from only that.
3. Run `campaign_knowledge check` on the draft (diegetic if it is spoken or sung) before showing it, and fix every hard flag.
4. Show the draft. Mention flags you could not fix.

## Gates and forbidden words

A fact's `gate` (set with `campaign_write`) can hold: `after` (facts that must be in play first), `with` (facts that
must reach the same knowers in the same session), `prefer` (advisory), `seeds` (clues), `routes` (independent routes,
each complete at `min_clues`), and forbidden words (`forbidden_terms`, with `forbidden_until` for when they lift).
Gates only warn; the table's record stands. Read a gated fact with `campaign_get include ["knowledge"]` before planning
a reveal, and tell the user when a gate is closed.
