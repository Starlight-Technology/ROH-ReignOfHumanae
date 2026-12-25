using ROH.Service.World.AssetArchitect;
using Xunit;

namespace ROH.Test.World;

public sealed class AssetArchitectAdminPolicyTests
{
    [Fact]
    public void EmptyMissingOrInvalidConfigurationFailsClosed()
    {
        Guid accountId = Guid.NewGuid();

        foreach (string? configured in new string?[]
                 {
                     null, "", "   ", "not-a-guid", "00000000-0000-0000-0000-000000000000",
                     "not-a-guid, 00000000-0000-0000-0000-000000000000"
                 })
        {
            AssetArchitectAdminPolicy policy = AssetArchitectAdminPolicy.FromConfiguration(configured);
            Assert.Equal(0, policy.AdminCount);
            Assert.False(policy.IsAdmin(accountId));
            Assert.False(policy.IsAdmin(Guid.Empty));
        }
    }

    [Fact]
    public void ParsesCommaSemicolonAndWhitespaceSeparatedAllowlist()
    {
        Guid first = Guid.NewGuid();
        Guid second = Guid.NewGuid();
        Guid outsider = Guid.NewGuid();
        string configured = $" {first:D}, {second:D};invalid; {first:D} ";

        AssetArchitectAdminPolicy policy = AssetArchitectAdminPolicy.FromConfiguration(configured);

        Assert.Equal(2, policy.AdminCount);
        Assert.True(policy.IsAdmin(first));
        Assert.True(policy.IsAdmin(second));
        Assert.False(policy.IsAdmin(outsider));
        Assert.False(policy.IsAdmin(Guid.Empty));
    }

    [Fact]
    public void AllowlistMatchesExactAccountIdOnly()
    {
        Guid allowed = Guid.NewGuid();
        AssetArchitectAdminPolicy policy = new([allowed, Guid.Empty]);

        Assert.Equal(1, policy.AdminCount);
        Assert.True(policy.IsAdmin(allowed));
        Assert.False(policy.IsAdmin(Guid.NewGuid()));
        Assert.False(policy.IsAdmin(Guid.Empty));
    }
}
