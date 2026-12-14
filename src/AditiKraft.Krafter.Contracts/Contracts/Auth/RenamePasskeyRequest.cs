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
        RuleFor(x => x.CredentialId).NotEmpty().MaximumLength(1364);
        RuleFor(x => x.Name).NotEmpty().MaximumLength(100).Must(TextValue.IsValid);
    }
}
