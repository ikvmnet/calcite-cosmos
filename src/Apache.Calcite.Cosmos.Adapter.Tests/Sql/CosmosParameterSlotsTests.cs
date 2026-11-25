using System.Linq;

using Apache.Calcite.Cosmos.Adapter.Sql;

using FluentAssertions;

using org.apache.calcite.jdbc;
using org.apache.calcite.rex;
using org.apache.calcite.sql.fun;
using org.apache.calcite.sql.type;

using Xunit;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Sql
{

    public class CosmosParameterSlotsTests
    {

        /// <summary>
        /// Every parameter an expression holds has its slot, however deep: beneath a connective, in a comparison, and in a
        /// <c>CASE</c>'s later conditions and its arms as in its first condition.
        /// </summary>
        [Fact]
        public void EveryParameterAnExpressionHoldsHasItsSlot()
        {
            var types = new JavaTypeFactoryImpl();
            var rex = new RexBuilder(types);
            var one = rex.makeExactLiteral(java.math.BigDecimal.ONE);
            RexNode Equal(int ordinal) =>
                rex.makeCall(SqlStdOperatorTable.EQUALS, rex.makeDynamicParam(types.createTypeWithNullability(types.createSqlType(SqlTypeName.INTEGER), true), ordinal), one);

            var @case = rex.makeCall(SqlStdOperatorTable.CASE, Equal(0), Equal(1), Equal(2), Equal(3), Equal(4));
            var node = rex.makeCall(SqlStdOperatorTable.AND, rex.makeCall(SqlStdOperatorTable.OR, @case, Equal(5)), rex.makeCall(SqlStdOperatorTable.NOT, Equal(6)));

            var held = CosmosParameterSlots.In(node);
            held.Keys.Should().BeEquivalentTo(Enumerable.Range(0, 7).Select(i => (long)i));
            held.Values.Should().OnlyContain(s => s.TypeName == SqlTypeName.INTEGER);
        }

    }

}
