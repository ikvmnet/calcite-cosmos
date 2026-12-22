using System;
using System.Collections.Generic;
using System.Linq;

using Apache.Calcite.Cosmos.Adapter.Sql;

using org.apache.calcite.sql;
using org.apache.calcite.sql.fun;
using org.apache.calcite.sql.validate;

namespace Apache.Calcite.Cosmos.Adapter.Metadata
{

    /// <summary>
    /// Every operator Calcite can hand the adapter, enumerated from Calcite's own tables when the process first asks: the
    /// standard table, every library's, the adapter's own, the geography package's, Calcite's internal operators that no
    /// table holds, and the full-text package's operator table (<c>DESIGN.md</c>, <i>An operator is known by what it is,
    /// and what Cosmos offers for it</i>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Static, because it is a raw fact.</b> Calcite's operator tables are fixed for the process, so what is read from
    /// them is the same for every schema and nothing a schema learns reaches it. A host's own schema function is not here:
    /// it is met in a call and keyed apart by <see cref="CosmosOperatorKey"/>, which holds nothing of it.
    /// </para>
    /// <para>
    /// <b>A schema function is held through its function.</b> Calcite wraps each function a schema declares in a
    /// <c>SqlUserDefinedFunction</c> of its own every time it validates a call, so the wrapping is never the same object
    /// twice. The universe holds the function object instead: the one each of its operators wraps, so that a geography
    /// function a host declares on its schema is the geography table's operator; and each function a Cosmos schema
    /// declares, the adapter's own and the full-text package's, as the operator it declares. The full-text package
    /// declares a function for each arity of a name around the one operator its table holds, so a call is that operator
    /// whether a host chains the table or a schema declares the functions, and keeps the operator's own operand range.
    /// </para>
    /// <para>
    /// <b>One field of Calcite's is not here.</b> <c>SqlStdOperatorTable.UNNEST_WITH_ORDINALITY</c> is <c>UNNEST</c> by
    /// Calcite's own equality, its class, name and kind, so the standard table lists the two once, as <c>UNNEST</c>. No Rex
    /// call carries either, since a plan's traversal and its ordinality are the <c>Uncollect</c>'s, so it is left out
    /// rather than held, and <c>UNNEST</c>'s key and the count stay those of the operator the table lists.
    /// </para>
    /// <para>
    /// <b>And one of the adapter's is held, not listed.</b> The adapter's raw accessor (<c>CosmosOperators.RawAccessor</c>)
    /// is in no table, and is <c>JSON_VALUE</c> by the same equality, so it is held as <c>JSON_VALUE</c>
    /// (<see cref="HeldAs"/>) and not listed: <see cref="All"/> and the count of 988 do not change.
    /// </para>
    /// </remarks>
    internal static class CosmosOperatorUniverse
    {

        /// <summary>The standard operator table.</summary>
        public const string Standard = "standard";

        /// <summary>The operators every <c>SqlLibrary</c> adds beyond the standard table.</summary>
        public const string Library = "library";

        /// <summary>The adapter's own operators, <see cref="CosmosOperators.Instance"/>.</summary>
        public const string Cosmos = "cosmos";

        /// <summary>The geography package's operator table.</summary>
        public const string Geography = "geography";

        /// <summary>Calcite's internal operators, read from <c>SqlInternalOperators</c>' public static fields.</summary>
        public const string Internal = "internal";

        /// <summary>The full-text package's operator table, whose operators its schema functions declare.</summary>
        public const string FullText = "full-text";

        /// <summary>The sources, in the order the universe walks them.</summary>
        public static IReadOnlyList<string> Sources { get; } = [Standard, Library, Cosmos, Geography, Internal, FullText];

        static readonly Enumerated Read = Enumerate();

        /// <summary>Gets every operator, distinct by reference, in the order the sources are walked.</summary>
        public static IReadOnlyList<SqlOperator> All => Read.Operators;

        /// <summary>The sources an operator of the universe came from, the first the one it is counted under; none for one it does not hold.</summary>
        /// <param name="op">The operator.</param>
        public static IReadOnlyList<string> SourcesOf(SqlOperator op) =>
            HeldAs(op) is { } held && Read.Sources.TryGetValue(held, out var sources) ? sources : [];

        /// <summary>Whether the universe holds an operator: by reference, as a wrapping of a function it holds, or as the adapter's raw accessor.</summary>
        /// <param name="op">The operator a call carries.</param>
        public static bool Holds(SqlOperator op) => HeldAs(op) is not null;

        /// <summary>
        /// The universe's operator a call's operator is: itself, where the universe holds it by reference; where it is
        /// Calcite's wrapping of a function the universe holds, by reference to the function, the operator that function
        /// is; for the adapter's raw accessor, the operator Calcite takes it for; and otherwise none, which is a host's own
        /// function or an operator no table holds.
        /// </summary>
        /// <param name="op">The operator a call carries.</param>
        public static SqlOperator? HeldAs(SqlOperator? op)
        {
            if (op is null)
                return null;
            if (Read.Sources.ContainsKey(op))
                return op;
            if (FunctionOf(op) is { } function && Read.Functions.TryGetValue(function, out var held))
                return held;
            if (Read.Standing.TryGetValue(op, out var standing))
                return standing;

            return null;
        }

        /// <summary>The function an operator wraps, as Calcite wraps a schema's scalar or aggregate function; none for any other.</summary>
        static object? FunctionOf(SqlOperator op) => op switch
        {
            SqlUserDefinedFunction scalar => scalar.getFunction(),
            SqlUserDefinedAggFunction aggregate => aggregate.function,
            _ => null,
        };

        /// <summary>
        /// What the walk found: the operators in order, each one's sources, the operator each held function is, and the one
        /// the adapter's raw accessor stands for.
        /// </summary>
        sealed record Enumerated(IReadOnlyList<SqlOperator> Operators, IReadOnlyDictionary<SqlOperator, IReadOnlyList<string>> Sources, IReadOnlyDictionary<object, SqlOperator> Functions, IReadOnlyDictionary<SqlOperator, SqlOperator> Standing);

        static Enumerated Enumerate()
        {
            var operators = new List<SqlOperator>();
            var sources = new Dictionary<SqlOperator, List<string>>(ReferenceEqualityComparer.Instance);

            void Add(SqlOperator op, string source)
            {
                if (sources.TryGetValue(op, out var found))
                {
                    if (found.Contains(source) == false)
                        found.Add(source);

                    return;
                }

                operators.Add(op);
                sources.Add(op, [source]);
            }

            foreach (var op in Listed(SqlStdOperatorTable.instance()))
                Add(op, Standard);
            foreach (var op in Listed(SqlLibraryOperatorTableFactory.INSTANCE.getOperatorTable(java.util.EnumSet.allOf(java.lang.Class.forName("org.apache.calcite.sql.fun.SqlLibrary")))))
                Add(op, Library);
            foreach (var op in Listed(CosmosOperators.Instance))
                Add(op, Cosmos);
            foreach (var op in Listed(Apache.Calcite.Geography.Sql.GeographyOperatorTable.Instance()))
                Add(op, Geography);
            foreach (var op in InternalOperators())
                Add(op, Internal);
            foreach (var op in Listed(Apache.Calcite.FullText.Sql.FullTextOperatorTable.Instance()))
                Add(op, FullText);

            // The functions held: each a walked operator wraps is that operator, the geography table's and the spatial
            // library's among them, so Calcite's own wrapping of the same function, made when a schema declares it, is the
            // operator the table holds; and each function a Cosmos schema declares is the operator it declares, the
            // adapter's own and the full-text package's, one function an arity of a name and one operator a name.
            var functions = new Dictionary<object, SqlOperator>(ReferenceEqualityComparer.Instance);
            foreach (var op in operators)
                if (FunctionOf(op) is { } wrapped)
                    functions.TryAdd(wrapped, op);
            foreach (var (_, declared) in SchemaFunctions())
                if (Declares(declared) is { } presented && sources.ContainsKey(presented))
                    functions.TryAdd(declared, presented);

            // The adapter's raw accessor is in no table, and Calcite takes it for JSON_VALUE by its own equality, class, name
            // and kind, so it evaluates it with JSON_VALUE's implementor; it is held as that operator, keyed and printed as
            // it, and its identity alone tells it apart (CosmosRexShapes.IsRawAccessor).
            var standing = new Dictionary<SqlOperator, SqlOperator>(ReferenceEqualityComparer.Instance);
            if (operators.FirstOrDefault(op => op.equals(CosmosOperators.RawAccessor)) is { } stood)
                standing.Add(CosmosOperators.RawAccessor, stood);

            return new Enumerated(operators, sources.ToDictionary(p => p.Key, p => (IReadOnlyList<string>)p.Value, sources.Comparer), functions, standing);
        }

        static IEnumerable<SqlOperator> Listed(SqlOperatorTable table)
        {
            var list = table.getOperatorList();
            for (var i = 0; i < list.size(); i++)
                yield return (SqlOperator)list.get(i);
        }

        /// <summary><c>SqlInternalOperators</c>' public static fields of type <c>SqlOperator</c>, by Java reflection, in the order of their names.</summary>
        static IEnumerable<SqlOperator> InternalOperators() =>
            java.lang.Class.forName("org.apache.calcite.sql.fun.SqlInternalOperators").getFields()
                .Where(field => java.lang.reflect.Modifier.isStatic(field.getModifiers()))
                .OrderBy(field => field.getName(), StringComparer.Ordinal)
                .Select(field => field.get(null))
                .OfType<SqlOperator>();

        /// <summary>The functions a Cosmos schema declares, the very objects it hands Calcite, each under its name.</summary>
        static IEnumerable<(string Name, org.apache.calcite.schema.Function Function)> SchemaFunctions()
        {
            var entries = CosmosSchemaFunctions.Instance.entries().iterator();
            while (entries.hasNext())
            {
                var entry = (java.util.Map.Entry)entries.next();
                yield return ((string)entry.getKey(), (org.apache.calcite.schema.Function)entry.getValue());
            }
        }

        /// <summary>The operator a schema function declares: the adapter's own and the full-text package's each name theirs; none for any other.</summary>
        static SqlOperator? Declares(org.apache.calcite.schema.Function function) => function switch
        {
            CosmosSchemaFunction cosmos => cosmos.Operator,
            Apache.Calcite.FullText.Schema.FullTextSchemaFunction fullText => fullText.Operator,
            _ => null,
        };

    }

}
