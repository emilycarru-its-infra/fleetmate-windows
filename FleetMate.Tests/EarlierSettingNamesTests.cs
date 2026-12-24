using FleetMate.Core.Config;
using FleetMate.Core.Services.Inventory;
using Xunit;

namespace FleetMate.Tests;

/// <summary>The names Ledgine's settings had before, read until <see cref="EarlierSettingNames.LastDay"/>.</summary>
public class EarlierSettingNamesTests
{
    private static readonly DateOnly Before = new(2027, 1, 31);
    private static readonly DateOnly After = new(2027, 2, 1);

    [Fact]
    public void AConfigFileIsReadUnderTheNamesUsedNow()
    {
        const string yaml = "inventory_backend: \"cellarum\"\r\ncellarum_url: https://a.example.com\ncellarumOidcAudience: api://a\nnested:\n  cellarum_url: left\n";
        Assert.Equal(
            "inventory_backend: ledgine\nledgine_url: https://a.example.com\nledgineOidcAudience: api://a\nnested:\n  cellarum_url: left\n",
            EarlierSettingNames.Yaml(yaml, Before));
        Assert.Equal(yaml, EarlierSettingNames.Yaml(yaml, After));
        // The name used now wins.
        Assert.Equal("\nledgine_url: new\n", EarlierSettingNames.Yaml("cellarum_url: old\nledgine_url: new\n", Before));
    }

    [Fact]
    public void ARegistryOrPolicyValueIsReadUnderItsNameNow()
    {
        var values = new Dictionary<string, object?>
        {
            ["CellarumUrl"] = "https://old.example.com", ["CellarumOidcAudience"] = "api://old",
            ["LedgineOidcAudience"] = "api://new", ["InventoryBackend"] = "Cellarum", ["SnipeUrl"] = "https://snipe.example.com",
        };
        var read = EarlierSettingNames.Registry(values.GetValueOrDefault, Before);
        Assert.Equal("https://old.example.com", read("LedgineUrl"));
        Assert.Equal("api://new", read("LedgineOidcAudience"));
        Assert.Equal("ledgine", read("InventoryBackend"));
        Assert.Equal("https://snipe.example.com", read("SnipeUrl"));
        Assert.Null(read("LedgineWebUrl"));
        Assert.Null(EarlierSettingNames.Registry(values.GetValueOrDefault, After)("LedgineUrl"));
    }

    [Fact]
    public void AnEnvironmentVariableAndAnEnvKeyAreReadUnderTheirNamesNow()
    {
        var values = new Dictionary<string, string?> { ["CELLARUM_API_URL"] = "a", ["FLEETMATE_INVENTORY_BACKEND"] = "cellarum" };
        string? Read(string name) => values.GetValueOrDefault(name);
        Assert.Equal("a", EarlierSettingNames.Variable("LEDGINE_API_URL", Read, Before));
        Assert.Equal("ledgine", EarlierSettingNames.Variable("FLEETMATE_INVENTORY_BACKEND", Read, Before));
        Assert.Null(EarlierSettingNames.Variable("LEDGINE_API_URL", Read, After));
        Assert.Equal("LEDGINE_API_KEY", EarlierSettingNames.Key("CELLARUM_API_KEY", Before));
        Assert.Equal("CELLARUM_API_KEY", EarlierSettingNames.Key("CELLARUM_API_KEY", After));
        Assert.Equal("SNIPE_API_KEY", EarlierSettingNames.Key("SNIPE_API_KEY", Before));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AMachineSetUpEarlierStillReachesLedgineAndAPolicyStillGivesNoKey(bool fromPolicy)
    {
        if (!EarlierSettingNames.AreRead()) return;
        var values = new Dictionary<string, object?>
        {
            ["InventoryBackend"] = "cellarum", ["CellarumUrl"] = "https://a.example.com",
            ["CellarumOidcAudience"] = "api://a", ["CellarumApiKey"] = "example",
        };
        var config = new FleetMateConfig();
        FleetMateConfig.ApplyRegistryValues(values.GetValueOrDefault, config, fromPolicy);
        Assert.Equal(InventoryBackend.Ledgine, config.SelectedInventoryBackend);
        Assert.True(config.IsLedgineConfigured);
        Assert.Equal(fromPolicy ? null : "example", config.LedgineApiKey);
        Assert.Null(InventoryBackends.Parse("cellarum"));
    }
}
