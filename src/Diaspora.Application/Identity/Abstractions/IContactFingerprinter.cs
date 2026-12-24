using Diaspora.SharedKernel.ValueObjects;

namespace Diaspora.Application.Identity.Abstractions;

/// <summary>
/// Turns an email address or a phone number into a code (23 Dec 2026).
/// <para>
/// The same address always gives the same code, however it is typed, because both value objects have one spelling. The
/// code cannot be turned back, and without the platform's key it cannot be found by trying every number there is.
/// </para>
/// </summary>
public interface IContactFingerprinter
{
    string Of(EmailAddress address);

    string Of(PhoneNumber number);
}
