using Diaspora.Application.Identity.Models;

namespace Diaspora.Application.Identity.Abstractions;

/// <summary>
/// Mints tokens for trusted platform services rather than for members.
/// <para>
/// The Trust &amp; Verification Engine has to call Identity to deliver a verdict, and it is
/// not a person: it has no password, no phone number and no session. Forcing it through the
/// member authentication path would mean creating a fake account with a real credential —
/// a far worse outcome than giving service callers their own, narrower token type.
/// </para>
/// <para>
/// Service tokens carry an explicit token-type claim, hold only the permissions they are
/// issued for, and never carry a session. Token validation branches on that claim, so a
/// service token can never be mistaken for a member's and vice versa.
/// </para>
/// <para>
/// <b>Retired as unreachable, 18 November 2026 (BSEC-013, BSOLID-007).</b> Everything above is
/// still true of the token <em>shape</em>. What is not true is that this platform mints one. Every
/// deployment applies a trust decision in process (<c>LoopbackTrustDecisionPublisher</c>, since
/// September 2026), which needs no token, and the route for a Trust engine delivering over HTTP
/// (<c>Trust:Decisions:Mode = Http</c>) presents a token from its configuration, signed elsewhere.
/// So no production code has ever called this; its only callers were two lines of test
/// infrastructure. The note written here on 18 November said the engine ran outside this process;
/// the code says otherwise.
/// </para>
/// <para>
/// <b>Why that was worth acting on rather than leaving.</b> A registered, unreachable
/// <em>security</em> capability reads as an implemented control during a review — the audit says
/// this happened to it and to <c>OtpPurpose.StepUpAuthentication</c> in the same pass. And the
/// principal it produces skips every live-state check by design: no session, no account lookup, no
/// security stamp. A component that can mint one has no reason to be resolvable from the container
/// until something needs it.
/// </para>
/// <para>
/// <b>What would revive it.</b> A service caller that has to mint its own token inside this
/// process. Service tokens are signed with the member key, so since 1 December 2026 every one is
/// refused unless a deployment sets <c>Identity:Jwt:AcceptServiceTokens</c> (BSEC-013). A caller
/// revived here should come with a <c>kid</c>-scoped key of its own, so that turning the setting on
/// does not let the member key mint one.
/// </para>
/// </summary>
/// <seealso href="../../../../docs/adrs/adr-020-retiring-an-abstraction.md"/>
[Obsolete(
    "IServiceTokenIssuer is retired as unreachable: no production code mints a service token. " +
    "Trust decisions are applied in process, and a Trust engine delivering over HTTP presents a " +
    "token from its configuration. Every service token is refused unless " +
    "Identity:Jwt:AcceptServiceTokens is set. Do not resolve or implement this — if a service " +
    "caller ever has to mint one in-process, revive it together with a kid-scoped signing key so " +
    "the member key cannot mint one. See ADR-020, and BSEC-013 and BSOLID-007 of the November " +
    "2026 pre-launch audit.",
    error: true,
    DiagnosticId = "DSP7001")]
public interface IServiceTokenIssuer
{
    AccessTokenDescriptor Issue(ServiceTokenRequest request);
}
