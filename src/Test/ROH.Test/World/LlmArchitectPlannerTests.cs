using ROH.Service.World.Architect;
using ROH.Service.World.Building;
using Xunit;

namespace ROH.Test.World;

public sealed class LlmArchitectPlannerTests
{
    private sealed class FakeModelClient(Func<CancellationToken, Task<string>> handler) : IArchitectModelClient
    {
        public string ModelId => "fake-local";
        public int Calls { get; private set; }

        public Task<string> CompleteJsonAsync(string prompt, ArchitectModelOptions options, CancellationToken token)
        {
            Calls++;
            return handler(token);
        }
    }

    [Fact]
    public async Task DisabledOrFailingOrInvalidModel_AlwaysFallsBackDeterministically()
    {
        var catalog = BuildingCatalog.CreateDevelopmentDefault(1).Prefabs;
        var profile = ArchitectProfile.DemonDefault();
        var objective = new ArchitectObjective("llm-test", 42, "roh-alpha", 0, 0, 80, 80, 2, false, true);
        var architectId = Guid.NewGuid();
        var fallback = new DeterministicArchitectPlanner();

        // Disabled: model is never called.
        var neverCalled = new FakeModelClient(_ => Task.FromResult("{}"));
        var disabled = new LlmArchitectPlanner(neverCalled, fallback, catalog, new ArchitectModelOptions { Enabled = false });
        var p0 = await disabled.PlanAsync(architectId, profile, objective, CancellationToken.None);
        Assert.Equal(0, neverCalled.Calls);
        Assert.Equal(fallback.ProviderName, p0.Provider);
        Assert.Equal(1, disabled.FallbackCount);

        // Malformed JSON -> fallback.
        var badJson = new FakeModelClient(_ => Task.FromResult("not json {{{"));
        var plannerBad = new LlmArchitectPlanner(badJson, fallback, catalog, new ArchitectModelOptions { Enabled = true, MaxRetries = 0 });
        var p1 = await plannerBad.PlanAsync(architectId, profile, objective, CancellationToken.None);
        Assert.Equal(fallback.ProviderName, p1.Provider);
        Assert.Contains("malformed", plannerBad.LastFallbackReason, StringComparison.OrdinalIgnoreCase);

        // Unknown prefab ID -> fallback.
        var badAsset = new FakeModelClient(_ => Task.FromResult("""{"steps":[{"prefabId":"unapproved_dragon","localX":50,"localZ":50,"rotationDegrees":0}]}"""));
        var plannerAsset = new LlmArchitectPlanner(badAsset, fallback, catalog, new ArchitectModelOptions { Enabled = true, MaxRetries = 0 });
        var p2 = await plannerAsset.PlanAsync(architectId, profile, objective, CancellationToken.None);
        Assert.Equal(fallback.ProviderName, p2.Provider);
        Assert.Contains("Unapproved", plannerAsset.LastFallbackReason, StringComparison.OrdinalIgnoreCase);

        // Timeout -> fallback.
        var slow = new FakeModelClient(async ct => { await Task.Delay(5000, ct); return "{}"; });
        var plannerSlow = new LlmArchitectPlanner(slow, fallback, catalog, new ArchitectModelOptions { Enabled = true, Timeout = TimeSpan.FromMilliseconds(40), MaxRetries = 0 });
        var p3 = await plannerSlow.PlanAsync(architectId, profile, objective, CancellationToken.None);
        Assert.Equal(fallback.ProviderName, p3.Provider);
        Assert.Contains("timed out", plannerSlow.LastFallbackReason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ValidModelOutput_IsAcceptedWithinHourlyBudget()
    {
        var catalog = BuildingCatalog.CreateDevelopmentDefault(1).Prefabs;
        var profile = ArchitectProfile.DemonDefault();
        var objective = new ArchitectObjective("llm-ok", 7, "roh-alpha", 0, 0, 80, 80, 1, false, true);
        var architectId = Guid.NewGuid();
        var fallback = new DeterministicArchitectPlanner();

        var good = new FakeModelClient(_ => Task.FromResult("""{"steps":[{"prefabId":"brazier_obsidian","localX":80,"localZ":80,"rotationDegrees":0,"rationale":"Central beacon"}]}"""));
        var planner = new LlmArchitectPlanner(good, fallback, catalog, new ArchitectModelOptions { Enabled = true, MaxCallsPerHour = 1 });

        var first = await planner.PlanAsync(architectId, profile, objective, CancellationToken.None);
        Assert.Equal("llm:fake-local", first.Provider);
        Assert.Single(first.Steps);
        Assert.Equal(1, planner.AcceptedModelPlans);

        // Second call hits hourly budget and falls back cleanly without calling model again.
        var second = await planner.PlanAsync(architectId, profile, objective, CancellationToken.None);
        Assert.Equal(fallback.ProviderName, second.Provider);
        Assert.Equal(1, good.Calls);
        Assert.Equal(1, planner.FallbackCount);
    }
}
