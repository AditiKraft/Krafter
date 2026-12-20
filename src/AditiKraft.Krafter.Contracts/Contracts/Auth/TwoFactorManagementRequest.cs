using AditiKraft.Krafter.Contracts.Common.Auth;
using FluentValidation;

namespace AditiKraft.Krafter.Contracts.Contracts.Auth;

public class TwoFactorManagementRequest
{
    public string Password { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string? EnrollmentEmailId { get; set; }
    public bool UseRecoveryCode { get; set; }
}

public sealed class TwoFactorManagementRequestValidator : AbstractValidator<TwoFactorManagementRequest>
{
    public TwoFactorManagementRequestValidator()
    {
        RuleFor(x => x.Password).MaximumLength(PasswordLimits.MaximumLength);
        RuleFor(x => x.EnrollmentEmailId).MaximumLength(64);
        RuleFor(x => x.Code).MaximumLength(128);
        RuleFor(x => x.Code).NotEmpty().WithMessage("Enter your password or verification code.")
            .When(x => string.IsNullOrWhiteSpace(x.Password) || x.UseRecoveryCode || x.EnrollmentEmailId is not null);
    }
}
