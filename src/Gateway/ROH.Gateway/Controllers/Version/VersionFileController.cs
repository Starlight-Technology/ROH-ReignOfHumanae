//-----------------------------------------------------------------------
// <copyright file="VersionFileController.cs" company="Starlight-Technology">
//     Author: https://github.com/Starlight-Technology/ROH-ReignOfHumanae
//     Copyright (c) Starlight-Technology. All rights reserved.
// </copyright>
//-----------------------------------------------------------------------
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using ROH.StandardModels.Version;
using ROH.Utils.ApiConfiguration;

namespace ROH.Gateway.Controllers.Version;

[Route("api/[controller]")]
[ApiController]
[Authorize]
public class VersionFileController : ControllerBase
{
    private const long MaxBuildZipBytes = 1_073_741_824;
    private readonly Api _api = new();

    [HttpGet("DownloadFile")]
    public async Task<IActionResult> DownloadFileAsync(string fileGuid, CancellationToken cancellationToken = default)
    {
        using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromMinutes(2));
        try
        {
            string result = await _api.GetAsync(
                    Api.Services.DownloadFile,
                    new { FileGuid = fileGuid },
                    cts.Token,
                    Request.Headers.Authorization.ToString())
                .ConfigureAwait(true);
            return Ok(result);
        }
        catch (OperationCanceledException)
        {
            return StatusCode(408, "The request timed out.");
        }
    }

    [HttpGet("GetAllVersionFiles")]
    public async Task<IActionResult> GetAllVersionFilesAsync(
        string versionGuid,
        CancellationToken cancellationToken = default)
    {
        using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromMinutes(2));
        try
        {
            string result = await _api.GetAsync(
                Api.Services.GetAllVersionFiles,
                new { VersionGuid = versionGuid },
                cts.Token,
                Request.Headers.Authorization.ToString())
                .ConfigureAwait(true);
            return Ok(result);
        }
        catch (OperationCanceledException)
        {
            return StatusCode(408, "The request timed out.");
        }
    }

    [HttpPost("UploadFile")]
    public async Task<IActionResult> UploadFileAsync(
        GameVersionFileModel file,
        CancellationToken cancellationToken = default)
    {
        using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromMinutes(2));
        try
        {
            string result = await _api.PostAsync(
                    Api.Services.UploadVersionFile,
                    file,
                    cts.Token,
                    Request.Headers.Authorization.ToString())
                .ConfigureAwait(true);
            return Ok(result);
        }
        catch (OperationCanceledException)
        {
            return StatusCode(408, "The request timed out.");
        }
    }

    [HttpPost("UploadBuildZip")]
    public async Task<IActionResult> UploadBuildZipAsync(
        IFormFile file,
        Guid versionGuid,
        CancellationToken cancellationToken = default)
    {
        using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromMinutes(10));
        try
        {
            if (file is null || file.Length <= 0 || file.Length > MaxBuildZipBytes)
                return BadRequest("ZIP must be non-empty and no larger than 1 GiB.");

            await using Stream stream = file.OpenReadStream();

            string result = await _api.PostFileAsync(
                    Api.Services.UploadBuildZip,
                    stream,
                    Path.GetFileName(file.FileName),
                    versionGuid.ToString(),
                    cts.Token,
                    Request.Headers.Authorization.ToString())
                .ConfigureAwait(true);
            return Ok(result);
        }
        catch (OperationCanceledException)
        {
            return StatusCode(408, "The request timed out.");
        }
    }

    [HttpPost("ConfirmBuildUpload")]
    public async Task<IActionResult> ConfirmBuildUploadAsync(
        BuildUploadConfirmation confirmation,
        CancellationToken cancellationToken = default)
    {
        using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromMinutes(2));
        try
        {
            string result = await _api.PostAsync(
                    Api.Services.ConfirmBuildUpload,
                    confirmation,
                    cts.Token,
                    Request.Headers.Authorization.ToString())
                .ConfigureAwait(true);
            return Ok(result);
        }
        catch (OperationCanceledException)
        {
            return StatusCode(408, "The request timed out.");
        }
    }

    [HttpGet("DownloadFileRaw")]
    public async Task<IActionResult> DownloadFileRawAsync(string fileGuid, CancellationToken cancellationToken = default)
    {
        if (!Guid.TryParse(fileGuid, out _))
            return BadRequest();

        using HttpResponseMessage upstream = await _api.GetResponseAsync(
            Api.Services.DownloadFileRaw,
            new { FileGuid = fileGuid },
            Request.Headers["Range"].ToString(),
            cancellationToken,
            Request.Headers.Authorization.ToString()).ConfigureAwait(false);

        if (!upstream.IsSuccessStatusCode)
            return StatusCode((int)upstream.StatusCode);

        Response.StatusCode = (int)upstream.StatusCode;
        Response.ContentType = upstream.Content.Headers.ContentType?.ToString() ?? "application/octet-stream";
        if (upstream.Content.Headers.ContentLength is long contentLength)
            Response.ContentLength = contentLength;
        if (upstream.Content.Headers.ContentRange is not null)
            Response.Headers["Content-Range"] = upstream.Content.Headers.ContentRange.ToString();
        if (upstream.Content.Headers.ContentDisposition is not null)
            Response.Headers["Content-Disposition"] = upstream.Content.Headers.ContentDisposition.ToString();
        if (upstream.Headers.TryGetValues("Accept-Ranges", out IEnumerable<string>? ranges))
            Response.Headers["Accept-Ranges"] = string.Join(",", ranges);

        await upstream.Content.CopyToAsync(Response.Body, cancellationToken).ConfigureAwait(false);
        return new EmptyResult();
    }
}
