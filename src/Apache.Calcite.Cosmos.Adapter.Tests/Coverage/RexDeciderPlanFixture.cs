using System.Collections.Generic;
using System.Linq;

using org.apache.calcite.rel;
using org.apache.calcite.rel.core;
using org.apache.calcite.rex;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Coverage
{

    /// <summary>
    /// Members that decide on a plan object or a sequence's nodes, and a helper that answers in a record, for
    /// <see cref="RexDecidersTests"/> to scan.
    /// </summary>
    internal static class RexDeciderPlanFixture
    {

        /// <summary>Whether an aggregate groups once, by one key set.</summary>
        public static bool Simple(Aggregate aggregate) => aggregate.getGroupType() == Aggregate.Group.SIMPLE;

        /// <summary>Whether a join's condition is an equality of keys.</summary>
        public static bool Equi(JoinInfo info) => info.isEqui();

        /// <summary>Whether a key sorts descending.</summary>
        public static bool Descending(RelFieldCollation collation) => collation.getDirection() == RelFieldCollation.Direction.DESCENDING;

        /// <summary>Whether a key places nulls first.</summary>
        public static bool NullsFirst(RelFieldCollation collation) => collation.nullDirection == RelFieldCollation.NullDirection.FIRST;

        /// <summary>Whether a sequence holds a local reference, a test of each node's class.</summary>
        public static bool Locals(IEnumerable<RexNode> nodes) => nodes.OfType<RexLocalRef>().Any();

        /// <summary>A helper answering in a record, not a boolean, which <see cref="Kept"/> decides through.</summary>
        public static Admission Admit(RexNode node) => new(node.isAlwaysTrue());

        /// <summary>Whether a node is kept, read off <see cref="Admit"/>'s record.</summary>
        public static bool Kept(RexNode node) => Admit(node).Kept;

        /// <summary>The answer <see cref="Admit"/> gives.</summary>
        public sealed record Admission(bool Kept);

    }

}
