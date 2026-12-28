using AditiKraft.Krafter.Contracts.Common;
using AditiKraft.Krafter.Contracts.Common.Enums;
using AditiKraft.Krafter.UI.Web.Client.Common.Models;

namespace AditiKraft.Krafter.UI.Web.Client.Infrastructure.Services;

public class MenuService
{
    public IEnumerable<Menu> Menus { get; } =
    [
        new Menu
        {
            Name = "Home",
            Path = "/",
            Icon = "home",
            Title = "Home",
            Description = "Open your workspace and account settings.",
            Tags = ["workspace", "overview"]
        },
        new Menu
        {
            Name = "Account",
            Icon = "account_circle",
            Expanded = true,
            Children =
            [
                new Menu
                {
                    Name = "Passkeys",
                    Path = "account/passkeys",
                    Icon = "key",
                    Description = "Sign in with a fingerprint, face scan or device PIN.",
                    Tags = ["security", "passkeys", "sign-in"]
                },
                new Menu
                {
                    Name = "Two-factor authentication",
                    Path = "account/two-factor",
                    Icon = "verified_user",
                    Description = "Add a verification step with an authenticator app.",
                    Tags = ["security", "2fa", "mfa", "authenticator"]
                },
                new Menu
                {
                    Name = "Change password",
                    Path = "account/change-password",
                    Icon = "lock",
                    Description = "Update the password you use to sign in.",
                    Tags = ["security", "password"]
                },
                new Menu
                {
                    Name = "Appearance",
                    Path = "appearance",
                    Icon = "contrast",
                    Description = "Choose a theme and set the reading direction.",
                    Tags = ["theme", "light", "dark", "rtl"]
                }
            ]
        },
        new Menu
        {
            Name = "Administration",
            Icon = "tune",
            Expanded = true,
            Children = new[]
            {
                new Menu
                {
                    Name = "Users",
                    Path = ApiRoutes.Users,
                    Title = "User Management",
                    Description = "Review user profiles and account status.",
                    Icon = "people",
                    Tags = new[] { "users", "accounts", "profiles", "authentication" },
                    Permission = PermissionDefinition.NameFor(PermissionAction.View, PermissionResource.Users)
                },
                new Menu
                {
                    Name = "Roles",
                    Path = ApiRoutes.Roles,
                    Title = "Role Management",
                    Description = "Review roles and the permissions they grant.",
                    Icon = "admin_panel_settings",
                    Tags = new[] { "roles", "permissions", "access control", "user groups" },
                    Permission = PermissionDefinition.NameFor(PermissionAction.View, PermissionResource.Roles)
                },
                new Menu
                {
                    Name = "Tenants",
                    Path = ApiRoutes.Tenants,
                    Icon = "business",
                    Permission = PermissionDefinition.NameFor(PermissionAction.View, PermissionResource.Tenants),
                    Title = "Tenant Management",
                    Description = "Check tenant access and expiration dates.",
                    Tags = new[] { "tenants", "multi-tenancy", "organizations", "clients" }
                }
            }.Where(item => TenantSettings.TenancyMode != TenancyMode.Single || item.Path != ApiRoutes.Tenants).ToArray()
        }
    ];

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
            return Menus;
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
                Children = category.Children?.Where(child => Filter(category) || DeepFilter(child)).Select(menu => new Menu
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
            e.SelectMany(c => c.Children?.Any() == true ? Flatten(c.Children) : new[] { c });

        return Flatten(Menus)
            .FirstOrDefault(menu => menu.Path == uri.AbsolutePath || $"/{menu.Path}" == uri.AbsolutePath);
    }

    public string TitleFor(Menu menu) => menu.Title ?? menu.Name;

    public string DescriptionFor(Menu menu) => menu.Description;
}
