using AditiKraft.Krafter.UI.Web.Client.Infrastructure.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using Radzen;
using Preference = AditiKraft.Krafter.UI.Web.Client.Infrastructure.Services.ThemeManager.ThemePreference;

namespace AditiKraft.Krafter.Tests.UI;

public sealed class ThemeManagerTests
{
    [Theory]
    [InlineData("standard", "standard-dark")]
    [InlineData("material", "material-dark")]
    [InlineData("default", "dark")]
    [InlineData("humanistic", "humanistic-dark")]
    [InlineData("software", "software-dark")]
    public async Task AutoTracksTheSystemAndKeepsTheRadzenFamilyAndDisplayOptionsAsync(string light, string dark)
    {
        using ServiceProvider services = new ServiceCollection().BuildServiceProvider();
        var browser = new Browser();
        var theme = new ThemeService(browser, services);
        theme.SetTheme(light);
        var manager = new ThemeManager(theme, browser);
        await manager.SetDisplayOptionsAsync(rightToLeft: true, wcag: true);

        await manager.OnSystemThemeChanged("dark");
        Assert.Equal(dark, theme.Theme);
        Assert.Equal(Preference.Dark, manager.CurrentActive);
        await manager.OnSystemThemeChanged("light");
        Assert.Equal(light, theme.Theme);
        Assert.Equal(Preference.Light, manager.CurrentActive);
        Assert.Equal(Preference.Auto, manager.CurrentPreference);
        Assert.True(theme.RightToLeft);
        Assert.True(theme.Wcag);
    }

    [Fact]
    public async Task AnExplicitPreferenceOverridesTheSystemEvenOnFirstLoadAsync()
    {
        using ServiceProvider services = new ServiceCollection().BuildServiceProvider();
        var browser = new Browser { Stored = "light" };
        var theme = new ThemeService(browser, services);
        theme.SetTheme("standard-dark");
        var manager = new ThemeManager(theme, browser);

        await manager.OnSystemThemeChanged("dark");
        Assert.Equal("standard", theme.Theme);
        Assert.Equal(Preference.Light, manager.CurrentPreference);
        Assert.Equal(Preference.Light, manager.CurrentActive);

        await manager.SetDifferentThemeAsync("material-dark");
        Assert.Equal("dark", browser.Stored);
        await manager.OnSystemThemeChanged("light");
        Assert.Equal("material-dark", theme.Theme);
    }

    [Fact]
    public async Task BothControlsCanRefreshWhenSwitchingToAutoWithoutChangingTheStylesheetAsync()
    {
        using ServiceProvider services = new ServiceCollection().BuildServiceProvider();
        var browser = new Browser();
        var theme = new ThemeService(browser, services);
        theme.SetTheme("standard");
        var manager = new ThemeManager(theme, browser);
        await manager.SetThemePreference(Preference.Dark);
        var changes = new List<Preference>();
        manager.ThemeChangeRequested += _ =>
        {
            changes.Add(manager.CurrentPreference);
            return Task.CompletedTask;
        };

        await manager.SetThemePreference(Preference.Auto);

        Assert.Equal("auto", browser.Stored);
        Assert.Equal("standard-dark", theme.Theme);
        Assert.Equal(Preference.Auto, Assert.Single(changes));
    }

    private sealed class Browser : IJSRuntime
    {
        public string Stored { get; set; } = "auto";

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            InvokeAsync<TValue>(identifier, args);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
        {
            if (identifier == "setStoredThemePreference")
            {
                Stored = (string)args![0]!;
            }

            return ValueTask.FromResult(identifier switch
            {
                "getStoredThemePreference" => (TValue)(object)Stored,
                "detectSystemTheme" => (TValue)(object)"dark",
                _ => default!
            });
        }
    }
}
