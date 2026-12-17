namespace DndMcp.Domain.Simulation;

/// <summary>
/// One fight's anti-magic state (lane ANTI), owned by one <see cref="Fight"/> and reset per fight: the objects as
/// creatures, which are carried and which destroyed, and the per-fight counts the result line reports. A fight builds one
/// only when its setup has a <see cref="FieldPlan"/>; without one every ANTI hook returns at its first line.
///
/// <para>
/// The objects' creatures get ids after every template's and are never in the fight's creature array, so no loop over
/// creatures (victory, initiative, targeting, areas, auras, heals, buffs) sees them (<see cref="FieldPlan"/>).
/// </para>
/// </summary>
internal sealed class FieldRun
{
    public FieldRun(FieldPlan plan)
    {
        Plan = plan;
        Objects = plan.Objects.Select(t => new Creature(t)).ToArray();
        Carried = new bool[Objects.Length];
        DestroyedRound = new int[Objects.Length];
        CarrierDropped = new bool[plan.Fields.Length];
        Ended = new bool[plan.Fields.Length];
    }

    public FieldPlan Plan { get; }

    /// <summary>The objects as creatures, by object index (<see cref="CompiledField.Object"/>).</summary>
    public Creature[] Objects { get; }

    /// <summary>Per object: still carried (not attackable, in no list) until its carrier drops (A2.3).</summary>
    public readonly bool[] Carried;

    /// <summary>Per object: the counted round it was destroyed in (1 = the fight's first), or 0.</summary>
    public readonly int[] DestroyedRound;

    /// <summary>Per field: its carrier dropped or was incapacitated this fight (A2.3 sets it on the event).</summary>
    public readonly bool[] CarrierDropped;

    /// <summary>Per field: it has ended this fight (its object destroyed, its carrier gone, its concentration lost).</summary>
    public readonly bool[] Ended;

    // Per-fight counts for the result line (A1.7); A2-A4 count them at their hooks.

    /// <summary>A2: turns on which a fully covered caster's best option, valued with the field factor set to 1, was a spell and its choice was not.</summary>
    public int KeptFromCasting;

    /// <summary>A2: cast checks failed at the gate (ongoing tests not counted).</summary>
    public int FailedChecks;

    /// <summary>A3: <c>absorbs_spells</c> reactions.</summary>
    public int Absorbed;

    /// <summary>A3: the temporary hit points those reactions gave.</summary>
    public int AbsorbedTempHp;

    /// <summary>A3: hits that ended an active concentration.</summary>
    public int ConcentrationEnded;

    /// <summary>A2: some field covered a spellcaster at some point this fight.</summary>
    public bool CasterCovered;

    /// <summary>A2: the ongoing spells cast (or kept from a live fight) this fight, by name, in the order first seen.</summary>
    public readonly List<string> OngoingNames = [];

    /// <summary>A2: per name in <see cref="OngoingNames"/>: an instance was stopped somewhere this fight (a failed ongoing test, or a full field).</summary>
    public readonly List<bool> OngoingSuppressed = [];

    /// <summary>The index of an ongoing spell in <see cref="OngoingNames"/>, added on first sight. Draws no die.</summary>
    public int Ongoing(string name)
    {
        for (var i = 0; i < OngoingNames.Count; i++)
        {
            if (string.Equals(OngoingNames[i], name, StringComparison.Ordinal))
            {
                return i;
            }
        }

        OngoingNames.Add(name);
        OngoingSuppressed.Add(false);
        return OngoingNames.Count - 1;
    }

    /// <summary>Sets every object to full HP, carried or in place, and clears the counts. Draws no die.</summary>
    public void Reset()
    {
        for (var i = 0; i < Objects.Length; i++)
        {
            var o = Objects[i];
            o.Reset(o.T.AverageHp);
            Carried[i] = Plan.StartsCarried[i];
            DestroyedRound[i] = 0;
        }

        Array.Clear(CarrierDropped);
        Array.Clear(Ended);
        KeptFromCasting = 0;
        FailedChecks = 0;
        Absorbed = 0;
        AbsorbedTempHp = 0;
        ConcentrationEnded = 0;
        CasterCovered = false;
        OngoingNames.Clear();
        OngoingSuppressed.Clear();
    }
}
