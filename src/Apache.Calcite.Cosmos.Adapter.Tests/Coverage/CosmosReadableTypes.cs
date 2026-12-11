using System.Collections.Generic;
using System.Linq;

using Apache.Calcite.Cosmos.Adapter.Client;

using org.apache.calcite.sql.type;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Coverage
{

    /// <summary>
    /// Every SQL type the adapter's reader reads a value of (<see cref="CosmosJson.CanRead(SqlTypeName?, SqlTypeName?)"/>),
    /// computed over <c>SqlTypeName.values()</c>, so a type the reader gains is one every test reading this list asks: what
    /// a probe types its declared fields and readings with.
    /// </summary>
    internal static class CosmosReadableTypes
    {

        /// <summary>The readable types, in <c>SqlTypeName</c>'s own order.</summary>
        public static readonly IReadOnlyList<SqlTypeName> All = [.. SqlTypeName.values().Where(type => CosmosJson.CanRead(type))];

    }

}
