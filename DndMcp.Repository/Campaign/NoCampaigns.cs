namespace DndMcp.Repository.Campaign;

/// <summary>
/// The answer every site gives when campaigns.db holds no campaign (simulator plan 1.1): the store's refusal, which every
/// campaign tool and <c>balance_simulate</c> (an encounter or a <c>character</c> entry) reaches through
/// <c>CampaignStore.Resolve</c>, the <c>campaign list</c> result, the <c>campaign://list</c> resource, a perspective read and
/// the prompts. One text, so the answers cannot drift apart.
///
/// <para>
/// <b>Why it names the tools that need no campaign.</b> A user asked an AI to "run the combat balance simulator for my
/// party"; the AI tried a <c>character</c> entry, got only "There are no campaigns yet. Create one …", and told the user
/// the simulator did not work. Nothing said that class archetypes run without a campaign. So the answer now says how to
/// create a campaign and, in the same breath, that fight odds, encounter difficulty and DPR need none, with an entry that
/// runs as given. The prefix "There are no campaigns yet" is quoted by the skill: keep it exactly.
/// </para>
/// </summary>
public static class NoCampaigns
{
    /// <summary>The sentence that says a simulation, an encounter's difficulty and a build's DPR need no campaign.</summary>
    public const string NeedNoCampaign =
        "Fight odds, encounter difficulty and DPR need no campaign: e.g. balance_simulate with {\"archetype\": \"fighter\", \"level\": 5} entries.";

    /// <summary>The refusal of a call that needs a campaign when there is none.</summary>
    public const string Message =
        "There are no campaigns yet. Create one with campaign {\"action\": \"create\", \"name\": \"…\", \"role\": \"player\" or \"dm\", " +
        "\"ruleset\": \"2024\"}. " + NeedNoCampaign;

    /// <summary>
    /// The <c>campaign list</c> answer (not an error): the same words, with every ruleset a campaign may take, since a model
    /// reading a list is choosing how to create one.
    /// </summary>
    public const string ListText =
        "There are no campaigns yet. Create one with campaign {\"action\": \"create\", \"name\": \"…\", \"role\": \"player\" or \"dm\", " +
        "\"ruleset\": \"2014\", \"2024\" or \"mixed\"}. " + NeedNoCampaign;
}
