using AditiKraft.Krafter.Contracts.Common;
using AditiKraft.Krafter.Contracts.Common.Enums;
using AditiKraft.Krafter.UI.Web.Client.Common.Models;

namespace AditiKraft.Krafter.UI.Web.Client.Infrastructure.Services;

public class MenuService
{
    private Menu[] allMenus = new[]
    {
        new Menu
        {
            Name = "Home",
            Path = "/",
            Icon = "home",
            Title = "Manage Courses",
            Description =
                "Manage courses, including creation, updates, and access control for course listings.",
            Tags = new[] { "manage", "courses", "processes", "process" }
        },
        new Menu
        {
            Name = "Account",
            Icon = "account_circle",
            Children = new[]
            {
                new Menu
                {
                    Name = "Passkeys",
                    Path = "account/passkeys",
                    Icon = "key",
                    Title = "Passkeys",
                    Tags = new[] { "security", "passkeys", "sign-in" }
                },
                new Menu
                {
                    Name = "Two-factor authentication",
                    Path = "account/two-factor",
                    Icon = "security",
                    Title = "Account security",
                    Tags = new[] { "security", "2fa", "authenticator" }
                },
                new Menu
                {
                    Name = "Users",
                    Path = ApiRoutes.Users,
                    Title = "User Management",
                    Description = "Manage user accounts, including creation, updates, and access control.",
                    Icon = "people",
                    Tags = new[] { "users", "accounts", "profiles", "authentication" },
                    Permission = PermissionDefinition.NameFor(PermissionAction.View, PermissionResource.Users)
                },
                new Menu
                {
                    Name = "Roles",
                    Path = ApiRoutes.Roles,
                    Title = "Role Management",
                    Description = "Manage user roles and associated permissions within the system.",
                    Icon = "admin_panel_settings",
                    Tags = new[] { "roles", "permissions", "access control", "user groups" },
                    Permission = PermissionDefinition.NameFor(PermissionAction.View, PermissionResource.Roles)
                }
            }
        },
        new Menu
        {
            Name = "Tenants",
            Path = ApiRoutes.Tenants,
            Icon = "business",
            Permission = PermissionDefinition.NameFor(PermissionAction.View, PermissionResource.Tenants),
            Title = "Tenant Management",
            Description = "Manage multiple tenants within the system, including creation and updates.",
            Tags = new[] { "tenants", "multi-tenancy", "organizations", "clients" }
        }
    };

    public IEnumerable<Menu> Menus =>
        TenantSettings.TenancyMode == TenancyMode.Single
            ? allMenus.Where(menu => menu.Path != ApiRoutes.Tenants)
            : allMenus;

    public static bool IsVisible(Menu menu, ICollection<string>? permissions)
    {
        if (!string.IsNullOrWhiteSpace(menu.Permission) && permissions?.Contains(menu.Permission) != true)
        {
            return false;
        }

        return menu.Children?.Any() == true
            ? menu.Children.Any(child => IsVisible(child, permissions))
            : !string.IsNullOrWhiteSpace(menu.Path);
    }

    public IEnumerable<Menu> Filter(string term)
    {
        if (string.IsNullOrEmpty(term))
        {
            return allMenus;
        }

        bool Contains(string value) => value != null && value.Contains(term, StringComparison.OrdinalIgnoreCase);
        bool Filter(Menu menu) => Contains(menu.Name) || (menu.Tags != null && menu.Tags.Any(Contains));
        bool DeepFilter(Menu menu) => Filter(menu) || menu.Children?.Any(Filter) == true;

        return Menus.Where(category => category.Children?.Any(DeepFilter) == true || Filter(category))
            .Select(category => new Menu
            {
                Name = category.Name,
                Path = category.Path,
                Icon = category.Icon,
                Permission = category.Permission,
                Expanded = true,
                Children = category.Children?.Where(DeepFilter).Select(menu => new Menu
                {
                    Name = menu.Name,
                    Path = menu.Path,
                    Icon = menu.Icon,
                    Expanded = true,
                    Permission = menu.Permission,
                    Children = menu.Children
                }).ToArray()
            }).ToList();
    }

    public Menu? FindCurrent(Uri uri)
    {
        IEnumerable<Menu> Flatten(IEnumerable<Menu> e) =>
            e.SelectMany(c => c.Children != null ? Flatten(c.Children) : new[] { c });

        return Flatten(Menus)
            .FirstOrDefault(menu => menu.Path == uri.AbsolutePath || $"/{menu.Path}" == uri.AbsolutePath);
    }

    public string TitleFor(Menu menu)
    {
        if (menu != null && menu.Name != "Overview")
        {
            return menu.Title ?? $"Blazor {menu.Name} Component | Free UI Components by Radzen";
        }

        return "Free Blazor Components | 70+ UI controls by Radzen";
    }

    public string DescriptionFor(Menu menu) => menu?.Description ??
                                               "The Radzen Blazor component library provides more than 70 UI controls for building rich ASP.NET Core web applications.";
}

