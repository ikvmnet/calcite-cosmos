using System;
using System.Collections.Generic;
using System.Threading.Tasks;

using org.apache.calcite.rex;
using org.apache.calcite.sql;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Coverage
{

    /// <summary>
    /// Members whose reads the compiler moves out of their own bodies, for <see cref="RexDecidersTests"/> to scan: an
    /// iterator's and an async method's into a state machine's <c>MoveNext</c>, a lambda's and a local function's into a
    /// generated method, a property's into its accessor. Each must be read as the member that declares it.
    /// </summary>
    internal static class RexDeciderFixture
    {

        /// <summary>An iterator, whose test of a node's class sits in its state machine.</summary>
        public static IEnumerable<RexNode> Literals(IEnumerable<RexNode> nodes)
        {
            foreach (var node in nodes)
                if (node is RexLiteral)
                    yield return node;
        }

        /// <summary>An async method, whose read sits in its state machine.</summary>
        public static async Task<bool> Later(RexNode node)
        {
            await Task.Yield();
            return node.isAlwaysFalse();
        }

        /// <summary>A lambda, whose read sits in a generated method of a generated type.</summary>
        public static Func<RexNode, bool> Calls() => node => node.getKind() == SqlKind.OTHER_FUNCTION;

        /// <summary>A local function, whose read sits in a generated method of this type.</summary>
        public static bool Local(RexNode node)
        {
            return Truth(node);

            static bool Truth(RexNode n) => n.isAlwaysTrue();
        }

        /// <summary>A lambda inside an iterator, which reads through <see cref="Local"/>.</summary>
        public static IEnumerable<bool> Each(IEnumerable<RexNode> nodes)
        {
            Func<RexNode, bool> local = n => Local(n);
            foreach (var node in nodes)
                yield return local(node);
        }

        /// <summary>A delegate made over <see cref="Local"/>, which is a read of it as a call is.</summary>
        public static Func<RexNode, bool> Over() => Local;

        /// <summary>A property, whose read sits in its accessor.</summary>
        public static bool IsLiteral => Node is RexLiteral;

        /// <summary>The node <see cref="IsLiteral"/> tests.</summary>
        public static RexNode? Node => null;

    }

}
