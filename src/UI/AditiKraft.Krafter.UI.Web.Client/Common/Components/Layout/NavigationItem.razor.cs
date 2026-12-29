using AditiKraft.Krafter.UI.Web.Client.Common.Models;

namespace AditiKraft.Krafter.UI.Web.Client.Common.Components.Layout;

public partial class NavigationItem
{
    [EditorRequired]
    [Parameter]
    public Menu Example { get; set; } = default!;

    [Parameter] public RenderFragment? ChildContent { get; set; }
    [Parameter] public EventCallback<bool> ExpandedChanged { get; set; }

    [Parameter] public bool Expanded { get; set; }

    private NavLinkMatch Match => Example.Path == "/" ? NavLinkMatch.All : NavLinkMatch.Prefix;

    private string? GetUrl()
    {
        return string.IsNullOrEmpty(Example.Path) ? null : Example.Path;
    }
}

