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
        RuleFor(x => x.CeremonyId).NotEmpty().MaximumLength(128);
        RuleFor(x => x.CredentialJson).NotEmpty().MaximumLength(131072);
    }
}
