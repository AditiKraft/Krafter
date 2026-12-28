namespace AditiKraft.Krafter.UI.Web.Client.Common.Components.Brand;

public partial class Logo(ThemeManager themeManager) : IDisposable
{
    [Parameter] public LogoSize Size { get; set; } = LogoSize.Medium;

    [Parameter] public LogoOrientation Orientation { get; set; } = LogoOrientation.Horizontal;

    private string GetSource()
    {
        string scale = Size switch
        {
            LogoSize.ExtraSmall => "xs",
            LogoSize.Small => "s",
            LogoSize.Large => "l",
            LogoSize.ExtraLarge => "xl",
            _ => "m"
        };
        string orientation = Orientation == LogoOrientation.Vertical ? "vertical" : "horizontal";
        string color = themeManager.CurrentActive == ThemeManager.ThemePreference.Dark ? "dark" : "light";
        return $"brand/logos/{orientation}/logo-{orientation}-{scale}-{color}.svg";
    }

    protected override void OnInitialized() => themeManager.ThemeChangeRequested += OnThemeChanged;

    private Task OnThemeChanged(string _) => InvokeAsync(StateHasChanged);

    public void Dispose() => themeManager.ThemeChangeRequested -= OnThemeChanged;
}

public enum LogoSize
{
    ExtraSmall = 0,
    Small = 1,
    Medium = 2,
    Large = 3,
    ExtraLarge = 4
}

public enum LogoOrientation
{
    Horizontal = 0,
    Vertical = 1
}
