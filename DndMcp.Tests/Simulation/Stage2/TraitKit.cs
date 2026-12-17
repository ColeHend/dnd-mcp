using DndMcp.Domain.Features;
using DndMcp.Domain.Simulation;
using DndMcp.Domain.Simulation.Archetypes;

namespace DndMcp.Tests.Simulation.Stage2;

/// <summary>
/// Fights with hand-built archetype traits (Stage 2): a spec whose <see cref="SimulationSpec.TraitsOverride"/> seam gives
/// each build entry the traits a test chooses, compiled exactly as the simulator compiles it. The seam replaces the
/// catalogue's traits, so a test written against it keeps meaning the same thing after later lanes give the archetypes
/// their own traits. Frozen after wave 0: lanes add their helpers in their own files.
/// </summary>
internal static class TraitKit
{
    /// <summary>Sets the seam on <paramref name="spec"/>, then sets up its fight as <see cref="Scripted.Begin(SimulationSpec, ulong)"/> does.</summary>
    public static Fight Begin(SimulationSpec spec, Func<SimulationCombatant, ResolvedBuild, ArchetypeTraits?> traitsFor, ulong seed = 1)
    {
        spec.TraitsOverride = traitsFor;
        var fight = new Fight(SimulationPreparation.Prepare(spec).Setup);
        fight.Begin(seed);
        return fight;
    }

    /// <summary>A spec built as <see cref="SimKit.Spec"/> builds it, with the seam set, set up for a scripted fight.</summary>
    public static Fight Begin(IReadOnlyList<SimulationCombatant> party, IReadOnlyList<SimulationCombatant> enemies,
                              Func<SimulationCombatant, ResolvedBuild, ArchetypeTraits?> traitsFor, ulong seed = 1, string? edition = null,
                              PolicySpec? policies = null) =>
        Begin(SimKit.Spec(party, enemies, edition: edition, policies: policies), traitsFor, seed);

    /// <summary>A spec built as <see cref="SimKit.Spec"/> builds it, with the seam set: for <c>Simulator.Run</c>.</summary>
    public static SimulationSpec Spec(IReadOnlyList<SimulationCombatant> party, IReadOnlyList<SimulationCombatant> enemies,
                                      Func<SimulationCombatant, ResolvedBuild, ArchetypeTraits?> traitsFor, int iterations = 2_000, int roundCap = 20,
                                      string? edition = null, PolicySpec? policies = null, string? surprise = null, int? replay = null,
                                      CompareSpec? compare = null, string? enemyHp = null, double? precision = null)
    {
        var spec = SimKit.Spec(party, enemies, iterations, roundCap, edition, policies, surprise, replay, compare, enemyHp, precision);
        spec.TraitsOverride = traitsFor;
        return spec;
    }

    /// <summary>A seam that gives every build entry the same traits.</summary>
    public static Func<SimulationCombatant, ResolvedBuild, ArchetypeTraits?> ForAll(ArchetypeTraits traits) => (_, _) => traits;

    /// <summary>A seam that gives the build entry with this name (<see cref="CombatantSpec.Name"/>) its traits, and every other build none.</summary>
    public static Func<SimulationCombatant, ResolvedBuild, ArchetypeTraits?> ForNamed(string name, ArchetypeTraits traits) =>
        (combatant, _) => string.Equals(combatant.Spec.Name, name, StringComparison.Ordinal) ? traits : null;

    /// <summary>Slot pools "slot:N" from (level, size) pairs, in the order given.</summary>
    public static IReadOnlyList<SlotPool> SlotPools(params (int Level, int Size)[] pools) =>
        pools.Select(p => new SlotPool($"slot:{p.Level}", p.Level, p.Size, ExpendsSlot: true)).ToList();
}
