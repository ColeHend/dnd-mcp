using DndMcp.Domain.Features;
using static DndMcp.Domain.Simulation.Archetypes.ArchetypeParts;
using V = DndMcp.Domain.Features.DslValues;

namespace DndMcp.Domain.Simulation.Archetypes;

/// <summary>
/// The spellcasting archetypes: cleric, druid, wizard, sorcerer, warlock, bard. Each is a damage cantrip (scaling ×1–×4
/// at 1/5/11/17), the class's slot spells and a heal for the healers (clerics and bards Healing Word, druids Cure Wounds,
/// each with the edition's dice).
///
/// <para>
/// <b>Spell slots</b> (Stage 2, S2-D2). Each caster has its class's real slot pools and a plan (<see cref="SlotPlans"/>):
/// the damage spells of <see cref="SpellTables"/> (plan spells, not DSL modifiers), Shield for the wizard and sorcerer,
/// and a mark on each DSL modifier or attack that is a levelled spell (Spirit Guardians, Spiritual Weapon, Call
/// Lightning, Hex, the heals), so all of them spend the same pools. A fight starts with a full day's slots; each turn the
/// caster casts the best-value option, upcast when that pays; Shield or a heal keeps one lowest slot. The definitions here
/// hold only the DSL parts: the cantrips, the setups, the heals and Spiritual Weapon.
/// </para>
/// </summary>
internal static class CasterArchetypes
{
    /// <summary>
    /// The wizard's, sorcerer's and warlock's routine tail (lane ANTI A4.4): Counterspell, a reaction from level 5 against a
    /// levelled enemy spell, cast when the spell's value times the chance to stop it is worth the slot.
    /// </summary>
    private const string CounterspellRoutine = ", Counterspell from 5 (a levelled spell when it pays)";

    /// <summary>
    /// A routine ending in <see cref="CounterspellRoutine"/>, by level: the tail only from level 5, where the plan holds
    /// Counterspell (lane POLISH P12, check AC4: a level 1-4 summary named a spell it cannot cast).
    /// </summary>
    private static Func<int, string> CounterspellFrom5(string routine) => level => level >= 5 ? routine : routine[..^CounterspellRoutine.Length];

    /// <summary>
    /// <b>Cleric</b>: Sacred Flame (Dex save, 1d8 radiant, nothing on a success, cantrip scaling; 2024 Potent Spellcasting
    /// adds the Wis modifier from 7 via Blessed Strikes), Spiritual Weapon from 3 (a Bonus Action melee spell attack every
    /// turn, 1d8 + Wis force; the lowest slot of 2nd level or higher), Spirit Guardians from 5 (cast with the Action — a
    /// setup cost — from the highest slot, then 3d8 radiant, +1d8 a slot level above 3rd, Wis save for half, to the 3
    /// creatures a 15-foot emanation covers by the DMG table, every round; Concentration), Healing Word (2014 1d4 + Wis,
    /// 2024 2d4 + Wis, Bonus Action; the lowest slot, upcast dice included), the slot spells of <see cref="SpellTables"/>
    /// (Guiding Bolt, Inflict Wounds, Flame Strike, Fire Storm; 2024 Sunburst) and Bless at levels 1-4 (S2-D4).
    /// 2024 Spiritual Weapon needs Concentration, so it stops at 4 when Spirit Guardians takes over. Wis 17, Con 15, Dex 13.
    /// Armour: 2014 scale mail and shield (medium; 17, half plate 18 at 11); 2024 Divine Order: Protector (heavy armour:
    /// chain shirt and shield 16, splint 19 at 5, plate 20 at 11). Front line. Not modelled: other spells, Channel
    /// Divinity, Divine Intervention, 2024 Improved Blessed Strikes' temporary hit points.
    /// </summary>
    internal static ArchetypeDefinition Cleric(string edition)
    {
        var e2024 = edition == V.Editions.E2024;
        var modifiers = new List<ModifierSpec>
        {
            SacredFlame(untilLevel: e2024 ? 6 : null, potent: false),
        };
        if (e2024)
        {
            modifiers.Add(SacredFlame(untilLevel: null, potent: true));
        }

        modifiers.Add(new ModifierSpec
        {
            Kind = V.Kinds.SaveEffect,
            Name = "Spirit Guardians",
            Ability = V.Abilities.Wis,
            DcAbility = V.Abilities.Wis,
            Dice = Lv.Of("3d8"),
            Type = "radiant",
            OnSuccess = V.OnSuccess.Half,
            Shape = V.Shapes.Sphere,
            Size = 15,
            ActionCost = V.ActionCosts.None,
            Concentration = true,
            Setup = V.Setup.Action,
            FromLevel = 5,
        });
        modifiers.Add(HealingWord(e2024, V.Abilities.Wis));

        var routine = $"Sacred Flame{(e2024 ? " (+Wis from 7)" : string.Empty)}, slot spells (Guiding Bolt to {(e2024 ? "Sunburst" : "Fire Storm")}) " +
                      $"upcast when it pays, Spiritual Weapon from 3{(e2024 ? " to 4" : string.Empty)}, Spirit Guardians from 5 (highest slot), " +
                      $"Healing Word ({(e2024 ? "2d4" : "1d4")} + Wis)";
        const string notModelled = "Not modelled: other spells, Channel Divinity, Divine Intervention";
        string[] notes =
        [
            "Spirit Guardians: cast with the Action from the highest slot, then 3d8 radiant (+1d8 a slot level above 3rd) to 3 creatures " +
            "(15-ft emanation, DMG table) each round.",
            e2024
                ? "Divine Order: Protector (heavy armour). Blessed Strikes: Potent Spellcasting (Wis on Sacred Flame from 7). Spiritual Weapon needs Concentration in 2024, so it ends at 4."
                : "Spiritual Weapon (no Concentration in 2014) and Spirit Guardians run together from 5, cast on different turns (after a " +
                  "bonus-action spell only a cantrip may be cast that turn).",
            "Slot spells: Guiding Bolt and Inflict Wounds (1st), Flame Strike (5th), Fire Storm (7th)" + (e2024 ? ", Sunburst (8th)" : string.Empty) +
            (e2024 ? "." : "; Inflict Wounds is rolled as a ranged spell attack (Disadvantage while engaged), so it is seldom cast."),
            "Healing Word: the lowest slot left, with that slot's dice; Spiritual Weapon: the lowest slot of 2nd level or higher.",
            notModelled + ".",
        ];

        return new ArchetypeDefinition
        {
            Name = "cleric",
            Title = "Cleric",
            Edition = edition,
            HitDie = 8,
            Position = SimulationValues.Positions.Front,
            Abilities = AbilityTrack.Standard(
                [V.Abilities.Wis, V.Abilities.Con, V.Abilities.Dex, V.Abilities.Str, V.Abilities.Cha, V.Abilities.Int],
                AbilityTrack.StandardAsiLevels(edition)),
            Armor = e2024
                ? new ArmorPlan(Armor.ChainShirt, ArmorPlan.Any, Shield: true)
                : new ArmorPlan(Armor.ScaleMail, ArmorPlan.LightOrMedium, Shield: true),
            SaveProficiencies = [V.Abilities.Wis, V.Abilities.Cha],
            Attacks =
            [
                SpellAttack("Spiritual Weapon", V.Abilities.Wis, "1d8", "force", ranged: false, addsModifier: true,
                    action: V.AttackActions.BonusAction, fromLevel: 3, untilLevel: e2024 ? 4 : null),
            ],
            Modifiers = modifiers,
            Routine = routine,
            RoutineAt = level => level <= 4 ? routine + ", Bless (levels 1-4)" : routine,
            Notes = notes,
            NotesAt = level => level <= 4 ? [.. notes[..^1], notModelled + ", Bless on death saves."] : notes,
        };

        ModifierSpec SacredFlame(int? untilLevel, bool potent) => new()
        {
            Kind = V.Kinds.SaveEffect,
            Name = potent ? "Sacred Flame (Potent Spellcasting)" : "Sacred Flame",
            Ability = V.Abilities.Dex,
            DcAbility = V.Abilities.Wis,
            Dice = Lv.Of("1d8"),
            Amount = potent ? Lv.Of(V.Abilities.Wis) : null,
            Type = "radiant",
            OnSuccess = V.OnSuccess.None,
            Cantrip = true,
            FromLevel = potent ? 7 : null,
            UntilLevel = untilLevel,
        };
    }

    /// <summary>
    /// <b>Druid</b>: Produce Flame (ranged spell attack, 1d8 fire, cantrip scaling; 2024 Elemental Fury: Potent
    /// Spellcasting adds the Wis modifier from 7), Call Lightning from 5 (3d10 lightning, Dex save for half, on the
    /// creatures within 5 feet of a point — 1 by the DMG table; cast from the highest slot, +1d10 a slot level above 3rd;
    /// each later turn the Action calls another bolt; Concentration), Cure Wounds (2014 1d8 + Wis, 2024 2d8 + Wis, Action;
    /// the lowest slot, upcast dice included), and the slot spells of <see cref="SpellTables"/> (Thunderwave, Blight, Ice
    /// Storm, 2024 Cone of Cold, Fire Storm, Sunburst, 2024 Befuddlement). Wis 17, Con 15, Dex 13. Armour: leather and shield (14); from 5, 2014 hide (non-metal medium) and
    /// 2024 studded leather (Primal Order: Magician, light armour only): 15. Back line. Wild Shape when it pays (2014
    /// Wolf, Ape, Brown Bear, the beast's HP as temporary HP, unlimited at 20; 2024 Wolf, Ape, Giant Spider, temporary HP
    /// equal to the druid level; <see cref="WildShapeForms"/>). Not modelled: Circle of the Moon forms, Pack Tactics, leaving
    /// the form early, other spells, Wild Companion, 2024 Archdruid.
    /// </summary>
    internal static ArchetypeDefinition Druid(string edition)
    {
        var e2024 = edition == V.Editions.E2024;
        var modifiers = new List<ModifierSpec>();
        if (e2024)
        {
            modifiers.Add(new ModifierSpec
            {
                Kind = V.Kinds.BonusDamage,
                Name = "Potent Spellcasting",
                Amount = Lv.Of(V.Abilities.Wis),
                Attacks = ["Produce Flame"],
                FromLevel = 7,
            });
        }

        modifiers.Add(new ModifierSpec
        {
            Kind = V.Kinds.SaveEffect,
            Name = "Call Lightning",
            Ability = V.Abilities.Dex,
            DcAbility = V.Abilities.Wis,
            Dice = Lv.Of("3d10"),
            Type = "lightning",
            OnSuccess = V.OnSuccess.Half,
            Shape = V.Shapes.Cylinder,
            Size = 5,
            Concentration = true,
            FromLevel = 5,
        });
        modifiers.Add(new ModifierSpec
        {
            Kind = V.Kinds.Heal,
            Name = "Cure Wounds",
            Dice = Lv.Of(e2024 ? "2d8" : "1d8"),
            Amount = Lv.Of(V.Abilities.Wis),
            ActionCost = V.ActionCosts.Action,
            Resource = FirstLevelSlots(),
        });

        return new ArchetypeDefinition
        {
            Name = "druid",
            Title = "Druid",
            Edition = edition,
            HitDie = 8,
            Position = SimulationValues.Positions.Back,
            Abilities = AbilityTrack.Standard(
                [V.Abilities.Wis, V.Abilities.Con, V.Abilities.Dex, V.Abilities.Int, V.Abilities.Cha, V.Abilities.Str],
                AbilityTrack.StandardAsiLevels(edition)),
            Armor = e2024
                ? new ArmorPlan(Armor.Leather, ArmorPlan.LightOnly, Shield: true)
                : new ArmorPlan(Armor.Leather, a => !a.Metal && ArmorPlan.LightOrMedium(a), Shield: true),
            SaveProficiencies = [V.Abilities.Int, V.Abilities.Wis],
            Attacks = [SpellAttack("Produce Flame", V.Abilities.Wis, "1d8", "fire", ranged: true, cantrip: V.Cantrips.Dice)],
            Modifiers = modifiers,
            Routine = $"Produce Flame{(e2024 ? " (+Wis from 7)" : string.Empty)}, slot spells (Thunderwave to Sunburst) upcast when it pays, " +
                      $"Call Lightning from 5 (highest slot), Cure Wounds ({(e2024 ? "2d8" : "1d8")} + Wis), " +
                      (e2024 ? "Wild Shape (Wolf, Ape, then Giant Spider) when it pays" : "Wild Shape (Wolf, Ape, then Brown Bear; unlimited at 20) when it pays"),
            Notes =
            [
                "Call Lightning: cast from the highest slot, then a bolt with the Action every turn (3d10, +1d10 a slot level above 3rd, " +
                "1 creature by the DMG table).",
                e2024
                    ? "Primal Order: Magician (light armour). Elemental Fury: Potent Spellcasting (Wis on Produce Flame from 7)."
                    : "Druids do not wear metal: leather, then hide, with a wooden shield.",
                "Slot spells: Thunderwave (1st), Blight and Ice Storm (4th), " + (e2024 ? "Cone of Cold (5th), " : string.Empty) +
                "Fire Storm (7th), Sunburst (8th)" + (e2024 ? ", Befuddlement (8th)" : string.Empty) + ". Cure Wounds: the lowest slot left, with that slot's dice.",
                "Wild Shape: taken when two turns in form, counting the hit points it soaks, beat two turns of spells; in practice once " +
                "the slots run low, or in 2014 at level 4 against hard hitters." + (e2024 ? " Call Lightning's bolt still works in form." : string.Empty),
                e2024
                    ? "Wild Shape forms: Wolf from 2, Ape from 4, Giant Spider from 8, with the beast's AC, Str/Dex/Con saves and attacks and " +
                      "temporary HP equal to the druid level; on the front line, casting nothing; 2 uses a fight, 3 from 6, 4 from 17."
                    : "Wild Shape forms: Wolf from 2, Ape from 4, Brown Bear from 8, with the beast's AC, Str/Dex/Con saves and attacks and its " +
                      "HP as temporary HP (excess damage carries over; healing goes to the druid's own HP); on the front line, casting nothing; " +
                      "2 uses a fight, unlimited at 20.",
                e2024
                    ? "Not modelled: Circle of the Moon forms, Pack Tactics, leaving the form early, other spells, Archdruid."
                    : "Not modelled: Circle of the Moon forms, Pack Tactics, leaving the form early, other spells.",
            ],
        };
    }

    /// <summary>
    /// <b>Wizard</b>: Fire Bolt (ranged spell attack, 1d10 fire, cantrip scaling), with Acid Splash (Dex save, 1d6 acid) as
    /// a second cantrip so a fire-immune foe (a brass or gold dragon, a balor) still takes damage — the simulator casts it
    /// only when it beats Fire Bolt — the slot spells of <see cref="SpellTables"/> (Burning Hands, Thunderwave and Magic
    /// Missile up to Meteor Swarm) and Shield. Int 17, Con 15, Dex 13. Mage Armor (13 + Dex) cast before the day's first
    /// fight. Counterspell from 5 (lane ANTI A4: a levelled enemy spell, when it pays). Back line. Not modelled: other spells,
    /// Arcane Recovery, Spell Mastery, Signature Spells.
    /// </summary>
    internal static ArchetypeDefinition Wizard(string edition) => Blaster(
        edition, "wizard", "Wizard", V.Abilities.Int,
        [V.Abilities.Int, V.Abilities.Wis],
        "Fire Bolt (Acid Splash against fire-immune foes), slot spells (Magic Missile to Meteor Swarm) upcast when it pays, Shield" + CounterspellRoutine,
        ["Slot spells: Burning Hands, Thunderwave and Magic Missile (1st), Shatter (2nd), Fireball and Lightning Bolt (3rd), Blight (4th), " +
         "Cone of Cold (5th), Chain Lightning, Disintegrate and " + (edition == V.Editions.E2024 ? "Circle of Death" : "Freezing Sphere") +
         " (6th), Finger of Death (7th), Sunburst" + (edition == V.Editions.E2024 ? " and Befuddlement" : string.Empty) + " (8th), Meteor Swarm (9th).",
         "Not modelled: other spells (control and buffs), Arcane Recovery, Spell Mastery, Signature Spells."]);

    /// <summary>
    /// <b>Sorcerer</b>: Fire Bolt, Acid Splash as the fallback cantrip (as the wizard's), the slot spells of
    /// <see cref="SpellTables"/> (the wizard's, with the sorcerer list's 6th and 7th) and Shield. 2024: Innate Sorcery,
    /// used with the Bonus Action in round 1 (a setup cost; it lasts the fight, two uses a day), gives Advantage on Fire
    /// Bolt and +1 to the spell save DC (<see cref="SlotPlan.DcBonusWhileActive"/>). Cha 17, Con 15, Dex 13. Mage Armor.
    /// Counterspell from 5 (lane ANTI A4). Back line. Not modelled: other spells, Metamagic and Sorcery Points, Sorcery
    /// Incarnate, Arcane Apotheosis.
    /// </summary>
    internal static ArchetypeDefinition Sorcerer(string edition)
    {
        var e2024 = edition == V.Editions.E2024;
        var extra = new List<ModifierSpec>();
        if (e2024)
        {
            extra.Add(new ModifierSpec
            {
                Kind = V.Kinds.Advantage,
                Name = "Innate Sorcery",
                Attacks = ["Fire Bolt"],
                Setup = V.Setup.BonusAction,
            });
        }

        return Blaster(
            edition, "sorcerer", "Sorcerer", V.Abilities.Cha,
            [V.Abilities.Con, V.Abilities.Cha],
            (e2024 ? "Fire Bolt with Innate Sorcery's Advantage" : "Fire Bolt") +
            " (Acid Splash against fire-immune foes), slot spells (Magic Missile to Meteor Swarm) upcast when it pays, Shield" + CounterspellRoutine,
            [
                "Slot spells: Burning Hands, Thunderwave and Magic Missile (1st), Shatter (2nd), Fireball and Lightning Bolt (3rd), Blight (4th), " +
                "Cone of Cold (5th), Chain Lightning, Disintegrate and Circle of Death" + (e2024 ? " and Freezing Sphere" : string.Empty) +
                " (6th), Finger of Death and Fire Storm (7th), Sunburst (8th), Meteor Swarm (9th).",
                .. e2024
                    ? (string[])["Innate Sorcery: Bonus Action in round 1, kept all fight: Advantage on Fire Bolt, spell save DC +1."]
                    : [],
                e2024
                    ? "Not modelled: other spells, Metamagic and Sorcery Points, Sorcery Incarnate, Arcane Apotheosis."
                    : "Not modelled: other spells, Metamagic and Sorcery Points.",
            ],
            extra);
    }

    /// <summary>
    /// <b>Warlock</b>: Eldritch Blast (1d10 force per beam, beams 1/2/3/4 at 1/5/11/17) with Agonizing Blast (+Cha per
    /// beam from 2, both editions' prerequisite) and Hex (+1d6 necrotic per hit, Concentration) cast with the Bonus Action
    /// in round 1 — a setup cost, unlike the warlock_baseline preset, which assumes Hex is already up — from a Pact Magic
    /// slot; the other pact slots and Mystic Arcanum go to the slot spells of <see cref="SpellTables"/> (2014 Shatter,
    /// Blight; arcanum Circle of Death, Finger of Death, 2024 Befuddlement). Cha 17, Con 15, Dex 13 (the baseline's Cha
    /// +3/+4/+5 at 1/4/8). Armor of Shadows (Mage Armor at will) from 2 (2014) / 1 (2024) over leather. Counterspell from 5
    /// (lane ANTI A4). Back line. Not modelled: other spells, Pact Boons, other invocations, Magical Cunning / Eldritch Master.
    /// </summary>
    internal static ArchetypeDefinition Warlock(string edition)
    {
        var e2024 = edition == V.Editions.E2024;
        const string routine = "Eldritch Blast (beams 1/2/3/4 at 1/5/11/17) with Agonizing Blast from 2 and Hex (Bonus Action in round 1), " +
                               "pact slots and Mystic Arcanum for slot spells when they pay" + CounterspellRoutine;
        return new ArchetypeDefinition
        {
            Name = "warlock",
            Title = "Warlock",
            Edition = edition,
            HitDie = 8,
            Position = SimulationValues.Positions.Back,
            Abilities = AbilityTrack.Standard(
                [V.Abilities.Cha, V.Abilities.Con, V.Abilities.Dex, V.Abilities.Wis, V.Abilities.Int, V.Abilities.Str],
                AbilityTrack.StandardAsiLevels(edition)),
            Armor = new ArmorPlan(Armor.Leather, ArmorPlan.LightOnly, Shield: false, ArmorPlan.MageArmor(e2024 ? 1 : 2, "Armor of Shadows")),
            SaveProficiencies = [V.Abilities.Wis, V.Abilities.Cha],
            Attacks = [SpellAttack("Eldritch Blast", V.Abilities.Cha, "1d10", "force", ranged: true, cantrip: V.Cantrips.Beams)],
            Modifiers =
            [
                new ModifierSpec
                {
                    Kind = V.Kinds.BonusDamage,
                    Name = "Agonizing Blast",
                    Amount = Lv.Of(V.Abilities.Cha),
                    Attacks = ["Eldritch Blast"],
                    FromLevel = 2,
                },
                new ModifierSpec
                {
                    Kind = V.Kinds.ExtraDamage,
                    Name = "Hex",
                    Dice = Lv.Of("1d6"),
                    Type = "necrotic",
                    Concentration = true,
                    Setup = V.Setup.BonusAction,
                },
            ],
            Routine = routine,
            RoutineAt = CounterspellFrom5(routine),
            Notes =
            [
                "Hex: cast with the Bonus Action in round 1 from a Pact Magic slot, kept all fight (Concentration).",
                (e2024 ? "Slot spells: Blight (Pact Magic, from 7)" : "Slot spells: Shatter (Pact Magic, from 3), Blight (from 7)") +
                "; Mystic Arcanum Circle of Death at 11, Finger of Death at 13" + (e2024 ? ", Befuddlement at 15" : string.Empty) + ", one cast each a fight.",
                $"Invocations: Agonizing Blast from 2 and Armor of Shadows from {(e2024 ? 1 : 2)} (Mage Armor at will).",
                "Not modelled: other spells, Pact Boon, other invocations.",
            ],
        };
    }

    /// <summary>
    /// <b>Bard</b>: 2014 Vicious Mockery (Wis save, 1d4 psychic, nothing on a success, cantrip scaling; the SRD bard's only
    /// damage cantrip); 2024 Starry Wisp (ranged spell attack, 1d8 radiant, cantrip scaling). The slot spells of
    /// <see cref="SpellTables"/> (Thunderwave, 2024 Dissonant Whispers, Shatter, 2024 Befuddlement, and damage spells from
    /// Magical Secrets at 10), Healing Word (2014 1d4 + Cha, 2024 2d4 + Cha, Bonus Action; the lowest slot, upcast dice
    /// included) and Bardic Inspiration (<see cref="AllyBuffs"/>). Cha 17, Con 15, Dex 13. Leather, studded leather from
    /// 5. Back line. Not modelled: Vicious Mockery's Disadvantage rider, other spells, Countercharm.
    /// </summary>
    internal static ArchetypeDefinition Bard(string edition)
    {
        var e2024 = edition == V.Editions.E2024;
        var modifiers = new List<ModifierSpec>();
        if (!e2024)
        {
            modifiers.Add(new ModifierSpec
            {
                Kind = V.Kinds.SaveEffect,
                Name = "Vicious Mockery",
                Ability = V.Abilities.Wis,
                DcAbility = V.Abilities.Cha,
                Dice = Lv.Of("1d4"),
                Type = "psychic",
                OnSuccess = V.OnSuccess.None,
                Cantrip = true,
            });
        }

        modifiers.Add(HealingWord(e2024, V.Abilities.Cha));

        return new ArchetypeDefinition
        {
            Name = "bard",
            Title = "Bard",
            Edition = edition,
            HitDie = 8,
            Position = SimulationValues.Positions.Back,
            Abilities = AbilityTrack.Standard(
                [V.Abilities.Cha, V.Abilities.Con, V.Abilities.Dex, V.Abilities.Wis, V.Abilities.Int, V.Abilities.Str],
                AbilityTrack.StandardAsiLevels(edition)),
            Armor = new ArmorPlan(Armor.Leather, ArmorPlan.LightOnly, Shield: false),
            SaveProficiencies = [V.Abilities.Dex, V.Abilities.Cha],
            Attacks = e2024 ? [SpellAttack("Starry Wisp", V.Abilities.Cha, "1d8", "radiant", ranged: true, cantrip: V.Cantrips.Dice)] : [],
            Modifiers = modifiers,
            Routine = $"{(e2024 ? "Starry Wisp" : "Vicious Mockery")}, slot spells (Thunderwave, Shatter, Magical Secrets from 10) upcast when it pays, " +
                      $"Healing Word ({(e2024 ? "2d4" : "1d4")} + Cha), Bardic Inspiration (Bonus Action, to the ally with the most attack-roll damage, else the likeliest to fail a save, else none)",
            Notes =
            [
                "Slot spells: Thunderwave" + (e2024 ? " and Dissonant Whispers" : string.Empty) + " (1st), Shatter (2nd)" +
                (e2024
                    ? ", Befuddlement (8th); Magical Secrets from 10: the wizard's damage spells."
                    : "; Magical Secrets: Fireball and Cone of Cold at 10, Disintegrate and Finger of Death at 14, Meteor Swarm and Sunburst at 18.") +
                " Healing Word: the lowest slot left, with that slot's dice.",
                e2024
                    ? "Starry Wisp is the 2024 bard's damage cantrip."
                    : "Vicious Mockery's Disadvantage rider is not modelled (the DSL has no such condition).",
                .. e2024
                    ? (string[])[]
                    : ["Bardic Inspiration is spent as if the holder knew the roll failed (2014: the holder decides before knowing)."],
                "Not modelled: other spells, Countercharm, Bardic Inspiration on death saves.",
            ],
        };
    }

    // Wizard and sorcerer: two cantrips, Mage Armor, d6 hit die, back line; their slot spells and Shield are plan spells.
    private static ArchetypeDefinition Blaster(
        string edition, string name, string title, string ability, IReadOnlyList<string> saves, string routine,
        IReadOnlyList<string> notes, IReadOnlyList<ModifierSpec>? extra = null) => new()
    {
        Name = name,
        Title = title,
        Edition = edition,
        HitDie = 6,
        Position = SimulationValues.Positions.Back,
        Abilities = AbilityTrack.Standard(
            [ability, V.Abilities.Con, V.Abilities.Dex, V.Abilities.Wis, ability == V.Abilities.Int ? V.Abilities.Cha : V.Abilities.Int, V.Abilities.Str],
            AbilityTrack.StandardAsiLevels(edition)),
        Armor = new ArmorPlan(null, _ => false, Shield: false, ArmorPlan.MageArmor()),
        SaveProficiencies = saves,
        Attacks = [SpellAttack("Fire Bolt", ability, "1d10", "fire", ranged: true, cantrip: V.Cantrips.Dice)],
        Modifiers =
        [
            new ModifierSpec
            {
                Kind = V.Kinds.SaveEffect,
                Name = "Acid Splash",
                Ability = V.Abilities.Dex,
                DcAbility = ability,
                Dice = Lv.Of("1d6"),
                Type = "acid",
                OnSuccess = V.OnSuccess.None,
                Cantrip = true,
            },
            .. extra ?? [],
        ],
        Routine = routine,
        RoutineAt = CounterspellFrom5(routine),
        Notes =
        [
            .. notes,
            "Shield: a reaction (+5 AC until its next turn) when it turns a hit into a miss.",
            "Acid Splash: Dex save, 1d6 acid (cantrip scaling), 1 creature; cast instead of Fire Bolt when it does more.",
            "Mage Armor (13 + Dex) is cast before the day's first fight.",
        ],
    };

    private static ModifierSpec HealingWord(bool e2024, string ability) => new()
    {
        Kind = V.Kinds.Heal,
        Name = "Healing Word",
        Dice = Lv.Of(e2024 ? "2d4" : "1d4"),
        Amount = Lv.Of(ability),
        ActionCost = V.ActionCosts.BonusAction,
        Resource = FirstLevelSlots(),
    };

    // The 1st-level slots of a full caster: 2, 3 at 2, 4 from 3.
    private static ResourceSpec FirstLevelSlots() => Resource(1, l => SpellSlots.FullExactly(l, 1), V.Rests.LongRest);
}
