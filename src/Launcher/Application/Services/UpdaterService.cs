using Newtonsoft.Json;

using ROH.StandardModels.File;
using ROH.StandardModels.Response;
using ROH.StandardModels.Version;

using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace ROH.Launcher.Services;

public class UpdaterService
{
    private readonly SettingsService _settings;

    public UpdaterService(SettingsService settings) => _settings = settings;

    public async Task DownloadFilesAsync(
        IEnumerable<GameVersionFileModel> files,
        string destinationFolder,
        IProgress<UpdateProgressInfo> progress,
        CancellationToken cancellationToken = default,
        string? token = null)
    {
        List<GameVersionFileModel> fileList = [.. files.Where(file => file.Guid != Guid.Empty)];

        if (fileList.Count == 0)
        {
            progress.Report(
                new UpdateProgressInfo
                {
                    Percentage = 100,
                    Message = "Nenhum arquivo novo encontrado",
                });
            return;
        }

        if (string.IsNullOrWhiteSpace(destinationFolder))
            throw new InvalidOperationException("A pasta de instalacao nao foi configurada.");

        Directory.CreateDirectory(destinationFolder);
        string destinationRoot = Path.GetFullPath(destinationFolder);
        HashSet<string> targetPaths = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        string transactionRoot = Path.Combine(destinationRoot, $".roh-update-{Guid.NewGuid():N}");
        string stagedRoot = Path.Combine(transactionRoot, "new");
        string backupRoot = Path.Combine(transactionRoot, "backup");
        List<(string RelativePath, string TargetPath, string StagedPath, bool Active)> plan = [];

        try
        {
            Directory.CreateDirectory(stagedRoot);
            Uri gatewayBase = GetGatewayBaseUrl();
            using HttpClient client = CreateHttpClient();

            for (int index = 0; index < fileList.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                GameVersionFileModel file = fileList[index];
                string relativePath = BuildDestinationRelativePath(file);
                string targetPath = Path.GetFullPath(Path.Combine(destinationRoot, relativePath));
                string stagedPath = Path.GetFullPath(Path.Combine(stagedRoot, relativePath));

                if (!IsPathInsideRoot(destinationRoot, targetPath)
                    || !IsPathInsideRoot(stagedRoot, stagedPath)
                    || !targetPaths.Add(targetPath))
                    throw new InvalidOperationException($"Caminho de arquivo invalido: {file.Name}");

                plan.Add((relativePath, targetPath, stagedPath, file.Active));

                if (!file.Active)
                {
                    progress.Report(new UpdateProgressInfo
                    {
                        Percentage = (double)(index + 1) / fileList.Count * 90,
                        CompletedFiles = index + 1,
                        TotalFiles = fileList.Count,
                        CurrentFileName = file.Name,
                        Message = "Preparando remocao de arquivos obsoletos"
                    });
                    continue;
                }

                if (file.Size <= 0)
                    throw new InvalidOperationException($"Tamanho inválido no manifesto para '{file.Name}'.");

                string? stagedDirectory = Path.GetDirectoryName(stagedPath);
                if (!string.IsNullOrWhiteSpace(stagedDirectory))
                    Directory.CreateDirectory(stagedDirectory);

                progress.Report(new UpdateProgressInfo
                {
                    Percentage = (double)index / fileList.Count * 90,
                    CompletedFiles = index,
                    TotalFiles = fileList.Count,
                    CurrentFileName = file.Name,
                    Message = "Baixando e validando arquivos"
                });
                await DownloadSingleFileAsync(
                        client,
                        gatewayBase,
                        file.Guid,
                        file.Name,
                        file.Size,
                        file.Sha256,
                        token,
                        stagedPath,
                        index,
                        fileList.Count,
                        progress,
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            List<(string TargetPath, string BackupPath, bool HadOriginal)> applied = [];
            try
            {
                for (int index = 0; index < plan.Count; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    (string relativePath, string targetPath, string stagedPath, bool active) = plan[index];
                    string backupPath = Path.Combine(backupRoot, relativePath);
                    string? targetDirectory = Path.GetDirectoryName(targetPath);
                    string? backupDirectory = Path.GetDirectoryName(backupPath);
                    if (!string.IsNullOrWhiteSpace(targetDirectory))
                        Directory.CreateDirectory(targetDirectory);

                    bool hadOriginal = File.Exists(targetPath);
                    if (hadOriginal)
                    {
                        if (!string.IsNullOrWhiteSpace(backupDirectory))
                            Directory.CreateDirectory(backupDirectory);
                        File.Move(targetPath, backupPath);
                    }

                    applied.Add((targetPath, backupPath, hadOriginal));
                    if (active)
                        File.Move(stagedPath, targetPath);

                    progress.Report(new UpdateProgressInfo
                    {
                        Percentage = 90 + ((double)(index + 1) / plan.Count * 10),
                        CompletedFiles = index + 1,
                        TotalFiles = plan.Count,
                        CurrentFileName = relativePath,
                        Message = "Aplicando atualizacao"
                    });
                }
            }
            catch
            {
                foreach ((string targetPath, string backupPath, bool hadOriginal) in applied.AsEnumerable().Reverse())
                {
                    if (File.Exists(targetPath))
                        File.Delete(targetPath);
                    if (hadOriginal && File.Exists(backupPath))
                        File.Move(backupPath, targetPath, overwrite: true);
                }
                throw;
            }
        }
        finally
        {
            DeleteDirectorySafely(transactionRoot);
        }
    }

    public async Task<GameVersionModel?> GetCurrentVersionAsync(
        CancellationToken cancellationToken = default,
        string? token = null)
    {
        Uri gatewayBase = GetGatewayBaseUrl();

        using HttpClient client = CreateHttpClient();

        using HttpResponseMessage response = await SendGetAsync(
            client,
            new Uri(gatewayBase, "api/Version/GetCurrentVersion"),
            token,
            cancellationToken)
            .ConfigureAwait(true);

        if (!response.IsSuccessStatusCode)
            return null;

        string json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(true);

        DefaultResponse? resp = JsonConvert.DeserializeObject<DefaultResponse>(json);

        return resp == null || !IsSuccessStatus(resp.HttpStatus) ? null : ConvertObjectResponse<GameVersionModel>(resp);
    }

    public async Task<List<GameVersionFileModel>?> GetFilesForVersionAsync(
        Guid versionGuid,
        CancellationToken cancellationToken = default,
        string? token = null)
    {
        Uri gatewayBase = GetGatewayBaseUrl();

        using HttpClient client = CreateHttpClient();

        string query = $"?VersionGuid={Uri.EscapeDataString(versionGuid.ToString())}";

        using HttpResponseMessage response = await SendGetAsync(
            client,
            new Uri(gatewayBase, $"api/VersionFile/GetAllVersionFiles{query}"),
            token,
            cancellationToken)
            .ConfigureAwait(true);

        if (!response.IsSuccessStatusCode)
            return null;

        string json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(true);

        DefaultResponse? resp = JsonConvert.DeserializeObject<DefaultResponse>(json);

        return resp == null || !IsSuccessStatus(resp.HttpStatus) ? null : ConvertObjectResponse<List<GameVersionFileModel>>(resp);
    }

    private static T? ConvertObjectResponse<T>(DefaultResponse response) => ConvertPayload<T>(response.ObjectResponse);

    private static T? ConvertPayload<T>(object? payload)
    {
        if (payload is null)
            return default;

        if (payload is T typed)
            return typed;

        string json = payload is string raw
            ? raw
            : JsonConvert.SerializeObject(payload);

        DefaultResponse? nestedResponse = TryDeserialize<DefaultResponse>(json);
        return nestedResponse?.ObjectResponse is not null && LooksLikeDefaultResponse(json)
            ? ConvertPayload<T>(nestedResponse.ObjectResponse)
            : TryDeserialize<T>(json);
    }

    private static bool LooksLikeDefaultResponse(string json) =>
        json.Contains("ObjectResponse", StringComparison.OrdinalIgnoreCase) ||
        json.Contains("objectResponse", StringComparison.OrdinalIgnoreCase);

    private static T? TryDeserialize<T>(string json)
    {
        try
        {
            return JsonConvert.DeserializeObject<T>(json);
        }
        catch
        {
            return default;
        }
    }

    private static HttpClient CreateHttpClient() => new(new HttpClientHandler());

    private static async Task<HttpResponseMessage> SendGetAsync(
        HttpClient client,
        Uri uri,
        string? token,
        CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, uri);
        if (!string.IsNullOrWhiteSpace(token))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task DownloadSingleFileAsync(
        HttpClient client,
        Uri gatewayBase,
        Guid fileGuid,
        string fileName,
        long expectedSize,
        string expectedSha256,
        string? token,
        string targetPath,
        int fileIndex,
        int totalFiles,
        IProgress<UpdateProgressInfo> progress,
        CancellationToken cancellationToken)
    {
        Uri downloadUri = new(gatewayBase, $"api/VersionFile/DownloadFileRaw?fileGuid={fileGuid}");

        using HttpRequestMessage request = new(HttpMethod.Get, downloadUri);
        if (!string.IsNullOrWhiteSpace(token))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using HttpResponseMessage response = await client
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(true);

        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Falha ao baixar '{fileName}': {(int)response.StatusCode} {response.ReasonPhrase}");

        string tempPath = targetPath + $".{Guid.NewGuid():N}.download";
        try
        {
            await using (FileStream output = new(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                81920,
                FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await response.Content.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
                await output.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            FileInfo downloaded = new(tempPath);
            if (downloaded.Length != expectedSize)
                throw new InvalidDataException($"Tamanho recebido inválido para '{fileName}'. Esperado {expectedSize}, recebido {downloaded.Length}.");

            if (!string.IsNullOrWhiteSpace(expectedSha256))
            {
                await using FileStream stream = File.OpenRead(tempPath);
                string actualHash = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false))
                    .ToLowerInvariant();
                if (!CryptographicOperations.FixedTimeEquals(
                    Convert.FromHexString(actualHash),
                    Convert.FromHexString(expectedSha256)))
                    throw new InvalidDataException($"Checksum inválido para '{fileName}'.");
            }

            File.Move(tempPath, targetPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }

        double overall = (double)(fileIndex + 1) / totalFiles * 100;

        progress.Report(
            new UpdateProgressInfo
            {
                Percentage = overall * 0.9,
                CompletedFiles = fileIndex + 1,
                TotalFiles = totalFiles,
                CurrentFileName = fileName,
                Message = "Download validado",
            });
    }

    private Uri GetGatewayBaseUrl()
    {
        if (Uri.TryCreate(_settings.GatewayBaseUrl, UriKind.Absolute, out Uri? uri))
            return new Uri(uri.AbsoluteUri.EndsWith("/", StringComparison.Ordinal) ? uri.AbsoluteUri : uri.AbsoluteUri + "/");

        throw new InvalidOperationException("Nao foi possivel localizar a URL do gateway.");
    }

    private static bool IsSuccessStatus(HttpStatusCode statusCode) => (int)statusCode >= 200 && (int)statusCode < 300;

    private static string NormalizeRelativePath(string fileName)
    {
        string safeName = string.IsNullOrWhiteSpace(fileName) ? "download.bin" : fileName;
        return safeName
            .Replace('\\', Path.DirectorySeparatorChar)
            .Replace('/', Path.DirectorySeparatorChar)
            .TrimStart(Path.DirectorySeparatorChar);
    }

    private static string BuildDestinationRelativePath(GameVersionFileModel file)
    {
        string relativeName = NormalizeRelativePath(file.Name);

        if (string.IsNullOrWhiteSpace(file.Path))
            return relativeName;

        string targetFolder = NormalizeRelativePath(file.Path);
        string fileName = Path.GetFileName(relativeName);

        return NormalizeRelativePath(Path.Combine(targetFolder, fileName));
    }

    private static bool IsPathInsideRoot(string rootPath, string filePath)
    {
        string rootWithSeparator = rootPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;

        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return filePath.StartsWith(rootWithSeparator, comparison);
    }

    private static void DeleteDirectorySafely(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

}
