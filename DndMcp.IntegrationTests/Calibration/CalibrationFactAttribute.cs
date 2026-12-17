using Xunit;

namespace DndMcp.IntegrationTests.Calibration;

/// <summary>
/// A <c>[Fact]</c> that runs only when <c>DND_MCP_CALIBRATE</c> is set (any value; <c>update</c> also writes a new snapshot),
/// the pattern of <c>SiblingRepoFactAttribute</c>: the full calibration battery costs about half a minute of every core,
/// too much for every <c>dotnet test</c>, and the always-on smoke test already guards the cells that move first
/// (Stage 2 contract 7.1, S2-D4).
/// </summary>
public sealed class CalibrationFactAttribute : FactAttribute
{
    public const string Variable = "DND_MCP_CALIBRATE";

    public CalibrationFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(Variable)))
        {
            Skip = $"The full calibration battery runs only with {Variable} set: " +
                   $"{Variable}=1 dotnet test DndMcp.IntegrationTests -c Release -nodeReuse:false --filter Category=Calibration";
        }
    }

    /// <summary>True when the run should also write snapshot.new.json and calibration-moves.md to the test output.</summary>
    public static bool Update => string.Equals(Environment.GetEnvironmentVariable(Variable), "update", StringComparison.OrdinalIgnoreCase);
}
