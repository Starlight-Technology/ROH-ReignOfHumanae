using Microsoft.AspNetCore.Http;

using ROH.VersionFiles;

namespace ROH.Test.Version;

public class BuildZipUploadTests
{
    private const string VersionId = "37e379a5-cfe4-4696-b2e5-833dc0ed7789";

    [Theory]
    [InlineData(VersionId, null)]
    [InlineData(null, VersionId)]
    [InlineData(VersionId, VersionId)]
    public async Task ReadsMultipartFileForRequestedVersion(string? formId, string? queryId)
    {
        HttpRequest request = await CreateRequest(formId, queryId);
        BuildZipUpload? upload = await BuildZipUpload.ReadAsync(request, CancellationToken.None);

        Assert.NotNull(upload);
        Assert.Equal(Guid.Parse(VersionId), upload.VersionGuid);
        Assert.Equal("build.zip", upload.File.FileName);
        await using Stream stream = upload.File.OpenReadStream();
        using MemoryStream bytes = new();
        await stream.CopyToAsync(bytes);
        Assert.Equal("zip payload"u8.ToArray(), bytes.ToArray());
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("invalid", VersionId)]
    [InlineData(VersionId, "invalid")]
    [InlineData("00000000-0000-0000-0000-000000000000", null)]
    [InlineData(VersionId, "9891665e-bdd6-4680-9f65-6e70444d094a")]
    public async Task RejectsAmbiguousOrMissingVersion(string? formId, string? queryId)
    {
        HttpRequest request = await CreateRequest(formId, queryId);
        Assert.Null(await BuildZipUpload.ReadAsync(request, CancellationToken.None));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task RequiresOneFile(int count)
    {
        HttpRequest request = await CreateRequest(VersionId, null, count);
        Assert.Null(await BuildZipUpload.ReadAsync(request, CancellationToken.None));
    }

    private static async Task<HttpRequest> CreateRequest(string? formId, string? queryId, int count = 1)
    {
        using MultipartFormDataContent content = new();
        for (int i = 0; i < count; i++)
            content.Add(new ByteArrayContent("zip payload"u8.ToArray()), "file", "build.zip");
        if (formId is not null)
            content.Add(new StringContent(formId), "versionGuid");

        HttpRequest request = new DefaultHttpContext().Request;
        request.Method = HttpMethods.Post;
        request.ContentType = content.Headers.ContentType!.ToString();
        request.Body = new MemoryStream(await content.ReadAsByteArrayAsync());
        request.ContentLength = request.Body.Length;
        if (queryId is not null)
            request.QueryString = QueryString.Create("versionGuid", queryId);

        return request;
    }
}
