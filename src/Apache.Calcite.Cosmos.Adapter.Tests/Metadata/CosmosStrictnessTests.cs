using System.Linq;

using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Sql;
using Apache.Calcite.Cosmos.Adapter.Tests.Facts.Rendering;
using Apache.Calcite.Cosmos.Facts.Saturation;

using FluentAssertions;

using org.apache.calcite.plan;
using org.apache.calcite.sql.fun;

using Xunit;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Metadata
{

    /// <summary>
    /// The one reader of strictness: Calcite's declared null policy and the measured row, one row an operator by the key and
    /// the readings the IR reads it by (<see cref="CosmosStrictness"/>), which the rendering graph's <c>strictop</c> lattice
    /// meets.
    /// </summary>
    public sealed class CosmosStrictnessTests
    {

        /// <summary>Whether S holds a name strict: the meet of its operators' rows, or none where no operator is read by it.</summary>
        static bool? Strict(string name) => ProbeRows.ProbeTheory.Theory.TryGet(ProbeRows.ProbeTheory.StrictOp.Of(name), out var strict) ? strict : null;

        /// <summary>
        /// The comparisons, <c>LIKE</c>, the arithmetic, the cast, <c>NOT</c>, <c>ITEM</c>, <c>FLOOR</c> and <c>CEIL</c>
        /// by Calcite's declared policy, a <c>TRIM</c> by each flag the loader spells it with, the membership the IR reads,
        /// and every function the measured row names are strict in S; what answers a value over a null, or decides null, is
        /// not.
        /// </summary>
        [Fact]
        public void TheDeclaredPolicyAndTheMeasuredRowNameTheStrictOperators()
        {
            string[] strict = ["=", "<>", "<", "<=", ">", ">=", "LIKE", CosmosAxioms.Plus, CosmosAxioms.Minus, CosmosAxioms.Multiply, CosmosAxioms.Divide, "CAST", "NOT", "ITEM",
                CosmosOperatorKey.Of(SqlStdOperatorTable.FLOOR), CosmosOperatorKey.Of(SqlStdOperatorTable.CEIL), "TRIM BOTH", "TRIM LEADING", "TRIM TRAILING",
                PredicateWriter.In, .. CosmosAxioms.Get(CosmosStrictness.Functions).Subjects!];
            strict.Where(name => Strict(name) != true).Should().BeEmpty();
            new[] { CosmosOperatorKey.Of(SqlLibraryOperators.CONCAT_WS), StringCalls.ConcatFunction, "COALESCE", "CASE", PredicateWriter.IsNull, "IS NOT NULL", "AND", "OR", PredicateWriter.IsDefined, "IS_STRING" }
                .Where(name => Strict(name) != false).Should().BeEmpty();
        }

        /// <summary>
        /// The IR names a call by its operator's key, so an operator is strict by its own row, whatever another of its name
        /// declares: Calcite's <c>EXTRACT</c> of a date is strict, as Calcite declares it, beside a library's
        /// <c>EXTRACT</c> of a path from XML, which is not; MSSQL's <c>CONVERT</c>, a cast, beside the standard one; and
        /// BigQuery's and Oracle's <c>GREATEST</c> beside PostgreSQL's, which skips a null. While the IR named a call by its
        /// name alone, the rows of a name met and none of these was strict. No row is read by a name several operators
        /// share.
        /// </summary>
        [Fact]
        public void AnOperatorIsStrictByItsOwnRowWhateverItsNameIsAnothers()
        {
            Strong.policy(SqlStdOperatorTable.EXTRACT).Should().Be(Strong.Policy.ANY);
            Strong.policy(SqlLibraryOperators.EXTRACT_XML).Should().NotBe(Strong.Policy.ANY);
            Strong.policy(SqlLibraryOperators.MSSQL_CONVERT).Should().Be(Strong.Policy.ANY);
            Strong.policy(SqlStdOperatorTable.CONVERT).Should().NotBe(Strong.Policy.ANY);

            Strict(CosmosOperatorKey.Of(SqlStdOperatorTable.EXTRACT)).Should().BeTrue();
            Strict(CosmosOperatorKey.Of(SqlLibraryOperators.EXTRACT_XML)).Should().BeFalse();
            Strict(CosmosOperatorKey.Of(SqlLibraryOperators.MSSQL_CONVERT)).Should().BeTrue();
            Strict(CosmosOperatorKey.Of(SqlStdOperatorTable.CONVERT)).Should().BeFalse();
            Strict(CosmosOperatorKey.Of(SqlLibraryOperators.GREATEST)).Should().BeTrue("BigQuery's and Oracle's GREATEST is null over a null, as Calcite declares");
            Strict(CosmosOperatorKey.Of(SqlLibraryOperators.GREATEST_PG)).Should().BeFalse("PostgreSQL's skips a null");
            Strict("EXTRACT").Should().BeNull("no call is read by a name its operators share");

            CosmosStrictness.Operators.Where(o => CosmosOperatorKey.SharedNames.Contains(o.Name)).Should().BeEmpty();
        }

        /// <summary>
        /// Every row is of an operator the universe holds, by its key, or of a reading the loader spells of one: a
        /// <c>TRIM</c> by its flag. The cast from text to text and the choice are their standard operators' keys, which
        /// every operator of their kinds is read as too.
        /// </summary>
        [Fact]
        public void EveryRowIsAKeyOrAReadingTheLoaderSpells()
        {
            CosmosStrictness.Operators.Select(o => o.Name).Distinct()
                .Where(name => CosmosOperatorKey.OperatorOf(name) is null && name is not ("TRIM BOTH" or "TRIM LEADING" or "TRIM TRAILING"))
                .Should().BeEmpty();
            CosmosStrictness.Operators.Select(o => o.Name).Should().Contain(CosmosOperatorUniverse.All.Select(CosmosOperatorKey.Of));
        }

    }

}
