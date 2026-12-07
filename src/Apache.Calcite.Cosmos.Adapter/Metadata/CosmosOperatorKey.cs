using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using Apache.Calcite.Cosmos.Adapter.Sql;

using org.apache.calcite.schema.impl;
using org.apache.calcite.sql;
using org.apache.calcite.sql.validate;

namespace Apache.Calcite.Cosmos.Adapter.Metadata
{

    /// <summary>
    /// The key an operator is known by: its identity, never its name alone (<c>DESIGN.md</c>, <i>An operator is known by
    /// what it is, and what Cosmos offers for it</i>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The rule is identity, with no test of meaning.</b> A name exactly one operator of
    /// <see cref="CosmosOperatorUniverse.All"/> carries is that operator's key. Every operator carrying a name more than
    /// one carries is keyed by the name and the static field that declares it, whatever their kinds and classes:
    /// <c>+#PLUS</c>, <c>+#CHECKED_PLUS</c>, <c>+#DATETIME_PLUS</c>. No list chooses which of them keeps the bare name, so
    /// a row measured for one of them names that one's key and says itself which operator it measured. The empty name,
    /// which only <c>PATTERN_CONCAT</c> carries, is keyed the same way, <c>#PATTERN_CONCAT</c>.
    /// </para>
    /// <para>
    /// <b>Declaring fields</b> are read once, by Java reflection over <c>SqlStdOperatorTable</c>,
    /// <c>SqlLibraryOperators</c> and <c>SqlInternalOperators</c>, and by .NET reflection over
    /// <see cref="CosmosOperators"/>, the geography table and the full-text table. An operator two fields hold takes the
    /// first table's, in that order, and that table's first field by name. An operator no field holds is a wrapping of a
    /// function, Calcite's spatial functions as the spatial library wraps them, one a method. Where its name is shared it
    /// is keyed by the method that backs it, so each overload of <c>ST_POINT</c> is its own.
    /// </para>
    /// <para>
    /// <b>An operator the universe does not hold</b> is a host's own function, or Calcite's <c>UNNEST_WITH_ORDINALITY</c>,
    /// which no Rex call carries (<see cref="CosmosOperatorUniverse"/>), keyed <c>udf|name|</c> and what backs it: a
    /// reflective function's method; an aggregate class's class, with its <c>init</c>, <c>add</c>, <c>merge</c> and
    /// <c>result</c> methods; and for any other, <see cref="ObjectPart"/> with the function's class, its parameters and its
    /// result type. Nothing but the object tells two objects of one class apart, and nothing holds the object, so two
    /// alike in all of these share a key, as Calcite's own equality takes their wrappings, and calls over them, to be one.
    /// The key is computed from the operator each time one is met and held nowhere, so nothing a schema declares reaches a
    /// process-wide table, and no row or spelling names one: a host's function named <c>REVERSE</c> never borrows the
    /// built-in's rows.
    /// </para>
    /// </remarks>
    internal static class CosmosOperatorKey
    {

        /// <summary>What every key of an operator the universe does not hold begins with.</summary>
        public const string HostPrefix = "udf|";

        /// <summary>What separates a shared name from the declaring field that tells its operators apart.</summary>
        public const char FieldSeparator = '#';

        /// <summary>What the part of a host's key after its name begins with where no method backs the function.</summary>
        public const string ObjectPart = "object:";

        static readonly Keyed Table = Build();

        /// <summary>Gets the names more than one operator of the universe carries, each keyed by its declaring field.</summary>
        public static IReadOnlyCollection<string> SharedNames => Table.Shared;

        /// <summary>Gets every key of the universe, in the order of <see cref="CosmosOperatorUniverse.All"/>.</summary>
        public static IReadOnlyList<string> Keys => Table.Keys;

        /// <summary>
        /// The key of the operator a call carries: the universe's key of the operator it is, a wrapping of a function the
        /// universe holds included; and for any other, a host's own function, <c>udf|name|signature</c>.
        /// </summary>
        /// <param name="op">The operator.</param>
        public static string Of(SqlOperator op)
        {
            if (op is null)
                throw new ArgumentNullException(nameof(op));

            return CosmosOperatorUniverse.HeldAs(op) is { } held ? Table.ByOperator[held] : HostPrefix + op.getName() + "|" + Signature(op);
        }

        /// <summary>The universe's operator a key names; none for a host's key or a key the universe does not hold.</summary>
        /// <param name="key">The key.</param>
        public static SqlOperator? OperatorOf(string key) => Table.ByKey.TryGetValue(key, out var op) ? op : null;

        /// <summary>The name a key's operator carries: the operator's own for the universe's keys, and the name a host's key was made from.</summary>
        /// <param name="key">The key.</param>
        public static string NameOf(string key)
        {
            if (Table.ByKey.TryGetValue(key, out var op))
                return op.getName();
            if (IsHost(key))
                return key[HostPrefix.Length..key.LastIndexOf('|')];

            var separator = key.IndexOf(FieldSeparator);
            return separator < 0 ? key : key[..separator];
        }

        /// <summary>Whether a key is a host's own function's, which the universe does not hold.</summary>
        /// <param name="key">The key.</param>
        public static bool IsHost(string key) => key.StartsWith(HostPrefix, StringComparison.Ordinal);

        /// <summary>The static field that declares an operator of the universe, as <c>Class.FIELD</c>; none for one no field holds.</summary>
        /// <param name="op">The operator.</param>
        public static string? DeclaringFieldOf(SqlOperator op) =>
            CosmosOperatorUniverse.HeldAs(op) is { } held && Table.Fields.TryGetValue(held, out var field) ? field.Class + "." + field.Field : null;

        /// <summary>The keys, both ways, the shared names and each operator's declaring field.</summary>
        sealed record Keyed(
            IReadOnlyList<string> Keys,
            IReadOnlyDictionary<SqlOperator, string> ByOperator,
            IReadOnlyDictionary<string, SqlOperator> ByKey,
            IReadOnlyCollection<string> Shared,
            IReadOnlyDictionary<SqlOperator, (string Class, string Field)> Fields);

        static Keyed Build()
        {
            var all = CosmosOperatorUniverse.All;
            IEqualityComparer<SqlOperator> byReference = ReferenceEqualityComparer.Instance;
            var fields = DeclaringFields();
            var shared = all.GroupBy(op => op.getName(), StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);

            string Identity(SqlOperator op) => op is SqlUserDefinedFunction or SqlUserDefinedAggFunction
                ? "fn:" + Signature(op)
                : op.getKind().name() + ":" + op.getClass().getName();

            // An empty name, which MATCH_RECOGNIZE's pattern concatenation carries, is no key, so it is keyed as a shared one is.
            string Plain(SqlOperator op) => shared.Contains(op.getName()) == false && op.getName().Length > 0
                ? op.getName()
                : op.getName() + FieldSeparator + (fields.TryGetValue(op, out var field) ? field.Field : Identity(op));

            // A field's name two classes both declare for one shared name is qualified by its class, for those two alone.
            var plain = all.ToDictionary(op => op, Plain, byReference);
            var clashing = plain.GroupBy(p => p.Value, StringComparer.Ordinal).Where(g => g.Count() > 1).SelectMany(g => g.Select(p => p.Key)).ToHashSet(byReference);
            var byOperator = all.ToDictionary(
                op => op,
                op => clashing.Contains(op) && fields.TryGetValue(op, out var field) ? op.getName() + FieldSeparator + field.Class + "." + field.Field : plain[op],
                byReference);

            var keys = all.Select(op => byOperator[op]).ToList();
            var byKey = new Dictionary<string, SqlOperator>(StringComparer.Ordinal);
            foreach (var op in all)
                byKey.TryAdd(byOperator[op], op);

            return new Keyed(keys, byOperator, byKey, shared, fields);
        }

        /// <summary>
        /// Each operator's declaring field: Java's tables first, then the adapter's, the geography package's and the
        /// full-text package's, an operator two fields hold taking the first table's and its first field by name.
        /// </summary>
        static Dictionary<SqlOperator, (string Class, string Field)> DeclaringFields()
        {
            var found = new Dictionary<SqlOperator, (string Class, string Field)>(ReferenceEqualityComparer.Instance);

            foreach (var name in new[] { "org.apache.calcite.sql.fun.SqlStdOperatorTable", "org.apache.calcite.sql.fun.SqlLibraryOperators", "org.apache.calcite.sql.fun.SqlInternalOperators" })
            {
                var type = java.lang.Class.forName(name);
                foreach (var field in type.getFields().Where(f => java.lang.reflect.Modifier.isStatic(f.getModifiers())).OrderBy(f => f.getName(), StringComparer.Ordinal))
                    if (field.get(null) is SqlOperator op)
                        found.TryAdd(op, (type.getSimpleName(), field.getName()));
            }

            foreach (var type in new[] { typeof(CosmosOperators), typeof(Apache.Calcite.Geography.Sql.GeographyOperatorTable), typeof(Apache.Calcite.FullText.Sql.FullTextOperatorTable) })
                foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Static).OrderBy(f => f.Name, StringComparer.Ordinal))
                    if (field.GetValue(null) is SqlOperator op)
                        found.TryAdd(op, (type.Name, field.Name));

            return found;
        }

        /// <summary>
        /// What backs an operator no field declares: a reflective function's method; an aggregate class's class and its
        /// methods; and otherwise <see cref="ObjectPart"/> with the function's class, parameters and result type, or the
        /// operator's own class where it wraps no function.
        /// </summary>
        static string Signature(SqlOperator op)
        {
            switch (op switch { SqlUserDefinedFunction scalar => scalar.getFunction(), SqlUserDefinedAggFunction aggregate => aggregate.function, _ => null })
            {
                case ReflectiveFunctionBase reflected:
                    return Method(reflected.method);

                case AggregateFunctionImpl aggregate:
                    return aggregate.declaringClass.getName() + ":" + string.Join(";", new[] { aggregate.initMethod, aggregate.addMethod, aggregate.mergeMethod, aggregate.resultMethod }.Where(m => m is not null).Select(m => Method(m!)));

                case org.apache.calcite.schema.Function function:
                    var types = new org.apache.calcite.jdbc.JavaTypeFactoryImpl();
                    var parameters = function.getParameters();
                    var result = function switch
                    {
                        org.apache.calcite.schema.ScalarFunction scalar => " " + scalar.getReturnType(types).getFullTypeString(),
                        org.apache.calcite.schema.AggregateFunction aggregate => " " + aggregate.getReturnType(types).getFullTypeString(),
                        _ => "",
                    };
                    return ObjectPart + function.GetType().FullName + "("
                        + string.Join(", ", Enumerable.Range(0, parameters.size()).Select(i => (org.apache.calcite.schema.FunctionParameter)parameters.get(i)).Select(p => p.getName() + " " + p.getType(types).getFullTypeString()))
                        + ")" + result;

                default:
                    return ObjectPart + op.getClass().getName();
            }
        }

        /// <summary>A Java method as its declaring class, its name and its parameters' types.</summary>
        static string Method(java.lang.reflect.Method method) =>
            method.getDeclaringClass().getName() + "." + method.getName() + "(" + string.Join(",", method.getParameterTypes().Select(t => t.getName())) + ")";

    }

}
