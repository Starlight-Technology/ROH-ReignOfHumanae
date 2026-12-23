//-----------------------------------------------------------------------
// <copyright file="GameFileService.cs" company="Starlight-Technology">
//     Author: https://github.com/Starlight-Technology/ROH-ReignOfHumanae
//     Copyright (c) Starlight-Technology. All rights reserved.
// </copyright>
//-----------------------------------------------------------------------
using ROH.Context.File.Entities;
using ROH.Context.File.Interface;
using ROH.Service.Exception.Interface;
using ROH.Service.File.Interface;
using ROH.StandardModels.File;
using ROH.StandardModels.Response;

using System.Net;

namespace ROH.Service.File;

public class GameFileService(IGameFileRepository gameFileRepository, IExceptionHandler exceptionHandler) : IGameFileService
{
    private static string GetSafeFilePath(GameFile gameFile)
    {
        string rootPath = Path.GetFullPath(gameFile.Path);
        string relativePath = NormalizeRelativePath(gameFile.Name);
        string filePath = Path.GetFullPath(Path.Combine(rootPath, relativePath));
        string rootWithSeparator = rootPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;

        return !filePath.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase)
            ? throw new InvalidOperationException("Invalid file path.")
            : filePath;
    }

    private static string GetRelativeDirectory(string fileName)
    {
        string relativePath = NormalizeRelativePath(fileName);
        string? directory = Path.GetDirectoryName(relativePath);
        return string.IsNullOrWhiteSpace(directory)
            ? string.Empty
            : directory.Replace(Path.DirectorySeparatorChar, '/');
    }

    private static string NormalizeRelativePath(string fileName)
    {
        string safeName = string.IsNullOrWhiteSpace(fileName) ? "download.bin" : fileName;
        return safeName
            .Replace('\\', Path.DirectorySeparatorChar)
            .Replace('/', Path.DirectorySeparatorChar)
            .TrimStart(Path.DirectorySeparatorChar);
    }

    private async Task<DefaultResponse> GetGameFileAsync(GameFile gameFile, CancellationToken cancellationToken = default)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(gameFile.Path) && !string.IsNullOrWhiteSpace(gameFile.Name))
                return new DefaultResponse(null, httpStatus: HttpStatusCode.NotFound, message: "File not found.");

            string filePath = GetSafeFilePath(gameFile);

            if (string.IsNullOrWhiteSpace(filePath))
                throw new InvalidOperationException("Cant find the file path!");

            if (System.IO.File.Exists(filePath))
            {
                byte[] fileContent = await System.IO.File
                    .ReadAllBytesAsync(filePath, cancellationToken)
                    .ConfigureAwait(true);

                return new DefaultResponse(
                    new GameFileModel(
                        name: gameFile.Name,
                        format: gameFile.Format,
                        content: fileContent,
                        size: gameFile.Size,
                        active: gameFile.Active,
                        path: GetRelativeDirectory(gameFile.Name)),
                    HttpStatusCode.OK);
            }
            else
            {
                return new DefaultResponse(null, httpStatus: HttpStatusCode.NotFound, message: "File not found.");
            }
        }
        catch (System.Exception ex)
        {
            return exceptionHandler.HandleException(ex);
        }
    }

    public async Task<DefaultResponse> DownloadFileAsync(Guid fileGuid, CancellationToken cancellationToken = default)
    {
        try
        {
            GameFile? file = await gameFileRepository.GetFileAsync(fileGuid, cancellationToken).ConfigureAwait(true);

            return (file is null)
                ? new DefaultResponse(null, httpStatus: HttpStatusCode.NotFound, message: "File Not Found.")
                : (await GetGameFileAsync(file, cancellationToken).ConfigureAwait(true));
        }
        catch (System.Exception ex)
        {
            return exceptionHandler.HandleException(ex);
        }
    }

    public async Task<DefaultResponse> DownloadFileAsync(long id, CancellationToken cancellationToken = default)
    {
        try
        {
            GameFile? file = await gameFileRepository.GetFileAsync(id, cancellationToken).ConfigureAwait(true);

            return (file is null)
                ? new DefaultResponse(null, httpStatus: HttpStatusCode.NotFound, message: "File Not Found.")
                : (await GetGameFileAsync(file, cancellationToken).ConfigureAwait(true));
        }
        catch (System.Exception ex)
        {
            return exceptionHandler.HandleException(ex);
        }
    }

    public async Task<DefaultResponse> MakeFileHasDeprecatedAsync(
        Guid fileGuid,
        CancellationToken cancellationToken = default)
    {
        try
        {
            GameFile? file = await gameFileRepository.GetFileAsync(fileGuid, cancellationToken).ConfigureAwait(true);

            if (file is null)
                return new DefaultResponse(null, httpStatus: HttpStatusCode.NotFound, message: "File not found.");

            file = file with { Active = false };

            await gameFileRepository.UpdateFileAsync(file, cancellationToken).ConfigureAwait(true);

            return new DefaultResponse(
                HttpStatusCode.OK,
                message: $"The file \"{file.Name}\" of version has marked as deprecated.");
        }
        catch (System.Exception ex)
        {
            return exceptionHandler.HandleException(ex);
        }
    }

    public async Task SaveFileAsync(GameFile file, byte[] content, CancellationToken cancellationToken = default)
    {
        await WriteFileAndPersistAsync(file, content, updateRecord: false, cancellationToken).ConfigureAwait(false);
    }

    public async Task UpdateFileContentAsync(GameFile file, byte[] content, CancellationToken cancellationToken = default)
    {
        await WriteFileAndPersistAsync(file, content, updateRecord: true, cancellationToken).ConfigureAwait(false);
    }

    private async Task WriteFileAndPersistAsync(
        GameFile file,
        byte[] content,
        bool updateRecord,
        CancellationToken cancellationToken)
    {
        string filePath = GetSafeFilePath(file);
        string? targetDirectory = Path.GetDirectoryName(filePath);
        if (string.IsNullOrWhiteSpace(targetDirectory))
            throw new InvalidOperationException("Could not determine the destination directory.");

        Directory.CreateDirectory(targetDirectory);
        string tempPath = Path.Combine(targetDirectory, $".{Path.GetFileName(filePath)}.{Guid.NewGuid():N}.tmp");
        string backupPath = Path.Combine(targetDirectory, $".{Path.GetFileName(filePath)}.{Guid.NewGuid():N}.bak");
        bool hadOriginal = System.IO.File.Exists(filePath);
        bool destinationSwapped = false;

        try
        {
            await using (FileStream stream = new(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 81920,
                FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await stream.WriteAsync(content, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            if (hadOriginal)
                System.IO.File.Move(filePath, backupPath);
            System.IO.File.Move(tempPath, filePath);
            destinationSwapped = true;

            if (updateRecord)
                await gameFileRepository.UpdateFileAsync(file, cancellationToken).ConfigureAwait(false);
            else
                await gameFileRepository.SaveFileAsync(file, cancellationToken).ConfigureAwait(false);

            if (hadOriginal && System.IO.File.Exists(backupPath))
                System.IO.File.Delete(backupPath);
        }
        catch
        {
            if (destinationSwapped && System.IO.File.Exists(filePath))
                System.IO.File.Delete(filePath);
            if (hadOriginal && System.IO.File.Exists(backupPath))
                System.IO.File.Move(backupPath, filePath, overwrite: true);
            throw;
        }
        finally
        {
            if (System.IO.File.Exists(tempPath))
                System.IO.File.Delete(tempPath);
            if (System.IO.File.Exists(backupPath))
                System.IO.File.Delete(backupPath);
        }
    }
}
