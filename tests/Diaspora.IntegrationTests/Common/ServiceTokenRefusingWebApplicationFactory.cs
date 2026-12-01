namespace Diaspora.IntegrationTests.Common;

/// <summary>
/// The same host, with service tokens left as a deployment leaves them: refused. BSEC-013.
/// <para>
/// The base factory turns them on, because the suite reaches a verified member the way a Trust
/// engine delivering over HTTP would. This one does not write the setting at all, so the refusal it
/// runs is the default a deployment gets, not a value chosen to make a test pass.
/// </para>
/// </summary>
public sealed class ServiceTokenRefusingWebApplicationFactory : CustomWebApplicationFactory
{
    protected override bool AcceptsServiceTokens => false;
}
