using Diaspora.Application.Identity.Abstractions;
using Diaspora.Application.Identity.Validation;
using Diaspora.Domain.Identity.Verification;
using FluentValidation;

namespace Diaspora.Application.Identity.Commands.PhoneVerification.ResendOtp;

public sealed class ResendOtpCommandValidator : IdentityValidator<ResendOtpCommand>
{
    public ResendOtpCommandValidator(ILocalizedMessageProvider messages) : base(messages)
    {
        RuleFor(command => command.PhoneNumber)
            .NotEmpty().WithMessage(Message(IdentityMessageKeys.PhoneRequired));

        // `SignIn` is refused: sign-in by code was removed on 5 Oct 2026, and with no challenge to
        // replace, a resend issues a fresh one, so this route would still text a code nobody
        // can redeem to any registered number.
        //
        // `PhoneChange` is refused too (20 Dec 2026). The parser does not know it, and this says it
        // must not be reached even if it learns the app's `changePhone`: a change code is asked for
        // with the password at `POST /auth/phone/change`, and this route is anonymous.
        RuleFor(command => command.Purpose)
            .Must(value => IdentityValueParser.TryParseOtpPurpose(value, out var purpose)
                           && purpose is not (OtpPurpose.SignIn or OtpPurpose.PhoneChange))
            .WithMessage(Message(IdentityMessageKeys.OtpPurposeUnknown));
    }
}
