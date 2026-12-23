using System.Collections;
using Diaspora.Contracts.Events;
using Diaspora.Domain.Abstractions;
using Diaspora.Persistence;
using Diaspora.Platform.Messaging;
using Diaspora.Platform.Operations.Privacy;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Diaspora.IntegrationTests.Common;

/// <summary>
/// Drives one module's erasure and export providers, each call in a scope of its own, the way the
/// platform's erasure reaches them (21 Dec 2026).
/// <para>
/// <b>By module name, and exactly one.</b> A module whose provider reports a different name — or two
/// providers claiming one — fails here before any assertion about what the provider did, because the
/// platform finds providers by that name and a receipt lists the module as not covered otherwise.
/// </para>
/// </summary>
public static class PrivacyProviderTestDriver
{
    public static async Task<IReadOnlyList<ErasureResult>> PreviewModuleAsync(
        this WebApplicationFactory<Api.Program> factory, string module, Guid userId)
    {
        ArgumentNullException.ThrowIfNull(factory);

        using var scope = factory.Services.CreateScope();

        return await Eraser(scope, module).PreviewAsync(userId);
    }

    public static async Task<IReadOnlyList<ErasureResult>> EraseModuleAsync(
        this WebApplicationFactory<Api.Program> factory, string module, Guid userId)
    {
        ArgumentNullException.ThrowIfNull(factory);

        using var scope = factory.Services.CreateScope();

        return await Eraser(scope, module).EraseAsync(userId);
    }

    /// <summary>
    /// The same erasure once more, for somebody whose account is gone (23 Dec 2026): what the platform asks a module
    /// for when a review may have ended, or when the time for complaints is over.
    /// </summary>
    public static async Task<IReadOnlyList<ErasureResult>> EraseModuleAgainAsync(
        this WebApplicationFactory<Api.Program> factory, string module, Guid userId, bool complaintsPeriodOver = false)
    {
        ArgumentNullException.ThrowIfNull(factory);

        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<IErasureContext>().BeginAgain(userId, complaintsPeriodOver);

        return await Eraser(scope, module).EraseAsync(userId);
    }

    public static async Task<IReadOnlyList<ExportSection>> ExportModuleAsync(
        this WebApplicationFactory<Api.Program> factory, string module, Guid userId)
    {
        ArgumentNullException.ThrowIfNull(factory);

        using var scope = factory.Services.CreateScope();

        var exporter = scope.ServiceProvider.GetServices<IDataExportProvider>()
            .Should().ContainSingle(provider => provider.Module == module,
                "the platform finds a module's export by its registered name").Subject;

        return await exporter.ExportAsync(userId);
    }

    /// <summary>The platform's own preview, every provider at once — what a member is shown.</summary>
    public static async Task<AccountErasureReceipt> PreviewAccountErasureAsync(
        this WebApplicationFactory<Api.Program> factory, Guid userId)
    {
        ArgumentNullException.ThrowIfNull(factory);

        using var scope = factory.Services.CreateScope();

        return await scope.ServiceProvider.GetRequiredService<IAccountErasureService>().PreviewAsync(userId);
    }

    /// <summary>The platform's own export, every provider at once — what a member downloads.</summary>
    public static async Task<PersonalDataExport> ExportAccountAsync(
        this WebApplicationFactory<Api.Program> factory, Guid userId)
    {
        ArgumentNullException.ThrowIfNull(factory);

        using var scope = factory.Services.CreateScope();

        return await scope.ServiceProvider.GetRequiredService<IPersonalDataExportService>().ExportAsync(userId);
    }

    /// <summary>Publishes facts through the outbox, as their owning modules would, and saves.</summary>
    public static async Task PublishFactsAsync(
        this WebApplicationFactory<Api.Program> factory, params IIntegrationEvent[] events)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(events);

        using var scope = factory.Services.CreateScope();

        var publisher = scope.ServiceProvider.GetRequiredService<IIntegrationEventPublisher>();

        foreach (var integrationEvent in events)
        {
            await publisher.PublishAsync(integrationEvent);
        }

        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    /// <summary>Reads through a fresh context, so nothing a provider tracked can answer for the database.</summary>
    public static async Task<T> ReadAsync<T>(
        this WebApplicationFactory<Api.Program> factory, Func<DiasporaDbContext, Task<T>> read)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(read);

        using var scope = factory.Services.CreateScope();

        return await read(scope.ServiceProvider.GetRequiredService<DiasporaDbContext>());
    }

    /// <summary>
    /// Every row in the table an owned type is mapped to. Owned rows have no set of their own to count
    /// through, so the table is counted directly; its name comes from the model, never from input.
    /// </summary>
    public static Task<int> OwnedRowsAsync<TOwned>(this WebApplicationFactory<Api.Program> factory) =>
        factory.ReadAsync(context =>
        {
            var table = context.Model.FindEntityType(typeof(TOwned))?.GetTableName()
                ?? throw new InvalidOperationException($"{typeof(TOwned).Name} is not mapped to a table.");

            // The name is the model's, never input, so composing it into the text is safe — the same
            // shape ErasurePurgeTests counts owned rows with.
            var sql = "SELECT COUNT(*) AS \"Value\" FROM \"" + table + "\"";

            return Task.FromResult(context.Database.SqlQueryRaw<int>(sql).Single());
        });

    /// <summary>One data set's outcome and count. Exactly one result must name it.</summary>
    public static (ErasureOutcome Outcome, int Count) Outcome(
        this IReadOnlyList<ErasureResult> results, string dataSet)
    {
        var result = results.Should().ContainSingle(candidate => candidate.DataSet == dataSet,
            "every data set is reported once, by name").Subject;

        return (result.Outcome, result.RecordsAffected);
    }

    /// <summary>One data set's result. Exactly one must name it.</summary>
    public static ErasureResult Result(this IReadOnlyList<ErasureResult> results, string dataSet) =>
        results.Should().ContainSingle(candidate => candidate.DataSet == dataSet).Subject;

    /// <summary>
    /// The preview promised exactly what the erasure then did: the same data sets, the same outcomes,
    /// the same counts. Reasons may differ — only the erasure knows whether a provider confirmed.
    /// </summary>
    public static void ShouldMatchErasure(
        this IReadOnlyList<ErasureResult> preview, IReadOnlyList<ErasureResult> erased)
    {
        ArgumentNullException.ThrowIfNull(preview);
        ArgumentNullException.ThrowIfNull(erased);

        preview.Select(result => (result.Module, result.DataSet, result.Outcome, result.RecordsAffected))
            .Should().Equal(
                erased.Select(result => (result.Module, result.DataSet, result.Outcome, result.RecordsAffected)),
                "a member is shown what will happen before it does, and it must be what happens");
    }

    /// <summary>A second run found nothing left: every data set reports nothing held.</summary>
    public static void ShouldHoldNothing(this IReadOnlyList<ErasureResult> results)
    {
        ArgumentNullException.ThrowIfNull(results);

        results.Should().NotBeEmpty();
        results.Should().OnlyContain(result => result.Outcome == ErasureOutcome.NothingHeld && result.RecordsAffected == 0,
            "a re-run finishes the job and then reports that nothing was left");
    }

    /// <summary>The records of one export section. Exactly one section must name the data set.</summary>
    public static IReadOnlyList<IReadOnlyDictionary<string, object?>> Records(
        this IReadOnlyList<ExportSection> sections, string dataSet) =>
        sections.Should().ContainSingle(section => section.DataSet == dataSet).Subject.Records;

    /// <summary>Every key at every depth of the export, nested records and lists of records included.</summary>
    public static IReadOnlyList<string> AllKeys(this IReadOnlyList<ExportSection> sections)
    {
        ArgumentNullException.ThrowIfNull(sections);

        var keys = new List<string>();

        foreach (var record in sections.SelectMany(section => section.Records))
        {
            Collect(record, keys);
        }

        return keys;
    }

    /// <summary>Every value at every depth of the export, as text, for a "this never leaves" check.</summary>
    public static IReadOnlyList<string> AllValues(this IReadOnlyList<ExportSection> sections)
    {
        ArgumentNullException.ThrowIfNull(sections);

        var values = new List<string>();

        foreach (var record in sections.SelectMany(section => section.Records))
        {
            CollectValues(record, values);
        }

        return values;
    }

    private static IDataErasureProvider Eraser(IServiceScope scope, string module) =>
        scope.ServiceProvider.GetServices<IDataErasureProvider>()
            .Should().ContainSingle(provider => provider.Module == module,
                "the platform finds a module's erasure by its registered name").Subject;

    private static void Collect(object? value, List<string> keys)
    {
        switch (value)
        {
            case IReadOnlyDictionary<string, object?> record:
                foreach (var (key, nested) in record)
                {
                    keys.Add(key);
                    Collect(nested, keys);
                }

                break;

            case string:
                break;

            case IEnumerable items:
                foreach (var item in items)
                {
                    Collect(item, keys);
                }

                break;
        }
    }

    private static void CollectValues(object? value, List<string> values)
    {
        switch (value)
        {
            case null:
                break;

            case IReadOnlyDictionary<string, object?> record:
                foreach (var nested in record.Values)
                {
                    CollectValues(nested, values);
                }

                break;

            case string text:
                values.Add(text);
                break;

            case IEnumerable items:
                foreach (var item in items)
                {
                    CollectValues(item, values);
                }

                break;

            default:
                values.Add(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty);
                break;
        }
    }
}
