using FleetMate.Core.Config;
using FleetMate.Core.Services.Inventory;
using Xunit;

namespace FleetMate.Tests;

/// <summary>Where Ledgine's settings are read from.</summary>
public class LedgineSettingsTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RegistryAndPolicyValuesSelectLedgineAndAPolicyGivesNoKey(bool fromPolicy)
    {
        var values = new Dictionary<string, object?>
        {
            ["InventoryBackend"] = "ledgine", ["LedgineUrl"] = "https://a.example.com",
            ["LedgineOidcAudience"] = "api://a", ["LedgineApiKey"] = "example",
        };
        var config = new FleetMateConfig();
        FleetMateConfig.ApplyRegistryValues(values.GetValueOrDefault, config, fromPolicy);
        Assert.Equal(InventoryBackend.Ledgine, config.SelectedInventoryBackend);
        Assert.True(config.IsLedgineConfigured);
        Assert.Equal(fromPolicy ? null : "example", config.LedgineApiKey);
    }

    [Theory]
    [InlineData("inventory_backend: ledgine\nledgine_url: https://a.example.com\nledgine_oidc_audience: api://a\n")]
    [InlineData("inventoryBackend: ledgine\nledgineUrl: https://a.example.com\nledgineOidcAudience: api://a\n")]
    public void AConfigFileSelectsLedgine(string yaml)
    {
        var config = FleetMateConfig.FromYaml(yaml);
        Assert.NotNull(config);
        Assert.Equal(InventoryBackend.Ledgine, config.SelectedInventoryBackend);
        Assert.Equal("https://a.example.com", config.LedgineUrl);
        Assert.Equal("api://a", config.LedgineOidcAudience);
    }
}
