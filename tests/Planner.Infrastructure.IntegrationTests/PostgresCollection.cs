namespace Planner.Infrastructure.IntegrationTests;

/// <summary>Put database tests in <c>[Collection(PostgresCollectionDefinition.Name)]</c> to share one container.</summary>
[CollectionDefinition(Name)]
public sealed class PostgresCollectionDefinition : ICollectionFixture<PostgresFixture>
{
    public const string Name = "postgres";
}
