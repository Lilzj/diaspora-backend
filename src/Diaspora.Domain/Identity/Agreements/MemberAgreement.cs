using Diaspora.SharedKernel;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Primitives;

namespace Diaspora.Domain.Identity.Agreements;

/// <summary>One member's agreement to one version of one text.</summary>
public sealed record MemberAgreementId(Guid Value) : StronglyTypedId(Value)
{
    public static MemberAgreementId New() => new(Guid.NewGuid());

    public static MemberAgreementId From(Guid value) => new(value);
}

/// <summary>
/// That a member agreed to the Terms or to the Privacy Policy: which version, when, and where they were asked
/// (owner's decision, 23 Dec 2026).
/// <para>
/// Only ever added to. There is no mutator here and no update in the repository, so what somebody agreed to
/// cannot be rewritten afterwards; a newer version is a second record. The words are the platform's own, kept by
/// version and never changed, which is what makes a version enough to say what was read.
/// </para>
/// <para>
/// It holds no internet address and no device: neither says anything about what was agreed to.
/// </para>
/// </summary>
public sealed class MemberAgreement : AggregateRoot<MemberAgreementId>
{
    public const int MaxDocumentLength = 32;
    public const int MaxVersionLength = 32;
    public const int MaxPlaceLength = 32;

    /// <summary>The texts a member can agree to, in the order they are shown.</summary>
    public static class Documents
    {
        public const string Terms = "terms";
        public const string Privacy = "privacy";

        public static readonly IReadOnlyList<string> All = [Terms, Privacy];
    }

    /// <summary>Where a member can be asked.</summary>
    public static class Places
    {
        /// <summary>While making the account.</summary>
        public const string SignUp = "sign-up";

        /// <summary>Later, on opening the app with an account they already had.</summary>
        public const string SignIn = "sign-in";

        public static readonly IReadOnlyList<string> All = [SignUp, SignIn];
    }

    public UserId UserId { get; private set; } = default!;

    /// <summary>One of <see cref="Documents"/>.</summary>
    public string Document { get; private set; } = string.Empty;

    public string Version { get; private set; } = string.Empty;

    public DateTimeOffset AgreedAt { get; private set; }

    /// <summary>One of <see cref="Places"/>.</summary>
    public string Place { get; private set; } = string.Empty;

    private MemberAgreement() { }

    private MemberAgreement(
        MemberAgreementId id, UserId userId, string document, string version, string place, DateTimeOffset agreedAt)
        : base(id)
    {
        UserId = userId;
        Document = document;
        Version = version;
        Place = place;
        AgreedAt = agreedAt;
    }

    public static MemberAgreement Record(
        UserId userId, string document, string version, string place, DateTimeOffset agreedAt)
    {
        ArgumentNullException.ThrowIfNull(userId);
        Guard.Against.NullOrWhiteSpace(version);
        Guard.Against.MaxLength(version, MaxVersionLength);

        if (!Documents.All.Contains(document))
        {
            throw new ArgumentException($"There is no text called '{document}' to agree to.", nameof(document));
        }

        if (!Places.All.Contains(place))
        {
            throw new ArgumentException($"Nobody is asked to agree at '{place}'.", nameof(place));
        }

        return new MemberAgreement(MemberAgreementId.New(), userId, document, version, place, agreedAt);
    }
}
