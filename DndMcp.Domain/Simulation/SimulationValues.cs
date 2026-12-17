using DndMcp.Domain.Features;

namespace DndMcp.Domain.Simulation;

/// <summary>
/// Every wire value of <c>balance_simulate</c>'s own arguments (positions, targeting and healing policies, surprise,
/// enemy HP), as string constants grouped by the field that takes them, each with a <see cref="DslValueSet"/> so the model's
/// spelling is matched the way the build DSL's is ("Focus Fire", "focus-fire" and "focus_fire" are one value).
///
/// <para>
/// <b>Strings, not enums</b>, as in <see cref="DslValues"/>: results echo them ("policies: enemies spread — …"), and from
/// Phase 7 a prepared encounter stores them. Add values; never rename one.
/// </para>
/// </summary>
public static class SimulationValues
{
    /// <summary>Which line of its side a combatant stands in (there is no grid; see <see cref="Simulator"/>).</summary>
    public static class Positions
    {
        /// <summary>Engaged in melee: melee attacks can reach it while it stands.</summary>
        public const string Front = "front";

        /// <summary>Behind the front line: melee attacks reach it only when its side has no standing front-liner (or the attacker flies).</summary>
        public const string Back = "back";

        public static readonly DslValueSet Set = new("position", [Front, Back]);
    }

    /// <summary>Who a side attacks (<see cref="PolicySpec"/>).</summary>
    public static class Targeting
    {
        /// <summary>The reachable enemy with the lowest current HP (ties: lowest max HP, then listing order).</summary>
        public const string FocusFire = "focus_fire";

        /// <summary>A reachable enemy chosen uniformly at random for each attack.</summary>
        public const string Spread = "spread";

        /// <summary>The reachable enemy with the highest expected damage per round (computed once per run).</summary>
        public const string Threat = "threat";

        /// <summary>Enemies that can heal first, then spread.</summary>
        public const string HealerFirst = "healer_first";

        /// <summary>Concentrating enemies first, then spread.</summary>
        public const string BreakConcentration = "break_concentration";

        /// <summary>The choices, for either side and for a single creature.</summary>
        public static readonly DslValueSet Set = new("targeting policy", [FocusFire, Spread, Threat, HealerFirst, BreakConcentration]);

        /// <summary>One line per policy for the assumptions a result lists.</summary>
        public static string Meaning(string policy) => policy switch
        {
            FocusFire => "the reachable enemy with the lowest current HP",
            Spread => "a reachable enemy at random for each attack",
            Threat => "the reachable enemy with the highest expected damage per round",
            HealerFirst => "enemies that can heal first, then at random",
            BreakConcentration => "concentrating enemies first, then at random",
            _ => policy,
        };

        /// <summary>
        /// The enemies' policy the sensitivity pass runs (Stage 2 item 2.8, D6): focus_fire, the policy that most often
        /// swings a fight (12 Goblin Warriors against a level 3 party win 48% spread, 18% focus fire), or spread when the
        /// run already used focus_fire.
        /// </summary>
        public static string SensitivityPolicy(string enemyPolicy) => enemyPolicy == FocusFire ? Spread : FocusFire;
    }

    /// <summary>When a creature with Legendary Resistance turns a failed save into a success.</summary>
    public static class LegendaryResistance
    {
        /// <summary>
        /// When the failed save would impose a condition that matters, or its damage would drop the creature to 0 HP, or (2024)
        /// it would let Counterspell stop the creature's spell of 3rd level or higher (S2-D6).
        /// </summary>
        public const string Conditions = "conditions";

        /// <summary>On every failed save while uses last.</summary>
        public const string Always = "always";

        /// <summary>Never (the uses are ignored).</summary>
        public const string Never = "never";

        public static readonly DslValueSet Set = new("legendary resistance policy", [Conditions, Always, Never]);

        /// <param name="counters">
        /// A 2024 fight where a creature with Legendary Resistance casts a spell of 3rd level or higher and its opponents can
        /// counter it: the default's Counterspell clause is said then. Elsewhere the text stays as it was, since the report
        /// that carries it is hashed by the goldens.
        /// </param>
        public static string Meaning(string policy, bool counters = false) => policy switch
        {
            Conditions when counters => "spent when a failed save would impose a condition, drop it to 0 HP or counter its spell of 3rd level or higher",
            Conditions => "spent when a failed save would impose a condition or drop it to 0 HP",
            Always => "spent on every failed save while uses last",
            Never => "never spent",
            _ => policy,
        };
    }

    /// <summary>When a build with a heal uses it.</summary>
    public static class Healing
    {
        /// <summary>Heal only allies at 0 HP (dying). A self-only heal (Second Wind) is used at half HP or less.</summary>
        public const string Downed = "downed";

        /// <summary>Heal allies (and itself) at half HP or less, the lowest first.</summary>
        public const string BelowHalf = "below_half";

        /// <summary>Never heal.</summary>
        public const string Never = "never";

        public static readonly DslValueSet Set = new("healing policy", [Downed, BelowHalf, Never]);

        public static string Meaning(string policy) => policy switch
        {
            Downed => "heals only allies at 0 HP (a self-only heal at half HP or less)",
            BelowHalf => "heals allies at half HP or less, the lowest first",
            Never => "never heals",
            _ => policy,
        };
    }

    /// <summary>Who is surprised when the fight starts.</summary>
    public static class Surprise
    {
        public const string None = "none";

        /// <summary>The party is surprised.</summary>
        public const string Party = "party";

        /// <summary>The enemies are surprised.</summary>
        public const string Enemies = "enemies";

        public static readonly DslValueSet Set = new("surprise", [None, Party, Enemies]);
    }

    /// <summary>How monsters' hit points are set at the start of each fight.</summary>
    public static class EnemyHp
    {
        /// <summary>The stat block's average.</summary>
        public const string Average = "average";

        /// <summary>Rolled from the hit dice each fight (at least 1).</summary>
        public const string Roll = "roll";

        public static readonly DslValueSet Set = new("enemy_hp", [Average, Roll]);
    }

    /// <summary>
    /// The party archetypes' weapons (<c>magic_weapons</c>, Stage 2 item 2.6): the default keeps the +1 weapon from level 11;
    /// the others give every weapon archetype the same weapon at every level. Builds, monsters and enemy archetypes keep
    /// their own (<see cref="Archetypes.MagicWeapons"/>).
    /// </summary>
    public static class MagicWeapons
    {
        /// <summary>The default: a mundane weapon to level 10, a +1 weapon from 11.</summary>
        public const string ByLevel = "by_level";

        /// <summary>A mundane weapon at every level.</summary>
        public const string None = "none";

        /// <summary>A +1 weapon from level 1.</summary>
        public const string Plus1 = "+1";

        /// <summary>A +2 weapon from level 1.</summary>
        public const string Plus2 = "+2";

        /// <summary>A +3 weapon from level 1.</summary>
        public const string Plus3 = "+3";

        public static readonly DslValueSet Set = new("magic weapons value", [ByLevel, None, Plus1, Plus2, Plus3]);

        /// <summary>The weapon's bonus under a canonical value other than <see cref="ByLevel"/>: 0 for none, else 1-3.</summary>
        public static int Bonus(string plan) => plan switch
        {
            Plus1 => 1,
            Plus2 => 2,
            Plus3 => 3,
            _ => 0,
        };

        // Words models send for a value, by key (DslValueSet's: lower case, no spaces, hyphens or underscores): suggested
        // in the refusal, never accepted (Stage 1 decision D2b). Bare numbers and "plus N" are +N; a bonus past +3 is +3.
        private static readonly IReadOnlyDictionary<string, string> Synonyms = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["1"] = Plus1, ["2"] = Plus2, ["3"] = Plus3, ["plus1"] = Plus1, ["plus2"] = Plus2, ["plus3"] = Plus3,
            ["+1weapon"] = Plus1, ["+2weapon"] = Plus2, ["+3weapon"] = Plus3,
            ["4"] = Plus3, ["+4"] = Plus3, ["5"] = Plus3, ["+5"] = Plus3, ["plus4"] = Plus3, ["plus5"] = Plus3,
            ["0"] = None, ["+0"] = None, ["no"] = None, ["false"] = None, ["off"] = None, ["mundane"] = None, ["nonmagical"] = None,
            ["nomagic"] = None, ["nomagicweapons"] = None,
            ["default"] = ByLevel, ["level"] = ByLevel, ["bylvl"] = ByLevel, ["auto"] = ByLevel, ["standard"] = ByLevel, ["dmg"] = ByLevel,
        };

        /// <summary>
        /// The refusal of a value that is not one: <c>magic_weapons "1" is not a value; give one of "by_level", "none", "+1",
        /// "+2", "+3" (did you mean "+1"?).</c> The suggestion comes from the words models use, else the nearest value by
        /// edit distance, as every other value of this tool is suggested.
        /// </summary>
        public static string Refusal(string text)
        {
            var inner = (SimulationInput.Unquote(text) ?? text).Trim();
            var key = DslValueSet.Key(inner);

            // A minus sign is a penalty, not a hyphen: "-1" suggests nothing (the key drops hyphens, which would make it "+1").
            var suggestion = inner.StartsWith('-') || key.Length == 0 ? null
                : Synonyms.TryGetValue(key, out var synonym) ? synonym
                : SimulationInput.Nearest(Set.Values, key);
            var echoed = text.Contains('"', StringComparison.Ordinal) ? $"'{DslText.Echo(text)}'" : $"\"{DslText.Echo(text)}\"";
            return $"magic_weapons {echoed} is not a value; give one of {string.Join(", ", Set.Values.Select(v => $"\"{v}\""))}" +
                   $"{(suggestion is null ? string.Empty : $" (did you mean \"{suggestion}\"?)")}.";
        }
    }

    /// <summary>How one fight ended.</summary>
    public static class Outcomes
    {
        /// <summary>Every enemy is at 0 HP (or dead) while a party member still stands.</summary>
        public const string PartyWins = "party_wins";

        /// <summary>Every party member is at 0 HP: dying, stable or dead.</summary>
        public const string PartyDefeated = "party_defeated";

        /// <summary>The round cap came first.</summary>
        public const string Draw = "draw";
    }
}
