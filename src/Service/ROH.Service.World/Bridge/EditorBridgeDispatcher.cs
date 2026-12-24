using System.Text.Json;
using ROH.StandardModels.World;

namespace ROH.Service.World.Bridge;

public delegate Task<BridgeToolResponse> BridgeToolHandler(
    BridgeToolRequest request,
    IReadOnlyDictionary<string, object> validatedArgs,
    CancellationToken token);

/// <summary>
/// Typed, schema-validated tool dispatcher separating developer-only editor
/// operations from runtime NPC world operations. Rejects unknown tools, extra
/// parameters, path traversal, unapproved assets and arbitrary code/shell inputs.
/// </summary>
public sealed class EditorBridgeDispatcher
{
    private readonly Dictionary<string, (BridgeToolDescriptor Descriptor, BridgeToolHandler Handler)> _tools = new(StringComparer.Ordinal);
    private readonly List<BridgeAuditRecord> _audit = new();
    private readonly Lock _auditGate = new();
    private readonly PrefabCatalog _catalog;
    private readonly TimeProvider _clock;

    public IReadOnlyList<BridgeToolDescriptor> Catalog(BridgeCallerScope scope) =>
        _tools.Values
            .Select(v => v.Descriptor)
            .Where(d => scope == BridgeCallerScope.Developer || !d.DeveloperOnly)
            .OrderBy(d => d.Name, StringComparer.Ordinal)
            .ToArray();

    public IReadOnlyList<BridgeAuditRecord> AuditLog
    {
        get
        {
            lock (_auditGate) return _audit.ToArray();
        }
    }

    public EditorBridgeDispatcher(PrefabCatalog catalog, TimeProvider? clock = null)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _clock = clock ?? TimeProvider.System;
    }

    public void Register(BridgeToolDescriptor descriptor, BridgeToolHandler handler)
    {
        if (string.IsNullOrWhiteSpace(descriptor.Name))
            throw new ArgumentException("Tool name is required.", nameof(descriptor));
        if (!_tools.TryAdd(descriptor.Name, (descriptor, handler ?? throw new ArgumentNullException(nameof(handler)))))
            throw new ArgumentException($"Tool '{descriptor.Name}' is already registered.", nameof(descriptor));
    }

    public async Task<BridgeToolResponse> DispatchAsync(BridgeToolRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string reqId = string.IsNullOrWhiteSpace(request.RequestId) ? Guid.NewGuid().ToString("D") : request.RequestId;

        if (string.IsNullOrWhiteSpace(request.Tool) || !_tools.TryGetValue(request.Tool, out var entry))
            return RecordAndReturn(request, reqId, BridgeStatus.UnknownTool, $"Unknown tool '{request.Tool}'.");

        var (descriptor, handler) = entry;
        if (descriptor.DeveloperOnly && request.Scope != BridgeCallerScope.Developer)
            return RecordAndReturn(request, reqId, BridgeStatus.Denied, $"Tool '{descriptor.Name}' is restricted to Developer scope.");

        var validated = new Dictionary<string, object>(StringComparer.Ordinal);
        var args = request.Arguments ?? new Dictionary<string, JsonElement>(StringComparer.Ordinal);

        // Reject unknown parameters outright.
        foreach (string suppliedKey in args.Keys)
        {
            if (!descriptor.Parameters.Any(p => p.Name == suppliedKey))
                return RecordAndReturn(request, reqId, BridgeStatus.InvalidSchema, $"Unexpected parameter '{suppliedKey}'.");
        }

        foreach (var param in descriptor.Parameters)
        {
            if (!args.TryGetValue(param.Name, out var element) || element.ValueKind == JsonValueKind.Null)
            {
                if (param.Required)
                    return RecordAndReturn(request, reqId, BridgeStatus.InvalidSchema, $"Missing required parameter '{param.Name}'.");
                continue;
            }

            if (!TryValidateParameter(param, element, out object? parsed, out BridgeStatus failStatus, out string error))
                return RecordAndReturn(request, reqId, failStatus, error);

            if (param.Name == "prefabId" && parsed is string prefabId &&
                !_catalog.Entries.Any(e => e.Id == prefabId))
                return RecordAndReturn(request, reqId, BridgeStatus.UnknownAsset, $"Prefab ID '{prefabId}' is not in the approved catalog.");

            validated[param.Name] = parsed!;
        }

        try
        {
            var response = await handler(request with { RequestId = reqId }, validated, token).ConfigureAwait(false);
            RecordAudit(reqId, descriptor.Name, request.Scope, request.DryRun, response.Status, response.Message);
            return response;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return RecordAndReturn(request, reqId, BridgeStatus.HandlerError, ex.Message);
        }
    }

    public static EditorBridgeDispatcher CreateStandardBridge(
        PrefabCatalog catalog,
        Func<object>? regionInspector = null,
        Func<string, IReadOnlyDictionary<string, object>, bool, Task<BridgeToolResponse>>? mutationHandler = null,
        Func<Task<BridgeToolResponse>>? rollbackHandler = null,
        TimeProvider? clock = null)
    {
        var bridge = new EditorBridgeDispatcher(catalog, clock);

        bridge.Register(new BridgeToolDescriptor("asset.catalog", "List approved catalog prefab IDs.", DeveloperOnly: false, MutatesState: false, []),
            (req, _, _) => Task.FromResult(new BridgeToolResponse(req.RequestId, req.Tool, BridgeStatus.Ok,
                $"Catalog v{catalog.Version} contains {catalog.Entries.Count} entries.", req.DryRun,
                catalog.Entries.Select(e => new { e.Id, e.Width, e.Height, e.Depth }).ToArray())));

        bridge.Register(new BridgeToolDescriptor("region.inspect", "Inspect configured region bounds and metadata.", DeveloperOnly: false, MutatesState: false,
            [new("regionId", BridgeParameterType.String, Required: true, MaxLength: 64, IsRelativeSafeId: true)]),
            (req, args, _) => Task.FromResult(new BridgeToolResponse(req.RequestId, req.Tool, BridgeStatus.Ok,
                $"Inspected region '{args["regionId"]}'.", req.DryRun, regionInspector?.Invoke() ?? new { regionId = args["regionId"] })));

        bridge.Register(new BridgeToolDescriptor("terrain.inspect", "Inspect elevation/slope at a bounded chunk coordinate.", DeveloperOnly: false, MutatesState: false,
            [
                new("chunkX", BridgeParameterType.Integer, Required: true, Min: -10000, Max: 10000),
                new("chunkZ", BridgeParameterType.Integer, Required: true, Min: -10000, Max: 10000)
            ]),
            (req, args, _) => Task.FromResult(new BridgeToolResponse(req.RequestId, req.Tool, BridgeStatus.Ok,
                $"Inspected terrain chunk ({args["chunkX"]}, {args["chunkZ"]}).", req.DryRun,
                new { chunkX = args["chunkX"], chunkZ = args["chunkZ"] })));

        bridge.Register(new BridgeToolDescriptor("prefab.place", "Validate or place an approved prefab inside one chunk.", DeveloperOnly: false, MutatesState: true,
            [
                new("prefabId", BridgeParameterType.String, Required: true, MaxLength: 64, IsRelativeSafeId: true),
                new("chunkX", BridgeParameterType.Integer, Required: true, Min: -10000, Max: 10000),
                new("chunkZ", BridgeParameterType.Integer, Required: true, Min: -10000, Max: 10000),
                new("localX", BridgeParameterType.Number, Required: true, Min: 0, Max: 4096),
                new("localZ", BridgeParameterType.Number, Required: true, Min: 0, Max: 4096)
            ]),
            async (req, args, token) =>
            {
                if (req.DryRun)
                    return new BridgeToolResponse(req.RequestId, req.Tool, BridgeStatus.DryRunPreview,
                        $"Dry-run approved placement of '{args["prefabId"]}'.", true, args);
                if (mutationHandler is not null)
                    return await mutationHandler(req.Tool, args, req.DryRun).ConfigureAwait(false);
                return new BridgeToolResponse(req.RequestId, req.Tool, BridgeStatus.Ok, "Placement recorded.", false, args);
            });

        bridge.Register(new BridgeToolDescriptor("world.rollback", "Rollback the most recent applied bridge changeset.", DeveloperOnly: false, MutatesState: true, []),
            async (req, _, _) =>
            {
                if (req.DryRun)
                    return new BridgeToolResponse(req.RequestId, req.Tool, BridgeStatus.DryRunPreview, "Dry-run rollback preview.", true);
                if (rollbackHandler is not null)
                    return await rollbackHandler().ConfigureAwait(false);
                return new BridgeToolResponse(req.RequestId, req.Tool, BridgeStatus.NothingToRollback, "No changeset available to rollback.", false);
            });

        // Developer-only tools: never callable by RuntimeNpc.
        bridge.Register(new BridgeToolDescriptor("scene.save", "Save active Unity scene (Developer only).", DeveloperOnly: true, MutatesState: true,
            [new("sceneName", BridgeParameterType.String, Required: true, MaxLength: 64, IsRelativeSafeId: true)]),
            (req, args, _) => Task.FromResult(new BridgeToolResponse(req.RequestId, req.Tool,
                req.DryRun ? BridgeStatus.DryRunPreview : BridgeStatus.Ok,
                req.DryRun ? $"Dry-run save scene '{args["sceneName"]}'." : $"Saved scene '{args["sceneName"]}'.", req.DryRun)));

        bridge.Register(new BridgeToolDescriptor("navmesh.bake", "Bake NavMesh surfaces (Developer only).", DeveloperOnly: true, MutatesState: true, []),
            (req, _, _) => Task.FromResult(new BridgeToolResponse(req.RequestId, req.Tool,
                req.DryRun ? BridgeStatus.DryRunPreview : BridgeStatus.Ok,
                req.DryRun ? "Dry-run NavMesh bake." : "NavMesh bake queued.", req.DryRun)));

        bridge.Register(new BridgeToolDescriptor("game.build", "Trigger target build profile (Developer only).", DeveloperOnly: true, MutatesState: true,
            [new("profile", BridgeParameterType.String, Required: true, MaxLength: 32, IsRelativeSafeId: true)]),
            (req, args, _) => Task.FromResult(new BridgeToolResponse(req.RequestId, req.Tool,
                req.DryRun ? BridgeStatus.DryRunPreview : BridgeStatus.Ok,
                req.DryRun ? $"Dry-run build '{args["profile"]}'." : $"Build profile '{args["profile"]}' validated.", req.DryRun)));

        return bridge;
    }

    private static bool TryValidateParameter(
        BridgeParameterSchema param,
        JsonElement element,
        out object? parsed,
        out BridgeStatus status,
        out string error)
    {
        parsed = null;
        status = BridgeStatus.InvalidSchema;
        error = string.Empty;

        switch (param.Type)
        {
            case BridgeParameterType.String:
                if (element.ValueKind != JsonValueKind.String)
                {
                    error = $"Parameter '{param.Name}' must be a string.";
                    return false;
                }
                string value = element.GetString() ?? string.Empty;
                if (param.MaxLength is int maxLen && value.Length > maxLen)
                {
                    status = BridgeStatus.OutOfRange;
                    error = $"Parameter '{param.Name}' exceeds max length {maxLen}.";
                    return false;
                }
                if (param.IsRelativeSafeId && !IsSafeIdentifier(value))
                {
                    status = BridgeStatus.PathRejected;
                    error = $"Parameter '{param.Name}' contains forbidden characters or path traversal.";
                    return false;
                }
                parsed = value;
                return true;

            case BridgeParameterType.Integer:
                if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt64(out long intVal))
                {
                    error = $"Parameter '{param.Name}' must be an integer.";
                    return false;
                }
                if ((param.Min.HasValue && intVal < param.Min.Value) || (param.Max.HasValue && intVal > param.Max.Value))
                {
                    status = BridgeStatus.OutOfRange;
                    error = $"Parameter '{param.Name}' value {intVal} is out of bounds.";
                    return false;
                }
                parsed = intVal;
                return true;

            case BridgeParameterType.Number:
                if (element.ValueKind != JsonValueKind.Number || !element.TryGetDouble(out double numVal) || !double.IsFinite(numVal))
                {
                    error = $"Parameter '{param.Name}' must be a finite number.";
                    return false;
                }
                if ((param.Min.HasValue && numVal < param.Min.Value) || (param.Max.HasValue && numVal > param.Max.Value))
                {
                    status = BridgeStatus.OutOfRange;
                    error = $"Parameter '{param.Name}' value {numVal} is out of bounds.";
                    return false;
                }
                parsed = numVal;
                return true;

            case BridgeParameterType.Boolean:
                if (element.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    error = $"Parameter '{param.Name}' must be a boolean.";
                    return false;
                }
                parsed = element.GetBoolean();
                return true;

            default:
                error = $"Unsupported parameter type for '{param.Name}'.";
                return false;
        }
    }

    public static bool IsSafeIdentifier(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        if (value.Contains("..", StringComparison.Ordinal) || value.Contains('/') || value.Contains('\\'))
            return false;
        foreach (char c in value)
        {
            bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                      (c >= '0' && c <= '9') || c == '_' || c == '-' || c == '.';
            if (!ok) return false;
        }
        return true;
    }

    private BridgeToolResponse RecordAndReturn(BridgeToolRequest req, string reqId, BridgeStatus status, string message)
    {
        RecordAudit(reqId, req.Tool ?? string.Empty, req.Scope, req.DryRun, status, message);
        return new BridgeToolResponse(reqId, req.Tool ?? string.Empty, status, message, req.DryRun);
    }

    private void RecordAudit(string reqId, string tool, BridgeCallerScope scope, bool dryRun, BridgeStatus status, string message)
    {
        lock (_auditGate)
        {
            _audit.Add(new BridgeAuditRecord(reqId, tool, scope, dryRun, status, message, _clock.GetUtcNow().UtcDateTime));
        }
    }
}
