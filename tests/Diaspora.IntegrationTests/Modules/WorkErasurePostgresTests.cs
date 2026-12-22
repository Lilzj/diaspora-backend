using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Creator.Application.Referrals;
using Diaspora.Modules.Creator.Domain.Creators;
using Diaspora.Modules.Creator.Domain.Earnings;
using Diaspora.Modules.Creator.Domain.Enums;
using Diaspora.Modules.Creator.Domain.Referrals;
using Diaspora.Modules.Jobs.Domain.Applications;
using Diaspora.Modules.Jobs.Domain.Candidates;
using Diaspora.Modules.Jobs.Domain.Employers;
using Diaspora.Modules.Jobs.Domain.Enums;
using Diaspora.Modules.Jobs.Domain.Identifiers;
using Diaspora.Modules.Jobs.Domain.Interviews;
using Diaspora.Modules.Jobs.Domain.Offers;
using Diaspora.Modules.Jobs.Domain.Postings;
using Diaspora.Modules.Jobs.Domain.Reports;
using Diaspora.Modules.Media.Domain.Assets;
using Diaspora.Modules.Media.Domain.Uploads;
using Diaspora.Modules.Media.Extensibility.Storage;
using Diaspora.Modules.Notifications.Domain.Notifications;
using Diaspora.Persistence;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// PR 5a's three providers — Jobs, Creator and Media — run by the platform's own account erasure on PostgreSQL
/// (22 Dec 2026).
/// <para>
/// The SQLite suite proves what each provider does; this proves the platform's erasure can run them where the
/// platform runs. They depend on its order: Jobs takes the files of what it deletes before Media is asked what is
/// left. And their reads lean on translations the two databases make differently — a member inside an owned list of
/// interviewers or of an employer's team, a grant held on somebody else's file, a note inside an application's
/// history. Skipped unless <see cref="PostgresTestDatabase"/> names a migrated, disposable database.
/// </para>
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class WorkErasurePostgresTests : IdentityTestBase<PostgresWebApplicationFactory>
{
    private const string Jobs = "/api/v1/jobs";
    private const string Media = "/api/v1/media";

    private static readonly string[] Modules = ["Jobs", "Creator", "Media"];

    private static readonly byte[] OnePixelPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public WorkErasurePostgresTests(PostgresWebApplicationFactory factory) : base(factory) { }

    [PostgresFact]
    public async Task The_platforms_erasure_runs_all_three_providers_on_postgres_and_leaves_other_people_what_is_theirs()
    {
        var referrer = await PersonAsync();
        await Factory.DrainOutboxAsync();
        var member = await PersonAsync(await CodeOfAsync(referrer.Id));
        var employer = await PersonAsync();
        var applicant = await PersonAsync();
        await Factory.DrainOutboxAsync();

        var world = await SeedAsync(member, employer, applicant);
        var id = UserId.From(member.Id);

        await Factory.DeletionDueAtAsync(member.Id, DateTimeOffset.UtcNow.AddMinutes(-1));

        AccountErasureReceipt preview;

        using (var scope = Factory.Services.CreateScope())
        {
            preview = await scope.ServiceProvider.GetRequiredService<IAccountErasureService>().PreviewAsync(member.Id);
        }

        preview.Failures.Should().NotContain(Modules,
            "every provider's preview runs on PostgreSQL; failures were {0}", string.Join(", ", preview.Failures));
        preview.ModulesWithoutErasureProvider.Should().NotContain(Modules);

        var receipt = await EraseAsync(member.Id);

        receipt.Failures.Should().NotContain(Modules,
            "every provider's erasure runs on PostgreSQL; failures were {0}", string.Join(", ", receipt.Failures));

        // What was promised is what was done. Media's own promise was made before Jobs took the files of what it
        // deleted, so there it is read off the receipt.
        foreach (var module in new[] { "Jobs", "Creator" })
        {
            Of(preview, module).ShouldMatchErasure(Of(receipt, module));
        }

        Of(preview, "Media").Outcome("files attached to what other people keep").Count.Should().Be(3);
        Of(receipt, "Media").Outcome("files attached to what other people keep").Should().Be((ErasureOutcome.Retained, 2),
            "the CV had gone with the application by then");
        Of(receipt, "Media").Outcome("uploads you never used or had deleted").Should().Be((ErasureOutcome.Deleted, 1));
        Of(receipt, "Media").Outcome("access to files other people gave you").Should().Be((ErasureOutcome.Deleted, 1));

        await Factory.DrainOutboxAsync();

        // Jobs, as somebody looking for work: nothing left, and the interview they sat on names nobody.
        await Factory.ReadAsync(async db =>
        {
            (await db.Set<CandidateProfile>().IgnoreQueryFilters().CountAsync(row => row.UserId == id)).Should().Be(0);
            (await db.Set<JobApplication>().IgnoreQueryFilters().CountAsync(row => row.ApplicantUserId == id)).Should().Be(0);
            (await db.Set<Interview>().IgnoreQueryFilters()
                .CountAsync(row => row.ApplicationId == JobApplicationId.From(world.OwnApplication))).Should().Be(0);
            (await db.Set<Interview>().AsNoTracking().SingleAsync(row => row.Id == InterviewId.From(world.Panel)))
                .Participants.Should().ContainSingle().Which.Name.Should().Be("Deleted member");
            (await db.Set<JobReport>().AsNoTracking().SingleAsync(row => row.PostingId == JobPostingId.From(world.TheirJob)))
                .IsReporterForgotten.Should().BeTrue();

            return true;
        });

        // And as somebody who hired: closed, told, and still there to read.
        await Factory.ReadAsync(async db =>
        {
            var closed = await db.Set<EmployerProfile>().AsNoTracking().AsSplitQuery()
                .SingleAsync(row => row.Id == EmployerProfileId.From(world.OwnEmployer));
            closed.Status.Should().Be(EmployerStatus.Closed);
            closed.HoldsOwnersDetails.Should().BeFalse();

            (await db.Set<JobPosting>().IgnoreQueryFilters().AsNoTracking().AsSplitQuery()
                    .Where(row => row.EmployerId == EmployerProfileId.From(world.OwnEmployer))
                    .ToListAsync())
                .Should().ContainSingle("the one nobody applied to went").Which.Status.Should().Be(JobStatus.Archived);
            (await db.Set<JobApplication>().AsNoTracking().AsSplitQuery()
                    .SingleAsync(row => row.Id == JobApplicationId.From(world.TheirApplication)))
                .Should().Match<JobApplication>(row => row.Status == ApplicationStatus.Rejected && row.EmployerNoteCount == 0);
            (await db.Set<JobOffer>().AsNoTracking()
                    .SingleAsync(row => row.ApplicationId == JobApplicationId.From(world.TheirApplication)))
                .Status.Should().Be(OfferStatus.Withdrawn);
            (await db.Set<Notification>().AsNoTracking()
                    .Where(row => row.RecipientUserId == UserId.From(applicant.Id))
                    .Select(row => row.TemplateKey)
                    .ToListAsync())
                .Should().Contain("jobs.application.employer-closed").And.Contain("jobs.offer.withdrawn");

            return true;
        });

        (await applicant.Client.GetAsync($"{Jobs}/{world.OwnJob}")).IsSuccessStatusCode.Should().BeTrue(
            "whoever applied can still open what they applied to");

        // Creator: emptied, the money whole, and the invitation somebody else made without a name on it.
        await Factory.ReadAsync(async db =>
        {
            (await db.Set<CreatorProfile>().AsNoTracking().SingleAsync(row => row.UserId == member.Id))
                .HoldsDetails("Deleted member").Should().BeFalse();
            (await db.Set<CreatorEarning>().CountAsync(row => row.UserId == member.Id)).Should().Be(1);
            (await db.Set<CreatorReferral>().AsNoTracking().SingleAsync(row => row.ReferrerUserId == referrer.Id))
                .Should().Match<CreatorReferral>(row => row.InviteeUserId == null && row.InviteeLabel == "Deleted member");

            return true;
        });

        // Media: the unused upload and the CV are out of the store, and the photograph they sent is not.
        (await ExistsAsync(world.Files[world.Unused])).Should().BeFalse();
        (await ExistsAsync(world.Files[world.Cv])).Should().BeFalse();
        (await ExistsAsync(world.Files[world.Photo])).Should().BeTrue();
        await Factory.ReadAsync(async db =>
        {
            var left = await db.Set<MediaAsset>().IgnoreQueryFilters().AsNoTracking().Where(row => row.UploadedBy == id).ToListAsync();
            left.Select(row => row.Id.Value).Should().BeEquivalentTo([world.Photo, world.Logo]);
            left.Should().OnlyContain(row => !row.HoldsUploadersWords);
            (await db.Set<UploadSession>().CountAsync(row => row.StartedBy == id)).Should().Be(0);
            (await db.Set<MediaAsset>().AsNoTracking().SingleAsync(row => row.Id == MediaId.From(world.Shared)))
                .Grants.Should().BeEmpty();

            return true;
        });

        // The whole thing again, as a sweep that was interrupted would run it, finds only what is kept.
        var again = await EraseAsync(member.Id);
        again.Failures.Should().NotContain(Modules);
        again.Results.Where(result => Modules.Contains(result.Module))
            .Should().OnlyContain(result => result.Outcome == ErasureOutcome.NothingHeld || result.Outcome == ErasureOutcome.Retained);
    }

    private static List<ErasureResult> Of(AccountErasureReceipt receipt, string module) =>
        receipt.Results.Where(result => result.Module == module).ToList();

    private async Task<AccountErasureReceipt> EraseAsync(Guid member)
    {
        using var scope = Factory.Services.CreateScope();

        var receipt = await scope.ServiceProvider.GetRequiredService<IAccountErasureService>().EraseAsync(member);

        // The caller's save, as the sweep makes it after the service returns.
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();

        return receipt;
    }

    // ── Seeding ──────────────────────────────────────────────────────────────────────────────

    private sealed record Person(Guid Id, HttpClient Client);

    private sealed record Stored(string Provider, string Container, Diaspora.Modules.Media.Domain.ValueObjects.StorageKey Key);

    private sealed record World(
        Guid TheirJob,
        Guid OwnApplication,
        Guid Panel,
        Guid OwnEmployer,
        Guid OwnJob,
        Guid TheirApplication,
        Guid Cv,
        Guid Logo,
        Guid Photo,
        Guid Unused,
        Guid Shared,
        IReadOnlyDictionary<Guid, Stored> Files);

    /// <summary>The member on both sides of a job, with an earning, and a file in each state a file can be in.</summary>
    private async Task<World> SeedAsync(Person member, Person employer, Person applicant)
    {
        // Somebody else's employer: the member applies there with a CV, and sits on another candidate's panel.
        var theirEmployer = await EmployerAsync(employer, "Kite Labs", logo: null);
        var theirJob = await JobAsync(employer, theirEmployer, "Night nurse");
        var cv = await UploadAsync(member, "Ama Mensah CV.png");
        var ownApplication = await ApplyAsync(member, theirJob, cv);
        await DecideAsync(employer, ownApplication, "UnderReview");
        await InterviewAsync(employer, ownApplication, panel: null);
        var others = await ApplyAsync(applicant, theirJob, null);
        await DecideAsync(employer, others, "UnderReview");
        var panel = await InterviewAsync(employer, others, member.Id);
        await DataAsync(await member.Client.PostAsJsonAsync(
            $"{Jobs}/postings/{theirJob}/reports", new { reason = "FeeRequested", detail = "They asked for £50." }, JsonOptions));

        // Their own: one job somebody applied to, with a note and an offer, and one nobody did.
        var logo = await UploadAsync(member, "logo.png");
        var ownEmployer = await EmployerAsync(member, "Mensah Care", logo);
        var ownJob = await JobAsync(member, ownEmployer, "Day nurse");
        await JobAsync(member, ownEmployer, "Porter");
        var theirApplication = await ApplyAsync(applicant, ownJob, null);
        await DecideAsync(member, theirApplication, "Shortlisted", "Seems nervous.", visible: false);
        await DataAsync(await member.Client.PostAsJsonAsync($"{Jobs}/applications/{theirApplication}/offers", new
        {
            salaryAmount = 32000,
            currencyCode = "GBP",
            salaryPeriod = "Yearly",
            expiresAt = DateTimeOffset.UtcNow.AddDays(10),
            extendImmediately = true
        }, JsonOptions));

        // A photograph sent to somebody, an upload never used, and access to a file of somebody else's.
        var photo = await UploadAsync(member, "Me on Rye Lane.png");
        await SendPhotoAsync(member, applicant, photo);
        var unused = await UploadAsync(member, "Birth certificate.png");
        var shared = await UploadAsync(employer, "Shared.png");

        await WithContextAsync(async db =>
        {
            (await db.Set<MediaAsset>().SingleAsync(row => row.Id == MediaId.From(shared)))
                .Grant(UserId.From(member.Id), Diaspora.Contracts.Media.V1.MediaAccessLevel.Read, null, UserId.From(employer.Id))
                .IsSuccess.Should().BeTrue();

            var profile = await db.Set<CreatorProfile>().SingleAsync(row => row.UserId == member.Id);
            db.Add(CreatorEarning.Record(
                profile.Id, member.Id, CreatorEarningSource.Donation, 700, 1000, "GBP", 2,
                $"donation.completed:{Guid.NewGuid():N}", "campaign", Guid.NewGuid(), null, DateTimeOffset.UtcNow).Value);
        });

        await Factory.DrainOutboxAsync();

        return new World(
            theirJob, ownApplication, panel, ownEmployer, ownJob, theirApplication, cv, logo, photo, unused, shared,
            await FilesAsync(cv, logo, photo, unused));
    }

    private async Task<Person> PersonAsync(string? referralCode = null)
    {
        var (_, auth) = await RegisterVerifiedMemberAsync(referralCode: referralCode);

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.Tokens.AccessToken);

        return new Person(auth.User.Id, client);
    }

    private async Task<string> CodeOfAsync(Guid member)
    {
        using var scope = Factory.Services.CreateScope();

        var db = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();
        var profile = await db.Set<CreatorProfile>().SingleAsync(row => row.UserId == member);
        var code = await scope.ServiceProvider.GetRequiredService<ReferralQualificationService>().EnsureCodeAsync(profile);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();

        return code.Code;
    }

    private static async Task<Guid> EmployerAsync(Person owner, string name, Guid? logo)
    {
        var id = (await DataAsync(await owner.Client.PostAsJsonAsync(
                $"{Jobs}/employers", new { displayName = name, organizationType = "Company", countryCode = "GB" }, JsonOptions)))
            .GetProperty("employerId").GetGuid();

        await DataAsync(await owner.Client.PutAsJsonAsync($"{Jobs}/employers/{id}", new
        {
            displayName = name,
            legalName = "Ama Mensah",
            organizationType = "Company",
            countryCode = "GB",
            contactPhone = "+233201234567",
            logoMediaId = logo
        }, JsonOptions));

        return id;
    }

    private static async Task<Guid> JobAsync(Person owner, Guid employerId, string title)
    {
        var id = (await DataAsync(await owner.Client.PostAsJsonAsync($"{Jobs}/", new
        {
            employerId,
            title,
            description = $"A {title} role, described at enough length to be valid.",
            categoryKey = "healthcare",
            jobType = "FullTime",
            experienceLevel = "Mid",
            countryCode = "GB",
            latitude = 51.4721,
            longitude = -0.0692
        }, JsonOptions))).GetProperty("jobId").GetGuid();

        await DataAsync(await owner.Client.PostAsJsonAsync($"{Jobs}/{id}/publish", new { openImmediately = true }, JsonOptions));

        return id;
    }

    private static async Task<Guid> ApplyAsync(Person candidate, Guid job, Guid? cv) =>
        (await DataAsync(await candidate.Client.PostAsJsonAsync($"{Jobs}/{job}/apply", new
        {
            coverLetter = "I have eight years on acute wards.",
            attachments = cv is { } mediaId ? new object[] { new { kind = "Resume", mediaId, fileName = "CV.png" } } : []
        }, JsonOptions))).GetProperty("applicationId").GetGuid();

    private static async Task DecideAsync(
        Person employer, Guid application, string status, string? reason = null, bool visible = true) =>
        await DataAsync(await employer.Client.PostAsJsonAsync(
            $"{Jobs}/applications/{application}/decide",
            new { status, reason, reasonVisibleToCandidate = visible },
            JsonOptions));

    private static async Task<Guid> InterviewAsync(Person employer, Guid application, Guid? panel) =>
        (await DataAsync(await employer.Client.PostAsJsonAsync($"{Jobs}/applications/{application}/interviews", new
        {
            mode = "OnSite",
            scheduledAt = DateTimeOffset.UtcNow.AddDays(6),
            durationMinutes = 45,
            locationAddress = "14 Rye Lane, London",
            participants = panel is { } userId ? new object[] { new { name = "Ama Mensah", role = "Lead", userId } } : []
        }, JsonOptions))).GetProperty("interviewId").GetGuid();

    private static async Task<Guid> UploadAsync(Person person, string fileName)
    {
        using var form = new MultipartFormDataContent();
        using var file = new ByteArrayContent(OnePixelPng);

        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", fileName);
        form.Add(new StringContent("image"), "kind");

        return (await DataAsync(await person.Client.PostAsync($"{Media}/uploads/direct", form))).GetProperty("mediaId").GetGuid();
    }

    private static async Task SendPhotoAsync(Person from, Person to, Guid mediaId)
    {
        var conversation = (await DataAsync(await from.Client.PostAsJsonAsync("/api/v1/conversations", new
        {
            recipientId = to.Id,
            context = new { type = "MarketplaceListing", entityId = Guid.NewGuid().ToString("D"), entityTitle = "A lamp" }
        }, JsonOptions))).GetProperty("conversationId").GetGuid();

        await DataAsync(await from.Client.PostAsJsonAsync($"/api/v1/conversations/{conversation}/messages", new
        {
            type = "image",
            attachment = new
            {
                attachmentId = Guid.NewGuid(),
                type = "image",
                mediaAssetId = mediaId,
                mimeType = "image/png",
                sizeBytes = OnePixelPng.Length,
                width = 1,
                height = 1
            }
        }, JsonOptions));
    }

    private Task<Dictionary<Guid, Stored>> FilesAsync(params Guid[] ids)
    {
        var wanted = ids.Select(MediaId.From).ToList();

        return Factory.ReadAsync(async db => (await db.Set<MediaAsset>().AsNoTracking()
                .Where(asset => wanted.Contains(asset.Id))
                .ToListAsync())
            .ToDictionary(
                asset => asset.Id.Value,
                asset => new Stored(asset.Location.Provider, asset.Location.Container, asset.Location.Key)));
    }

    private Task<bool> ExistsAsync(Stored file) =>
        Factory.Services.GetRequiredService<StorageProviderRegistry>()
            .Resolve(file.Provider).Value
            .ExistsAsync(file.Container, file.Key);

    private async Task WithContextAsync(Func<DiasporaDbContext, Task> change)
    {
        using var scope = Factory.Services.CreateScope();

        await change(scope.ServiceProvider.GetRequiredService<DiasporaDbContext>());
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    private static async Task<JsonElement> DataAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeTrue($"the request should succeed, got {(int)response.StatusCode}: {body}");

        if (body.Length == 0)
        {
            return default;
        }

        using var document = JsonDocument.Parse(body);

        return document.RootElement.TryGetProperty("data", out var data) ? data.Clone() : default;
    }
}
