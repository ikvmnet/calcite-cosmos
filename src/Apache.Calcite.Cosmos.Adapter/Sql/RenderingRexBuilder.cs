using System.Collections.Generic;
using System.Globalization;
using System.Linq;

using Apache.Calcite.Cosmos.Facts.Rendering;
using Apache.Calcite.Cosmos.Facts.Saturation;

using org.apache.calcite.rex;
using org.apache.calcite.sql;
using org.apache.calcite.sql.fun;

namespace Apache.Calcite.Cosmos.Adapter.Sql
{

    /// <summary>
    /// Writes a weakening S chose as the Rex the split rule pushes (spec g14): writing code, total over
    /// <see cref="RenderingRexGrammar"/>, which decides nothing about a document and never leaves a member out.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Over the conjunct's own accessors (<see cref="Accessor"/>): a comparison with a string over the path's raw value, an
    /// ordering beside a <c>VARIANT</c> field over the raw value of the path's text, or where the conjunct reads none,
    /// through its own text of the field, a cast to a character type (<c>CAST($4 AS VARCHAR)</c>), or the field itself, and
    /// with a number or a boolean over the accessor of the reader it was judged over (<see cref="ServiceForm.Reader"/>),
    /// as it stands; a number through a cast of the text, <c>RETURNING DECIMAL</c> or the text as its guarded pair,
    /// <c>CASE WHEN IS_NUMBER(raw) THEN acc op n ELSE FALSE END</c> in an <c>AND</c> beside <c>IS_NUMBER(p)</c> and
    /// <c>… ELSE TRUE END</c> in an <c>OR</c> beside <c>NOT IS_NUMBER(p)</c>, the guard then left to the <c>CASE</c>, so
    /// that Calcite parses no string and the Rex means the form on an absent path too; a type test as its
    /// <see cref="CosmosOperators"/> call over the path's accessor re-typed <c>ANY</c> (<see cref="Accessor.Tested"/>), the
    /// document column's where the conjunct reads the path through a field, an item or a cast (h15b), and where the input
    /// holds no document column, or the place is a call's, over the field or the call; a constant, <c>NOT</c>, <c>AND</c> and <c>OR</c> as Calcite's,
    /// in the form's order, and the ternary as a <c>CASE</c>; an <c>IN</c> as its points' equalities, the membership the
    /// loader reads back; and a comparison with a parameter (3B) beside <c>NOT IS_STRING(p)</c> in an <c>OR</c> as
    /// <c>CASE WHEN IS_STRING(raw) THEN acc op ? ELSE TRUE END</c>, through the conjunct's own reading of the path as text
    /// and against its own <c>RexDynamicParam</c>, the guard left to the <c>CASE</c>. No carrier operator: what reaches the
    /// service is the form S proves of the filter beneath, which drops what it declines (<c>CosmosFilterSplitRule.Admitted</c>),
    /// a test over a node the body raises over among it, so nothing here declines a member for what Calcite would answer of
    /// it.
    /// </para>
    /// <para>
    /// <b>Never a member left out.</b> Beneath an <c>OR</c> or an odd number of <c>NOT</c>s a member left out strengthens
    /// the weakening and drops rows Calcite keeps. A node outside the grammar — a path no accessor reads, a literal its
    /// accessor holds no class of, a bare path, an opaque form — makes the whole weakening <c>null</c>, and none is pushed:
    /// sound, since each residual's weakening is its own conjunct of the filter beneath. S admits into <c>implied</c> only
    /// what the grammar writes, so only a fault makes one. That the Rex means its form is held in CI over the whole grammar
    /// and every weakening the check run's pass would push (<c>DESIGN.md</c>, <i>The weakening as a Rex</i>).
    /// </para>
    /// </remarks>
    internal static class RenderingRexBuilder
    {

        /// <summary>
        /// A path as a conjunct reads it: its raw value, which a string and a type test are written over, <c>null</c> where
        /// the conjunct reads none; and each node it reads the path through, by its reader (<c>typed:INTEGER</c>,
        /// <c>cast:DOUBLE:text</c>, <c>text</c>), which a member judged over that reader is written through.
        /// </summary>
        internal sealed record Accessor(RexNode? Raw, IReadOnlyDictionary<string, RexNode> Readers)
        {

            /// <summary>
            /// The path's raw accessor over the input's document column, <c>JSON_VALUE(DOC, path)</c> typed <c>ANY</c>, which the
            /// in-process body takes apart into the document and the path; <c>null</c> where the input holds no document
            /// column, and for a call's place, which is no path (h15b).
            /// </summary>
            public RexNode? Retyped { get; init; }

            /// <summary>
            /// The node a type test, and a guarded pair's <c>IS_NUMBER</c>, is written over: the path's raw accessor
            /// as the conjunct reads it, or the document column's (<see cref="Retyped"/>), or one typed as a number or
            /// a boolean, each a <c>JSON_VALUE</c> or <c>JSON_QUERY</c> the in-process body takes apart into the document and
            /// the path, which the filter beneath reads back as a test of the path (h15b); and where there is none, the raw
            /// value as it stands, a field or a call, which it reads back as a test of that, its body's raise a row
            /// (<c>Calcite.TypeTestsAreTheirBodies</c>) S declines there and the split rule drops; <c>null</c> only where the
            /// conjunct reads no node of the path.
            /// </summary>
            public RexNode? Tested => TakenApart(Raw) ? Raw : TakenApart(Retyped) ? Retyped
                : Readers.Where(r => RenderingRexGrammar.TypeTests.ContainsKey(r.Key)).OrderBy(r => r.Key, System.StringComparer.Ordinal).Select(r => r.Value).FirstOrDefault(TakenApart)
                    ?? Raw ?? Readers.OrderBy(r => r.Key, System.StringComparer.Ordinal).Select(r => r.Value).FirstOrDefault();

            /// <summary>Whether the in-process body takes a node apart into the document and a path: an accessor, which the loader reads back as the path's.</summary>
            static bool TakenApart(RexNode? node) => CosmosRexShapes.IsJsonValue(node) || CosmosRexShapes.IsJsonQuery(node);

        }

        /// <summary>Builds a weakening's Rex, or <c>null</c> where a node of it is outside the grammar.</summary>
        /// <param name="weakening">S's weakening of a residual conjunct.</param>
        /// <param name="rexBuilder">Builds the nodes, over the conjunct's types.</param>
        /// <param name="accessors">Each path the conjunct reads, by its spelling, and how it reads it.</param>
        /// <param name="parameters">Each parameter the conjunct holds, its own <c>RexDynamicParam</c> by its ordinal (3B), which
        /// a comparison with one is written against; none where it holds none.</param>
        public static RexNode? Build(ServiceForm weakening, RexBuilder rexBuilder, IReadOnlyDictionary<string, Accessor> accessors,
            IReadOnlyDictionary<long, RexDynamicParam>? parameters = null)
        {
            RexNode? Write(ServiceForm f) => f.Kind switch
            {
                ServiceFormKind.Test => TestOf(f.Test) is { } test && Of(f.Path!)?.Tested is { } value ? rexBuilder.makeCall(test, value) : null,
                ServiceFormKind.Compare => Comparison(f.Test, f.Path!, f.Literal!, f.Reader),
                ServiceFormKind.In => Junction(SqlStdOperatorTable.OR, [.. f.Literals.Select(point => Comparison(CosmosServiceTest.Equal, f.Path!, point, f.Reader))]),
                ServiceFormKind.Constant => rexBuilder.makeLiteral(f.Literal == JsonValues.Of(true)),
                ServiceFormKind.Not => Write(f.Members[0]) is { } operand ? rexBuilder.makeCall(SqlStdOperatorTable.NOT, operand) : null,
                ServiceFormKind.And or ServiceFormKind.Or => Guarded(f),
                ServiceFormKind.Choose => Junction(SqlStdOperatorTable.CASE, [.. f.Members.Select(Write)]),
                _ => null,
            };

            Accessor? Of(string path) => accessors.TryGetValue(path, out var accessor) ? accessor : null;

            // A junction's members, each comparison its guard decides written as the guarded CASE and the guard left out: a
            // number's beside IS_NUMBER(p), and a comparison with a parameter beside IS_STRING(p) (3B).
            RexNode? Guarded(ServiceForm f)
            {
                var (guards, strings, otherwise) = (RenderingRexGrammar.GuardsOf(f), RenderingRexGrammar.StringGuardsOf(f), f.Kind == ServiceFormKind.Or);
                var (cased, stringCased) = (new HashSet<string>(System.StringComparer.Ordinal), new HashSet<string>(System.StringComparer.Ordinal));
                var written = new List<RexNode?>();
                foreach (var m in f.Members)
                {
                    var guarded = m.Kind == ServiceFormKind.Compare && guards.Contains(m.Path!) && Comparison(m.Test, m.Path!, m.Literal!, m.Reader) is null;
                    var compared = m.Kind == ServiceFormKind.ComparePaths && strings.Contains(m.Path!);
                    if (guarded)
                        cased.Add(m.Path!);
                    if (compared)
                        stringCased.Add(m.Path!);
                    written.Add(guarded ? Case(m, otherwise) : compared ? CaseParameter(m, otherwise) : Write(m));
                }

                return Junction(otherwise ? SqlStdOperatorTable.OR : SqlStdOperatorTable.AND,
                    [.. written.Where((_, i) => IsGuard(f.Members[i], otherwise, CosmosServiceTest.IsNumber, cased) == false && IsGuard(f.Members[i], otherwise, CosmosServiceTest.IsString, stringCased) == false)]);
            }

            static bool IsGuard(ServiceForm member, bool otherwise, CosmosServiceTest test, ISet<string> cased) =>
                (otherwise ? member.Kind == ServiceFormKind.Not ? member.Members[0] : null : member) is { Kind: ServiceFormKind.Test, Path: var p } tested && tested.Test == test && cased.Contains(p!);

            // CASE WHEN IS_NUMBER(raw) THEN acc op n ELSE FALSE|TRUE END, over the reader the member was judged over: the guard
            // over the raw value the conjunct holds, or the document column's (h15b), never a typed accessor's, which raises.
            RexNode? Case(ServiceForm member, bool otherwise)
            {
                if (ComparisonOf(member.Test) is not { } comparison || Of(member.Path!) is not { Tested: { } raw } accessor
                    || (ReferenceEquals(raw, accessor.Raw) || ReferenceEquals(raw, accessor.Retyped)) == false || member.Reader is not { } reader
                    || RenderingRexGrammar.Written.IsGuarded(reader, member.Literal!) == false || accessor.Readers.GetValueOrDefault(reader) is not { } node)
                    return null;

                var number = reader == PredicateAtom.TextReader
                    ? rexBuilder.makeCast(rexBuilder.getTypeFactory().createTypeWithNullability(rexBuilder.getTypeFactory().createSqlType(org.apache.calcite.sql.type.SqlTypeName.DOUBLE), true), node)
                    : node;
                return rexBuilder.makeCall(SqlStdOperatorTable.CASE, rexBuilder.makeCall(CosmosOperators.IsNumber, raw),
                    rexBuilder.makeCall(comparison, number, Number(rexBuilder, member.Literal!, number)), rexBuilder.makeLiteral(otherwise));
            }

            // CASE WHEN IS_STRING(raw) THEN acc op ? ELSE TRUE END (3B): a comparison with a parameter, the conjunct's own
            // RexDynamicParam, through the conjunct's reading of the path that reads a string as itself, guarded as the number's
            // pair is, over the raw value or the document column's accessor, so that the filter beneath reads the comparison
            // beneath the arm's licence, its path a string there. None for an anchor, which no weakening reads.
            RexNode? CaseParameter(ServiceForm member, bool otherwise)
            {
                if (ComparisonOf(member.Test) is not { } comparison || PlaceSpellings.ParameterOf(member.Right) is not (var ordinal, false)
                    || parameters is null || parameters.TryGetValue(ordinal, out var parameter) == false
                    || Of(member.Path!) is not { Tested: { } raw } accessor || (ReferenceEquals(raw, accessor.Raw) || ReferenceEquals(raw, accessor.Retyped)) == false)
                    return null;

                // Through the one reader the string branch is fitted over and the grammar writes a parameter's comparison
                // through, the text, which the member was judged over.
                var node = RenderingRexGrammar.ParameterReaders.Select(r => accessor.Readers.GetValueOrDefault(r)).SingleOrDefault(n => n is not null);
                return node is null ? null : rexBuilder.makeCall(SqlStdOperatorTable.CASE, rexBuilder.makeCall(CosmosOperators.IsString, raw),
                    rexBuilder.makeCall(comparison, node, parameter), rexBuilder.makeLiteral(otherwise));
            }

            // A string as Calcite writes one beside the raw value: boxed beside a VARIANT field, which Calcite compares with a
            // bare string on no row it reads (raw VARIANT = lit), so that the filter the weakening is pushed in, reading it
            // back, reads the comparison its own conjunct holds; an ordering over the raw value of the path's text, as any
            // other path's, or where the conjunct reads no text of it, through its own cast of the field to a character type
            // (h15), or where neither, over the field, which the filter beneath reads back as the raw column's ordering.
            RexNode? StringComparison(SqlOperator comparison, RexNode raw, Accessor accessor, string literal)
            {
                var text = Text(rexBuilder, JsonValues.StringOf(literal));
                if (raw.getType()?.getSqlTypeName() != org.apache.calcite.sql.type.SqlTypeName.VARIANT)
                    return rexBuilder.makeCall(comparison, raw, text);

                if (ReferenceEquals(comparison, SqlStdOperatorTable.EQUALS) || ReferenceEquals(comparison, SqlStdOperatorTable.NOT_EQUALS))
                    return rexBuilder.makeCall(comparison, raw, rexBuilder.makeCast(rexBuilder.getTypeFactory().createSqlType(org.apache.calcite.sql.type.SqlTypeName.VARIANT), text));

                if (accessor.Readers.GetValueOrDefault(PredicateAtom.TextReader) is { } read)
                    return (RawValue(rexBuilder, read) ?? accessor.Retyped) is { } named ? rexBuilder.makeCall(comparison, named, text) : null;

                return rexBuilder.makeCall(comparison, accessor.Readers.OrderBy(r => r.Key, System.StringComparer.Ordinal).Select(r => r.Value)
                    .FirstOrDefault(n => n.getType() is { } type && org.apache.calcite.sql.type.SqlTypeUtil.inCharFamily(type)) ?? raw, text);
            }

            // Every member written or none: a junction with one unwritten is no junction of the form's.
            RexNode? Junction(SqlOperator connective, IReadOnlyList<RexNode?> members)
            {
                if (members.Count == 0 || members.Any(m => m is null))
                    return null;

                return members.Count == 1 ? members[0] : rexBuilder.makeCall(connective, members.Select(m => m!).ToArray());
            }

            // A string over the raw value; a number or a boolean through the accessor of the reader judged, typed as one.
            RexNode? Comparison(CosmosServiceTest op, string path, string literal, string? reader)
            {
                if (ComparisonOf(op) is not { } comparison || Of(path) is not { } accessor)
                    return null;

                var typed = reader is not null && accessor.Readers.GetValueOrDefault(reader) is { } node ? (RenderingRexGrammar.ClassOf(reader), node) : (null, null);
                return JsonValues.TypeOf(literal) switch
                {
                    JsonValues.StringType when accessor.Raw is { } raw => StringComparison(comparison, raw, accessor, literal),
                    JsonValues.IntegerType or JsonValues.FractionType when typed.Item1 == RenderingRexGrammar.NumberReader => rexBuilder.makeCall(comparison, typed.node, Number(rexBuilder, literal, typed.node)),
                    JsonValues.BooleanType when typed.Item1 == RenderingRexGrammar.BooleanReader => rexBuilder.makeCall(comparison, typed.node, rexBuilder.makeLiteral(literal == JsonValues.Of(true))),
                    _ => null,
                };
            }

            return Write(weakening);
        }

        /// <summary>
        /// A number as the literal Calcite's validator writes beside the term it is compared with: the exact literal it is,
        /// which the loader reads back as itself, or one a decimal cannot hold as the double it is spelled by, which the
        /// loader keeps approximate; and beside a term of an approximate type, <c>DOUBLE</c>, <c>REAL</c> or <c>FLOAT</c>, a
        /// literal of that type where the number's double is the number itself.
        /// </summary>
        /// <remarks>
        /// Calcite's simplifier takes every literal one term is compared with in a condition to be of one class, so a
        /// weakening's exact <c>5</c> landing over a view's own filter on the term's <c>2.0E0</c> failed to plan through a
        /// connection, <c>BigDecimal</c> against <c>Double</c> (<c>CosmosConnectionPlanningTests.AWeakeningOverAViewMeetsTheViewsOwnLiteral</c>).
        /// Written in the term's type it is the same value. Where the double is another number, 2.1, 0.1 or 2^53 + 1, the
        /// literal stays exact, so that the bound is the number the form holds and the service reads it as itself.
        /// </remarks>
        static RexNode Number(RexBuilder rexBuilder, string literal, RexNode? term)
        {
            if (JsonValues.ApproximateOf(literal) is { } approximate)
                return rexBuilder.makeApproxLiteral(new java.math.BigDecimal(approximate.ToString("R", CultureInfo.InvariantCulture)));

            var exact = new java.math.BigDecimal(JsonValues.NumberOf(literal).ToString(CultureInfo.InvariantCulture));
            return term?.getType() is { } type && org.apache.calcite.sql.type.SqlTypeUtil.isApproximateNumeric(type) && new java.math.BigDecimal(exact.doubleValue()).compareTo(exact) == 0
                ? rexBuilder.makeApproxLiteral(exact, rexBuilder.getTypeFactory().createSqlType(type.getSqlTypeName()))
                : rexBuilder.makeExactLiteral(exact);
        }

        static SqlOperator? ComparisonOf(CosmosServiceTest op) => op switch
        {
            CosmosServiceTest.Equal => SqlStdOperatorTable.EQUALS,
            CosmosServiceTest.NotEqual => SqlStdOperatorTable.NOT_EQUALS,
            CosmosServiceTest.Less => SqlStdOperatorTable.LESS_THAN,
            CosmosServiceTest.LessOrEqual => SqlStdOperatorTable.LESS_THAN_OR_EQUAL,
            CosmosServiceTest.Greater => SqlStdOperatorTable.GREATER_THAN,
            CosmosServiceTest.GreaterOrEqual => SqlStdOperatorTable.GREATER_THAN_OR_EQUAL,
            _ => null,
        };

        static SqlOperator? TestOf(CosmosServiceTest test) => test switch
        {
            CosmosServiceTest.IsDefined => CosmosOperators.IsDefined,
            CosmosServiceTest.IsNull => CosmosOperators.IsNull,
            CosmosServiceTest.IsPrimitive => CosmosOperators.IsPrimitive,
            CosmosServiceTest.IsString => CosmosOperators.IsString,
            CosmosServiceTest.IsNumber => CosmosOperators.IsNumber,
            CosmosServiceTest.IsBool => CosmosOperators.IsBool,
            CosmosServiceTest.IsObject => CosmosOperators.IsObject,
            CosmosServiceTest.IsArray => CosmosOperators.IsArray,
            _ => null,
        };

        /// <summary>
        /// A character literal of the text: in the type factory's default character set where that set encodes it, as
        /// <c>RexBuilder.makeLiteral</c> writes one, and otherwise in UTF-16, as Calcite's parser writes a Unicode literal.
        /// A path or a string written back holds what the statement's own literal held, a member named <c>名</c> among
        /// them, which the default set, ISO-8859-1, cannot hold.
        /// </summary>
        internal static RexLiteral Text(RexBuilder rexBuilder, string text) =>
            rexBuilder.getTypeFactory().getDefaultCharset().newEncoder().canEncode(text) ? rexBuilder.makeLiteral(text)
                : rexBuilder.makeCharLiteral(new org.apache.calcite.util.NlsString(text, org.apache.calcite.util.ConversionUtil.NATIVE_UTF16_CHARSET_NAME, SqlCollation.IMPLICIT));

        /// <summary>
        /// Names the raw value at the path a rendering reads, so that a comparison written over it is
        /// the one the service makes.
        /// </summary>
        /// <remarks>
        /// A <c>JSON_VALUE</c> or a <c>JSON_QUERY</c> is written as the adapter's raw accessor over its
        /// document and its path, typed <c>ANY</c> (<see cref="CosmosOperators.RawAccessor"/>), which is
        /// what says "the raw value at this path" rather than "its rendering": written over the accessor
        /// as it stands the translator would decline the comparison, rightly, since that node means the
        /// rendering everywhere else. No query can write that operator, so a statement's accessor typed
        /// <c>ANY</c>, Calcite's, is never taken for it (<see cref="CosmosRexShapes.IsStoredDocumentValue"/>).
        /// Any other call is re-typed in place. A field bound to one has none: a reference
        /// re-typed is lost to a host transposing the filter through the projection, and a cast to
        /// <c>ANY</c> is a query's own, which Calcite evaluates as the text it holds, so <c>'6'</c> is
        /// equal to a stored <c>6</c> through it where the raw value is not. Such a path is named by its
        /// accessor over the document column (<see cref="Accessor.Retyped"/>), or not at all.
        /// </remarks>
        internal static RexNode? RawValue(RexBuilder rexBuilder, RexNode accessor)
        {
            var any = rexBuilder.getTypeFactory().createSqlType(org.apache.calcite.sql.type.SqlTypeName.ANY);

            if (accessor is not RexCall call)
                return null;

            if (CosmosRexShapes.IsJsonValue(call))
                return rexBuilder.makeCall(any, CosmosOperators.RawAccessor, call.getOperands());

            if (CosmosRexShapes.IsJsonQuery(call) == false)
                return rexBuilder.makeCall(any, call.getOperator(), call.getOperands());

            // Its wrapper and behaviours are JSON_QUERY's, which the accessor has none of.
            var operands = new java.util.ArrayList();
            operands.add(call.getOperands().get(0));
            operands.add(call.getOperands().get(1));
            return rexBuilder.makeCall(any, CosmosOperators.RawAccessor, operands);
        }

    }

}
