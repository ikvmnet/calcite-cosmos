namespace Apache.Calcite.Cosmos.Adapter.Tests.EndToEnd.Corpus.ProviderShaped
{

    /// <summary>
    /// A statement as a provider that casts its parameters writes it (<see cref="ProviderStatements"/>).
    /// </summary>
    /// <param name="Name">Its name: the shape, the way the entity is read, and what it holds.</param>
    /// <param name="Shape">The planner map's shape it is written in, 1 to 16 (<c>maps/planner.md</c> §6.2).</param>
    /// <param name="Way">How the entity reaches the container: <see cref="ProviderSchema.View"/> or <see cref="ProviderSchema.Document"/>.</param>
    /// <param name="Conditions">How many conditions its <c>WHERE</c> holds, its top-level conjuncts as written; none where it has no <c>WHERE</c>.</param>
    /// <param name="Cast">Whether each of its conditions compares with a parameter cast to a store type, <c>CAST(? AS T)</c>.</param>
    /// <param name="Sql">Its text.</param>
    internal sealed record ProviderStatement(string Name, int Shape, string Way, int Conditions, bool Cast, string Sql);

}
