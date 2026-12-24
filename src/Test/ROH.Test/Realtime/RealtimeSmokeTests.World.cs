using System.Net.WebSockets;

using MongoDB.Driver;

using ROH.Gateway.Realtime;
using ROH.Service.World.Building;
using ROH.StandardModels.Gameplay;
using ROH.StandardModels.World;

using Events = ROH.StandardModels.World.WorldActionEventTypes;

namespace ROH.Test.Realtime;

public partial class RealtimeSmokeTests
{
    private sealed class WorldSmoke(IMongoDatabase db, Guid owner, Guid visitor, CancellationToken token)
    {
        private sealed class TestClock : TimeProvider
        {
            public DateTimeOffset Now { get; set; } = new(2026, 12, 24, 0, 0, 0, TimeSpan.Zero);
            public override DateTimeOffset GetUtcNow() => Now;
        }

        private readonly TestClock _clock = new();
        private readonly WorldManifest _world = new("world", 1, 1, 42, 256, 1);
        private readonly PrefabCatalog _catalog = BuildingCatalog.CreateDevelopmentDefault().Prefabs;
        private readonly MongoBuildingStore _buildings = new(db);
        private readonly BuildingCommand _house = new(new("bcde70e8-ce05-4d57-959d-b2d38e213e28"),
            BuildingCommandType.Place, 0, "house_basic", null, 0, -1, 8, 0, 248, 0);
        private readonly BuildingCommand _wall = new(new("397841e7-e313-4637-9ea6-331362a470e7"),
            BuildingCommandType.Place, 1, "wall_modular", null, 0, -1, 14, 0, 248, 0);
        private readonly WorldAttackRequest _kill = new(new("200ace4e-be07-4123-a450-ba79e13cb83f"), "crawler");
        private readonly WorldQuestRequest _quest = new("quest_clear_scouts");

        public async Task<WorldActionHandler> InitializeAsync(RealtimeSessionRegistry sessions)
        {
            var options = new WorldActionsOptions
            {
                Enabled = true,
                WorldId = "world",
                PlayerCharacterIds = [owner.ToString(), visitor.ToString()],
                Claims = [new() { ClaimId = "home", OwnerCharacterId = owner.ToString(), MinZ = -32, MaxX = 32 }],
                Creatures =
                [
                    new() { Id = "crawler", X = -6, MaxHp = 10 },
                    new() { Id = "scout", X = -5, MaxHp = 10 },
                    new() { Id = "rejected", X = -100 },
                    new() { Id = "remote", X = 100 },
                    new() { Id = "contested", MaxHp = 10, XpReward = 0 }
                ]
            };
            var service = options.CreateService(db, _clock);
            await service.InitializeAsync(token);
            return new WorldActionHandler(service, sessions, 0, -1);
        }

        private async Task<WorldCombatResult> AttackAsync(WebSocket client, WorldAttackRequest attack)
        {
            await Send(client, Events.CombatAttack, attack, token);
            var result = await Receive<WorldCombatResult>(client, Events.CombatResult, token);
            Assert.Equal(attack.MutationId, result.MutationId);
            return result;
        }

        public async Task VerifyOutOfRangeAsync(WebSocket client, string target) =>
            Assert.Equal(CombatResultStatus.OutOfRange, (await AttackAsync(client, new(Guid.NewGuid(), target))).Status);

        private async Task<WorldCharacterState> StateAsync(WebSocket client)
        {
            await Send(client, Events.CharacterState, Array.Empty<int>(), token);
            var result = await Receive<WorldCharacterStateResult>(client, Events.CharacterStateResult, token);
            Assert.True(result.Success, result.Reason);
            return Assert.IsType<WorldCharacterState>(result.State);
        }

        private async Task ActionAsync<T>(WebSocket client, string action, T request, bool expected = true)
        {
            await Send(client, action, request, token);
            var status = await Receive<WorldActionStatus>(client, Events.ActionStatus, token);
            Assert.Equal(action, status.Action);
            Assert.Equal(expected, status.Success);
        }

        private async Task SyncPlotAsync(WebSocket client, ChunkReplica replica, ChunkStatus expected)
        {
            var request = new ChunkSyncRequest(Guid.NewGuid(), _world, 0, -1, replica.Revision);
            await Send(client, ChunkSandboxHandler.Sync, request, token);
            var page = await Receive<ChunkPage>(client, ChunkSandboxHandler.Page, token);
            Assert.Equal(expected, page.Status);
            var transfer = new ChunkTransfer(request.RequestId, replica, _world, 0, -1);
            Assert.Equal(expected == ChunkStatus.Unchanged ? ChunkApplyResult.Ignored : ChunkApplyResult.Applied,
                transfer.Accept(page.RequestId, page.FromRevision, page.Revision, page.Offset, page.Total, page.Objects));
        }

        public async Task<ChunkReplica> VerifyPlotAsync(WebSocket client)
        {
            var replica = new ChunkReplica(_world, _catalog, 0, -1);
            await SyncPlotAsync(client, replica, ChunkStatus.Snapshot);
            Assert.Equal(2, replica.Revision);
            var loader = new SmokeChunkLoader(_world, _catalog, 0, -1);
            loader.Load(replica);
            Assert.Contains(("house_basic", 8d, 0d, -8d), loader.Visible);
            Assert.Contains(("wall_modular", 14d, 0d, -8d), loader.Visible);
            loader.Unload();
            return replica;
        }

        public async Task PlayAsync(WebSocket first, WebSocket second)
        {
            // Privileged events are ignored. A forged extra actor field must fail closed.
            await Send(first, Events.ArchitectApply, new[] { true }, token);
            await ActionAsync(first, Events.CombatAttack, new[] { "invalid", "crawler", visitor.ToString() }, false);
            await ActionAsync(first, Events.CharacterState, new[] { visitor.ToString() }, false);
            await ActionAsync(first, Events.BuildingExecute, new string('a', 1025), false);
            var visitorView = new ChunkReplica(_world, _catalog, 0, -1);
            await SyncPlotAsync(second, visitorView, ChunkStatus.Snapshot);
            Assert.Equal(0, visitorView.Revision);
            await Send(second, Events.BuildingExecute, _house, token);
            Assert.Equal(BuildingStatus.ProtectedZone,
                (await Receive<WorldBuildingReceipt>(second, Events.BuildingReceipt, token)).Status);
            await Send(first, Events.BuildingPreview, _house, token);
            var preview = await Receive<WorldBuildingPreview>(first, Events.BuildingPreviewResult, token);
            Assert.True(preview.Approved, preview.Reason);
            Assert.Equal(500, await _buildings.GetBalanceAsync(owner, "world", "wood", token));
            await Send(first, Events.BuildingExecute, _house, token);
            var receipt = await Receive<WorldBuildingReceipt>(first, Events.BuildingReceipt, token);
            Assert.Equal(BuildingStatus.Applied, receipt.Status);
            Assert.Equal(1, receipt.Revision);
            Assert.Contains(receipt.ChargedResources, cost => cost.ResourceId == "wood" && cost.Amount == 20);

            await SyncPlotAsync(second, visitorView, ChunkStatus.Delta);
            var loader = new SmokeChunkLoader(_world, _catalog, 0, -1);
            loader.Load(visitorView);
            Assert.Equal(("house_basic", 8d, 0d, -8d), Assert.Single(loader.Visible));

            await Send(first, Events.BuildingExecute, _wall, token);
            var wall = await Receive<WorldBuildingReceipt>(first, Events.BuildingReceipt, token);
            Assert.Equal(BuildingStatus.Applied, wall.Status);
            Assert.Equal(2, wall.Revision);
            await SyncPlotAsync(second, visitorView, ChunkStatus.Delta);
            loader.Load(visitorView);
            Assert.Equal(2, loader.Spawns);
            Assert.Contains(("wall_modular", 14d, 0d, -8d), loader.Visible);
            await SyncPlotAsync(second, visitorView, ChunkStatus.Unchanged);
            var ownerView = await VerifyPlotAsync(first);
            Assert.True(ownerView.Objects.Keys.ToHashSet().SetEquals(visitorView.Objects.Keys));
            Assert.Contains(Guid.Parse(receipt.StructureId!), visitorView.Objects.Keys);
            Assert.Contains(Guid.Parse(wall.StructureId!), visitorView.Objects.Keys);
            loader.Unload();

            await ActionAsync(first, Events.AcceptQuest, _quest);
            var kill = await AttackAsync(first, _kill);
            Assert.Equal(CombatResultStatus.Defeated, kill.Status);
            Assert.Equal(50, kill.XpAwarded);
            Assert.Equal(CombatResultStatus.Denied, (await AttackAsync(second, _kill)).Status);
            Assert.Empty((await StateAsync(second)).Inventory);
            await ActionAsync(first, Events.EquipItem, new WorldItemRequest("blade_iron"));
            Assert.Equal(CombatResultStatus.Cooldown, (await AttackAsync(first, new(Guid.NewGuid(), "scout"))).Status);
            _clock.Now = _clock.Now.AddSeconds(1);
            Assert.True((await AttackAsync(first, new(Guid.NewGuid(), "scout"))).LeveledUp);
            await ActionAsync(first, Events.TurnInQuest, _quest);
            await ActionAsync(first, Events.TurnInQuest, _quest, false);

            _clock.Now = _clock.Now.AddSeconds(1);
            var race = await Task.WhenAll(AttackAsync(first, new(Guid.NewGuid(), "contested")),
                AttackAsync(second, new(Guid.NewGuid(), "contested")));
            Assert.Single(race, r => r.Status == CombatResultStatus.Defeated);
            Assert.Single(race, r => r.Status == CombatResultStatus.TargetDead);
            // The winner also has a persisted cooldown when reconnecting.
            _clock.Now = _clock.Now.AddSeconds(1);
        }

        public async Task VerifyRespawnAfterRestartAsync(WebSocket first, WebSocket second)
        {
            // The first kill was at t=0. The server clock is recreated at t=0.
            _clock.Now = _clock.Now.AddMilliseconds(9999);
            Assert.Equal(CombatResultStatus.TargetDead,
                (await AttackAsync(first, new(Guid.NewGuid(), "crawler"))).Status);
            _clock.Now = _clock.Now.AddMilliseconds(1);
            Assert.Equal(CombatResultStatus.Replayed, (await AttackAsync(first, _kill)).Status);
            Assert.Equal(CombatResultStatus.Defeated,
                (await AttackAsync(first, new(Guid.NewGuid(), "crawler"))).Status);
            var state = await StateAsync(first);
            Assert.Equal((2, 130), (state.Level, state.Xp));
            Assert.Equal(QuestStatus.Completed, Assert.Single(state.Quests).Status);

            // Both clients are in range of the target killed at t=2.
            _clock.Now = _clock.Now.AddSeconds(2);
            var race = await Task.WhenAll(AttackAsync(first, new(Guid.NewGuid(), "contested")),
                AttackAsync(second, new(Guid.NewGuid(), "contested")));
            Assert.Single(race, r => r.Status == CombatResultStatus.Defeated);
            Assert.Single(race, r => r.Status == CombatResultStatus.TargetDead);
        }

        public async Task VerifyPersistedAsync(WebSocket client)
        {
            await Send(client, Events.BuildingExecute, _house, token);
            var replay = await Receive<WorldBuildingReceipt>(client, Events.BuildingReceipt, token);
            Assert.Equal(BuildingStatus.Replayed, replay.Status);
            var replica = await VerifyPlotAsync(client);
            Assert.Equal("house_basic", replica.Objects[Guid.Parse(replay.StructureId!)].PrefabId);
            await Send(client, Events.BuildingExecute, _wall, token);
            var wall = await Receive<WorldBuildingReceipt>(client, Events.BuildingReceipt, token);
            Assert.Equal(BuildingStatus.Replayed, wall.Status);
            Assert.Equal("wall_modular", replica.Objects[Guid.Parse(wall.StructureId!)].PrefabId);
            Assert.Equal(476, await _buildings.GetBalanceAsync(owner, "world", "wood", token));
            Assert.Equal(484, await _buildings.GetBalanceAsync(owner, "world", "stone", token));
            var combat = await AttackAsync(client, _kill);
            Assert.Equal(CombatResultStatus.Replayed, combat.Status);
            Assert.Contains(combat.Loot, drop => drop.ItemId == "blade_iron");
            var state = await StateAsync(client);
            Assert.Equal((owner, "world", 2, 80), (state.CharacterId, state.WorldId, state.Level, state.Xp));
            Assert.Equal("blade_iron", state.EquippedWeaponId);
            Assert.Equal(QuestStatus.Completed, Assert.Single(state.Quests).Status);
            Assert.Contains(state.Inventory, stack => stack.ItemId == "token_hunt" && stack.Quantity == 3);
        }
    }
}
