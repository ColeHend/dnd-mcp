namespace DndMcp.Domain.Simulation;

/// <summary>
/// The anti-magic counts of a set of fights (lane ANTI, A1.7), as integer sums like <see cref="RunTally"/>'s, so the merged
/// totals do not depend on which thread ran which fight. A run's tally has one only when its setup has fields.
/// </summary>
internal sealed class FieldTally
{
    public FieldTally(FieldPlan plan)
    {
        Plan = plan;
        Destroyed = new long[plan.Objects.Length];
        DestroyedRoundSum = new long[plan.Objects.Length];
        BurstCaught = new long[plan.Objects.Length];
        BurstRemoved = new long[plan.Objects.Length];
        BurstDropped = new long[plan.Objects.Length];
        BurstKilled = new long[plan.Objects.Length];
        BurstConcentration = new long[plan.Objects.Length];
        CarrierDropped = new long[plan.Fields.Length];
    }

    public FieldPlan Plan { get; }

    public long Fights;
    public long KeptFromCasting;
    public long FailedChecks;
    public long Absorbed;
    public long AbsorbedTempHp;
    public long ConcentrationEnded;

    /// <summary>Fights in which some field covered a spellcaster.</summary>
    public long CasterCovered;

    /// <summary>Per object: fights in which it was destroyed, and the sum of the rounds it was destroyed in.</summary>
    public readonly long[] Destroyed;

    public readonly long[] DestroyedRoundSum;

    /// <summary>Per object (3.4): what its burst did, summed over the fights it went off in (a burst goes off in the fights it was destroyed in).</summary>
    public readonly long[] BurstCaught, BurstRemoved, BurstDropped, BurstKilled, BurstConcentration;

    /// <summary>Per field: fights in which its carrier dropped (to 0 HP) or was incapacitated.</summary>
    public readonly long[] CarrierDropped;

    /// <summary>A2: per ongoing spell, by name (ordinal order, so the merged result is the same whatever thread ran what): fights it was cast in, and fights a field stopped it somewhere.</summary>
    public readonly SortedDictionary<string, (long Cast, long Suppressed)> Ongoing = new(StringComparer.Ordinal);

    /// <summary>A2.7: the creatures (by stat block name) a full field incapacitated through 2014 Antimagic Susceptibility.</summary>
    public readonly SortedSet<string> Susceptible = new(StringComparer.Ordinal);

    /// <summary>A2: fights in which a 2014 druid stayed in beast form inside a full field.</summary>
    public long FormInFullField;

    /// <summary>One fight's anti-magic state, read after it ended.</summary>
    public void Add(Fight fight)
    {
        var run = fight.Antimagic!;
        Fights++;
        KeptFromCasting += run.KeptFromCasting;
        FailedChecks += run.FailedChecks;
        Absorbed += run.Absorbed;
        AbsorbedTempHp += run.AbsorbedTempHp;
        ConcentrationEnded += run.ConcentrationEnded;
        if (run.CasterCovered)
        {
            CasterCovered++;
        }

        for (var i = 0; i < run.OngoingNames.Count; i++)
        {
            var (cast, suppressed) = Ongoing.GetValueOrDefault(run.OngoingNames[i]);
            Ongoing[run.OngoingNames[i]] = (cast + 1, suppressed + (run.OngoingSuppressed[i] ? 1 : 0));
        }

        var form = false;
        foreach (var c in fight.Creatures)
        {
            if (c.FieldState is not { } state)
            {
                continue;
            }

            if (state.IncapacitatedByField)
            {
                Susceptible.Add(c.T.StatBlock?.Name ?? c.Label);
            }

            form |= state.FormInFullField;
        }

        if (form)
        {
            FormInFullField++;
        }

        for (var i = 0; i < Destroyed.Length; i++)
        {
            if (run.DestroyedRound[i] > 0)
            {
                Destroyed[i]++;
                DestroyedRoundSum[i] += run.DestroyedRound[i];
                var obj = run.Objects[i];
                BurstCaught[i] += obj.BurstCaught;
                BurstRemoved[i] += obj.BurstRemoved;
                BurstDropped[i] += obj.BurstDropped;
                BurstKilled[i] += obj.BurstKilled;
                BurstConcentration[i] += obj.BurstConcentration;
            }
        }

        for (var f = 0; f < CarrierDropped.Length; f++)
        {
            // A drop to 0 HP is on the carrier itself; an incapacitation is flagged by A2 when it happens.
            if (Plan.Fields[f].Carrier is var carrier and >= 0 && (run.CarrierDropped[f] || fight.Creatures[carrier].Dropped))
            {
                CarrierDropped[f]++;
            }
        }
    }

    public void Merge(FieldTally other)
    {
        Fights += other.Fights;
        KeptFromCasting += other.KeptFromCasting;
        FailedChecks += other.FailedChecks;
        Absorbed += other.Absorbed;
        AbsorbedTempHp += other.AbsorbedTempHp;
        ConcentrationEnded += other.ConcentrationEnded;
        CasterCovered += other.CasterCovered;
        FormInFullField += other.FormInFullField;
        foreach (var (name, (cast, suppressed)) in other.Ongoing)
        {
            var (c, s) = Ongoing.GetValueOrDefault(name);
            Ongoing[name] = (c + cast, s + suppressed);
        }

        Susceptible.UnionWith(other.Susceptible);
        for (var i = 0; i < Destroyed.Length; i++)
        {
            Destroyed[i] += other.Destroyed[i];
            DestroyedRoundSum[i] += other.DestroyedRoundSum[i];
            BurstCaught[i] += other.BurstCaught[i];
            BurstRemoved[i] += other.BurstRemoved[i];
            BurstDropped[i] += other.BurstDropped[i];
            BurstKilled[i] += other.BurstKilled[i];
            BurstConcentration[i] += other.BurstConcentration[i];
        }

        for (var f = 0; f < CarrierDropped.Length; f++)
        {
            CarrierDropped[f] += other.CarrierDropped[f];
        }
    }
}
