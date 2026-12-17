using System.Buffers.Binary;
using System.ComponentModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using DndMcp.Domain.Campaign;
using DndMcp.Domain.Characters;
using DndMcp.Domain.Combat;
using DndMcp.Domain.Core;
using DndMcp.Domain.Features;
using DndMcp.Domain.Simulation;
using DndMcp.Formatting;
using DndMcp.Formatting.Campaign;
using DndMcp.Hosting;
using DndMcp.Repository.Campaign.Characters;
using DndMcp.Repository.Campaign.Combat;
using DndMcp.Repository.Srd.Index;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace DndMcp.Tools;

/// <summary>
/// <c>balance_simulate</c>: Monte Carlo fights between a party and enemies (<see cref="Simulator"/>), reported as outcome
/// probabilities with confidence intervals, rounds and per-combatant statistics. Thin by design, like
/// <see cref="BalanceTools"/>: bind the spec classes, resolve every SRD monster to its stat block
/// (<see cref="StatBlockService"/>), hand everything to the Domain, render with <see cref="SimulationMarkdown"/>.
///
/// <para>
/// <b>Every check lives in the Domain</b> except the two only the host can make: whether a monster name is in the SRD
/// (<see cref="StatBlockService"/>, with <c>encounter_difficulty</c>'s resolution and close names) and the argument
/// guard's schema checks. A monster entry never reaches the Domain without its stat block: <see cref="Simulator"/> treats
/// that as a host bug (an <see cref="ArgumentException"/>, the SDK's generic error), so a blank monster name is refused here.
/// </para>
/// <para>
/// <b>Which edition's stat block.</b> A monster is looked up in its entry's <c>edition</c>, else the fight's
/// <c>edition</c>, else the party's (the first party entry's build or entry edition), else the active campaign's ruleset,
/// else 2024: a party of 2014 builds fights 2014 ogres unless told otherwise, as the fight itself follows the party's rules.
/// </para>
/// <para>
/// <b>The campaign's ruleset</b> (contract §9): with a campaign active, every build and archetype entry that names no
/// edition is given one before the Domain sees it (<see cref="CampaignEditionFill"/>): the call's fight <c>edition</c>,
/// else the first party entry's, else the campaign's ruleset, and the result's notes say so when the campaign decided.
/// The fight's own edition then follows the party as always. The call's editions come first so a campaign never mixes
/// editions the call did not: without it, in a 2014 campaign, <c>"edition": "2014"</c> would leave a build that names none
/// on 2024 rules (the Domain's build default ignores the fight edition) while omitting the edition gave 2014. With no
/// campaign active nothing is filled, so that pre-campaign behaviour (and every answer) is unchanged.
/// </para>
/// <para>
/// <b>Not idempotent, deliberately.</b> Without a seed each call draws a fresh seed below 2^53 from the OS
/// (<see cref="RandomNumberGenerator"/>: the host, never the Domain, which only ever sees the seed) and echoes it with how
/// to pass it back, as a JSON number; with a seed the result is identical at any thread count. A given seed is a JSON
/// number or a decimal string, because a JavaScript-based client reads numbers as doubles and silently rounds a seed above
/// 2^53: a drawn seed is kept below that so the number it is echoed as comes back exactly (<see cref="RandomSeed"/>).
/// </para>
/// <para>
/// <b>Schema size.</b> <c>party</c> carries the full entry schema (the build DSL inside it is most of it); <c>enemies</c>
/// has the same shape and is published untyped (<see cref="SameShapeAsAttribute"/>), checked by the argument guard
/// against <c>party</c>'s schema item by item, as <c>balance_compare</c>'s <c>variant</c> is against its baseline. A
/// second typed copy would push the tool's definition past 32 KB.
/// </para>
/// <para>
/// <b>Progress and cancellation.</b> The rules index wait, the wait for another call's fights (<see cref="FightGate"/>)
/// and then the fights (after each chunk, a second or so of work at most) report through one <see cref="ProgressPump"/>,
/// which sends the latest value at once and then at most every quarter second, each send awaited before the next, so a
/// watching user sees the run move and Claude Code's idle timeout is reset on a long run. The fights stop between fights
/// when the request is cancelled or the client closes the session (<see cref="SessionEnded"/>). The work is bounded by
/// <see cref="SimulationLimits.WorkBudget"/> (about 20 s at worst): a run over it is refused, except that precision mode is
/// charged only its first batch and stops its later batches at the limit, saying so.
/// </para>
/// <para>
/// <b>The fights never take the whole thread pool</b> (<see cref="FightThreads"/>, <see cref="FightGate"/>). The stdio
/// transport reads the client's next message — its <c>notifications/cancelled</c> among them — on a pool thread, and the
/// pump's sends need one too. With every pool thread in the parallel loop, a cancel was read 12.6 s after it was sent
/// while 15 cores burned on an abandoned run, and the first progress came at 81,920 of 100,000 fights: exactly what the
/// two promises above exist to prevent, and every other request on the session waited behind the run as well.
/// </para>
/// </summary>
public sealed class SimulateTools
{
    private const string Example =
        "{\"party\": [{\"archetype\": \"fighter\", \"level\": 5, \"count\": 4}], \"enemies\": [{\"monster\": \"ogre\", \"count\": 3}], \"seed\": 42}";

    /// <summary>
    /// The whole published cost of <c>custom_monsters</c> (Stage 3, 3.1): each nested shape inline, because the parameter is
    /// untyped (a typed copy of <see cref="CustomStatBlockSpec"/> would pass the schema budget). The argument guard checks
    /// the value against the generated schema, so a misspelt field gets a did-you-mean.
    /// </summary>
    private const string CustomMonstersDescription =
        "Homebrew or non-SRD stat blocks that monster entries name: [{name, based_on (an SRD monster to start from; give only the changes), cr, ac, hp, abilities {str: 18, ...}, saves {dex: 5, ...}, speed {walk: 30}, resistances, immunities, vulnerabilities (lists of damage types or \"nonmagical\"), condition_immunities, traits [\"magic_resistance\", \"ignores_fields\", ...] (a list of words), sneak_attack or martial_advantage (dice), regeneration {hp, stopped_by}, absorbs_spells {max_level, temp_hp}, absorb_damage (types that heal it), multiattack [{\"Claw\": 3}], actions: [{name, to_hit or save {ability, dc, on_success}, damage (\"2d8+5\"), damage_type, riders [{damage, damage_type, save, condition}], area {shape, size}, condition {name, ends (save, escape, rounds, start_of_turn, end_of_turn, fight), rounds, escape_dc}, charge, drain, recharge (\"5-6\"), per_day, legendary_cost}], legendary_actions (uses a round), legendary_resistance (uses a day), not_modelled [\"Name: what it does\"]}]. A misspelt field gets a did-you-mean.";

    private const string EntryExample = "{\"monster\": \"Ogre\", \"count\": 3}";

    /// <summary>
    /// The smallest call that runs, which the description opens with (contract Stage 1, 1.2): a model that read "my party"
    /// as needing a campaign, or the example as needing every field, told the user the simulator did not work (Stage 0).
    /// </summary>
    internal const string SmallestCall = "{\"party\": [{\"archetype\": \"fighter\", \"level\": 5}], \"enemies\": [{\"monster\": \"ogre\"}]}";

    /// <summary>
    /// The way out a <c>character</c> entry has that a campaign call does not (Stage 1, lane C's C-1): a party member with no
    /// sheet, or a handle that names nobody, can still fight as a class archetype, which needs no sheet and no campaign. The
    /// sheet lookup prints it in place of "create the character first" when the campaign has no characters, and before the
    /// list of handles otherwise; the no-sheet refusal offers it beside making a sheet.
    /// </summary>
    internal const string ArchetypeInstead = TrackerSimulation.ArchetypeInstead;

    /// <summary>
    /// The threads the fights may use: every core but one (at least one). Reading it the first time also raises the
    /// thread pool's minimum to four above the core count, once per process, so the pool hands out the threads the
    /// fights leave free at once rather than injecting them one every half second or so after it sees starvation: the
    /// stdio transport's read of stdin can hold one, and the pump needs one per send. Both halves are needed (measured on
    /// 16 cores, 100,000 fights): capped alone, the cancel was still unread 5 s later and the first progress came at
    /// 81,920 fights, as with no cap; raised alone, the parallel loop takes the raised threads too, and the first progress
    /// came at 30,000 to 54,000 fights. Together the cancel was read in 10 ms, and the first progress comes with the
    /// first chunks (<c>SimulateToolTests</c>' long stdio runs pin both). The cap holds across calls only because one
    /// call fights at a time (<see cref="FightGate"/>). The cost is one core of throughput; the report does not depend on
    /// the thread count (<see cref="Simulator"/>).
    /// </summary>
    internal static readonly int FightThreads = ReservePoolThreads();

    /// <summary>
    /// One call's fights at a time, process-wide, so <see cref="FightThreads"/> caps the fights of every call together.
    /// <c>balance_simulate</c> is read-only, so a client may run two at once ("party A, and party B"); each with a set of
    /// its own, two long runs wanted 30 pool threads of the 20 the minimum provides, and the starvation came back: a ping
    /// took 6 to 25 s, each call's first progress came at 60% of its run, and a cancel was read 3.3 s late. A call that
    /// waits here reports it every second (<see cref="WaitForTheFightThreadsAsync"/>), so its idle timer is reset too, and
    /// stops waiting when it is cancelled. The total time is the same as sharing the threads; the first call's answer
    /// comes sooner.
    /// </summary>
    private static readonly SemaphoreSlim FightGate = new(1, 1);

    /// <summary>How often a call waiting for <see cref="FightGate"/> reports it: as the rules index wait does.</summary>
    private static readonly TimeSpan GateReportInterval = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The answer to a call whose session ended mid-run (<see cref="SessionEnded"/>). Nobody reads it; returning it rather
    /// than the cancellation keeps a client's normal shutdown out of the log as a failed tool call with a stack trace.
    /// </summary>
    internal const string SessionEndedText = "The session ended; the simulation was stopped.";

    private readonly StatBlockService _statBlocks;

    private readonly ILogger<SimulateTools> _logger;

    private readonly ITransport? _transport;

    private readonly CampaignService _campaigns;

    /// <param name="statBlocks">The SRD stat blocks, resolved and cached once per process.</param>
    /// <param name="logger">Notes a run stopped because the session ended (<see cref="SessionEndedText"/>).</param>
    /// <param name="campaigns">The active campaign, whose ruleset fills the editions the call leaves out.</param>
    /// <param name="transport">
    /// The session's transport, which the SDK registers for the stdio (and stream) transport; absent, only the request's
    /// own token stops the fights. See <see cref="SessionEnded"/>.
    /// </param>
    public SimulateTools(StatBlockService statBlocks, ILogger<SimulateTools> logger, CampaignService campaigns, ITransport? transport = null)
    {
        _statBlocks = statBlocks;
        _logger = logger;
        _campaigns = campaigns;
        _transport = transport;
    }

    /// <summary>
    /// Completes when the client has closed the session: the transport's message reader completes once the client's input
    /// has ended (stdin closed, the MCP spec's stdio shutdown) and every message has been taken off the queue; requests
    /// still being handled, this one included, are not waited for. The SDK itself does not cancel a request still running
    /// then, and its shutdown waits for it, so an abandoned run kept 15 cores busy for 30 s more before the process could
    /// exit. The fights are stopped then instead: nobody is left to read the answer.
    /// </summary>
    private Task? SessionEnded => _transport?.MessageReader.Completion;

    // Not idempotent: without a seed the same call draws new dice. Closed-world: the SRD data this binary ships.
    [McpServerTool(Name = "balance_simulate", Title = "Simulate a fight", ReadOnly = true, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description(
        "Monte Carlo fights of a D&D 5e party vs enemies. Needs no campaign or sheets: class and level are enough.\n" +
        "Example: " + SmallestCall + "\n" +
        "Gives P(party wins) (95% CI), P(defeat), P(draw), P(a party member dies or is left dying), rounds, per combatant stats, " +
        "gaps, assumptions. Exact DPR: balance_dpr; XP difficulty: encounter_difficulty.\n" +
        "- party, enemies: entries, each exactly one of:\n" +
        "  - archetype: fighter, barbarian, paladin, ranger, rogue, monk, cleric, druid, wizard, sorcerer, warlock or " +
        "bard, with level 1-20 and edition; no subclasses (add features);\n" +
        "  - monster: an SRD monster's name or ref;\n" +
        "  - build: balance_dpr's, with hp and ac;\n" +
        "  - character: a campaign character with a sheet (\"character:torch\").\n" +
        "  Per entry also: count (1-20, e.g. {\"monster\": \"ogre\", \"count\": 3}), features, name, hp, ac, saves, initiative_bonus, " +
        "position (front or back), death_saves; with count 1, current_hp, temp_hp, uses_left.\n" +
        "- encounter: a stored fight (\"current\", \"last\" or its name) as the sides (party, enemies append); from_state: " +
        "true resumes the live fight from its HP, slots, conditions and turn. campaign: whose (default: active).\n" +
        "- iterations: default 10,000 (max 100,000); or precision: run until P(win)'s 95% half-width is at most this. " +
        "seed: repeats a result.\n" +
        "- round_cap (default 20), edition, surprise (party " +
        "or enemies), enemy_hp (average or roll), magic_weapons (by_level, none, +1, +2, +3).\n" +
        "- policies: {party, enemies, creatures {name: policy}: focus_fire|spread|threat|healer_first|break_concentration; " +
        "legendary_resistance, healing, finish_downed, pcs_win_ties}.\n" +
        "- replay: a fight's number, turn by turn.\n" +
        "- compare: {member: party position, feature: as balance_compare's}: the fights with and without it.\n" +
        "- antimagic: anti-magic fields (DC check or no magic) and creature traits.\n" +
        "- custom_monsters: homebrew stat blocks for monster entries.\n" +
        "- rulings: as balance_dpr's.")]
    public async Task<string> Simulate(
        [CheckedField("features", typeof(FeatureSpec[]))]
        [Description("The party: entries with archetype (+ level), monster, build (+ hp, ac) or character, and count, e.g. " +
                     "[{\"archetype\": \"fighter\", \"level\": 5, \"count\": 4}]. With encounter: added to its party.")]
        CombatantSpec[]? party = null,
        [Description("The enemies: entries with the same fields as party, e.g. [" + EntryExample + "]. A non-SRD monster (a mind flayer) is a custom_monsters block named in monster. With encounter: added to its enemies.")]
        [SameShapeAs("party")] object? enemies = null,
        [Description("A stored fight of the campaign as the sides: current (the active one), last (the last ended) or its name. Instead of party and enemies, or with them.")]
        string? encounter = null,
        [Description("With encounter (default current): resume the running fight from its live HP, slots, conditions, concentration and turn. Default false.")]
        [AIParameterName("from_state")] bool? fromState = null,
        [Description("The campaign of encounter and of character entries, whose ruleset fills editions. Default: the current campaign.")]
        string? campaign = null,
        [Description("Fights to run, 1-100,000. Default 10,000 (P(win) to about ±1%).")] int? iterations = null,
        [Description("A seed to repeat a result exactly, 0 to 18446744073709551615 (number or decimal string). Default: a random one, shown in the result.")]
        ulong? seed = null,
        [Description("Rounds before a fight still going is called a draw, 1-100. Default 20.")][AIParameterName("round_cap")] int? roundCap = null,
        [Description("The fight's rules: \"2014\" or \"2024\" (surprise, exhaustion, concentration). Default: the party's (an encounter's own). With a campaign active, entries naming no edition follow this, else the first party entry's, else the active campaign's ruleset.")] string? edition = null,
        [Description("Who is surprised: \"none\" (default), \"party\" or \"enemies\".")] string? surprise = null,
        [Description("Enemy hit points: \"average\" (default, the stat block's) or \"roll\" (from the hit dice each fight).")]
        [AIParameterName("enemy_hp")] string? enemyHp = null,
        [Description("Run batches of 10,000 fights until P(party wins)'s 95% half-width is at most this, 0.001-0.5 (e.g. 0.01), up to 100,000 fights (fewer for a very large fight: the work limit). Replaces iterations.")]
        double? precision = null,
        [Description("The number of one fight (1-based) to show turn by turn, e.g. 1.")] int? replay = null,
        [Description("How each side fights; every field optional, e.g. {\"enemies\": \"focus_fire\"}.")] PolicySpec? policies = null,
        [Description("The same fights with one party entry changed: {member: its 1-based position in party, feature: {name, " +
                     "attacks, modifiers, abilities, fighting_style}, as balance_compare's feature (attacks and modifiers as in a " +
                     "build)}, e.g. {\"member\": 1, \"feature\": {\"name\": \"Great Weapon Master\", \"modifiers\": [...]}}.")]
        [CheckedAs(typeof(CompareSpec))] object? compare = null,
        [Description("Table rulings for every build, each false by default, as balance_dpr's.")] RulingsSpec? rulings = null,
        [Description("Party archetypes' weapons: \"by_level\" (default: a +1 weapon from level 11), \"none\", or \"+1\", \"+2\" or \"+3\" from " +
                     "level 1. Builds, monsters and enemy archetypes keep their own.")]
        [AIParameterName("magic_weapons")] string? magicWeapons = null,
        [Description("Anti-magic fields and creature traits, e.g. {\"fields\": [{\"kind\": \"check\", \"dc\": 15, \"carried_by\": \"Guard\", " +
                     "\"converge\": true}], \"creatures\": [{\"name\": \"Guard\", \"ignores_fields\": true}]}. kind \"check\": each spell cast in the " +
                     "field, or at a creature in it, needs a DC check with the caster's spellcasting ability (a failure spends the slot); " +
                     "\"full\": no spells, magical effects or magic items. Anchor: carried_by an entry's name (object optional), object " +
                     "{side, position, ac, hp, immune, burst {dice, type, save, dc}} (an inert thing the other side attacks; its burst hits the foes next to it " +
                     "when destroyed), or covers \"all\", \"party\" or \"enemies\". converge: two converging fields on a " +
                     "creature make it full. Creatures: ignores_fields, hits_end_concentration, absorbs_spells {max_level, temp_hp}. " +
                     "A build's save_effect counts as a spell in a field unless \"magical\": false.")]
        [CheckedAs(typeof(AntimagicSpec))] object? antimagic = null,
        [Description(CustomMonstersDescription)]
        [CheckedAs(typeof(CustomStatBlockSpec[]))]
        [AIParameterName("custom_monsters")] object? customMonsters = null,
        RequestContext<CallToolRequestParams>? context = null,
        CancellationToken cancellationToken = default)
    {
        // The call stops with its request or with the session (SessionEnded), whichever ends first.
        using var call = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        // The request's context (bound by the SDK, not in the schema) carries the client's progress token: the pump sends
        // through the session itself, awaited, where the SDK's IProgress would send fire-and-forget (ProgressPump).
        var pump = context is { Params.ProgressToken: { } token, Server: { } server }
            ? new ProgressPump((value, ct) => server.NotifyProgressAsync(token, value, cancellationToken: ct))
            : null;
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sending = pump?.SendUntilAsync(finished.Task, call.Token) ?? Task.CompletedTask;
        try
        {
            var work = SimulateAsync(
                new SimulateCall(party, enemies, encounter, fromState, campaign, iterations, seed, roundCap, edition, surprise, enemyHp, precision,
                    replay, policies, compare, rulings, magicWeapons, antimagic, customMonsters),
                pump,
                call.Token);
            if (SessionEnded is { } ended && await Task.WhenAny(work, ended) != work)
            {
                await call.CancelAsync();
                try
                {
                    return await work;
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    // Stopped by the session's end, not by the request: the SDK would log that as a tool that failed.
                    _logger.LogInformation("balance_simulate: {Message}", SessionEndedText);
                    return SessionEndedText;
                }
            }

            return await work;
        }
        finally
        {
            // Nothing is sent once the call has its answer: a send under way finishes before the result goes out.
            finished.TrySetResult();
            await sending;
        }
    }

    /// <summary>One call's arguments, as bound.</summary>
    private sealed record SimulateCall(
        CombatantSpec[]? Party, object? Enemies, string? Encounter, bool? FromState, string? Campaign, int? Iterations, ulong? Seed, int? RoundCap,
        string? Edition, string? Surprise, string? EnemyHp, double? Precision, int? Replay, PolicySpec? Policies, object? Compare, RulingsSpec? Rulings,
        string? MagicWeapons, object? Antimagic, object? CustomMonsters);

    /// <summary>
    /// The call itself: read the campaign's part (the encounter, the <c>character</c> entries' sheets) when the call names
    /// one, resolve the monsters, check the run, wait for the fight threads (<see cref="FightGate"/>), run the fights on
    /// <see cref="FightThreads"/> threads, render.
    /// </summary>
    private async Task<string> SimulateAsync(SimulateCall call, ProgressPump? progress, CancellationToken cancellationToken)
    {
        var sinceCall = System.Diagnostics.Stopwatch.StartNew();
        var resume = call.FromState ?? false;
        var fight = string.IsNullOrWhiteSpace(call.Encounter) ? resume ? EncounterResolver.Current : null : call.Encounter;
        CheckSides(call, fight, resume);
        var customSpecs = CustomMonsters(call.CustomMonsters);
        if (resume && customSpecs.Count > 0)
        {
            throw new DndInputException(
                "from_state resumes the fight as it stands, so custom_monsters cannot add to it; leave custom_monsters out, or simulate without from_state.");
        }

        var partyEntries = call.Party ?? [];
        var enemyEntries = Enemies(call.Enemies);
        var edition = call.Edition;
        var fightEdition = CallEdition(edition);

        // The campaign is read only when the call names a part of one (contract §6.11, D7): an encounter, a character entry,
        // or the campaign itself. Then everything the call takes from a campaign comes from THAT campaign
        // (CampaignArgumentDefaults), never the active one; otherwise the ambient defaults stand as before.
        var chosen = fight is not null || HasCharacters(partyEntries) || HasCharacters(enemyEntries) || !string.IsNullOrWhiteSpace(call.Campaign)
            ? CampaignArgumentDefaults.Mapped(_campaigns, () => CampaignArgumentDefaults.Read(_campaigns, call.Campaign), "the campaign's settings were not read")
            : null;

        var simulation = fight is null ? null : CallsNameTheCampaign(chosen!, () => new EncounterSimulationLoader(_campaigns.Database).Load(chosen!.Row, fight, resume, call.Rulings));

        // character entries become the build or archetype entries of their sheets (D7) before anything reads an edition: the
        // fight edition then follows the sheet, as it follows any other first party entry. A sheet that names no ruleset
        // fights in the encounter's when the call has one (as the encounter's own members do), else in the campaign's. Every
        // entry's problems are reported together, as the Domain's are.
        var sheetAssumptions = new List<string>();
        if (chosen is not null)
        {
            var characterEdition = simulation?.Edition ?? SheetFallbackEdition(chosen, fightEdition);
            var problems = new List<string>();
            partyEntries = Expand(chosen, partyEntries, "party", characterEdition, sheetAssumptions, problems);
            enemyEntries = Expand(chosen, enemyEntries, "enemies", characterEdition, sheetAssumptions, problems);
            DslProblems.ThrowIfAny(problems, "simulation");
        }

        var campaign = chosen is null ? new CampaignEditionFill(_campaigns) : new CampaignEditionFill(chosen);

        // With a campaign active, an entry that names no edition takes the call's own first (the fight's, else the encounter's,
        // else the first party entry's) and only then the campaign's ruleset. An edition that is not one is left for the Domain
        // to refuse.
        if (edition is null || fightEdition is not null)
        {
            var given = fightEdition ?? simulation?.Edition ?? PartyEdition(partyEntries);
            partyEntries = campaign.Fill(partyEntries, given);
            enemyEntries = campaign.Fill(enemyEntries, given);
        }

        var partyEdition = simulation?.Edition ?? PartyEdition(partyEntries);

        // Lines on how the call was read (contract Stage 1 §3.1), the host's own: a count in a monster's name, a stat block
        // from another edition or under another name, precision over iterations. They go first in the result's notes.
        var readAs = new List<string>();
        string LookupEdition(CombatantSpec entry) =>
            CallEdition(entry.Edition) ?? fightEdition ?? partyEdition ?? (edition is null ? campaign.MonsterFallback() : DslValues.Editions.Default);

        readAs.AddRange(LoweredHp(call.Party ?? [], "party", LookupEdition));
        readAs.AddRange(LoweredHp(Enemies(call.Enemies), "enemies", LookupEdition));

        partyEntries = Unquoted(partyEntries, "party", readAs);
        enemyEntries = Unquoted(enemyEntries, "enemies", readAs);
        var countProblems = new List<string>();
        var counted = new Dictionary<(string List, int Item), (string Typed, int Count, bool OneAssumed)>();

        // A monster entry that names a custom block (3.1, B3) is that block, matched before any SRD lookup; a block's name
        // shadows an SRD monster's, with no line.
        var customAt = new Dictionary<(string List, int Item), int>();
        partyEntries = MatchCustom(partyEntries, "party", customSpecs, customAt, readAs, countProblems);
        enemyEntries = MatchCustom(enemyEntries, "enemies", customSpecs, customAt, readAs, countProblems);
        partyEntries = await CountsInNamesAsync(partyEntries, "party", LookupEdition, counted, customAt, countProblems, progress, cancellationToken);
        enemyEntries = await CountsInNamesAsync(enemyEntries, "enemies", LookupEdition, counted, customAt, countProblems, progress, cancellationToken);
        DslProblems.ThrowIfAny(countProblems, "simulation");

        var sides = new[] { (List: "party", Entries: partyEntries), (List: "enemies", Entries: enemyEntries) };
        var requests = new List<(int Side, int Item, StatBlockRequest Request)>();
        for (var side = 0; side < sides.Length; side++)
        {
            var (list, entries) = sides[side];
            for (var item = 0; item < entries.Length; item++)
            {
                if (entries[item] is { Monster: { } monster, Build: null, Archetype: null } entry && !customAt.ContainsKey((list, item)))
                {
                    var where = Where(list, item, entry);
                    if (string.IsNullOrWhiteSpace(monster))
                    {
                        throw new DndInputException(
                            $"{where}: monster is empty; give an SRD monster's name or ref, e.g. {EntryExample}, or use build or archetype instead.");
                    }

                    var lookupEdition = LookupEdition(entry);
                    requests.Add((side, item, new StatBlockRequest(monster, lookupEdition, Wording(where, entry, lookupEdition, customSpecs))));
                }
            }
        }

        // Each custom block's based_on is resolved in the same batch as the SRD entries, so one refusal lists every problem.
        var baseAt = new int[customSpecs.Count];
        var baseRequests = new List<StatBlockRequest>();
        for (var i = 0; i < customSpecs.Count; i++)
        {
            baseAt[i] = -1;
            if (!string.IsNullOrWhiteSpace(customSpecs[i].BasedOn))
            {
                var block = customSpecs[i];
                baseAt[i] = baseRequests.Count;
                baseRequests.Add(new StatBlockRequest(
                    block.BasedOn!.Trim(),
                    LookupEdition(new CombatantSpec { Edition = block.Edition }),
                    StatBlockService.Wording(CustomWhere(i, block) + " based_on", "fight", CustomBasedOnAdvice)));
            }
        }

        var everyone = requests.Select(r => r.Request).Concat(baseRequests).ToList();
        var resolvedAll = everyone.Count == 0 ? [] : await _statBlocks.ResolveAsync(everyone, progress, cancellationToken);
        var resolved = resolvedAll.Take(requests.Count).ToList();

        var blocks = new Dictionary<(int Side, int Item), StatBlock>();
        for (var i = 0; i < requests.Count; i++)
        {
            blocks[(requests[i].Side, requests[i].Item)] = resolved[i].Block;
        }

        var notes = new List<string>();
        if (customSpecs.Count > 0)
        {
            var built = BuildCustom(customSpecs, customAt, baseAt.Select(a => a < 0 ? null : resolvedAll[requests.Count + a].Block).ToList(), LookupEdition(new CombatantSpec()), notes, readAs);
            foreach (var ((list, item), index) in customAt)
            {
                if (index >= 0)
                {
                    blocks[(list == "party" ? 0 : 1, item)] = built[index];
                }
            }
        }

        // The fight's rules as the Domain will settle them: the call's edition, the encounter's, the first party entry's,
        // else (a party led by a monster) that monster's stat block's, else 2024.
        var fightRules = fightEdition ?? partyEdition ??
                         (partyEntries.Length > 0 && blocks.TryGetValue((0, 0), out var leader) && simulation is null ? leader.Edition : DslValues.Editions.Default);
        var byRef = new List<(string Where, string Edition, string Line)>();
        for (var i = 0; i < requests.Count; i++)
        {
            var (side, item, request) = requests[i];
            var entry = sides[side].Entries[item];
            var where = Where(sides[side].List, item, entry, withName: false);
            var count = counted.TryGetValue((sides[side].List, item), out var c) ? c : ((string Typed, int Count, bool OneAssumed)?)null;
            var line = MonsterReadAs(where, entry, request, resolved[i].Block, fightRules, count);
            if (line is not null && count is null && request.RefOrName.Contains('/', StringComparison.Ordinal))
            {
                byRef.Add(($"{where} {resolved[i].Block.Name}", resolved[i].Block.Edition, line));
            }
            else if (line is not null)
            {
                readAs.Add(line);
            }

            // The lookup's own note on another edition's stat block says what the Read as line now says.
            notes.AddRange(line is null ? resolved[i].Notes : resolved[i].Notes.Where(n => !SaysOtherEdition(n, resolved[i].Block)));
        }

        // Many refs from the other edition (a fight of mixed SRD monsters) make one line, not a line each: these lines are never
        // capped, and twenty of them pushed the result past its ceiling. The line still names each monster with its item
        // ("enemies items 1 Ogre, 3 Goblin and 4 Orc"), as the orchestrator asked when it accepted the shared line (F-S6).
        if (byRef.Count <= 2)
        {
            readAs.AddRange(byRef.Select(r => r.Line));
        }
        else
        {
            readAs.AddRange(byRef.GroupBy(r => r.Edition).Select(g =>
                $"{SimulationInput.ReadAsPrefix}{g.Count().ToString(CultureInfo.InvariantCulture)} monsters given by {g.Key} ref ({Items(g.Select(r => r.Where))}) → " +
                $"their {g.Key} stat blocks, as the refs say, in this {fightRules} fight."));
        }

        if (call.Precision is { } precision && call.Iterations is { } iterations)
        {
            readAs.Add(FormattableString.Invariant(
                $"{SimulationInput.ReadAsPrefix}precision {precision.ToString("0.#####", CultureInfo.InvariantCulture)} replaced iterations {iterations:N0}."));
        }

        // The encounter's own entries first, then the call's (appended, §6.11); a side left with nobody is refused with the
        // encounter's notes (who was left out and why) only now, so "this prepared fight against X" works.
        IReadOnlyList<SimulationCombatant> party = [.. simulation?.Party ?? [], .. Combatants(partyEntries, 0, blocks)];
        IReadOnlyList<SimulationCombatant> enemies = [.. simulation?.Enemies ?? [], .. Combatants(enemyEntries, 1, blocks)];
        if (simulation is not null)
        {
            CallsNameTheCampaign(chosen!, () => TrackerSimulation.RequireBothSides(party, enemies, simulation.Notes, resume));
            RefuseTooManyForTheEncounterForm(simulation, party, enemies, resume);
        }

        var spec = new SimulationSpec
        {
            Party = party,
            Enemies = enemies,
            Iterations = call.Iterations ?? SimulationLimits.DefaultIterations,
            RoundCap = call.RoundCap ?? SimulationLimits.DefaultRoundCap,
            Edition = edition ?? simulation?.Edition,
            Surprise = call.Surprise,
            EnemyHp = call.EnemyHp,
            Precision = call.Precision,
            Replay = call.Replay,
            Policies = call.Policies,
            Compare = Compare(call.Compare),
            Rulings = call.Rulings,
            MagicWeapons = call.MagicWeapons,
            Antimagic = Antimagic(call.Antimagic),
            Lair = simulation?.Lair ?? false,
            // Every run the tool makes says how much its result rests on how the enemies pick targets (Stage 2 item 2.8).
            Sensitivity = true,
            Resume = simulation?.Resume,
        };

        // Bad input and an oversized run are refused now, not after waiting for another call's fights.
        var prepared = Simulator.Prepare(spec);
        var seedGiven = call.Seed is not null;
        var masterSeed = call.Seed ?? RandomSeed();
        await WaitForTheFightThreadsAsync(progress, sinceCall, cancellationToken);
        SimulationReport report;
        try
        {
            report = await Task.Run(() => Simulator.Run(prepared, masterSeed, cancellationToken, progress, FightThreads), cancellationToken);
        }
        finally
        {
            FightGate.Release();
        }

        // The sheets' own assumption lines (D7: which members used an archetype, how a multiclass was read) go first, in entry
        // order, whichever form named the character: the encounter's (the loader's) then the call's.
        IReadOnlyList<string> assumptions = [.. simulation?.Assumptions ?? [], .. sheetAssumptions];
        if (assumptions.Count > 0)
        {
            report = report with { Assumptions = [.. assumptions, .. report.Assumptions] };
        }

        if (readAs.Count > 0)
        {
            report = report with { InputNotes = [.. readAs, .. report.InputNotes] };
        }

        if (simulation is not null)
        {
            report = TrackerSimulation.LeadCaveats(report, simulation.Caveats);
        }

        var resolutionNotes = campaign.WithNote(notes.Distinct(StringComparer.Ordinal).ToList());
        if (simulation is null)
        {
            return SimulationMarkdown.Format(report, seedGiven, resolutionNotes);
        }

        return SimulationMarkdown.FormatEncounter(report, seedGiven, resolutionNotes, simulation, chosen!.Row.Slug, resume);
    }

    /// <summary>
    /// The 40-creature cap (<see cref="SimulationLimits.MaxCombatants"/>) of an encounter form, refused with that form's fix
    /// (fix F1, review C09). The Domain's own refusal ends "Lower some counts", the explicit call's fix: in the encounter
    /// form the fight's combatants are the input (no count to lower), and under <c>from_state</c> nothing can be appended
    /// or left out. The fix there is an explicit call with fewer entries (or, appending, fewer appended). Counted exactly as
    /// the Domain counts (each entry's count, 1 to 20), so a run this lets through is never refused for its size after.
    /// </summary>
    private static void RefuseTooManyForTheEncounterForm(
        EncounterSimulation simulation, IReadOnlyList<SimulationCombatant> party, IReadOnlyList<SimulationCombatant> enemies, bool resume)
    {
        static int Count(IEnumerable<SimulationCombatant?> entries) => entries.Sum(c => Math.Clamp(c?.Spec?.Count ?? 1, 1, SimulationLimits.MaxCount));
        static string N(int value) => value.ToString(CultureInfo.InvariantCulture);

        var total = Count(party) + Count(enemies);
        if (total <= SimulationLimits.MaxCombatants)
        {
            return;
        }

        var name = EncounterResolver.Json(simulation.EncounterName);
        var max = N(SimulationLimits.MaxCombatants);
        if (resume)
        {
            throw DslProblems.Exception(
                [
                    $"the live fight {name} has {N(total)} creatures to resume; at most {max} are simulated, and from_state resumes every one of them. " +
                    "Simulate part of it with an explicit call instead: party and enemies with no encounter or from_state (a fresh fight: a character " +
                    "entry starts at its sheet's maximum HP).",
                ],
                "simulation");
        }

        var fromEncounter = Count(simulation.Party) + Count(simulation.Enemies);
        var appended = total - fromEncounter;
        throw DslProblems.Exception(
            [
                $"the fight {name} has {N(total)} combatants to simulate (counting copies" +
                (appended > 0 ? $": {N(fromEncounter)} from the encounter, {N(appended)} appended" : string.Empty) +
                $"); at most {max} are simulated, and the encounter form simulates every one of the encounter's. " +
                (appended > 0 ? "Append fewer, or simulate" : "Simulate") +
                " part of it with an explicit call instead: party and enemies with no encounter (a character entry plays its sheet).",
            ],
            "simulation");
    }

    /// <summary>
    /// Runs the encounter's own refusals (the loader's, <see cref="TrackerSimulation.RequireBothSides"/>'s) with every call
    /// they print naming the campaign last (<see cref="CombatMarkdown.CampaignLastIn"/>): "give hp with combat set (combat
    /// {…})" is the tracker's, which never knows the slug, and a call sent while another campaign is current must still
    /// reach this encounter.
    /// </summary>
    private static T CallsNameTheCampaign<T>(ResolvedCampaignDefaults chosen, Func<T> read)
    {
        try
        {
            return read();
        }
        catch (DndInputException ex) when (CombatMarkdown.CampaignLastIn(ex.Message, chosen.Row.Slug) is var message && message != ex.Message)
        {
            throw new DndInputException(message, ex);
        }
    }

    private static void CallsNameTheCampaign(ResolvedCampaignDefaults chosen, Action check) =>
        CallsNameTheCampaign(chosen, () =>
        {
            check();
            return true;
        });

    /// <summary>
    /// The sides the call gives (contract §6.11): <c>party</c> and <c>enemies</c>, or an <c>encounter</c> (to which they are
    /// appended), never neither; with <c>from_state</c> the fight is resumed exactly as it stands, so nothing is appended and
    /// nobody is surprised.
    /// </summary>
    private static void CheckSides(SimulateCall call, string? fight, bool resume)
    {
        var enemiesGiven = call.Enemies is not null and not JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined };
        if (fight is null && (call.Party is null || !enemiesGiven))
        {
            throw new DndInputException(
                $"give party and enemies, or encounter (a stored fight: \"current\", \"last\" or its name); {(call.Party is null && !enemiesGiven ? "neither was given" : call.Party is null ? "party is missing" : "enemies is missing")}. " +
                $"Example: {Example}");
        }

        if (resume && (call.Party is not null || enemiesGiven))
        {
            throw new DndInputException(
                "from_state resumes the fight exactly as it stands, so party and enemies cannot be added to it: leave them out, or simulate the encounter " +
                "without from_state (a fresh fight) to add them.");
        }

        if (resume && call.Surprise is not null)
        {
            throw new DndInputException("from_state resumes a fight already under way, so nobody is surprised: leave surprise out.");
        }
    }

    private static bool HasCharacters(CombatantSpec?[] entries) => entries.Any(e => e?.Character is not null);

    /// <summary>
    /// The edition a sheet that names none is simulated in (D7: the campaign's ruleset); in a mixed campaign, which has
    /// none, the call's fight edition, else 2024.
    /// </summary>
    private static string SheetFallbackEdition(ResolvedCampaignDefaults chosen, string? fightEdition) =>
        chosen.Edition ?? fightEdition ?? DslValues.Editions.Default;

    /// <summary>
    /// Each <c>character</c> entry as its sheet's entry (contract D7, P's <see cref="SheetSimulation.Entry"/>): its
    /// sim_profile as a build, else its main class's archetype at its level, with the sheet's HP, AC, saves and initiative;
    /// <c>character</c> cleared and <c>name</c> filled (the entity's name unless the call gave one), so the Domain never
    /// sees a campaign reference. The fields a call gives beside it (level, hp, ac, save_proficiencies, saves,
    /// initiative_bonus, position, death_saves) replace the sheet's: the call's word wins, as everywhere else, and the
    /// entry's assumption line names each one as the call gave it, never the sheet's value it replaced (P lays them over,
    /// so the line and the entry cannot disagree). Each problem goes to <paramref name="problems"/>, naming the item: a
    /// character beside another source, more than one copy, an edition (the sheet decides), no such character, no sheet,
    /// and every sheet D7 refuses (with its fix).
    /// </summary>
    private CombatantSpec[] Expand(
        ResolvedCampaignDefaults chosen, CombatantSpec[] entries, string list, string fallbackEdition, List<string> assumptions, List<string> problems)
    {
        if (!HasCharacters(entries))
        {
            return entries;
        }

        var expanded = entries.ToArray();
        var reader = new SheetReader(_campaigns.Database);
        for (var item = 0; item < entries.Length; item++)
        {
            if (entries[item] is not { Character: { } character } entry)
            {
                continue;
            }

            var position = (item + 1).ToString(CultureInfo.InvariantCulture);
            if (string.IsNullOrWhiteSpace(character))
            {
                problems.Add($"{list} item {position}: character is empty; give a campaign character's handle, e.g. \"character:torch\".");
                continue;
            }

            var where = $"{list} item {position} ({Echo(character.Trim())})";
            var before = problems.Count;
            if (entry.Monster is not null || entry.Build is not null || entry.Archetype is not null)
            {
                problems.Add($"{where}: give only one of monster, build, archetype and character.");
            }

            if (entry.Count is { } count && count != 1)
            {
                problems.Add($"{where}: a character is one creature; leave count out.");
            }

            if (entry.Edition is not null)
            {
                problems.Add($"{where}: a character fights under its sheet's ruleset; leave edition out (edition at the top level is the fight's).");
            }

            if (problems.Count > before)
            {
                continue;
            }

            CharacterSheetRead read;
            try
            {
                read = CampaignArgumentDefaults.Mapped(_campaigns,
                    () => reader.Get(chosen.Row, character.Trim(), Perspective.Author, ArchetypeInstead).Characters.Single(),
                    "the character's sheet was not read");
            }
            catch (DndInputException ex)
            {
                problems.Add($"{where}: {ex.Message}");
                continue;
            }

            if (read.Author?.Sheet is not { } sheet)
            {
                problems.Add($"{where}: {read.Name} has no sheet to simulate yet; make one with {SheetMarkdown.UpdateCall(chosen.Row.Slug, read.Ref)}, " +
                    $"give an archetype entry in its place, e.g. {{\"archetype\": \"fighter\", \"level\": 5}}, or leave {read.Name} out.");
                continue;
            }

            var name = string.IsNullOrWhiteSpace(entry.Name) ? read.Name : entry.Name.Trim();
            try
            {
                var simulated = SheetSimulation.Entry(sheet, name, fallbackEdition, entry);

                // The Domain sees the sheet's maximum as the entry's hp and would call it "its hp", a field this call never
                // gave (review pins.8), so the host names the sheet.
                if (entry is { Hp: null, CurrentHp: { } current } && simulated.Entry.Hp is { } max && current > max)
                {
                    problems.Add($"{where}: current_hp is {Number(current)}, above its hit point maximum, {Number(max)} ({read.Name}'s sheet's max_hp); " +
                                 $"give current_hp {Number(max)} or less, or set hp to give it a higher maximum.");
                    continue;
                }

                assumptions.AddRange(simulated.Assumptions);
                expanded[item] = simulated.Entry with { Character = null, Features = entry.Features };
            }
            catch (DndInputException ex)
            {
                problems.Add($"{where}: {ex.Message}");
            }
        }

        return expanded;
    }

    /// <summary>
    /// Enters <see cref="FightGate"/>, reporting every second it waits: the seconds since the call began, which stay above
    /// the rules index wait's (its own seconds, counted from later) and below the fights' counts in all but the shortest
    /// runs (a value not above the last is dropped, <see cref="ProgressPump"/>).
    /// </summary>
    /// <exception cref="OperationCanceledException">The call was cancelled while it waited; the gate is not held.</exception>
    private static async Task WaitForTheFightThreadsAsync(ProgressPump? progress, System.Diagnostics.Stopwatch sinceCall, CancellationToken cancellationToken)
    {
        if (await FightGate.WaitAsync(TimeSpan.Zero, cancellationToken))
        {
            return;
        }

        var waited = System.Diagnostics.Stopwatch.StartNew();
        do
        {
            progress?.Report(new ProgressNotificationValue
            {
                Progress = (float)sinceCall.Elapsed.TotalSeconds,
                Message = string.Create(CultureInfo.InvariantCulture,
                    $"Waiting for another simulation to finish ({waited.Elapsed.TotalSeconds:0} s); this one's fights start when it does."),
            });
        }
        while (!await FightGate.WaitAsync(GateReportInterval, cancellationToken));
    }

    private static int ReservePoolThreads()
    {
        ThreadPool.GetMinThreads(out var workers, out var io);
        ThreadPool.SetMinThreads(Math.Max(workers, Environment.ProcessorCount + 4), io);
        return Math.Max(1, Environment.ProcessorCount - 1);
    }

    /// <summary>
    /// A seed from the OS's cryptographic generator, below 2^53: the one source of randomness a seedless call has. Below 2^53
    /// because the result tells the model to pass it back as a JSON number, and a JavaScript-based client reads numbers as
    /// doubles: a drawn 64-bit seed came back rounded (13275752732527329221 as 13275752732527330000) and the "(given)" rerun
    /// was another set of fights (fix F1, review U10). 53 bits are plenty of seeds; a given seed may still be any 64-bit one.
    /// </summary>
    internal static ulong RandomSeed() => BinaryPrimitives.ReadUInt64LittleEndian(RandomNumberGenerator.GetBytes(sizeof(ulong))) & MaxDrawnSeed;

    /// <summary>The largest seed <see cref="RandomSeed"/> draws: 2^53 − 1, the largest integer a double holds exactly.</summary>
    internal const ulong MaxDrawnSeed = (1UL << 53) - 1;

    /// <summary>
    /// <c>enemies</c> as entries. It is published untyped (<see cref="SameShapeAsAttribute"/>) and binds as a
    /// <see cref="JsonElement"/>; the argument guard has already checked it item by item against <c>party</c>'s schema and
    /// test-bound it as <c>CombatantSpec[]</c>, so this reads it with the options the SDK would have bound it with.
    /// </summary>
    private static CombatantSpec[] Enemies(object? enemies)
    {
        if (enemies is null || enemies is JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            return [];
        }

        if (enemies is not JsonElement { ValueKind: JsonValueKind.Array } element)
        {
            throw new DndInputException($"enemies must be a list of entries like party's, e.g. [{EntryExample}].");
        }

        try
        {
            return element.Deserialize<CombatantSpec[]>(McpJson.Options) ?? [];
        }
        catch (JsonException ex)
        {
            // Unreachable while the guard test-binds the same type first; kept so a gap there names the field, not the SDK's
            // generic error.
            throw new DndInputException($"enemies could not be read as entries at '{ex.Path}'; each takes the same fields as a party entry.", ex);
        }
    }

    /// <summary>
    /// <c>compare</c> as a <see cref="CompareSpec"/>. Published untyped (<see cref="CheckedAsAttribute"/>: its feature's
    /// schema alone is 12 KB) and checked by the argument guard against <see cref="CompareSpec"/>'s schema, then read here
    /// with the options the SDK would have bound it with.
    /// </summary>
    private static CompareSpec? Compare(object? compare)
    {
        if (compare is null || compare is JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            return null;
        }

        if (compare is not JsonElement { ValueKind: JsonValueKind.Object } element)
        {
            throw new DndInputException("compare must be an object: {\"member\": 1, \"feature\": {\"name\": …, \"modifiers\": […]}}.");
        }

        try
        {
            return element.Deserialize<CompareSpec>(McpJson.Options);
        }
        catch (JsonException ex)
        {
            throw new DndInputException($"compare could not be read at '{ex.Path}'; it takes member and feature.", ex);
        }
    }

    /// <summary>
    /// <c>antimagic</c> as an <see cref="AntimagicSpec"/> (lane ANTI). Published untyped, like <c>compare</c>, and checked by
    /// the argument guard against <see cref="AntimagicSpec"/>'s schema, then read here with the options the SDK would have
    /// bound it with; the Domain checks the values (<c>AntimagicPreparation</c>).
    /// </summary>
    private static AntimagicSpec? Antimagic(object? antimagic)
    {
        if (antimagic is null || antimagic is JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            return null;
        }

        if (antimagic is not JsonElement { ValueKind: JsonValueKind.Object } element)
        {
            throw new DndInputException("antimagic must be an object: {\"fields\": [{\"kind\": \"check\", \"dc\": 15, \"covers\": \"all\"}], \"creatures\": […]}.");
        }

        try
        {
            return element.Deserialize<AntimagicSpec>(McpJson.Options);
        }
        catch (JsonException ex)
        {
            throw new DndInputException($"antimagic could not be read at '{ex.Path}'; it takes fields and creatures.", ex);
        }
    }

    private static IReadOnlyList<SimulationCombatant> Combatants(CombatantSpec[] entries, int side, IReadOnlyDictionary<(int Side, int Item), StatBlock> blocks) =>
        entries.Select((entry, item) => new SimulationCombatant(entry, blocks.GetValueOrDefault((side, item)), Features: Features(entry.Features, side, item))).ToList();

    /// <summary>
    /// An entry's <c>features</c> as <see cref="FeatureSpec"/>s (Stage 3, 3.3), read with the options the SDK would have bound
    /// them with: a list, or one object as a one-item list. Published untyped and checked by the argument guard against
    /// <see cref="FeatureSpec"/>'s schema (<see cref="CheckedFieldAttribute"/>), so a failure here is a gap in the guard.
    /// </summary>
    private static IReadOnlyList<FeatureSpec>? Features(object? features, int side, int item)
    {
        if (features is null || features is JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            return null;
        }

        var where = $"{(side == 0 ? "party" : "enemies")} item {(item + 1).ToString(CultureInfo.InvariantCulture)}";
        try
        {
            return features switch
            {
                JsonElement { ValueKind: JsonValueKind.Array } list => list.Deserialize<FeatureSpec[]>(McpJson.Options),
                JsonElement { ValueKind: JsonValueKind.Object } one => [one.Deserialize<FeatureSpec>(McpJson.Options)!],
                _ => throw new DndInputException($"{where}: features must be a list of features, each as balance_compare's feature: [{{\"name\": \"Great Weapon Master\", \"modifiers\": [...]}}]."),
            };
        }
        catch (JsonException ex)
        {
            throw new DndInputException($"{where}: features could not be read at '{ex.Path}'; each feature takes name, attacks, modifiers, abilities and fighting_style.", ex);
        }
    }

    /// <summary>A canonical edition ("2014"/"2024") or null when absent or not an edition (the Domain names a bad one).</summary>
    private static string? Edition(string? text) =>
        text is not null && DslValues.Editions.Set.TryMatch(text, out var canonical) ? canonical : null;

    /// <summary>
    /// The call's or an entry's edition as the Domain will read it: in extra quotes (<c>""2014""</c>) it is unwrapped there
    /// with a <c>Read as:</c> line, so the host unwraps it too before it settles the fight's rules and looks monsters up. Read
    /// raw, a quoted 2014 gave 2014 rules with 2024 stat blocks and no sign of it. A build's edition is not unwrapped by
    /// the Domain (it refuses it), so it keeps <see cref="Edition"/>.
    /// </summary>
    private static string? CallEdition(string? text) => Edition(text) ?? Edition(SimulationInput.Unquote(text));

    /// <summary>
    /// The first party entry's rules: its build's edition, else its own edition; null when it names neither (the caller then
    /// falls back to the campaign's ruleset, else 2024).
    /// </summary>
    private static string? PartyEdition(CombatantSpec[] party) =>
        party.FirstOrDefault() is { } first ? Edition(first.Build?.Edition) ?? CallEdition(first.Edition) : null;

    /// <summary>
    /// balance_simulate's words around the shared monster lookup: items as the Domain counts them ("enemies item 1
    /// (Orge)"), the stat block serves "this 2024 fight", and a creature the SRD lacks is a <c>custom_monsters</c> block: a
    /// complete one that runs as given (contract Stage 1, 1.8; Stage 3, B5), sized from the entry's own level (as a CR), hp
    /// and ac (<see cref="SimulationInput.NotFoundCustomBlock"/>). The old template's <c>"attacks": [...]</c> could not run,
    /// and models that had to write the attacks themselves bracketed the fight or gave up on it. A block whose name is near
    /// the entry's is named last.
    /// </summary>
    private static MonsterLookupWording Wording(string where, CombatantSpec entry, string edition, IReadOnlyList<CustomStatBlockSpec> customs) => new(
        where,
        "fight",
        rules => $"in this {rules} fight",
        "Give a monster's ref (e.g. \"2024/monster/ogre\") or its name; a creature the SRD lacks goes in custom_monsters.",
        "For a creature not in the SRD, give its stat block in custom_monsters and name it in monster.",
        (_, close) =>
        {
            // A count written into the name ("4 wolves" whose plain name is no SRD monster either) stays out of the creature's
            // name: the model is told how to give it for an SRD monster, so it never simulates one invented "4 wolves". The
            // example is built on the first close SRD name's ref, never on the text that just failed: {"monster": "liches",
            // "count": 2} was refused in turn (review F-S1).
            var name = entry.Monster ?? "Creature";
            var inName = entry.Count is null ? SimulationInput.CountInName(name) : null;
            var counted = inName is not { } c ? string.Empty
                : close.Count > 0
                    ? $"The name carries a count: for {Number(c.Count)} of an SRD monster, give its ref alone with count, e.g. " +
                      $"{{\"monster\": \"{close[0]}\", \"count\": {Number(c.Count)}}}. "
                    : $"The name carries a count: for {Number(c.Count)} of an SRD monster, give its name or ref alone with \"count\": {Number(c.Count)}. ";

            // A block of custom_monsters whose name is near the entry's (a typo): the likelier fix, said last.
            var plain = inName?.Name ?? name;
            var near = customs.Select(b => b.Name).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n!.Trim()).ToList() is { Count: > 0 } names
                ? SimulationInput.Nearest(names, SimulationInput.Key(plain))
                : null;

            // A close SRD name is most likely the creature meant: a CR 5 template beside it ran an invented "liches" for the
            // CR 21 Lich (review F-S1), so it is offered only when the SRD has nothing close.
            if (close.Count > 0)
            {
                return counted + "If none of the close names is the creature (the SRD has only some of the Monster Manual), give its stat block in custom_monsters and name it in monster.";
            }

            // The same for a block of this call whose name is near: a template beside it would run an invented creature
            // next to the block (review BB1), so the entry to write is named instead.
            if (near is not null)
            {
                return counted + $"Did you mean the custom_monsters block \"{Echo(near)}\"? Name it exactly, e.g. {{\"monster\": \"{SrdMonsterLookup.JsonText(near)}\"}}.";
            }

            var (json, cr) = SimulationInput.NotFoundCustomBlock(plain, edition, entry.Level, entry.Hp, entry.Ac);
            var own = (entry.Hp, entry.Ac) switch
            {
                (null, null) => string.Empty,
                (_, null) => " with this entry's own hp",
                (null, _) => " with this entry's own ac",
                _ => " with this entry's own hp and ac",
            };
            return counted + "For a creature the SRD does not have (it has only some of the Monster Manual), give its stat block in custom_monsters and keep this entry's monster name. " +
                   $"This block runs as given, sized as a typical CR {Number(cr)} monster{own}" +
                   $"; change ac, hp, to_hit and damage to the creature's own and add its other actions: \"custom_monsters\": [{json}]";
        });

    private const string CustomBasedOnAdvice = "Or leave based_on out and give the block's own hp, ac and actions.";

    /// <summary>"custom_monsters item 2 (Ash Revenant)": a block as the guard and the converter count it.</summary>
    private static string CustomWhere(int index, CustomStatBlockSpec spec) =>
        $"custom_monsters item {(index + 1).ToString(CultureInfo.InvariantCulture)}" +
        (string.IsNullOrWhiteSpace(spec.Name) ? string.Empty : $" ({Echo(spec.Name.Trim())})");

    // The slug a block's name has in its ref, custom/{hash}/{slug}.
    private static string CustomSlug(string name)
    {
        var slug = System.Text.RegularExpressions.Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9]+", "-", System.Text.RegularExpressions.RegexOptions.CultureInvariant).Trim('-');
        return slug.Length == 0 ? "block" : slug;
    }

    private static bool SameBlockName(string? blockName, string typed) =>
        !string.IsNullOrWhiteSpace(blockName) && string.Equals(blockName.Trim(), typed.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// <c>custom_monsters</c> as stat block specs (3.1, B1). Published untyped and checked by the argument guard against
    /// <see cref="CustomStatBlockSpec"/>'s schema, then read here with the options the SDK would have bound it with; the
    /// converter checks the values (<see cref="CustomStatBlocks.Build"/>).
    /// </summary>
    private static IReadOnlyList<CustomStatBlockSpec> CustomMonsters(object? customMonsters)
    {
        if (customMonsters is null || customMonsters is JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            return [];
        }

        const string Shape = "custom_monsters must be a list of stat blocks, e.g. [{\"name\": \"Ash Revenant\", \"ac\": 16, \"hp\": 150, " +
                             "\"actions\": [{\"name\": \"Claw\", \"to_hit\": 8, \"damage\": \"2d8+5\", \"damage_type\": \"slashing\"}]}].";
        if (customMonsters is not JsonElement { ValueKind: JsonValueKind.Array } element)
        {
            throw new DndInputException(Shape);
        }

        try
        {
            var specs = element.Deserialize<CustomStatBlockSpec?[]>(McpJson.Options) ?? [];
            return specs.Any(spec => spec is null) ? throw new DndInputException(Shape) : [.. specs.OfType<CustomStatBlockSpec>()];
        }
        catch (JsonException ex)
        {
            throw new DndInputException($"custom_monsters could not be read at '{ex.Path}'; each stat block takes the fields the description lists. {Shape}", ex);
        }
    }

    /// <summary>
    /// The monster entries that name a custom block (3.1, B3), read as that block: by name (trimmed, case ignored), by a count
    /// in the name ("3 Skirmishers", "Skirmisher x3") with the Read as line the SRD path prints, or by a
    /// <c>custom/{h}/{slug}</c> ref copied from an earlier result. Matched entries skip SRD resolution
    /// (<paramref name="customAt"/>: the block's index, -1 for a ref with no block, which is refused).
    /// </summary>
    private static CombatantSpec[] MatchCustom(
        CombatantSpec[] entries, string list, IReadOnlyList<CustomStatBlockSpec> specs,
        Dictionary<(string List, int Item), int> customAt, List<string> readAs, List<string> problems)
    {
        int Find(string name) => specs.Select((spec, i) => (spec, i)).Where(p => SameBlockName(p.spec.Name, name)).Select(p => p.i).DefaultIfEmpty(-1).First();
        var result = entries;
        for (var item = 0; item < entries.Length; item++)
        {
            if (entries[item] is not { Monster: { } monster, Build: null, Archetype: null, Character: null } entry)
            {
                continue;
            }

            var text = monster.Trim();
            var where = Where(list, item, entry, withName: false);
            int index;
            var name = text;
            int? count = null;
            var oneAssumed = false;
            var countFromName = false;
            if (CustomStatBlocks.IsCustomRef(text))
            {
                var slug = text[(text.LastIndexOf('/') + 1)..];
                index = specs.Select((spec, i) => (spec, i)).Where(p => !string.IsNullOrWhiteSpace(p.spec.Name) && CustomSlug(p.spec.Name) == slug)
                    .Select(p => p.i).DefaultIfEmpty(-1).First();
                if (index < 0)
                {
                    customAt[(list, item)] = -1;
                    problems.Add($"{where} monster \"{Echo(text)}\" names a custom block from an earlier call; give its stat block again in custom_monsters and name it here.");
                    continue;
                }

                readAs.Add($"{SimulationInput.ReadAsPrefix}{where} monster \"{Echo(text)}\" is the custom_monsters block \"{Echo(specs[index].Name!.Trim())}\".");
            }
            else if ((index = Find(text)) >= 0)
            {
                // The plain name: nothing to say.
            }
            else if (SimulationInput.CountInName(text) is { } inName &&
                     SimulationInput.NameForms(inName.Name).Prepend(inName.Name).Select(Find).FirstOrDefault(i => i >= 0, -1) is var found and >= 0)
            {
                index = found;
                count = inName.Count;
                countFromName = true;
            }
            else if (SimulationInput.NameForms(text).Select(Find).FirstOrDefault(i => i >= 0, -1) is var plural and >= 0)
            {
                (index, count, oneAssumed) = (plural, entry.Count ?? 1, entry.Count is null);
            }
            else
            {
                continue;
            }

            var blockName = specs[index].Name!.Trim();
            if (count is { } n)
            {
                if (CountRefusal(Where(list, item, entry), text, blockName, n, entry.Count, countFromName) is { } refusal)
                {
                    customAt[(list, item)] = -1;
                    problems.Add(refusal);
                    continue;
                }

                readAs.Add(
                    $"{SimulationInput.ReadAsPrefix}{where} monster \"{Echo(text)}\" → monster \"{Echo(blockName)}\", count {Number(n)}" +
                    $"{(oneAssumed ? $" ({SrdMonsterLookup.PluralReadAsOne})" : string.Empty)}.");
            }

            result = result == entries ? entries.ToArray() : result;
            result[item] = entry with { Monster = blockName, Count = count ?? entry.Count };
            customAt[(list, item)] = index;
        }

        return result;
    }

    /// <summary>
    /// The refusal for a count read out of a monster's name that the entry contradicts, or that is over the limit (null for
    /// neither): the same for an SRD monster and a custom block.
    /// </summary>
    private static string? CountRefusal(string where, string monster, string name, int count, int? given, bool fromName)
    {
        if (!fromName)
        {
            return null;
        }

        if (given is { } g && g != count)
        {
            return $"{where}: monster \"{Echo(monster.Trim())}\" carries a count of {count.ToString(CultureInfo.InvariantCulture)}, but count is " +
                   $"{g.ToString(CultureInfo.InvariantCulture)}; give the name alone and the count you mean, e.g. " +
                   $"{{\"monster\": \"{EncounterResolver.Json(name)[1..^1]}\", \"count\": {count.ToString(CultureInfo.InvariantCulture)}}}.";
        }

        // The simulator's range is 1 to 20; its own refusal ("count is 30") would name a field the model never sent.
        return count > SimulationLimits.MaxCount
            ? $"{where}: monster \"{Echo(monster.Trim())}\" carries a count of {count.ToString(CultureInfo.InvariantCulture)} in its name; count is " +
              $"1 to {SimulationLimits.MaxCount.ToString(CultureInfo.InvariantCulture)}, so split it into entries of {SimulationLimits.MaxCount.ToString(CultureInfo.InvariantCulture)} or fewer, e.g. " +
              $"{{\"monster\": \"{EncounterResolver.Json(name)[1..^1]}\", \"count\": {SimulationLimits.MaxCount.ToString(CultureInfo.InvariantCulture)}}}."
            : null;
    }

    /// <summary>
    /// The custom blocks as stat blocks (3.1, B2): the converter's problems and the blocks no entry names are refused
    /// together; its notes (the CR, the abilities) join the result's.
    /// </summary>
    private static IReadOnlyList<StatBlock> BuildCustom(
        IReadOnlyList<CustomStatBlockSpec> specs, IReadOnlyDictionary<(string List, int Item), int> customAt,
        IReadOnlyList<StatBlock?> bases, string fightEdition, List<string> notes, List<string> readAs)
    {
        var problems = new List<string>();
        var used = customAt.Values.ToHashSet();
        for (var i = 0; i < specs.Count; i++)
        {
            // A name an earlier block has is the converter's refusal ("both named"), not an unused block.
            var repeated = specs.Take(i).Any(e => SameBlockName(e.Name, specs[i].Name ?? string.Empty));
            if (!string.IsNullOrWhiteSpace(specs[i].Name) && !used.Contains(i) && !repeated)
            {
                problems.Add(
                    $"{CustomWhere(i, specs[i])} is not used: name it in an entry, e.g. {{\"monster\": \"{SrdMonsterLookup.JsonText(specs[i].Name!.Trim())}\"}}" +
                    (string.IsNullOrWhiteSpace(specs[i].BasedOn) && specs[i].Actions is not { Length: > 0 } ? "; " + CustomStatBlocks.ObjectClause("block") + "." : "."));
            }
        }

        var buildNotes = new List<string>();
        var buildReadAs = new List<string>();
        var built = CustomStatBlocks.Build(specs, bases, fightEdition, problems, buildNotes, buildReadAs);
        try
        {
            DslProblems.ThrowIfAny(problems, "simulation");
        }
        catch (DndInputException ex) when (buildReadAs.Count > 0)
        {
            // A repair made on the way to a refusal is still said (FX11): the problem may name the value it made.
            throw new DndInputException(ex.Message + "\n\n" + string.Join("\n", buildReadAs), ex);
        }

        notes.AddRange(buildNotes);
        readAs.AddRange(buildReadAs);
        return built;
    }

    /// <summary>
    /// A count written into a monster's name, "Ogre x3" or "3 ogres" (B·G1, G2), read as the plain name and that count
    /// when the full name is no monster and the plain one is, and <c>count</c> is absent or the same: the model plainly
    /// meant three ogres, and a refusal listing "Ogre" and "Ogre Zombie" never said to use count. A different
    /// <c>count</c> is refused naming both, since either could be the one meant. A name that resolves neither way is left
    /// for the lookup's own refusal, which quotes what the model sent. A plural with no number in it ("ogres", "liches",
    /// "Pegasi") is read as its singular the same way, keeping a <c>count</c> field, else as one, which its line says
    /// (review P5.1).
    /// </summary>
    private async Task<CombatantSpec[]> CountsInNamesAsync(
        CombatantSpec[] entries, string list, Func<CombatantSpec, string> lookupEdition, Dictionary<(string List, int Item), (string Typed, int Count, bool OneAssumed)> counted,
        IReadOnlyDictionary<(string List, int Item), int> customAt, List<string> problems, ProgressPump? progress, CancellationToken cancellationToken)
    {
        var result = entries;
        for (var item = 0; item < entries.Length; item++)
        {
            if (entries[item] is not { Monster: { } monster, Build: null, Archetype: null, Character: null } entry || customAt.ContainsKey((list, item)))
            {
                continue;
            }

            var inName = SimulationInput.CountInName(monster);
            var edition = lookupEdition(entry);
            var where = Where(list, item, entry);
            string name;
            int count;
            StatBlock? block = null;
            if (inName is null)
            {
                // A plural with no number in it ({"monster": "ogres"}) is read as its singular with a line, keeping a count
                // field, else as one: the lookup read "ogres" as one Ogre with no word, and a model that sent it believed it
                // had simulated several (review P5.1); "liches" with a count was refused while "2 liches" resolved (review
                // n3). A name that is an SRD monster's as written ("Swarm of Bats") is left alone, and so is a ref.
                if (monster.Contains('/', StringComparison.Ordinal) ||
                    await _statBlocks.SingularAsync(monster.Trim(), progress, cancellationToken) is not { } singular ||
                    (block = await ResolvedAsync(singular, edition, where, progress, cancellationToken)) is null)
                {
                    continue;
                }

                (name, count) = (singular, entry.Count ?? 1);
            }
            else
            {
                (name, count) = inName.Value;
                if (await ResolvedAsync(monster.Trim(), edition, where, progress, cancellationToken) is not null)
                {
                    continue;
                }

                // The plain name, else its singular when the plural is not just an added s ("4 wolves", "2 harpies"): the
                // lookup reads "ogres" itself but not these.
                foreach (var form in SimulationInput.NameForms(name))
                {
                    if ((block = await ResolvedAsync(form, edition, where, progress, cancellationToken)) is not null)
                    {
                        name = form;
                        break;
                    }
                }

                if (block is null)
                {
                    continue;
                }
            }

            // "3 ogres" is read as the stat block's own name, "Ogre"; a name another edition uses is kept, for its own line.
            name = SameName(name, block.Name) ? block.Name : name;

            if (CountRefusal(where, monster, name, count, entry.Count, inName is not null) is { } refusal)
            {
                problems.Add(refusal);
                continue;
            }

            result = result == entries ? entries.ToArray() : result;
            result[item] = entry with { Monster = name, Count = count };
            counted[(list, item)] = (monster.Trim(), count, inName is null && entry.Count is null);
        }

        return result;
    }

    /// <summary>
    /// Each monster name in one pair of extra quotes (<c>"\"vampire-vampire\""</c>) read without them, with a <c>Read as:</c>
    /// line, as the Domain unwraps a quoted enum value (contract Stage 1, 1.5): no SRD name holds a quote, and the refusal
    /// offered a homebrew template named with the quotes (review merge.10).
    /// </summary>
    private static CombatantSpec[] Unquoted(CombatantSpec[] entries, string list, List<string> readAs)
    {
        var result = entries;
        for (var item = 0; item < entries.Length; item++)
        {
            if (entries[item] is { Monster: { } monster, Build: null, Archetype: null, Character: null } entry && SimulationInput.Unquote(monster) is { } inner)
            {
                result = result == entries ? entries.ToArray() : result;
                result[item] = entry with { Monster = inner };
                readAs.Add($"{SimulationInput.ReadAsPrefix}{Where(list, item, entry, withName: false)} monster {SimulationInput.Quoted(Echo(monster.Trim()))} had extra quotes; read it as {Echo(inner)}.");
            }
        }

        return result;
    }

    /// <summary>
    /// A line for each archetype entry the call gave an hp below the archetype's own maximum and no current_hp: hp stays the
    /// maximum (contract 1.7), but the 0.7.0 habit of lowering hp to mean "wounded" (P12) ran silently under a start line
    /// that says everyone starts at full HP, so the line says how the hp was read and what to send for a wounded member
    /// (orchestrator decision on review F-S5). Only the call's own archetype entries: a character's sheet sets its own
    /// maximum, which is no misuse.
    /// </summary>
    private static IEnumerable<string> LoweredHp(CombatantSpec[] entries, string list, Func<CombatantSpec, string> edition)
    {
        for (var item = 0; item < entries.Length; item++)
        {
            if (entries[item] is not { Archetype: { } archetype, Level: { } level, Hp: { } hp, CurrentHp: null, Character: null } entry)
            {
                continue;
            }

            int? own;
            try
            {
                own = PartyArchetypes.Expand(archetype, level, edition(entry)).Hp;
            }
            catch (DndInputException)
            {
                own = null; // The Domain refuses the archetype or level, naming it.
            }

            if (own is { } most && hp < most)
            {
                var wounded = (entry.Count ?? 1) == 1
                    ? $"send current_hp {Number(hp)} instead of hp"
                    : $"give each wounded one an entry of its own (count 1) with current_hp {Number(hp)} instead of hp";
                yield return $"{SimulationInput.ReadAsPrefix}{Where(list, item, entry)} hp {Number(hp)} → its hit point maximum (a level {Number(level)} " +
                             $"{PartyArchetypes.Canonical(archetype) ?? archetype}'s own is {Number(most)}); if {Number(hp)} is the HP it has left now, {wounded}.";
            }
        }
    }

    // The SRD monster by this ref or name in this edition (or the other, as the lookup itself falls back), or null.
    private async Task<StatBlock?> ResolvedAsync(string refOrName, string edition, string where, ProgressPump? progress, CancellationToken cancellationToken)
    {
        try
        {
            return (await _statBlocks.ResolveAsync(refOrName, edition, progress, cancellationToken, StatBlockService.Wording(where))).Block;
        }
        catch (DndInputException)
        {
            return null;
        }
    }

    /// <summary>
    /// The <c>Read as:</c> line for a monster whose stat block is not plainly the one named (contract Stage 1, 1.5; B·C11,
    /// M10, G15, G16), or null: a stat block from the other edition than the fight's rules (a ref, an entry's own edition,
    /// or a creature only that edition has), or a name another edition uses resolved to the fight's edition's creature
    /// ("Goblin Warrior" in a 2014 fight is the 2014 Goblin). Each was accepted with different stats and no sign of it.
    /// </summary>
    private static string? MonsterReadAs(
        string where, CombatantSpec entry, StatBlockRequest request, StatBlock block, string fightRules, (string Typed, int Count, bool OneAssumed)? counted)
    {
        var typed = request.RefOrName.Trim();
        var isRef = typed.Contains('/', StringComparison.Ordinal);

        // A count read out of the name shares the entry's one line with any other repair (contract §3.1), quoting what was sent.
        var sent = counted is { } c ? $"monster \"{Echo(c.Typed)}\"" : null;
        var count = counted is { } n
            ? $", count {n.Count.ToString(CultureInfo.InvariantCulture)}{(n.OneAssumed ? $" ({SrdMonsterLookup.PluralReadAsOne})" : string.Empty)}"
            : string.Empty;
        if (block.Edition != fightRules)
        {
            // The entry's edition is the reason only when it is the stat block's: an entry that gives the fight's own edition
            // for a creature only the other edition has got the other block "as the entry's edition" (review R2.2).
            var why = isRef ? "as the ref says" : CallEdition(entry.Edition) == block.Edition ? "the entry's edition" : $"the {fightRules} SRD has none";
            return $"{SimulationInput.ReadAsPrefix}{where} {sent ?? $"monster \"{Echo(typed)}\""} → the {block.Edition} {block.Name} stat block ({why}){count}{(count.Length > 0 ? "," : string.Empty)} in this {fightRules} fight.";
        }

        // The fight's own edition, but not the entry's (leftover (d)): the entry asked for the other edition, which has no such
        // creature, so the fight's block is used. Said here, so the lookup's note, worded for a fight of the entry's edition
        // ("used in this 2024 fight" in a 2014 fight), is dropped.
        if (!isRef && CallEdition(entry.Edition) is { } own && own != block.Edition)
        {
            return $"{SimulationInput.ReadAsPrefix}{where} {sent ?? $"monster \"{Echo(typed)}\""} (edition {own}) → the {block.Edition} {block.Name} stat block (the {own} SRD has none){count}, the fight's edition.";
        }

        if (!isRef && !SameName(typed, block.Name))
        {
            return $"{SimulationInput.ReadAsPrefix}{where} {sent ?? $"\"{Echo(typed)}\""} → {block.Edition} {block.Name}{count}, the fight's edition.";
        }

        return sent is null ? null : $"{SimulationInput.ReadAsPrefix}{where} {sent} → monster \"{Echo(typed)}\"{count}.";
    }

    // The same creature's name, give or take case, punctuation, a plural or the SRD's form suffix: "Vampire" for "Vampire,
    // Vampire Form" (which the lookup's own note explains) and the slug "vampire-mist" for "Vampire, Mist Form". Only that
    // suffix: any longer name starting with the typed one also hid a rename, "Goblin" read as the 2024 Goblin Warrior with
    // no line (review F-S3).
    private static bool SameName(string typed, string name)
    {
        var (a, b) = (SrdNames.Key(typed), SrdNames.Key(name));
        if (a == b || a == b + "s" || a == b + "es" || b == a + "s")
        {
            return true;
        }

        var comma = name.IndexOf(", ", StringComparison.Ordinal);
        return name.EndsWith(" Form", StringComparison.Ordinal) && comma > 0 &&
               (SrdNames.Key(name[..comma]) == a || SrdNames.Key(name[..^" Form".Length]) == a);
    }

    private static string Number(int value) => value.ToString("N0", CultureInfo.InvariantCulture);

    // "party item 3, enemies items 1, 2 and 5": items as one list, each side's numbers together.
    private static string Items(IEnumerable<string> wheres)
    {
        var sides = wheres
            .Select(w => w.Split(" item ", 2))
            .GroupBy(parts => parts[0], parts => parts[1])
            .Select(g => g.Count() == 1 ? $"{g.Key} item {g.First()}" : $"{g.Key} items {string.Join(", ", g.SkipLast(1))} and {g.Last()}");
        return string.Join("; ", sides);
    }

    // The lookup's note that another edition's stat block is used, which a Read as line replaces.
    private static bool SaysOtherEdition(string note, StatBlock block) =>
        note.Contains($"`{block.Ref}`", StringComparison.Ordinal) &&
        (note.Contains(" stat block, used as given", StringComparison.Ordinal) || note.Contains("has no counterpart", StringComparison.Ordinal));

    /// <summary>"enemies item 1 (Orge)": the item as the Domain's messages and the argument guard count it.</summary>
    private static string Where(string list, int item, CombatantSpec entry) => Where(list, item, entry, withName: true);

    private static string Where(string list, int item, CombatantSpec entry, bool withName)
    {
        var name = withName ? new[] { entry.Name, entry.Character, entry.Monster, entry.Build?.Name, entry.Archetype }.FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) : null;
        var position = (item + 1).ToString(CultureInfo.InvariantCulture);
        return name is null ? $"{list} item {position}" : $"{list} item {position} ({Echo(name.Trim())})";
    }

    // As the Domain echoes a name: control characters escaped, at most 60 characters.
    private static string Echo(string text)
    {
        var printable = string.Concat(text.Select(c => char.IsControl(c) ? $"\\u{(int)c:x4}" : c.ToString()));
        return printable.Length <= 60 ? printable : printable[..60] + "…";
    }

    /// <summary>
    /// One call's progress notifications, sent ONE AT A TIME, each awaited before the next and each above the last: the
    /// MCP spec requires progress to increase with every notification. The SDK's own <see cref="IProgress{T}"/> sends
    /// fire-and-forget, and reports made in turn still overtook each other on the wire — back to back a 3,976 arrived
    /// after the 5,000, and spaced a quarter second apart under load a 1,024 after an 8,736 — so this sends through
    /// <see cref="McpSession.NotifyProgressAsync(ProgressToken, ProgressNotificationValue, RequestOptions?, CancellationToken)"/>
    /// itself and waits for each. <see cref="Report(ProgressNotificationValue)"/> only records the value (the rules index
    /// wait's, the wait for another call's fights, then the simulator's after each chunk); <see cref="SendUntilAsync"/>
    /// sends the latest, the first at once so even a short run shows it is moving, then at most every
    /// <see cref="MinInterval"/>, so a burst of chunks costs one notification. A value not above the last one reported is
    /// dropped: the waits count seconds and the fights count fights, and a one-fight run after a two-second wait must not
    /// step back.
    /// </summary>
    internal sealed class ProgressPump : IProgress<ProgressNotificationValue>, IProgress<(int Completed, int Total)>
    {
        /// <summary>Often enough for Claude Code's idle timer and a watching user; seldom enough not to flood the client.</summary>
        public static readonly TimeSpan MinInterval = TimeSpan.FromMilliseconds(250);

        private readonly Func<ProgressNotificationValue, CancellationToken, Task> _send;
        private readonly Lock _gate = new();
        private ProgressNotificationValue? _pending;
        private float _last = float.NegativeInfinity;
        private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <param name="send">Sends one notification; the pump never starts one before the last has finished.</param>
        public ProgressPump(Func<ProgressNotificationValue, CancellationToken, Task> send)
        {
            _send = send;
        }

        /// <summary>Records <paramref name="value"/> as the next to send, unless it is not above the last reported.</summary>
        public void Report(ProgressNotificationValue value)
        {
            lock (_gate)
            {
                if (!(value.Progress > _last))
                {
                    return;
                }

                _last = value.Progress;
                _pending = value;
                _changed.TrySetResult();
            }
        }

        /// <summary>Called by the simulator after each chunk (it serialises the calls): fights completed of fights planned.</summary>
        public void Report((int Completed, int Total) value) => Report(new ProgressNotificationValue
        {
            Progress = value.Completed,
            Total = value.Total,
            Message = string.Create(CultureInfo.InvariantCulture, $"Simulated {value.Completed:N0} of {value.Total:N0} fights."),
        });

        /// <summary>
        /// Sends the latest value reported until <paramref name="stop"/> completes, waiting for each send to finish. A send
        /// cancelled, or failed because the transport is gone, ends the progress but not the call, whose own result or
        /// cancellation follows (a transport that fails a notification fails the answer too, and the SDK logs that).
        /// </summary>
        public async Task SendUntilAsync(Task stop, CancellationToken cancellationToken)
        {
            var since = System.Diagnostics.Stopwatch.StartNew();
            var first = true;
            while (!stop.IsCompleted)
            {
                Task changed;
                lock (_gate)
                {
                    changed = _changed.Task;
                }

                await Task.WhenAny(stop, changed).ConfigureAwait(false);
                var wait = MinInterval - since.Elapsed;
                if (!first && wait > TimeSpan.Zero)
                {
                    await Task.WhenAny(stop, Task.Delay(wait, CancellationToken.None)).ConfigureAwait(false);
                }

                if (stop.IsCompleted)
                {
                    return;
                }

                ProgressNotificationValue? value;
                lock (_gate)
                {
                    value = _pending;
                    _pending = null;
                    _changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                }

                if (value is null)
                {
                    continue;
                }

                try
                {
                    await _send(value, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException or InvalidOperationException)
                {
                    // Cancelled, or the transport is gone (the SDK's "not connected" is an InvalidOperationException).
                    return;
                }

                since.Restart();
                first = false;
            }
        }
    }
}
