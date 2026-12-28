using AditiKraft.Krafter.Contracts.Common;
using AditiKraft.Krafter.UI.Web.Client.Common.Components.Dialogs;
using AditiKraft.Krafter.UI.Web.Client.Common.Models;

namespace AditiKraft.Krafter.UI.Web.Client.Features.Roles;

public partial class Roles(
    ApiCallService api,
    IRolesApi rolesApi,
    DialogService dialogService) : ComponentBase
{
    public const string RoutePath = ApiRoutes.Roles;
    private RadzenDataGrid<RoleDto> _grid = default!;
    private bool _isLoading = true;

    private readonly GetRequestInput _requestInput = new();
    public string IdentifierBasedOnPlacement = string.Empty;

    protected override async Task OnInitializedAsync()
    {
        IdentifierBasedOnPlacement = nameof(Roles);

        LocalAppState.CurrentPageTitle = "Roles";

        await GetListAsync();
    }

    private Response<PaginationResponse<RoleDto>>? _response = new() { Data = new PaginationResponse<RoleDto>() };

    private async Task GetListAsync(bool resetPaginationData = false)
    {
        _isLoading = true;
        if (resetPaginationData)
        {
            _requestInput.SkipCount = 0;
        }

        _response = await api.CallAsync(() => rolesApi.GetRolesAsync(_requestInput));

        _isLoading = false;
        await InvokeAsync(StateHasChanged);
    }

    private async Task AddRoleAsync()
    {
        object? result = await dialogService.OpenAsync<CreateOrUpdateRole>("Add role",
            new Dictionary<string, object> { { "UserDetails", new RoleDto { Name = string.Empty, Description = string.Empty } } },
            EditorDialogBase.CreateOptions());
        if (result is true)
        {
            await GetListAsync();
        }
    }

    private async Task UpdateRoleAsync(RoleDto user)
    {
        object? result = await dialogService.OpenAsync<CreateOrUpdateRole>($"Edit role · {user.Name}",
            new Dictionary<string, object> { { "UserDetails", user } },
            EditorDialogBase.CreateOptions());
        if (result is true)
        {
            await GetListAsync();
        }
    }

    private async Task DeleteRoleAsync(RoleDto roleDto)
    {
        bool? confirmed = await dialogService.Confirm(
            $"Delete the role “{roleDto.Name}”?",
            "Delete role",
            ConfirmationOptions.Destructive("Delete"));

        if (confirmed == true)
        {
            Response result = await api.CallAsync(
                () => rolesApi.DeleteRoleAsync(roleDto.Id),
                successMessage: "Role deleted successfully");

            if (!result.IsError)
            {
                await GetListAsync();
            }
        }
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

    private Task SearchAsync(string query)
    {
        _requestInput.Query = query;
        return _grid.FirstPage(true);
    }
}
