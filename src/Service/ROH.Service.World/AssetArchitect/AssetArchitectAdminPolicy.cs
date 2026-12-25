namespace ROH.Service.World.AssetArchitect;

/// <summary>
/// Pure authorization policy for Asset Architect administration. Admins are
/// identified by their stable account id (the JWT <c>jti</c> claim), never by
/// client-supplied reviewer ids. An empty or invalid allowlist denies every
/// account (fail closed).
/// </summary>
public sealed class AssetArchitectAdminPolicy
{
    private static readonly char[] Separators = [',', ';', ' ', '\t', '\r', '\n'];

    private readonly HashSet<Guid> _adminAccountIds;

    public AssetArchitectAdminPolicy(IEnumerable<Guid> adminAccountIds)
    {
        if (adminAccountIds is null) throw new ArgumentNullException(nameof(adminAccountIds));
        _adminAccountIds = new HashSet<Guid>(adminAccountIds.Where(id => id != Guid.Empty));
    }

    public int AdminCount => _adminAccountIds.Count;

    public bool IsAdmin(Guid accountId) => accountId != Guid.Empty && _adminAccountIds.Contains(accountId);

    public static AssetArchitectAdminPolicy FromConfiguration(string? configuredAccountIds)
    {
        if (string.IsNullOrWhiteSpace(configuredAccountIds))
            return new AssetArchitectAdminPolicy([]);

        var ids = new List<Guid>();
        foreach (string part in configuredAccountIds.Split(Separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Guid.TryParse(part, out Guid id) && id != Guid.Empty)
                ids.Add(id);
        }
        return new AssetArchitectAdminPolicy(ids);
    }
}
