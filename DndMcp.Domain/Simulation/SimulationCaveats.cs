using System.Globalization;
using DndMcp.Domain.Characters;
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
/// who can win at all (the level 10 party against an Iron Golem: 12% win, 100% one level later), then a member who deals
/// about 0 damage for another reason; then a member left with one damaging option against an enemy (a wizard's fire
/// against a red dragon); then the archetypes' known gaps (casters above level 8, cantrip-only casters below 5), then many
/// enemies per party member. Members and enemies are named, so a model can say which part of the party the warning is
/// about. "Cannot hurt" is read from the compiled creatures (every attack, rider and save effect against the enemy's
/// immunities, as the damage pipeline applies them), so it needs no fight to show; "about 0 damage" from the run.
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
        var none = new List<(string Member, string Enemy, string Reason, bool Archetype, bool Build, int Level)>();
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
                    none.Add((member.Label, enemy.Label, Reason(blocked, target), member.Archetype is not null,
                              member.Archetype is null && member.Source.StartsWith("build ", StringComparison.Ordinal), member.Level));
                    cannot.Add(member.Label);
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
                var hint = g.Key.Reason.Contains("nonmagical", StringComparison.Ordinal)
                    ? g.All(n => n.Archetype && n.Level < ArchetypeParts.MagicWeaponLevel)
                        ? $"; archetypes get a +1 weapon at level {ArchetypeParts.MagicWeaponLevel.ToString(Invariant)}"
                        // Only a build has attacks to mark; an SRD monster in the party takes no attack properties (review sim.5).
                        : g.All(n => n.Build)
                            ? $"; give a magic weapon's attack the \"{DslValues.Properties.Magical}\" property"
                            : string.Empty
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

        // The archetypes' known gaps (lane D's D01 and D02).
        var high = party.Where(p => p.Archetype is { } a && ClassTable.Find(a) is { } info && p.Level >= FirstLevelPastThirdLevelSpells(info.CasterKind))
            .Select(p => p.Label).Distinct().ToList();
        if (high.Count > 0)
        {
            lines.Add($"Caveat: casters stop at 3rd-level spells and never upcast ({Names(high)}): treat the win rate as a floor.");
        }

        var low = party.Where(p => p.Archetype is "wizard" or "sorcerer" or "druid" && p.Level < 5).Select(p => p.Label).Distinct().ToList();
        if (low.Count > 0)
        {
            lines.Add($"Caveat: wizards, sorcerers and druids deal damage only with cantrips before level 5 ({Names(low)}): treat the win rate as a floor.");
        }

        // Many enemies (lane D's D05): no frontage limit and no crowd control make hordes harsher than the budget says; the
        // fight's own rules name the budget (a 2014 fight's is the DMG's XP thresholds, multiplier and all).
        var partyCount = party.Sum(p => p.Ids.Length);
        var enemyCount = enemies.Sum(e => e.Ids.Length);
        if (partyCount > 0 && enemyCount > 2 * partyCount)
        {
            lines.Add($"Caveat: {Count(enemyCount, "enemy", "enemies")} against {Count(partyCount, "party member", "party members")}: many-enemy fights " +
                      (run.Setup.Is2024 ? "come out harsher than the 2024 budget suggests." : "come out harsher than the 2014 XP thresholds suggest."));
        }

        return lines.Take(Max).ToList();
    }

    /// <summary>
    /// The first level at which an archetype of this kind would have spells above 3rd level that it never casts by more
    /// than a level: a full caster's 5th-level spells (and a warlock's 5th-level pact slots) arrive at 9, the plan's
    /// "above level 8"; a half caster's 4th-level spells at 13.
    /// </summary>
    private static int FirstLevelPastThirdLevelSpells(string casterKind) => casterKind switch
    {
        SheetValues.CasterKinds.Full or SheetValues.CasterKinds.Pact => 9,
        SheetValues.CasterKinds.Half => 13,
        _ => int.MaxValue,
    };

    /// <summary>One way a creature deals damage: an attack (with the riders that land with it), a save effect, an action.</summary>
    private sealed record DamageOption(string Name, IReadOnlyList<(int Type, bool Magical, bool Silvered, bool Adamantine)> Parts)
    {
        public bool Hurts(CombatantTemplate target) => Parts.Any(p =>
            p.Type == DamageTypes.Typeless || !Qualifier.Applies(target.Immune[p.Type], p.Magical, p.Silvered, p.Adamantine));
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
