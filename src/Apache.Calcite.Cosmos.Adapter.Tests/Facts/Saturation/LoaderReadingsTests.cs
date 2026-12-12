using System;
using System.Collections.Generic;
using System.Linq;

using Apache.Calcite.Cosmos.Adapter.Tests.EndToEnd;
using Apache.Calcite.Cosmos.Adapter.Tests.Facts.Rendering;
using Apache.Calcite.Cosmos.Facts;
using Apache.Calcite.Cosmos.Facts.Saturation;

using Eggnog;

using FluentAssertions;

using Xunit;

using static Apache.Calcite.Cosmos.Facts.Saturation.JsonValues;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Facts.Saturation
{

    /// <summary>
    /// The readers the audits of what a reading keeps and where it raises ask are the loader's (<see cref="LoaderReadings"/>):
    /// every reader it builds over the corpora is one of them, and those they name without asking are named for a reason
    /// that holds.
    /// </summary>
    public sealed class LoaderReadingsTests
    {

        /// <summary>
        /// Every reader the loader builds over every input the rendering graph reads, each conjunct's atoms as the facts
        /// graph's vocabulary reads them and each computed place as the rendering graph does, is one the audits name.
        /// Explicit, and run at the gate, where the partition run plans its 1,000 predicates.
        /// </summary>
        [Fact(Explicit = true)]
        public void EveryReaderTheLoaderBuildsIsAudited() => Audited(RenderingInputs.All(CosmosDifferentialTests.PartitionedPredicates));

        /// <summary>
        /// Every reader the loader builds over twenty statements spread across the inputs is one the audits name, per pull
        /// request.
        /// </summary>
        [Fact]
        public void EveryReaderTheLoaderBuildsOverTwentyIsAudited() =>
            Audited(RenderingInputs.All(CosmosDifferentialTests.DefaultPartitionedPredicates).Where((_, i) => i % 59 == 0).Take(20));

        /// <summary>
        /// The probe declaration reaches a computed place of each text type, which the rendering graph reads as
        /// <c>typed:</c> of its type and no atom reads, beside the readers the hand-written lists never held.
        /// </summary>
        [Fact]
        public void TheProbeDeclarationReachesAComputedPlaceAndTheReadersNoListHeld()
        {
            var families = LoaderReadings.Families(LoaderReadings.Predicates()).ToList();

            families.Should().Contain(new[] { "VARCHAR", "CHAR" }.Select(type => (PredicateAtom.TypedReader(type), "a computed place")));
            LoaderReadings.Readers.Should().Contain([PredicateAtom.QueryReader, PredicateAtom.TypedReader("VARIANT"), PredicateAtom.ElementReader, PredicateAtom.RawIn("CHAR")]);
        }

        /// <summary>
        /// The readers the audits ask that the loader builds none of are named so only while it builds none: a reader it
        /// comes to build leaves the list.
        /// </summary>
        [Fact]
        public void TheLoaderBuildsNoneOfTheReadersNamedUnbuilt()
        {
            LoaderReadings.Unbuilt.Should().NotBeEmpty().And.NotIntersectWith(LoaderReadings.Readers);
            LoaderReadings.Audited.Should().Contain(LoaderReadings.Unbuilt).And.Contain(LoaderReadings.Readers);
        }

        /// <summary>
        /// The element reading is asked nothing because its rows read it as anything and a raise: every atom over it, but
        /// the presence test and the type tests, which ask the document's kind whatever reads it, keeps every value under
        /// either truth, and every atom over it may raise over every class, so that neither a stratum nor a reduce rests on
        /// one.
        /// </summary>
        [Fact]
        public void TheElementReadingKeepsEveryValueAndMayRaiseOverEveryClass()
        {
            const string element = PredicateAtom.ElementReader;
            LoaderReadings.Unchecked.Keys.Should().Equal(element, PredicateAtom.TypedReader("ANY"));
            KeepsEveryValueAndMayRaiseOverEveryClass(element);
        }

        /// <summary>
        /// <c>typed:ANY</c>, <c>RETURNING ANY</c> written in a statement and a computed place Calcite types <c>ANY</c>, is
        /// asked nothing for the element reading's reason: no row reads it, so every atom over it keeps every value under
        /// either truth and may raise over every class. The loader builds it of both, and reads the adapter's own accessor
        /// re-typed <c>ANY</c>, typed <c>NOT NULL</c>, as the raw value still.
        /// </summary>
        [Fact]
        public void ATypedAnyReadingKeepsEveryValueAndMayRaiseOverEveryClass()
        {
            var any = PredicateAtom.TypedReader("ANY");
            KeepsEveryValueAndMayRaiseOverEveryClass(any);

            var probe = new LoaderReadings.Probe();
            probe.Loading.ReadValue(probe.Accessor(probe.Type(org.apache.calcite.sql.type.SqlTypeName.ANY)!, "$.a")).Should().BeOfType<SqlValue.Typed>().Which.Type.Should().Be("ANY");
            probe.Loading.ReadValue(probe.Accessor(probe.Sql(org.apache.calcite.sql.type.SqlTypeName.ANY), "$.a")).Should().BeOfType<SqlValue.Raw>();
            LoaderReadings.Readers.Should().Contain(any);
            LoaderReadings.Families(LoaderReadings.Predicates()).Should().Contain((any, "a computed place"));
        }

        /// <summary>
        /// No path is read through <c>RETURNING ANY</c> written in a statement, null over a structure where the raw value holds
        /// one: no test of it, of an item of it, of an accessor or a <c>JSON_QUERY</c> over it, or of a cast of it to text reads
        /// a raw value, a rendering or a query of a path. Each reads it as the reading it is, or not at all.
        /// </summary>
        [Fact]
        public void NothingReadsAPathThroughAnAccessorReturningAny()
        {
            var probe = new LoaderReadings.Probe();
            var any = probe.Accessor(probe.Type(org.apache.calcite.sql.type.SqlTypeName.ANY)!, "$");
            var at = probe.Rex.makeLiteral("$.a");
            var through = new[]
            {
                any,
                probe.Item(any, probe.Rex.makeLiteral("a"))!,
                probe.Call(probe.Type(org.apache.calcite.sql.type.SqlTypeName.VARCHAR)!, org.apache.calcite.sql.fun.SqlStdOperatorTable.JSON_VALUE, any, at),
                probe.Call(probe.Type(org.apache.calcite.sql.type.SqlTypeName.INTEGER)!, org.apache.calcite.sql.fun.SqlStdOperatorTable.JSON_VALUE, any, at),
                probe.Call(probe.Type(org.apache.calcite.sql.type.SqlTypeName.ANY)!, org.apache.calcite.sql.fun.SqlStdOperatorTable.JSON_VALUE, any, at),
                probe.Call(probe.Type(org.apache.calcite.sql.type.SqlTypeName.VARCHAR)!, org.apache.calcite.sql.fun.SqlStdOperatorTable.JSON_QUERY, any, at),
                probe.Cast(probe.Type(org.apache.calcite.sql.type.SqlTypeName.VARCHAR)!, any)!,
            };

            foreach (var reading in through)
                LoaderReadings.ReadersOf(probe.Tests(reading).Select(test => probe.Loading.Read(test)))
                    .Should().OnlyContain(reader => reader == PredicateAtom.TypedReader("ANY"), reading.ToString());
        }

        /// <summary>
        /// <c>JSON_QUERY</c> is its own reading of the path where it returns text alone: <c>RETURNING</c> an <c>ARRAY</c>,
        /// which Calcite's validator writes as the plain call, its type alone saying so, raises over an object where that
        /// reading answers, and is no reading of it.
        /// </summary>
        [Fact]
        public void AJsonQueryReturningAnArrayIsNoQueryReading()
        {
            var probe = new LoaderReadings.Probe();
            var array = probe.ArrayQuery("$.a");

            probe.Loading.ReadValue(array).Should().BeNull("a call over flags, which are no values, so that a conjunct over it is opaque");
            LoaderReadings.ReadersOf(probe.Tests(array).Select(test => probe.Loading.Read(test))).Should().NotContain(PredicateAtom.QueryReader);
            probe.Loading.ReadValue(probe.Call(probe.Sql(org.apache.calcite.sql.type.SqlTypeName.VARCHAR), org.apache.calcite.sql.fun.SqlStdOperatorTable.JSON_QUERY, probe.Doc, probe.Rex.makeLiteral("$.a")))
                .Should().BeOfType<SqlValue.Query>("returning text, it is");
        }

        /// <summary>
        /// Every atom over a reader its rows read as anything and a raise, but the presence test and the type tests, which ask
        /// the document's kind whatever reads it, keeps every value under either truth, and every atom over it may raise over
        /// every class.
        /// </summary>
        static void KeepsEveryValueAndMayRaiseOverEveryClass(string reader)
        {
            var atoms = new[] { PredicateAtom.IsNull(reader), PredicateAtom.Affix(reader, PredicateAtom.LikeTest, "3%") }
                .Concat(new[] { PredicateAtom.Equal, PredicateAtom.NotEqual, PredicateAtom.Less, PredicateAtom.GreaterOrEqual }
                    .SelectMany(op => new[] { PredicateAtom.CompareParameter(reader, op), PredicateAtom.Compare(reader, op, Of("30")), PredicateAtom.Compare(reader, op, Of(30m)) }))
                .ToList();
            var kinds = FactsReadings.TestKinds.Where(row => row.Test != "IS_DEFINED").Select(row => PredicateAtom.TypeTest(reader, row.Test, row.Kinds)).Append(PredicateAtom.IsDefined(reader));
            var classes = new[] { PathValues.AbsentKind, NullType, BooleanType, IntegerType, FractionType, StringType, ObjectType, ArrayType }
                .Select(kind => PathValues.OfKinds(ValueSet.Of(kind))).ToList();

            J?[] values = [null, new J.Null(), new J.Bool(true), new J.Num(30m), new J.Num(2.5m), new J.Str("30"), new J.Obj(new(StringComparer.Ordinal)), new J.Arr([])];
            foreach (var atom in atoms)
                foreach (var truth in new[] { false, true })
                    values.Should().OnlyContain(value => PopulationD.Admits(atom.Kept(truth, FactsReadings.Rows, FactsReadings.Columns), value), $"{atom} keeps every value {truth}");

            foreach (var atom in atoms.Concat(kinds))
                classes.Should().OnlyContain(values => atom.RaisesOver(values, FactsReadings.Columns, FactsReadings.Rows), $"{atom} may raise over every class");
        }

        /// <summary>
        /// Plans each statement through a recorder, and asks that every reader the loader built over the conjuncts it read be
        /// one the audits name.
        /// </summary>
        static void Audited(IEnumerable<RenderingInputs.Statement> statements)
        {
            var recorder = new RenderingRecorder();
            using (recorder.Arm())
                foreach (var statement in statements)
                    statement.Plan();

            var conjuncts = recorder.Read.SelectMany(s => s.Statement.Conjuncts).DistinctBy(c => c.Digest).ToList();
            var outside = LoaderReadings.Families(conjuncts).Where(f => LoaderReadings.Audited.Contains(f.Reader) == false).ToList();

            TestContext.Current.TestOutputHelper?.WriteLine($"{recorder.Read.Count:N0} statements read, {conjuncts.Count:N0} conjuncts; readers: "
                + string.Join(", ", LoaderReadings.ReadersOf(conjuncts).Order(StringComparer.Ordinal)));
            conjuncts.Should().NotBeEmpty();
            outside.Should().BeEmpty("every reader the loader builds is one the audits name");
        }

    }

}
