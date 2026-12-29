namespace AditiKraft.Krafter.UI.Web.Client.Common.Components.Brand;

public partial class LoadingIndicator
{
    [Parameter] public LoadingIndicatorSize Size { get; set; } = LoadingIndicatorSize.Medium;

    private string GetSource()
    {
        string scale = Size switch
        {
            LoadingIndicatorSize.ExtraSmall => "xs",
            LoadingIndicatorSize.Small => "s",
            LoadingIndicatorSize.Large => "l",
            LoadingIndicatorSize.ExtraLarge => "xl",
            _ => "m"
        };
        return $"brand/loading-indicators/loading-indicator-{scale}.svg";
    }
}

public enum LoadingIndicatorSize
{
    ExtraSmall = 0,
    Small = 1,
    Medium = 2,
    Large = 3,
    ExtraLarge = 4
}
