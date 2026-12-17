using DndMcp.Domain.Simulation;
using DndMcp.Repository.Srd;
using DndMcp.Tests.Srd.Combatants;
using Xunit;
using K = DndMcp.Domain.Simulation.SimulationGaps.Kinds;

namespace DndMcp.Tests.Simulation.Stage2;

/// <summary>
/// Stage 2 item 2.7 (U-CAL §2.7.1): the major-gap classifier over every SRD monster's warnings. Lane E found that from CR 11
/// up over half the bestiary has a feature the simulator skips that can change a fight (a Purple Worm's swallow, an Iron
/// Golem healed by fire), and nothing in a result said so. The classifier reads the warning text, so a change in the
/// normalizer's wording, or a feature newly simulated, moves the counts here and has to be looked at, rather than
/// silently dropping a caveat.
///
/// <para>
/// The counts are re-derived on this tree, not copied. Lane E measured 89/47/34/18 monsters per CR band (0-4, 5-10,
/// 11-16, 17+) on 0.7.0 with a looser pattern set; this tree gives 90/46/26/13 (lane POLISH: 89/46/30/15 before its P7
/// and P9). Here: spells the simulator does not
/// cast stay out even when the list names a summoning spell (the 2014 and 2024 Lich's Animate Dead, the 2014 Djinni's
/// and Efreeti's Conjure Elemental), as lane E's own definition says; the 2014 Androsphinx's legendary Cast a Spell is
/// simulated (approximated, not skipped); a gelatinous cube's engulf is simulated; a swallow simulated as its conditions
/// and damage for the rest of the fight (both editions' purple worm, the 2024 behir, kraken, remorhaz and tarrasque) is
/// out, since what it skips (total cover, regurgitation, the escape from the corpse) keeps the swallowed creature inside
/// longer, not shorter (lane POLISH P7, check RE4); the 2014 darkmantle's skipped "engulfing the target's head" is in
/// (lane POLISH P9, check RE3); Children of the Night ("calls 2d4 swarms") is a summons; Consume Life and the cockatrice's
/// petrification count in both editions; and the 2024 texts' capitalized "Hit Point maximum" counts (2024 Otyugh). A
/// caster with no spell modelled is one whose Spellcasting lists every combat spell as not cast, as lane E counted it
/// (Spellcasting trait, no spell action), which leaves out the 2024 Imp's or Quasit's one uncast spell action.
/// </para>
/// </summary>
public sealed class SimulationGapsTests
{
    public static TheoryData<string> Editions => new(SrdEdition.All);

    private static IReadOnlyList<SimulationGaps.Gap> Gaps(string edition, string slug) =>
        SimulationGaps.Classify(CorrectedSrd.Shipped.StatBlock(edition, slug));

    private static int Band(StatBlock block) => block.ChallengeRating.Value switch
    {
        <= 4 => 0,
        <= 10 => 1,
        <= 16 => 2,
        _ => 3,
    };

    private static int[] BandCounts(string edition)
    {
        var counts = new int[4];
        foreach (var block in CorrectedSrd.Shipped.StatBlocks(edition).Where(b => SimulationGaps.Classify(b).Count > 0))
        {
            counts[Band(block)]++;
        }

        return counts;
    }

    [Theory]
    [MemberData(nameof(Editions))]
    public void EveryMonster_Classifies_IntoKnownKindsInOrder_WithAFeatureName(string edition)
    {
        Assert.All(CorrectedSrd.Shipped.StatBlocks(edition), block =>
        {
            var gaps = SimulationGaps.Classify(block);
            Assert.All(gaps, g => Assert.Contains(g.Kind, K.Order));
            Assert.All(gaps, g => Assert.False(string.IsNullOrWhiteSpace(g.Feature)));
            var ranks = gaps.Select(g => K.Order.ToList().IndexOf(g.Kind)).ToList();
            Assert.Equal(ranks.Order(), ranks);
            Assert.Equal(gaps.Count, gaps.Select(g => g.Kind).Distinct().Count());
        });
    }

    /// <summary>
    /// The monsters with at least one major gap, per CR band (0-4, 5-10, 11-16, 17+), both editions together: lane E's
    /// 89/47/34/18 on 0.7.0, re-derived here (the class summary says what differs). Lane POLISH moved them from 89/46/30/15:
    /// +1 at 0-4 (the 2014 darkmantle, P9); −4 at 11-16 (both purple worms, the 2024 behir and remorhaz) and −2 at 17+ (the
    /// 2024 kraken and tarrasque), whose only gap was an approximated swallow (P7). Stage 3 (FEAT-S, F4 and F6) moved them to
    /// 88/43/25/13: 2014 −1/−1/−1/0 and 2024 −1/−2/0/0 monsters whose only major gap was a spell the simulator now casts.
    /// </summary>
    [Fact]
    public void MonstersWithAMajorGap_PerCrBand_BothEditions_ArePinned()
    {
        var both = BandCounts("2014").Zip(BandCounts("2024"), (a, b) => a + b).ToArray();

        Assert.Equal([40, 25, 20, 13], both); // FEAT-PIN Q1 (save-kind drains simulated) and P1 (HpDrain narrowed to the no-heal curse): from [45, 28, 22, 13]
    }

    [Theory]
    [InlineData("2014", 19, 16, 9, 5)] // FEAT-PIN Q1: the succubus/incubus (was 22); P1: the death dog, the diseased giant rat, the otyugh (their drains tick over 24 hours; the rat's "can't regain hit points" allows magical healing, so it is no gap whatever its cut warning says)
    [InlineData("2024", 21, 9, 11, 8)] // FEAT-PIN Q1: the wight, the vampire forms and spawn (was 23, 11, 13, 8); P1: the death dog and otyugh
    public void MonstersWithAMajorGap_PerCrBand_PerEdition_ArePinned(string edition, int low, int mid, int high, int top)
    {
        Assert.Equal([low, mid, high, top], BandCounts(edition));
    }

    /// <summary>How many monsters carry each kind (a monster counts once per kind): a wording change shows up by kind.</summary>
    [Theory]
    [InlineData(K.Swallow, 8, 2)] // lane POLISH: 2014 +1 darkmantle −1 purple worm; 2024 only the giant frog and toad skip theirs
    [InlineData(K.Absorb, 0, 0)] // Stage 3 FEAT-N N1: the golems and the shambling mound heal on their absorbed type
    [InlineData(K.Petrify, 5, 2)]
    [InlineData(K.AtZeroHp, 1, 1)]
    [InlineData(K.Summons, 4, 0)]
    [InlineData(K.NoSpell, 8, 6)] // Stage 3 FEAT-S: Power Word Stun, Command, Fear, Charm Person, Dominate and Sleep are cast now; was 11 and 9
    [InlineData(K.LegendaryAction, 2, 0)]
    [InlineData(K.DroppedStep, 0, 0)]
    [InlineData(K.FailBy5, 4, 0)]
    [InlineData(K.Reaction, 4, 8)] // Stage 3 FEAT-N N6: 2014 Shriek and Rock Catching, 2024 Shriek, Ink Cloud and Pursuit are notes
    [InlineData(K.OngoingDamage, 4, 2)]
    [InlineData(K.HpDrain, 2, 2)] // Stage 3 FEAT-N N5, FEAT-PIN Q1 and P1: drains are simulated (was 13 and 11 on 0.7.2); what is left is mummy rot's no-heal curse (both editions' mummy and mummy lord)
    [InlineData(K.Charge, 1, 0)] // Stage 3 FEAT-N N4: only the 2014 bulette's Deadly Leap is left
    [InlineData(K.Slow, 5, 13)]
    [InlineData(K.Disadvantage, 7, 13)]
    [InlineData(K.ContactDamage, 2, 3)]
    public void MonstersPerKind_ArePinned(string kind, int in2014, int in2024)
    {
        int Count(string edition) => CorrectedSrd.Shipped.StatBlocks(edition).Count(b => SimulationGaps.Classify(b).Any(g => g.Kind == kind));

        Assert.Equal((in2014, in2024), (Count("2014"), Count("2024")));
    }

    [Theory]
    // Swallow: the 2014 behir's is skipped ("Its swallow is not simulated"); both editions' purple worm is not listed, its
    // swallow being simulated for the rest of the fight (lane POLISH P7, NoGap_ForAnApproximatedSwallow).
    [InlineData("2014", "behir", K.Swallow, "swallow")]
    [InlineData("2024", "giant-toad", K.Swallow, "swallow")]
    // The 2014 darkmantle's Crush attaches "by engulfing the target's head", blinded and unable to breathe: skipped (P9).
    [InlineData("2014", "darkmantle", K.Swallow, "engulf")]
    // The 2014 shield guardian's reaction is named Shield, so it is named by what it does, not like the spell (P8).
    [InlineData("2014", "shield-guardian", K.Reaction, "AC bonus for its amulet's wearer")]
    [InlineData("2024", "shield-guardian", K.Reaction, "Protection reaction")]
    // (Fire Absorption was a gap here until Stage 3 FEAT-N N1; both golems now heal on fire damage and have no gap.)
    // Spellcasting with no spell the simulator casts: its Multiattack's spell step is dropped too.
    // (Stage 3: the glabrezu casts Power Word Stun now, so the cloud giant, whose spells are all uncast, stands in.)
    [InlineData("2024", "cloud-giant", K.NoSpell, "spellcasting")]
    [InlineData("2014", "cloud-giant", K.NoSpell, "spellcasting")]
    [InlineData("2014", "black-pudding", K.Reaction, "Split reaction")]
    [InlineData("2014", "mummy-lord", K.LegendaryAction, "legendary Channel Negative Energy")]
    [InlineData("2014", "sea-hag", K.Petrify, "Death Glare")]
    [InlineData("2024", "will-o-wisp", K.AtZeroHp, "Consume Life")]
    // Both editions' cockatrice: only the bite's first stage is simulated, never the petrification it escalates to.
    [InlineData("2014", "cockatrice", K.Petrify, "petrification")]
    [InlineData("2024", "cockatrice", K.Petrify, "petrification")]
    // The typical result fixture's Goblin Boss (the 2024 block: the 2014 SRD has none) swaps places with a goblin when attacked.
    [InlineData("2024", "goblin-boss", K.Reaction, "Redirect Attack reaction")]
    public void SpotRows_FirstGap(string edition, string slug, string kind, string feature)
    {
        Assert.Equal(new SimulationGaps.Gap(kind, feature), Gaps(edition, slug)[0]);
    }

    /// <summary>
    /// Lane POLISH P7 (check RE4): a swallow the simulator runs as its conditions and damage for the rest of the fight is no
    /// major gap. What it skips (total cover, regurgitation, the escape from the corpse once the swallower dies) keeps the
    /// swallowed creature inside longer, so these monsters do not fight weaker than written; none has another gap.
    /// </summary>
    [Theory]
    [InlineData("2014", "purple-worm")]
    [InlineData("2024", "purple-worm")]
    [InlineData("2024", "behir")]
    [InlineData("2024", "kraken")]
    [InlineData("2024", "remorhaz")]
    [InlineData("2024", "tarrasque")]
    public void NoGap_ForAnApproximatedSwallow(string edition, string slug)
    {
        Assert.Empty(Gaps(edition, slug));
    }

    /// <summary>
    /// The 2014 vampire forms. On 0.7.0 lane E found their legendary Unarmed Strike and Bite dropped as unresolved
    /// references; this tree reads them as the SRD writes them ("Unarmed Strike (Vampire Form Only)": the bat and mist forms
    /// cannot use it), a note and not a warning, so no form has a dropped step. The vampire and bat forms still call 2d4
    /// swarms (Children of the Night) and drain hit point maximums; the mist form, which takes no actions, has neither.
    /// </summary>
    [Fact]
    public void SpotRows_The2014VampireForms_SummonAndDrain_TheirFormStepsAreNotes()
    {
        // The bite's drain is simulated since Stage 3 FEAT-N N5, so the summons is the one gap left.
        Assert.Equal([K.Summons], Gaps("2014", "vampire-vampire").Select(g => g.Kind));
        Assert.Equal([K.Summons], Gaps("2014", "vampire-bat").Select(g => g.Kind));
        Assert.Empty(Gaps("2014", "vampire-mist"));

        var mist = CorrectedSrd.Shipped.StatBlock("2014", "vampire-mist");
        Assert.DoesNotContain(mist.Warnings, w => w.Code == StatBlockValues.WarningCodes.UnresolvedReference);
        Assert.Contains(mist.Notes, n => n.Contains("Unarmed Strike", StringComparison.Ordinal) && n.Contains("this form cannot use it", StringComparison.Ordinal));
    }

    /// <summary>
    /// The control row: the Lich's spells it does not cast (Counterspell, Animate Dead, Invisibility …) and its legendary
    /// Frightening Gaze (a Fear it does not cast) are "spells not cast", out of the strict set, so it has no major gap.
    /// </summary>
    [Theory]
    [MemberData(nameof(Editions))]
    public void SpotRows_Lich_HasNone(string edition)
    {
        Assert.Empty(Gaps(edition, "lich"));
    }

    [Theory]
    // The monsters of the typical result fixtures and lane D's calibration fights carry none, so their caveats do not change.
    [InlineData("2024", "ogre")]
    [InlineData("2014", "ogre")]
    [InlineData("2024", "owlbear")]
    [InlineData("2014", "owlbear")]
    [InlineData("2024", "adult-red-dragon")]
    [InlineData("2024", "young-red-dragon")]
    [InlineData("2014", "zombie")]
    [InlineData("2024", "goblin-warrior")]
    [InlineData("2014", "goblin")]
    public void CommonMonsters_HaveNone(string edition, string slug)
    {
        Assert.Empty(Gaps(edition, slug));
    }

    [Fact]
    public void AnUnresolvedStep_IsADroppedStep()
    {
        // The normalizer's code for a multiattack or legendary step naming an action the block lacks: none in the SRD today.
        NormalizationWarning[] warnings =
            [new(StatBlockValues.WarningCodes.UnresolvedReference, "legendary action Unarmed Strike", "It refers to \"unarmed strike\", which is not one of its actions or spells; that step is left out.")];

        Assert.Equal([new SimulationGaps.Gap(K.DroppedStep, "a dropped step")], SimulationGaps.Classify(warnings, castsSpells: true));
    }

    [Fact]
    public void ASummoningSpellNotCast_IsASpellNotCast_NotASummons()
    {
        NormalizationWarning[] warnings =
            [new(StatBlockValues.WarningCodes.NotModelled, "Spellcasting", "Spells not cast by the simulator: Animate Dead (summons); Counterspell (stops a spell).")];

        Assert.Empty(SimulationGaps.Classify(warnings, castsSpells: true));
        Assert.Equal([new SimulationGaps.Gap(K.NoSpell, "spellcasting")], SimulationGaps.Classify(warnings, castsSpells: false));
    }

    [Fact]
    public void AnUncastSpellOutsideSpellcasting_IsNotACasterWithNoSpell()
    {
        // 2024 Imp: an action that casts Invisibility, which the simulator does not cast. Its attacks are its threat.
        NormalizationWarning[] warnings =
            [new(StatBlockValues.WarningCodes.NotModelled, "Invisibility", "Spells not cast by the simulator: Invisibility (invisibility until the caster attacks).")];

        Assert.Empty(SimulationGaps.Classify(warnings, castsSpells: false));
    }

    [Fact]
    public void ASimulatedEngulf_IsNotAGap_ASkippedOneIs()
    {
        NormalizationWarning[] cube =
            [new(StatBlockValues.WarningCodes.Approximated, "Engulf", "Not simulated from its text: suffocation.")];
        NormalizationWarning[] mound =
            [new(StatBlockValues.WarningCodes.NotModelled, "Engulf", "Its effect is not simulated: at the start of each of the mound's turns or take 13 (2d8 + 4) bludgeoning damage.")];

        Assert.Empty(SimulationGaps.Classify(cube, castsSpells: true));
        Assert.Equal([new SimulationGaps.Gap(K.Swallow, "engulf")], SimulationGaps.Classify(mound, castsSpells: true));
        Assert.Equal(K.Swallow, Gaps("2014", "shambling-mound")[0].Kind);
        Assert.Empty(Gaps("2024", "gelatinous-cube"));
    }

    /// <summary>
    /// FEAT-PIN P1: after Stage 3 the hit point maximum drain is simulated (attack and save kinds). What is left of the kind is
    /// mummy rot's "can't regain hit points", which the simulator does not apply. A drain that ticks "every 24 hours" (the
    /// death dog, the otyugh, the diseased giant rat) never fires inside a fight, so it is no gap.
    /// </summary>
    [Theory]
    [InlineData("2014", "mummy")]
    [InlineData("2014", "mummy-lord")]
    [InlineData("2024", "mummy")]
    [InlineData("2024", "mummy-lord")]
    public void HpDrain_IsTheNoHealCurse_OnTheMummies(string edition, string slug)
    {
        Assert.Contains(new SimulationGaps.Gap(K.HpDrain, "curse that stops healing"), Gaps(edition, slug));
    }

    [Theory]
    [InlineData("2014", "death-dog")]
    [InlineData("2024", "death-dog")]
    [InlineData("2014", "otyugh")]
    [InlineData("2024", "otyugh")]
    [InlineData("2014", "giant-rat-diseased")]
    [InlineData("2014", "specter")]
    [InlineData("2014", "wight")]
    [InlineData("2024", "wight")]
    public void HpDrain_ADrainThatIsSimulatedOrTicksOverHours_IsNoGap(string edition, string slug)
    {
        Assert.DoesNotContain(Gaps(edition, slug), g => g.Kind == K.HpDrain);
    }

    /// <summary>
    /// FEAT-PIN P1: no warning that is only "approximated" by the Stage 3 items reads as a drain, charge or absorb gap. The
    /// remaining Charge gap is the 2014 bulette's Deadly Leap and the Reaction gaps are the reactions FEAT-N did not reclassify.
    /// </summary>
    [Fact]
    public void ChargeAndAbsorb_AreGapsOnlyWhereTheyAreReal()
    {
        foreach (var edition in SrdEdition.All)
        {
            var blocks = CorrectedSrd.Shipped.StatBlocks(edition);
            Assert.Equal(edition == "2014" ? ["Bulette"] : [], blocks.Where(b => SimulationGaps.Classify(b).Any(g => g.Kind == K.Charge)).Select(b => b.Name).ToArray());
            Assert.DoesNotContain(blocks, b => SimulationGaps.Classify(b).Any(g => g.Kind == K.Absorb));
            Assert.All(blocks.Where(b => b.Warnings.Any(w => w.Code == StatBlockValues.WarningCodes.Approximated && w.Message.Contains("hit point maximum", StringComparison.OrdinalIgnoreCase) && !w.Message.Contains("no healing", StringComparison.Ordinal))),
                b => Assert.DoesNotContain(SimulationGaps.Classify(b), g => g.Kind == K.HpDrain));
        }
    }
}
