using System.Collections.Generic;

using org.apache.calcite.rex;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Coverage
{

    /// <summary>
    /// Decisions no call on a Rex type makes, for <see cref="RexDecidersTests"/> to scan: an equality of nodes, a lookup by
    /// one, a lookup by a record holding one, and a visitor's flag; and an identity and a list's add, which decide nothing
    /// of a node.
    /// </summary>
    internal static class RexDeciderEqualityFixture
    {

        /// <summary>An equality of nodes, which Calcite's equality decides.</summary>
        public static bool Same(RexNode node, RexNode other) => node.Equals(other);

        /// <summary>A lookup by a node, which compares it with each node the set holds.</summary>
        public static bool Seen(HashSet<RexNode> seen, RexNode node) => seen.Contains(node);

        /// <summary>A lookup by a record holding a node, whose equality the compiler wrote over the node's.</summary>
        public static bool Held(HashSet<Pair> held, RexNode node) => held.Contains(new Pair(node, 0));

        /// <summary>An identity and a list's add, which compare no node with another.</summary>
        public static bool Identical(List<RexNode> nodes, RexNode node)
        {
            nodes.Add(node);
            return ReferenceEquals(nodes[0], node);
        }

        /// <summary>A visitor's flag, read once the walk is done.</summary>
        public static bool Blocked(RexNode node)
        {
            var walk = new Walk();
            node.accept(walk);
            return walk.Blocked;
        }

        /// <summary>A record holding a node, whose equality and printing the compiler writes.</summary>
        public sealed record Pair(RexNode Node, int Ordinal);

        /// <summary>A visitor that flags a reference it meets.</summary>
        public sealed class Walk : RexShuttle
        {

            /// <summary>Set where the walk met a reference.</summary>
            public bool Blocked { get; private set; }

            /// <inheritdoc />
            public override RexNode visitInputRef(RexInputRef inputRef)
            {
                Blocked = true;
                return inputRef;
            }

        }

    }

}
