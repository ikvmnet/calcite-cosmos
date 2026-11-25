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
        /// Every operand of a connective and of a comparison is read over every row, and of a <c>CASE</c> its first condition
        /// alone, as Calcite evaluates them (<c>Calcite.ConnectivesAreKleene</c>, <c>Calcite.CaseTakesTheFirstTrueArm</c>); a
        /// conjunct's own slots are those of every parameter it holds.
        /// </summary>
        [Fact]
        public void EveryRowReadsEveryOperandButACasesLaterConditionsAndItsArms()
        {
            var types = new JavaTypeFactoryImpl();
            var rex = new RexBuilder(types);
            var one = rex.makeExactLiteral(java.math.BigDecimal.ONE);
            RexNode Equal(int ordinal) =>
                rex.makeCall(SqlStdOperatorTable.EQUALS, rex.makeDynamicParam(types.createTypeWithNullability(types.createSqlType(SqlTypeName.INTEGER), true), ordinal), one);

            var @case = rex.makeCall(SqlStdOperatorTable.CASE, Equal(0), Equal(1), Equal(2), Equal(3), Equal(4));
            var node = rex.makeCall(SqlStdOperatorTable.AND, rex.makeCall(SqlStdOperatorTable.OR, @case, Equal(5)), rex.makeCall(SqlStdOperatorTable.NOT, Equal(6)));

            var read = CosmosParameterSlots.ReadOverEveryRow(node);
            read.Keys.Should().BeEquivalentTo([0L, 5L, 6L]);
            read.Values.Should().OnlyContain(s => s.TypeName == SqlTypeName.INTEGER);
            CosmosParameterSlots.In(node).Keys.Should().BeEquivalentTo(Enumerable.Range(0, 7).Select(i => (long)i));
        }

    }

}
