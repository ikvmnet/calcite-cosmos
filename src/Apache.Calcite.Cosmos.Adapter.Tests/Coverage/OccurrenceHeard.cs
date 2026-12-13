namespace Apache.Calcite.Cosmos.Adapter.Tests.Coverage
{

    /// <summary>
    /// One question a site told the census of (<see cref="OccurrenceRecorder"/>): the site, the position the expression
    /// stood in, the expression's digest and its digest with every cast left out (<see cref="OccurrenceCensus.Uncast"/>),
    /// what the site answered and why.
    /// </summary>
    internal sealed record OccurrenceHeard(string Site, string Position, string Digest, string Uncast, string Outcome, string? Reason);

}
