using System;
using System.Collections.Generic;
using System.Linq;

using org.apache.calcite.adapter.enumerable;
using org.apache.calcite.sql;
using org.apache.calcite.sql.fun;
using org.apache.calcite.util;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Coverage
{

    /// <summary>
    /// What Calcite's code generator binds for an operator, read from <c>RexImpTable.INSTANCE</c>: whether it has a body
    /// in process, and the Java methods its implementor calls, which is what two operators of one meaning share.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A body</b> is an implementor for the operator: a scalar one, or an aggregate's, as an aggregate or a window. The
    /// code generator implements <c>CASE</c>, <c>SEARCH</c> and <c>IN</c> itself, so they have one though the table holds
    /// none. A schema function's wrapping has one where its function is implementable, and Calcite's table raises rather
    /// than answer for one that is not, which is no body.
    /// </para>
    /// <para>
    /// <b>The methods</b> are read by Java reflection over the implementor's fields and those of the implementors it wraps:
    /// a <c>Method</c>, a <c>BuiltInMethod</c>'s method, and a list of methods, each written as its declaring class, name
    /// and parameter types.
    /// </para>
    /// </remarks>
    internal static class OperatorImplementors
    {

        /// <summary>Whether Calcite can compute a call of the operator in process.</summary>
        /// <param name="op">The operator.</param>
        public static bool HasBody(SqlOperator op) =>
            op == SqlStdOperatorTable.CASE || op == SqlStdOperatorTable.SEARCH || op == SqlStdOperatorTable.IN || ImplementorOf(op) is not null;

        /// <summary>The implementor Calcite's table binds for the operator; none where it binds none.</summary>
        /// <param name="op">The operator.</param>
        public static object? ImplementorOf(SqlOperator op)
        {
            try
            {
                if (op is SqlAggFunction aggregate)
                    return RexImpTable.INSTANCE.get(aggregate, false) ?? (object?)RexImpTable.INSTANCE.get(aggregate, true);

                return RexImpTable.INSTANCE.get(op);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>The Java methods the operator's implementor binds, each as <c>class.name(parameter types)</c>; none where it binds none or names no method.</summary>
        /// <param name="op">The operator.</param>
        public static IReadOnlySet<string> MethodsOf(SqlOperator op)
        {
            var methods = new SortedSet<string>(StringComparer.Ordinal);
            if (ImplementorOf(op) is { } implementor)
                Collect(implementor, methods, new HashSet<object>(ReferenceEqualityComparer.Instance), 0);

            return methods;
        }

        /// <summary>
        /// The kind an operator shares its meaning by: its <c>SqlKind</c>, but for <c>OTHER_FUNCTION</c> and <c>OTHER</c>,
        /// which say nothing of meaning; none for those.
        /// </summary>
        /// <param name="op">The operator.</param>
        public static string? MeaningKind(SqlOperator op) =>
            op.getKind().name() is nameof(SqlKind.__Enum.OTHER_FUNCTION) or nameof(SqlKind.__Enum.OTHER) ? null : op.getKind().name();

        static void Collect(object implementor, SortedSet<string> methods, HashSet<object> seen, int depth)
        {
            if (depth > 4 || implementor is not java.lang.Object instance || seen.Add(implementor) == false)
                return;

            for (var type = instance.getClass(); type is not null && type.getName().StartsWith("org.apache.calcite.", StringComparison.Ordinal); type = type.getSuperclass())
                foreach (var field in type.getDeclaredFields())
                {
                    if (java.lang.reflect.Modifier.isStatic(field.getModifiers()) || field.getType().isPrimitive())
                        continue;

                    object? value;
                    try
                    {
                        field.setAccessible(true);
                        value = field.get(implementor);
                    }
                    catch (Exception)
                    {
                        continue;
                    }

                    switch (value)
                    {
                        case java.lang.reflect.Method method:
                            methods.Add(Signature(method));
                            break;
                        case BuiltInMethod builtIn when builtIn.method is { } method:
                            methods.Add(Signature(method));
                            break;
                        case java.util.Collection collection:
                            foreach (var element in collection.toArray())
                                if (element is java.lang.reflect.Method listed)
                                    methods.Add(Signature(listed));
                                else if (element is BuiltInMethod listedBuiltIn && listedBuiltIn.method is { } listedMethod)
                                    methods.Add(Signature(listedMethod));

                            break;
                        case java.lang.Object wrapped when wrapped is not SqlOperator && IsImplementor(wrapped.getClass()):
                            Collect(wrapped, methods, seen, depth + 1);
                            break;
                    }
                }
        }

        /// <summary>Whether a class is one of the code generator's implementors, which another may wrap.</summary>
        static bool IsImplementor(java.lang.Class type) =>
            type.getName().StartsWith("org.apache.calcite.adapter.enumerable.", StringComparison.Ordinal) && type.getName().Contains("Implementor", StringComparison.Ordinal);

        static string Signature(java.lang.reflect.Method method) =>
            method.getDeclaringClass().getName() + "." + method.getName() + "(" + string.Join(",", method.getParameterTypes().Select(t => t.getName())) + ")";

    }

}
