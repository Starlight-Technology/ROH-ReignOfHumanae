//-----------------------------------------------------------------------
// <copyright file="GameVersionFileRepository.cs" company="Starlight-Technology">
//     Author: https://github.com/Starlight-Technology/ROH-ReignOfHumanae
//     Copyright (c) Starlight-Technology. All rights reserved.
// </copyright>
//-----------------------------------------------------------------------
using Microsoft.EntityFrameworkCore;

using ROH.Context.File.Entities;
using ROH.Context.File.Interface;

namespace ROH.Context.File.Repository;

public class GameVersionFileRepository(IFileContext context) : IGameVersionFileRepository
{
    public async Task<GameVersionFile?> GetFileAsync(long id, CancellationToken cancellationToken = default)
    {
        GameVersionFile? gameVersionFile = await context.GameVersionFiles
            .FirstOrDefaultAsync(a => a.IdGameFile == id, cancellationToken: cancellationToken)
            .ConfigureAwait(true);
        if (gameVersionFile is null)
            return null;

        gameVersionFile!.GameFile = await context.GameFiles
            .FindAsync([gameVersionFile.IdGameFile], cancellationToken: cancellationToken)
            .ConfigureAwait(true);

        return gameVersionFile;
    }

    public async Task<GameVersionFile?> GetFileAsync(Guid fileGuid, CancellationToken cancellationToken = default)
    {
        GameVersionFile? gameVersionFile = await context.GameVersionFiles
            .FirstOrDefaultAsync(v => v.Guid == fileGuid, cancellationToken: cancellationToken)
            .ConfigureAwait(true);
        if (gameVersionFile is null)
            return null;

        gameVersionFile!.GameFile = await context.GameFiles
            .FindAsync([gameVersionFile.IdGameFile], cancellationToken: cancellationToken)
            .ConfigureAwait(true);

        return gameVersionFile;
    }

    public async Task<List<GameVersionFile>> GetFilesAsync(
        Guid versionGuid,
        CancellationToken cancellationToken = default)
    {
        List<GameVersionFile> result = await context.GameVersionFiles
            .Include(v => v.GameFile)
            .Where(v => v.GuidVersion == versionGuid)
            .ToListAsync(cancellationToken: cancellationToken)
            .ConfigureAwait(true);

        return result;
    }

    public async Task<List<GameVersionFile>> GetFilesAsync(
        IReadOnlyCollection<Guid> versionGuids,
        CancellationToken cancellationToken = default)
    {
        if (versionGuids.Count == 0)
            return [];

        return await context.GameVersionFiles
            .Include(versionFile => versionFile.GameFile)
            .Where(versionFile => versionGuids.Contains(versionFile.GuidVersion))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task SaveFileAsync(GameVersionFile file, CancellationToken cancellationToken = default)
    {
        _ = await context.GameVersionFiles.AddAsync(file, cancellationToken).ConfigureAwait(true);
        _ = await context.SaveChangesAsync(cancellationToken).ConfigureAwait(true);
    }
}
