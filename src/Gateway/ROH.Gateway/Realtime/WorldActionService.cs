using ROH.Service.World.Architect;
using ROH.Service.World.Building;
using ROH.Service.World.Gameplay;
using ROH.Service.World.State;
using ROH.StandardModels.Gameplay;
using ROH.StandardModels.World;

namespace ROH.Gateway.Realtime;

// Server-authoritative application boundary for the opt-in World.* protocol.
// Identity, world and actor position always come from the authenticated socket,
// never from client-supplied actor/owner/damage/resource fields.
public sealed class WorldActionService
{
    private const string DevelopmentGrantOperation = "world-actions-dev-start-v1";
    private readonly WorldActionsOptions _options;
    private readonly WorldManifest _world;
    private readonly IBuildingStore _buildingStore;
    private readonly BuildingPipeline _building;
    private readonly BuildingCatalog _catalog;
    private readonly IGameplayStore _gameplayStore;
    private readonly GameplayEngine _gameplay;
    private readonly TerrainSandbox? _terrain;
    private readonly DeterministicArchitectPlanner _planner;
    private readonly ArchitectExecutor _architect;
    private readonly HashSet<Guid> _admins;
    private readonly HashSet<Guid> _players;
    private readonly ResourceAmount[] _startingResources;

    public WorldManifest World => _world;
    public TerrainSandbox? Terrain => _terrain;

    public WorldActionService(WorldActionsOptions options, IBuildingStore buildingStore,
        IGameplayStore gameplayStore, TerrainSandbox? terrain = null, TimeProvider? clock = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _options.Validate();
        _world = new WorldManifest(options.WorldId, options.BaseVersion, options.GeneratorVersion,
            options.Seed, options.ChunkSizeMeters, options.CatalogVersion);
        _buildingStore = buildingStore ?? throw new ArgumentNullException(nameof(buildingStore));
        _gameplayStore = gameplayStore ?? throw new ArgumentNullException(nameof(gameplayStore));
        _terrain = terrain;
        _catalog = BuildingCatalog.CreateDevelopmentDefault(_world.CatalogVersion);
        _building = new BuildingPipeline(_buildingStore, _world, _catalog, clock: clock);
        _gameplay = GameplayEngine.CreateDevelopmentDefault(_gameplayStore, clock);
        _planner = new DeterministicArchitectPlanner(clock);
        _architect = new ArchitectExecutor(_building, _buildingStore);
        _players = (options.PlayerCharacterIds ?? []).Select(value => Guid.ParseExact(value, "D")).ToHashSet();
        _admins = new HashSet<Guid>((options.AdminCharacterIds ?? [])
            .Select(value => Guid.ParseExact(value, "D")));
        _startingResources = (options.StartingResources ?? new Dictionary<string, long>())
            .Where(pair => pair.Value > 0)
            .Select(pair => new ResourceAmount(pair.Key, pair.Value))
            .ToArray();
    }

    public bool AllowsPlayer(Guid id, string worldId) =>
        _options.Enabled && worldId == _world.WorldId && _players.Contains(id);

    public bool IsAdmin(Guid characterId) => _options.Enabled && _admins.Contains(characterId);

    public async Task<WorldBuildingPreview> PreviewBuildingAsync(Guid characterId, string worldId,
        RealtimePlayerTransform position, BuildingCommand command, CancellationToken token)
    {
        if (!AllowsPlayer(characterId, worldId))
            return new WorldBuildingPreview(false, BuildingStatus.Denied, "World actions unavailable for this session.");
        if (!IsFinite(position))
            return new WorldBuildingPreview(false, BuildingStatus.Invalid, "Authoritative player position is invalid.");
        BuildingActor actor = CreateActor(characterId, position);
        BuildingPreviewResult result = await _building.PreviewAsync(actor, command, token).ConfigureAwait(false);
        return new WorldBuildingPreview(result.Approved, result.Status, result.Reason,
            result.EstimatedSlopeDegrees, result.RequiredResources);
    }

    public async Task<WorldBuildingReceipt> ExecuteBuildingAsync(Guid characterId, string worldId,
        RealtimePlayerTransform position, BuildingCommand command, CancellationToken token)
    {
        if (!AllowsPlayer(characterId, worldId))
            return new WorldBuildingReceipt(command.MutationId, BuildingStatus.Denied, reason: "World actions unavailable for this session.");
        if (!IsFinite(position))
            return new WorldBuildingReceipt(command.MutationId, BuildingStatus.Invalid, reason: "Authoritative player position is invalid.");
        BuildingActor actor = CreateActor(characterId, position);
        BuildingReceipt result = await _building.ExecuteAsync(actor, command, token).ConfigureAwait(false);
        return new WorldBuildingReceipt(command.MutationId, result.Status, result.Revision,
            result.StructureId, result.Reason, result.ChargedResources);
    }

    // Read the placement-only plot directly from its authoritative store. A head
    // without its corresponding structure must never advance a client's revision.
    internal async Task<ChunkUpdate> ReadBuildingChunkAsync(ChunkSyncRequest request, CancellationToken token)
    {
        if (request.RequestId == Guid.Empty || request.KnownRevision < 0)
            return new(ChunkStatus.Invalid, 0, []);
        if (request.World is null || !_world.IsCompatibleWith(request.World))
            return new(ChunkStatus.Incompatible, 0, []);

        var address = new ChunkAddress(_world, request.X, request.Z);
        long revision = await _buildingStore.GetChunkRevisionAsync(_world.WorldId, _world.BaseVersion,
            request.X, request.Z, token).ConfigureAwait(false);
        if (revision is < 0 or > WorldManifest.MaxChunkObjects)
            return new(ChunkStatus.Incompatible, 0, []);
        var structures = await _buildingStore.ListChunkStructuresAsync(_world.WorldId, _world.BaseVersion,
            request.X, request.Z, false, token).ConfigureAwait(false);
        if (structures.Count != revision)
            return new(ChunkStatus.Conflict, 0, []);

        var objects = new List<ChunkObject>(structures.Count);
        foreach (var item in structures.OrderBy(s => s.Revision))
        {
            if (item.Revision != objects.Count + 1 || item.RotationDegrees != 0 || item.Y != 0)
                return new(ChunkStatus.Incompatible, 0, []);
            objects.Add(new(item.StructureId, item.PrefabId, item.LocalX, item.Y, item.LocalZ));
        }

        var validator = new ChunkReplica(_world, _catalog.Prefabs, request.X, request.Z);
        if (validator.Apply(_world, request.X, request.Z, null, revision, objects) != ChunkApplyResult.Applied)
            return new(ChunkStatus.Invalid, 0, []);
        if (request.KnownRevision == revision)
            return new(ChunkStatus.Unchanged, revision, [], address, revision);
        if (request.KnownRevision is long known && known < revision)
            return new(ChunkStatus.Delta, revision, objects.GetRange((int)known, objects.Count - (int)known), address, known);
        return new(ChunkStatus.Snapshot, revision, objects, address);
    }

    public async Task<WorldCombatResult> AttackAsync(Guid characterId, string worldId,
        RealtimePlayerTransform position, Guid mutationId, string creatureId, CancellationToken token)
    {
        if (!AllowsPlayer(characterId, worldId))
            return new WorldCombatResult(mutationId, CombatResultStatus.Denied, reason: "World actions unavailable for this session.");
        if (!IsFinite(position) || mutationId == Guid.Empty ||
            string.IsNullOrWhiteSpace(creatureId) || creatureId.Length > 64)
            return new WorldCombatResult(mutationId, CombatResultStatus.Invalid, reason: "Invalid attack request.");
        CombatResult result = await _gameplay.AttackCreatureAsync(characterId, _world.WorldId, creatureId,
            mutationId, position.X, position.Y, position.Z, token).ConfigureAwait(false);
        return new WorldCombatResult(mutationId, result.Status, result.DamageDealt, result.RemainingTargetHp,
            result.XpAwarded, result.LeveledUp, result.NewLevel,
            result.Loot.Select(drop => new WorldLootDrop(drop.ItemId, drop.Quantity)).ToArray(), result.Reason);
    }

    public async Task<WorldActionStatus> EquipItemAsync(Guid characterId, string worldId, string itemId,
        CancellationToken token)
    {
        if (!AllowsPlayer(characterId, worldId))
            return new WorldActionStatus(WorldActionEventTypes.EquipItem, false, "World actions unavailable for this session.");
        if (string.IsNullOrWhiteSpace(itemId) || itemId.Length > 64)
            return new WorldActionStatus(WorldActionEventTypes.EquipItem, false, "Invalid item ID.");
        bool success = await _gameplay.EquipItemAsync(characterId, _world.WorldId, itemId, token).ConfigureAwait(false);
        return new WorldActionStatus(WorldActionEventTypes.EquipItem, success,
            success ? string.Empty : "Item is unknown, not equippable or not in inventory.");
    }

    public async Task<WorldActionStatus> UseItemAsync(Guid characterId, string worldId, string itemId,
        CancellationToken token)
    {
        if (!AllowsPlayer(characterId, worldId))
            return new WorldActionStatus(WorldActionEventTypes.UseItem, false, "World actions unavailable for this session.");
        if (string.IsNullOrWhiteSpace(itemId) || itemId.Length > 64)
            return new WorldActionStatus(WorldActionEventTypes.UseItem, false, "Invalid item ID.");
        bool success = await _gameplay.UseConsumableAsync(characterId, _world.WorldId, itemId, token).ConfigureAwait(false);
        return new WorldActionStatus(WorldActionEventTypes.UseItem, success,
            success ? string.Empty : "Item is unknown, not consumable, not in inventory or character is defeated.");
    }

    public async Task<WorldActionStatus> AcceptQuestAsync(Guid characterId, string worldId, string questId,
        CancellationToken token)
    {
        if (!AllowsPlayer(characterId, worldId))
            return new WorldActionStatus(WorldActionEventTypes.AcceptQuest, false, "World actions unavailable for this session.");
        if (string.IsNullOrWhiteSpace(questId) || questId.Length > 64)
            return new WorldActionStatus(WorldActionEventTypes.AcceptQuest, false, "Invalid quest ID.");
        bool success = await _gameplay.AcceptQuestAsync(characterId, _world.WorldId, questId, token).ConfigureAwait(false);
        return new WorldActionStatus(WorldActionEventTypes.AcceptQuest, success,
            success ? string.Empty : "Quest is unknown or already started.");
    }

    public async Task<WorldActionStatus> TurnInQuestAsync(Guid characterId, string worldId, string questId,
        CancellationToken token)
    {
        if (!AllowsPlayer(characterId, worldId))
            return new WorldActionStatus(WorldActionEventTypes.TurnInQuest, false, "World actions unavailable for this session.");
        if (string.IsNullOrWhiteSpace(questId) || questId.Length > 64)
            return new WorldActionStatus(WorldActionEventTypes.TurnInQuest, false, "Invalid quest ID.");
        bool success = await _gameplay.TurnInQuestAsync(characterId, _world.WorldId, questId, token).ConfigureAwait(false);
        return new WorldActionStatus(WorldActionEventTypes.TurnInQuest, success,
            success ? string.Empty : "Quest is unknown, incomplete or not active.");
    }

    public async Task<WorldCharacterStateResult> GetCharacterStateAsync(Guid characterId, string worldId,
        CancellationToken token)
    {
        if (!AllowsPlayer(characterId, worldId))
            return new WorldCharacterStateResult(false, "World actions unavailable for this session.");
        CharacterGameplayState? state = await _gameplayStore
            .GetCharacterAsync(characterId, _world.WorldId, token).ConfigureAwait(false);
        if (state is null)
            return new WorldCharacterStateResult(false, "Character gameplay state not found.");

        WorldInventoryStack[] inventory = state.Inventory
            .Select(stack => new WorldInventoryStack(stack.ItemId, stack.Quantity))
            .ToArray();
        WorldQuestProgress[] quests = state.Quests
            .Select(quest => new WorldQuestProgress(quest.QuestId, quest.Status, quest.Kills))
            .ToArray();
        WorldCharacterState wire = new(state.CharacterId, state.WorldId, state.Level, state.Xp, state.Hp,
            state.MaxHp, state.BaseAttack, state.BaseDefense, _gameplay.ComputeEffectiveAttack(state),
            _gameplay.ComputeEffectiveDefense(state), state.EquippedWeaponId, state.EquippedArmorId,
            inventory, quests);
        return new WorldCharacterStateResult(true, string.Empty, wire);
    }

    public async Task<WorldTerrainReceipt> ApplyTerrainAsync(Guid characterId, string worldId,
        WorldTerrainPatchRequest request, CancellationToken token)
    {
        if (!AllowsPlayer(characterId, worldId) || _terrain is null)
            return new WorldTerrainReceipt(request.MutationId, TerrainPatchStatus.Denied, 0);
        TerrainPatchCommand command;
        try
        {
            command = ToCommand(request);
        }
        catch (Exception exception) when (exception is ArgumentException or OverflowException or InvalidOperationException)
        {
            return new WorldTerrainReceipt(request.MutationId, TerrainPatchStatus.Invalid, 0);
        }

        TerrainPatchReceipt result = await _terrain.ApplyAsync(new ChunkActor(characterId, _world.WorldId),
            _terrain.Address, command, token).ConfigureAwait(false);
        return new WorldTerrainReceipt(result.MutationId, result.Status, result.Revision);
    }

    public async Task<WorldTerrainReceipt> RollbackTerrainAsync(Guid characterId, string worldId,
        WorldTerrainRollbackRequest request, CancellationToken token)
    {
        if (!AllowsPlayer(characterId, worldId) || _terrain is null)
            return new WorldTerrainReceipt(request.MutationId, TerrainPatchStatus.Denied, 0);
        TerrainPatchReceipt result = await _terrain.RollbackAsync(new ChunkActor(characterId, _world.WorldId),
            _terrain.Address,
            new TerrainRollbackCommand(request.MutationId, request.ExpectedRevision, request.TargetRevision),
            token).ConfigureAwait(false);
        return new WorldTerrainReceipt(result.MutationId, result.Status, result.Revision);
    }

    public async Task<WorldArchitectPreviewResult> PreviewArchitectAsync(Guid characterId, string worldId,
        WorldArchitectRequest request, CancellationToken token)
    {
        if (!TryCreateArchitectInput(characterId, worldId, request,
                out ArchitectProfile? profile, out ArchitectObjective? objective, out ArchitectMode mode,
                out string reason))
            return new WorldArchitectPreviewResult(request.PlanId, false, false, false, 0, 0, reason: reason);

        ArchitectPlan plan = await _planner
            .PlanAsync(characterId, profile!, objective!, token).ConfigureAwait(false);
        ArchitectPreviewReport report = await _architect
            .PreviewAsync(profile!, plan, mode, token).ConfigureAwait(false);
        return new WorldArchitectPreviewResult(report.PlanId, report.Approved, report.KillSwitchActive,
            report.RequiresHumanApproval, report.AcceptedCount, report.RejectedCount,
            report.Steps.Select(MapOutcome).ToArray(), report.TotalCost.ToArray());
    }

    public async Task<WorldArchitectApplyResult> ApplyArchitectAsync(Guid characterId, string worldId,
        WorldArchitectRequest request, CancellationToken token)
    {
        if (!TryCreateArchitectInput(characterId, worldId, request,
                out ArchitectProfile? profile, out ArchitectObjective? objective, out ArchitectMode mode,
                out string reason))
            return new WorldArchitectApplyResult(request.PlanId, false, false, 0, 0, 0, reason: reason);

        ArchitectPlan plan = await _planner
            .PlanAsync(characterId, profile!, objective!, token).ConfigureAwait(false);
        // Approval cannot be supplied by a request. No approval workflow is connected here.
        ArchitectApplyReport report = await _architect
            .ApplyAsync(profile!, plan, mode, false, token).ConfigureAwait(false);
        return new WorldArchitectApplyResult(report.PlanId, report.KillSwitchActive, report.BlockedForApproval,
            report.AppliedCount, report.ReplayedCount, report.RejectedCount,
            report.Steps.Select(MapOutcome).ToArray(), report.CreatedStructureIds.ToArray());
    }

    public async Task<WorldArchitectRollbackResult> RollbackArchitectAsync(Guid characterId, string worldId,
        WorldArchitectRollbackRequest request, CancellationToken token)
    {
        if (!IsAdmin(characterId))
            return new WorldArchitectRollbackResult(request.PlanId, 0,
                "Architect actions are restricted to configured admin characters.");
        if (worldId != _world.WorldId)
            return new WorldArchitectRollbackResult(request.PlanId, 0,
                "Session world does not match this transport.");
        if (string.IsNullOrWhiteSpace(request.PlanId) || request.PlanId.Length > 64)
            return new WorldArchitectRollbackResult(request.PlanId, 0, "Invalid plan ID.");
        int removed = await _architect.RollbackPlanAsync(request.PlanId, characterId, token).ConfigureAwait(false);
        return new WorldArchitectRollbackResult(request.PlanId, removed);
    }

    private bool TryCreateArchitectInput(Guid characterId, string worldId, WorldArchitectRequest request,
        out ArchitectProfile? profile, out ArchitectObjective? objective, out ArchitectMode mode, out string reason)
    {
        profile = null;
        objective = null;
        mode = ArchitectMode.Development;
        reason = string.Empty;

        if (!IsAdmin(characterId))
        {
            reason = "Architect actions are restricted to configured admin characters.";
            return false;
        }
        if (worldId != _world.WorldId)
        {
            reason = "Session world does not match this transport.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(request.PlanId) || request.PlanId.Length > 64)
        {
            reason = "Invalid plan ID.";
            return false;
        }
        if (!Enum.IsDefined(typeof(ArchitectMode), request.Mode))
        {
            reason = "Invalid architect mode.";
            return false;
        }
        if (!Enum.IsDefined(typeof(ArchitectCulture), request.Culture))
        {
            reason = "Invalid architect culture.";
            return false;
        }
        if (!double.IsFinite(request.CenterLocalX) || !double.IsFinite(request.CenterLocalZ) ||
            request.ChunkX is < -1_000_000 or > 1_000_000 || request.ChunkZ is < -1_000_000 or > 1_000_000 ||
            request.TargetBuildingCount is < 0 or > 64)
        {
            reason = "Architect objective is out of bounds.";
            return false;
        }

        profile = (ArchitectCulture)request.Culture switch
        {
            ArchitectCulture.Demon => ArchitectProfile.DemonDefault(),
            ArchitectCulture.Elven => ArchitectProfile.ElvenDefault(),
            ArchitectCulture.Dwarven => ArchitectProfile.DwarvenDefault(),
            ArchitectCulture.Human => ArchitectProfile.HumanDefault(),
            _ => null
        };
        if (profile is null)
        {
            reason = "Invalid architect culture.";
            return false;
        }

        mode = (ArchitectMode)request.Mode;
        objective = new ArchitectObjective(request.PlanId, request.Seed, _world.WorldId,
            request.ChunkX, request.ChunkZ, request.CenterLocalX, request.CenterLocalZ,
            request.TargetBuildingCount, request.IncludePerimeterWalls, request.IncludeLandmark);
        return true;
    }

    private static WorldArchitectStepOutcome MapOutcome(ArchitectStepOutcome outcome) =>
        new(outcome.StepIndex, outcome.PrefabId, outcome.Status, outcome.StructureId, outcome.Reason);

    private BuildingActor CreateActor(Guid characterId, RealtimePlayerTransform position) =>
        new(characterId, _world.WorldId,
            BuildingActorRole.Player,
            position.X, position.Y, position.Z);

    // Run once during single-host setup, before accepting sockets. A preview
    // must never create a wallet or change a claim. Persistent state wins.
    public async Task InitializeAsync(CancellationToken token)
    {
        if (!_options.Enabled || !_options.SeedDevelopmentContent)
            return;

        foreach (WorldActionClaimOptions claim in _options.Claims ?? [])
        {
            var existing = await _buildingStore.GetClaimByIdAsync(claim.ClaimId, token).ConfigureAwait(false);
            if (existing is null)
                await _buildingStore.SaveClaimAsync(claim.ToClaim(_world), token).ConfigureAwait(false);
        }

        foreach (WorldActionCreatureOptions creature in _options.Creatures ?? [])
        {
            var existing = await _gameplayStore.GetCreatureAsync(creature.Id, token).ConfigureAwait(false);
            if (existing is null)
                await _gameplayStore.SaveCreatureAsync(creature.ToState(_world.WorldId), token).ConfigureAwait(false);
        }

        foreach (Guid characterId in _players)
        {
            var existing = await _gameplayStore.GetCharacterAsync(characterId, _world.WorldId, token).ConfigureAwait(false);
            if (existing is null)
                await _gameplayStore.SaveCharacterAsync(new CharacterGameplayState(
                    characterId, _world.WorldId, Level: 1, Xp: 0, Hp: 100, MaxHp: 100,
                    BaseAttack: 12, BaseDefense: 2, EquippedWeaponId: null, EquippedArmorId: null,
                    Inventory: [], Quests: [], LastAttackUtc: DateTime.MinValue, Revision: 0), token).ConfigureAwait(false);

            if (_startingResources.Length > 0)
                await _buildingStore.CreditResourcesOnceAsync(characterId, _world.WorldId, _startingResources,
                    DevelopmentGrantOperation, token).ConfigureAwait(false);
        }
    }

    private static TerrainPatchCommand ToCommand(WorldTerrainPatchRequest request)
    {
        TerrainHeightArea[] heights = (request.Heights ?? [])
            .Select(area => area is null
                ? throw new ArgumentException("Null height area.")
                : new TerrainHeightArea(area.XOrigin, area.ZOrigin, area.Width, area.Height, area.Values))
            .ToArray();
        TerrainPaintArea[] paint = (request.Paint ?? [])
            .Select(area => area is null
                ? throw new ArgumentException("Null paint area.")
                : new TerrainPaintArea(area.Layer, area.XOrigin, area.ZOrigin, area.Width, area.Height, area.Values))
            .ToArray();
        TerrainHoleArea[] holes = (request.Holes ?? [])
            .Select(area => area is null
                ? throw new ArgumentException("Null hole area.")
                : new TerrainHoleArea(area.XOrigin, area.ZOrigin, area.Width, area.Height, area.Values))
            .ToArray();
        TerrainDetailArea[] details = (request.Details ?? [])
            .Select(area => area is null
                ? throw new ArgumentException("Null detail area.")
                : new TerrainDetailArea(area.Layer, area.XOrigin, area.ZOrigin, area.Width, area.Height, area.Values))
            .ToArray();
        return new TerrainPatchCommand(request.MutationId, request.ExpectedRevision, heights, paint, holes, details);
    }

    private static bool IsFinite(RealtimePlayerTransform transform) =>
        float.IsFinite(transform.X) && float.IsFinite(transform.Y) && float.IsFinite(transform.Z);
}
