using System.Collections.Generic;
using System.Linq;

using Apache.Calcite.Cosmos.Adapter.Client;

using org.apache.calcite.sql.type;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Coverage
{

    /// <summary>
    /// The SQL types the adapter reads a document's value as: every <c>SqlTypeName</c>
    /// <see cref="CosmosJson.CanRead(SqlTypeName?, SqlTypeName?)"/> holds for, computed from Calcite's own list, never
    /// written by hand, so that a type the reader gains is a type the completeness probe draws document values from
    /// (<see cref="OperatorCompleteness"/>).
    /// </summary>
    internal static class CosmosReadableTypes
    {

        /// <summary>Gets the readable types, in Calcite's order.</summary>
        public static IReadOnlyList<SqlTypeName> All { get; } = [.. SqlTypeName.values().Where(type => CosmosJson.CanRead(type))];

    }

}
