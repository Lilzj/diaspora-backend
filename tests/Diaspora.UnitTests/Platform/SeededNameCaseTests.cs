using System.Collections;
using System.Reflection;
using Diaspora.Modules.CommunityLife.Infrastructure.Catalog;
using Diaspora.Modules.Financial.Catalog;
using Diaspora.Modules.Guides.Infrastructure.Categories;
using Diaspora.Modules.Guides.Infrastructure.Intelligence;
using Diaspora.Modules.Guides.Infrastructure.Knowledge;
using Diaspora.Modules.Housing.Infrastructure.Catalog;
using Diaspora.Modules.Jobs.Infrastructure.Categories;
using Diaspora.Modules.Marketplace.Infrastructure.Categories;
using Diaspora.Modules.Notifications.Catalog;
using Diaspora.Modules.Providers.Infrastructure.Categories;
using Diaspora.Platform.Modules.Seeding;
using Diaspora.UnitTests.Common;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Platform;

/// <summary>
/// The names the catalogues seed, in the house's sentence case (owner, 17 Dec 2026).
/// <para>
/// The app draws a catalogue's name as the server sends it, beside its own titles in sentence
/// case. The device pass of 18 Dec saw three of them in Title Case ("Getting Started", "Food &amp;
/// Restaurants", "Verified Resident"); the catalogues held 166. This reads every name every catalogue
/// contributor seeds, so a new one is held to the rule the day it is written.
/// </para>
/// </summary>
public sealed class SeededNameCaseTests
{
    /// <summary>
    /// The contributors whose names a member reads. The sweep also reads every other public
    /// implementation of their contributor interfaces, so a second contributor to a catalogue is held
    /// to the same rule. This list is the floor that stops the sweep passing by finding nothing.
    /// </summary>
    private static readonly Type[] Catalogues =
    [
        typeof(DiasporaKnowledgeCategoryContributor),
        typeof(KnowledgeGuideCategoryContributor),
        typeof(DiasporaGuideCategoryContributor),
        typeof(DiasporaServiceCategoryContributor),
        typeof(DefaultListingCategoryContributor),
        typeof(DiasporaNoticeCategoryContributor),
        typeof(DefaultAccommodationTypeContributor),
        typeof(DefaultHousingAmenityContributor),
        typeof(DefaultCurrencyContributor),
        typeof(DefaultContributionFundContributor),
        typeof(DiasporaEmergencyContactKindContributor),
        typeof(PlatformNotificationCategoryContributor),
        typeof(DefaultJobCategoryContributor),
        typeof(DefaultEventCategoryContributor),
    ];

    [Fact]
    public void Every_name_a_catalogue_seeds_is_written_in_sentence_case()
    {
        var names = NamesByContributor().ToList();

        names.Select(name => name.Contributor).Distinct()
            .Should().Contain(Catalogues.Select(type => type.Name), "every named catalogue has to be read");
        names.Should().HaveCountGreaterThan(250, "the sweep has to read the names it checks");

        // Every offender in the message, not only the first: a helper such as Amenity(…) or Root(…)
        // can hide several at once.
        var titleCase = names
            .Where(name => SentenceCase.IsTitleCase(name.Name))
            .Select(name => $"{name.Contributor}: \"{name.Name}\"")
            .ToList();

        titleCase.Should().BeEmpty(
            "the app draws these beside its own words, which are in sentence case ({0} found):{1}{2}",
            titleCase.Count,
            Environment.NewLine,
            string.Join(Environment.NewLine, titleCase));
    }

    [Theory]
    [InlineData("Food & Restaurants")]
    [InlineData("Getting Started")]
    [InlineData("Cost of Living")]
    [InlineData("Step-Free entrance")]
    public void Title_case_is_found(string name) =>
        SentenceCase.IsTitleCase(name).Should().BeTrue();

    [Theory]
    [InlineData("Food & restaurants")]
    [InlineData("Step-free entrance")]
    [InlineData("TV & video")]
    [InlineData("NGOs & charities")]
    [InlineData("Tools & DIY")]
    [InlineData("South African rand")]
    [InlineData("Baby & children's clothing")]
    [InlineData("Décor & textiles")]
    [InlineData("Wi-Fi")]
    [InlineData("Free Wi-Fi")]
    public void Sentence_case_acronyms_and_proper_names_pass(string name) =>
        SentenceCase.IsTitleCase(name).Should().BeFalse();

    [Theory]
    [InlineData("Cost of Living", "Cost of living", true)]
    [InlineData("COST OF LIVING", "Cost of living", true)]
    [InlineData("Cost of living", "Cost of living", false)]
    [InlineData("Living costs", "Cost of living", false)]
    [InlineData("Cost of living ", "Cost of living", false)]
    [InlineData(null, "Cost of living", false)]
    public void A_seeder_recases_only_a_name_that_differs_from_its_seed_in_case(
        string? held, string seeded, bool recased) =>
        SeededNames.DiffersOnlyInCase(held, seeded).Should().Be(recased);

    private static IEnumerable<(string Contributor, string Name)> NamesByContributor()
    {
        foreach (var type in Contributors())
        {
            var contributor = Activator.CreateInstance(type)!;
            var seedLists = type.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .Where(method => method.GetParameters().Length == 0
                    && method.ReturnType.IsGenericType
                    && method.ReturnType.GetGenericTypeDefinition() == typeof(IEnumerable<>));

            foreach (var list in seedLists)
            {
                foreach (var seed in (IEnumerable)list.Invoke(contributor, null)!)
                {
                    var property = seed.GetType().GetProperty("DisplayName") ?? seed.GetType().GetProperty("Name");

                    if (property?.GetValue(seed) is string name)
                    {
                        yield return (type.Name, name);
                    }
                }
            }
        }
    }

    /// <summary>The named contributors, and every other public, constructible implementation of their interfaces.</summary>
    private static IEnumerable<Type> Contributors()
    {
        var contracts = Catalogues
            .SelectMany(type => type.GetInterfaces())
            .Where(contract => contract.Name.EndsWith("Contributor", StringComparison.Ordinal))
            .ToHashSet();

        var others = Catalogues
            .Select(type => type.Assembly)
            .Distinct()
            .SelectMany(assembly => assembly.GetExportedTypes())
            .Where(type => type is { IsClass: true, IsAbstract: false }
                && type.GetConstructor(Type.EmptyTypes) is not null
                && type.GetInterfaces().Any(contracts.Contains));

        return Catalogues.Union(others);
    }
}
