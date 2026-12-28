using AditiKraft.Krafter.Contracts.Common;
using AditiKraft.Krafter.UI.Web.Client.Common.Components.Dialogs;
using AditiKraft.Krafter.UI.Web.Client.Common.Models;

namespace AditiKraft.Krafter.UI.Web.Client.Features.Users;

public partial class Users(
    DialogService dialogService,
    ApiCallService api,
    IUsersApi usersApi
) : ComponentBase
{
    public const string RoutePath = ApiRoutes.Users;
    private RadzenDataGrid<UserDto> _grid = default!;
    private readonly GetRequestInput _requestInput = new();

    private Response<PaginationResponse<UserDto>>? _response = new() { Data = new PaginationResponse<UserDto>() };

    private bool _isLoading = true;

    protected override async Task OnInitializedAsync()
    {
        LocalAppState.CurrentPageTitle = "Users";

        await GetListAsync();
    }

    private async Task LoadDataAsync(LoadDataArgs args)
    {
        _isLoading = true;
        await Task.Yield();
        _requestInput.SkipCount = args.Skip ?? 0;
        _requestInput.MaxResultCount = args.Top ?? 10;
        _requestInput.Filter = args.Filter;
        _requestInput.OrderBy = args.OrderBy;
        await GetListAsync();
    }

    private async Task GetListAsync(bool resetPaginationData = false)
    {
        _isLoading = true;
        if (resetPaginationData)
        {
            _requestInput.SkipCount = 0;
        }

        _response = await api.CallAsync(() => usersApi.GetUsersAsync(_requestInput));
        _isLoading = false;
        await InvokeAsync(StateHasChanged);
    }

    private async Task AddUserAsync()
    {
        object? result = await dialogService.OpenAsync<CreateOrUpdateUser>("Add user",
            new Dictionary<string, object> { { "UserInput", new UserDto() } },
            EditorDialogBase.CreateOptions());
        if (result is true)
        {
            await GetListAsync();
        }
    }

    private async Task UpdateUserAsync(UserDto user)
    {
        object? result = await dialogService.OpenAsync<CreateOrUpdateUser>($"Edit user · {user.FirstName}",
            new Dictionary<string, object> { { "UserInput", user } },
            EditorDialogBase.CreateOptions());
        if (result is true)
        {
            await GetListAsync();
        }
    }

    private Task SearchAsync(string query)
    {
        _requestInput.Query = query;
        return _grid.FirstPage(true);
    }
}
