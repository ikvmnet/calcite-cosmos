using System;
using System.Collections.Generic;
using System.Linq;

using Apache.Calcite.Cosmos.Adapter.Sql;

using org.apache.calcite.jdbc;
using org.apache.calcite.prepare;
using org.apache.calcite.sql;
using org.apache.calcite.sql.fun;
using org.apache.calcite.sql.validate;

namespace Apache.Calcite.Cosmos.Adapter.Metadata
{

    /// <summary>
    /// Every operator Calcite can hand the adapter, enumerated from Calcite's own tables when the process first asks: the
    /// standard table, every library's, the adapter's own, the geography package's, Calcite's internal operators that no
    /// table holds, and the full-text package's schema functions as Calcite wraps them (<c>DESIGN.md</c>, <i>An operator is
    /// known by what it is, and what Cosmos offers for it</i>).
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
    /// function a host declares on its schema is the geography table's operator; the adapter's own declarations, each the
    /// operator it presents; and the full-text package's functions, wrapped here as Calcite would wrap them, one operator a
    /// name whatever its arities, so that <see cref="All"/> is a list of operators and any later wrapping of one of those
    /// functions is the operator of its name.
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

        /// <summary>The full-text package's schema functions, as Calcite wraps them.</summary>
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

        /// <summary>Whether the universe holds an operator: by reference, or as a wrapping of a function it holds.</summary>
        /// <param name="op">The operator a call carries.</param>
        public static bool Holds(SqlOperator op) => HeldAs(op) is not null;

        /// <summary>
        /// The universe's operator a call's operator is: itself, where the universe holds it by reference; where it is
        /// Calcite's wrapping of a function the universe holds, by reference to the function, the operator that function
        /// is; and otherwise none, which is a host's own function or an operator no table holds.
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

            return null;
        }

        /// <summary>The function an operator wraps, as Calcite wraps a schema's scalar or aggregate function; none for any other.</summary>
        static object? FunctionOf(SqlOperator op) => op switch
        {
            SqlUserDefinedFunction scalar => scalar.getFunction(),
            SqlUserDefinedAggFunction aggregate => aggregate.function,
            _ => null,
        };

        /// <summary>What the walk found: the operators in order, each one's sources, and the operator each held function is.</summary>
        sealed record Enumerated(IReadOnlyList<SqlOperator> Operators, IReadOnlyDictionary<SqlOperator, IReadOnlyList<string>> Sources, IReadOnlyDictionary<object, SqlOperator> Functions);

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

            // The functions held: each a walked operator wraps is that operator, the geography table's and the spatial
            // library's among them, so Calcite's own wrapping of the same function, made when a schema declares it, is the
            // operator the table holds; and the adapter's own declarations are the operators they present.
            var functions = new Dictionary<object, SqlOperator>(ReferenceEqualityComparer.Instance);
            foreach (var op in operators)
                if (FunctionOf(op) is { } wrapped)
                    functions.TryAdd(wrapped, op);
            foreach (var (_, declared) in SchemaFunctions().Where(f => f.Function is CosmosSchemaFunction))
                functions.TryAdd(declared, ((CosmosSchemaFunction)declared).Operator);

            // The full-text package's are wrapped once here, as Calcite wraps a schema's function, and held through it. The
            // package declares a function object for each arity of a name, so a name is one operator, the wrapping of its
            // first function, and each of its functions is that operator, as each of the adapter's declarations of one
            // name is the one operator it presents.
            foreach (var named in Wrapped(SchemaFunctions().Where(f => f.Function is not CosmosSchemaFunction)).GroupBy(w => w.getName(), StringComparer.Ordinal))
            {
                var held = named.First();
                foreach (var wrapping in named)
                    functions.TryAdd(wrapping.getFunction(), held);

                Add(held, FullText);
            }

            return new Enumerated(operators, sources.ToDictionary(p => p.Key, p => (IReadOnlyList<string>)p.Value, sources.Comparer), functions);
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

        /// <summary>
        /// Wraps each function as Calcite wraps a schema's function when a call names it: the catalog reader's own operator
        /// for a function in its root schema, once a function, the reader's search path naming the root more than once.
        /// </summary>
        static IEnumerable<SqlUserDefinedFunction> Wrapped(IEnumerable<(string Name, org.apache.calcite.schema.Function Function)> functions)
        {
            var root = CalciteSchema.createRootSchema(false, false);
            var added = new HashSet<object>(ReferenceEqualityComparer.Instance);
            foreach (var (name, function) in functions)
                if (added.Add(function))
                    root.plus().add(name, function);

            var reader = new CalciteCatalogReader(root, java.util.Collections.emptyList(), new JavaTypeFactoryImpl(), new org.apache.calcite.config.CalciteConnectionConfigImpl(new java.util.Properties()));
            var list = reader.getOperatorList();
            for (var i = 0; i < list.size(); i++)
                if (list.get(i) is SqlUserDefinedFunction wrapping)
                    yield return wrapping;
        }

    }

}
