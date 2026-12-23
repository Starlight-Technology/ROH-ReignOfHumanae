namespace ROH.Launcher.Services;

public interface ITokenStorage
{
    Task<string?> GetAsync(CancellationToken cancellationToken = default);

    Task SetAsync(string token, CancellationToken cancellationToken = default);
}