using AditiKraft.Krafter.UI.Web.Client.Infrastructure.SignalR;

namespace AditiKraft.Krafter.UI.Web.Client.Common.Components.Layout;

public partial class Notifications(SignalRService signalRService) : IDisposable
{
    private readonly List<string> _messages = [];

    protected override void OnInitialized() => signalRService.MessageReceived += OnMessageReceived;

    private void OnMessageReceived(string user, string message)
    {
        _ = InvokeAsync(() =>
        {
            _messages.Insert(0, $"{user}: {message}");
            StateHasChanged();
        });
    }

    public void Dispose() => signalRService.MessageReceived -= OnMessageReceived;
}
