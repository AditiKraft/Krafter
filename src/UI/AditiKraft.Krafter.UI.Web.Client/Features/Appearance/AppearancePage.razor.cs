namespace AditiKraft.Krafter.UI.Web.Client.Features.Appearance;

public partial class AppearancePage(ThemeService themeService, ThemeManager themeManager) : ComponentBase, IDisposable
{
    protected override void OnInitialized() => themeService.ThemeChanged += OnThemeChanged;

    private void OnThemeChanged() => _ = InvokeAsync(StateHasChanged);

    public void Dispose() => themeService.ThemeChanged -= OnThemeChanged;
}
