using Xunit;

namespace Diaspora.IntegrationTests.Common;

/// <summary>
/// The test classes that read the emails notices are sent as, over one application and one database.
/// <para>
/// See <see cref="HousingCollection"/> for why collections exist here. They share a clock as well, so a class
/// that moves it puts it back after each test, for the next one to sign in by.
/// </para>
/// </summary>
[CollectionDefinition(Name)]
public sealed class EmailCollection : ICollectionFixture<EmailRecordingWebApplicationFactory>
{
    public const string Name = "Email";
}
