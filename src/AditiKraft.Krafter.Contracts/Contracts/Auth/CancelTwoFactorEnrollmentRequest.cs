using FluentValidation;

namespace AditiKraft.Krafter.Contracts.Contracts.Auth;

public class CancelTwoFactorEnrollmentRequest
{
    public string EnrollmentId { get; set; } = default!;
}

public sealed class CancelTwoFactorEnrollmentRequestValidator : AbstractValidator<CancelTwoFactorEnrollmentRequest>
{
    public CancelTwoFactorEnrollmentRequestValidator()
    {
        RuleFor(x => x.EnrollmentId).NotEmpty().MaximumLength(128);
    }
}
