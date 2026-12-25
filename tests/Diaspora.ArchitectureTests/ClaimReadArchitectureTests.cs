using FluentAssertions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Diaspora.ArchitectureTests;

/// <summary>
/// A module reads a claim by the platform's name for it, or not at all (25 Dec 2026).
/// <para>
/// A claim that nobody issues is no error. It is missing, and whoever asked takes that for an answer: not verified, no
/// name, no country. Two modules asked for a member's tier in that way, under two names, and refused every member who
/// had it.
/// </para>
/// <para>
/// This proves that the names in use are the ones in <c>PlatformClaimTypes</c>. That a token carries each of those is
/// proved by <c>JwtAccessTokenIssuerTests</c>.
/// </para>
/// </summary>
public class ClaimReadArchitectureTests
{
    /// <summary>
    /// The reads by another name that are left, and none of them finds anything. They ask what a member is called and
    /// where they live. A token does not say, so each has to ask somebody who knows. Until then this list keeps a third
    /// from joining them.
    /// </summary>
    private static readonly string[] LeftUnderAnotherName =
    [
        "src/Diaspora.Modules.Creator/Application/Services/CreatorContext.cs: key",
        "src/Diaspora.Modules.Trust/Application/Verifications/ReviewVerification.cs: \"name\""
    ];

    [Fact]
    public void A_module_reads_a_claim_by_the_platforms_name_for_it() =>
        SourceTree.ProductionFiles
            .SelectMany(file => file.Root.DescendantNodes()
                .Select(ClaimRead)
                .OfType<ExpressionSyntax>()
                .Where(name => !name.ToString().Contains("PlatformClaimTypes.", StringComparison.Ordinal))
                .Select(name => $"{file.Path}: {name}"))
            .Distinct()
            .Should().BeEquivalentTo(
                LeftUnderAnotherName,
                "a claim that no token carries reads as \"no\" for everybody, and nothing fails");

    /// <summary>What <c>x.Claims.TryGetValue(name, …)</c> or <c>x.Claims[name]</c> asks for.</summary>
    private static ExpressionSyntax? ClaimRead(SyntaxNode node) => node switch
    {
        InvocationExpressionSyntax
        {
            Expression: MemberAccessExpressionSyntax
            {
                Name.Identifier.Text: "TryGetValue" or "GetValueOrDefault" or "ContainsKey",
                Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "Claims" }
            },
            ArgumentList.Arguments: [var name, ..]
        } => name.Expression,

        ElementAccessExpressionSyntax
        {
            Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "Claims" },
            ArgumentList.Arguments: [var name]
        } => name.Expression,

        _ => null
    };
}
