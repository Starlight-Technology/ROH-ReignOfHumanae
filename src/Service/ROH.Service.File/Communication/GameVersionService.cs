//-----------------------------------------------------------------------
// <copyright file="GameVersionService.cs" company="Starlight-Technology">
//     Author:
//     Copyright (c) Starlight-Technology. All rights reserved.
// </copyright>
//-----------------------------------------------------------------------
using Grpc.Net.Client;

using ROH.Service.File.Interface;
using ROH.Utils.ApiConfiguration;

using static ROH.Utils.ApiConfiguration.ApiConfigReader;

namespace ROH.Service.File.Communication;

public class GameVersionService : IGameVersionService
{
    private static readonly ApiConfigReader _apiConfig = new();
    private static readonly Dictionary<ApiUrl, Uri> _apiUrl = _apiConfig.GetApiUrl();
    private static readonly Lazy<VersionServiceApi.GameVersionService.GameVersionServiceClient> _client = new(CreateClient);

    public async Task<VersionServiceApi.DefaultResponse> GetCurrentVersionAsync(
        CancellationToken cancellationToken = default)
    {
        return await _client.Value.GetCurrentVersionAsync(new VersionServiceApi.Empty(), cancellationToken: cancellationToken)
            .ConfigureAwait(true);
    }

    public async Task<VersionServiceApi.DefaultResponse> GetVersionByGuidAsync(
        Guid versionGuid,
        CancellationToken cancellationToken = default)
    {
        return await _client.Value.GetVersionByGuidAsync(
                new VersionServiceApi.Guid { Guid_ = versionGuid.ToString() },
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<VersionServiceApi.DefaultResponse> GetReleasedVersionsAsync(
        CancellationToken cancellationToken = default)
    {
        return await _client.Value.GetReleasedVersionsAsync(
                new VersionServiceApi.Empty(),
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<bool> VerifyIfVersionExistAsync(Guid versionGuid, CancellationToken cancellationToken = default)
    {
        VersionServiceApi.BooleanResponse response = await _client.Value.VerifyIfVersionExistAsync(
            new VersionServiceApi.Guid { Guid_ = versionGuid.ToString() },
            cancellationToken: cancellationToken)
            .ConfigureAwait(true);

        return response.Result;
    }

    private static VersionServiceApi.GameVersionService.GameVersionServiceClient CreateClient()
    {
        GrpcChannel channel = GrpcChannel.ForAddress(
            _apiUrl.GetValueOrDefault(ApiUrl.VersionGrpc) ?? new Uri(string.Empty),
            new GrpcChannelOptions());

        return new VersionServiceApi.GameVersionService.GameVersionServiceClient(channel);
    }
}
