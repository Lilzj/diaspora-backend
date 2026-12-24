using Diaspora.Contracts.Media.V1;
using Diaspora.Modules.Trust.Application.Services;
using Diaspora.Modules.Trust.Domain;
using Diaspora.Modules.Trust.Persistence;
using Diaspora.Operations.Policies;
using Diaspora.Platform.Operations.Policies;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using Diaspora.UnitTests.Common;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Trust;

/// <summary>
/// The files a check or an appeal was sent with, 23 Dec 2026. That they are kept while somebody has to look at them and
/// deleted thirty days after the answer is tested over HTTP. Here is what no request shows: how one pass gets through a
/// long list, and what two unusual hosts do.
/// </summary>
public sealed class ReviewFilesTests
{
    private static readonly UserId Member = UserId.New();

    private readonly IVerificationRequestRepository _checks = Substitute.For<IVerificationRequestRepository>();
    private readonly IAppealRepository _appeals = Substitute.For<IAppealRepository>();
    private readonly FakeClock _clock = new();
    private readonly Shelf _shelf = new();

    public ReviewFilesTests()
    {
        _checks.ListFilesAsync(default!).ReturnsForAnyArgs([]);
        _appeals.ListFilesAsync(default!, default).ReturnsForAnyArgs([]);
    }

    /// <summary>
    /// The oldest come first, and those a review still needs stay at the front of the list. A pass that read the front
    /// of it again and again would never get to the rest.
    /// </summary>
    [Theory]
    [InlineData(500, 130)]
    [InlineData(40, 40)]
    public async Task One_pass_goes_past_what_is_needed_and_lets_go_of_the_rest_up_to_its_limit(int most, int expected)
    {
        var needed = Enumerable.Range(0, 120).Select(_ => Guid.NewGuid()).ToList();
        var over = Enumerable.Range(0, 130).Select(_ => Guid.NewGuid()).ToList();
        _shelf.Kept.AddRange([.. needed, .. over]);

        _checks.ListFilesAsync(default!).ReturnsForAnyArgs(call =>
            [.. needed.Intersect(call.Arg<IReadOnlyCollection<Guid>>()).Select(file => new ReviewFile(
                file, Guid.NewGuid(), Member, IsOpen: true, _clock.UtcNow.AddYears(-1)))]);

        var letGo = await Files(_shelf).LetGoAsync(_clock.UtcNow.AddDays(-30), most, _shelf.SaveAsync);

        letGo.Should().Be(expected);
        _shelf.Kept.Should().Equal([.. needed, .. over.Skip(expected)]);
    }

    /// <summary>Taking the check in would lose its documents two days later, and nobody would know why.</summary>
    [Fact]
    public async Task A_host_with_nothing_to_keep_files_takes_in_no_check_that_has_some()
    {
        var bare = Check();
        var documented = Check();
        documented.AttachDocument(
            VerificationDocumentType.Passport, MediaFileReference.To(Guid.NewGuid()), _clock.UtcNow);

        (await Files().KeepAsync(bare)).Should().BeTrue();

        var keeping = () => Files().KeepAsync(documented);
        await keeping.Should().ThrowAsync<InvalidOperationException>();
    }

    /// <summary>
    /// A photo that was uploaded for an appeal is kept for nothing else (24 Dec 2026), so whatever keeps the files is told
    /// which of the two is asking.
    /// </summary>
    [Fact]
    public async Task A_check_and_an_appeal_each_say_which_of_the_two_they_are()
    {
        var photo = MediaFileReference.To(Guid.NewGuid());
        var check = Check();
        check.AttachDocument(VerificationDocumentType.Passport, photo, _clock.UtcNow);
        var appeal = Appeal.File(Member, AppealType.Verification, check.Id.Value.ToString(), "It is mine.", _clock.UtcNow);
        appeal.AttachEvidence(photo);

        await Files(_shelf).KeepAsync(check);
        await Files(_shelf).KeepAsync(Check(), check);
        await Files(_shelf).KeepAsync(appeal);

        _shelf.AskedForAnAppeal.Should().Equal(false, false, true);
    }

    /// <summary>What looks for a file compares the text its row was written with.</summary>
    [Fact]
    public void However_a_client_spells_a_file_its_row_has_the_one_spelling()
    {
        var upload = Guid.NewGuid();
        var spelled = $" MEDIA:{upload.ToString("N").ToUpperInvariant()} ";
        var check = Check().WithSelfie(spelled);
        check.AttachDocument(VerificationDocumentType.Passport, spelled, _clock.UtcNow);
        var appeal = Appeal.File(Member, AppealType.Verification, check.Id.Value.ToString(), "It is mine.", _clock.UtcNow);
        appeal.AttachEvidence(spelled);

        new[] { check.SelfieStorageKey, check.Documents[0].StorageKey, appeal.EvidenceKeys[0] }
            .Should().OnlyContain(written => written == MediaFileReference.To(upload));
        check.HasFile(spelled).Should().BeTrue("sent again, it is no answer to a reviewer");
    }

    [Fact]
    public void Without_a_period_no_file_has_had_its_time()
    {
        var check = Check();
        check.AutoReject("test", VerificationRejectionReason.ILLEGIBLE_DOCUMENT, "The photo could not be read.", _clock.UtcNow);
        _clock.Advance(TimeSpan.FromDays(3650));

        Files(new OperationalPolicyCatalog([]), _shelf).AreKept(check).Should().BeTrue();
        Files(_shelf).AreKept(check).Should().BeFalse();
    }

    private VerificationRequest Check()
    {
        var check = VerificationRequest.Open(Member, VerificationType.Identity, _clock.UtcNow);
        check.Queue(_clock.UtcNow);

        return check;
    }

    private ReviewFiles Files(params IReviewFileKeeper[] keepers) =>
        Files(new OperationalPolicyCatalog([new PlatformOperationalPolicyContributor()]), keepers);

    private ReviewFiles Files(IOperationalPolicyCatalog policies, params IReviewFileKeeper[] keepers) =>
        new(_checks, _appeals, keepers, policies, _clock);

    /// <summary>What is kept, oldest first. As with rows, a file that was let go of is on the list until the save.</summary>
    private sealed class Shelf : IReviewFileKeeper
    {
        private readonly HashSet<Guid> _letGo = [];

        public List<Guid> Kept { get; } = [];

        public List<bool> AskedForAnAppeal { get; } = [];

        public Task<bool> KeepAsync(
            Guid reviewId,
            Guid uploadedBy,
            IReadOnlyCollection<Guid> mediaIds,
            bool isAppeal,
            CancellationToken cancellationToken)
        {
            AskedForAnAppeal.Add(isAppeal);

            return Task.FromResult(true);
        }

        public Task<IReadOnlyList<Guid>> ListKeptAsync(
            DateTimeOffset uploadedBefore, int skip, int take, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Guid>>([.. Kept.Skip(skip).Take(take)]);

        public Task<int> LetGoAsync(IReadOnlyCollection<Guid> mediaIds, CancellationToken cancellationToken) =>
            Task.FromResult(mediaIds.Count(_letGo.Add));

        public Task SaveAsync(CancellationToken cancellationToken)
        {
            Kept.RemoveAll(_letGo.Contains);

            return Task.CompletedTask;
        }
    }
}
