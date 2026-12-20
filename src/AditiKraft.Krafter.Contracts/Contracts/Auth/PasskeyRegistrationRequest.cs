using AditiKraft.Krafter.Contracts.Common.Auth;
using AditiKraft.Krafter.Contracts.Common.Validation;
using FluentValidation;

namespace AditiKraft.Krafter.Contracts.Contracts.Auth;

public sealed class PasskeyRegistrationRequest
{
    public string CeremonyId { get; set; } = string.Empty;
    public string CredentialJson { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
}

public sealed class PasskeyRegistrationRequestValidator : AbstractValidator<PasskeyRegistrationRequest>
{
    public PasskeyRegistrationRequestValidator()
    {
        RuleFor(x => x.CeremonyId).NotEmpty().MaximumLength(PasskeyLimits.MaximumCeremonyIdLength);
        RuleFor(x => x.CredentialJson).NotEmpty().MaximumLength(PasskeyLimits.MaximumCredentialJsonLength);
        RuleFor(x => x.Name).NotEmpty().MaximumLength(PasskeyLimits.MaximumNameLength).Must(TextValue.IsValid);
    }
}
