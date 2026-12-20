using AditiKraft.Krafter.Contracts.Common.Auth;
using FluentValidation;

namespace AditiKraft.Krafter.Contracts.Contracts.Auth;

public sealed class PasskeyLoginRequest
{
    public string CeremonyId { get; set; } = string.Empty;
    public string CredentialJson { get; set; } = string.Empty;
}

public sealed class PasskeyLoginRequestValidator : AbstractValidator<PasskeyLoginRequest>
{
    public PasskeyLoginRequestValidator()
    {
        RuleFor(x => x.CeremonyId).NotEmpty().MaximumLength(PasskeyLimits.MaximumCeremonyIdLength);
        RuleFor(x => x.CredentialJson).NotEmpty().MaximumLength(PasskeyLimits.MaximumCredentialJsonLength);
    }
}
