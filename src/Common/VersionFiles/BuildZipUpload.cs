using Microsoft.AspNetCore.Http;

namespace ROH.VersionFiles;

// Shared by the two bearer-authenticated upload endpoints. The Site posts the
// version alongside the file. Older clients can still supply it in the query.
public sealed record BuildZipUpload(IFormFile File, Guid VersionGuid)
{
    public const long MaxBytes = 1_073_741_824;

    public static async Task<BuildZipUpload?> ReadAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        if (!request.HasFormContentType)
            return null;

        IFormCollection form;
        try
        {
            form = await request.ReadFormAsync(cancellationToken);
        }
        catch (InvalidDataException)
        {
            return null;
        }

        if (form.Files.Count != 1 || form.Files["file"] is not { Length: > 0 and <= MaxBytes } file)
            return null;

        string? formId = form["versionGuid"];
        string? queryId = request.Query["versionGuid"];
        if (!Guid.TryParse(formId ?? queryId, out Guid version) || version == Guid.Empty)
            return null;

        if (queryId is not null && (!Guid.TryParse(queryId, out Guid queryVersion) || queryVersion != version))
            return null;

        return new BuildZipUpload(file, version);
    }
}
