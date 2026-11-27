using Apache.Calcite.Cosmos.Facts.Rendering;

namespace Apache.Calcite.Cosmos.Adapter.Sql
{

    /// <summary>
    /// That a call of a function, compared in a <c>WHERE</c> by a test with a value the statement sends holding a character
    /// of a band, is answered otherwise than its value compared with it, or is not vouched to be answered as it, on the
    /// targets in <see cref="On"/>, a <c>Service</c> row's: Azure's <c>REVERSE</c> of a path, compared by <c>=</c> with a
    /// parameter holding a supplementary character, keeps nothing where its projection compares true, and no other
    /// comparison of it with one is vouched for. Read by <see cref="CosmosAxiomRows.ReadFilterParts"/> into the rendering
    /// graph's <c>filterparts</c>.
    /// </summary>
    /// <param name="Function">The function, by the name its function rows key it by.</param>
    /// <param name="Test">The test the call is compared by.</param>
    /// <param name="Band">The band of a character the value sent holds, by its member (<c>JsonValues.CharacterClasses</c>).</param>
    /// <param name="On">The targets that answer so.</param>
    internal sealed record CosmosFilterPart(string Function, CosmosServiceTest Test, string Band, CosmosAxiomTarget On);

}
