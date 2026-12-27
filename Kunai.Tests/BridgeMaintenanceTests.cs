using Kunai.Infrastructure;
using Xunit;

namespace Kunai.Tests
{
    public sealed class BridgeMaintenanceTests
    {
        [Theory]
        [InlineData(null, false, false)]
        [InlineData("1.0.3.0", false, true)]
        [InlineData("1.0.3.0", true, true)]
        [InlineData("1.0.4.0", false, true)]
        [InlineData("1.0.4.0", true, false)]
        [InlineData("1.0.5.0", false, false)]
        [InlineData("1.0.5.0", true, false)]
        public void OnlyUpgradeOrMigrateExistingHosts(string? version, bool managed, bool expected)
        {
            var installed = version == null ? null : Version.Parse(version);
            Assert.Equal(expected, BridgeMaintenance.NeedsUpdate(installed, new Version(1, 0, 4, 0), managed));
        }

        [Fact]
        public void MissingBundleCannotReplaceAnInstalledHost()
        {
            Assert.False(BridgeMaintenance.NeedsUpdate(new Version(1, 0, 3, 0), null, false));
        }
    }
}
