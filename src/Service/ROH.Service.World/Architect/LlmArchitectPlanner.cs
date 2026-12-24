using System.Net.Http.Json;
using System.Text.Json;
using ROH.StandardModels.World;

namespace ROH.Service.World.Architect;

public sealed record ArchitectModelOptions
{
    public bool Enabled { get; init; }
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(5);
    public int MaxRetries { get; init; } = 1;
    public int MaxCallsPerHour { get; init; } = 12;
    public int MaxTokens { get; init; } = 512;
    public int MaxResponseChars { get; init; } = 16_384;
}

public interface IArchitectModelClient
{
    string ModelId { get; }
    Task<string> CompleteJsonAsync(string prompt, ArchitectModelOptions options, CancellationToken token);
}

/// <summary>
/// Optional Ollama HTTP client. Disabled by default and never reads credentials
/// or environment secrets. Callers must explicitly enable and supply the endpoint.
/// </summary>
public sealed class OllamaArchitectModelClient : IArchitectModelClient
{
    private readonly HttpClient _http;
    private readonly Uri _endpoint;

    public string ModelId { get; }

    public OllamaArchitectModelClient(HttpClient http, Uri endpoint, string modelId)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _endpoint = endpoint ?? throw new ArgumentNullException(nameof(endpoint));
        if (string.IsNullOrWhiteSpace(modelId)) throw new ArgumentException("Model ID is required.", nameof(modelId));
        ModelId = modelId;
    }

    public async Task<string> CompleteJsonAsync(string prompt, ArchitectModelOptions options, CancellationToken token)
    {
        if (!options.Enabled)
            throw new InvalidOperationException("LLM planner is disabled.");

        var payload = new
        {
            model = ModelId,
            prompt,
            stream = false,
            format = "json",
            options = new { num_predict = Math.Clamp(options.MaxTokens, 64, 2048) }
        };

        using var response = await _http.PostAsJsonAsync(_endpoint, payload, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var doc = await response.Content.ReadFromJsonAsync<JsonDocument>(token).ConfigureAwait(false);
        if (doc is null || !doc.RootElement.TryGetProperty("response", out var text) || text.ValueKind != JsonValueKind.String)
            throw new InvalidDataException("Model response missing JSON 'response' string.");
        return text.GetString() ?? string.Empty;
    }
}

/// <summary>
/// Provider-agnostic opt-in LLM planner wrapping DeterministicArchitectPlanner.
/// Treats all model output as untrusted, enforces timeout/retry/budget limits,
/// validates approved catalog IDs and bounds, and falls back deterministically.
/// </summary>
public sealed class LlmArchitectPlanner : IArchitectPlanner
{
    private sealed record ModelPlanDto(ModelStepDto[]? Steps);
    private sealed record ModelStepDto(string? PrefabId, double LocalX, double LocalZ, float RotationDegrees, string? Rationale);

    private readonly IArchitectModelClient? _client;
    private readonly DeterministicArchitectPlanner _fallback;
    private readonly PrefabCatalog _catalog;
    private readonly ArchitectModelOptions _options;
    private readonly TimeProvider _clock;
    private readonly Queue<DateTime> _callHistory = new();
    private readonly Lock _gate = new();

    public string ProviderName => _options.Enabled && _client is not null ? $"llm:{_client.ModelId}" : _fallback.ProviderName;
    public int AcceptedModelPlans { get; private set; }
    public int FallbackCount { get; private set; }
    public string? LastFallbackReason { get; private set; }

    public LlmArchitectPlanner(
        IArchitectModelClient? client,
        DeterministicArchitectPlanner fallback,
        PrefabCatalog catalog,
        ArchitectModelOptions? options = null,
        TimeProvider? clock = null)
    {
        _client = client;
        _fallback = fallback ?? throw new ArgumentNullException(nameof(fallback));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _options = options ?? new ArchitectModelOptions();
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<ArchitectPlan> PlanAsync(Guid architectId, ArchitectProfile profile, ArchitectObjective objective, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!_options.Enabled || _client is null)
            return await FallbackAsync(architectId, profile, objective, "LLM planner disabled.", token).ConfigureAwait(false);

        if (!TryReserveBudget())
            return await FallbackAsync(architectId, profile, objective, "Hourly LLM call budget exhausted.", token).ConfigureAwait(false);

        string prompt = BuildSafePrompt(profile, objective);
        int maxAttempts = Math.Max(1, _options.MaxRetries + 1);
        string lastError = "Unknown error.";

        for (int attempt = 0; attempt < maxAttempts; attempt++)
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeoutCts.CancelAfter(_options.Timeout);
            try
            {
                string raw = await _client.CompleteJsonAsync(prompt, _options, timeoutCts.Token).ConfigureAwait(false);
                if (raw.Length > _options.MaxResponseChars)
                {
                    lastError = "Model response exceeded MaxResponseChars.";
                    continue;
                }

                if (TryParseAndValidatePlan(raw, architectId, profile, objective, out var validated, out string validationError))
                {
                    AcceptedModelPlans++;
                    return validated!;
                }
                lastError = validationError;
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                lastError = "Model call timed out.";
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastError = ex.Message;
            }
        }

        return await FallbackAsync(architectId, profile, objective, lastError, token).ConfigureAwait(false);
    }

    private bool TryParseAndValidatePlan(
        string json,
        Guid architectId,
        ArchitectProfile profile,
        ArchitectObjective objective,
        out ArchitectPlan? plan,
        out string error)
    {
        plan = null;
        error = string.Empty;
        ModelPlanDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<ModelPlanDto>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch (JsonException)
        {
            error = "Model returned malformed JSON.";
            return false;
        }

        if (dto?.Steps is not { Length: > 0 } rawSteps)
        {
            error = "Model plan contained no steps.";
            return false;
        }
        if (rawSteps.Length > profile.MaxOperationsPerPlan)
        {
            error = $"Model returned {rawSteps.Length} steps exceeding cap {profile.MaxOperationsPerPlan}.";
            return false;
        }

        var approvedIds = _catalog.Entries.Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
        var steps = new List<ArchitectPlanStep>(rawSteps.Length);
        for (int i = 0; i < rawSteps.Length; i++)
        {
            var s = rawSteps[i];
            if (s is null || string.IsNullOrWhiteSpace(s.PrefabId) || !approvedIds.Contains(s.PrefabId))
            {
                error = $"Unapproved prefab ID '{s?.PrefabId}'.";
                return false;
            }
            if (!double.IsFinite(s.LocalX) || !double.IsFinite(s.LocalZ) || !float.IsFinite(s.RotationDegrees) ||
                s.LocalX < 0 || s.LocalZ < 0 || s.LocalX > 4096 || s.LocalZ > 4096)
            {
                error = $"Step {i} coordinates out of bounds.";
                return false;
            }

            string rationale = (s.Rationale ?? string.Empty).Length > 120 ? s.Rationale![..120] : (s.Rationale ?? string.Empty);
            steps.Add(new ArchitectPlanStep(
                i,
                DeterministicArchitectPlanner.DeterministicId(objective.PlanId, objective.Seed, i),
                BuildingCommandType.Place,
                s.PrefabId,
                objective.ChunkX,
                objective.ChunkZ,
                s.LocalX,
                0,
                s.LocalZ,
                s.RotationDegrees,
                rationale));
        }

        plan = new ArchitectPlan(objective.PlanId, architectId, profile.Culture, objective.Seed, ProviderName, steps, _clock.GetUtcNow().UtcDateTime);
        return true;
    }

    private string BuildSafePrompt(ArchitectProfile profile, ArchitectObjective objective)
    {
        string allowed = string.Join(", ", _catalog.Entries.Select(e => e.Id));
        return $"Plan a {profile.Culture} settlement in chunk ({objective.ChunkX},{objective.ChunkZ}) centered at ({objective.CenterLocalX},{objective.CenterLocalZ}). " +
               $"Allowed prefabId values: [{allowed}]. Max steps: {profile.MaxOperationsPerPlan}. Return JSON: {{\"steps\":[{{\"prefabId\":\"...\",\"localX\":0,\"localZ\":0,\"rotationDegrees\":0,\"rationale\":\"...\"}}]}}.";
    }

    private bool TryReserveBudget()
    {
        lock (_gate)
        {
            DateTime now = _clock.GetUtcNow().UtcDateTime;
            while (_callHistory.Count > 0 && now - _callHistory.Peek() >= TimeSpan.FromHours(1))
                _callHistory.Dequeue();
            if (_callHistory.Count >= Math.Max(0, _options.MaxCallsPerHour))
                return false;
            _callHistory.Enqueue(now);
            return true;
        }
    }

    private async Task<ArchitectPlan> FallbackAsync(Guid architectId, ArchitectProfile profile, ArchitectObjective objective, string reason, CancellationToken token)
    {
        FallbackCount++;
        LastFallbackReason = reason;
        return await _fallback.PlanAsync(architectId, profile, objective, token).ConfigureAwait(false);
    }
}
