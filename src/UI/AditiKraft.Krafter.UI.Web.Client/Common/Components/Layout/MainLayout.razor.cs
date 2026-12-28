namespace AditiKraft.Krafter.UI.Web.Client.Common.Components.Layout;

public partial class MainLayout(
    MenuService menuService,
    NavigationManager navigation,
#pragma warning disable CS9113 // Registers Radzen theme cookie persistence.
    CookieThemeService cookieThemeService
#pragma warning restore CS9113
) : IDisposable
{
    [CascadingParameter] public bool IsMobileDevice { get; set; }

    private ElementReference _main;
    private ElementReference _drawer;
    private ElementReference _menuButton;
    private bool _focusDrawer;
    private bool _desktopExpanded = true;
    private bool _mobileOpen;
    private string _search = string.Empty;
    private bool ShowMenu => IsMobileDevice ? _mobileOpen : _desktopExpanded;

    protected override void OnInitialized() => navigation.LocationChanged += OnLocationChanged;

    protected override void OnParametersSet()
    {
        if (!IsMobileDevice)
        {
            _mobileOpen = false;
        }
    }

    private void ToggleMenu()
    {
        if (IsMobileDevice)
        {
            _mobileOpen = !_mobileOpen;
            _focusDrawer = _mobileOpen;
        }
        else
        {
            _desktopExpanded = !_desktopExpanded;
        }
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_focusDrawer && _mobileOpen)
        {
            _focusDrawer = false;
            await _drawer.FocusAsync();
        }
    }

    private async Task CloseMenuAsync()
    {
        _mobileOpen = false;
        await _menuButton.FocusAsync();
    }

    private Task HandleKeyAsync(KeyboardEventArgs args) =>
        args.Key == "Escape" && _mobileOpen ? CloseMenuAsync() : Task.CompletedTask;

    private void OnLocationChanged(object? sender, LocationChangedEventArgs args)
    {
        _mobileOpen = false;
        _search = string.Empty;
        _ = InvokeAsync(StateHasChanged);
    }

    public void Dispose() => navigation.LocationChanged -= OnLocationChanged;
}
