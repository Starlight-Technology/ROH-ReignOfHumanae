//-----------------------------------------------------------------------
// <copyright file="VersionServiceImplementation.cs" company="">
//     Author:
//     Copyright (c) . All rights reserved.
// </copyright>
//-----------------------------------------------------------------------
using Grpc.Core;

using ROH.Service.Version.Interface;
using ROH.StandardModels.Paginator;
using ROH.StandardModels.Version;
using ROH.Utils.Helpers;

using System.Net;

using VersionServiceApi;

namespace ROH.Api.Version.Services;

public class VersionServiceImplementation(IGameVersionService service) : GameVersionService.GameVersionServiceBase
{
    public override async Task<DefaultResponse> GetCurrentVersion(Empty request, ServerCallContext context)
    {
        try
        {
            ArgumentNullException.ThrowIfNull(request);

            StandardModels.Response.DefaultResponse currentVersion = await service.GetCurrentVersionAsync()
                .ConfigureAwait(true);

            return new DefaultResponse
            {
                Message = currentVersion.Message,
                StatusCode = (int)currentVersion.HttpStatus,
                ObjectResponse = currentVersion.ObjectResponse.ToJson()
            };
        }
        catch (Exception ex)
        {
            return new DefaultResponse { Message = ex.Message, StatusCode = (int)HttpStatusCode.BadRequest };
        }
    }

    public override async Task<DefaultResponse> GetVersionByGuid(
        VersionServiceApi.Guid request,
        ServerCallContext context)
    {
        try
        {
            StandardModels.Response.DefaultResponse response = await service
                .GetVersionByGuidAsync(request.Guid_, context.CancellationToken)
                .ConfigureAwait(false);

            return new DefaultResponse
            {
                Message = response.Message,
                StatusCode = (int)response.HttpStatus,
                ObjectResponse = response.ObjectResponse.ToJson()
            };
        }
        catch (Exception ex)
        {
            return new DefaultResponse { Message = ex.Message, StatusCode = (int)HttpStatusCode.BadRequest };
        }
    }

    public override async Task<DefaultResponse> GetReleasedVersions(Empty request, ServerCallContext context)
    {
        try
        {
            StandardModels.Response.DefaultResponse response = await service
                .GetAllReleasedVersionsAsync(take: 100_000, page: 1, cancellationToken: context.CancellationToken)
                .ConfigureAwait(false);

            List<GameVersionModel> versions = response.ObjectResponse is PaginatedModel paginated
                ? paginated.ObjectResponse?.Select(version => version as GameVersionModel)
                    .Where(version => version is not null)
                    .Select(version => version!)
                    .ToList() ?? []
                : [];

            return new DefaultResponse
            {
                Message = response.Message,
                StatusCode = (int)response.HttpStatus,
                ObjectResponse = versions.ToJson()
            };
        }
        catch (Exception ex)
        {
            return new DefaultResponse { Message = ex.Message, StatusCode = (int)HttpStatusCode.BadRequest };
        }
    }

    public override async Task<BooleanResponse> VerifyIfVersionExist(
        VersionServiceApi.Guid request,
        ServerCallContext context)
    {
        bool response = await service.VerifyIfVersionExistAsync(request.Guid_).ConfigureAwait(true);

        return new BooleanResponse { Result = response };
    }
}
