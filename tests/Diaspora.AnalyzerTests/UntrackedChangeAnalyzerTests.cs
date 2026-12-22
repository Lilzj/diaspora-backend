using FluentAssertions;
using Xunit;

namespace Diaspora.AnalyzerTests;

/// <summary>
/// DSP3004: a row read without tracking must not be changed.
/// <para>
/// The first half is every way the fault can be written that the rule promises to see, starting with
/// the ones that shipped. <b>The second half matters more.</b> This rule stops a Release build, so each
/// test there is a correct program it must have nothing to say about.
/// </para>
/// </summary>
public sealed class UntrackedChangeAnalyzerTests
{
    /// <summary>
    /// A row, and a store that reads it both ways. The interface stands where it stands in the
    /// platform: between the change and the <c>AsNoTracking</c> that spoils it.
    /// </summary>
    private const string Store =
        """
        public sealed class Listing : AggregateRoot<ThingId>
        {
            private readonly List<Tag> _tags = [];

            public Listing(ThingId id) : base(id) { }

            public string Title { get; set; } = "";
            public int Views { get; set; }
            public DateTimeOffset ExpiresAt { get; private set; }
            public List<Tag> Tags => _tags;

            public void Rename(string title) => Title = title;
            public void Label(Tag tag) => _tags.Add(tag);
            public void Close() => RaiseDomainEvent(new ThingHappened());
            public void Reopen() => Restart();
            public Tag? TagCalled(string name) => _tags.FirstOrDefault(tag => tag.Name == name);

            public bool IsCalled(string title) => Title == title;
            public bool IsOpen(DateTimeOffset now) => ExpiresAt.Add(TimeSpan.FromDays(1)) > now;
            public void RequireOpen(DateTimeOffset now) { if (!IsOpen(now)) { throw new InvalidOperationException(); } }

            private void Restart() => ExpiresAt = DateTimeOffset.MaxValue;
        }

        public interface IListings
        {
            Task<Listing?> GetAsync(ThingId id);
            Task<Listing?> GetForReadAsync(ThingId id);
            Task<Listing?> FindAsync(ThingId id, bool track);
            Task<List<Listing>> ListForReadAsync();
            Task<Listing> EnsureAsync(ThingId id);
            void Update(Listing listing);

            // An interface method with a body is its own implementation, which once sent the rule
            // round in a circle until the compiler ran out of stack.
            async Task<Listing?> FirstForReadAsync() => (await ListForReadAsync()).FirstOrDefault();
        }

        public sealed class Listings : IListings
        {
            private readonly DbContext _context;
            private readonly Dictionary<ThingId, Listing> _seen = [];

            public Listings(DbContext context) => _context = context;

            private DbSet<Listing> Rows => _context.Set<Listing>();

            private IQueryable<Listing> Untracked => Rows.AsNoTracking();

            public Task<Listing?> GetAsync(ThingId id) =>
                WithTags(Rows).FirstOrDefaultAsync(listing => listing.Id == id);

            public Task<Listing?> GetForReadAsync(ThingId id) =>
                WithTags(Rows.AsNoTracking()).FirstOrDefaultAsync(listing => listing.Id == id);

            public Task<Listing?> FindAsync(ThingId id, bool track)
            {
                var query = track ? Rows : Rows.AsNoTracking();
                query = query.Where(listing => listing.Id == id);

                return query.FirstOrDefaultAsync();
            }

            public Task<List<Listing>> ListForReadAsync() =>
                Untracked.OrderBy(listing => listing.Title).ToListAsync();

            public async Task<Listing> EnsureAsync(ThingId id)
            {
                if (_seen.TryGetValue(id, out var seen))
                {
                    return seen;
                }

                var listing = await GetForReadAsync(id) ?? new Listing(id);
                _seen[id] = listing;

                return listing;
            }

            public void Update(Listing listing) => Rows.Update(listing);

            private static IQueryable<Listing> WithTags(IQueryable<Listing> query) =>
                query.Include(listing => listing.Tags);
        }
        """;

    /// <summary>The ids reported for a service with these statements in it.</summary>
    private static IReadOnlyList<string> Ids(string statements) => AnalyzerHarness.Ids(Service(statements));

    private static string Service(string statements) => Probes.File(
        $$"""
        {{Store}}

        public sealed class Editor
        {
            private readonly IListings _listings;
            private readonly IUnitOfWork _unitOfWork;

            public Editor(IListings listings, IUnitOfWork unitOfWork)
            {
                _listings = listings;
                _unitOfWork = unitOfWork;
            }

            public async Task RunAsync(ThingId id)
            {
                {{statements}}
                await _unitOfWork.SaveChangesAsync();
            }

            private static void Tidy(Listing listing) => listing.Rename(listing.Title.Trim());

            private static Listing Copied(Listing listing) => new(listing.Id);

            private async Task<(List<Listing> Rows, int Total)> PageAsync()
            {
                var rows = await _listings.ListForReadAsync();

                return (rows, rows.Count);
            }

            private async Task<Result<Listing>> RequireAsync(ThingId id)
            {
                var listing = await _listings.GetForReadAsync(id);

                return listing is null
                    ? Result.Failure<Listing>(Error.NotFound("listing.missing", "No such listing."))
                    : Result.Success(listing);
            }
        }

        public sealed class Draft
        {
            public Draft(Listing from) => Title = from.Title;

            public string Title { get; set; }
        }
        """);

    // ── What it refuses ──────────────────────────────────────────────────

    /// <summary>
    /// <b>The upsert that shipped twice in Housing.</b> Creating worked, editing answered 200 with the
    /// new values, and the next request had the old ones.
    /// </summary>
    [Fact]
    public void An_upsert_that_edits_an_untracked_row_is_reported()
    {
        var reported = AnalyzerHarness.Analyze(Service(
            """
            var existing = await _listings.GetForReadAsync(id);

            if (existing is not null)
            {
                existing.Rename("Edited");
                existing.Views = 0;
            }
            """));

        var diagnostic = reported.Should().ContainSingle("one read is one mistake, however much is changed").Which;

        diagnostic.Id.Should().Be("DSP3004");
        diagnostic.GetMessage(null).Should().StartWith(
            "'Rename' changes a row that 'GetForReadAsync' read without tracking");

        var where = diagnostic.Location;

        where.SourceTree!.ToString().Substring(where.SourceSpan.Start, where.SourceSpan.Length)
            .Should().Be("_listings.GetForReadAsync(id)", "the read is what has to change, not the edit");
    }

    [Theory]
    [InlineData("listing.Title = \"Edited\";")]
    [InlineData("listing.Views++;")]
    [InlineData("listing?.Rename(\"Edited\");")] // How every attendance was lost.
    [InlineData("listing.Tags.Clear();")]
    [InlineData("listing.Label(new Tag());")] // Adds to a private list.
    [InlineData("listing.Close();")] // Raises an event the platform's base class keeps.
    [InlineData("listing.Reopen();")] // Leaves the changing to a method of its own.
    [InlineData("listing.Tags.First().Name = \"Edited\";")]
    [InlineData("listing.TagCalled(\"new\").Name = \"Edited\";")]
    [InlineData("Tidy(listing);")]
    [InlineData("listing.Rename(\"Edited\"); _listings.Update(listing);")] // Refused by a concurrency token.
    public void It_does_not_matter_how_the_row_is_changed(string change) =>
        Ids($"var listing = await _listings.GetForReadAsync(id); {change}")
            .Should().Equal("DSP3004");

    [Theory]
    [InlineData("foreach (var listing in await _listings.ListForReadAsync()) { listing.Views = 1; }")] // The provider counts.
    [InlineData("(await _listings.ListForReadAsync()).ForEach(listing => listing.Rename(\"Edited\"));")]
    [InlineData("(await _listings.ListForReadAsync()).First(listing => listing.Id == id).Rename(\"Edited\");")]
    [InlineData("(await _listings.ListForReadAsync()).Select(listing => listing.Tags[0]).First().Name = \"Edited\";")]
    [InlineData("var byId = (await _listings.ListForReadAsync()).ToDictionary(l => l.Id); if (byId.TryGetValue(id, out var listing)) { listing.Rename(\"Edited\"); }")]
    [InlineData("if (await _listings.GetForReadAsync(id) is { } listing) { listing.Rename(\"Edited\"); }")]
    [InlineData("var found = await RequireAsync(id); if (found.IsSuccess) { found.Value.Rename(\"Edited\"); }")]
    [InlineData("var listing = await _listings.GetForReadAsync(id) ?? new Listing(id); listing.Rename(\"Edited\");")]
    [InlineData("var listing = await _listings.FirstForReadAsync(); listing.Rename(\"Edited\");")]
    [InlineData("switch (await _listings.GetForReadAsync(id)) { case Listing listing: listing.Rename(\"Edited\"); break; }")]
    [InlineData("var listing = id switch { null => null, _ => await _listings.GetForReadAsync(id) }; listing.Rename(\"Edited\");")]
    [InlineData("foreach (var listing in new List<Listing>(await _listings.ListForReadAsync())) { listing.Views = 1; }")]
    [InlineData("Listing[] listings = [.. await _listings.ListForReadAsync()]; listings[0].Rename(\"Edited\");")]
    [InlineData("var listings = new[] { await _listings.GetForReadAsync(id) }; listings[0].Rename(\"Edited\");")]
    [InlineData("(from listing in await _listings.ListForReadAsync() where listing.Views > 0 select listing).First().Rename(\"Edited\");")]
    [InlineData("var (listings, total) = await PageAsync(); listings[0].Rename(\"Edited\");")]
    public void It_does_not_matter_how_the_row_was_reached(string statements) =>
        Ids(statements).Should().Equal("DSP3004");

    // ── What it leaves alone ─────────────────────────────────────────────

    [Theory]
    [InlineData("var listing = await _listings.GetAsync(id); listing.Rename(\"Edited\");")]
    [InlineData("var listing = new Listing(id); listing.Rename(\"New\");")]
    public void A_change_that_will_be_saved_is_left_alone(string statements) =>
        Ids(statements).Should().BeEmpty();

    [Theory]
    [InlineData("listing.IsCalled(\"Flat\");")]
    [InlineData("listing.RequireOpen(DateTimeOffset.UtcNow);")]
    [InlineData("listing.ExpiresAt.Add(TimeSpan.FromDays(1));")]
    [InlineData("listing.Tags.Contains(new Tag());")]
    public void Asking_an_untracked_row_a_question_is_what_it_is_for(string question) =>
        Ids($"var listing = await _listings.GetForReadAsync(id); {question}").Should().BeEmpty();

    /// <summary>Looking first and loading the row to change it second is right, and is what the seeders do.</summary>
    [Theory]
    [InlineData("var listing = await _listings.GetForReadAsync(id); if (listing.IsCalled(\"Flat\")) { listing = await _listings.GetAsync(id); listing.Rename(\"Edited\"); }")]
    [InlineData("foreach (var seen in await _listings.ListForReadAsync()) { var listing = await _listings.GetAsync(seen.Id); listing.Rename(\"Edited\"); }")]
    public void Loading_the_row_again_before_changing_it_is_left_alone(string statements) =>
        Ids(statements).Should().BeEmpty();

    /// <summary>
    /// The caller of the first decides, and the second may have been kept since an earlier call. The
    /// rule cannot tell, so it says nothing rather than guess. The second is how a seeder's writer
    /// remembers the places it has added, which are tracked.
    /// </summary>
    [Theory]
    [InlineData("FindAsync(id, track: false)")]
    [InlineData("EnsureAsync(id)")]
    public void A_read_that_may_go_either_way_is_left_alone(string read) =>
        Ids($"var listing = await _listings.{read}; listing.Rename(\"Edited\");").Should().BeEmpty();

    [Theory]
    [InlineData("var draft = new Draft(await _listings.GetForReadAsync(id)); draft.Title = \"Edited\";")]
    [InlineData("var drafts = (await _listings.ListForReadAsync()).Select(listing => new Draft(listing)).ToList(); drafts[0].Title = \"Edited\";")]
    [InlineData("var copies = (await _listings.ListForReadAsync()).Select(listing => new Listing(listing.Id)).ToList(); copies.ForEach(copy => copy.Rename(\"Copy\"));")]
    [InlineData("var copies = (await _listings.ListForReadAsync()).Select(Copied).ToList(); copies[0].Rename(\"Copy\");")]
    public void Something_new_made_from_an_untracked_row_is_left_alone(string statements) =>
        Ids(statements).Should().BeEmpty();

    /// <summary>
    /// A guide is translated on its way out by changing the copy, which is a fair thing to do with a
    /// copy. The same change in a query handler that saves is the fault again.
    /// </summary>
    [Theory]
    [InlineData("", false)]
    [InlineData("[SideEffecting(Reason = \"Counts the view.\")]", true)]
    public void A_query_handler_may_change_its_own_copy_unless_it_saves(string declaration, bool reported)
    {
        var ids = AnalyzerHarness.Ids(Probes.File(
            $$"""
            {{Store}}

            [RequirePermission("probe:things:read")]
            public sealed record GetListingQuery(ThingId Id) : IQuery<string>;

            {{declaration}}
            public sealed class GetListingQueryHandler : IQueryHandler<GetListingQuery, string>
            {
                private readonly IListings _listings;

                public GetListingQueryHandler(IListings listings) => _listings = listings;

                public async Task<Result<string>> Handle(GetListingQuery query, CancellationToken ct)
                {
                    var listing = await _listings.GetForReadAsync(query.Id);
                    listing.Rename("Shown in another language");

                    return Result.Success(listing.Title);
                }
            }
            """));

        ids.Should().Equal(reported ? ["DSP3004"] : []);
    }
}
