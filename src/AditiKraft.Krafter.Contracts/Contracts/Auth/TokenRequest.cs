using AditiKraft.Krafter.Contracts.Common.Auth;
using FluentValidation;

namespace AditiKraft.Krafter.Contracts.Contracts.Auth;

public class TokenRequest
{
    public string Email { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public bool IsExternalLogin { get; set; } = false;
    public string? GoogleHandoff { get; set; }
    public string? GoogleBrowserNonce { get; set; }
}

public class TokenRequestValidator : AbstractValidator<TokenRequest>
{
    public TokenRequestValidator()
    {
        RuleFor(p => p.Email)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithMessage("Enter your email address.")
            .EmailAddress()
            .WithMessage("Enter a valid email address.");

        RuleFor(p => p.Password)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithMessage("Enter your password.")
            .MaximumLength(PasswordLimits.MaximumLength)
            .When(p => !p.IsExternalLogin);
    }
}
