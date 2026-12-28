using System;
using System.Collections.Generic;
using System.Linq;

using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Sql;
using Apache.Calcite.Cosmos.Adapter.Tests.Coverage;
using Apache.Calcite.Cosmos.Facts;
using Apache.Calcite.Cosmos.Facts.Saturation;

using Eggnog;

using org.apache.calcite.jdbc;
using org.apache.calcite.rel.type;
using org.apache.calcite.rex;
using org.apache.calcite.sql.fun;
using org.apache.calcite.sql.type;

using static Apache.Calcite.Cosmos.Facts.Saturation.JsonValues;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Facts.Saturation
{

    /// <summary>
    /// Every reading the production loader builds (<see cref="CosmosPredicateLoader"/>), by the name the audits of what a
    /// reading keeps and where it raises ask it under: the loader run over a probe declaration whose fields are typed with
    /// each type the reader reads (<see cref="CosmosReadableTypes"/>), at a path and at an index of one, over each reading
    /// shape it writes (<see cref="Shapes"/>), each reading tested as a filter tests one. A reading is named by the facts
    /// graph's atom of it (<see cref="PredicateVocabularyTests.AtomsIn"/>), and a computed place as the rendering graph
    /// names one, <c>typed:</c> of its call's type (<c>RenderingBundle.Computed</c>), which no atom reads.
    /// </summary>
    /// <remarks>
    /// The shapes are one list, which a later reading shape joins, so a reading the loader comes to build through it is one
    /// the audits ask, or one they name as unchecked with the reason. A reading the loader builds over a statement's whole
    /// form alone is reached through the corpora (<see cref="ReadersOf"/>, <c>LoaderReadingsTests</c>).
    /// </remarks>
    internal static class LoaderReadings
    {

        /// <summary>The paths the declaration binds: a property, and an index of one.</summary>
        static readonly string[] Paths = ["$.a", "$.a[0]"];

        /// <summary>
        /// The reading shapes the loader writes, in order, each given what the shapes before it wrote of the type at the
        /// path: a field, read as typed and as text; the accessor, plain and <c>RETURNING</c> of the type, each typed nullable
        /// as Calcite types one, and the adapter's raw accessor (<see cref="CosmosOperators.RawAccessor"/>); <c>JSON_QUERY</c>,
        /// returning text and, as Calcite's validator writes one, an <c>ARRAY</c>; an item chain, over the raw accessor and
        /// over the field; a cast of each reading before it to each readable type, <c>ANY</c> among them; and a computed
        /// place, a call over each reading before it of a type the call takes, as Calcite's validator types one: a string
        /// function's over text, <c>+</c> over a number, and both over an <c>ANY</c>, which the validator passes to every family.
        /// </summary>
        public static readonly IReadOnlyList<Shape> Shapes =
        [
            new("a field", (d, type, path, _) => [d.Field(type, path, typed: true), d.Field(type, path, typed: false)]),
            new("the accessor", (d, type, path, _) => [d.Accessor(type, path), d.RawAccessor(path)]),
            new("JSON_QUERY", (d, _, path, _) => [d.Call(d.Sql(SqlTypeName.VARCHAR), SqlStdOperatorTable.JSON_QUERY, d.Doc, d.Rex.makeLiteral(path)), d.ArrayQuery(path)]),
            new("an item chain", (d, type, path, _) => [.. (path == "$.a"
                ? new[] { d.Item(d.RawAccessor("$"), d.Rex.makeLiteral("a")) }
                : [d.Item(d.RawAccessor("$.a"), d.Rex.makeExactLiteral(java.math.BigDecimal.ONE)), d.Item(d.Field(type, "$.a", typed: true), d.Rex.makeExactLiteral(java.math.BigDecimal.ONE))])
                .OfType<RexNode>()]),
            new("a cast to each type", (d, _, _, before) => [.. before.SelectMany(reading => CosmosReadableTypes.All.Select(d.Type).OfType<RelDataType>()
                .Select(target => d.Cast(target, reading)).OfType<RexNode>())]),
            new("a computed place", (d, _, _, before) => [.. before.SelectMany(reading => SqlTypeUtil.inCharFamily(reading.getType())
                ? new[] { d.Infer(SqlStdOperatorTable.UPPER, reading), d.Infer(SqlStdOperatorTable.CHAR_LENGTH, reading), d.Infer(SqlStdOperatorTable.CONCAT, reading, reading) }
                : SqlTypeUtil.isNumeric(reading.getType()) ? [d.Infer(SqlStdOperatorTable.PLUS, reading, reading)]
                : reading.getType()?.getSqlTypeName() == SqlTypeName.ANY ? [d.Infer(SqlStdOperatorTable.UPPER, reading), d.Infer(SqlStdOperatorTable.PLUS, reading, reading)] : []).OfType<RexNode>()]),
        ];

        /// <summary>
        /// A reading shape: its name, and what it writes of a type at a path, given what the shapes before it wrote there.
        /// </summary>
        public sealed record Shape(string Name, Func<Probe, RelDataType, string, IReadOnlyList<RexNode>, IEnumerable<RexNode>> Readings);

        /// <summary>
        /// The probe declaration: the document column, and a field at each path read as typed and one read as text, each
        /// typed by its reference; the loader reads every predicate over it as one statement's.
        /// </summary>
        public sealed class Probe
        {

            readonly JavaTypeFactoryImpl _types = new();

            public Probe()
            {
                Rex = new RexBuilder(_types);
                var c = CosmosPath.Root("c");
                Loading = new CosmosPredicateLoader.Loading([c, c.Property("a"), c.Property("a"), c.Property("a").Index(0), c.Property("a").Index(0)],
                    [CosmosReading.Typed, CosmosReading.Typed, CosmosReading.Text, CosmosReading.Typed, CosmosReading.Text], "c");
            }

            public RexBuilder Rex { get; }

            public CosmosPredicateLoader.Loading Loading { get; }

            /// <summary>The document column.</summary>
            public RexNode Doc => Rex.makeInputRef(Sql(SqlTypeName.VARCHAR), 0);

            public RelDataType Sql(SqlTypeName name) => _types.createSqlType(name);

            /// <summary>
            /// A nullable type of the name, a collection's of <c>ANY</c> and a map's from <c>VARCHAR</c>; <c>null</c> for one the
            /// type factory makes none of.
            /// </summary>
            public RelDataType? Type(SqlTypeName name)
            {
                try
                {
                    var any = Sql(SqlTypeName.ANY);
                    var made = name.getName() switch
                    {
                        "ARRAY" => _types.createArrayType(any, -1),
                        "MULTISET" => _types.createMultisetType(any, -1),
                        "MAP" => _types.createMapType(Sql(SqlTypeName.VARCHAR), any),
                        _ => Sql(name),
                    };
                    return _types.createTypeWithNullability(made, true);
                }
                catch (Exception)
                {
                    return null;
                }
            }

            /// <summary>The field at a path, read as typed or as text, of a type.</summary>
            public RexNode Field(RelDataType type, string path, bool typed) => Rex.makeInputRef(type, (path == "$.a" ? 1 : 3) + (typed ? 0 : 1));

            /// <summary><c>JSON_VALUE</c> of the document at a path, of a type: plain where it is a character type.</summary>
            public RexNode Accessor(RelDataType type, string path) => Call(type, SqlStdOperatorTable.JSON_VALUE, Doc, Rex.makeLiteral(path));

            /// <summary>The adapter's raw accessor of the document at a path, as the loader and the Rex builder write it.</summary>
            public RexNode RawAccessor(string path) => Call(Sql(SqlTypeName.ANY), CosmosOperators.RawAccessor, Doc, Rex.makeLiteral(path));

            /// <summary>
            /// <c>JSON_QUERY</c> of the document at a path <c>RETURNING VARCHAR ARRAY</c>, as Calcite's validator writes it: the
            /// plain five operands, the type alone saying what it returns.
            /// </summary>
            public RexNode ArrayQuery(string path) => Call(_types.createTypeWithNullability(_types.createArrayType(Sql(SqlTypeName.VARCHAR), -1), true), SqlStdOperatorTable.JSON_QUERY,
                Doc, Rex.makeLiteral(path), Rex.makeFlag(org.apache.calcite.sql.SqlJsonQueryWrapperBehavior.WITHOUT_ARRAY),
                Rex.makeFlag(org.apache.calcite.sql.SqlJsonQueryEmptyOrErrorBehavior.NULL), Rex.makeFlag(org.apache.calcite.sql.SqlJsonQueryEmptyOrErrorBehavior.NULL));

            /// <summary>A cast of a reading to a type, as Calcite writes one; <c>null</c> where it writes none.</summary>
            public RexNode? Cast(RelDataType type, RexNode reading)
            {
                try
                {
                    return type.getSqlTypeName() == SqlTypeName.ANY ? Rex.makeAbstractCast(type, reading, false) : Rex.makeCast(type, reading);
                }
                catch (Exception)
                {
                    return null;
                }
            }

            /// <summary><c>ITEM</c> of a value by a key or an index, its type Calcite's; <c>null</c> where Calcite types none.</summary>
            public RexNode? Item(RexNode over, RexNode key) => Infer(SqlStdOperatorTable.ITEM, over, key);

            public RexNode Call(RelDataType type, org.apache.calcite.sql.SqlOperator op, params RexNode[] operands) => Rex.makeCall(type, op, List(operands));

            /// <summary>A call typed as Calcite infers it; <c>null</c> where it infers no type over these operands.</summary>
            public RexNode? Infer(org.apache.calcite.sql.SqlOperator op, params RexNode[] operands)
            {
                try
                {
                    return Rex.makeCall(op, List(operands));
                }
                catch (Exception)
                {
                    return null;
                }
            }

            /// <summary>
            /// The predicates a filter tests a reading with: its null test, its comparison with a parameter of its type, with a
            /// string, a whole number, a fraction, a boolean and a boxed string, its membership among strings and among whole
            /// numbers, as a statement's <c>IN</c> is read once its <c>SEARCH</c> is expanded, <c>LIKE</c>, a type test and the
            /// presence test, and the reading itself where it is a truth value.
            /// </summary>
            public IEnumerable<RexNode> Tests(RexNode reading)
            {
                yield return Call(Sql(SqlTypeName.BOOLEAN), SqlStdOperatorTable.IS_NULL, reading);
                yield return Call(Sql(SqlTypeName.BOOLEAN), SqlStdOperatorTable.EQUALS, reading, Rex.makeDynamicParam(reading.getType(), 0));
                foreach (var operand in new RexNode[] { Rex.makeLiteral("x"), Rex.makeExactLiteral(new java.math.BigDecimal(30)), Rex.makeExactLiteral(new java.math.BigDecimal("2.5")),
                    Rex.makeLiteral(true), Rex.makeCast(_types.createTypeWithNullability(Sql(SqlTypeName.VARIANT), true), Rex.makeLiteral("x")) })
                    yield return Call(Sql(SqlTypeName.BOOLEAN), SqlStdOperatorTable.EQUALS, reading, operand);

                foreach (var points in new[] { new RexNode[] { Rex.makeLiteral("x"), Rex.makeLiteral("y") }, [Rex.makeExactLiteral(new java.math.BigDecimal(30)), Rex.makeExactLiteral(new java.math.BigDecimal(7))] })
                    yield return Call(Sql(SqlTypeName.BOOLEAN), SqlStdOperatorTable.OR, [.. points.Select(point => Call(Sql(SqlTypeName.BOOLEAN), SqlStdOperatorTable.EQUALS, reading, point))]);

                yield return Call(Sql(SqlTypeName.BOOLEAN), SqlStdOperatorTable.LIKE, reading, Rex.makeLiteral("x%"));
                yield return Call(Sql(SqlTypeName.BOOLEAN), CosmosOperators.IsString, reading);
                yield return Call(Sql(SqlTypeName.BOOLEAN), CosmosOperators.IsDefined, reading);
                if (reading.getType()?.getSqlTypeName() == SqlTypeName.BOOLEAN)
                    yield return reading;
            }

            static java.util.List List(RexNode[] nodes)
            {
                var list = new java.util.ArrayList();
                foreach (var node in nodes)
                    list.add(node);

                return list;
            }

        }

        /// <summary>
        /// Every predicate the loader reads over the probe declaration, each reading written once: two readings the loader
        /// reads as one value of one SQL type are one, since the loader reads a test of either alike.
        /// </summary>
        public static IReadOnlyList<SqlPredicate> Predicates() => _predicates.Value;

        static readonly Lazy<IReadOnlyList<SqlPredicate>> _predicates = new(() =>
        {
            var probe = new Probe();
            var types = CosmosReadableTypes.All.Select(name => (Name: name, Type: probe.Type(name))).ToList();
            if (types.Where(t => t.Type is null).Select(t => t.Name.getName()).ToList() is { Count: > 0 } unmade)
                throw new InvalidOperationException($"The type factory makes no {string.Join(", ", unmade)}, which the reader reads.");

            // Each shape over the readings the shapes before it wrote, of each type at each path, each reading kept once by
            // the value the loader reads it as and its SQL type. A reading the loader reads as no value is no operand of a
            // test, a cast or a call it reads either.
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var readings = new List<RexNode>();
            var written = types.SelectMany(t => Paths.Select(path => (t.Type!, Path: path, Before: new List<RexNode>()))).ToList();
            foreach (var shape in Shapes)
                foreach (var (type, path, before) in written)
                {
                    var made = shape.Readings(probe, type, path, before).ToList();
                    foreach (var reading in made)
                        if (probe.Loading.ReadValue(reading) is { } value && seen.Add(value + " : " + reading.getType()?.getFullTypeString()))
                        {
                            readings.Add(reading);
                            before.Add(reading);
                        }
                }

            var predicates = new Dictionary<string, SqlPredicate>(StringComparer.Ordinal);
            foreach (var test in readings.SelectMany(probe.Tests))
                if (probe.Loading.Read(test) is var read && read.Subterms.Any(t => t is SqlPredicate.Opaque) == false)
                    predicates.TryAdd(read.Digest, read);

            return [.. predicates.Values];
        });

        /// <summary>The readers the loader builds over the probe declaration.</summary>
        public static IReadOnlySet<string> Readers => _readers.Value;

        static readonly Lazy<IReadOnlySet<string>> _readers = new(() => ReadersOf(Predicates()));

        /// <summary>The atoms the facts graph's vocabulary reads in the loader's predicates over the probe declaration, each once.</summary>
        public static IReadOnlyList<PredicateAtom> Atoms => _atoms.Value;

        static readonly Lazy<IReadOnlyList<PredicateAtom>> _atoms = new(() => [.. AtomsOf(Predicates()).Distinct()]);

        /// <summary>
        /// The atoms an audit asks of the loader's over some readers (<see cref="Atoms"/>), but those of a family no statement
        /// carries (<see cref="Unwritten"/>): each as the loader builds it, a <c>LIKE</c> by each of the audit's patterns, and
        /// a type test or the presence test by every test a row names, each read through the body the loader's is.
        /// </summary>
        public static IEnumerable<PredicateAtom> Built(IEnumerable<string> readers, IEnumerable<string> patterns)
        {
            var asked = readers.ToHashSet(StringComparer.Ordinal);
            return Atoms.Where(atom => asked.Contains(atom.Reader) && Unwritten.ContainsKey((atom.Reader, FamilyOf(atom))) == false).SelectMany(atom => atom switch
            {
                { Test: PredicateAtom.LikeTest } => patterns.Select(pattern => PredicateAtom.Affix(atom.Reader, PredicateAtom.LikeTest, pattern)),
                { Kinds: not null } or { Test: PredicateAtom.DefinedTest } => FactsReadings.TestKinds.Where(row => row.Test != "IS_DEFINED")
                    .Select(row => PredicateAtom.TypeTest(atom.Reader, row.Test, row.Kinds) with { Body = atom.Body }).Append(PredicateAtom.IsDefined(atom.Reader) with { Body = atom.Body }),
                _ => [atom],
            }).Distinct();
        }

        /// <summary>
        /// The families the loader builds over the probe declaration that no statement carries, each with its reason. The
        /// probe writes a test of a reading as it stands, where Calcite's validator casts the reading first, and the loader
        /// reads that cast as no atom, a cast of a raw value beside a literal and a cast to text under <c>LIKE</c> alike. The
        /// validated statements over a field of every readable type carry none of them, and the audits ask none, so the
        /// corpora's statements carrying one would fail <c>LoaderReadingsTests.EveryReaderTheLoaderBuildsIsAudited</c>.
        /// </summary>
        public static readonly IReadOnlyDictionary<(string Reader, string Family), string> Unwritten = new[]
        {
            new[] { "VARCHAR", "CHAR" }.SelectMany(column => new[] { "a literal integer", "a literal fraction", "a literal boolean", "IN of integer" }
                .Select(family => ((PredicateAtom.RawIn(column), family), "Calcite's validator casts a VARCHAR or a CHAR column to the type of a number or a boolean it is compared with"))),
            new[] { PredicateAtom.TypedReader("DECIMAL"), PredicateAtom.RawIn("VARIANT"), PredicateAtom.TypedReader("VARIANT") }
                .Concat(new[] { "BIGINT", "BOOLEAN", "DOUBLE", "INTEGER" }.Select(type => PredicateAtom.CastReader(type, PredicateAtom.TextReader)))
                .Select(reader => ((reader, "LIKE"), "Calcite's validator casts the reading to text before LIKE")),
            new[] { "a literal integer", "a literal fraction", "IN of integer" }
                .Select(family => ((PredicateAtom.TypedReader("VARIANT"), family), "Calcite's validator compares RETURNING VARIANT with no literal but a string, which it boxes")),
        }.SelectMany(group => group).ToDictionary(entry => entry.Item1, entry => entry.Item2);

        /// <summary>
        /// The families among some that an audit's atoms leave unasked: each reader beside how it is read, but a reader the
        /// audits ask nothing of (<see cref="Unchecked"/>) and a computed place, which no atom reads, the reading it is asked
        /// as, <c>typed:</c> of its call's type, being asked by its own atoms.
        /// </summary>
        public static IEnumerable<(string Reader, string Family)> Unasked(IEnumerable<(string Reader, string Family)> families, IEnumerable<PredicateAtom> atoms)
        {
            var asked = atoms.Select(atom => (atom.Reader, FamilyOf(atom))).ToHashSet();
            return families.Where(f => Unchecked.ContainsKey(f.Reader) == false && f.Family != "a computed place" && asked.Contains(f) == false).Distinct();
        }

        /// <summary>
        /// The casts to text of a raw value read through a <c>VARCHAR</c> and a <c>CHAR</c> column, which a measured row names
        /// (<c>Calcite.EqualValuesReadAlikeCompareEqual</c>), so that the facts graph reads them, but which the loader builds
        /// none of: it reads a cast to text of a document value alone, a column typed <c>ANY</c> or <c>VARIANT</c> or the
        /// plain accessor (<c>CosmosRexShapes.IsRenderedDocumentValue</c>), and a cast of any other column as no value, which
        /// leaves its conjunct opaque. Asked, so that every reading a row names is checked; one the loader comes to build
        /// leaves the list (<c>LoaderReadingsTests.TheLoaderBuildsNoneOfTheReadersNamedUnbuilt</c>).
        /// </summary>
        public static readonly IReadOnlyList<string> Unbuilt = [.. new[] { "VARCHAR", "CHAR" }.Select(column => PredicateAtom.CastReader("VARCHAR", PredicateAtom.RawIn(column)))];

        /// <summary>
        /// The readers the audits name and ask nothing of, each with its reason: the element reading, which its rows read as
        /// anything and a raise, so that every atom over it keeps every value and may raise over every class
        /// (<c>LoaderReadingsTests.TheElementReadingKeepsEveryValueAndMayRaiseOverEveryClass</c>), and no stratum and no
        /// reduce rests on one; and which the audits' stand-in for Calcite reads as a raise over an element a traversal
        /// yields and as its own reading over an index, neither of which a row measured. And <c>typed:ANY</c>,
        /// <c>RETURNING ANY</c> written in a statement and a computed place Calcite types <c>ANY</c>, which no row reads, so
        /// that its rows read it as anything and a raise too
        /// (<c>LoaderReadingsTests.ATypedAnyReadingKeepsEveryValueAndMayRaiseOverEveryClass</c>).
        /// </summary>
        public static readonly IReadOnlyDictionary<string, string> Unchecked = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [PredicateAtom.ElementReader] = "its rows read it as anything and a raise, which no run measured: every atom over it keeps every value and may raise over every class",
            [PredicateAtom.TypedReader("ANY")] = "no row reads it, so its rows read it as anything and a raise: every atom over it keeps every value and may raise over every class",
        };

        /// <summary>Every reader the audits name: each the loader builds, and each a row names that it builds none of (<see cref="Unbuilt"/>).</summary>
        public static IReadOnlyList<string> Audited => _audited.Value;

        static readonly Lazy<IReadOnlyList<string>> _audited = new(() => [.. Readers.Concat(Unbuilt).Distinct().Order(StringComparer.Ordinal)]);

        /// <summary>The readers the audits ask: every one they name but those they ask nothing of (<see cref="Unchecked"/>).</summary>
        public static string[] Asked => [.. Audited.Where(reader => Unchecked.ContainsKey(reader) == false)];

        /// <summary>
        /// The readers some conjuncts read: each atom's, as the facts graph's vocabulary reads the conjunct, and each computed
        /// place's, <c>typed:</c> of its call's type, as the rendering graph writes it.
        /// </summary>
        public static IReadOnlySet<string> ReadersOf(IEnumerable<SqlPredicate> conjuncts) => new HashSet<string>(Families(conjuncts).Select(f => f.Reader), StringComparer.Ordinal);

        /// <summary>
        /// Each reader some conjuncts read beside how it is read: an atom's test and what it is compared with, another
        /// reading it is compared with, and a computed place as such. A test's body (<see cref="PredicateAtom.Body"/>) is no
        /// reading of its own: what the body reads in place of the reading, the raw value, or the verdict that it raises.
        /// </summary>
        public static IEnumerable<(string Reader, string Family)> Families(IEnumerable<SqlPredicate> conjuncts)
        {
            var list = conjuncts.ToList();
            var families = new HashSet<(string, string)>();
            foreach (var atom in AtomsOf(list))
            {
                families.Add((atom.Reader, FamilyOf(atom)));
                if (atom.Against is { } against)
                    families.Add((against, "another reading"));
            }

            foreach (var call in list.SelectMany(c => c.Computed).Where(c => c.Type is not null && c.Spelled is not null))
                families.Add((PredicateAtom.TypedReader(call.Type!), "a computed place"));

            return families;
        }

        /// <summary>The atoms of some conjuncts, the vocabulary asked of a hundred at once, as one conjunction, whose atoms are theirs.</summary>
        static IEnumerable<PredicateAtom> AtomsOf(IReadOnlyList<SqlPredicate> conjuncts) =>
            Enumerable.Range(0, (conjuncts.Count + 99) / 100).SelectMany(i => PredicateVocabularyTests.AtomsIn(SqlPredicate.AllOf(conjuncts.Skip(i * 100).Take(100))));

        /// <summary>How an atom reads its reading: its test, and what that compares it with.</summary>
        public static string FamilyOf(PredicateAtom atom) => atom switch
        {
            { Kinds: not null } => "a type test",
            { Test: PredicateAtom.DefinedTest } => "the presence test",
            { Test: PredicateAtom.NullTest } => "the null test",
            { Test: PredicateAtom.LikeTest } => "LIKE",
            { Against: not null } => "another reading",
            { NullOperand: true } => "SQL's null",
            { Parameter: true } => "a parameter",
            { Test: PredicateAtom.InTest } => "IN of " + string.Join(" and ", (atom.Points ?? ValueSet<string>.Empty).AsEnumerable().Select(TypeOf).Distinct().Order(StringComparer.Ordinal)),
            _ => "a literal " + TypeOf(atom.Operand!),
        };

    }

}
