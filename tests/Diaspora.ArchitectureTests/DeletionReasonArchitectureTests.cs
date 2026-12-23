using System.Reflection;
using FluentAssertions;
using Xunit;

namespace Diaspora.ArchitectureTests;

/// <summary>
/// The app shows a member the reasons why something is kept or held back exactly as the server words them, one below
/// the other — 23 Dec 2026. Each is a whole sentence.
/// </summary>
public sealed class DeletionReasonArchitectureTests
{
    [Fact]
    public void Every_reason_a_member_reads_is_a_whole_sentence()
    {
        var reasons = Directory.GetFiles(AppContext.BaseDirectory, "Diaspora.*.dll")
            .Where(file => !Path.GetFileName(file).Contains("Tests", StringComparison.Ordinal))
            .Select(Assembly.LoadFrom)
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => type is { IsAbstract: true, IsSealed: true }
                && type.Name.EndsWith("Privacy", StringComparison.Ordinal))
            .SelectMany(type => type
                .GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                .Where(field => field.IsLiteral && field.Name.EndsWith("Reason", StringComparison.Ordinal))
                .Select(field => (Name: $"{type.Name}.{field.Name}", Text: (string)field.GetRawConstantValue()!)))
            .ToList();

        reasons.Should().HaveCountGreaterThan(50, "otherwise this looked at nothing");
        reasons.Where(reason => !reason.Text.EndsWith('.') || !char.IsUpper(reason.Text[0]))
            .Select(reason => $"{reason.Name}: {reason.Text}")
            .Should().BeEmpty();
    }
}
