using AditiKraft.Krafter.Contracts.Common;
using AditiKraft.Krafter.Contracts.Common.Enums;
using AditiKraft.Krafter.UI.Web.Client.Common.Components.Dialogs;
using AditiKraft.Krafter.UI.Web.Client.Common.Models;

namespace AditiKraft.Krafter.UI.Web.Client.Features.Tenants;

public partial class Tenants(
    ApiCallService api,
    ITenantsApi tenantsApi,
    DialogService dialogService,
    NavigationManager navigationManager,
    AppUrls urls
) : ComponentBase
{
    public const string RoutePath = ApiRoutes.Tenants;
    private RadzenDataGrid<TenantDto> _grid = default!;
    private bool _isLoading = true;
    private readonly GetRequestInput _requestInput = new();

    private Response<PaginationResponse<TenantDto>>? _response = new() { Data = new PaginationResponse<TenantDto>() };

    protected override async Task OnInitializedAsync()
    {
        if (TenantSettings.TenancyMode == TenancyMode.Single)
        {
            navigationManager.NavigateTo("/not-found");
            return;
        }

        LocalAppState.CurrentPageTitle = "Tenants";

        await GetListAsync();
    }

    private async Task GetListAsync(bool resetPaginationData = false)
    {
        _isLoading = true;
        if (resetPaginationData)
        {
            _requestInput.SkipCount = 0;
        }

        _response = await api.CallAsync(() => tenantsApi.GetTenantsAsync(_requestInput));
        _isLoading = false;
        await InvokeAsync(StateHasChanged);
    }

    private async Task AddAsync()
    {
        object? result = await dialogService.OpenAsync<CreateOrUpdateTenant>("Add tenant",
            new Dictionary<string, object> { { "TenantInput", new TenantDto { Name = string.Empty } } },
            EditorDialogBase.CreateOptions());
        if (result is true)
        {
            await GetListAsync();
        }
    }

    private async Task UpdateAsync(TenantDto tenant)
    {
        object? result = await dialogService.OpenAsync<CreateOrUpdateTenant>($"Edit tenant · {tenant.Name}",
            new Dictionary<string, object> { { "TenantInput", tenant } },
            EditorDialogBase.CreateOptions());
        if (result is true)
        {
            await GetListAsync();
        }
    }

    private async Task DeleteAsync(TenantDto input)
    {
        bool? confirmed = await dialogService.Confirm(
            $"Delete the tenant “{input.Name}”?",
            "Delete tenant",
            ConfirmationOptions.Destructive("Delete"));

        if (confirmed == true && !string.IsNullOrWhiteSpace(input.Id))
        {
            Response result = await api.CallAsync(
                () => tenantsApi.DeleteTenantAsync(input.Id),
                successMessage: "Tenant deleted successfully");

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
