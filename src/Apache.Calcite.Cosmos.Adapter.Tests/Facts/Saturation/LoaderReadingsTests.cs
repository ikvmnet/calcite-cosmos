using System;
using System.Collections.Generic;
using System.Linq;

using Apache.Calcite.Cosmos.Adapter.Sql;
using Apache.Calcite.Cosmos.Adapter.Tests.Coverage;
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
    /// every reader it builds over the corpora is one of them, each read as the loader reads it, and those they name
    /// without asking are named for a reason that holds.
    /// </summary>
    public sealed class LoaderReadingsTests
    {

        /// <summary>
        /// Every reader the loader builds over every input the rendering graph reads and over every call the completeness
        /// probe places, asked as the census asks it under the occurrence capture (<see cref="OperatorCompleteness.Run"/>),
        /// each conjunct's atoms as the facts graph's vocabulary reads them and each computed place as the rendering graph
        /// does, is one the audits name, and each read as the audits ask it. Explicit, and run at the gate's size
        /// (<c>COSMOS_PARTITION_GATE=1</c>), where the partition run plans its 1,000 predicates and the probe places every
        /// call it builds.
        /// </summary>
        [Fact(Explicit = true)]
        public void EveryReaderTheLoaderBuildsIsAudited() =>
            Audited(RenderingInputs.All(CosmosDifferentialTests.PartitionedPredicates), () => OperatorCompleteness.Run(Environment.GetEnvironmentVariable("COSMOS_PARTITION_GATE") == "1"));

        /// <summary>
        /// Every reader the loader builds over twenty statements spread across the inputs is one the audits name, each read
        /// as the audits ask it, per pull request.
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
        /// Every family the loader builds over the probe declaration, each reader beside how it is read, is one each audit
        /// asks: what a reading keeps, what its cells answer and where it raises; but those of a reader the audits ask nothing
        /// of and a computed place (<see cref="LoaderReadings.Unasked"/>), and those no statement carries, each of which the
        /// probe builds (<see cref="LoaderReadings.Unwritten"/>).
        /// </summary>
        [Fact]
        public void EveryFamilyTheLoaderBuildsIsAsked()
        {
            var families = LoaderReadings.Families(LoaderReadings.Predicates()).ToList();

            families.Should().Contain(LoaderReadings.Unwritten.Keys, "a family named as no statement's is one the probe declaration builds");
            Asks([.. families.Where(family => LoaderReadings.Unwritten.ContainsKey(family) == false)]);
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
        /// either truth and may raise over every class. The loader builds it of both, whatever the nullability, and reads the
        /// adapter's raw accessor (<see cref="CosmosOperators.RawAccessor"/>) alone as the raw value.
        /// </summary>
        [Fact]
        public void ATypedAnyReadingKeepsEveryValueAndMayRaiseOverEveryClass()
        {
            var any = PredicateAtom.TypedReader("ANY");
            KeepsEveryValueAndMayRaiseOverEveryClass(any);

            var probe = new LoaderReadings.Probe();
            probe.Loading.ReadValue(probe.Accessor(probe.Type(org.apache.calcite.sql.type.SqlTypeName.ANY)!, "$.a")).Should().BeOfType<SqlValue.Typed>().Which.Type.Should().Be("ANY");
            probe.Loading.ReadValue(probe.Accessor(probe.Sql(org.apache.calcite.sql.type.SqlTypeName.ANY), "$.a")).Should().BeOfType<SqlValue.Typed>().Which.Type.Should().Be("ANY");
            probe.Loading.ReadValue(probe.RawAccessor("$.a")).Should().BeOfType<SqlValue.Raw>();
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
        /// A cast is read through for the path it reads, and spelled through by no computed place: each the loader reads
        /// converts the text or the raw value, a raw value's to text and the text's and the raw value's to each other type, so
        /// a place spelling it as its path would name the value the service holds where Calcite reads the conversion, the
        /// substring of the raw value where Calcite takes its bytes'. A box, which the service holds none of, is spelled as
        /// what it holds.
        /// </summary>
        [Fact]
        public void ACastIsReadThroughForItsPathAndSpelledThroughByNoPlace()
        {
            var probe = new LoaderReadings.Probe();
            var text = probe.Accessor(probe.Type(org.apache.calcite.sql.type.SqlTypeName.VARCHAR)!, "$.a");
            var raw = probe.RawAccessor("$.a");
            var path = JsonDocumentPath.Root.Property("a");

            var variant = probe.Field(probe.Type(org.apache.calcite.sql.type.SqlTypeName.VARIANT)!, "$.a", typed: true);
            var types = Apache.Calcite.Cosmos.Adapter.Tests.Coverage.CosmosReadableTypes.All;
            var casts = types.Select(probe.Type).OfType<org.apache.calcite.rel.type.RelDataType>()
                .SelectMany(target => new[] { probe.Cast(target, text), probe.Cast(target, raw), probe.Cast(target, variant) }).OfType<org.apache.calcite.rex.RexNode>()
                .Select(probe.Loading.ReadValue).OfType<SqlValue.Cast>().ToList();
            casts.Select(cast => cast.Target).Distinct().Should().BeEquivalentTo(types.Where(type => type != org.apache.calcite.sql.type.SqlTypeName.CHAR && type != org.apache.calcite.sql.type.SqlTypeName.VARCHAR
                && type != org.apache.calcite.sql.type.SqlTypeName.VARIANT).Select(type => type.getName()).Append("VARCHAR"),
                "a cast to each type but text and a box converts the text and the raw value, and one to text the raw value");
            casts.Where(cast => cast.Target == "VARCHAR").Should().OnlyContain(cast => cast.Value is SqlValue.Raw);
            casts.Should().OnlyContain(cast => cast.PathRead == path && cast.PathSpelled == null);

            var integer = probe.Cast(probe.Type(org.apache.calcite.sql.type.SqlTypeName.INTEGER)!, text)!;
            var bytes = probe.Cast(probe.Type(org.apache.calcite.sql.type.SqlTypeName.VARBINARY)!, text)!;
            var one = probe.Rex.makeExactLiteral(java.math.BigDecimal.ONE);
            foreach (var place in new[]
            {
                probe.Infer(org.apache.calcite.sql.fun.SqlStdOperatorTable.UPPER, probe.Cast(probe.Type(org.apache.calcite.sql.type.SqlTypeName.VARCHAR)!, variant)!),
                probe.Infer(org.apache.calcite.sql.fun.SqlStdOperatorTable.PLUS, integer, integer),
                probe.Infer(org.apache.calcite.sql.fun.SqlStdOperatorTable.SUBSTRING, bytes, one, one),
            })
                probe.Loading.ReadValue(place!).Should().BeOfType<SqlValue.Call>().Which.Spelled.Should().BeNull(place!.ToString());

            var boxed = probe.Call(probe.Type(org.apache.calcite.sql.type.SqlTypeName.VARCHAR)!, org.apache.calcite.sql.fun.SqlStdOperatorTable.UPPER,
                probe.Cast(probe.Type(org.apache.calcite.sql.type.SqlTypeName.VARIANT)!, text)!);
            var plain = probe.Call(probe.Type(org.apache.calcite.sql.type.SqlTypeName.VARCHAR)!, org.apache.calcite.sql.fun.SqlStdOperatorTable.UPPER, text);
            probe.Loading.ReadValue(boxed).Should().BeOfType<SqlValue.Call>().Which.Spelled.Should().NotBeNull().And.Be(((SqlValue.Call)probe.Loading.ReadValue(plain)!).Spelled);

            LoaderReadings.Predicates().SelectMany(predicate => predicate.Computed).Where(call => call.Spelled is not null).SelectMany(call => call.Operands)
                .Should().NotContain(operand => operand.PathRead != null && operand.PathSpelled == null, "no place over the probe declaration is spelled through a cast");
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
        /// Every family among some is one each audit asks: <see cref="PredicateAtomCellTests"/>' of what a reading keeps and of
        /// its cells, and <see cref="PredicateAtomRaiseTests"/>'.
        /// </summary>
        static void Asks(IReadOnlyList<(string Reader, string Family)> families)
        {
            families.Should().NotBeEmpty();
            foreach (var (audit, atoms) in new[] { ("what a reading keeps", PredicateAtomCellTests.KeptAtoms()), ("a cell's answer", PredicateAtomCellTests.CellAtoms()), ("where a reading raises", PredicateAtomRaiseTests.Atoms()) })
                LoaderReadings.Unasked(families, atoms).Should().BeEmpty($"every family the loader builds is one the audit of {audit} asks");
        }

        /// <summary>
        /// Plans each statement, and asks each placed call where one is given, through a recorder, and asks that every reader
        /// the loader built over the conjuncts it read be one the audits name, and each family one they ask.
        /// </summary>
        static void Audited(IEnumerable<RenderingInputs.Statement> statements, Action? placed = null)
        {
            var recorder = new RenderingRecorder();
            using (recorder.Arm())
            {
                foreach (var statement in statements)
                    statement.Plan();
                placed?.Invoke();
            }

            var conjuncts = recorder.Read.SelectMany(s => s.Statement.Conjuncts).DistinctBy(c => c.Digest).ToList();
            var outside = LoaderReadings.Families(conjuncts).Where(f => LoaderReadings.Audited.Contains(f.Reader) == false).ToList();

            TestContext.Current.TestOutputHelper?.WriteLine($"{recorder.Read.Count:N0} statements read, {conjuncts.Count:N0} conjuncts; readers: "
                + string.Join(", ", LoaderReadings.ReadersOf(conjuncts).Order(StringComparer.Ordinal)));
            conjuncts.Should().NotBeEmpty();
            outside.Should().BeEmpty("every reader the loader builds is one the audits name");
            Asks(LoaderReadings.Families(conjuncts).ToList());
        }

    }

}
