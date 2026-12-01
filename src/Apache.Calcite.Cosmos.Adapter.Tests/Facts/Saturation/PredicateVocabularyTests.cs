using System;
using System.Collections.Generic;
using System.Linq;

using Apache.Calcite.Cosmos.Facts;
using Apache.Calcite.Cosmos.Facts.Rendering;
using Apache.Calcite.Cosmos.Facts.Saturation;

using Eggnog;

using FluentAssertions;

using Xunit;

using static Apache.Calcite.Cosmos.Adapter.Tests.Facts.OracleFixture;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Facts.Saturation
{

    /// <summary>
    /// The predicate vocabulary in a graph that holds nothing of the theory's, as the rendering graph will: it writes and
    /// analyses a conjunct with no rule of JSON beside it. Where an atom it reads is the one a raise question rests on, the
    /// facts graph's answer is asked beside it (<see cref="JsonRulesTests.NeverRaises"/>).
    /// </summary>
    public sealed class PredicateVocabularyTests
    {

        [Fact]
        public void AGraphOfTheVocabularyAloneReadsAConjunctIntoAtoms()
        {
            var graph = new EGraph();
            var paths = new PathVocabulary(graph);
            graph.Values.RegisterEnum<CosmosValueClass>();
            graph.Values.RegisterEnum<CosmosServiceTest>();
            graph.Values.RegisterEnum<Truths>();
            graph.Values.Register<ReadingTable>("reading table");
            graph.Values.Register<LikeUnit>("like unit");
            var readings = new ReadingVocabulary(graph, graph.DefineFunction<string, ValueSet<string>>("testkinds", ValueLattice.Union<string>(), options: new TableOptions { Role = TableRole.Analysis }),
                graph.DefineRelation<string, string>("testreads", new TableOptions { Role = TableRole.Analysis }));
            var ir = new PredicateVocabulary(graph, paths, readings, parameterAtoms: true);
            var junctions = new List<(bool Truth, int Arms)>();
            var writer = new PredicateWriter(ir, path => JsonFactEncoding.Path(path).ToTerm(paths), (_, truth, arms) =>
            {
                junctions.Add((truth, arms.Count));
                return Array.Empty<Fact>();
            });

            var facts = new List<Fact>();
            var scope = graph.Root;
            scope.Make(writer.Term(And(Ne(Text(P("label")), "bikes"), Or(IsNull(Raw(P("a"))), In(Text(P("b")), "x", "y")), Eq(Typed(P("n"), "BIGINT"), 3L)), facts));
            scope.Assume(facts.ToArray());

            scope.Run(Schedule.Saturate(ir.Analyse), cancellationToken: TestContext.Current.CancellationToken).StopReason.Should().Be(RunStopReason.Completed);
            ir.Analyse.Rules.Should().HaveCount(43, "nine of them a JSON_QUERY's, the one-place tests' and the affix's, thirteen G8's, a column's, a call's test, a cast number's, SQL's null's and the boxes', ten h15b's, an element's and a form's, each accessor's reading of an element as a path's or as the element reading, and an accessor's and a form's reading of the element a traversal yields as its row says, which this conjunct holds none of");
            scope.CountRows(ir.Atom).Should().Be(4);
            scope.CountRows(ir.Point).Should().Be(4, "'bikes', 'x', 'y' and 3, beside their atoms");
            junctions.Should().Equal(new[] { (true, 2), (false, 2), (false, 3) }, "the disjunction is written as an arm, before the conjunction it nests in");
        }

        /// <summary>
        /// A cast is a reading where a <c>Calcite</c> row measured it, keyed by the reading it converts, its column apart
        /// (<c>measuredcast</c>, h15b): the text's parse as an integer and a raw value's cast to text in a column are atoms; a
        /// raw value's numeric cast is none, in a column or not, since over an <c>ANY</c> Calcite wraps a long beyond an int
        /// (<c>CalciteVariantMeasurementTests.ACastOfARawNumberIsEachColumnsOwn</c>: 4294967297 is 1), which no window of the
        /// stored number holds.
        /// </summary>
        [Fact]
        public void ACastIsAReadingWhereARowMeasuredIt()
        {
            AtomsOf(Eq(Cast("INTEGER", Text(P("a"))), 1L)).Should().Be(1);
            AtomsOf(Eq(Cast("VARCHAR", new SqlValue.Raw(P("a")) { Column = "ANY" }), "x")).Should().Be(1);
            AtomsOf(Eq(Cast("BOOLEAN", Text(P("a"))), true)).Should().Be(1);
            AtomsOf(Eq(Cast("INTEGER", Raw(P("a"))), 1L)).Should().Be(0, "no row measured a raw value's numeric cast");
            AtomsOf(Eq(Cast("INTEGER", new SqlValue.Raw(P("a")) { Column = "ANY" }), 1L)).Should().Be(0, "over an ANY 4294967297 is 1");
            AtomsOf(Eq(Cast("SMALLINT", Text(P("a"))), 1L)).Should().Be(0, "no row measured the text's parse as a SMALLINT");
        }

        /// <summary>
        /// A reading written apart reads what its reading reads, and a test of it as its form's row says the body reads it
        /// (h15b): a field read as text or as a scalar type, an item chain and a cast to <c>ANY</c> raise, the accessor
        /// re-typed <c>ANY</c> reads the raw value. A raw value of a path holding an element reads the raw value, a test of it
        /// read as its body reads it, as of a path holding it (<c>asofapath</c>), and its text likewise; one in a column, a field
        /// of one and one written apart read the element reading, which no row measured.
        /// </summary>
        [Fact]
        public void AReadingWrittenApartIsItsReadingButToItsTest()
        {
            var field = new SqlValue.Text(P("a")) { Form = PredicateAtom.FieldForm };
            AtomsIn(Eq(field, "x")).Should().Equal(AtomsIn(Eq(Text(P("a")), "x")));
            foreach (var apart in new SqlValue[] { field, new SqlValue.Typed(P("a"), "BIGINT") { Form = PredicateAtom.FieldForm }, new SqlValue.Raw(P("a")) { Form = PredicateAtom.ItemForm },
                new SqlValue.Raw(P("a")) { Form = PredicateAtom.AnyCastForm } })
            {
                AtomsIn(new SqlPredicate.TypeTest("IS_STRING", apart)).Should().ContainSingle().Which.Body.Should().Be(PredicateAtom.RaisesReader, apart.ToString());
                AtomsIn(new SqlPredicate.IsDefined(apart)).Should().ContainSingle().Which.Body.Should().Be(PredicateAtom.RaisesReader, apart.ToString());
            }
            AtomsIn(new SqlPredicate.TypeTest("IS_STRING", Raw(P("a")))).Should().ContainSingle().Which.Body.Should().Be(PredicateAtom.RawReader, "the accessor re-typed ANY is taken apart");

            var element = P("tags").Element(0);
            foreach (var read in new SqlValue[] { new SqlValue.Raw(element) { Form = PredicateAtom.ItemForm }, new SqlValue.Raw(element.Property("n")) { Column = "VARIANT" },
                new SqlValue.Text(element) { Form = PredicateAtom.FieldForm }, new SqlValue.Raw(element) { Form = PredicateAtom.AnyCastForm } })
                AtomsIn(Eq(read, "x")).Should().ContainSingle().Which.Reader.Should().Be(PredicateAtom.ElementReader, read.ToString());
            AtomsIn(Eq(Text(element), "x")).Should().ContainSingle().Which.Reader.Should().Be(PredicateAtom.TextReader, "the text of an element is as of a path holding it");
            AtomsIn(Eq(Raw(element), "x")).Should().ContainSingle().Which.Reader.Should().Be(PredicateAtom.RawReader, "an element's raw value is as of a path holding it");
            AtomsIn(new SqlPredicate.TypeTest("IS_STRING", Raw(element))).Should().ContainSingle().Which.Should().Match<PredicateAtom>(a => a.Reader == PredicateAtom.RawReader && a.Body == PredicateAtom.RawReader,
                "a test's body over an element's raw value reads it as of a path holding it");
            AtomsIn(Eq(Raw(element.Property("n")), "x")).Should().ContainSingle().Which.Reader.Should().Be(PredicateAtom.RawReader, "a property of an element is a path holding one");
        }

        /// <summary>
        /// Every accessor of a path holding an element reads as a path's where the readings an index reads as of a path name
        /// it (<c>asofapath</c>), and as the element reading where they do not, a test of it read as its body reads it: the
        /// cell decides, never the accessor's kind. A path holding no element reads its own reading whatever the cell names.
        /// </summary>
        [Fact]
        public void AnElementsAccessorIsAPathsWhereAnIndexReadsItSo()
        {
            var (element, path) = (P("tags").Element(0), P("a"));
            var rows = Adapter.Sql.CosmosAxiomRows.ReadCalcite(Adapter.Sql.CosmosAxioms.All);
            var accessors = new (Func<JsonDocumentPath, SqlValue> Of, string Reader)[]
            {
                (Text, PredicateAtom.TextReader), (Raw, PredicateAtom.RawReader), (p => Typed(p, "INTEGER"), PredicateAtom.TypedReader("INTEGER")),
                (p => Typed(p, "VARIANT"), PredicateAtom.TypedReader("VARIANT")), (p => new SqlValue.Query(p), PredicateAtom.QueryReader),
            };

            foreach (var (of, reader) in accessors)
            {
                AtomsIn(new SqlPredicate.IsNull(of(element))).Should().ContainSingle().Which.Reader.Should().Be(reader, "the registry's cell names it");
                AtomsIn(new SqlPredicate.IsNull(of(element)), rows with { AsOfAPath = [] }).Should().ContainSingle().Which.Reader.Should().Be(PredicateAtom.ElementReader, $"{reader} named by no cell");
                AtomsIn(new SqlPredicate.IsNull(of(path)), rows with { AsOfAPath = [] }).Should().ContainSingle().Which.Reader.Should().Be(reader, "a path holding no element");
                AtomsIn(new SqlPredicate.TypeTest("IS_STRING", of(element)), rows with { AsOfAPath = [] }).Should().ContainSingle().Which.Should().Match<PredicateAtom>(
                    a => a.Reader == PredicateAtom.ElementReader && a.Body == PredicateAtom.RawReader, $"a test of {reader} named by no cell is asked over the element reading");
            }

            // A column's reading of an element, which the registry's cell does not name, and named.
            var column = new SqlValue.Raw(element.Property("n")) { Column = "VARIANT" };
            AtomsIn(new SqlPredicate.IsNull(column)).Should().ContainSingle().Which.Reader.Should().Be(PredicateAtom.ElementReader);
            AtomsIn(new SqlPredicate.IsNull(column), rows with { AsOfAPath = [.. rows.AsOfAPath, PredicateAtom.RawIn("VARIANT")] }).Should().ContainSingle()
                .Which.Reader.Should().Be(PredicateAtom.RawIn("VARIANT"), "a column the cell names is read through it");
        }

        /// <summary>
        /// The element a traversal yields is read as the row of its element type in its traversal's form says the traversal's
        /// elements read (<c>yieldreads</c>, <c>Calcite.AVarcharArrayYieldsItsStringsAndNullsAsTheText</c>): a <c>VARCHAR
        /// ARRAY</c>'s as the text, by its accessor and by the field the loader writes for a column bound to it, so a
        /// comparison, a <c>LIKE</c> and a null test of it are atoms of the text, which the facts graph finds raise on nothing
        /// with nothing declared. A raw value, an item over one and a <c>RETURNING</c> of it, which the row does not name, read
        /// nothing, and neither does any reading of an element of a type or a form no row names (<c>INTEGER ARRAY</c>, a
        /// <c>VARCHAR</c> one written <c>WITH ORDINALITY</c>, a <c>VARCHAR MULTISET</c>): no atom, and a comparison that may
        /// raise.
        /// </summary>
        [Fact]
        public void AnElementATraversalYieldsReadsAsItsTraversalsElementsRead()
        {
            var element = P("tags").Yielded("VARCHAR", "ARRAY", 0);
            var field = new SqlValue.Text(element) { Form = PredicateAtom.FieldForm };
            foreach (var read in new[] { Text(element), field })
            {
                var conjuncts = new SqlPredicate[]
                {
                    Eq(read, "1"), Ne(read, "1"), Cmp(read, "<", Lit("b")), In(read, "1", "2"), IsNull(read), IsNotNull(read),
                    new SqlPredicate.Affix(PredicateAtom.LikeTest, read, "a%"),
                };
                foreach (var conjunct in conjuncts)
                {
                    AtomsIn(conjunct).Should().ContainSingle().Which.Reader.Should().Be(PredicateAtom.TextReader, conjunct.ToString());
                    JsonRulesTests.NeverRaises(conjunct).Should().BeTrue("{0} raises nowhere with nothing declared", conjunct);
                }
            }
            AtomsIn(new SqlPredicate.TypeTest("IS_STRING", field)).Should().ContainSingle().Which.Should().Match<PredicateAtom>(a => a.Reader == PredicateAtom.TextReader && a.Body == PredicateAtom.RaisesReader,
                "a test of a field is asked over the field's reading, read as its form's row says the body reads it");

            var ordinal = P("tags").Yielded("VARCHAR", "ARRAY WITH ORDINALITY", 0);
            var multiset = P("tags").Yielded("VARCHAR", "MULTISET", 0);
            foreach (var unread in new SqlValue[]
            {
                Raw(element), new SqlValue.Raw(element) { Form = PredicateAtom.ItemForm }, Typed(element, "INTEGER"), Text(P("tags").Yielded("INTEGER", "ARRAY", 0)),
                Text(ordinal), new SqlValue.Text(ordinal) { Form = PredicateAtom.FieldForm }, Text(multiset), new SqlValue.Text(multiset) { Form = PredicateAtom.FieldForm },
            })
            {
                AtomsIn(Eq(unread, "1")).Should().BeEmpty(unread.ToString());
                AtomsIn(IsNull(unread)).Should().BeEmpty(unread.ToString());
                JsonRulesTests.NeverRaises(Eq(unread, "1")).Should().BeFalse("no atom reads {0}", unread);
            }
        }

        /// <summary>
        /// A comparison with a parameter, which the loader writes on the right, is an atom of what it reads in the facts
        /// graph's vocabulary alone, by every operator: the rendering graph's reads none, and every other atom alike.
        /// </summary>
        [Fact]
        public void AComparisonWithAParameterIsAnAtomOfTheFactsGraphsVocabularyAlone()
        {
            foreach (var op in new[] { "=", "<>", "<", "<=", ">", ">=" })
                foreach (var (value, type) in new[] { (Text(P("label")), "VARCHAR"), (Typed(P("n"), "BIGINT"), "BIGINT"), (Raw(P("a")), "VARCHAR") })
                {
                    var compared = Cmp(value, op, Param(0, type));
                    AtomsIn(compared).Should().ContainSingle(compared.ToString()).Which.Parameter.Should().BeTrue();
                    AtomsIn(compared, parameterAtoms: false).Should().BeEmpty(compared.ToString());
                }

            var beside = And(Ne(Text(P("label")), "bikes"), Cmp(Typed(P("n"), "BIGINT"), "<", Param(1, "BIGINT")), IsNull(Raw(P("a"))));
            AtomsIn(beside).Should().HaveCount(3);
            AtomsIn(beside, parameterAtoms: false).Should().BeEquivalentTo(AtomsIn(beside).Where(a => a.Parameter == false));
        }

        /// <summary>
        /// A field read back as the JSON the service sent, the document column among them, is an atom of nothing in either
        /// graph's vocabulary, by every test asked of it: no row says what its text answers, so the facts graph learns
        /// nothing of the value stored at its path, and the rendering graph proves no form of it. What stands beside it is
        /// read as it is alone.
        /// </summary>
        [Fact]
        public void AFieldReadBackAsJsonIsAnAtomOfNothing()
        {
            foreach (var json in new SqlValue[] { new SqlValue.Json(JsonDocumentPath.Root), new SqlValue.Json(P("loc")) })
            {
                var tests = new[] { "=", "<>", "<", "<=", ">", ">=" }.SelectMany(op => new[] { Cmp(json, op, Param(0)), Cmp(json, op, Lit("x")), Cmp(json, op, Text(P("s"))) })
                    .Concat([In(json, "x", "y"), IsNull(json), new SqlPredicate.Affix(PredicateAtom.LikeTest, json, "{%"), new SqlPredicate.TypeTest("IS_OBJECT", json), new SqlPredicate.IsDefined(json)]);
                foreach (var test in tests)
                {
                    AtomsIn(test).Should().BeEmpty(test.ToString());
                    AtomsIn(test, parameterAtoms: false).Should().BeEmpty(test.ToString());
                    JsonRulesTests.NeverRaises(test).Should().BeFalse("no atom reads {0}", test);
                }

                var beside = And(Cmp(json, ">", Param(0)), Eq(Text(P("s")), "a"));
                AtomsIn(beside).Should().Equal(AtomsIn(Eq(Text(P("s")), "a")));
            }
        }

        /// <summary>The atoms the vocabulary reads a conjunct into, beside the registry's rows of readings.</summary>
        static long AtomsOf(SqlPredicate conjunct) => AtomsIn(conjunct).Count;

        /// <summary>
        /// The atoms themselves, beside the registry's rows of readings or the rows given, as the facts graph's vocabulary
        /// reads them, or the rendering graph's, which gives a comparison with a parameter no atom.
        /// </summary>
        internal static IReadOnlyList<PredicateAtom> AtomsIn(SqlPredicate conjunct, CalciteRows? rows = null, bool parameterAtoms = true)
        {
            var graph = new EGraph();
            var paths = new PathVocabulary(graph);
            graph.Values.RegisterEnum<CosmosValueClass>();
            graph.Values.RegisterEnum<CosmosServiceTest>();
            graph.Values.RegisterEnum<Truths>();
            graph.Values.Register<ReadingTable>("reading table");
            graph.Values.Register<LikeUnit>("like unit");
            var readings = new ReadingVocabulary(graph, graph.DefineFunction<string, ValueSet<string>>("testkinds", ValueLattice.Union<string>(), options: new TableOptions { Role = TableRole.Analysis }),
                graph.DefineRelation<string, string>("testreads", new TableOptions { Role = TableRole.Analysis }));
            var ir = new PredicateVocabulary(graph, paths, readings, parameterAtoms);
            var reads = graph.DefineRuleset("reads");
            readings.Define(reads);
            var writer = new PredicateWriter(ir, path => JsonFactEncoding.Path(path).ToTerm(paths), (_, _, _) => Array.Empty<Fact>());

            var facts = new List<Fact>();
            var scope = graph.Root;
            scope.Assume([.. readings.Facts(rows ?? Adapter.Sql.CosmosAxiomRows.ReadCalcite(Adapter.Sql.CosmosAxioms.All), KleeneTables.Reads, KleeneTables.Compares)]);
            scope.Run(Schedule.Saturate(reads), cancellationToken: TestContext.Current.CancellationToken).StopReason.Should().Be(RunStopReason.Completed);
            scope.Make(writer.Term(conjunct, facts));
            scope.Assume(facts.ToArray());
            scope.Run(Schedule.Saturate(ir.Analyse), cancellationToken: TestContext.Current.CancellationToken).StopReason.Should().Be(RunStopReason.Completed);
            return [.. scope.Rows(ir.Atom).Select(r => (PredicateAtom)r.Keys[2])];
        }

        [Fact]
        public void AHiddenDiscriminatorIsNoPath() =>
            FluentActions.Invoking(() => JsonPathSpec.HiddenNamed("kind").ToTerm(new PathVocabulary(new EGraph()))).Should().Throw<InvalidOperationException>();

    }

}
