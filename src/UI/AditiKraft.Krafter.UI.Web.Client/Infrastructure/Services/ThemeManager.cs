namespace AditiKraft.Krafter.UI.Web.Client.Infrastructure.Services;

public class ThemeManager(ThemeService themeService, IJSRuntime jsRuntime)
{
    public event Func<string, Task>? ThemeChangeRequested;

    public enum ThemePreference
    {
        Auto,
        Dark,
        Light
    }

    public ThemePreference CurrentPreference { get; set; } = ThemePreference.Auto;

    public ThemePreference CurrentActive { get; set; } =
        themeService.Theme?.Contains("dark") == true ? ThemePreference.Dark : ThemePreference.Light;

    public async Task RestoreDisplayOptionsAsync()
    {
        DisplayOptions options = await jsRuntime.InvokeAsync<DisplayOptions>("getStoredDisplayOptions");
        ApplyDisplayOptions(options.RightToLeft, options.Wcag);
    }

    public async Task SetDisplayOptionsAsync(bool rightToLeft, bool wcag)
    {
        await jsRuntime.InvokeVoidAsync("setStoredDisplayOptions", rightToLeft, wcag);
        ApplyDisplayOptions(rightToLeft, wcag);
    }

    private void ApplyDisplayOptions(bool rightToLeft, bool wcag)
    {
        themeService.SetTheme(new ThemeOptions
        {
            Theme = themeService.Theme,
            RightToLeft = rightToLeft,
            Wcag = wcag,
            TriggerChange = true
        });
    }

    private sealed record DisplayOptions(bool RightToLeft, bool Wcag);

    public Task SetThemePreference(ThemePreference preference) => ApplyPreferenceAsync(preference, null);

    public Task OnSystemThemeChanged(string systemTheme) => ApplyPreferenceAsync(null, systemTheme);

    private async Task ApplyPreferenceAsync(ThemePreference? selection, string? systemTheme)
    {
        ThemePreference preference;
        if (selection.HasValue)
        {
            preference = selection.Value;
            await StorePreferenceAsync(preference);
        }
        else
        {
            preference = (await jsRuntime.InvokeAsync<string>("getStoredThemePreference")) switch
            {
                "light" => ThemePreference.Light,
                "dark" => ThemePreference.Dark,
                _ => ThemePreference.Auto
            };
        }

        ThemePreference active = preference;
        if (preference == ThemePreference.Auto)
        {
            systemTheme ??= await jsRuntime.InvokeAsync<string>("detectSystemTheme");
            active = systemTheme == "dark" ? ThemePreference.Dark : ThemePreference.Light;
        }

        string theme = active == ThemePreference.Dark ? CurrentDarkTheme : CurrentLightTheme;
        await ApplyThemeAsync(preference, active, theme);
    }

    public async Task SetDifferentThemeAsync(string theme)
    {
        ThemePreference preference = theme.Contains("dark", StringComparison.OrdinalIgnoreCase)
            ? ThemePreference.Dark
            : ThemePreference.Light;
        await StorePreferenceAsync(preference);
        await ApplyThemeAsync(preference, preference, theme);
    }

    private ValueTask StorePreferenceAsync(ThemePreference preference) =>
        jsRuntime.InvokeVoidAsync("setStoredThemePreference", preference.ToString().ToLowerInvariant());

    private Task ApplyThemeAsync(ThemePreference preference, ThemePreference active, string theme)
    {
        CurrentPreference = preference;
        CurrentActive = active;
        themeService.SetTheme(theme);
        // A new preference can resolve to the same stylesheet, e.g. Dark to Auto at night.
        return ThemeChangeRequested is { } changed
            ? Task.WhenAll(changed.GetInvocationList().Cast<Func<string, Task>>().Select(handler => handler(theme)))
            : Task.CompletedTask;
    }

    private string CurrentLightTheme => themeService.Theme.ToLowerInvariant() switch
    {
        "dark" => "default",
        "material-dark" => "material",
        "fluent-dark" => "fluent",
        "material3-dark" => "material3",
        "software-dark" => "software",
        "humanistic-dark" => "humanistic",
        "standard-dark" => "standard",
        _ => themeService.Theme
    };

    private string CurrentDarkTheme => themeService.Theme.ToLowerInvariant() switch
    {
        "default" => "dark",
        "material" => "material-dark",
        "fluent" => "fluent-dark",
        "material3" => "material3-dark",
        "software" => "software-dark",
        "humanistic" => "humanistic-dark",
        "standard" => "standard-dark",
        _ => themeService.Theme
    };
}
