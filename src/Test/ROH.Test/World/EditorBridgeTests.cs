using System.Text.Json;
using ROH.Service.World.Bridge;
using ROH.StandardModels.World;
using Xunit;

namespace ROH.Test.World;

public sealed class EditorBridgeTests
{
    private static PrefabCatalog Catalog() => new(1,
    [
        new PrefabDefinition("house_basic", 8f, 5f, 8f),
        new PrefabDefinition("wall_modular", 4f, 3f, 1f)
    ]);

    private static Dictionary<string, JsonElement> Args(object payload)
    {
        string json = JsonSerializer.Serialize(payload);
        return JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;
    }

    [Fact]
    public async Task ScopeSeparation_HidesAndDeniesDeveloperToolsFromRuntimeNpc()
    {
        var bridge = EditorBridgeDispatcher.CreateStandardBridge(Catalog());

        Assert.DoesNotContain(bridge.Catalog(BridgeCallerScope.RuntimeNpc), t => t.Name == "scene.save");
        Assert.Contains(bridge.Catalog(BridgeCallerScope.Developer), t => t.Name == "scene.save");

        var denied = await bridge.DispatchAsync(new BridgeToolRequest(
            "scene.save", BridgeCallerScope.RuntimeNpc, DryRun: false, "req-1", Args(new { sceneName = "MainWorld" })), CancellationToken.None);
        Assert.Equal(BridgeStatus.Denied, denied.Status);

        var allowed = await bridge.DispatchAsync(new BridgeToolRequest(
            "scene.save", BridgeCallerScope.Developer, DryRun: true, "req-2", Args(new { sceneName = "MainWorld" })), CancellationToken.None);
        Assert.Equal(BridgeStatus.DryRunPreview, allowed.Status);
    }

    [Fact]
    public async Task StrictValidation_RejectsUnknownToolsExtraParamsPathTraversalUnknownAssetsAndBounds()
    {
        var bridge = EditorBridgeDispatcher.CreateStandardBridge(Catalog());

        Assert.Equal(BridgeStatus.UnknownTool, (await bridge.DispatchAsync(
            new BridgeToolRequest("shell.exec", BridgeCallerScope.Developer, false, "r1", Args(new { cmd = "ls" })), CancellationToken.None)).Status);

        Assert.Equal(BridgeStatus.InvalidSchema, (await bridge.DispatchAsync(
            new BridgeToolRequest("terrain.inspect", BridgeCallerScope.RuntimeNpc, false, "r2", Args(new { chunkX = 0, chunkZ = 0, extra = 1 })), CancellationToken.None)).Status);

        Assert.Equal(BridgeStatus.PathRejected, (await bridge.DispatchAsync(
            new BridgeToolRequest("region.inspect", BridgeCallerScope.RuntimeNpc, false, "r3", Args(new { regionId = "../secret" })), CancellationToken.None)).Status);

        Assert.Equal(BridgeStatus.UnknownAsset, (await bridge.DispatchAsync(
            new BridgeToolRequest("prefab.place", BridgeCallerScope.RuntimeNpc, true, "r4", Args(new { prefabId = "dragon_boss", chunkX = 0, chunkZ = 0, localX = 10, localZ = 10 })), CancellationToken.None)).Status);

        Assert.Equal(BridgeStatus.OutOfRange, (await bridge.DispatchAsync(
            new BridgeToolRequest("terrain.inspect", BridgeCallerScope.RuntimeNpc, false, "r5", Args(new { chunkX = 999999, chunkZ = 0 })), CancellationToken.None)).Status);

        Assert.Equal(5, bridge.AuditLog.Count);
    }

    [Fact]
    public async Task DryRunApplyAndRollback_WorkWithAuditTrail()
    {
        var state = new List<string>();
        var bridge = EditorBridgeDispatcher.CreateStandardBridge(
            Catalog(),
            mutationHandler: (_, args, _) =>
            {
                state.Add($"{args["prefabId"]}@{args["chunkX"]},{args["chunkZ"]}");
                return Task.FromResult(new BridgeToolResponse("m", "prefab.place", BridgeStatus.Ok, "Applied.", false));
            },
            rollbackHandler: () =>
            {
                if (state.Count == 0)
                    return Task.FromResult(new BridgeToolResponse("rb", "world.rollback", BridgeStatus.NothingToRollback, "Empty.", false));
                state.RemoveAt(state.Count - 1);
                return Task.FromResult(new BridgeToolResponse("rb", "world.rollback", BridgeStatus.Ok, "Rolled back.", false));
            });

        var dry = await bridge.DispatchAsync(new BridgeToolRequest(
            "prefab.place", BridgeCallerScope.RuntimeNpc, DryRun: true, "d1",
            Args(new { prefabId = "house_basic", chunkX = 0, chunkZ = 0, localX = 20, localZ = 20 })), CancellationToken.None);
        Assert.Equal(BridgeStatus.DryRunPreview, dry.Status);
        Assert.Empty(state);

        var applied = await bridge.DispatchAsync(new BridgeToolRequest(
            "prefab.place", BridgeCallerScope.RuntimeNpc, DryRun: false, "a1",
            Args(new { prefabId = "house_basic", chunkX = 0, chunkZ = 0, localX = 20, localZ = 20 })), CancellationToken.None);
        Assert.Equal(BridgeStatus.Ok, applied.Status);
        Assert.Single(state);

        var rb = await bridge.DispatchAsync(new BridgeToolRequest(
            "world.rollback", BridgeCallerScope.Developer, DryRun: false, "rb1", []), CancellationToken.None);
        Assert.Equal(BridgeStatus.Ok, rb.Status);
        Assert.Empty(state);

        Assert.Equal(3, bridge.AuditLog.Count);
    }
}
