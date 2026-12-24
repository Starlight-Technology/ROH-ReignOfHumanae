using System.Text.Json;

namespace ROH.Service.World.Bridge;

public enum BridgeCallerScope
{
    RuntimeNpc = 0,
    Developer = 1
}

public enum BridgeParameterType
{
    String = 0,
    Integer = 1,
    Number = 2,
    Boolean = 3
}

public enum BridgeStatus
{
    Ok = 0,
    DryRunPreview = 1,
    Denied = 2,
    UnknownTool = 3,
    InvalidSchema = 4,
    OutOfRange = 5,
    UnknownAsset = 6,
    PathRejected = 7,
    NothingToRollback = 8,
    HandlerError = 9
}

public sealed record BridgeParameterSchema(
    string Name,
    BridgeParameterType Type,
    bool Required = false,
    double? Min = null,
    double? Max = null,
    int? MaxLength = null,
    bool IsRelativeSafeId = false);

public sealed record BridgeToolDescriptor(
    string Name,
    string Description,
    bool DeveloperOnly,
    bool MutatesState,
    IReadOnlyList<BridgeParameterSchema> Parameters);

public sealed record BridgeToolRequest(
    string Tool,
    BridgeCallerScope Scope,
    bool DryRun,
    string RequestId,
    Dictionary<string, JsonElement> Arguments,
    Guid CallerId = default);

public sealed record BridgeToolResponse(
    string RequestId,
    string Tool,
    BridgeStatus Status,
    string Message,
    bool DryRun,
    object? Data = null);

public sealed record BridgeAuditRecord(
    string RequestId,
    string Tool,
    BridgeCallerScope Scope,
    bool DryRun,
    BridgeStatus Status,
    string Message,
    DateTime TimestampUtc);
