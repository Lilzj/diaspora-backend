using Xunit;

namespace Diaspora.IntegrationTests.Common;

/// <summary>
/// The PostgreSQL-only test classes (<see cref="PostgresFactAttribute"/>), run one at a time
/// (22 Dec 2026).
/// <para>
/// <b>They share one database</b>, whichever <c>DIASPORA_TEST_POSTGRES</c> names, and so one outbox,
/// though each class builds its own application. As separate collections they ran in parallel, and an
/// outbox drain leases what it dispatches: one class's drain could still be delivering another class's
/// messages after that class's own drain had returned and its erasure had begun. An activity fact the
/// other class seeded before its erasure was then recorded after Analytics' erasure had run, and the
/// test that looked for it failed now and then, in CI's PostgreSQL job as much as locally. In one
/// collection they run serially, so each drain delivers only its own class's work.
/// </para>
/// <para>
/// No collection fixture: the classes keep the application they build for themselves.
/// </para>
/// </summary>
[CollectionDefinition(Name)]
public sealed class PostgresCollection
{
    public const string Name = "Postgres";
}
