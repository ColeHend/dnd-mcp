using System.Globalization;
using DndMcp.Domain.Encounters;
using DndMcp.Domain.Features;
using DndMcp.Domain.Simulation.Archetypes;

namespace DndMcp.Domain.Simulation;

/// <summary>
/// The trust caveats a report prints under its headline (contract Stage 1, 1.3; plan §6 1.3): where lane D measured the
/// simulator to be off, said before a model quotes a figure, instead of in a member's assumptions near the end. Each comes
/// from a fixed trigger, so the same fight always carries the same caveats, and a fight inside the range the simulator is
/// believable in (P01: four level 5 characters against two owlbears) carries none. Stage 2 recalibrates them.
///
/// <para>
/// <b>Order and cap.</b> At most <see cref="Max"/> lines. A member who cannot hurt an enemy comes first, since it changes
/// who can win at all (a level 10 fighter or rogue against an Iron Golem, until its +1 weapon at 11), then a member who deals
/// about 0 damage for another reason; then a member whose every attack is halved, or who is left with one damaging option
/// against an enemy (a wizard's fire against a red dragon); then enemies with a feature the simulator skips
/// (<see cref="SimulationGaps"/>, Stage 2 item 2.7); then many enemies per party member. Members and enemies are named, so
/// a model can say which part of the party the warning is about. "Cannot hurt" is read from the compiled creatures (every
/// attack, rider, save effect and an archetype caster's plan spells against the enemy's immunities, as the damage pipeline
/// applies them), so it needs no fight to show; "about 0 damage" from the run. Stage 2 (WIRE X4) removed the two
/// archetype caveats on casters (no spells above 3rd level, cantrips only before 5): their slot plans cast every level.
/// </para>
/// </summary>
internal static class SimulationCaveats
{
    /// <summary>The most caveat lines a report carries.</summary>
    public const int Max = 3;

    /// <summary>A party member whose mean damage a fight is below this deals "about 0 damage".</summary>
    private const double AboutZeroDamage = 0.5;

    // Names listed in one caveat before "and N more".
    private const int MaxNames = 4;

    /// <summary>Enemies per party member (copies counted on both sides) from which the many-enemies caveat is given.</summary>
    public const int ManyEnemiesPerMember = 2;

    // Monsters the major-gaps caveat names before "and N more" (Stage 2 item 2.7: at most 2, one feature each).
    private const int MaxGapMonsters = 2;

    /// <summary>
    /// The solo note (Stage 2 item 2.7, R3.2), a note and not a caveat: one monster without legendary actions against a
    /// level 3-8 party came out easier than its XP label.
    /// </summary>
    public const string SoloNote =
        "One monster against a level 3-8 party: this fight is easier than its XP label (the party's turns outnumber the monster's).";

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <param name="run">The prepared run: its templates and entries (with each archetype entry's class and level).</param>
    /// <param name="combatants">The report's per-entry lines, for the members whose damage came out about 0.</param>
    /// <param name="meanRounds">The fights' mean length: a member who never got a turn in one-round fights dealt 0 for that reason.</param>
    public static IReadOnlyList<string> For(PreparedRun run, IReadOnlyList<CombatantReport> combatants, double meanRounds)
    {
        var templates = run.Setup.Templates;
        var party = run.Entries.Where(e => e.Side == 0 && !e.Placeholder).ToList();
        var enemies = run.Entries.Where(e => e.Side != 0 && !e.Placeholder).ToList();
        var lines = new List<string>();

        // Who cannot hurt which enemy, and who can hurt one only with a single option: grouped by enemy and reason.
        var none = new List<(string Member, string Enemy, string Reason, string? Archetype, bool Build, int Level)>();
        var halved = new List<(string Member, string Enemy, string? Archetype, bool Build)>();
        var one = new List<(string Member, string Option, string Enemy, string Reason)>();
        var cannot = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in party)
        {
            var attacker = templates[member.Ids[0]];
            var options = Options(attacker);
            if (options.Count == 0)
            {
                continue;
            }

            foreach (var enemy in enemies.DistinctBy(e => e.Label))
            {
                var target = templates[enemy.Ids[0]];
                var blocked = options.Where(o => !o.Hurts(target)).ToList();
                if (blocked.Count == options.Count)
                {
                    none.Add((member.Label, enemy.Label, Reason(blocked, target), member.Archetype, IsBuild(member), member.Level));
                    cannot.Add(member.Label);
                }
                else if (blocked.Count == 0 && options.All(o => o.HalvedByQualifier(target)))
                {
                    halved.Add((member.Label, enemy.Label, member.Archetype, IsBuild(member)));
                }
                else if (blocked.Count > 0 && options.Count - blocked.Count == 1)
                {
                    var left = options.Single(o => o.Hurts(target));
                    one.Add((member.Label, left.Name, enemy.Label, Reason(blocked, target)));
                }
            }
        }

        if (none.Count > 0)
        {
            var groups = none.GroupBy(n => (n.Enemy, n.Reason)).Select(g =>
            {
                var hint = !g.Key.Reason.Contains("nonmagical", StringComparison.Ordinal) ? string.Empty
                    // The plan in force says what would change the line (2.6): the level 11 weapon, or magic_weapons itself.
                    : g.All(n => WeaponArchetype(n.Archetype)) && run.MagicWeapons is null && g.All(n => n.Level < ArchetypeParts.MagicWeaponLevel)
                        ? $"; archetypes get a +1 weapon at level {ArchetypeParts.MagicWeaponLevel.ToString(Invariant)}, or set magic_weapons to \"+1\""
                    : g.All(n => WeaponArchetype(n.Archetype)) && run.MagicWeapons == SimulationValues.MagicWeapons.None
                        ? "; magic_weapons is \"none\"; set it to \"+1\""
                    // Only a build has attacks to mark; an SRD monster in the party takes no attack properties (review sim.5).
                    : g.All(n => n.Build)
                        ? $"; give a magic weapon's attack the \"{DslValues.Properties.Magical}\" property"
                        : string.Empty;
                return $"{Names(g.Select(n => n.Member).Distinct())}: no damage to {g.Key.Enemy} (immune to {g.Key.Reason}{hint})";
            });
            lines.Add("Caveat: " + string.Join("; ", groups.Take(MaxNames)) + ".");
        }

        // About 0 damage for another reason (every attack misses, nothing reaches): only where fights last long enough for
        // every member to act, so a back-liner in a one-round rout is not flagged.
        var idle = combatants
            .Where(c => c.Side == "party" && !cannot.Contains(c.Name) && c.DamageDealt.Mean < AboutZeroDamage && meanRounds >= 2)
            .Where(c => party.FirstOrDefault(p => p.Label == c.Name) is { } p && Options(templates[p.Ids[0]]).Count > 0)
            .Select(c => c.Name)
            .ToList();
        if (idle.Count > 0)
        {
            lines.Add($"Caveat: {Names(idle)} {(idle.Count == 1 ? "deals" : "deal")} about 0 damage a fight, so the party fights as if without " +
                      $"{(idle.Count == 1 ? "it" : "them")}.");
        }

        // Every option halved by a resistance to nonmagical weapons (2014 fiends, lycanthropes; 2.6): the member fights at half
        // damage, and the fix is the same as for immunity, so the line says it.
        if (halved.Count > 0)
        {
            var groups = halved.GroupBy(h => h.Enemy).Select(g =>
            {
                var hint = g.All(h => WeaponArchetype(h.Archetype)) && run.MagicWeapons is null or SimulationValues.MagicWeapons.None
                    ? "; set magic_weapons to \"+1\" for magic weapons"
                    : g.All(h => h.Build)
                        ? $"; give the attack the \"{DslValues.Properties.Magical}\" property if the weapon is magic"
                        : string.Empty;
                return $"{Names(g.Select(h => h.Member).Distinct())}: half damage to {g.Key} (resists nonmagical weapons{hint})";
            });
            lines.Add("Caveat: " + string.Join("; ", groups.Take(MaxNames)) + ".");
        }

        if (one.Count > 0)
        {
            // One part per member, option and reason, naming every enemy it is true of: a part per enemy repeated the member
            // ("Wizard: only Acid Splash hurts Ancient Red Dragon …; Wizard: only Acid Splash hurts Fire Giant …", review ux.8).
            var groups = one.GroupBy(o => (o.Option, o.Enemy, o.Reason))
                .Select(g => (Members: Names(g.Select(o => o.Member).Distinct()), g.Key.Option, g.Key.Enemy, g.Key.Reason))
                .GroupBy(g => (g.Members, g.Option, g.Reason))
                .Select(g => $"{g.Key.Members}: only {g.Key.Option} hurts {Names(g.Select(x => x.Enemy).Distinct())} (immune to {g.Key.Reason})");
            lines.Add("Caveat: " + string.Join("; ", groups.Take(MaxNames)) + ".");
        }

        // Enemies with a feature the simulator skips (Stage 2 item 2.7, lane E's strict set): a Tarrasque's swallow or an
        // Iron Golem's fire absorption changes the fight more than any number here shows.
        if (MajorGaps(run) is { } gaps)
        {
            lines.Add(gaps);
        }

        // Many enemies (lane D's D05): no frontage limit and no crowd control make hordes harsher than the budget says; the
        // fight's own rules name the budget (a 2014 fight's is the DMG's XP thresholds, multiplier and all). The threshold is
        // the Stage 2 calibration battery's (lane CAL, C6): of its 2024 standard-party group and swarm cells, every cell
        // with exactly 2 enemies per member (4 of 4) and 24 of the 28 with 2 or more came out at least one D8 band harsher
        // than their XP label, against 1 of the 14 with fewer (5 Adult White Dragons against level 20, a breath-weapon
        // fight). The four that did not: 9 Ogres against level 5 (High, as labelled) and the Low swarms at levels 11, 15 and
        // 20, which those parties now clear.
        var partyCount = party.Sum(p => p.Ids.Length);
        var enemyCount = enemies.Sum(e => e.Ids.Length);
        if (partyCount > 0 && enemyCount >= ManyEnemiesPerMember * partyCount)
        {
            lines.Add($"Caveat: {Count(enemyCount, "enemy", "enemies")} against {Count(partyCount, "party member", "party members")}: many-enemy fights " +
                      (run.Setup.Is2024 ? "come out harsher than the 2024 budget suggests." : "come out harsher than the 2014 XP thresholds suggest."));
        }

        return lines.Take(Max).ToList();
    }

    /// <summary>
    /// "Caveat: Tarrasque (swallow), Iron Golem (fire heals it): features the simulator skips, so these enemies fight weaker
    /// than written.", from the enemies' warnings (<see cref="PreparedRun.Warnings"/>, one per stat block), at most
    /// <see cref="MaxGapMonsters"/> monsters named with their first gap each, then "and N more"; null when no enemy has one.
    /// </summary>
    private static string? MajorGaps(PreparedRun run)
    {
        var named = new List<string>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var blocks in run.Warnings.Where(w => w.Side == "enemies"))
        {
            // Whether the block casts a spell is not in its warnings; a block the entries do not hold is taken to cast one,
            // so nothing is claimed about it.
            var castsSpells = run.Entries.FirstOrDefault(e => e.Monster?.Ref == blocks.Ref)?.Monster is not { } monster || monster.Spells.Count > 0;
            if (SimulationGaps.Classify(blocks.Warnings, castsSpells) is [var gap, ..] && names.Add(blocks.Name))
            {
                named.Add($"{blocks.Name} ({gap.Feature})");
            }
        }

        return named.Count switch
        {
            0 => null,
            1 => $"Caveat: {named[0]}: a feature the simulator skips, so this enemy fights weaker than written.",
            _ => $"Caveat: {string.Join(", ", named.Take(MaxGapMonsters))}" +
                 (named.Count > MaxGapMonsters ? $" and {(named.Count - MaxGapMonsters).ToString(Invariant)} more" : string.Empty) +
                 ": features the simulator skips, so these enemies fight weaker than written.",
        };
    }

    /// <summary>
    /// The report's run notes (<see cref="SimulationReport.RunNotes"/>): <see cref="SoloNote"/> when exactly one enemy creature,
    /// a monster with no legendary actions, faces a party of two or more whose every member is level 3-8, and the run's band from the
    /// defeat rate (D8: Low under 2%, Moderate under 15%, High to 40%, Deadly above) is easier than the XP label
    /// <c>encounter_difficulty</c> gives the fight in its own edition. Lane D found these fights easier than the budget says
    /// (the Ettin against level 3: High by XP, a few percent of defeats here), because one monster gets one turn a round to
    /// the party's four; legendary actions are the SRD's answer to that, so a monster with them is left out. Nor is it given
    /// for a fight resumed from a live one or a monster that starts below its stat block's hit points (a lower <c>hp</c> or
    /// <c>current_hp</c>): such a fight is easier because of the monster's state, not the turn count the note blames (lane
    /// POLISH P6, check RE2).
    /// </summary>
    public static IReadOnlyList<string> RunNotes(PreparedRun run, Proportion defeated)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(defeated);
        var enemies = run.Entries.Where(e => e.Side != 0 && !e.Placeholder).ToList();
        if (run.Resumed || enemies.Sum(e => e.Ids.Length) != 1 || enemies[0].Monster is not { Legendary: null } monster ||
            run.Setup.Templates[enemies[0].Ids[0]] is var t && (t.AverageHp < monster.HitPoints || t.Start is { KeepsFreshHp: false } start && start.Hp < t.AverageHp))
        {
            return [];
        }

        var levels = run.Entries.Where(e => e.Side == 0 && !e.Placeholder).SelectMany(e => Enumerable.Repeat(e.Level, e.Ids.Length)).ToList();
        // One member against one monster trades turn for turn, so the note's reason would be untrue (a party of two or more).
        if (levels.Count is < 2 or > EncounterLimits.MaxCharacters || levels.Any(l => l is < 3 or > 8))
        {
            return [];
        }

        return DefeatBand(defeated.Estimate) < LabelBand(monster, levels, run.Setup.Is2024) ? [SoloNote] : [];
    }

    // D8's bands from the defeat rate, as 0 (Low) to 3 (Deadly).
    private static int DefeatBand(double defeat) => defeat < 0.02 ? 0 : defeat < 0.15 ? 1 : defeat <= 0.40 ? 2 : 3;

    /// <summary>
    /// The fight's XP label as a band, 0 (Low) to 3 (Deadly), as <c>encounter_difficulty</c> would give it in the fight's
    /// edition: 2024's budget (beyond High is Deadly), or 2014's thresholds with the DMG's multiplier for one monster,
    /// mapped as the calibration battery maps them (trivial and easy Low, medium Moderate, hard High, deadly Deadly).
    /// </summary>
    internal static int LabelBand(StatBlock monster, IReadOnlyList<int> levels, bool is2024)
    {
        if (is2024)
        {
            var budget = levels.Aggregate(XpBudget2024.Zero, (sum, level) => sum + EncounterTables2024.XpBudget(level));
            return Encounter2024.Classify(monster.Xp, budget) switch
            {
                EncounterDifficulty.Low => 0,
                EncounterDifficulty.Moderate => 1,
                EncounterDifficulty.High => 2,
                _ => 3,
            };
        }

        var assessed = Encounter2014.Assess(levels, [new EncounterMonster(monster.Name, monster.Ref, monster.ChallengeRating, monster.Xp, 1)]);
        return assessed.Difficulty switch
        {
            EncounterDifficulty.Trivial or EncounterDifficulty.Easy => 0,
            EncounterDifficulty.Medium => 1,
            EncounterDifficulty.Hard => 2,
            _ => 3,
        };
    }

    // A party entry given as a build (not an archetype, a monster or a sheet's archetype): only it has attacks to mark magical.
    private static bool IsBuild(PreparedEntry member) => member.Archetype is null && member.Source.StartsWith("build ", StringComparison.Ordinal);

    // An archetype whose weapon magic_weapons changes (the monk's strikes and the casters' spells it does not).
    private static bool WeaponArchetype(string? archetype) => archetype is not null && MagicWeapons.UsesWeapon(archetype);

    /// <summary>One way a creature deals damage: an attack (with the riders that land with it), a save effect, a plan spell, an action.</summary>
    private sealed record DamageOption(string Name, IReadOnlyList<(int Type, bool Magical, bool Silvered, bool Adamantine)> Parts)
    {
        public bool Hurts(CombatantTemplate target) => Parts.Any(p =>
            p.Type == DamageTypes.Typeless || !Qualifier.Applies(target.Immune[p.Type], p.Magical, p.Silvered, p.Adamantine));

        /// <summary>
        /// Every part is halved only through a qualifier (nonmagical, not silvered, not adamantine), none through a plain
        /// resistance: what a magic weapon would undo.
        /// </summary>
        public bool HalvedByQualifier(CombatantTemplate target) => Parts.All(p =>
            p.Type != DamageTypes.Typeless && target.Resist[p.Type] is not (Qualifier.None or Qualifier.Always) &&
            Qualifier.Applies(target.Resist[p.Type], p.Magical, p.Silvered, p.Adamantine));
    }

    private static List<DamageOption> Options(CombatantTemplate t)
    {
        var options = new List<DamageOption>();
        if (t.Pc is { } pc)
        {
            foreach (var attack in pc.Attacks)
            {
                var parts = new List<(int, bool, bool, bool)> { (attack.Type, attack.Magical, attack.Silvered, attack.Adamantine) };
                foreach (var rider in pc.Riders.Where(r => r.AppliesTo(attack.A)))
                {
                    parts.Add((rider.DamageType is { } type ? DamageTypes.Of(type) : attack.Type, attack.Magical, attack.Silvered, attack.Adamantine));
                }

                options.Add(new DamageOption(attack.A.Name, parts));
            }

            for (var i = 0; i < pc.SaveEffects.Length; i++)
            {
                if (pc.SaveDamage[i] is { } damage)
                {
                    options.Add(new DamageOption(pc.SaveEffects[i].Source.Label, [(damage.Type, pc.SaveEffects[i].Magical, false, false)]));
                }
            }

            // An archetype caster's damage spells (WIRE X4): each is an option, every part magical as the engine casts it, so a
            // caster with Disintegrate is not "unable to hurt" a fire-immune foe. Read at the spell's base level: an upcast adds
            // dice, never a damage type.
            if (pc.Slots is { } slots)
            {
                foreach (var i in slots.DamageSpells)
                {
                    var spell = slots.Plan.Spells[i];
                    if (slots.Levels[i][Math.Max(1, spell.BaseLevel)] is { } at)
                    {
                        options.Add(new DamageOption(spell.Label, at.Parts.Select(p => (p.Type, true, false, false)).ToList()));
                    }
                }
            }

            return options;
        }

        foreach (var action in t.Actions.Concat(t.BonusActions).Concat(t.Limited).Concat(t.LegendaryActions).DistinctBy(a => a.Source.Name))
        {
            var parts = action.Damage.Concat(action.OnHit.SelectMany(h => h.Damage))
                .Select(d => (d.Type, action.Magical, false, false))
                .ToList();
            if (parts.Count > 0)
            {
                options.Add(new DamageOption(action.Source.Name, parts));
            }
        }

        return options;
    }

    /// <summary>"fire", "nonmagical weapons", "fire and nonmagical weapons": what the enemy is immune to among the blocked options.</summary>
    private static string Reason(IReadOnlyList<DamageOption> blocked, CombatantTemplate target)
    {
        var types = new List<string>();
        var weapons = false;
        foreach (var part in blocked.SelectMany(o => o.Parts))
        {
            var code = target.Immune[part.Type];
            if (code == Qualifier.Always)
            {
                var name = DamageTypes.Name(part.Type);
                if (!types.Contains(name))
                {
                    types.Add(name);
                }
            }
            else
            {
                weapons = true;
            }
        }

        if (weapons)
        {
            types.Add("nonmagical weapons");
        }

        return Join(types);
    }

    private static string Names(IEnumerable<string> names)
    {
        var list = names.ToList();
        return list.Count <= MaxNames
            ? string.Join(", ", list)
            : $"{string.Join(", ", list.Take(MaxNames))} and {(list.Count - MaxNames).ToString(Invariant)} more";
    }

    private static string Join(IReadOnlyList<string> items) => items.Count switch
    {
        0 => string.Empty,
        1 => items[0],
        _ => string.Join(", ", items.Take(items.Count - 1)) + " and " + items[^1],
    };

    private static string Count(int count, string one, string many) => $"{count.ToString("N0", Invariant)} {(count == 1 ? one : many)}";
}
