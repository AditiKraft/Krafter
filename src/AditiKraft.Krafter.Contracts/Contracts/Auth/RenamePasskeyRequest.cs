using AditiKraft.Krafter.Contracts.Common.Auth;
using AditiKraft.Krafter.Contracts.Common.Validation;
using FluentValidation;

namespace AditiKraft.Krafter.Contracts.Contracts.Auth;

public sealed class RenamePasskeyRequest
{
    public string CredentialId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
}

public sealed class RenamePasskeyRequestValidator : AbstractValidator<RenamePasskeyRequest>
{
    public RenamePasskeyRequestValidator()
    {
        RuleFor(x => x.CredentialId).NotEmpty().MaximumLength(PasskeyLimits.MaximumEncodedCredentialIdLength);
        RuleFor(x => x.Name).NotEmpty().MaximumLength(PasskeyLimits.MaximumNameLength).Must(TextValue.IsValid);
    }
}
