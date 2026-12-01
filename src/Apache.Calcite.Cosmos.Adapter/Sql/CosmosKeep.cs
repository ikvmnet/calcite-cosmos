using Apache.Calcite.Cosmos.Facts.Rendering;

namespace Apache.Calcite.Cosmos.Adapter.Sql
{

    /// <summary>
    /// That a comparator's spelling keeps a test exactly where Calcite keeps it, past every band the spelling rewrites or
    /// its order moves, a <c>Service</c> spelling row's: the emulator's stored spelling is one to one, so two strings it
    /// stores, and a string against a value sent in that spelling, are equal exactly where Calcite's are, U+0000 and U+FDD0
    /// among them, though its order moves U+0000. Read by <see cref="CosmosAxiomRows.ReadKeeps"/> into S's
    /// <c>spellingkeeps</c>, which the rule that places a pair anywhere over a moved band reads.
    /// </summary>
    /// <param name="Comparator">The comparator, an order key's answer.</param>
    /// <param name="Test">The comparison it keeps.</param>
    internal sealed record CosmosKeep(CosmosAnswer Comparator, CosmosServiceTest Test);

}
