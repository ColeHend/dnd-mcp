namespace DndMcp.Domain.Simulation;

/// <summary>
/// One creature's anti-magic state for one fight (lane ANTI, A2): what it needs for the cast checks and ongoing tests,
/// read once from its template, and the tests its ongoing spells have made this fight. Only a fight with fields gives its
/// creatures one (<see cref="Creature.FieldState"/>); without fields it stays null and no ANTI hook reads it.
///
/// <para>
/// <b>Ongoing tests</b> (A2.5) are kept per (spell instance, field) on the caster: an instance is the caster's
/// concentration token, or for a spell without concentration its plan spell (<see cref="InstanceOf"/>), which it casts
/// once a fight. The list is cleared per fight, not replaced, so a fight allocates nothing once it has grown.
/// </para>
/// </summary>
internal sealed class FieldState
{
    private readonly List<OngoingTest> _tests = [];

    public FieldState(int checkModifier, bool caster, bool susceptible, int[] riderSetup)
    {
        CheckModifier = checkModifier;
        Caster = caster;
        Susceptible = susceptible;
        RiderSetup = riderSetup;
    }

    /// <summary>The cast check's modifier (A2.4): the caster's spellcasting ability modifier, read as the contract says per kind of combatant.</summary>
    public int CheckModifier { get; }

    /// <summary>A creature with any spell option (a slot plan, a spell attack, a magical save effect, a monster spell).</summary>
    public bool Caster { get; }

    /// <summary>2014 Antimagic Susceptibility: it cannot act or react while fully covered (A2.7).</summary>
    public bool Susceptible { get; }

    /// <summary>Per rider of its build: the setup whose spell keeps the rider going (Hex, Hunter's Mark), −1 for none.</summary>
    public int[] RiderSetup { get; }

    /// <summary>The check fields (bits by field index) that the last passed cast check counts as tested, until a site binds them.</summary>
    public ulong CastPassed;

    /// <summary>This fight: the field incapacitated it at least once (Antimagic Susceptibility; the note).</summary>
    public bool IncapacitatedByField;

    /// <summary>This fight: it was a 2014 druid in beast form inside a full field at least once (the note).</summary>
    public bool FormInFullField;

    /// <summary>The turn it was last counted as kept from casting (one count a turn at most).</summary>
    public long KeptTurn = -1;

    // The creature's own antimagic traits (A3), from <see cref="FieldPlan.Creatures"/>; set once when the fight is built.

    /// <summary>A3.1 <c>ignores_fields</c>: its own spells, items and effects ignore every field.</summary>
    public bool IgnoresFields { get; private set; }

    /// <summary>A3.2 <c>hits_end_concentration</c>: each of its hits ends the target's concentration, with no save.</summary>
    public bool HitsEndConcentration { get; private set; }

    /// <summary>A3.3 <c>absorbs_spells</c>: the highest spell level it absorbs (cantrips are 0), −1 when it absorbs none.</summary>
    public int AbsorbMaxLevel { get; private set; } = -1;

    /// <summary>A3.3: the temporary hit points one absorbed spell gives.</summary>
    public int AbsorbTempHp { get; private set; }

    /// <summary>This fight: the ongoing spell instances (caster id, instance key) it has absorbed, which then never affect it.</summary>
    private readonly List<(int Caster, long Key)> _absorbed = [];

    /// <summary>Gives the creature its <c>antimagic</c> creature traits (A3).</summary>
    public void SetTraits(CreatureFieldTraits traits)
    {
        IgnoresFields = traits.IgnoresFields;
        HitsEndConcentration = traits.HitsEndConcentration;
        AbsorbMaxLevel = traits.AbsorbMaxLevel;
        AbsorbTempHp = traits.AbsorbTempHp;
    }

    /// <summary>Whether it has absorbed ongoing instance <paramref name="key"/> of <paramref name="caster"/> this fight.</summary>
    public bool HasAbsorbed(int caster, long key)
    {
        foreach (var (c, k) in _absorbed)
        {
            if (c == caster && k == key)
            {
                return true;
            }
        }

        return false;
    }

    public void RecordAbsorbed(int caster, long key) => _absorbed.Add((caster, key));

    /// <summary>The instance key of a spell without concentration: its plan spell, which it casts once a fight. Concentration tokens are positive.</summary>
    public static long InstanceOf(int mark) => -(1L + mark);

    /// <summary>The result of an earlier test of this instance against this field, or null when it has not been tested.</summary>
    public bool? Tested(long key, int field)
    {
        foreach (var test in _tests)
        {
            if (test.Key == key && test.Field == field)
            {
                return test.Passed;
            }
        }

        return null;
    }

    public void Record(long key, int field, bool passed) => _tests.Add(new OngoingTest(key, field, passed));

    /// <summary>Called from <see cref="Creature.Reset(int)"/> at the start of every fight.</summary>
    public void Reset()
    {
        _tests.Clear();
        _absorbed.Clear();
        CastPassed = 0;
        IncapacitatedByField = false;
        FormInFullField = false;
        KeptTurn = -1;
    }

    private readonly record struct OngoingTest(long Key, int Field, bool Passed);
}
