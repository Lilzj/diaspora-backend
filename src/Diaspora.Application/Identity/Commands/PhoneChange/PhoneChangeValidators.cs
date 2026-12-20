using Diaspora.Application.Identity.Abstractions;
using Diaspora.Application.Identity.Commands.PhoneVerification.VerifyPhone;
using Diaspora.Application.Identity.Validation;
using Diaspora.SharedKernel.ValueObjects;
using FluentValidation;

namespace Diaspora.Application.Identity.Commands.PhoneChange;

/// <summary>The number is read by the value object registration uses, so both accept the same numbers.</summary>
public sealed class RequestPhoneChangeCommandValidator : IdentityValidator<RequestPhoneChangeCommand>
{
    public RequestPhoneChangeCommandValidator(ILocalizedMessageProvider messages) : base(messages)
    {
        RuleFor(command => command.PhoneNumber)
            .NotEmpty().WithMessage(Message(IdentityMessageKeys.PhoneRequired))
            .Must(value => PhoneNumber.TryCreate(value, out _))
            .WithMessage(Message(IdentityMessageKeys.PhoneFormat));

        RuleFor(command => command.CurrentPassword)
            .NotEmpty().WithMessage(Message(IdentityMessageKeys.CurrentPasswordRequired));
    }
}

public sealed class ConfirmPhoneChangeCommandValidator : IdentityValidator<ConfirmPhoneChangeCommand>
{
    public ConfirmPhoneChangeCommandValidator(ILocalizedMessageProvider messages) : base(messages)
    {
        RuleFor(command => command.PhoneNumber)
            .NotEmpty().WithMessage(Message(IdentityMessageKeys.PhoneRequired))
            .Must(value => PhoneNumber.TryCreate(value, out _))
            .WithMessage(Message(IdentityMessageKeys.PhoneFormat));

        RuleFor(command => command.Code)
            .NotEmpty().WithMessage(Message(IdentityMessageKeys.OtpRequired))
            .Must(code => code is not null &&
                          code.Trim().Length == VerifyPhoneCommandValidator.ExpectedCodeLength &&
                          code.Trim().All(char.IsAsciiDigit))
            .WithMessage(Message(IdentityMessageKeys.OtpFormat, VerifyPhoneCommandValidator.ExpectedCodeLength));
    }
}
