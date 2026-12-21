using System.Text.Json;
using Diaspora.Operations.Privacy;
using Diaspora.Platform.Modules;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.UnitTests.Common;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Diaspora.UnitTests.Operations;

/// <summary>
/// The export says what it withholds, and why — 21 Dec 2026 (owner's decision 7). A section can carry a
/// reason instead of records; every section without one serialises exactly as it did before the field
/// existed; and a withheld section has no records and is in the file whether or not there was anything to
/// withhold, because its presence must not tell the member that somebody flagged them.
/// </summary>
public sealed class WithheldExportSectionTests
{
    /// <summary>The API's own shape: camel case, nulls written unless a property says otherwise.</summary>
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web);

    private static readonly Guid Member = Guid.Parse("2f8f6f2e-0b7a-4d3e-9c1d-5e6f7a8b9c0d");

    [Fact]
    public void A_section_without_a_reason_serialises_exactly_as_before()
    {
        var section = new ExportSection(
            "Trust",
            "badges",
            [new Dictionary<string, object?> { ["name"] = "Phone verified", ["awardedAt"] = null }]);

        JsonSerializer.Serialize(section, Wire).Should().Be(
            """{"module":"Trust","dataSet":"badges","records":[{"name":"Phone verified","awardedAt":null}]}""");
    }

    [Fact]
    public void A_withheld_section_has_no_records_and_says_why()
    {
        var section = ExportSection.Withheld(
            "Trust", "fraud-risk signals and assessment", "Kept from the file so it cannot be used to evade them.");

        section.Records.Should().BeEmpty();

        JsonSerializer.Serialize(section, Wire).Should().Be(
            """{"module":"Trust","dataSet":"fraud-risk signals and assessment","records":[],"withheldReason":"Kept from the file so it cannot be used to evade them."}""");
    }

    [Fact]
    public async Task A_withheld_section_is_in_the_export_even_when_there_was_nothing_to_withhold()
    {
        var export = await Service(new Provider(
                new ExportSection("Trust", "badges", [new Dictionary<string, object?> { ["name"] = "Phone verified" }]),
                ExportSection.Withheld("Trust", "moderators' private notes", "Staff notes are not part of the file.")))
            .ExportAsync(Member);

        export.Sections.Should().HaveCount(2);

        var withheld = export.Sections.Single(section => section.DataSet == "moderators' private notes");
        withheld.WithheldReason.Should().Be("Staff notes are not part of the file.");
        withheld.Records.Should().BeEmpty();
    }

    [Fact]
    public async Task Records_a_provider_put_in_a_withheld_section_are_left_out()
    {
        var mistaken = new ExportSection(
            "Trust",
            "fraud-risk signals and assessment",
            [new Dictionary<string, object?> { ["signal"] = "shared device" }],
            "Kept from the file so it cannot be used to evade them.");

        var export = await Service(new Provider(mistaken)).ExportAsync(Member);

        var section = export.Sections.Should().ContainSingle().Subject;
        section.Records.Should().BeEmpty("a withheld section's records, even their number, are what it withholds");
        section.WithheldReason.Should().NotBeNull();
    }

    private static PersonalDataExportService Service(params IDataExportProvider[] providers) =>
        new(new ModuleRegistry(), providers, new FakeClock(), NullLogger<PersonalDataExportService>.Instance);

    private sealed class Provider(params ExportSection[] sections) : IDataExportProvider
    {
        public string Module => "Trust";

        public Task<IReadOnlyList<ExportSection>> ExportAsync(Guid userId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ExportSection>>(sections);
    }
}
