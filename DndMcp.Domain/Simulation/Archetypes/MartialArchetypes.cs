using DndMcp.Domain.Features;
using static DndMcp.Domain.Simulation.Archetypes.ArchetypeParts;
using V = DndMcp.Domain.Features.DslValues;

namespace DndMcp.Domain.Simulation.Archetypes;

/// <summary>
/// The weapon-using archetypes: fighter, barbarian, paladin, ranger, rogue, monk. Each is one subclass-free build per
/// edition, following that edition's class table (checked against the SRD with the rules tools: Extra Attack levels,
/// Sneak Attack dice, Rage damage, Martial Arts dice, smite wording, slot counts). Shared rules — the ability plan, HP,
/// armour tiers, the +1 weapon at 11 — are stated on <see cref="AbilityTrack"/>, <see cref="ArchetypeHitPoints"/>,
/// <see cref="ArmorPlan"/> and <see cref="ArchetypeParts"/>.
/// </summary>
internal static class MartialArchetypes
{
    /// <summary>
    /// <b>Fighter</b>: a greatsword (2d6 slashing, heavy, two-handed) with Great Weapon Fighting (the edition's), one attack
    /// per Attack action, two at 5, three at 11, four at 20; Action Surge from 2 (one use per short rest, two from 17: a
    /// second Attack action's worth of attacks); Second Wind (1d10 + level, Bonus Action, self): 2014 once per short
    /// rest, 2024 two uses (three at 4, four at 10) per long rest. 2024: the greatsword's mastery is Graze. Str 17, Con 15
    /// → Str 20 by 6; ASIs 4, 6, 8, 12, 14, 16 (+19 in 2014). Heavy armour, no shield: chain mail 16, splint 17 from 5,
    /// plate 18 from 11. Indomitable from 9 (1/2/3 uses at 9/13/17; 2024 adds the fighter level to the reroll) is a
    /// simulator trait (<see cref="MartialTraits"/>), spent on a failed save that matters. Not modelled: 2024 Tactical
    /// Mind/Shift/Master and Studied Attacks.
    /// </summary>
    internal static ArchetypeDefinition Fighter(string edition)
    {
        var e2024 = edition == V.Editions.E2024;
        static int Attacks(int level) => level switch { < 5 => 1, < 11 => 2, < 20 => 3, _ => 4 };
        var weapon = WeaponWithPlusOne(
            "Greatsword", "2d6", "slashing", V.Abilities.Str, [V.Properties.Melee, V.Properties.Heavy, V.Properties.TwoHanded], Attacks,
            mastery: e2024 ? V.Masteries.Graze : null);
        var actionSurge = PerWeapon("Greatsword", 2, (attack, from, until) => new ModifierSpec
        {
            Kind = V.Kinds.ExtraAttack,
            Name = "Action Surge",
            Attack = attack,
            Count = Lv.ByLevel(from, until, Attacks),
            Action = V.ExtraAttackActions.Action,
            Resource = Resource(Lv.ByLevel(from, until, l => l >= 17 ? 2 : 1), V.Rests.ShortRest),
            FromLevel = from,
            UntilLevel = until,
        });

        return new ArchetypeDefinition
        {
            Name = "fighter",
            Title = "Fighter",
            Edition = edition,
            HitDie = 10,
            Position = SimulationValues.Positions.Front,
            Abilities = AbilityTrack.Standard(
                [V.Abilities.Str, V.Abilities.Con, V.Abilities.Dex, V.Abilities.Wis, V.Abilities.Cha, V.Abilities.Int],
                e2024 ? [4, 6, 8, 12, 14, 16] : [4, 6, 8, 12, 14, 16, 19]),
            Armor = new ArmorPlan(Armor.ChainMail, ArmorPlan.Any, Shield: false),
            SaveProficiencies = [V.Abilities.Str, V.Abilities.Con],
            FightingStyle = V.FightingStyles.Gwf,
            Attacks = weapon,
            Modifiers =
            [
                .. actionSurge,
                new ModifierSpec
                {
                    Kind = V.Kinds.Heal,
                    Name = "Second Wind",
                    Dice = Lv.Of("1d10"),
                    Amount = Lv.ByLevel(1, 20, l => l),
                    ActionCost = V.ActionCosts.BonusAction,
                    SelfOnly = true,
                    Resource = e2024
                        ? Resource(Lv.Steps((1, 2), (4, 3), (10, 4)), V.Rests.LongRest)
                        : Resource(Lv.Of(1), V.Rests.ShortRest),
                },
            ],
            Routine = $"greatsword 2d6 with Great Weapon Fighting{(e2024 ? " and Graze" : string.Empty)}, 1/2/3/4 attacks at 1/5/11/20, " +
                      "Action Surge from 2, Second Wind, Indomitable from 9",
            Notes =
            [
                e2024
                    ? "Second Wind: 1d10 + level as a Bonus Action, 2 uses (3 at 4, 4 at 10) per long rest."
                    : "Second Wind: 1d10 + level as a Bonus Action, once per short rest.",
                "Action Surge: one extra Attack action per short rest (two uses from 17).",
                $"Indomitable: 1/2/3 uses at 9/13/17 reroll a failed save{(e2024 ? " with a bonus equal to the fighter level" : string.Empty)} " +
                "when the failure matters (a condition, damage that would drop the fighter, or a save to end stunned, paralyzed, " +
                "petrified, unconscious or incapacitated).",
                e2024
                    ? "Not modelled: Tactical Mind, Tactical Shift, Tactical Master, Studied Attacks."
                    : "Not modelled: Indomitable on death saves or on saves whose failure costs little.",
            ],
        };
    }

    /// <summary>
    /// <b>Barbarian</b>: a greataxe (1d12 slashing), Extra Attack at 5, always raging: Rage is entered with the Bonus Action
    /// in round 1 (a setup cost) and lasts the fight (a Rage lasts 10 rounds, and even 2 uses a day cover a day's fights
    /// one at a time), giving Rage Damage +2/+3/+4 at 1/9/16 on every Strength attack and Resistance to bludgeoning,
    /// piercing and slashing (three resistance modifiers). 2014: Brutal Critical adds 1/2/3 greataxe dice to a crit at
    /// 9/13/17. 2024: the greataxe's mastery is Cleave. Unarmored Defense (10 + Dex + Con) until medium armour is better
    /// (scale mail 15 at 5, half plate 16 at 11), no shield. Primal Champion at 20: Str and Con +4. <b>Reckless Attack</b>
    /// from 2 is a rate-1 DSL advantage source on the greataxe, so the closed form gives it every turn; the simulator's
    /// martial traits (<see cref="MartialTraits"/>) decide each turn whether it pays, give attackers Advantage after a
    /// reckless attack, gate the resistances on Rage, end Rage when the barbarian falls unconscious (2024 below 15: when it
    /// is incapacitated) and add 2024 Brutal Strike from 9 (Sundering Blow from 13, Staggering Blow from 17), which the
    /// closed form leaves out. Not modelled: Danger Sense, Relentless Rage, Feral Instinct, Rage's Strength-save
    /// Advantage, Forceful Blow and Hamstring Blow (they need a grid).
    /// </summary>
    internal static ArchetypeDefinition Barbarian(string edition)
    {
        var e2024 = edition == V.Editions.E2024;
        static int Attacks(int level) => level < 5 ? 1 : 2;
        var modifiers = new List<ModifierSpec>
        {
            new()
            {
                Kind = V.Kinds.BonusDamage,
                Name = "Rage",
                Amount = Lv.Steps((1, 2), (9, 3), (16, 4)),
                Setup = V.Setup.BonusAction,
            },
        };
        // Always-on in the DSL; the simulator gates them on Rage's setup (MartialTraits.Rage, C06).
        modifiers.AddRange(MartialTraits.RageTypes.Select(type => new ModifierSpec
        {
            Kind = V.Kinds.Resistance,
            Name = $"Rage ({type})",
            Type = type,
        }));

        // Rate 1, so the closed form gives every greataxe attack Advantage; the simulator's policy turns it off on a turn
        // when the enemies' Advantage would cost more (MartialTraits.RecklessSource).
        modifiers.Add(new ModifierSpec { Kind = V.Kinds.Advantage, Name = MartialTraits.RecklessAttack, Attacks = Both("Greataxe"), FromLevel = 2 });
        if (!e2024)
        {
            modifiers.Add(new ModifierSpec
            {
                Kind = V.Kinds.ExtraDamage,
                Name = "Brutal Critical",
                Dice = Lv.Steps((9, "1d12"), (13, "2d12"), (17, "3d12")),
                When = V.When.OnCrit,
                FromLevel = 9,
            });
        }

        return new ArchetypeDefinition
        {
            Name = "barbarian",
            Title = "Barbarian",
            Edition = edition,
            HitDie = 12,
            Position = SimulationValues.Positions.Front,
            Abilities = AbilityTrack.Standard(
                [V.Abilities.Str, V.Abilities.Con, V.Abilities.Dex, V.Abilities.Wis, V.Abilities.Cha, V.Abilities.Int],
                AbilityTrack.StandardAsiLevels(edition), [V.Abilities.Str, V.Abilities.Con], e2024 ? 25 : 24),
            Armor = new ArmorPlan(null, ArmorPlan.LightOrMedium, Shield: false, ArmorPlan.UnarmoredDefense(V.Abilities.Con)),
            SaveProficiencies = [V.Abilities.Str, V.Abilities.Con],
            Attacks = WeaponWithPlusOne(
                "Greataxe", "1d12", "slashing", V.Abilities.Str, [V.Properties.Melee, V.Properties.Heavy, V.Properties.TwoHanded], Attacks,
                mastery: e2024 ? V.Masteries.Cleave : null),
            Modifiers = modifiers,
            Routine = $"greataxe 1d12{(e2024 ? " with Cleave" : string.Empty)}, Extra Attack at 5, raging every fight " +
                      "(+2/+3/+4 damage at 1/9/16, resistance to bludgeoning, piercing, slashing while raging, from its first turn), " +
                      $"Reckless Attack when it pays (from 2){(e2024 ? ", Brutal Strike from 9" : ", Brutal Critical from 9")}",
            Notes =
            [
                "Rage: entered with the Bonus Action on its first turn (one Rage per fight; uses are not tracked). Its resistances work " +
                $"only while raging (from its first turn); Rage ends when the barbarian falls unconscious{(e2024 ? " (below 15: when it is incapacitated)" : string.Empty)} " +
                "and is entered again on its next turn.",
                "Reckless Attack: used on a turn when its Advantage is worth more than the Advantage enemies that can reach the barbarian " +
                "gain against it until its next turn (expected damage).",
                .. e2024
                    ? (IEnumerable<string>)
                    [
                        "Brutal Strike: on a reckless turn, one attack forgoes Advantage for +1d10 (2d10 from 17) when that pays; " +
                        "Sundering Blow from 13 (the next attack on the target by another creature gets +5), Staggering Blow too from 17 " +
                        "(Disadvantage on its next save).",
                    ]
                    : [],
                e2024
                    ? "Not modelled: Danger Sense, Relentless Rage, Feral Instinct, Rage's Strength-save Advantage, Forceful Blow, Hamstring Blow."
                    : "Not modelled: Danger Sense, Relentless Rage, Feral Instinct, Rage's Strength-save Advantage.",
            ],
        };
    }

    /// <summary>
    /// <b>Paladin</b>: a longsword (1d8 slashing) and a shield with the Dueling style (+2 damage from 2, when the fighting
    /// style is gained), Extra Attack at 5. Divine Smite from 2, 2d8 radiant +1d8 a slot level above 1st, from the
    /// half-caster slot pools (<see cref="SlotPlans"/>): the lowest slot whose dice kill the target, else the highest
    /// (2014: up to 4th, the 5d8 cap). 2014 on any melee hit while slots last (a feature, not a spell); 2024 the spell —
    /// once per turn, cast with the Bonus Action right after a hit — with one free cast a day (Paladin's Smite). The
    /// archetype casts nothing else. Improved Divine Smite / Radiant Strikes (+1d8 radiant per melee hit) at 11. Lay on
    /// Hands: the whole pool (5 × level) on one creature, 2014 an Action, 2024 a Bonus Action, once a day. 2024: Sap
    /// mastery. Heavy armour and shield: 18, 19 at 5, 20 at 11. Aura of Protection (from 6) adds the Cha modifier (min 1)
    /// to the paladin's own saves and, through <see cref="AllyBuffs"/>, to its line's (everyone's from 18). Str 17, Cha 15, Con 13 → Str 20 by 8, Cha 20 by 16
    /// (2014: Con 15 at 19). Cha before Con because the 2024 paladin's primary abilities are Strength and Charisma and
    /// the aura is the defence a fight against save effects measures: +3 at 6, +4 at 12, +5 at 16 (Con first would leave
    /// Cha 13 and the aura +1 at every level). The price is hit points: Con +1 per level (2014: +2 from 19), where Con
    /// second gave +2 rising to +5.
    /// </summary>
    internal static ArchetypeDefinition Paladin(string edition)
    {
        var e2024 = edition == V.Editions.E2024;
        static int Attacks(int level) => level < 5 ? 1 : 2;
        var smite = new ModifierSpec
        {
            Kind = V.Kinds.ExtraDamage,
            Name = "Divine Smite",
            Dice = Lv.Of("2d8"),
            Type = "radiant",
            When = e2024 ? V.When.FirstHitPerTurn : V.When.EveryHit,
            ActionCost = e2024 ? V.ActionCosts.BonusAction : null,
            Resource = Resource(2, l => SpellSlots.HalfTotal(l) + (e2024 ? 1 : 0), V.Rests.LongRest),
            FromLevel = 2,
        };

        return new ArchetypeDefinition
        {
            Name = "paladin",
            Title = "Paladin",
            Edition = edition,
            HitDie = 10,
            Position = SimulationValues.Positions.Front,
            Abilities = AbilityTrack.Standard(
                [V.Abilities.Str, V.Abilities.Cha, V.Abilities.Con, V.Abilities.Wis, V.Abilities.Dex, V.Abilities.Int], AbilityTrack.StandardAsiLevels(edition)),
            Armor = new ArmorPlan(Armor.ChainMail, ArmorPlan.Any, Shield: true),
            SaveProficiencies = [V.Abilities.Wis, V.Abilities.Cha],
            SaveBonus = (level, a) => level >= 6 ? Math.Max(1, a.Modifier(V.Abilities.Cha, level)) : 0,
            Attacks = WeaponWithPlusOne(
                "Longsword", "1d8", "slashing", V.Abilities.Str, [V.Properties.Melee, V.Properties.Versatile], Attacks,
                mastery: e2024 ? V.Masteries.Sap : null),
            Modifiers =
            [
                new ModifierSpec { Kind = V.Kinds.BonusDamage, Name = "Dueling", Amount = Lv.Of(2), FromLevel = 2 },
                smite,
                new ModifierSpec
                {
                    Kind = V.Kinds.ExtraDamage,
                    Name = e2024 ? "Radiant Strikes" : "Improved Divine Smite",
                    Dice = Lv.Of("1d8"),
                    Type = "radiant",
                    FromLevel = 11,
                },
                new ModifierSpec
                {
                    Kind = V.Kinds.Heal,
                    Name = "Lay on Hands",
                    Amount = Lv.ByLevel(1, 20, l => 5 * l),
                    ActionCost = e2024 ? V.ActionCosts.BonusAction : V.ActionCosts.Action,
                    Resource = Resource(Lv.Of(1), V.Rests.LongRest),
                },
            ],
            Routine = "longsword 1d8 and shield with Dueling from 2, Extra Attack at 5, Divine Smite from 2 " +
                      $"({(e2024 ? "once per turn with the Bonus Action, a free cast then slots" : "on any hit")}; the lowest slot that kills, else the highest" +
                      $"{(e2024 ? string.Empty : " up to 4th")}), +1d8 radiant per hit from 11, Lay on Hands",
            Notes =
            [
                e2024
                    ? "Divine Smite: the 2024 spell (Bonus Action after a hit, once per turn): one free cast, then a slot; 2d8 radiant, +1d8 a slot level above 1st."
                    : "Divine Smite: on any melee hit while slots last; 2d8 radiant, +1d8 a slot level above 1st, to 5d8 at a 4th-level slot.",
                "Lay on Hands: the whole pool (5 x level) in one use.",
                "Aura of Protection from 6: + Cha modifier (min 1) to saves for the paladin and its own line (front or back), everyone from 18; " +
                "a paladin keeps its own aura even beside a stronger one.",
                "Not modelled: other spells, Channel Divinity, Aura of Courage, Divine Health, Aura of Protection on death saves.",
            ],
        };
    }

    /// <summary>
    /// <b>Ranger</b>: a longbow (1d8 piercing, Dex) with Archery (+2 to hit from 2), Extra Attack at 5, and Hunter's Mark
    /// (+1d6 on every hit, Concentration) cast with the Bonus Action in round 1 (a setup cost), again if Concentration is
    /// lost: 2014 from 2 (the lowest slot), the weapon's damage type; 2024 from 1 (Favored Enemy's free casts, then the
    /// lowest slot; <see cref="SlotPlans"/>), Force, a d10 at 20 (Foe
    /// Slayer), and Advantage on every attack from 17 (Precise Hunter: the mark is up from the first attack). 2024: the
    /// longbow's mastery is Slow (no effect without a grid). Dex 17, Con 15, Wis 13. Armour: 2014 scale mail (16), 2024
    /// studded leather; then the best light or medium armour of the tier, no shield. Not modelled: other spells, Favored
    /// Enemy's 2014 benefits, Vanish, Feral Senses, 2014 Foe Slayer.
    /// </summary>
    internal static ArchetypeDefinition Ranger(string edition)
    {
        var e2024 = edition == V.Editions.E2024;
        static int Attacks(int level) => level < 5 ? 1 : 2;
        var modifiers = new List<ModifierSpec>
        {
            new() { Kind = V.Kinds.ToHit, Name = "Archery", Amount = Lv.Of(2), FromLevel = 2 },
            new()
            {
                Kind = V.Kinds.ExtraDamage,
                Name = "Hunter's Mark",
                Dice = e2024 ? Lv.Steps((1, "1d6"), (20, "1d10")) : Lv.Of("1d6"),
                Type = e2024 ? "force" : null,
                Concentration = true,
                Setup = V.Setup.BonusAction,
                FromLevel = e2024 ? 1 : 2,
            },
        };
        if (e2024)
        {
            modifiers.Add(new ModifierSpec { Kind = V.Kinds.Advantage, Name = "Precise Hunter", FromLevel = 17 });
        }

        return new ArchetypeDefinition
        {
            Name = "ranger",
            Title = "Ranger",
            Edition = edition,
            HitDie = 10,
            Position = SimulationValues.Positions.Back,
            Abilities = AbilityTrack.Standard(
                [V.Abilities.Dex, V.Abilities.Con, V.Abilities.Wis, V.Abilities.Str, V.Abilities.Int, V.Abilities.Cha], AbilityTrack.StandardAsiLevels(edition)),
            Armor = new ArmorPlan(e2024 ? Armor.StuddedLeather : Armor.ScaleMail, ArmorPlan.LightOrMedium, Shield: false),
            SaveProficiencies = [V.Abilities.Str, V.Abilities.Dex],
            Attacks = WeaponWithPlusOne(
                "Longbow", "1d8", "piercing", V.Abilities.Dex, [V.Properties.Ranged, V.Properties.Heavy, V.Properties.TwoHanded], Attacks,
                mastery: e2024 ? V.Masteries.Slow : null),
            Modifiers = modifiers,
            Routine = $"longbow 1d8 with Archery from 2, Extra Attack at 5, Hunter's Mark from {(e2024 ? "1 (free casts, then the lowest slot; d10 at 20, Advantage from 17)" : "2 (lowest slot)")}",
            Notes =
            [
                e2024
                    ? "Hunter's Mark: cast with the Bonus Action in round 1, kept all fight (Concentration); Favored Enemy's free casts first, then the lowest slot."
                    : "Hunter's Mark: cast with the Bonus Action in round 1 from the lowest slot, kept all fight (Concentration).",
                e2024
                    ? "Not modelled: other spells, Deft Explorer, Roving, Tireless, Relentless Hunter, Nature's Veil, Feral Senses."
                    : "Not modelled: other spells, Favored Enemy, Natural Explorer, Primeval Awareness, Vanish, Feral Senses, Foe Slayer.",
            ],
        };
    }

    /// <summary>
    /// <b>Rogue</b>: two-weapon melee with Sneak Attack (1d6 per two rogue levels, rounded up; once per turn on the first
    /// hit — the archetype assumes an ally beside the target every turn, which the DSL cannot check). 2014: a shortsword
    /// with the Attack action and an offhand shortsword with the Bonus Action (no ability modifier on its damage). 2024: a
    /// shortsword (Vex) and a scimitar made as part of the Attack action through Nick (so the offhand attack costs no
    /// Bonus Action), and Steady Aim from 3 (Bonus Action: Advantage on the turn's first attack; the rogue does not move).
    /// Dex 17, Con 15, Wis 13; ASIs 4, 8, 10, 12, 16 (+19 in 2014). Leather armour, studded leather from 5. Slippery
    /// Mind at 15 adds Wis saves (2024: Wis and Cha). Uncanny Dodge from 5 and Evasion from 7 are simulator traits
    /// (<see cref="MartialTraits"/>; the DSL has no defensive reactions or Evasion). Not modelled: Cunning Action, 2024
    /// Cunning Strike.
    /// </summary>
    internal static ArchetypeDefinition Rogue(string edition)
    {
        var e2024 = edition == V.Editions.E2024;
        IReadOnlyList<string> finesse = [V.Properties.Melee, V.Properties.Finesse, V.Properties.Light];
        var attacks = new List<AttackSpec>(WeaponWithPlusOne(
            "Shortsword", "1d6", "piercing", V.Abilities.Dex, finesse, _ => 1, mastery: e2024 ? V.Masteries.Vex : null));
        attacks.Add(new AttackSpec
        {
            Name = e2024 ? "Scimitar" : "Offhand Shortsword",
            Action = e2024 ? V.AttackActions.Action : V.AttackActions.BonusAction,
            ToHit = new ToHitSpec { Ability = V.Abilities.Dex },
            Damage = Lv.Of("1d6"),
            DamageType = e2024 ? "slashing" : "piercing",
            Properties = finesse,
            Offhand = true,
            Mastery = e2024 ? V.Masteries.Nick : null,
        });
        var modifiers = new List<ModifierSpec>
        {
            new()
            {
                Kind = V.Kinds.ExtraDamage,
                Name = "Sneak Attack",
                Dice = Lv.ByLevel(1, 20, l => $"{(l + 1) / 2}d6"),
                When = V.When.FirstHitPerTurn,
            },
        };
        if (e2024)
        {
            modifiers.Add(new ModifierSpec { Kind = V.Kinds.Advantage, Name = "Steady Aim", Attacks = Both("Shortsword"), FromLevel = 3 });
        }

        return new ArchetypeDefinition
        {
            Name = "rogue",
            Title = "Rogue",
            Edition = edition,
            HitDie = 8,
            Position = SimulationValues.Positions.Front,
            Abilities = AbilityTrack.Standard(
                [V.Abilities.Dex, V.Abilities.Con, V.Abilities.Wis, V.Abilities.Int, V.Abilities.Cha, V.Abilities.Str],
                e2024 ? [4, 8, 10, 12, 16] : [4, 8, 10, 12, 16, 19]),
            Armor = new ArmorPlan(Armor.Leather, ArmorPlan.LightOnly, Shield: false),
            SaveProficiencies = [V.Abilities.Dex, V.Abilities.Int],
            LaterSaveProficiencies = level => level < 15 ? [] : e2024 ? [V.Abilities.Wis, V.Abilities.Cha] : [V.Abilities.Wis],
            Attacks = attacks,
            Modifiers = modifiers,
            Routine = (e2024
                ? "shortsword (Vex) and scimitar (Nick) in the Attack action, Sneak Attack 1d6 per two levels (an ally always beside the target), Steady Aim from 3"
                : "shortsword and offhand shortsword (Bonus Action), Sneak Attack 1d6 per two levels (an ally always beside the target)") +
                ", Uncanny Dodge from 5, Evasion from 7",
            Notes =
            [
                "Sneak Attack: on the first hit each turn, assuming an ally is always beside the target.",
                e2024
                    ? "Steady Aim: Advantage on the first attack of every turn from 3 (the rogue stays put)."
                    : "No Advantage source: hiding in combat is left to the table.",
                "Uncanny Dodge: its reaction halves the first hit it takes after each of its turns, when it can see the attacker " +
                "and is not incapacitated or surprised.",
                e2024
                    ? "Not modelled: Cunning Action, Cunning Strike, Elusive, Stroke of Luck."
                    : "Not modelled: Cunning Action, Elusive, Stroke of Luck.",
            ],
        };
    }

    /// <summary>The 2014 monk's attack from level 6 (magical through Ki-Empowered Strikes; lane ANTI reads the name, A2.6).</summary>
    internal const string KiEmpoweredStrike = "Ki-Empowered Strike";

    /// <summary>
    /// <b>Monk</b>: Unarmed Strikes with the Martial Arts die (2014 d4/d6/d8/d10, 2024 d6/d8/d10/d12 at 1/5/11/17, Dex),
    /// Extra Attack at 5, a Bonus Action strike every turn (Martial Arts) or Flurry of Blows (two strikes, three from 10
    /// in 2024) for 1 ki/Focus Point, and Stunning Strike from 5 (Con save vs 8 + PB + Wis; once per turn, on the first
    /// hit, 1 point; 2014 stunned until the end of the monk's next turn, 2024 until the start of it). The points (= monk
    /// level from 2) are split, since the DSL has no shared pool: from 5 half (rounded down) go to Stunning Strike, the
    /// rest to Flurry. At 6 the strikes become magical (2014 Ki-Empowered Strikes) or Force (2024 Empowered Strikes), so
    /// the strike is two attacks split at 6 (as the +1 weapons split at 11). Unarmored Defense (10 + Dex + Wis); Dex 17,
    /// Wis 15, Con 13; 2024 Body and Mind at 20: Dex and Wis +4. All saves proficient from 14 (Diamond Soul /
    /// Disciplined Survivor). Evasion from 7 and Deflect Attacks (2024, from 3; any damage type from 13) or Deflect Missiles
    /// (2014, ranged weapon attacks) are simulator traits (<see cref="MartialTraits"/>; the 2024 redirect and the 2014
    /// catch-and-throw are not modelled). Not modelled: Patient Defense, Step of the Wind, 2014
    /// every-hit Stunning Strike attempts (the archetype tries once a turn), 2024 Stunning Strike's rider on a success.
    /// </summary>
    internal static ArchetypeDefinition Monk(string edition)
    {
        var e2024 = edition == V.Editions.E2024;
        const int EmpoweredLevel = 6;
        const string Strike = "Unarmed Strike";
        var empowered = e2024 ? "Empowered Strike" : KiEmpoweredStrike;
        string MartialArts(int level) => (e2024, level) switch
        {
            (true, < 5) => "1d6",
            (true, < 11) => "1d8",
            (true, < 17) => "1d10",
            (true, _) => "1d12",
            (false, < 5) => "1d4",
            (false, < 11) => "1d6",
            (false, < 17) => "1d8",
            _ => "1d10",
        };
        static int Stun(int level) => level < 5 ? 0 : level / 2;
        static int Flurry(int level) => level - Stun(level);

        IReadOnlyList<AttackSpec> attacks =
        [
            new AttackSpec
            {
                Name = Strike,
                Count = Lv.Steps((1, 1), (5, 2)),
                ToHit = new ToHitSpec { Ability = V.Abilities.Dex },
                Damage = Lv.ByLevel(1, EmpoweredLevel - 1, MartialArts),
                DamageType = "bludgeoning",
                Properties = [V.Properties.Melee],
                UntilLevel = EmpoweredLevel - 1,
            },
            new AttackSpec
            {
                Name = empowered,
                Count = Lv.Of(2),
                ToHit = new ToHitSpec { Ability = V.Abilities.Dex },
                Damage = Lv.ByLevel(EmpoweredLevel, 20, MartialArts),
                DamageType = e2024 ? "force" : "bludgeoning",
                Properties = e2024 ? [V.Properties.Melee] : [V.Properties.Melee, V.Properties.Magical],
                FromLevel = EmpoweredLevel,
            },
        ];

        var modifiers = new List<ModifierSpec>();
        foreach (var (attack, from, until) in new[] { (Strike, 1, EmpoweredLevel - 1), (empowered, EmpoweredLevel, 20) })
        {
            modifiers.Add(new ModifierSpec
            {
                Kind = V.Kinds.ExtraAttack,
                Name = "Martial Arts strike",
                Attack = attack,
                Action = V.ExtraAttackActions.BonusAction,
                FromLevel = from,
                UntilLevel = until,
            });
            modifiers.Add(new ModifierSpec
            {
                Kind = V.Kinds.ExtraAttack,
                Name = "Flurry of Blows",
                Attack = attack,
                Count = Lv.ByLevel(Math.Max(2, from), until, l => e2024 && l >= 10 ? 3 : 2),
                Action = V.ExtraAttackActions.BonusAction,
                Resource = Resource(Lv.ByLevel(Math.Max(2, from), until, Flurry), V.Rests.ShortRest),
                FromLevel = Math.Max(2, from),
                UntilLevel = until,
            });
        }

        modifiers.Add(new ModifierSpec
        {
            Kind = V.Kinds.ConditionOnHit,
            Name = "Stunning Strike",
            Condition = V.Conditions.Stunned,
            Ability = V.Abilities.Con,
            DcAbility = V.Abilities.Wis,
            When = V.When.FirstHitPerTurn,
            Resource = Resource(5, Stun, V.Rests.ShortRest),
            FromLevel = 5,
        });

        return new ArchetypeDefinition
        {
            Name = "monk",
            Title = "Monk",
            Edition = edition,
            HitDie = 8,
            Position = SimulationValues.Positions.Front,
            Abilities = AbilityTrack.Standard(
                [V.Abilities.Dex, V.Abilities.Wis, V.Abilities.Con, V.Abilities.Str, V.Abilities.Int, V.Abilities.Cha],
                AbilityTrack.StandardAsiLevels(edition), e2024 ? [V.Abilities.Dex, V.Abilities.Wis] : null, 25),
            Armor = new ArmorPlan(null, _ => false, Shield: false, ArmorPlan.UnarmoredDefense(V.Abilities.Wis)),
            SaveProficiencies = [V.Abilities.Str, V.Abilities.Dex],
            LaterSaveProficiencies = level => level >= 14 ? V.Abilities.All : [],
            Attacks = attacks,
            Modifiers = modifiers,
            Routine = $"Unarmed Strikes with the Martial Arts die ({(e2024 ? "d6-d12" : "d4-d10")}), Extra Attack at 5, a Bonus Action " +
                      $"strike or Flurry of Blows, Stunning Strike from 5, {(e2024 ? "Force" : "magical")} strikes from 6, Evasion from 7, " +
                      (e2024 ? "Deflect Attacks from 3 (any damage type from 13)" : "Deflect Missiles from 3 (ranged weapon attacks)"),
            Notes =
            [
                "Ki/Focus Points (= level from 2) are split: from 5 half go to Stunning Strike (once a turn), the rest to Flurry of Blows.",
                e2024
                    ? "Stunning Strike: stunned until the start of the monk's next turn; the rider on a successful save is not modelled."
                    : "Stunning Strike: tried once a turn (the rules allow every hit), stunned until the end of the monk's next turn.",
                e2024
                    ? "Not modelled: Patient Defense, Step of the Wind, Uncanny Metabolism, Self-Restoration, Superior Defense."
                    : "Not modelled: Patient Defense, Step of the Wind, Stillness of Mind, Empty Body.",
            ],
        };
    }
}
