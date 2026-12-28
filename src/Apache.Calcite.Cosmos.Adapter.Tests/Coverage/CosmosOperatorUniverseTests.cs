using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Sql;
using Apache.Calcite.Cosmos.Adapter.Tests.Measurements;
using Apache.Calcite.Cosmos.Facts.Saturation;
using Apache.Calcite.Geography.Runtime;

using FluentAssertions;

using org.apache.calcite.jdbc;
using org.apache.calcite.prepare;
using org.apache.calcite.rel;
using org.apache.calcite.rel.core;
using org.apache.calcite.rex;
using org.apache.calcite.schema.impl;
using org.apache.calcite.sql;
using org.apache.calcite.sql.fun;
using org.apache.calcite.sql.validate;

using Xunit;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Coverage
{

    /// <summary>
    /// The operators Calcite can hand the adapter, each known by one key, and both sides' functions crossed: every operator
    /// with a body has a crossing row, every published Cosmos function is a candidate or says why none stands for it, and
    /// no key a rule finds a candidate for is listed as having none (<c>DESIGN.md</c>, <i>An operator is known by what it
    /// is, and what Cosmos offers for it</i>).
    /// </summary>
    public class CosmosOperatorUniverseTests
    {

        /// <summary>What each source holds, counted under the first source an operator came from, as <c>operator-universe.tsv</c> records it.</summary>
        static readonly Dictionary<string, int> HeldBySource = new(StringComparer.Ordinal)
        {
            [CosmosOperatorUniverse.Standard] = 332,
            [CosmosOperatorUniverse.Library] = 458,
            [CosmosOperatorUniverse.Cosmos] = 21,
            [CosmosOperatorUniverse.Geography] = 144,
            [CosmosOperatorUniverse.Internal] = 24,
            [CosmosOperatorUniverse.FullText] = 9,
        };

        /// <summary>
        /// The universe is what the running Calcite holds, operator by operator: the keys and their sources equal
        /// <c>operator-universe.tsv</c>, and so do the counts by source. A snapshot that adds or removes an operator fails
        /// here first, listing it.
        /// </summary>
        [Fact]
        public void TheUniverseHoldsWhatTheRunningCalciteHolds()
        {
            var running = Listing();
            var recorded = Recorded();

            running.Except(recorded).Select(line => "added: " + line)
                .Concat(recorded.Except(running).Select(line => "removed: " + line))
                .Should().BeEmpty("the universe is read from the running Calcite, and operator-universe.tsv records it");

            CosmosOperatorUniverse.All.GroupBy(op => CosmosOperatorUniverse.SourcesOf(op)[0])
                .ToDictionary(g => g.Key, g => g.Count())
                .Should().Equal(HeldBySource);
            CosmosOperatorUniverse.All.Should().HaveCount(988);
        }

        /// <summary>
        /// Writes the universe as it stands to the file <c>COSMOS_OPERATOR_UNIVERSE</c> names, or
        /// <c>TestResults/coverage/operator-universe.tsv</c>, for <c>Tests/Coverage/operator-universe.tsv</c>.
        /// </summary>
        [Fact(Explicit = true)]
        public void WriteOperatorUniverse()
        {
            var path = Path.GetFullPath(Environment.GetEnvironmentVariable("COSMOS_OPERATOR_UNIVERSE") ?? Path.Combine("TestResults", "coverage", "operator-universe.tsv"));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, string.Concat(new[] { Header }.Concat(Listing()).Select(line => line + "\n")), new UTF8Encoding(false));
        }

        /// <summary>
        /// Every operator has a key and no two operators share one; a wrapping Calcite makes anew of a function the universe
        /// holds keys as the universe's.
        /// </summary>
        [Fact]
        public void EveryOperatorHasOneKey()
        {
            var keys = CosmosOperatorUniverse.All.Select(CosmosOperatorKey.Of).ToList();

            keys.Should().OnlyHaveUniqueItems();
            keys.Should().NotContain(key => CosmosOperatorKey.IsHost(key) || key.Length == 0);
            CosmosOperatorUniverse.All.Should().OnlyContain(op => ReferenceEquals(CosmosOperatorKey.OperatorOf(CosmosOperatorKey.Of(op)), op));
            CosmosOperatorKey.Keys.Should().Equal(keys);

            // A name more than one operator carries is keyed by its declaring field for every one of them.
            CosmosOperatorKey.Of(SqlStdOperatorTable.PLUS).Should().Be("+#PLUS");
            CosmosOperatorKey.Of(SqlStdOperatorTable.CHECKED_PLUS).Should().Be("+#CHECKED_PLUS");
            CosmosOperatorKey.Of(SqlStdOperatorTable.DATETIME_PLUS).Should().Be("+#DATETIME_PLUS");
            CosmosOperatorKey.Of(SqlLibraryOperators.POWER_PG).Should().Be("POWER#POWER_PG");
            CosmosOperatorKey.Of(SqlLibraryOperators.ILIKE).Should().NotBe(CosmosOperatorKey.Of(SqlStdOperatorTable.LIKE));
        }

        /// <summary>
        /// Calcite's own wrapping of a function an operator of the universe wraps is that operator, whoever declared the
        /// function: each of the geography table's functions a host declares on its schema, overloads included, keys as the
        /// table's operator, through a catalog reader and through a connection's conversion of a statement; and every
        /// function the universe's operators wrap, the spatial library's among them, wrapped anew, is the operator it was.
        /// </summary>
        [Fact]
        public void ACalciteWrappingOfAHeldFunctionIsItsOperator()
        {
            var wrapped = CosmosOperatorUniverse.All.Select(op => (Operator: op, Function: FunctionOf(op))).Where(p => p.Function is not null).ToList();
            wrapped.Should().NotBeEmpty();
            foreach (var (op, function) in wrapped)
                CosmosOperatorUniverse.HeldAs(Wrap(op.getName(), (org.apache.calcite.schema.Function)function!)).Should().BeSameAs(op, "a wrapping of {0}'s function is {0}", CosmosOperatorKey.Of(op));

            var table = CosmosOperatorUniverse.All.Where(op => CosmosOperatorUniverse.SourcesOf(op)[0] == CosmosOperatorUniverse.Geography).ToDictionary(op => FunctionOf(op)!, op => op, ReferenceEqualityComparer.Instance);
            var root = CalciteSchema.createRootSchema(false, false);
            Apache.Calcite.Geography.Schema.GeographySchema.AddTo(root.plus());
            var reader = new CalciteCatalogReader(root, java.util.Collections.emptyList(), new JavaTypeFactoryImpl(), new org.apache.calcite.config.CalciteConnectionConfigImpl(new java.util.Properties()));
            var declared = reader.getOperatorList().toArray().OfType<SqlUserDefinedFunction>().ToList();
            declared.Should().HaveCount(HeldBySource[CosmosOperatorUniverse.Geography]);
            foreach (var wrapping in declared)
            {
                CosmosOperatorUniverse.Holds(wrapping).Should().BeTrue("{0} is the geography table's", wrapping.getName());
                CosmosOperatorKey.Of(wrapping).Should().Be(CosmosOperatorKey.Of(table[wrapping.getFunction()]));
            }

            declared.Where(w => w.getName() == "CLR_ST_GEOG_ADDPOINT").Select(CosmosOperatorKey.Of)
                .Should().BeEquivalentTo("CLR_ST_GEOG_ADDPOINT#ClrStGeogAddPoint", "CLR_ST_GEOG_ADDPOINT#ClrStGeogAddPointAtIndex");

            var converted = Converted(root => Apache.Calcite.Geography.Schema.GeographySchema.AddTo(root),
                "SELECT CLR_ST_GEOG_DISTANCE(CLR_ST_GEOG_GEOMFROMTEXT('POINT(1 2)'), CLR_ST_GEOG_GEOMFROMTEXT('POINT(3 4)')) FROM (VALUES (1)) AS t(x)");
            converted.Select(call => call.getOperator()).Should().OnlyContain(op => op is SqlUserDefinedFunction && CosmosOperatorUniverse.Holds(op));
            converted.Select(call => CosmosOperatorKey.Of(call.getOperator()))
                .Should().Equal("CLR_ST_GEOG_DISTANCE", "CLR_ST_GEOG_GEOMFROMTEXT#ClrStGeogGeomFromText", "CLR_ST_GEOG_GEOMFROMTEXT#ClrStGeogGeomFromText");
        }

        /// <summary>
        /// The adapter's raw accessor, which no table holds, is held as the operator Calcite's equality takes it for,
        /// <c>JSON_VALUE</c>, and keys and prints as that one; the universe does not list it, and its identity alone tells
        /// it apart (<see cref="CosmosRexShapes.IsRawAccessor"/>).
        /// </summary>
        [Fact]
        public void TheRawAccessorIsHeldAsTheJsonValueCalciteTakesItFor()
        {
            CosmosOperators.RawAccessor.equals(SqlStdOperatorTable.JSON_VALUE).Should().BeTrue("Calcite takes the two for one operator");
            CosmosOperatorUniverse.HeldAs(CosmosOperators.RawAccessor).Should().BeSameAs(SqlStdOperatorTable.JSON_VALUE);
            CosmosOperatorKey.Of(CosmosOperators.RawAccessor).Should().Be(CosmosOperatorKey.Of(SqlStdOperatorTable.JSON_VALUE));
            CosmosOperatorUniverse.All.Should().NotContain(op => ReferenceEquals(op, CosmosOperators.RawAccessor));
        }

        /// <summary>
        /// A full-text call is the package's own operator whichever route reaches it: the universe holds the operators of
        /// the package's table, with their own operand ranges, and Calcite's wrapping of each function the package declares
        /// on a schema, one an arity of a name, is its name's operator; a call through a chained table and the same call
        /// through a connection whose schema declares the functions carry one key.
        /// </summary>
        [Fact]
        public void AFullTextCallIsThePackagesOperatorWhicheverRouteReachesIt()
        {
            var table = Apache.Calcite.FullText.Sql.FullTextOperatorTable.Instance().getOperatorList().toArray().Cast<SqlOperator>().ToList();
            var fullText = CosmosOperatorUniverse.All.Where(op => CosmosOperatorUniverse.SourcesOf(op)[0] == CosmosOperatorUniverse.FullText).ToList();
            fullText.Should().HaveCount(HeldBySource[CosmosOperatorUniverse.FullText]).And.OnlyContain(op => table.Any(t => ReferenceEquals(t, op)));
            fullText.Select(CosmosOperatorKey.Of).Should().Equal(fullText.Select(op => op.getName()));
            Apache.Calcite.FullText.Sql.FullTextOperatorTable.ClrFtContainsAll.getOperandCountRange().getMax().Should().Be(-1, "the package's operator takes any number of keywords");

            var functions = Apache.Calcite.FullText.Schema.FullTextSchema.Functions().entries().toArray().Cast<java.util.Map.Entry>()
                .Select(entry => ((string)entry.getKey(), (org.apache.calcite.schema.Function)entry.getValue()))
                .ToList();
            functions.Should().HaveCountGreaterThan(fullText.Count);
            foreach (var (name, function) in functions)
            {
                var anew = Wrap(name, function);
                var held = fullText.Single(op => op.getName() == name);
                anew.Should().NotBeSameAs(held);
                CosmosOperatorUniverse.HeldAs(anew).Should().BeSameAs(held, "every function of {0} is its one operator", name);
                CosmosOperatorKey.Of(anew).Should().Be(name);
            }

            const string Sql = "SELECT x FROM (VALUES ('a b')) AS t(x) WHERE CLR_FT_CONTAINS_ALL(x, 'a', 'b', 'c')";
            var chained = Validated(Apache.Calcite.FullText.Sql.FullTextOperatorTable.Instance(), Sql).Single(call => call.getOperator().getName() == "CLR_FT_CONTAINS_ALL");
            var declared = Converted(root => Apache.Calcite.FullText.Schema.FullTextSchema.AddTo(root), Sql).Single(call => call.getOperator().getName() == "CLR_FT_CONTAINS_ALL");
            chained.getOperator().Should().BeSameAs(Apache.Calcite.FullText.Sql.FullTextOperatorTable.ClrFtContainsAll);
            declared.getOperator().Should().BeAssignableTo<SqlUserDefinedFunction>();
            CosmosOperatorKey.Of(chained.getOperator()).Should().Be("CLR_FT_CONTAINS_ALL").And.Be(CosmosOperatorKey.Of(declared.getOperator()));
        }

        /// <summary>
        /// A schema function of the host's own named <c>REVERSE</c> is keyed apart from the built-in, the universe does not
        /// hold it, no crossing row names its key, and the key is computed from the operator each time, held nowhere. The
        /// spellings are named by key, so the translator refuses it, and a connection computes one that upper-cases with the
        /// host's body, in a filter and in a projection, sending the service neither.
        /// </summary>
        [Fact]
        public void AHostFunctionNamedLikeABuiltInIsNeverSent()
        {
            var method = java.lang.Class.forName("org.apache.calcite.runtime.SqlFunctions").getMethod("reverse", java.lang.Class.forName("java.lang.String"));
            var host = Wrap("REVERSE", ScalarFunctionImpl.create(method));
            var key = CosmosOperatorKey.Of(host);

            CosmosOperatorUniverse.Holds(host).Should().BeFalse();
            key.Should().StartWith(CosmosOperatorKey.HostPrefix + "REVERSE|");
            key.Should().Contain("org.apache.calcite.runtime.SqlFunctions.reverse(java.lang.String)");
            CosmosOperatorKey.IsHost(key).Should().BeTrue();
            CosmosOperatorKey.NameOf(key).Should().Be("REVERSE");
            CosmosOperatorKey.OperatorOf(key).Should().BeNull();
            CosmosOperatorKey.Keys.Should().NotContain(key);
            CosmosOperatorUniverse.All.Where(op => op.getName() == "REVERSE").Select(CosmosOperatorKey.Of).Should().NotBeEmpty().And.NotContain(key);

            CosmosFunctionCrossing.CandidatesOf(key).Should().BeEmpty();
            CosmosFunctionCrossing.Rows.Should().NotContain(row => CosmosOperatorKey.IsHost(row.Key));
            CosmosOperatorKey.Of(Wrap("REVERSE", ScalarFunctionImpl.create(method))).Should().Be(key);

            var probe = new OperatorProbe();
            var call = probe.Rex.makeCall(probe.TypeOf(0), host, java.util.Arrays.asList(probe.Ref(0)));
            var (written, _, error) = OperatorCrossingWriter.Ask(probe, translator => translator.TranslateValue(call));
            written.Should().BeNull("the translator writes no function its key does not name");
            error.Should().Be("Unsupported function 'REVERSE'.");
            var builtIn = probe.Rex.makeCall(probe.TypeOf(0), SqlLibraryOperators.REVERSE, java.util.Arrays.asList(probe.Ref(0)));
            OperatorCrossingWriter.Ask(probe, translator => translator.TranslateValue(builtIn)).Text.Should().Be("REVERSE(c.t0)", "the built-in is the service's");

            var upper = ScalarFunctionImpl.create(java.lang.Class.forName("org.apache.calcite.runtime.SqlFunctions").getMethod("upper", java.lang.Class.forName("java.lang.String")));
            Sent("REVERSE", upper, """SELECT c."id" FROM "items" AS c WHERE REVERSE(c."id") = 'ABC'""")
                .Should().Be("""SELECT VALUE { "id": c.id } FROM items c""", "a filter computes the host's function in process");
            Sent("REVERSE", upper, """SELECT REVERSE(c."id") AS r FROM "items" AS c""")
                .Should().Be("""SELECT VALUE { "$f0": c.id } FROM items c""", "a projection computes the host's function in process");
        }

        /// <summary>
        /// A host's function named like a call the adapter reads for its shape is the host's too: one named
        /// <c>JSON_VALUE</c> or <c>JSON_QUERY</c> addresses no path, one named like the geography package's GeoJSON
        /// conversions is neither written nor elided, one named <c>StringToArray</c> or <c>IS_DEFINED</c> is none of the
        /// adapter's own, and one named <c>UPPER</c> folds nothing. A connection computes each with the host's body, in a
        /// filter and in a column, from what it reads whole.
        /// </summary>
        [Fact]
        public void AHostFunctionNamedLikeAReaderIsTheHosts()
        {
            var functions = java.lang.Class.forName("org.apache.calcite.runtime.SqlFunctions");
            var text = java.lang.Class.forName("java.lang.String");
            var upper = ScalarFunctionImpl.create(functions.getMethod("upper", text));
            var concat = ScalarFunctionImpl.create(functions.getMethod("concat", text, text));

            foreach (var name in new[] { "JSON_VALUE", "JSON_QUERY" })
            {
                Sent(name, concat, $"""SELECT c."id" FROM "items" AS c WHERE "{name}"(c."DOC", '$.x') = 'ABC'""")
                    .Should().Be("SELECT VALUE { \"DOC\": c, \"id\": c.id } FROM items c", "a host's {0} reads no path", name);
                Sent(name, concat, $"""SELECT "{name}"(c."DOC", '$.x') AS v FROM "items" AS c""")
                    .Should().Be("SELECT VALUE { \"DOC\": c, \"id\": c.id, \"_ts\": c._ts, \"_etag\": c._etag, \"$.category\": c.category } FROM items c", "a host's {0} reads no path", name);
            }

            foreach (var name in new[] { "CLR_ST_GEOG_GEOMFROMGEOJSON", "CLR_ST_GEOG_ASGEOJSON", "StringToArray", "IS_DEFINED", "UPPER" })
            {
                Sent(name, upper, $"""SELECT c."id" FROM "items" AS c WHERE "{name}"(JSON_QUERY(c."DOC", '$.x')) = 'ABC'""")
                    .Should().Be("SELECT VALUE { \"DOC\": c, \"id\": c.id } FROM items c", "a host's {0} is computed in process", name);
                Sent(name, upper, $"""SELECT "{name}"(JSON_QUERY(c."DOC", '$.x')) AS v FROM "items" AS c""")
                    .Should().Be("SELECT VALUE { \"$f0\": (IS_OBJECT(c.x) OR IS_ARRAY(c.x) ? c.x : null) } FROM items c", "a host's {0} is computed in process", name);
            }
        }

        /// <summary>
        /// Every function the rows, the spellings, the character rows, the strict rows and the bodiless rows name is an
        /// operator's key, or a reading the loader spells of one, a <c>TRIM</c> by its flag: none is a name operators of
        /// other meanings share. Each key the rows write as a constant is the key of the operator they were measured of.
        /// </summary>
        [Fact]
        public void EveryFunctionTheRowsAndTheSpellingsNameIsAKey()
        {
            StringCalls.ConcatFunction.Should().Be(CosmosOperatorKey.Of(SqlLibraryOperators.CONCAT_FUNCTION));
            StringCalls.ConcatFunctionWithNull.Should().Be(CosmosOperatorKey.Of(SqlLibraryOperators.CONCAT_FUNCTION_WITH_NULL));
            StringCalls.Concat2.Should().Be(CosmosOperatorKey.Of(SqlLibraryOperators.CONCAT2));
            StringCalls.Reverse.Should().Be(CosmosOperatorKey.Of(SqlLibraryOperators.REVERSE));
            CosmosAxioms.Plus.Should().Be(CosmosOperatorKey.Of(SqlStdOperatorTable.PLUS));
            CosmosAxioms.Minus.Should().Be(CosmosOperatorKey.Of(SqlStdOperatorTable.MINUS));
            CosmosAxioms.Multiply.Should().Be(CosmosOperatorKey.Of(SqlStdOperatorTable.MULTIPLY));
            CosmosAxioms.Divide.Should().Be(CosmosOperatorKey.Of(SqlStdOperatorTable.DIVIDE));
            CosmosAxioms.Mod.Should().Be(CosmosOperatorKey.Of(SqlStdOperatorTable.MOD));
            CosmosAxioms.Power.Should().Be(CosmosOperatorKey.Of(SqlStdOperatorTable.POWER));

            var definition = CosmosRendering.Definition;
            var named = new (string Where, IEnumerable<string> Names)[]
            {
                ("the function rows", definition.FunctionNames.Select(n => n.Operator)),
                ("the spellings", CosmosFunctionSpellings.DirectFunctions.Keys),
                ("the call spellings", definition.CallSpellings.Select(c => c.Function)),
                ("the filter parts", definition.FilterParts.Select(f => f.Function)),
                ("the folds", definition.Folds.Select(f => f.Function)),
                ("the character rows", StringCalls.Rows.Select(r => r.Function)),
                ("the measured strict rows", CosmosAxioms.Get(CosmosStrictness.Functions).Subjects!),
                ("the bodiless rows", definition.Bodiless),
            };

            named.SelectMany(n => n.Names.Distinct()
                    .Where(name => CosmosOperatorKey.OperatorOf(name) is null && name is not ("TRIM BOTH" or "TRIM LEADING" or "TRIM TRAILING"))
                    .Select(name => $"{n.Where}: {name}"))
                .Should().BeEmpty("every function is read by its operator's key");
            named.SelectMany(n => n.Names.Where(CosmosOperatorKey.SharedNames.Contains).Select(name => $"{n.Where}: {name}")).Should().BeEmpty();
        }

        /// <summary>
        /// A row measured under a name operators of other meanings share is keyed to the operator its forms convert to, under
        /// the library each form was measured with: the string functions' and the arithmetic's measured spellings, and the
        /// forms measured null over a null operand. So <c>REVERSE</c> is the string one, <c>POWER</c> the standard one,
        /// <c>CONCAT</c> MySQL's and BigQuery's under every library, PostgreSQL's under PostgreSQL's and Oracle's under
        /// Oracle's, and the arithmetic of numbers no checked operator.
        /// </summary>
        [Fact]
        public void ARowMeasuredUnderASharedNameIsKeyedToTheOperatorItsFormsConvertTo()
        {
            const string Text = "JSON_VALUE(\"d\", '$.v')";
            var measured = CosmosStringFunctionMeasurementTests.Functions.Select(f => (Key: f.Function, Expression: f.Calcite.Replace("s", Text, StringComparison.Ordinal), f.Library))
                .Concat(CosmosJsonTypeMeasurementTests.Arithmetic.Select(f => (Key: f.Function[..f.Function.LastIndexOf(':')], Expression: f.Calcite.Replace("s", Text, StringComparison.Ordinal), f.Library)))
                .Concat(CalciteNullStrictnessMeasurementTests.Forms.SelectMany(p => p.Value.Select(f => (Key: p.Key,
                    Expression: string.Format(System.Globalization.CultureInfo.InvariantCulture, f.Form, [.. f.Kinds.Select(k => k switch { 's' => (object)$"CAST({Text} AS VARCHAR)", 'n' => "2", _ => "2.5e0" })]), Library: "all"))))
                .Where(m => m.Key.Contains(CosmosOperatorKey.FieldSeparator))
                .Distinct()
                .ToList();

            measured.Select(m => m.Key).Distinct().Should().BeEquivalentTo([StringCalls.Reverse, StringCalls.ConcatFunction, StringCalls.ConcatFunctionWithNull, StringCalls.Concat2,
                CosmosAxioms.Plus, CosmosAxioms.Minus, CosmosAxioms.Multiply, CosmosAxioms.Divide, CosmosAxioms.Power]);
            foreach (var (key, expression, library) in measured)
            {
                var table = MaterialisedTable.Of(["{\"v\":\"a\"}"]);
                using var connection = MaterialisedTable.Open(library);
                var name = table.AddTo(connection);
                var plans = new List<RelNode>();
                using (org.apache.calcite.runtime.Hook.CONVERTED.addThread(new Capture(plans)))
                {
                    using var command = connection.CreateCommand();
                    command.CommandText = $"EXPLAIN PLAN FOR SELECT ({expression}) FROM \"{name}\"";
                    command.ExecuteScalar();
                }

                CallsOf(plans[0]).Select(call => CosmosOperatorKey.Of(call.getOperator())).Should().Contain(key, "{0} under {1} converts to {2}", expression, library, key);
            }
        }

        /// <summary>
        /// The bodiless rows are the adapter's own operators that have no body in process, each by its key, as the name set
        /// they replace held them: the full text family, the scoring functions, <c>REGEXMATCH</c> and the conversions, the
        /// type tests apart. The test of an expression that holds one reads them through the key: a call on the operator,
        /// or on a schema's wrapping of it under a name in another case, at any depth, holds one; a type test, and a host's
        /// function of one of their names, do not.
        /// </summary>
        [Fact]
        public void TheBodilessRowsAreTheAdaptersOperatorsWithNoBodyByKey()
        {
            var own = CosmosOperators.Instance.getOperatorList().toArray().Cast<SqlOperator>().ToList();
            var bodiless = CosmosRendering.Definition.Bodiless;
            bodiless.Should().Equal(own.Where(op => CosmosOperators.HasInProcessBody(op.getName()) == false).Select(op => op.getName()));
            bodiless.Should().BeEquivalentTo(["FULLTEXTCONTAINS", "FULLTEXTCONTAINSALL", "FULLTEXTCONTAINSANY", "FULLTEXTSCORE", "RRF", "VECTORDISTANCE", "REGEXMATCH",
                "ToString", "StringToNumber", "StringToObject", "StringToArray", "StringToBoolean", "ObjectToArray"]);
            bodiless.Should().OnlyContain(key => CosmosOperatorUniverse.SourcesOf(CosmosOperatorKey.OperatorOf(key)!).Contains(CosmosOperatorUniverse.Cosmos));

            var probe = new OperatorProbe();
            RexNode On(SqlOperator op, RexNode operand) => probe.Rex.makeCall(probe.TypeOf(0), op, java.util.Arrays.asList(operand));
            var declared = (org.apache.calcite.schema.Function)CosmosSchemaFunctions.Instance.get("ToString").iterator().next();
            var wrapped = Wrap("tostring", declared);
            var upper = ScalarFunctionImpl.create(java.lang.Class.forName("org.apache.calcite.runtime.SqlFunctions").getMethod("upper", java.lang.Class.forName("java.lang.String")));

            CosmosOperators.ReferencesServiceOnlyFunction(On(CosmosOperators.ToStringFunction, probe.Ref(0))).Should().BeTrue();
            CosmosOperators.ReferencesServiceOnlyFunction(On(SqlStdOperatorTable.UPPER, On(CosmosOperators.ToStringFunction, probe.Ref(0)))).Should().BeTrue("at any depth");
            CosmosOperators.ReferencesServiceOnlyFunction(On(wrapped, probe.Ref(0))).Should().BeTrue("a schema's wrapping is the operator it wraps, whatever the case of its name");
            CosmosOperators.ReferencesServiceOnlyFunction(On(CosmosOperators.IsString, probe.Ref(0))).Should().BeFalse("a type test has a body");
            CosmosOperators.ReferencesServiceOnlyFunction(On(Wrap("ToString", upper), probe.Ref(0))).Should().BeFalse("a host's function of the name is the host's");
        }

        /// <summary>
        /// Runs a statement through a connection whose root declares a host's function beside the container <c>items</c>,
        /// which answers no document: each request sent, with its parameters, or <c>nothing</c>.
        /// </summary>
        static string Sent(string name, org.apache.calcite.schema.Function function, string sql)
        {
            var sent = new List<string>();
            var table = new CosmosTable(TestReasoning.Bind(new CosmosContainerMetadata("items", ["/category"])), new RecordingExecutor(sent));
            using var source = new Apache.Calcite.Data.CalciteDataSourceBuilder(new Apache.Calcite.Data.CalciteConnectionStringBuilder
            {
                Model = "inline:{\"version\":\"1.0\",\"defaultSchema\":\"adhoc\",\"schemas\":[{\"name\":\"adhoc\"}]}",
                Schema = "adhoc",
                CaseSensitive = true,
            }.ConnectionString)
                .ConfigureRootSchema(root =>
                {
                    root.add("items", table);
                    root.add(name, function);
                })
                .Build();
            using var connection = source.CreateConnection();
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            using (var reader = command.ExecuteReader())
                while (reader.Read())
                    continue;

            return sent.Count == 0 ? "nothing" : string.Join("; ", sent.Distinct());
        }

        /// <summary>An executor that answers every request with no document, and keeps each request's text and parameters.</summary>
        sealed class RecordingExecutor(List<string> sent) : Adapter.Client.ICosmosQueryExecutor
        {

            public System.Threading.Tasks.ValueTask<Apache.Calcite.Extensions.Runtime.IClrCursor<System.Text.Json.JsonElement>> OpenAsync(CosmosQuery query, Microsoft.Azure.Cosmos.PartitionKey? partitionKey = null, System.Threading.CancellationToken cancellationToken = default)
            {
                lock (sent)
                    sent.Add(query.Sql + string.Concat(query.Parameters.Select((p, i) => (i == 0 ? " | " : ", ") + p.Name + "=" + Convert.ToString(p.Value, System.Globalization.CultureInfo.InvariantCulture))));

                return new(Infrastructure.ListCursor.Documents([]));
            }

        }

        /// <summary>
        /// A host's function is keyed by what backs it: aggregates of one name over three classes apart and two made over
        /// one class alike; functions of one name over two methods apart; and a function no method backs by its class, its
        /// parameters and its result, which two objects of one class share, as Calcite's own equality takes their
        /// wrappings, and calls over them, to be one. Two wrappings of one function object are alike.
        /// </summary>
        [Fact]
        public void AHostFunctionIsKeyedByWhatBacksIt()
        {
            static string Aggregate(Type type) => CosmosOperatorKey.Of(Wrap("MY_AGG", AggregateFunctionImpl.create((java.lang.Class)type)));
            var aggregates = new[] { typeof(SumOfIntegers), typeof(GreatestOfIntegers), typeof(SumOfDoubles) }.Select(Aggregate).ToList();
            aggregates.Should().OnlyHaveUniqueItems().And.OnlyContain(key => CosmosOperatorKey.IsHost(key) && CosmosOperatorKey.NameOf(key) == "MY_AGG");
            Aggregate(typeof(SumOfIntegers)).Should().Be(aggregates[0], "two aggregates made over one class are one aggregate");

            var functions = java.lang.Class.forName("org.apache.calcite.runtime.SqlFunctions");
            string Reflective(string method) => CosmosOperatorKey.Of(Wrap("F", ScalarFunctionImpl.create(functions.getMethod(method, java.lang.Class.forName("java.lang.String")))));
            Reflective("upper").Should().NotBe(Reflective("lower")).And.Be(Reflective("upper"));

            var upper = new Tagged("upper", org.apache.calcite.sql.type.SqlTypeName.VARCHAR);
            var first = Wrap("F", upper);
            var second = Wrap("F", new Tagged("lower", org.apache.calcite.sql.type.SqlTypeName.VARCHAR));
            CosmosOperatorKey.Of(first).Should().StartWith(CosmosOperatorKey.HostPrefix + "F|" + CosmosOperatorKey.ObjectPart).And.Be(CosmosOperatorKey.Of(second));
            CosmosOperatorKey.Of(Wrap("F", upper)).Should().Be(CosmosOperatorKey.Of(first), "two wrappings of one function are one");
            CosmosOperatorKey.Of(Wrap("F", new Tagged("upper", org.apache.calcite.sql.type.SqlTypeName.INTEGER))).Should().NotBe(CosmosOperatorKey.Of(first), "a result Calcite types apart is keyed apart");

            var rex = new RexBuilder(new JavaTypeFactoryImpl());
            var text = rex.makeInputRef(rex.getTypeFactory().createSqlType(org.apache.calcite.sql.type.SqlTypeName.VARCHAR), 0);
            first.equals(second).Should().BeTrue("Calcite's own equality takes two wrappings of one class's objects to be one operator");
            rex.makeCall(first, text).equals(rex.makeCall(second, text)).Should().BeTrue("and a call over each to be one call");
        }

        /// <summary>An aggregate a host declares, summing integers.</summary>
        public class SumOfIntegers
        {

            public static int init() => 0;

            public static int add(int accumulator, int value) => accumulator + value;

            public static int result(int accumulator) => accumulator;

        }

        /// <summary>An aggregate a host declares, the greatest of integers.</summary>
        public class GreatestOfIntegers
        {

            public static int init() => int.MinValue;

            public static int add(int accumulator, int value) => Math.Max(accumulator, value);

            public static int result(int accumulator) => accumulator;

        }

        /// <summary>An aggregate a host declares, summing doubles.</summary>
        public class SumOfDoubles
        {

            public static double init() => 0;

            public static double add(double accumulator, double value) => accumulator + value;

            public static double result(double accumulator) => accumulator;

        }

        /// <summary>A function a host implements itself, no method behind it, each object told by its tag alone.</summary>
        sealed class Tagged(string tag, org.apache.calcite.sql.type.SqlTypeName result) : org.apache.calcite.schema.ScalarFunction
        {

            public string Tag => tag;

            public org.apache.calcite.rel.type.RelDataType getReturnType(org.apache.calcite.rel.type.RelDataTypeFactory types) => types.createSqlType(result);

            public java.util.List getParameters() => java.util.Arrays.asList(new Text());

            sealed class Text : org.apache.calcite.schema.FunctionParameter
            {

                public int getOrdinal() => 0;

                public string getName() => "s";

                public org.apache.calcite.rel.type.RelDataType getType(org.apache.calcite.rel.type.RelDataTypeFactory types) => types.createSqlType(org.apache.calcite.sql.type.SqlTypeName.VARCHAR);

                public bool isOptional() => false;

            }

        }

        /// <summary>
        /// <c>ITEM</c>, <c>OFFSET</c>, <c>ORDINAL</c>, <c>SAFE_OFFSET</c> and <c>SAFE_ORDINAL</c> carry their own base and
        /// flag, each keyed apart, and compute in process what is pinned here, at the running build, over a value of type
        /// <c>ANY</c> under BigQuery's library. Each reads the element at its own base. Past the end, <c>ITEM</c> and
        /// <c>SAFE_ORDINAL</c> answer null, <c>OFFSET</c> and <c>ORDINAL</c> raise, and <c>SAFE_OFFSET</c> raises at the
        /// length and one past it. Over a value that is not an array the four library operators raise, and so does
        /// <c>ITEM</c> over a string or a number. A flag named safe is no promise that an item never raises; a Calcite that
        /// changes any of these fails here first.
        /// </summary>
        [Fact]
        public void AnItemOperatorsBaseAndSafetyAreItsOwn()
        {
            var items = new (SqlOperator Operator, int Offset, bool Safe)[]
            {
                (SqlStdOperatorTable.ITEM, 1, true),
                (SqlLibraryOperators.OFFSET, 0, false),
                (SqlLibraryOperators.ORDINAL, 1, false),
                (SqlLibraryOperators.SAFE_OFFSET, 0, true),
                (SqlLibraryOperators.SAFE_ORDINAL, 1, true),
            };

            foreach (var (op, offset, safe) in items)
            {
                var item = op.Should().BeOfType<SqlItemOperator>().Subject;
                (item.offset, item.safe).Should().Be((offset, safe), "{0} carries its own base and flag", op.getName());
                CosmosOperatorUniverse.Holds(op).Should().BeTrue();
            }

            items.Select(i => CosmosOperatorKey.Of(i.Operator)).Should().OnlyHaveUniqueItems();

            // Over an array of three, a string, a number and an object, in that order.
            const string Raises = "raises";
            var computed = new (string Expression, string[] Answers)[]
            {
                ("\"v\"[1]", ["a", Raises, Raises, "null"]),
                ("\"v\"[4]", ["null", Raises, Raises, "null"]),
                ("\"v\"[OFFSET(0)]", ["a", Raises, Raises, Raises]),
                ("\"v\"[OFFSET(3)]", [Raises, Raises, Raises, Raises]),
                ("\"v\"[ORDINAL(1)]", ["a", Raises, Raises, Raises]),
                ("\"v\"[ORDINAL(4)]", [Raises, Raises, Raises, Raises]),
                ("\"v\"[SAFE_OFFSET(0)]", ["a", Raises, Raises, Raises]),
                ("\"v\"[SAFE_OFFSET(3)]", [Raises, Raises, Raises, Raises]),
                ("\"v\"[SAFE_OFFSET(4)]", [Raises, Raises, Raises, Raises]),
                ("\"v\"[SAFE_OFFSET(5)]", ["null", Raises, Raises, Raises]),
                ("\"v\"[SAFE_ORDINAL(1)]", ["a", Raises, Raises, Raises]),
                ("\"v\"[SAFE_ORDINAL(4)]", ["null", Raises, Raises, Raises]),
            };

            using var connection = MaterialisedTable.Open("bigquery");
            foreach (var (expression, answers) in computed)
                MaterialisedTable.Of(org.apache.calcite.sql.type.SqlTypeName.ANY, ["[\"a\",\"b\",\"c\"]", "\"abc\"", "5", "{\"k\":\"m\"}"])
                    .Values(connection, $"CAST({expression} AS VARCHAR)")
                    .Select(value => value switch { null => "null", Exception => Raises, _ => value.ToString() })
                    .Should().Equal(answers, "Calcite computes {0} so at the running build", expression);
        }

        /// <summary>
        /// Each element access the crossing gives an item operator subtracts the operator's own base from its index, since
        /// the service counts from 0: <c>ITEM(arr, 1)</c> is the first element, <c>arr[0]</c>.
        /// </summary>
        [Fact]
        public void EachIndexTemplateSubtractsItsOperatorsOffset()
        {
            var rows = CosmosOperatorUniverse.All.OfType<SqlItemOperator>()
                .SelectMany(op => CosmosFunctionCrossing.CandidatesOf(CosmosOperatorKey.Of(op)).Where(row => row.Functions.Contains("[index]")).Select(row => (Operator: op, Row: row)))
                .ToList();

            rows.Select(r => (SqlOperator)r.Operator).Should().Contain(new SqlOperator[] { SqlStdOperatorTable.ITEM, SqlLibraryOperators.OFFSET, SqlLibraryOperators.ORDINAL, SqlLibraryOperators.SAFE_OFFSET, SqlLibraryOperators.SAFE_ORDINAL });
            rows.Where(r => r.Row.Template != (r.Operator.offset == 0 ? "$0[$1]" : $"$0[-($1, {r.Operator.offset})]"))
                .Select(r => $"{r.Row.Key}: {r.Row.Template}")
                .Should().BeEmpty();
        }

        /// <summary>
        /// The frozen column records what the older translator writes for an integer index over a document value, the
        /// write the item reading changes: each item operator's first element at index 1 is <c>c.r0[0]</c>. That write is
        /// wrong for the library's four, one element off or reading where Calcite raises, so it is no candidate of theirs;
        /// each has only its element access with the caveat under which it holds, the service's <c>-</c> named where its
        /// index counts from 1. Only <c>ITEM</c> is asked a map's character key, which Calcite computes for no other.
        /// </summary>
        [Fact]
        public void AnItemOperatorsIndexWriteIsOnRecord()
        {
            const string Index = "writes (filter, under IS NOT NULL): (IS_DEFINED(c.r0[0]) AND NOT IS_NULL(c.r0[0]))";
            var library = new[] { SqlLibraryOperators.OFFSET, SqlLibraryOperators.ORDINAL, SqlLibraryOperators.SAFE_OFFSET, SqlLibraryOperators.SAFE_ORDINAL };
            var probe = new OperatorProbe();
            static bool Character(RexNode call) => org.apache.calcite.sql.type.SqlTypeUtil.inCharFamily(((RexNode)((RexCall)call).getOperands().get(1)).getType());

            foreach (var op in library.Prepend(SqlStdOperatorTable.ITEM))
                CosmosFunctionCrossing.CandidatesOf(CosmosOperatorKey.Of(op)).Should().NotBeEmpty().And.OnlyContain(row => row.Today == Index, "{0}'s index write is frozen", op.getName());
            foreach (var op in library)
            {
                CosmosFunctionCrossing.CandidatesOf(CosmosOperatorKey.Of(op)).Should().ContainSingle().Which.Should().Match<CosmosFunctionCrossing.Row>(
                    row => row.Candidate == CosmosFunctionCrossing.Shape && row.Functions.SequenceEqual(((org.apache.calcite.sql.fun.SqlItemOperator)op).offset == 0 ? new[] { "[index]" } : new[] { "[index]", "-" }) && row.Reason.StartsWith("only where $0 is an array and $1 lies within it", StringComparison.Ordinal),
                    "{0} reads an element only within an array", op.getName());
                probe.Calls(op).Should().NotBeEmpty();
                probe.Calls(op).Where(Character).Should().BeEmpty("{0} takes an integer index alone", op.getName());
            }

            probe.Calls(SqlStdOperatorTable.ITEM).Where(Character).Should().NotBeEmpty("ITEM reads a map's key");
            CosmosFunctionCrossing.CandidatesOf("ITEM").Select(row => string.Join(", ", row.Functions)).Should().BeEquivalentTo("[index], -", ".property");
        }

        /// <summary>
        /// <c>STRPOS</c> and <c>INSTR</c> take the string first, where <c>POSITION</c> takes the substring first, and a
        /// connection converts either to <c>POSITION</c> with its operands swapped, so each template reads its own operator's
        /// operands: the two forms of one call are one form.
        /// </summary>
        [Fact]
        public void AStringFirstPositionReadsTheStringFirst()
        {
            static string Applied(string template, params string[] operands) => System.Text.RegularExpressions.Regex.Replace(template, @"\$(\d)", m => operands[int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)]);
            var position = CosmosFunctionCrossing.CandidatesOf("POSITION").Single(row => row.Functions.Contains("INDEX_OF")).Template;

            foreach (var name in new[] { "STRPOS", "INSTR" })
            {
                var template = CosmosFunctionCrossing.CandidatesOf(name).Should().ContainSingle().Which.Template;
                var converted = Converted(_ => { }, $"SELECT {name}(x, 'b') FROM (VALUES ('abc')) AS t(x)", "bigquery").Single();
                converted.getOperator().Should().BeSameAs(SqlStdOperatorTable.POSITION);
                var operands = converted.getOperands().toArray().Cast<RexNode>().Select(operand => operand is RexInputRef ? "x" : "'b'").ToArray();
                operands.Should().Equal(["'b'", "x"], "{0}(x, 'b') is converted to POSITION('b' IN x)", name);
                Applied(template, "x", "'b'").Should().Be(Applied(position, operands), "{0}'s template over its own operands is POSITION's over the converted call's", name);
            }
        }

        /// <summary>
        /// A checker that states its operands' families one rule an operand, as <c>OperandTypes.sequence</c> does, is read for
        /// them, so <c>ARRAY_SLICE</c> is sampled and frozen over the row's array, never over a text the validator refuses.
        /// </summary>
        [Fact]
        public void ASequenceCheckersFamiliesAreRead()
        {
            OperatorProbe.Families(SqlLibraryOperators.ARRAY_SLICE.getOperandTypeChecker(), 3).Should().Equal(
                org.apache.calcite.sql.type.SqlTypeFamily.ARRAY, org.apache.calcite.sql.type.SqlTypeFamily.INTEGER, org.apache.calcite.sql.type.SqlTypeFamily.INTEGER);
            ((RexNode)((RexCall)new OperatorProbe().Sample(SqlLibraryOperators.ARRAY_SLICE)!).getOperands().get(0)).getType().getSqlTypeName()
                .Should().Be(org.apache.calcite.sql.type.SqlTypeName.ARRAY);
            CosmosFunctionCrossing.CandidatesOf("ARRAY_SLICE").Should().NotBeEmpty().And.OnlyContain(row => row.Today.Contains("ARRAY_SLICE(c.a0"));
        }

        /// <summary>
        /// The probe keeps a call only where its operator's checker admits the operands' types, asked through Calcite's own
        /// call binding with no coercion, so that no cell is frozen off a call no plan carries. Calcite's validator hands
        /// unary minus no text but a text cast, and the probe freezes it over the row's integer; it takes <c>MEMBER OF</c>
        /// over a multiset alone, and the probe, whose row holds none, keeps no call of it, and one of <c>FUSION</c> over
        /// the field of any type alone; and each call it keeps of an operator whose cell this moved, a geography function's
        /// among them, is one the checker admits.
        /// </summary>
        [Fact]
        public void TheProbeKeepsOnlyTheCallsItsOperatorsCheckerAdmits()
        {
            var probe = new OperatorProbe();
            var none = org.apache.calcite.sql.util.SqlOperatorTables.of(System.Array.Empty<SqlOperator>());
            Validated(none, "SELECT -t FROM (VALUES ('t')) AS v(t)").Where(call => call.getOperator() == SqlStdOperatorTable.UNARY_MINUS).Should().NotBeEmpty()
                .And.OnlyContain(call => org.apache.calcite.sql.type.SqlTypeUtil.isCharacter(((RexNode)call.getOperands().get(0)).getType()) == false, "the validator casts a text before unary minus takes it");
            FluentActions.Invoking(() => Validated(none, "SELECT 'x' MEMBER OF ARRAY['x']")).Should().Throw<Exception>("Calcite takes MEMBER OF over a multiset alone");
            Validated(none, "SELECT 'x' MEMBER OF MULTISET['x']").Should().Contain(call => call.getOperator() == SqlStdOperatorTable.MEMBER_OF);

            probe.Admits(SqlStdOperatorTable.UNARY_MINUS, [probe.Ref(0)]).Should().BeFalse();
            probe.Admits(SqlStdOperatorTable.UNARY_MINUS, [probe.Ref(OperatorProbe.Integer)]).Should().BeTrue();
            probe.Admits(SqlStdOperatorTable.MEMBER_OF, [probe.Ref(0), probe.Ref(OperatorProbe.Array)]).Should().BeFalse();
            CosmosFunctionCrossing.CandidatesOf(CosmosOperatorKey.Of(SqlStdOperatorTable.UNARY_MINUS)).Should().NotBeEmpty().And.OnlyContain(row => row.Today == "writes (value): (-c.n0)");
            probe.Calls(SqlStdOperatorTable.MEMBER_OF).Should().BeEmpty();
            probe.AggregateSamples(SqlStdOperatorTable.FUSION).Should().ContainSingle().Which.getArgList().toArray().Should().ContainSingle()
                .Which.Should().Match<java.lang.Integer>(argument => OperatorProbe.Row[argument.intValue()].Type.getName() == "ANY");

            var moved = new[] { "-#UNARY_MINUS", "ARRAY_CONCAT", "LEFT", "RIGHT", "CLR_ST_GEOG_DISTANCE", "CLR_ST_GEOG_DWITHIN", "CLR_ST_GEOG_GEOMETRYTYPE", "CLR_ST_GEOG_ASGEOJSON", "CLR_FT_RRF" };
            foreach (var key in moved)
            {
                var op = CosmosOperatorKey.OperatorOf(key)!;
                probe.Calls(op).Should().NotBeEmpty("{0} has a call over the row", key).And.OnlyContain(
                    call => probe.Admits(op, ((RexCall)call).getOperands().toArray().Cast<RexNode>().ToList()), "{0}'s checker admits each call the probe keeps", key);
            }

            CosmosFunctionCrossing.CandidatesOf("CLR_ST_GEOG_DWITHIN").Should().ContainSingle().Which.Today.Should().Be("writes (filter): ST_DISTANCE(c.g0, c.g0) <= c.n0");
        }

        /// <summary>
        /// The eight boolean aggregates, whose checker admits a boolean alone, are sampled and frozen over the row's boolean,
        /// and each carries the rewrite of its twin of one kind: <c>BOOLAND_AGG</c> as <c>EVERY</c>, <c>BOOLOR_AGG</c> as
        /// <c>SOME</c>.
        /// </summary>
        [Fact]
        public void ABooleanAggregateIsSampledOverABooleanAndRewrittenAsItsTwins()
        {
            var probe = new OperatorProbe();
            var booleans = new[]
            {
                SqlStdOperatorTable.EVERY, SqlLibraryOperators.BOOL_AND, SqlLibraryOperators.BOOLAND_AGG, SqlLibraryOperators.LOGICAL_AND,
                SqlStdOperatorTable.SOME, SqlLibraryOperators.BOOL_OR, SqlLibraryOperators.BOOLOR_AGG, SqlLibraryOperators.LOGICAL_OR,
            };

            foreach (var aggregate in booleans)
            {
                var name = aggregate.getKind().name() == nameof(SqlKind.__Enum.MIN) ? "MIN" : "MAX";
                ((java.lang.Integer)probe.AggregateSamples(aggregate)[0].getArgList().get(0)).intValue().Should().Be(OperatorProbe.Boolean, "{0} admits a boolean alone", aggregate.getName());
                var rows = CosmosFunctionCrossing.CandidatesOf(CosmosOperatorKey.Of(aggregate));
                rows.Should().OnlyContain(row => row.Today == $"writes (grouped aggregate): {name}(c.b0)", "{0} is frozen over the boolean", aggregate.getName());
                rows.Should().Contain(row => row.Candidate == CosmosFunctionCrossing.Rewrite && row.Template == $"=({name}(IIF($0, 1, 0)), 1)", "{0} is rewritten as its twins are", aggregate.getName());
            }
        }

        /// <summary>
        /// A key the older translator writes is frozen as written. Each call here is built by hand as a provider's statement
        /// reaches Rex, a cast of the accessor's text over a declared boolean and a fuzzy term inside its keyword, or as the
        /// translator spells it, <c>ARRAY_CONCAT</c> over two arrays, whose checker states no families; the translator
        /// writes each, so its key's rows read a write and a candidate, never "none", and the frozen text of
        /// <c>IS TRUE</c> and of <c>ARRAY_CONCAT</c>, which the probe builds over the row's arrays, is the translator's own, as
        /// is that of <c>MEMBER OF</c>, which the probe builds none of, its row holding no multiset. And no key the spelling
        /// table or the translator's switch names is "none".
        /// </summary>
        [Fact]
        public void EveryKeyTheTranslatorWritesIsFrozenAsWritten()
        {
            var probe = new OperatorProbe();
            var rex = probe.Rex;
            var boolean = probe.TypeOf(OperatorProbe.Boolean);
            var text = rex.makeCall(probe.Types.createTypeWithNullability(probe.Types.createSqlType(org.apache.calcite.sql.type.SqlTypeName.VARCHAR), true), SqlStdOperatorTable.JSON_VALUE, java.util.Arrays.asList(probe.Ref(OperatorProbe.Document), rex.makeLiteral("$.b0")));
            var cast = rex.makeCall(boolean, SqlStdOperatorTable.CAST, java.util.Arrays.asList(text));
            var fuzzy = rex.makeCall(Apache.Calcite.FullText.Sql.FullTextOperatorTable.ClrFtFuzzy, rex.makeLiteral("bycycle"), rex.makeExactLiteral(new java.math.BigDecimal(2)));
            var calls = new (string Key, RexNode Call)[]
            {
                ("CAST", cast),
                ("SAFE_CAST", rex.makeCall(boolean, SqlLibraryOperators.SAFE_CAST, java.util.Arrays.asList(text))),
                ("TRY_CAST", rex.makeCall(boolean, SqlLibraryOperators.TRY_CAST, java.util.Arrays.asList(text))),
                ("IS TRUE", rex.makeCall(SqlStdOperatorTable.IS_TRUE, cast)),
                ("IS FALSE", rex.makeCall(SqlStdOperatorTable.IS_FALSE, cast)),
                ("IS NOT TRUE", rex.makeCall(SqlStdOperatorTable.IS_NOT_TRUE, cast)),
                ("IS NOT FALSE", rex.makeCall(SqlStdOperatorTable.IS_NOT_FALSE, cast)),
                ("CLR_FT_FUZZY", rex.makeCall(Apache.Calcite.FullText.Sql.FullTextOperatorTable.ClrFtContains, probe.Ref(0), fuzzy)),
                ("MEMBER OF", rex.makeCall(SqlStdOperatorTable.MEMBER_OF, probe.Ref(0), rex.makeInputRef(probe.Types.createTypeWithNullability(probe.Types.createMultisetType(probe.TypeOf(0), -1), true), OperatorProbe.Array))),
                ("ARRAY_CONCAT", rex.makeCall(SqlLibraryOperators.ARRAY_CONCAT, probe.Ref(OperatorProbe.Array), probe.Ref(OperatorProbe.Array))),
            };

            static Func<CosmosRexTranslator, string> Asked(RexNode call) => call.getType().getSqlTypeName() == org.apache.calcite.sql.type.SqlTypeName.BOOLEAN
                ? translator => translator.TranslateConjunct(call)
                : translator => translator.TranslateValue(call);

            foreach (var (key, call) in calls)
            {
                var (written, _, error) = OperatorCrossingWriter.Ask(probe, Asked(call));
                written.Should().NotBeNull("the translator writes {0}: {1}", key, error);
                CosmosFunctionCrossing.CandidatesOf(key).Should().NotBeEmpty().And.OnlyContain(
                    row => row.Candidate != CosmosFunctionCrossing.None && row.Today.StartsWith("writes", StringComparison.Ordinal),
                    "the translator writes {0} as {1}", key, written);
            }

            var (isTrue, _, _) = OperatorCrossingWriter.Ask(probe, translator => translator.TranslateConjunct(calls[3].Call));
            CosmosFunctionCrossing.CandidatesOf("IS TRUE").Should().OnlyContain(row => row.Today == "writes (filter): " + isTrue);

            var arrays = calls[^1].Call;
            OperatorProbe.Families(SqlLibraryOperators.ARRAY_CONCAT.getOperandTypeChecker(), 2).Should().BeNull();
            probe.Calls(SqlLibraryOperators.ARRAY_CONCAT).Select(call => call.toString()).Should().Contain(arrays.toString());
            var (concatenated, _, _) = OperatorCrossingWriter.Ask(probe, Asked(arrays));
            CosmosFunctionCrossing.CandidatesOf("ARRAY_CONCAT").Should().OnlyContain(row => row.Today == "writes (value): " + concatenated);

            var (member, _, _) = OperatorCrossingWriter.Ask(probe, Asked(calls[^2].Call));
            CosmosFunctionCrossing.CandidatesOf("MEMBER OF").Should().ContainSingle().Which.Should().Match<CosmosFunctionCrossing.Row>(
                row => row.Template == "ARRAY_CONTAINS($1, $0)" && row.Today == "writes (filter): " + member);

            var named = CosmosFunctionSpellings.DirectFunctions.Keys.Concat(Texts(typeof(CosmosRexTranslator), "WriteNamedFunction").Where(text => CosmosOperatorKey.OperatorOf(text) is not null)).Distinct().ToList();
            named.Should().Contain("MEMBER OF").And.Contain("CLR_FT_RRF").And.Contain("UPPER");
            named.Where(key => CosmosFunctionCrossing.CandidatesOf(key).Any(row => row.Candidate == CosmosFunctionCrossing.None)).Should().BeEmpty("the translator names each key to write it");
            named.Where(key => CosmosFunctionCrossing.CandidatesOf(key).Count == 0).Should().BeEquivalentTo(["CLR_FT_PREFIX", "CLR_FT_WEIGHT"], "the translator names these two to refuse them, and no body computes them");
        }

        /// <summary>The texts a method's body holds, a switch's labels among them.</summary>
        static IEnumerable<string> Texts(Type declaring, string method)
        {
            var found = declaring.GetMethod(method, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly)!;
            var body = found.GetMethodBody()!.GetILAsByteArray()!;
            return Enumerable.Range(0, body.Length - 4).Where(i => body[i] == System.Reflection.Emit.OpCodes.Ldstr.Value && body[i + 4] == 0x70).Select(i => found.Module.ResolveString(BitConverter.ToInt32(body, i + 1)));
        }

        /// <summary>
        /// An operator one call of a published function computes has that form, though neither its name nor a shared
        /// implementor reaches it: the base-2 logarithm, a run of spaces, the four POSIX matches, and the two geography
        /// tests that are another's turned round or denied.
        /// </summary>
        [Fact]
        public void AnOperatorOneCallComputesHasItsForm()
        {
            var forms = new (string Key, string Template)[]
            {
                ("LOG2", "LOG($0, 2)"),
                ("SPACE", "REPLICATE(' ', $0)"),
                ("POSIX REGEX CASE SENSITIVE", "REGEXMATCH($0, $1)"),
                ("POSIX REGEX CASE INSENSITIVE", "REGEXMATCH($0, $1, 'i')"),
                ("NEGATED POSIX REGEX CASE SENSITIVE", "NOT(REGEXMATCH($0, $1))"),
                ("NEGATED POSIX REGEX CASE INSENSITIVE", "NOT(REGEXMATCH($0, $1, 'i'))"),
                ("CLR_ST_GEOG_CONTAINS", "ST_WITHIN($1, $0)"),
                ("CLR_ST_GEOG_DISJOINT", "NOT(ST_INTERSECTS($0, $1))"),
            };

            foreach (var (key, template) in forms)
                CosmosFunctionCrossing.CandidatesOf(key).Should().ContainSingle("{0} has a form", key).Which.Template.Should().Be(template);
        }

        /// <summary>
        /// <c>ARRAY_REVERSE</c> has no form: Calcite binds it and Spark's <c>REVERSE</c> to one method, but it takes an array
        /// alone and the service's <c>REVERSE</c> a string alone.
        /// </summary>
        [Fact]
        public void AnArraysReverseHasNoForm()
        {
            var row = CosmosFunctionCrossing.CandidatesOf("ARRAY_REVERSE").Should().ContainSingle().Which;

            row.Candidate.Should().Be(CosmosFunctionCrossing.None);
            row.Reason.Should().Be("the service's REVERSE takes a string and Calcite's ARRAY_REVERSE an array");
        }

        /// <summary>The crossing names every operator key Calcite can compute in process, and names no key the universe does not hold.</summary>
        [Fact]
        public void EveryOperatorWithABodyHasACrossingRow()
        {
            var bodies = CosmosOperatorUniverse.All.Where(OperatorImplementors.HasBody).Select(CosmosOperatorKey.Of).ToList();

            bodies.Should().NotBeEmpty();
            bodies.Where(key => CosmosFunctionCrossing.CandidatesOf(key).Count == 0).Should().BeEmpty("every key with a body has a candidate or a reason it has none");
            CosmosFunctionCrossing.Rows.Where(row => row.Key.Length > 0 && CosmosOperatorKey.OperatorOf(row.Key) is null).Select(row => row.Key)
                .Should().BeEmpty("a crossing row names a key of the running universe");
        }

        /// <summary>
        /// Every published function, operator, keyword and clause form is named by some crossing row, a composition's
        /// included, or says why no Calcite expression stands for it; and every name a crossing row gives is published.
        /// </summary>
        [Fact]
        public void EveryCosmosFunctionIsACandidateOrListed()
        {
            var published = CosmosFunctionCrossing.Published.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

            CosmosFunctionCrossing.Published
                .Where(f => CosmosFunctionCrossing.NamedBy(f.Name).Count == 0 && f.NoCalciteExpression.Length == 0)
                .Select(f => f.Name)
                .Should().BeEmpty("a published form is a candidate, or the list says why none stands for it");
            CosmosFunctionCrossing.Published.Where(f => f.NoCalciteExpression.Length > 0 && CosmosFunctionCrossing.NamedBy(f.Name).Count > 0).Select(f => f.Name)
                .Should().BeEmpty("a form a row names has a Calcite expression");
            static string Plain(string name) => name.Replace("CLR_ST_GEOG_", "ST_", StringComparison.Ordinal).Replace("_", "", StringComparison.Ordinal);
            var held = CosmosOperatorUniverse.All.Select(op => Plain(op.getName())).ToHashSet(StringComparer.OrdinalIgnoreCase);
            CosmosFunctionCrossing.Published.Where(f => f.NoCalciteExpression.Length > 0 && held.Contains(Plain(f.Name))).Select(f => f.Name)
                .Should().BeEmpty("no reason says Calcite or the geography package lacks an operator the universe holds");
            CosmosFunctionCrossing.Rows.SelectMany(row => row.Functions).Where(name => published.Contains(name) == false).Distinct()
                .Should().BeEmpty("a row names forms of the published list");
            CosmosFunctionCrossing.Published.Should().OnlyContain(f => f.Kind == "function" || f.Kind == "operator" || f.Kind == "keyword" || f.Kind == "clause");
        }

        /// <summary>
        /// No key reads "none" where a rule finds it a candidate: by its name in the published list; by the older
        /// translator's answer frozen in the crossing's own column, but where that write is wrong and the "none" says what
        /// it gets wrong; or, for a key with a body, by meaning, sharing the
        /// method Calcite's implementor binds, or a kind but <c>OTHER_FUNCTION</c> and <c>OTHER</c>, with a key that has one;
        /// but where the review finds the key computes another function under its name, and the "none" says what differs.
        /// A "none" that names a form in its template is that form's, beside the key's candidates for its other forms.
        /// </summary>
        [Fact]
        public void NoKeyWithACandidateIsListedAsNone()
        {
            var published = CosmosFunctionCrossing.Published.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var withCandidate = CosmosFunctionCrossing.Rows.Where(row => row.Key.Length > 0 && row.Candidate != CosmosFunctionCrossing.None).Select(row => row.Key).ToHashSet(StringComparer.Ordinal);
            var candidates = CosmosOperatorUniverse.All.Where(op => withCandidate.Contains(CosmosOperatorKey.Of(op))).ToList();
            var methods = CosmosOperatorUniverse.All.ToDictionary(op => op, OperatorImplementors.MethodsOf, (IEqualityComparer<SqlOperator>)ReferenceEqualityComparer.Instance);

            var wrong = new List<string>();
            foreach (var row in CosmosFunctionCrossing.Rows.Where(row => row.Candidate == CosmosFunctionCrossing.None))
            {
                var op = CosmosOperatorKey.OperatorOf(row.Key);
                if (withCandidate.Contains(row.Key) && (row.Template.Length == 0 || CosmosFunctionCrossing.CandidatesOf(row.Key).Any(other => other.Candidate != CosmosFunctionCrossing.None && other.Template == row.Template)))
                    wrong.Add($"{row.Key}: a candidate beside its none");
                if (published.Contains(CosmosOperatorKey.NameOf(row.Key)) && (op is null || OperatorCrossingWriter.OtherMeaningOf(op) != row.Reason))
                    wrong.Add($"{row.Key}: by name");
                if (row.Today.StartsWith("writes", StringComparison.Ordinal) && (op is null || OperatorCrossingWriter.DefectOf(op) != row.Reason))
                    wrong.Add($"{row.Key}: by today's spelling, {row.Today}");
                if (op is not null && OperatorImplementors.HasBody(op) && OperatorCrossingWriter.OtherMeaningOf(op) is null)
                {
                    var kind = OperatorImplementors.MeaningKind(op);
                    foreach (var other in candidates.Where(other => ReferenceEquals(other, op) == false))
                        if (kind is not null && OperatorImplementors.MeaningKind(other) == kind || methods[op].Overlaps(methods[other]))
                            wrong.Add($"{row.Key}: by meaning, with {CosmosOperatorKey.Of(other)}");
                }
            }

            wrong.Should().BeEmpty();
        }

        /// <summary>
        /// A transcription names an operator whose name others carry by its declaring field, never by the name, so that it
        /// reaches no operator of another meaning: the datetime <c>EXTRACT</c>'s row once held Oracle's XML extract too.
        /// </summary>
        [Fact]
        public void ATranscriptionOverASharedNameNamesItsFields()
        {
            OperatorCrossingWriter.Transcriptions.SelectMany(t => t.Operators).Where(name => name.StartsWith('@') == false && CosmosOperatorKey.SharedNames.Contains(name))
                .Should().BeEmpty("a name more than one operator carries is no operator's alone");
            OperatorCrossingWriter.Transcriptions.SelectMany(t => t.Operators).Where(name => name.StartsWith('@') && CosmosOperatorUniverse.All.Any(op => CosmosOperatorKey.DeclaringFieldOf(op) == name[1..]) == false)
                .Should().BeEmpty("a field a transcription names declares an operator of the universe");
            CosmosFunctionCrossing.CandidatesOf(CosmosOperatorKey.Of(SqlLibraryOperators.EXTRACT_XML)).Should().ContainSingle().Which.Candidate.Should().Be(CosmosFunctionCrossing.None);
        }

        /// <summary>
        /// A key no rule reaches cites the published list's latest revision, the latest date a row of the list cites, since
        /// it was looked for in every page of it.
        /// </summary>
        [Fact]
        public void ANoneRowCitesTheListsLatestRevision()
        {
            CosmosFunctionCrossing.Published.Select(f => f.Reference).Concat(CosmosFunctionCrossing.Rows.Select(row => row.Reason))
                .SelectMany(text => System.Text.RegularExpressions.Regex.Matches(text, @"((?:query/[a-z0-9-]+(?: and )?)+), (\d{4}-\d{2}-\d{2})"))
                .SelectMany(match => match.Groups[1].Value.Split(" and ").Select(page => (Page: page, Date: match.Groups[2].Value)))
                .Distinct().GroupBy(cited => cited.Page).Where(page => page.Count() > 1).Select(page => page.Key)
                .Should().BeEmpty("a page has one date wherever it is cited");
            var latest = CosmosFunctionCrossing.Published.Select(f => f.Reference[^"yyyy-mm-dd".Length..]).Max(StringComparer.Ordinal);

            CosmosFunctionCrossing.Rows.Where(row => row.Reason.StartsWith("not in the published list", StringComparison.Ordinal) && row.Reason != "not in the published list, " + latest)
                .Select(row => row.Key + ": " + row.Reason)
                .Should().BeEmpty();
        }

        /// <summary>
        /// Every operator a public static field of Calcite's standard, library and internal tables holds is in the universe
        /// but <c>UNNEST_WITH_ORDINALITY</c>, which Calcite's own equality takes to be <c>UNNEST</c> and no Rex call carries,
        /// so that a field a later Calcite adds and the walk misses is named here.
        /// </summary>
        [Fact]
        public void EveryOperatorFieldOfCalcitesTablesIsHeldButUnnestWithOrdinality()
        {
            var unheld = new[] { "org.apache.calcite.sql.fun.SqlStdOperatorTable", "org.apache.calcite.sql.fun.SqlLibraryOperators", "org.apache.calcite.sql.fun.SqlInternalOperators" }
                .SelectMany(name => java.lang.Class.forName(name).getFields())
                .Where(field => java.lang.reflect.Modifier.isStatic(field.getModifiers()))
                .Select(field => field.get(null))
                .OfType<SqlOperator>()
                .Where(op => CosmosOperatorUniverse.Holds(op) == false)
                .ToList();

            unheld.Should().ContainSingle().Which.Should().BeSameAs(SqlStdOperatorTable.UNNEST_WITH_ORDINALITY);
            SqlStdOperatorTable.UNNEST_WITH_ORDINALITY.equals(SqlStdOperatorTable.UNNEST).Should().BeTrue();
        }

        /// <summary>
        /// Today's write is a rename only where it applies one name to the call's own operands in order: a pattern match
        /// written as a prefix test is a shape, and the negated and case-blind matches, which today write the same prefix
        /// test, take no candidate from it.
        /// </summary>
        [Fact]
        public void ATodaysWriteIsARenameOnlyOverTheCallsOwnOperands()
        {
            IEnumerable<CosmosFunctionCrossing.Row> Today(SqlOperator op) =>
                CosmosFunctionCrossing.CandidatesOf(CosmosOperatorKey.Of(op)).Where(row => row.Source.Split("; ").Contains(OperatorCrossingWriter.TodaysSpelling));

            Today(SqlStdOperatorTable.LIKE).Should().ContainSingle().Which.Candidate.Should().Be(CosmosFunctionCrossing.Shape);
            new SqlOperator[] { SqlStdOperatorTable.NOT_LIKE, SqlLibraryOperators.ILIKE, SqlLibraryOperators.NOT_ILIKE }.SelectMany(Today).Should().BeEmpty();
            new SqlOperator[] { SqlStdOperatorTable.NOT_LIKE, SqlLibraryOperators.NOT_ILIKE }.SelectMany(op => CosmosFunctionCrossing.CandidatesOf(CosmosOperatorKey.Of(op)))
                .Should().NotBeEmpty().And.OnlyContain(row => row.Functions.Contains("NOT"));
        }

        /// <summary>
        /// A write's names leave out those its operands give when written alone: a choice's condition is no comparison of
        /// the choice, so <c>CASE</c>'s write names <c>?:</c> alone and is one row with the review's, beside the review's
        /// <c>IIF</c>, which the service takes as it takes <c>?:</c> (<c>Service.TernaryTakesThenOnTrueAlone</c>); and a
        /// geometry's type, read off its operand, is still a property access.
        /// </summary>
        [Fact]
        public void AWritesNamesLeaveOutThoseItsOperandsGive()
        {
            var key = CosmosOperatorKey.Of(SqlStdOperatorTable.CASE);
            CosmosFunctionCrossing.CandidatesOf(key).Select(row => (string.Join(", ", row.Functions), row.Template, row.Source)).Should().BeEquivalentTo(new[]
            {
                ("?:", "?:($0, $1, $2)", OperatorCrossingWriter.TodaysSpelling + "; review of the published list"),
                ("IIF", "IIF($0, $1, $2)", "review of the published list"),
            });
            CosmosAxioms.Get("Service.TernaryTakesThenOnTrueAlone").Statement.Should().Contain("IIF(c, a, b)");
            CosmosFunctionCrossing.NamedBy("=").Should().NotContain(row => row.Key == key);
            CosmosFunctionCrossing.CandidatesOf("CLR_ST_GEOG_GEOMETRYTYPE").Should().ContainSingle().Which.Template.Should().Be("UPPER($0.type)");
            foreach (var conversion in new[] { "CLR_ST_GEOG_GEOMFROMGEOJSON", "CLR_ST_GEOG_ASGEOJSON", "CLR_ST_GEOG_GEOMETRYTYPE" })
                CosmosFunctionCrossing.CandidatesOf(conversion).Should().ContainSingle().Which.Closer.Should().Be("PR 7", "{0} is a shape of the property that holds GeoJSON", conversion);
        }

        /// <summary>
        /// A rename is the function its operator computes. Where the review finds the operator computes another function
        /// under the published name, the name gives no rename and the operator has the form it computes, as Calcite
        /// computes it in process at the running build: MySQL's <c>LOG</c> takes the base first and PostgreSQL's reads one
        /// operand in base 10, where BigQuery's is the service's; <c>SUBSTRING</c> counts from 1; the datetime
        /// arithmetic is no arithmetic of numbers; the array constructors and Spark's <c>EXISTS</c> are no subquery; the
        /// planar spatial functions are another geometry; and the period <c>CONTAINS</c> and MATCH_RECOGNIZE's pattern
        /// alternation <c>|</c>, which have no body, have no row. A rename the name gives an operator with no body is one
        /// Calcite computes all the same: an aggregate, a subquery, an operator its convertlet table rewrites into another,
        /// or the adapter's own, which the service alone computes. A candidate taken by meaning is another key's form,
        /// never a rename, and says so.
        /// </summary>
        [Fact]
        public void ARenameIsTheFunctionItsOperatorComputes()
        {
            var published = CosmosFunctionCrossing.Published.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var fields = CosmosOperatorUniverse.All.Where(op => CosmosOperatorKey.DeclaringFieldOf(op) is not null).ToDictionary(op => CosmosOperatorKey.DeclaringFieldOf(op)!, CosmosOperatorKey.Of);
            string KeyOf(string named) => fields.TryGetValue(named, out var key) ? key : named;
            OperatorCrossingWriter.OtherMeanings.Select(m => KeyOf(m.Operator)).Where(key => CosmosOperatorKey.OperatorOf(key) is null).Should().BeEmpty("the review names operators of the universe");
            foreach (var (named, differs) in OperatorCrossingWriter.OtherMeanings)
            {
                var key = KeyOf(named);
                var op = CosmosOperatorKey.OperatorOf(key)!;
                if (published.Contains(op.getName()) == false)
                    CosmosOperatorUniverse.All.Where(o => published.Contains(o.getName()) && OperatorImplementors.MethodsOf(o).Intersect(OperatorImplementors.MethodsOf(op)).Any()).Should().NotBeEmpty($"{key} could only adopt the form of an operator of a published name it shares a method with");
                OperatorCrossingWriter.OtherMeaningOf(op).Should().Be(differs);
                CosmosFunctionCrossing.CandidatesOf(key).Should().NotContain(row => row.Candidate == CosmosFunctionCrossing.Rename && row.Functions.Contains(CosmosOperatorKey.NameOf(key), StringComparer.OrdinalIgnoreCase), "{0} computes another function under its name", named);
            }

            CosmosFunctionCrossing.Rows.Should().NotContain(row => row.Key == CosmosOperatorKey.Of(SqlStdOperatorTable.CONTAINS));
            CosmosFunctionCrossing.Rows.Should().NotContain(row => row.Key == CosmosOperatorKey.Of(SqlStdOperatorTable.PATTERN_ALTER));
            SqlStdOperatorTable.PATTERN_ALTER.getKind().Should().Be(SqlKind.PATTERN_ALTER);

            // What Calcite's convertlet table rewrites into another operator before Rex, by the operator itself.
            var rewrites = java.lang.Class.forName("org.apache.calcite.sql2rel.ReflectiveConvertletTable").getDeclaredField("map");
            rewrites.setAccessible(true);
            var rewritten = (java.util.Map)rewrites.get(org.apache.calcite.sql2rel.StandardConvertletTable.INSTANCE);
            var subqueries = new[] { SqlKind.EXISTS, SqlKind.IN, SqlKind.SOME, SqlKind.ALL, SqlKind.UNIQUE, SqlKind.SCALAR_QUERY, SqlKind.ARRAY_QUERY_CONSTRUCTOR, SqlKind.MAP_QUERY_CONSTRUCTOR, SqlKind.MULTISET_QUERY_CONSTRUCTOR };
            rewritten.containsKey(SqlStdOperatorTable.PERCENT_REMAINDER).Should().BeTrue("the convertlet table rewrites % into MOD");
            CosmosFunctionCrossing.Rows.Where(row => row.Candidate == CosmosFunctionCrossing.Rename && row.Source.Split("; ").Contains(OperatorCrossingWriter.ByName))
                .Select(row => CosmosOperatorKey.OperatorOf(row.Key)!)
                .Where(op => OperatorImplementors.HasBody(op) == false && op is not SqlAggFunction && rewritten.containsKey(op) == false && subqueries.Contains(op.getKind()) == false
                    && CosmosOperatorKey.DeclaringFieldOf(op)?.StartsWith("CosmosOperators.", StringComparison.Ordinal) != true)
                .Select(CosmosOperatorKey.Of)
                .Should().BeEmpty("a rename is a function Calcite computes, lowers into one, or the service's own");
            CosmosFunctionCrossing.CandidatesOf(CosmosOperatorKey.Of(SqlStdOperatorTable.SUBSTRING)).Should().ContainSingle().Which.Functions.Should().Equal("SUBSTRING", "-");
            foreach (var (op, functions) in new (SqlOperator, string[])[] { (SqlStdOperatorTable.MINUS_DATE, ["DATETIMEDIFF"]), (SqlInternalOperators.MINUS_DATE2, ["DATETIMEADD", "-"]), (SqlStdOperatorTable.DATETIME_PLUS, ["DATETIMEADD"]) })
                CosmosFunctionCrossing.CandidatesOf(CosmosOperatorKey.Of(op)).Should().ContainSingle().Which.Should().Match<CosmosFunctionCrossing.Row>(
                    row => row.Candidate == CosmosFunctionCrossing.StoredFormRewrite && row.Functions.SequenceEqual(functions));
            foreach (var op in new SqlOperator[] { SqlStdOperatorTable.ARRAY_VALUE_CONSTRUCTOR, SqlLibraryOperators.ARRAY })
                CosmosFunctionCrossing.CandidatesOf(CosmosOperatorKey.Of(op)).Should().ContainSingle().Which.Functions.Should().Equal("[array]");
            CosmosFunctionCrossing.CandidatesOf(CosmosOperatorKey.Of(SqlLibraryOperators.EXISTS)).Should().ContainSingle().Which.Functions.Should().Equal("EXISTS", "FROM ... IN");

            CosmosFunctionCrossing.CandidatesOf(CosmosOperatorKey.Of(SqlLibraryOperators.LOG)).Should().ContainSingle().Which.Candidate.Should().Be(CosmosFunctionCrossing.Rename);
            CosmosFunctionCrossing.CandidatesOf(CosmosOperatorKey.Of(SqlLibraryOperators.LOG_MYSQL)).Should().ContainSingle().Which.Should().Match<CosmosFunctionCrossing.Row>(
                row => row.Candidate == CosmosFunctionCrossing.Shape && row.Template == "LOG_MYSQL($0) -> LOG($0); LOG_MYSQL($0, $1) -> LOG($1, $0)");
            CosmosFunctionCrossing.CandidatesOf(CosmosOperatorKey.Of(SqlLibraryOperators.LOG_POSTGRES)).Should().ContainSingle().Which.Should().Match<CosmosFunctionCrossing.Row>(
                row => row.Candidate == CosmosFunctionCrossing.Shape && row.Template == "LOG_POSTGRES($0) -> LOG($0, 10); LOG_POSTGRES($0, $1) -> LOG($1, $0)");

            // What Calcite computes, over 100 and 8: BigQuery's LOG as the service's, MySQL's with the base first,
            // PostgreSQL's one operand in base 10.
            static object?[] Computed(string fun, string expression)
            {
                using var connection = MaterialisedTable.Open(fun);
                return MaterialisedTable.Of(org.apache.calcite.sql.type.SqlTypeName.DOUBLE, ["100", "8"]).Values(connection, expression);
            }

            Computed("bigquery", "ROUND(LOG(\"v\", 2), 9)").Should().Equal(6.643856190, 3.0);
            Computed("mysql", "ROUND(LOG(2, \"v\"), 9)").Should().Equal(6.643856190, 3.0);
            Computed("mysql", "ROUND(LOG(\"v\"), 9)").Should().Equal(4.605170186, 2.079441542);
            Computed("postgresql", "ROUND(LOG(\"v\"), 9)").Should().Equal(2.0, 0.903089987);
            Computed("postgresql", "ROUND(LOG(2, \"v\"), 9)").Should().Equal(6.643856190, 3.0);
            using (var connection = MaterialisedTable.Open())
                MaterialisedTable.Of(org.apache.calcite.sql.type.SqlTypeName.VARCHAR, ["\"abc\""]).Values(connection, "SUBSTRING(\"v\" FROM 1 FOR 2)").Should().Equal("ab");

            CosmosFunctionCrossing.Rows.Where(row => row.Source.StartsWith("meaning", StringComparison.Ordinal)).Should().NotBeEmpty()
                .And.OnlyContain(row => row.Candidate != CosmosFunctionCrossing.Rename && row.Reason.StartsWith(OperatorCrossingWriter.Unreviewed, StringComparison.Ordinal));
        }

        /// <summary>
        /// Each caveat the crossing records says where its form holds, pinned here beside what Calcite computes in
        /// process at the running build: its integer arithmetic wraps on overflow, and raises under BigQuery's
        /// conformance, which plans the checked operators; a quotient of two integers truncates, and raises at a
        /// division by zero and at the least value divided by -1; <c>FLOOR</c> and <c>CEIL</c> also round a datetime;
        /// and Spark's <c>REVERSE</c> also binds an array's reversal. And each part the reviews found of the registry's
        /// rows and the published pages is carried by each row of its operators that names its form, and names the row
        /// or page that records the service's side, or is one whose Calcite side alone this test witnesses: a
        /// <c>BIGINT</c>'s bitwise operators and shifts in 64 bits, a shift by a negative count the other way, a
        /// remainder of a zero divisor raising and of decimals exact, an infinity or NaN where the service fails, the
        /// trims of a space alone, the concatenations that read a null as the empty string, a <c>CONCAT</c> or
        /// <c>ARRAY_CONCAT</c> of one operand, and the rest each part names. The casts' and the package's GeoJSON
        /// conversions' writes of the operand itself say where nothing is converted, as a cast parses or renders and
        /// the package parses GeoJSON text and writes a crs member. The geography forms say where they hold, the
        /// package reading a polygon's ring as the smaller region and judging validity its own way. A caveat's absence
        /// claims nothing, so nothing here asks a row the reviews left without one to have one.
        /// </summary>
        [Fact]
        public void AFormOverPartOfItsOperatorsOperandsSaysWhere()
        {
            static System.Data.Common.DbConnection Open(string? conformance)
            {
                var builder = new Apache.Calcite.Data.CalciteConnectionStringBuilder();
                if (conformance is not null)
                    builder.Conformance = conformance;

                var connection = new Apache.Calcite.Data.CalciteConnection(builder.ConnectionString);
                connection.Open();
                return connection;
            }

            static object?[] Computed(string? conformance, string expression)
            {
                using var connection = Open(conformance);
                return MaterialisedTable.Of(org.apache.calcite.sql.type.SqlTypeName.INTEGER, ["2147483647", "7", "-2147483648"]).Values(connection, expression);
            }

            Computed(null, "\"v\" + 1").Should().Equal(int.MinValue, 8, int.MinValue + 1);
            Computed(null, "\"v\" * 2").Should().Equal(-2, 14, 0);
            Computed(null, "-\"v\"").Should().Equal(-int.MaxValue, -7, int.MinValue);
            Computed("BIG_QUERY", "\"v\" + 1")[0].Should().BeAssignableTo<Exception>().Which.Message.Should().Contain("overflow");
            Computed("BIG_QUERY", "\"v\" * 2").Where(value => value is Exception).Should().HaveCount(2);
            foreach (var conformance in new string?[] { null, "BIG_QUERY" })
            {
                Computed(conformance, "\"v\" / 2")[1].Should().Be(3);
                Computed(conformance, "\"v\" / -1")[2].Should().BeAssignableTo<Exception>();
                Computed(conformance, "\"v\" / 0").Should().AllBeAssignableTo<Exception>();
            }

            using (var connection = Open(null))
                MaterialisedTable.Of(org.apache.calcite.sql.type.SqlTypeName.INTEGER, ["1"]).Values(connection, "CAST(FLOOR(TIMESTAMP '2024-01-01 12:34:56' TO HOUR) AS VARCHAR)").Should().Equal("2024-01-01 12:00:00");
            OperatorImplementors.MethodsOf(SqlLibraryOperators.REVERSE_SPARK).Should().Contain(method => method.EndsWith(".reverse(java.util.List)", StringComparison.Ordinal));

            string Reason(SqlOperator op, string function) =>
                CosmosFunctionCrossing.CandidatesOf(CosmosOperatorKey.Of(op)).Should().ContainSingle(row => row.Functions.SequenceEqual(new[] { function })).Which.Reason;

            foreach (var (op, function) in new (SqlOperator, string)[] { (SqlStdOperatorTable.PLUS, "+"), (SqlStdOperatorTable.MINUS, "-"), (SqlStdOperatorTable.UNARY_MINUS, "-"), (SqlStdOperatorTable.MULTIPLY, "*"), (SqlStdOperatorTable.PLUS, "INTADD"), (SqlStdOperatorTable.MINUS, "INTSUB"), (SqlStdOperatorTable.MULTIPLY, "INTMUL") })
                Reason(op, function).Should().Contain("wraps on overflow");
            foreach (var (op, function) in new (SqlOperator, string)[] { (SqlStdOperatorTable.CHECKED_PLUS, "+"), (SqlStdOperatorTable.CHECKED_MINUS, "-"), (SqlStdOperatorTable.CHECKED_UNARY_MINUS, "-"), (SqlStdOperatorTable.CHECKED_MULTIPLY, "*") })
                Reason(op, function).Should().Contain("raises on overflow");
            Reason(SqlStdOperatorTable.DIVIDE, "/").Should().Contain("truncates");
            foreach (var op in new SqlOperator[] { SqlStdOperatorTable.DIVIDE, SqlStdOperatorTable.DIVIDE_INTEGER, SqlStdOperatorTable.CHECKED_DIVIDE, SqlStdOperatorTable.CHECKED_DIVIDE_INTEGER })
                Reason(op, "INTDIV").Should().Contain("Calcite raises");
            foreach (var (op, function) in new (SqlOperator, string)[] { (SqlStdOperatorTable.FLOOR, "FLOOR"), (SqlLibraryOperators.FLOOR_BIG_QUERY, "FLOOR"), (SqlStdOperatorTable.CEIL, "CEILING"), (SqlLibraryOperators.CEIL_BIG_QUERY, "CEILING") })
                Reason(op, function).Should().Contain("only over a number");
            Reason(SqlLibraryOperators.REVERSE_SPARK, "REVERSE").Should().Contain("only over a string");
            Reason(SqlStdOperatorTable.LIKE, "LIKE").Should().Contain("only over a pattern that holds no [: the service reads [...] as a range of characters");
            Reason(SqlStdOperatorTable.COALESCE, "??").Should().Contain("only where $0 is never null").And.Contain("unmeasured");

            // What Calcite computes where each part's form parts from it.
            static object?[] Over(string? fun, org.apache.calcite.sql.type.SqlTypeName type, string?[] values, string expression)
            {
                using var connection = MaterialisedTable.Open(fun);
                return MaterialisedTable.Of(type, values).Values(connection, expression);
            }

            var integer = org.apache.calcite.sql.type.SqlTypeName.INTEGER;
            var bigint = org.apache.calcite.sql.type.SqlTypeName.BIGINT;
            var real = org.apache.calcite.sql.type.SqlTypeName.DOUBLE;
            var exact = org.apache.calcite.sql.type.SqlTypeName.DECIMAL;
            var text = org.apache.calcite.sql.type.SqlTypeName.VARCHAR;
            Over(null, bigint, ["4294967296"], "\"v\" & \"v\"").Should().Equal(4294967296L);
            Over(null, bigint, ["4294967296"], "\"v\" ^ 1").Should().Equal(4294967297L);
            Over(null, bigint, ["4294967296"], "BITAND(\"v\", \"v\")").Should().Equal(4294967296L);
            Over(null, bigint, ["4294967296"], "BITNOT(\"v\")").Should().Equal(-4294967297L);
            Over(null, bigint, ["1"], "\"v\" << 40").Should().Equal(1099511627776L);
            Over(null, bigint, ["1"], "LEFTSHIFT(\"v\", 40)").Should().Equal(1099511627776L);
            Over(null, integer, ["1"], "LEFTSHIFT(\"v\", 40)").Should().Equal(256);
            Over(null, integer, ["1"], "\"v\" << -1").Should().Equal(0);
            Over(null, integer, ["1"], "LEFTSHIFT(\"v\", -1)").Should().Equal(0);
            Over(null, integer, ["-8"], "\"v\" >> 1").Should().Equal(-4);
            Over(null, integer, ["-8"], "RIGHTSHIFT(\"v\", 1)").Should().Equal(-4);
            Over(null, integer, ["7"], "MOD(\"v\", 0)").Should().AllBeAssignableTo<Exception>();
            Over(null, bigint, ["9223372036854775807"], "MOD(\"v\", 2)").Should().Equal(1);
            Over(null, real, ["0.3"], "MOD(CAST(\"v\" AS DECIMAL(3, 1)), CAST(0.1 AS DECIMAL(3, 1)))").Should().Equal(0m);
            Over(null, exact, ["0.1"], "\"v\" + 0.2").Should().Equal(0.3m);
            Convert.ToDouble(Over(null, exact, ["2"], "\"v\" / 3").Single(), System.Globalization.CultureInfo.InvariantCulture).Should().NotBe(2.0 / 3.0);
            foreach (var expression in new[] { "\"v\" * 1e200 * 1e200", "\"v\" / 0", "EXP(\"v\" * 1000)", "POWER(10, \"v\" * 400)", "COT(\"v\" - 1)", "DEGREES(\"v\" * 1e308)" })
                Over(null, real, ["1"], expression).Should().Equal(double.PositiveInfinity);
            foreach (var expression in new[] { "ASIN(\"v\" + 1)", "ACOS(\"v\" + 1)", "SQRT(-\"v\")", "POWER(-\"v\", 0.5)" })
                Over(null, real, ["1"], expression).Single().Should().Be(double.NaN);
            foreach (var (fun, expression) in new (string?, string)[] { (null, "LN(\"v\")"), (null, "LOG10(\"v\")"), ("bigquery", "LOG(\"v\")"), ("bigquery", "LOG(\"v\", 10)") })
                Over(fun, real, ["0"], expression).Should().AllBeAssignableTo<Exception>();
            Over("mysql", real, ["0", "-1", "8"], "LOG(\"v\")").Should().SatisfyRespectively(zero => zero.Should().BeNull(), negative => negative.Should().BeNull(), eight => eight.Should().BeOfType<double>());
            Over("mysql", real, ["8"], "LOG(-2, \"v\")").Should().AllBeAssignableTo<Exception>();
            Over(null, integer, ["-2147483648"], "ABS(\"v\")").Should().Equal(int.MinValue);
            Over(null, real, ["2.75"], "TRUNCATE(\"v\", 1)").Should().Equal(2.7);
            Over(null, text, ["\"\\tab\\t\"", "\"\\u00a0ab\\u00a0\"", "\"  ab  \""], "CHAR_LENGTH(TRIM(\"v\"))").Should().Equal(4, 4, 2);
            foreach (var trim in new[] { "LTRIM", "RTRIM" })
                Over("postgresql", text, ["\"\\tab\\t\"", "\"\\u00a0ab\\u00a0\""], $"CHAR_LENGTH({trim}(\"v\"))").Should().Equal(4, 4);
            foreach (var fun in new[] { "postgresql", "mssql", "oracle" })
                Over(fun, text, ["\"abc\"", null], "CONCAT('x', \"v\")").Should().Equal("xabc", "x");
            Over("oracle", text, ["\"abc\"", null], "CONCAT(\"v\", \"v\")").Should().Equal(new object?[] { "abcabc", null });
            Over(null, text, ["\"a\\ud83d\\ude00b\""], "CHAR_LENGTH(\"v\")").Should().Equal(4);
            Over(null, text, ["\"abc\""], "SUBSTRING(\"v\" FROM 0 FOR 2)").Should().Equal("a");
            Over(null, text, ["\"abc\""], "SUBSTRING(\"v\" FROM 1 FOR -1)").Should().AllBeAssignableTo<Exception>();
            Over(null, text, ["\"stra\\u00dfe\""], "UPPER(\"v\")").Should().Equal("STRASSE");
            Over(null, text, ["\"\\u017f\""], "UPPER(\"v\")").Should().Equal("S");
            java.lang.Character.toUpperCase('\u017f').Should().Be('S');
            Over(null, text, ["\"abc\""], "REPLACE(\"v\", '', 'x')").Should().Equal("abc");
            Over(null, text, ["\"abcb\""], "POSITION('b' IN \"v\" FROM 3)").Should().Equal(4);
            Over("mysql", text, ["\"abc\""], "REPEAT(\"v\", -1)").Should().Equal("");
            Over(null, text, ["\"a\\nb\""], "\"v\" LIKE 'a_b'").Should().Equal(false);
            Over("bigquery", text, ["\"ABC\""], "CONTAINS_SUBSTR(\"v\", 'b')").Should().Equal(true);
            Over(null, text, ["\"x\"", "\"y\""], "'x' MEMBER OF CASE WHEN \"v\" = 'x' THEN MULTISET['x'] END").Should().SatisfyRespectively(held => held.Should().Be(true), none => none.Should().BeAssignableTo<Exception>());
            Reason(SqlStdOperatorTable.MEMBER_OF, "ARRAY_CONTAINS").Should().StartWith("only where $1 is an array");
            foreach (var expression in new[] { "\"v\" = CAST(NULL AS INTEGER)", "\"v\" <> CAST(NULL AS INTEGER)", "\"v\" <= CAST(NULL AS INTEGER)", "\"v\" IN (1, CAST(NULL AS INTEGER))" })
                Over(null, integer, [null, "3"], expression).Should().HaveCount(2).And.OnlyContain(value => value == null);
            Over(null, integer, ["2147483647", "1"], "SUM(\"v\") OVER ()").Should().Equal(int.MinValue, int.MinValue);
            Over(null, real, ["1.7e308", "1.7e308"], "SUM(\"v\") OVER ()").Should().Equal(double.PositiveInfinity, double.PositiveInfinity);
            Over(null, integer, ["1", "2"], "AVG(\"v\") OVER ()").Should().Equal(1, 1);
            Over("hive", integer, ["1"], "CARDINALITY(ARRAY_SLICE(ARRAY[1, 2, 3, 4], 1, 10))").Should().Equal(0);
            Over("hive", integer, ["1"], "CARDINALITY(ARRAY_SLICE(ARRAY[1, 2, 3, 4], -2, 2))").Should().AllBeAssignableTo<Exception>();
            Over("spark", integer, ["1"], "ARRAY_CONTAINS(ARRAY[1, CAST(NULL AS INTEGER)], CAST(NULL AS INTEGER))").Should().ContainSingle().Which.Should().BeNull();

            // Calcite takes and computes CONCAT and ARRAY_CONCAT over one operand, where the service takes two or more; and
            // TRUNC over two, where the service takes one.
            foreach (var fun in new[] { "mysql", "bigquery" })
                Over(fun, text, ["\"abc\""], "CONCAT('abc')").Should().Equal("abc");
            foreach (var fun in new[] { "postgresql", "mssql" })
                Over(fun, text, ["\"abc\"", null], "CONCAT(\"v\")").Should().Equal("abc", "");
            Over("bigquery", integer, ["1"], "CARDINALITY(ARRAY_CONCAT(ARRAY[\"v\", 2]))").Should().Equal(2);
            foreach (var (op, function) in new (SqlOperator, string)[] { (SqlLibraryOperators.CONCAT_FUNCTION, "CONCAT"), (SqlLibraryOperators.CONCAT_FUNCTION_WITH_NULL, "CONCAT"), (SqlLibraryOperators.ARRAY_CONCAT, "ARRAY_CONCAT") })
            {
                op.getOperandCountRange().getMin().Should().Be(1);
                Reason(op, function).Should().StartWith($"with two operands or more: the service's {function} takes two or more (query/{function.ToLowerInvariant().Replace('_', '-')}, 2025-11-21), where Calcite's also takes one");
            }

            foreach (var op in new SqlOperator[] { SqlStdOperatorTable.CONCAT, SqlLibraryOperators.CONCAT2 })
            {
                op.getOperandCountRange().getMin().Should().Be(2);
                Reason(op, "CONCAT").Should().NotContain("with two operands or more");
            }

            foreach (var op in new SqlOperator[] { SqlStdOperatorTable.TRUNCATE, SqlLibraryOperators.TRUNC_BIG_QUERY })
                Reason(op, "TRUNC").Should().StartWith("with one operand only: the service's TRUNC takes one (query/trunc, 2026-01-23), where Calcite's also truncates to a count of digits");

            // A cast of the accessor parses its rendering and a cast to text renders a value, where the value itself is
            // the operand; the package parses GeoJSON text into a shape, and writes a shape's text with a crs member.
            using (var connection = MaterialisedTable.Open(null))
            {
                var documents = MaterialisedTable.Of(["{\"b0\":\"true\"}", "{\"n0\":\" 42 \"}"]);
                documents.Values(connection, "CAST(JSON_VALUE(\"d\", '$.b0') AS BOOLEAN)")[0].Should().Be(true);
                documents.Values(connection, "CAST(JSON_VALUE(\"d\", '$.n0') AS INTEGER)")[1].Should().Be(42);
            }

            Over(null, org.apache.calcite.sql.type.SqlTypeName.ANY, ["42"], "CAST(\"v\" AS VARCHAR)").Should().Equal("42");
            const string point = "{\"type\":\"Point\",\"coordinates\":[1,2]}";
            GeographyFunctions.FromGeoJson(point).Should().NotBeNull();
            GeographyFunctions.AsGeoJson(GeographyFunctions.FromGeoJson(point)).Should().Contain("\"crs\"");

            // The package reads a clockwise ring as the smaller region it bounds, where the service reads its inverse, calls
            // a line between antipodal points valid, and raises on a ring not closed.
            var box = GeographyFunctions.FromGeoJson("{\"type\":\"Polygon\",\"coordinates\":[[[-10,20],[-10,40],[10,40],[10,20],[-10,20]]]}");
            var inside = GeographyFunctions.FromGeoJson("{\"type\":\"Point\",\"coordinates\":[0,30]}");
            GeographyFunctions.Within(inside, box)!.booleanValue().Should().BeTrue();
            GeographyFunctions.Intersects(inside, box)!.booleanValue().Should().BeTrue();
            GeographyFunctions.Distance(inside, box)!.doubleValue().Should().Be(0.0);
            GeographyFunctions.IsValid(GeographyFunctions.FromGeoJson("{\"type\":\"LineString\",\"coordinates\":[[0,0],[180,0]]}"))!.booleanValue().Should().BeTrue();
            FluentActions.Invoking(() => GeographyFunctions.FromGeoJson("{\"type\":\"Polygon\",\"coordinates\":[[[0,0],[10,0],[10,10],[0,10]]]}")).Should().Throw<Exception>();

            // Each part is carried by every row of its operators that names its form, a composition's too where it names no
            // operator, or, where it names no form, by every row of its operators that names no function, and names the row
            // or page that records the service's side, a page the published list cites; or its Calcite side alone is
            // witnessed above.
            var pages = CosmosFunctionCrossing.Published.Select(f => System.Text.RegularExpressions.Regex.Match(f.Reference, "^query/[a-z-]+").Value[6..])
                .Concat(CosmosFunctionCrossing.Published.Select(f => f.Name.ToLowerInvariant().Replace('_', '-'))).ToHashSet(StringComparer.Ordinal);
            var witnessedAlone = new[] { "ABS", "AVG", "ARRAY_CONTAINS", "CLR_ST_GEOG_ASGEOJSON" };
            foreach (var part in OperatorCrossingWriter.Parts)
            {
                (part.Function.Length > 0 || part.Operators is { Length: > 0 }).Should().BeTrue(part.Caveat);
                var label = part.Function.Length > 0 ? part.Function : part.Operators![0];
                var rows = CosmosFunctionCrossing.Rows.Where(row => row.Candidate != CosmosFunctionCrossing.None
                    && (part.Function.Length > 0 ? row.Functions.Contains(part.Function) : row.Functions.Count == 0)
                    && (part.Operators is null || row.Key.Length > 0 && part.Operators.Any(name => name.StartsWith('@') ? CosmosOperatorKey.DeclaringFieldOf(CosmosOperatorKey.OperatorOf(row.Key)) == name[1..] : CosmosOperatorKey.OperatorOf(row.Key).getName() == name))).ToList();
                rows.Should().NotBeEmpty(label).And.OnlyContain(row => row.Reason.Contains(part.Caveat), label);

                var grounds = System.Text.RegularExpressions.Regex.Matches(part.Caveat, @"\b(?:Service|Calcite)\.[A-Z][A-Za-z]+").Select(m => m.Value).ToList();
                var cited = System.Text.RegularExpressions.Regex.Matches(part.Caveat, @"query/([a-z-]+)").Select(m => m.Groups[1].Value).ToList();
                foreach (var id in grounds)
                    CosmosAxioms.All.Should().Contain(axiom => axiom.Id == id, label);
                cited.Should().OnlyContain(page => pages.Contains(page), label);
                (grounds.Count + cited.Count > 0 || witnessedAlone.Contains(label)).Should().BeTrue(label);
            }

            // The writes of the operand itself that stand for a conversion, each recorded with where it holds.
            string[] KeyReasons(string key) => [.. CosmosFunctionCrossing.CandidatesOf(key).Select(row => row.Reason)];
            foreach (var key in new[] { "CAST", "SAFE_CAST", "TRY_CAST" })
                KeyReasons(key).Should().ContainSingle().Which.Should().Contain("converts nothing").And.Contain("Calcite.CastToBooleanParses");
            KeyReasons("CLR_ST_GEOG_GEOMFROMGEOJSON").Should().ContainSingle().Which.Should().Contain("Service.DistanceOverANonShapeIsUndefined");
            KeyReasons("CLR_ST_GEOG_ASGEOJSON").Should().ContainSingle().Which.Should().Contain("crs member");
            foreach (var function in new[] { "ST_WITHIN", "ST_INTERSECTS", "ST_DISTANCE" })
                KeyReasons("CLR_" + function.Replace("ST_", "ST_GEOG_")).Should().ContainSingle().Which.Should().Contain("the smaller region on its left").And.Contain("query/" + function.ToLowerInvariant().Replace('_', '-'));
            KeyReasons("CLR_ST_GEOG_DWITHIN").Should().ContainSingle().Which.Should().StartWith("ST_DISTANCE only where each polygon is one ring");
            KeyReasons("CLR_ST_GEOG_ISVALID").Should().ContainSingle().Which.Should().Contain("Service.ValidityIsDefinedness");
            KeyReasons(CosmosOperatorKey.Of(SqlStdOperatorTable.NOT_EQUALS)).Should().ContainSingle().Which.Should().Contain("!= only where neither operand is null").And.Contain("Service.InequalityOverNullIsTrue");
            KeyReasons("POSITION").Should().ContainSingle().Which.Should().StartWith("two operands only");
            foreach (var (op, function) in new (SqlOperator, string)[] { (SqlStdOperatorTable.UPPER, "UPPER"), (SqlStdOperatorTable.LOWER, "LOWER") })
                Reason(op, function).Should().StartWith("only over a string whose cased letters are ASCII");

            string[] Reasons(SqlOperator op, params string[] functions) =>
                [.. CosmosFunctionCrossing.CandidatesOf(CosmosOperatorKey.Of(op)).Where(row => row.Functions.SequenceEqual(functions)).Select(row => row.Reason)];

            foreach (var op in new SqlOperator[] { SqlStdOperatorTable.BITAND_OPERATOR, SqlStdOperatorTable.BITXOR_OPERATOR })
                Reasons(op, op.getName()).Should().ContainSingle().Which.Should().Contain("32-bit signed integers");
            foreach (var op in new SqlOperator[] { SqlStdOperatorTable.BIT_LEFT_SHIFT, SqlStdOperatorTable.BIT_RIGHT_SHIFT })
                Reasons(op, op.getName()).Should().ContainSingle().Which.Should().Contain("the count from 0 to 31");
            foreach (var (op, functions) in new (SqlOperator, string[])[] { (SqlStdOperatorTable.BITAND, ["INTBITAND", "&"]), (SqlStdOperatorTable.BITOR, ["INTBITOR", "|"]), (SqlStdOperatorTable.BITXOR, ["INTBITXOR", "^"]), (SqlStdOperatorTable.LEFTSHIFT, ["INTBITLEFTSHIFT", "<<"]), (SqlStdOperatorTable.RIGHTSHIFT, ["INTBITRIGHTSHIFT", ">>", ">>>"]) })
                Reasons(op, functions).Should().ContainSingle().Which.Should().Contain(functions[0] + " only over integers").And.Contain(functions[1] + " only ").And.Contain("32-bit signed integers");
            Reasons(SqlStdOperatorTable.PERCENT_REMAINDER, "%").Should().ContainSingle().Which.Should().Contain("the divisor is not zero");
            Reasons(SqlStdOperatorTable.MOD, "%").Should().ContainSingle().Which.Should().Contain("the divisor is not zero");
            Reasons(SqlStdOperatorTable.MOD, "INTMOD").Should().ContainSingle().Which.Should().Contain("the divisor not zero");
            Reasons(SqlStdOperatorTable.DIVIDE, "/").Should().ContainSingle().Which.Should().Contain("the divisor is not zero and the result finite");
            foreach (var (op, function) in new (SqlOperator, string)[] { (SqlStdOperatorTable.PLUS, "+"), (SqlStdOperatorTable.MINUS, "-"), (SqlStdOperatorTable.MULTIPLY, "*"), (SqlStdOperatorTable.CHECKED_PLUS, "+"), (SqlStdOperatorTable.CHECKED_MINUS, "-"), (SqlStdOperatorTable.CHECKED_MULTIPLY, "*") })
                Reason(op, function).Should().Contain("over doubles, only where the result is finite");
            Reason(SqlStdOperatorTable.UNARY_MINUS, "-").Should().NotContain("over doubles");
            foreach (var (op, function) in new (SqlOperator, string)[] { (SqlLibraryOperators.LTRIM, "LTRIM"), (SqlLibraryOperators.RTRIM, "RTRIM"), (SqlStdOperatorTable.TRIM, "TRIM") })
                Reason(op, function).Should().Contain("Service.TrimRemovesWhiteSpace");
            Reasons(SqlStdOperatorTable.TRIM, "LTRIM", "RTRIM").Should().ContainSingle().Which.Should().StartWith("only where the character trimmed is U+0020");
            foreach (var op in new SqlOperator[] { SqlLibraryOperators.CONCAT_FUNCTION_WITH_NULL, SqlLibraryOperators.CONCAT2 })
                Reason(op, "CONCAT").Should().Contain("only where no operand is null");
            Reason(SqlLibraryOperators.CONCAT_FUNCTION, "CONCAT").Should().StartWith("with two operands or more").And.Contain("; on the emulator").And.NotContain("only where no operand is null");
        }

        /// <summary>
        /// A form says where it holds on the emulator too, which counts, cuts and matches a string as it stores it, U+0000
        /// and U+FDD0 two code points each, where Calcite reads what was written: every registry row measured on the
        /// emulator alone names the functions it records parting from Calcite's, and each row naming one cites it; and a
        /// row whose reason cites a registry row that records the emulator's side says where it holds there, but where
        /// that side already lies within the caveat.
        /// </summary>
        [Fact]
        public void AFormSaysWhereItHoldsOnTheEmulatorToo()
        {
            using (var connection = MaterialisedTable.Open(null))
            {
                var strings = MaterialisedTable.Of(org.apache.calcite.sql.type.SqlTypeName.VARCHAR, ["\"a\\u0000b\"", "\"x\\ufdd0\""]);
                strings.Values(connection, "CHAR_LENGTH(\"v\")").Should().Equal(3, 2);
                strings.Values(connection, "POSITION('b' IN \"v\")").Should().Equal(3, 0);
                strings.Values(connection, "\"v\" LIKE 'a_b'").Should().Equal(true, false);
                strings.Values(connection, "\"v\" LIKE '%1%'").Should().Equal(false, false);
                strings.Values(connection, "REPLACE(\"v\", '1', 'y')").Should().Equal("a\u0000b", "x\ufdd0");
            }

            var emulatorAlone = new Dictionary<string, string[]>
            {
                ["Service.EmulatorCountsTheStringItStores"] = ["LENGTH", "SUBSTRING", "LEFT", "RIGHT", "REVERSE", "INDEX_OF"],
                ["Service.EmulatorFailsANulMadeFromAPath"] = ["CONCAT", "REPLACE"],
                ["Service.EmulatorComparesTheSpellingItIsSent"] = ["ENDSWITH", "CONTAINS"],
                // It reads past U+0000 as Calcite does, where Azure stops, so the caveat that leaves U+0000 out holds there.
                ["Service.EmulatorContainsReadsPastNul"] = [],
                // It decodes a constant it returns, which the statement's spelling decides and no function.
                ["Service.EmulatorDecodesWhatItReturns"] = [],
                // A point read, no function.
                ["Service.EmulatorPointReadOfAnEscapedId"] = [],
            };
            CosmosAxioms.All.Where(axiom => axiom.MeasuredOn == CosmosAxiomTarget.Emulator).Select(axiom => axiom.Id).Should().BeEquivalentTo(emulatorAlone.Keys);
            foreach (var (id, functions) in emulatorAlone)
            {
                functions.Should().OnlyContain(function => CosmosFunctionCrossing.Published.Any(published => published.Name == function)
                    && CosmosFunctionCrossing.Rows.Any(row => row.Candidate != CosmosFunctionCrossing.None && row.Functions.Contains(function)), id);
                CosmosFunctionCrossing.Rows.Where(row => row.Candidate != CosmosFunctionCrossing.None && row.Functions.Intersect(functions).Any())
                    .Should().OnlyContain(row => row.Reason.Contains(id), id);
            }

            // Where the emulator's side lies within the caveat already.
            var within = new Dictionary<string, string>
            {
                ["Service.IntegerArithmeticIsExactWithinLong"] = "where the emulator parts from Azure, % of 2^63 - 1 by 2, it answers as Calcite does",
                ["Service.TrimRemovesWhiteSpace"] = "the emulator removes less only before EN20261123, and the caveat leaves no white space but U+0020 at a string's ends",
                ["Service.CaseMappingIsSimple"] = "the emulator maps more only before EN20261123, and beyond ASCII alone, which the caveat leaves out",
            };
            var records = CosmosAxioms.All.Where(axiom => axiom.Statement.Contains("emulator", StringComparison.OrdinalIgnoreCase)).Select(axiom => axiom.Id).ToHashSet(StringComparer.Ordinal);
            var citing = CosmosFunctionCrossing.Rows.Select(row => (Row: row, Ids: System.Text.RegularExpressions.Regex.Matches(row.Reason, @"\b(?:Service|Calcite)\.[A-Z][A-Za-z]+")
                .Select(m => m.Value).Where(records.Contains).ToList())).ToList();
            within.Keys.Where(id => records.Contains(id) == false || citing.Any(c => c.Ids.Contains(id)) == false).Should().BeEmpty();
            citing.Where(c => c.Ids.Except(within.Keys).Any()).Select(c => c.Row).Should().NotBeEmpty()
                .And.OnlyContain(row => row.Reason.Contains("on the emulator"));
        }

        /// <summary>
        /// The probe builds a datetime subtraction and an integer quotient as Calcite does, so that their frozen cells say
        /// what the translator writes for a call a plan carries: two datetimes typed as an interval, or a datetime and an
        /// interval, never the parse tree's three operands; and a quotient of two integers, never of doubles.
        /// </summary>
        [Fact]
        public void TheProbeBuildsADatetimeSubtractionAndAnIntegerQuotientAsCalciteDoes()
        {
            var probe = new OperatorProbe();
            static List<RexNode> Operands(RexNode call) => [.. Enumerable.Range(0, ((RexCall)call).getOperands().size()).Select(i => (RexNode)((RexCall)call).getOperands().get(i))];
            static bool Datetime(RexNode node) => org.apache.calcite.sql.type.SqlTypeUtil.isDatetime(node.getType());
            static bool Interval(RexNode node) => org.apache.calcite.sql.type.SqlTypeUtil.isInterval(node.getType());

            var minus = probe.Calls(SqlStdOperatorTable.MINUS_DATE);
            var minus2 = probe.Calls(SqlInternalOperators.MINUS_DATE2);
            var quotients = new SqlOperator[] { SqlStdOperatorTable.DIVIDE_INTEGER, SqlStdOperatorTable.CHECKED_DIVIDE_INTEGER }.SelectMany(probe.Calls).ToList();

            new[] { minus, minus2, quotients }.Should().OnlyContain(calls => calls.Count > 0);
            minus.Where(call => (Interval(call) && Operands(call).Count == 2 && Operands(call).All(Datetime)) == false).Should().BeEmpty();
            minus2.Where(call => (Operands(call).Count == 2 && Datetime(Operands(call)[0]) && Interval(Operands(call)[1])) == false).Should().BeEmpty();
            quotients.Where(call => Operands(call).All(operand => org.apache.calcite.sql.type.SqlTypeUtil.isIntType(operand.getType())) == false).Should().BeEmpty();

            CosmosFunctionCrossing.Rows.Where(row => row.Today.Contains("operand(s), found")).Should().BeEmpty("no frozen cell is of a call whose arity its operator refuses");
            CosmosFunctionCrossing.CandidatesOf(CosmosOperatorKey.Of(SqlStdOperatorTable.DIVIDE_INTEGER)).Should().OnlyContain(row => row.Today.StartsWith("refuses: A division typed 'INTEGER'"));
            CosmosFunctionCrossing.CandidatesOf(CosmosOperatorKey.Of(SqlStdOperatorTable.MINUS_DATE)).Should().ContainSingle().Which.Should().Match<CosmosFunctionCrossing.Row>(
                row => row.Candidate == CosmosFunctionCrossing.StoredFormRewrite && row.Functions.SequenceEqual(new[] { "DATETIMEDIFF" }));
        }

        /// <summary>
        /// A geography function the service computes as GeoJSON has its shape, with the caveat under which it holds: a
        /// point's ordinate read from its coordinates, and a point or a line written as the object.
        /// </summary>
        [Fact]
        public void AGeographyFunctionTheServiceComputesAsGeoJsonHasItsShape()
        {
            static string Line(int count) => "{\"type\": \"LineString\", \"coordinates\": [" + string.Join(", ", Enumerable.Range(0, count).Select(i => $"${i}.coordinates")) + "]}";
            var shapes = new (SqlOperator Operator, string Template)[]
            {
                (global::Apache.Calcite.Geography.Sql.GeographyOperatorTable.ClrStGeogX, "$0.coordinates[0]"),
                (global::Apache.Calcite.Geography.Sql.GeographyOperatorTable.ClrStGeogY, "$0.coordinates[1]"),
                (global::Apache.Calcite.Geography.Sql.GeographyOperatorTable.ClrStGeogZ, "$0.coordinates[2]"),
                (global::Apache.Calcite.Geography.Sql.GeographyOperatorTable.ClrStGeogPoint, "{\"type\": \"Point\", \"coordinates\": [$0, $1]}"),
                (global::Apache.Calcite.Geography.Sql.GeographyOperatorTable.ClrStGeogMakePoint, "{\"type\": \"Point\", \"coordinates\": [$0, $1]}"),
                (global::Apache.Calcite.Geography.Sql.GeographyOperatorTable.ClrStGeogPoint3D, "{\"type\": \"Point\", \"coordinates\": [$0, $1, $2]}"),
                (global::Apache.Calcite.Geography.Sql.GeographyOperatorTable.ClrStGeogMakePoint3D, "{\"type\": \"Point\", \"coordinates\": [$0, $1, $2]}"),
                (global::Apache.Calcite.Geography.Sql.GeographyOperatorTable.ClrStGeogMakeLine2, Line(2)),
                (global::Apache.Calcite.Geography.Sql.GeographyOperatorTable.ClrStGeogMakeLine3, Line(3)),
                (global::Apache.Calcite.Geography.Sql.GeographyOperatorTable.ClrStGeogMakeLine4, Line(4)),
                (global::Apache.Calcite.Geography.Sql.GeographyOperatorTable.ClrStGeogMakeLine5, Line(5)),
                (global::Apache.Calcite.Geography.Sql.GeographyOperatorTable.ClrStGeogMakeLine6, Line(6)),
            };

            shapes.Where(shape => CosmosFunctionCrossing.CandidatesOf(CosmosOperatorKey.Of(shape.Operator)) is var rows
                    && rows.Any(row => row.Candidate == CosmosFunctionCrossing.Shape && row.Template == shape.Template && row.Reason.StartsWith("only where", StringComparison.Ordinal) && row.Closer == "PR 7") == false)
                .Select(shape => CosmosOperatorKey.Of(shape.Operator))
                .Should().BeEmpty();
        }

        /// <summary>A key's Cosmos form has one row, so that one form is measured by one pull request under one kind.</summary>
        [Fact]
        public void EachCosmosFormOfAKeyHasOneRow()
        {
            CosmosFunctionCrossing.Rows.Where(row => row.Key.Length > 0 && row.Candidate != CosmosFunctionCrossing.None)
                .GroupBy(row => row.Key + " " + string.Join(", ", row.Functions), StringComparer.Ordinal)
                .Where(form => form.Count() > 1)
                .Select(form => $"{form.Key}: {string.Join("; ", form.Select(row => $"{row.Candidate} {row.Closer} ({row.Source})"))}")
                .Should().BeEmpty();
        }

        /// <summary>
        /// Calcite's planar <c>ST_*</c> surface, whose names the service's geodesic functions share, has no candidate: the
        /// keys of a published name read "none" with a different geometry under one name as their reason and the first
        /// enumeration's planar surface as their source.
        /// </summary>
        [Fact]
        public void APlanarSpatialKeyHasNoCandidate()
        {
            var published = CosmosFunctionCrossing.Published.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

            CosmosFunctionCrossing.Rows.Where(row => row.Candidate != CosmosFunctionCrossing.None && Planar(row.Key)).Select(row => row.Key).Should().BeEmpty();
            var named = CosmosFunctionCrossing.Rows.Where(row => Planar(row.Key) && published.Contains(CosmosOperatorKey.NameOf(row.Key))).ToList();
            named.Select(row => row.Key).Should().BeEquivalentTo("ST_AREA", "ST_DISTANCE", "ST_INTERSECTS", "ST_ISVALID", "ST_WITHIN");
            named.Should().OnlyContain(row => row.Reason.Contains("different geometry") && row.Source == OperatorCrossingWriter.PlanarSurface);
        }

        /// <summary>
        /// A "none" of a family the first enumeration found no Cosmos form for, the <c>SAFE_</c> arithmetic, the
        /// <c>MAP_*</c> family and the planar <c>ST_*</c> surface, names the family as its source.
        /// </summary>
        [Fact]
        public void ANoneOfAFamilyWithNoCosmosFormNamesIt()
        {
            var families = new (Func<string, bool> Holds, string Family)[]
            {
                (name => name is "SAFE_ADD" or "SAFE_SUBTRACT" or "SAFE_MULTIPLY" or "SAFE_DIVIDE" or "SAFE_NEGATE", OperatorCrossingWriter.SafeArithmetic),
                (name => name.StartsWith("MAP_", StringComparison.Ordinal), OperatorCrossingWriter.MapFamily),
                (name => name.StartsWith("ST_", StringComparison.Ordinal), OperatorCrossingWriter.PlanarSurface),
            };

            foreach (var (holds, family) in families)
                CosmosFunctionCrossing.Rows.Where(row => row.Candidate == CosmosFunctionCrossing.None && holds(CosmosOperatorKey.NameOf(row.Key)) && (family != OperatorCrossingWriter.PlanarSurface || Planar(row.Key)))
                    .Should().NotBeEmpty().And.OnlyContain(row => row.Source == family, "the first enumeration found no Cosmos form for the family");
        }

        /// <summary>Whether a key is of Calcite's planar <c>ST_*</c> surface: a spatial name, and not one of Calcite's own geography functions.</summary>
        static bool Planar(string key) =>
            CosmosOperatorKey.NameOf(key).StartsWith("ST_", StringComparison.Ordinal) && (CosmosOperatorKey.OperatorOf(key) is not { } op || OperatorCrossingWriter.IsCalcitesGeography(op) == false);

        /// <summary>
        /// Calcite's own geography functions, which its spatial library declares beside the planar ones under their names,
        /// are not the planar surface: no row of theirs carries the planar verdict or source. A geography's type is
        /// the name GeoJSON gives it in capitals, which Calcite computes in process at the running build for each of GeoJSON's
        /// seven, so its candidate reads the GeoJSON object's <c>type</c>.
        /// </summary>
        [Fact]
        public void CalcitesGeographyIsNotThePlanarSurface()
        {
            var geography = CosmosOperatorUniverse.All.Where(OperatorCrossingWriter.IsCalcitesGeography).ToList();
            geography.Select(op => op.getName()).Should().Contain(["ST_GEOMETRYTYPE", "ST_ISEMPTY"]);
            geography.SelectMany(op => CosmosFunctionCrossing.CandidatesOf(CosmosOperatorKey.Of(op)))
                .Should().NotBeEmpty().And.OnlyContain(row => row.Source.Contains(OperatorCrossingWriter.PlanarSurface) == false && row.Reason.Contains("different geometry") == false);
            CosmosFunctionCrossing.CandidatesOf(CosmosOperatorKey.Of(geography.Single(op => op.getName() == "ST_GEOMETRYTYPE"))).Should().ContainSingle().Which.Should().Match<CosmosFunctionCrossing.Row>(
                row => row.Candidate == CosmosFunctionCrossing.Shape && row.Template == "UPPER($0.type)" && row.Closer == "PR 7");

            var value = java.lang.Class.forName("org.apache.calcite.runtime.GeographyValue");
            var make = value.getConstructor(java.lang.Class.forName("org.locationtech.jts.geom.Geometry"));
            var type = value.getMethod("geometryType", value);
            var reader = new org.locationtech.jts.io.WKTReader();
            foreach (var (geoJson, wkt) in new[] { ("Point", "POINT (1 2)"), ("LineString", "LINESTRING (0 0, 1 1)"), ("Polygon", "POLYGON ((0 0, 1 0, 1 1, 0 0))"), ("MultiPoint", "MULTIPOINT ((0 0), (1 1))"), ("MultiLineString", "MULTILINESTRING ((0 0, 1 1), (2 2, 3 3))"), ("MultiPolygon", "MULTIPOLYGON (((0 0, 1 0, 1 1, 0 0)))"), ("GeometryCollection", "GEOMETRYCOLLECTION (POINT (1 2))") })
                ((string)type.invoke(null, [make.newInstance([reader.read(wkt)])])).Should().Be(geoJson.ToUpperInvariant(), "Calcite names a geography's type as GeoJSON does, in capitals");
        }

        /// <summary>
        /// A write that is one of the call's own operands is the value itself, and one that binds the call's value a bound
        /// value, never a property access or "none"; and the plain forms the review finds carry their caveats as reasons.
        /// </summary>
        [Fact]
        public void AWriteOfAnOperandOrABoundValueIsAKindOfItsOwn()
        {
            foreach (var key in new[] { "CAST", "SAFE_CAST", "TRY_CAST", "CLR_FT_PHRASE", "CLR_ST_GEOG_GEOMFROMGEOJSON", "CLR_ST_GEOG_ASGEOJSON" })
                CosmosFunctionCrossing.CandidatesOf(key).Should().ContainSingle().Which.Should().Match<CosmosFunctionCrossing.Row>(
                    row => row.Candidate == CosmosFunctionCrossing.ValueItself && row.Functions.Count == 0 && row.Template == "$0", "{0} is written as its operand", key);
            CosmosFunctionCrossing.CandidatesOf("CLR_FT_FUZZY").Should().ContainSingle().Which.Should().Match<CosmosFunctionCrossing.Row>(
                row => row.Candidate == CosmosFunctionCrossing.BoundValue && row.Functions.SequenceEqual(new[] { "{object}" }));
            CosmosFunctionCrossing.Rows.Where(row => row.Candidate == CosmosFunctionCrossing.Rename).Should().NotContain(row => row.Functions.Contains(".property"));

            foreach (var (key, functions) in new[] { ("JSON_EXISTS", "IS_DEFINED"), ("IS NOT DISTINCT FROM", "="), ("IS DISTINCT FROM", "NOT, =") })
                CosmosFunctionCrossing.CandidatesOf(key).Should().Contain(row => row.Candidate == CosmosFunctionCrossing.Shape && string.Join(", ", row.Functions) == functions && row.Reason.Length > 0 && row.Closer == "PR 7");
        }

        /// <summary>
        /// <c>UNNEST</c> has a row for each form <c>CosmosUnnestRule</c> reads: the inner traversal's candidate, the left
        /// traversal's, and the traversal with ordinality's "none" with its reason; and none names the membership keyword.
        /// </summary>
        [Fact]
        public void UnnestHasARowForEachFormTheTraversalReads()
        {
            var rows = CosmosFunctionCrossing.CandidatesOf(CosmosOperatorKey.Of(SqlStdOperatorTable.UNNEST));

            rows.Select(row => (row.Template.Split(':')[0], row.Candidate, row.Closer)).Should().Equal(
                ("inner", CosmosFunctionCrossing.Shape, "PR 6"),
                ("left", CosmosFunctionCrossing.Shape, "PR 7"),
                ("with ordinality", CosmosFunctionCrossing.None, ""));
            rows[2].Reason.Should().Be("Cosmos has no way to surface an element's position");
            rows.Should().NotContain(row => row.Functions.Contains("IN"));
        }

        /// <summary>
        /// Each candidate row names exactly one of the pull requests that measure candidates, and each "none" row none,
        /// with its reason; every row's candidate is one of the kinds the crossing gives.
        /// </summary>
        [Fact]
        public void EveryCandidateRowNamesAClosingPullRequest()
        {
            var kinds = new[] { CosmosFunctionCrossing.Rename, CosmosFunctionCrossing.Shape, CosmosFunctionCrossing.Rewrite, CosmosFunctionCrossing.StoredFormRewrite, CosmosFunctionCrossing.ValueItself, CosmosFunctionCrossing.BoundValue, CosmosFunctionCrossing.Composition, CosmosFunctionCrossing.None };

            CosmosFunctionCrossing.Rows.Should().NotBeEmpty();
            CosmosFunctionCrossing.Rows.Where(row => kinds.Contains(row.Candidate) == false).Should().BeEmpty();
            CosmosFunctionCrossing.Rows.Where(row => row.Candidate != CosmosFunctionCrossing.None && CosmosFunctionCrossing.Closers.Contains(CosmosFunctionCrossing.ClosedBy(row)) == false)
                .Select(row => $"{row.Key} {row.Candidate} {string.Join(", ", row.Functions)}: '{row.Closer}'")
                .Should().BeEmpty("a candidate is measured by one of the pull requests that close candidates");
            CosmosFunctionCrossing.Rows.Where(row => row.Candidate == CosmosFunctionCrossing.None && (row.Closer.Length > 0 || row.Reason.Length == 0))
                .Select(row => row.Key)
                .Should().BeEmpty("a key with no candidate gives its reason and is closed by none");
            CosmosFunctionCrossing.Compositions.Should().OnlyContain(row => row.Key.Length == 0 && row.Template.Length > 0);
        }

        const string Header = "key\tsources\tdeclaring_field\tclass";

        /// <summary>The universe as lines: each operator's key, its sources, its declaring field and its class.</summary>
        static List<string> Listing() =>
        [
            .. CosmosOperatorUniverse.All.Select(op => string.Join('\t',
                CosmosOperatorKey.Of(op),
                string.Join(",", CosmosOperatorUniverse.SourcesOf(op)),
                CosmosOperatorKey.DeclaringFieldOf(op) ?? "",
                op.getClass().getName()))
        ];

        /// <summary>The universe recorded in <c>operator-universe.tsv</c>, past its header.</summary>
        static List<string> Recorded()
        {
            using var stream = typeof(CosmosOperatorUniverseTests).Assembly.GetManifestResourceStream("Coverage/operator-universe.tsv")
                ?? throw new InvalidOperationException("The tests carry no Coverage/operator-universe.tsv.");
            using var reader = new StreamReader(stream);
            reader.ReadLine().Should().Be(Header);

            var lines = new List<string>();
            for (var line = reader.ReadLine(); line is not null; line = reader.ReadLine())
                if (line.Length > 0)
                    lines.Add(line);

            return lines;
        }

        /// <summary>A function wrapped as Calcite wraps a schema's function when a call names it: the catalog reader's operator for it.</summary>
        static SqlOperator Wrap(string name, org.apache.calcite.schema.Function function)
        {
            var root = CalciteSchema.createRootSchema(false, false);
            root.plus().add(name, function);

            var reader = new CalciteCatalogReader(root, java.util.Collections.emptyList(), new JavaTypeFactoryImpl(), new org.apache.calcite.config.CalciteConnectionConfigImpl(new java.util.Properties()));
            var list = reader.getOperatorList();
            for (var i = 0; i < list.size(); i++)
                if (list.get(i) is SqlOperator wrapping && ReferenceEquals(FunctionOf(wrapping), function))
                    return wrapping;

            throw new InvalidOperationException($"The catalog reader wraps no function {name}.");
        }

        /// <summary>The function an operator wraps, as Calcite wraps a schema's scalar or aggregate function; none for any other.</summary>
        static object? FunctionOf(SqlOperator op) => op switch
        {
            SqlUserDefinedFunction scalar => scalar.getFunction(),
            SqlUserDefinedAggFunction aggregate => aggregate.function,
            _ => null,
        };

        /// <summary>
        /// The calls of a statement as a connection converts it, over a root the given action declares functions on and with
        /// the function libraries <paramref name="fun"/> names: every call of every expression of the converted plan,
        /// outermost first.
        /// </summary>
        static List<RexCall> Converted(Action<org.apache.calcite.schema.SchemaPlus> declare, string sql, string? fun = null)
        {
            var builder = new Apache.Calcite.Data.CalciteConnectionStringBuilder { CaseSensitive = true };
            if (fun is not null)
                builder.Fun = fun;

            var connectionString = builder.ConnectionString;
            using var connection = new Apache.Calcite.Data.CalciteDataSourceBuilder(connectionString).ConfigureRootSchema(declare).Build().CreateConnection();
            connection.Open();

            var plans = new List<RelNode>();
            using (org.apache.calcite.runtime.Hook.CONVERTED.addThread(new Capture(plans)))
            {
                using var command = connection.CreateCommand();
                command.CommandText = "EXPLAIN PLAN FOR " + sql;
                command.ExecuteScalar();
            }

            plans.Should().NotBeEmpty("the connection converted the statement");
            return CallsOf(plans[0]);
        }

        /// <summary>Every call of every expression of a plan's projections and filters, outermost first.</summary>
        static List<RexCall> CallsOf(RelNode plan)
        {
            var calls = new List<RexCall>();
            void Walk(RexNode node)
            {
                if (node is not RexCall call)
                    return;

                calls.Add(call);
                foreach (var operand in call.getOperands().toArray().Cast<RexNode>())
                    Walk(operand);
            }

            void Visit(RelNode rel)
            {
                if (rel is Project project)
                    foreach (var expression in project.getProjects().toArray().Cast<RexNode>())
                        Walk(expression);
                if (rel is Filter filter)
                    Walk(filter.getCondition());
                foreach (var input in rel.getInputs().toArray().Cast<RelNode>())
                    Visit(input);
            }

            Visit(plan);
            return calls;
        }

        /// <summary>
        /// The calls of a statement as a planner a host builds converts it, its validator chaining the standard table with
        /// another, over an empty root.
        /// </summary>
        static List<RexCall> Validated(SqlOperatorTable chained, string sql)
        {
            var types = new JavaTypeFactoryImpl();
            var reader = new CalciteCatalogReader(CalciteSchema.createRootSchema(false, false), java.util.Collections.emptyList(), types, new org.apache.calcite.config.CalciteConnectionConfigImpl(new java.util.Properties()));
            var validator = SqlValidatorUtil.newValidator(org.apache.calcite.sql.util.SqlOperatorTables.chain(SqlStdOperatorTable.instance(), chained), reader, types, SqlValidator.Config.DEFAULT);
            var validated = validator.validate(org.apache.calcite.sql.parser.SqlParser.create(sql).parseQuery());
            var planner = new org.apache.calcite.plan.volcano.VolcanoPlanner();
            planner.addRelTraitDef(org.apache.calcite.plan.ConventionTraitDef.INSTANCE);
            var cluster = org.apache.calcite.plan.RelOptCluster.create(planner, new RexBuilder(types));
            var rel = new org.apache.calcite.sql2rel.SqlToRelConverter(null, validator, reader, cluster, org.apache.calcite.sql2rel.StandardConvertletTable.INSTANCE, org.apache.calcite.sql2rel.SqlToRelConverter.config()).convertQuery(validated, false, true).rel;
            return CallsOf(rel);
        }

        /// <summary>Keeps each plan Calcite's conversion hook hands it.</summary>
        sealed class Capture(List<RelNode> plans) : java.util.function.Consumer
        {

            public void accept(object o)
            {
                if (o is RelNode rel)
                    plans.Add(rel);
            }

            public java.util.function.Consumer andThen(java.util.function.Consumer after) => throw new NotSupportedException();

        }

    }

}
