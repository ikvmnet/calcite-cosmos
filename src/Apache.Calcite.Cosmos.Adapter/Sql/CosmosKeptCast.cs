namespace Apache.Calcite.Cosmos.Adapter.Sql
{

    /// <summary>
    /// A cast of a parameter that keeps the value the parameter carries, a <c>Calcite</c> row's (3B): a conversion, by the
    /// name of Calcite's kind of call, from one precision of a temporal type to another precision of the same type, which
    /// the predicate loader reads as the parameter itself (<see cref="CosmosAxiomRows.ReadKeptCasts"/>).
    /// </summary>
    /// <param name="Type">The type cast from and to, by its name: <c>DATE</c>, <c>TIMESTAMP</c>.</param>
    /// <param name="Kind">The conversion, by the name of its kind of call: <c>CAST</c>, or <c>SAFE_CAST</c>, which a <c>TRY_CAST</c> is planned as.</param>
    internal sealed record CosmosKeptCast(string Type, string Kind);

}
