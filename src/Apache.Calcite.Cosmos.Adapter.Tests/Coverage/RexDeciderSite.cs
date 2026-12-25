using System.Collections.Immutable;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Coverage
{

    /// <summary>A member the decider scan flags: the source file its body is in, and each read it makes.</summary>
    /// <param name="Member">The member.</param>
    /// <param name="File">Its file, under the adapter's project folder.</param>
    /// <param name="Reads">Its reads, named as <see cref="RexDeciderScan"/> names them, in order.</param>
    /// <param name="Called">Whether another member of the assembly calls it, or makes a delegate over it.</param>
    internal sealed record RexDeciderSite(RexDeciderMember Member, string File, ImmutableArray<string> Reads, bool Called);

}
