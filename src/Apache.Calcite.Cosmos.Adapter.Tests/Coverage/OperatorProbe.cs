using System;
using System.Collections.Generic;
using System.Linq;

using Apache.Calcite.Cosmos.Adapter.Sql;
using Apache.Calcite.Cosmos.Facts;

using org.apache.calcite.jdbc;
using org.apache.calcite.rel;
using org.apache.calcite.rel.core;
using org.apache.calcite.rel.type;
using org.apache.calcite.rex;
using org.apache.calcite.sql;
using org.apache.calcite.sql.fun;
using org.apache.calcite.sql.parser;
using org.apache.calcite.sql.type;
using org.apache.calcite.sql.validate;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Coverage
{

    /// <summary>
    /// The completeness probe's call builder: for an operator, a call at each arity from 0 to 10 its operand count accepts,
    /// built with <c>RexBuilder.makeCall</c> over the probe's row, its operands drawn from the operator's own operand
    /// families where its checker states them (<c>DESIGN.md</c>, <i>An operator is known by what it is, and what Cosmos
    /// offers for it</i>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The row.</b> Each field is a document path read as its type, a field of each type the adapter reads a document's
    /// value as (<see cref="CosmosReadableTypes"/>) but a map and a multiset (<see cref="Owed"/>): text read as text, the
    /// numbers, the boolean and the datetimes typed, an array of strings, a geometry, the binaries, a UUID, a variant, an
    /// untyped value, an opaque one and the null type, and the document itself. The first operand of each family is the
    /// family's first field and the later ones literals of the family, each place's its own, so that a call reads a row; a
    /// second profile reads a field for every operand; and where the checker states no families, profiles of one type each
    /// are tried in a fixed order, each read both ways. The first profile <c>makeCall</c> accepts and the checker admits is
    /// the arity's sample. <see cref="Calls"/> builds each profile over other readings of a field too: its accessor, the
    /// accessor's text cast to its type as a provider writes it, and with no row, a literal and a parameter, bare or cast;
    /// it varies each operand over every type its family accepts, one operand at a time, and puts each literal the loader
    /// reads apart (<see cref="Classes"/>) where an approximate number stands. A cast is built as Calcite builds one, with
    /// its target type.
    /// </para>
    /// <para>
    /// <b>What it cannot build</b> it says, with the reason: an operand of a family the row holds no value of (an interval,
    /// a map, a multiset, a cursor, a time unit no special form supplies), or no call its checker admits. Those operators
    /// are "probe owed".
    /// </para>
    /// </remarks>
    internal sealed class OperatorProbe
    {

        /// <summary>A field of the probe's row: its path, its SQL type, how it is read, and what the declaration says of it.</summary>
        public sealed record Field(string Path, SqlTypeName Type, CosmosReading Reading, JsonClaim[] Claims);

        /// <summary>The probe's row, by ordinal.</summary>
        public static IReadOnlyList<Field> Row { get; } =
        [
            new("t0", SqlTypeName.VARCHAR, CosmosReading.Text, [new JsonClaim.OfType(JsonType.String), new JsonClaim.Characters(JsonCharacterBand.None)]),
            new("t1", SqlTypeName.VARCHAR, CosmosReading.Text, [new JsonClaim.OfType(JsonType.String), new JsonClaim.Characters(JsonCharacterBand.None)]),
            new("t2", SqlTypeName.VARCHAR, CosmosReading.Text, [new JsonClaim.OfType(JsonType.String), new JsonClaim.Characters(JsonCharacterBand.None)]),
            new("n0", SqlTypeName.INTEGER, CosmosReading.Typed, [new JsonClaim.OfType(JsonType.Integer)]),
            new("n1", SqlTypeName.INTEGER, CosmosReading.Typed, [new JsonClaim.OfType(JsonType.Integer)]),
            new("d0", SqlTypeName.DOUBLE, CosmosReading.Typed, [new JsonClaim.OfType(JsonType.Number)]),
            new("b0", SqlTypeName.BOOLEAN, CosmosReading.Typed, [new JsonClaim.OfType(JsonType.Boolean)]),
            new("dt0", SqlTypeName.DATE, CosmosReading.Typed, [new JsonClaim.OfType(JsonType.String)]),
            new("ts0", SqlTypeName.TIMESTAMP, CosmosReading.Typed, [new JsonClaim.OfType(JsonType.String)]),
            new("a0", SqlTypeName.ARRAY, CosmosReading.Typed, [new JsonClaim.OfType(JsonType.Array)]),
            new("g0", SqlTypeName.GEOMETRY, CosmosReading.Typed, [new JsonClaim.OfType(JsonType.Object)]),
            new("", SqlTypeName.VARCHAR, CosmosReading.Json, []),
            new("c0", SqlTypeName.CHAR, CosmosReading.Text, [new JsonClaim.OfType(JsonType.String), new JsonClaim.Characters(JsonCharacterBand.None)]),
            new("i8", SqlTypeName.TINYINT, CosmosReading.Typed, [new JsonClaim.OfType(JsonType.Integer)]),
            new("i16", SqlTypeName.SMALLINT, CosmosReading.Typed, [new JsonClaim.OfType(JsonType.Integer)]),
            new("i64", SqlTypeName.BIGINT, CosmosReading.Typed, [new JsonClaim.OfType(JsonType.Integer)]),
            new("m0", SqlTypeName.DECIMAL, CosmosReading.Typed, [new JsonClaim.OfType(JsonType.Number)]),
            new("f0", SqlTypeName.FLOAT, CosmosReading.Typed, [new JsonClaim.OfType(JsonType.Number)]),
            new("re0", SqlTypeName.REAL, CosmosReading.Typed, [new JsonClaim.OfType(JsonType.Number)]),
            new("tm0", SqlTypeName.TIME, CosmosReading.Typed, [new JsonClaim.OfType(JsonType.String)]),
            new("tz0", SqlTypeName.TIMESTAMP_TZ, CosmosReading.Typed, [new JsonClaim.OfType(JsonType.String)]),
            new("bn0", SqlTypeName.BINARY, CosmosReading.Typed, [new JsonClaim.OfType(JsonType.String)]),
            new("vb0", SqlTypeName.VARBINARY, CosmosReading.Typed, [new JsonClaim.OfType(JsonType.String)]),
            new("u0", SqlTypeName.UUID, CosmosReading.Typed, [new JsonClaim.OfType(JsonType.String)]),
            new("v0", SqlTypeName.VARIANT, CosmosReading.Typed, []),
            new("x0", SqlTypeName.ANY, CosmosReading.Typed, []),
            new("o0", SqlTypeName.OTHER, CosmosReading.Typed, []),
            new("z0", SqlTypeName.NULL, CosmosReading.Typed, [new JsonClaim.OfType(JsonType.Null)]),
            new("b1", SqlTypeName.BOOLEAN, CosmosReading.Typed, [new JsonClaim.OfType(JsonType.Boolean)]),
        ];

        /// <summary>The ordinal of the first integer field.</summary>
        public const int Integer = 3;

        /// <summary>The ordinal of the double field.</summary>
        public const int Double = 5;

        /// <summary>The ordinal of the boolean field.</summary>
        public const int Boolean = 6;

        /// <summary>The ordinal of the date field.</summary>
        public const int Date = 7;

        /// <summary>The ordinal of the timestamp field.</summary>
        public const int Timestamp = 8;

        /// <summary>The ordinal of the array field.</summary>
        public const int Array = 9;

        /// <summary>The ordinal of the geometry field.</summary>
        public const int Geometry = 10;

        /// <summary>The ordinal of the document itself.</summary>
        public const int Document = 11;

        /// <summary>The ordinal of the second boolean field, which a connective's second operand reads where it reads a field.</summary>
        public const int SecondBoolean = 28;

        /// <summary>The types a later pull request's profiles bring, which the row holds no field of (<c>TODO.md</c>, <i>What the completeness probe owes</i>).</summary>
        public static IReadOnlyList<SqlTypeName> Owed { get; } = [SqlTypeName.MAP, SqlTypeName.MULTISET];

        /// <summary>The types <c>JSON_VALUE</c> reads a document's scalar as, with a <c>RETURNING</c> clause or none.</summary>
        static readonly HashSet<string> Returned =
        [
            "VARCHAR", "CHAR", "TINYINT", "SMALLINT", "INTEGER", "BIGINT", "DECIMAL", "FLOAT", "REAL", "DOUBLE", "BOOLEAN", "DATE", "TIME", "TIMESTAMP",
        ];

        /// <summary>The types a text is cast to, the provider's way of reading a scalar of the type: the returned ones, a time zone's timestamp, the binaries and a UUID.</summary>
        static readonly HashSet<string> CastFromText = [.. Returned, "TIMESTAMP_TZ", "BINARY", "VARBINARY", "UUID"];

        /// <summary>The most operands a sample is built with.</summary>
        public const int MaxArity = 10;

        readonly JavaTypeFactoryImpl _types = new();
        readonly RexBuilder _rex;
        SqlValidatorImpl? _validator;

        /// <summary>Initializes a builder over a type factory and a Rex builder of its own.</summary>
        public OperatorProbe()
        {
            _rex = new RexBuilder(_types);
        }

        /// <summary>Gets the builder's Rex builder.</summary>
        public RexBuilder Rex => _rex;

        /// <summary>Gets the builder's type factory.</summary>
        public JavaTypeFactoryImpl Types => _types;

        /// <summary>The paths the row's fields address, by ordinal, the document's the root.</summary>
        public static IReadOnlyList<CosmosPath?> Paths { get; } = [.. Row.Select(f => f.Path.Length == 0 ? CosmosPath.Root("c") : CosmosPath.Root("c").Property(f.Path))];

        /// <summary>What the declaration says of each field's path.</summary>
        public static JsonFactSet Facts { get; } = new JsonFactTheory(
            [.. Row.Where(f => f.Path.Length > 0).SelectMany(f => f.Claims.Select(claim => JsonFactRule.Unconditional(new JsonFact(JsonDocumentPath.Root.Property(f.Path), claim))))]).Derive(null);

        /// <summary>The type of a field of the row.</summary>
        public RelDataType TypeOf(int ordinal)
        {
            var type = Row[ordinal].Type switch
            {
                var name when name == SqlTypeName.ARRAY => _types.createArrayType(_types.createSqlType(SqlTypeName.VARCHAR), -1),
                var name when name == SqlTypeName.DECIMAL => _types.createSqlType(name, 19, 4),
                var name => _types.createSqlType(name),
            };

            return _types.createTypeWithNullability(type, true);
        }

        /// <summary>A reference to a field of the row.</summary>
        public RexNode Ref(int ordinal) => _rex.makeInputRef(TypeOf(ordinal), ordinal);

        /// <summary>
        /// A sample call of an operator at each arity its count accepts, the smallest first, each the first profile
        /// <c>makeCall</c> accepts; an arity no profile builds has none.
        /// </summary>
        /// <param name="op">The operator.</param>
        public IReadOnlyList<RexNode> Samples(SqlOperator op)
        {
            var samples = new List<RexNode>();
            foreach (var arity in Arities(op))
                if (Build(op, arity) is { } call)
                    samples.Add(call);

            return samples;
        }

        /// <summary>
        /// Every call the profiles build for an operator at each of the two smallest arities its count accepts, and the first
        /// at each past them, each once: over the row's fields, over the document's accessors (<see cref="Accessor"/>), over an
        /// accessor's text cast to the field's type (<see cref="CastAccessor"/>), and with no row, over literals
        /// (<see cref="Literal(int)"/>), parameters (<see cref="Parameter"/>) and parameters cast to the field's type
        /// (<see cref="CastParameter"/>). A call a profile
        /// builds is kept only where the operator's checker admits its operands' types (<see cref="Admits"/>), as no plan
        /// carries one it refuses; a special form is built as Calcite builds it. A cast is built with its target type
        /// (<see cref="Casts"/>).
        /// </summary>
        /// <param name="op">The operator.</param>
        public IReadOnlyList<RexNode> Calls(SqlOperator op) => Collect(op, out _);

        /// <summary>The calls <see cref="Calls"/> keeps, and how many a profile built that the operator's checker refuses.</summary>
        IReadOnlyList<RexNode> Collect(SqlOperator op, out int refused)
        {
            var calls = new List<RexNode>();
            var refusals = 0;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            bool Keep(Func<RexNode?> build)
            {
                try
                {
                    if (build() is RexCall call && seen.Add(call.toString()))
                    {
                        calls.Add(call);
                        return true;
                    }
                }
                catch (Exception)
                {
                    // The profile is not one the operator's return type inference accepts.
                }

                return false;
            }

            if (op is SqlCastFunction)
            {
                foreach (var read in new Func<int, RexNode>[] { Ref, Accessor, TextAccessor, Literal, Parameter })
                    foreach (var call in Casts(op, read))
                        Keep(() => call);

                refused = 0;
                return calls;
            }

            // A special form is Calcite's own, as its convertlets and rules build it; any other profile is asked of the checker.
            RexNode? Made(IReadOnlyList<RexNode> operands, IReadOnlyList<IReadOnlyList<RexNode>> specials)
            {
                if (Special(op, operands) is { } special)
                    return special;

                var call = _rex.makeCall(op, operands.ToArray());
                if (specials.Any(s => s.SequenceEqual(operands)) || Admits(op, operands))
                    return call;

                refusals++;
                return null;
            }

            var arities = Arities(op).ToList();
            foreach (var (read, first) in new Func<int, RexNode>[] { Ref, Accessor, CastAccessor, Literal, Parameter, CastParameter }.Select((read, i) => (read, i == 0)))
                foreach (var arity in arities)
                {
                    var kept = calls.Count;
                    var before = refusals;
                    var specials = Specials(op, arity, read).ToList();
                    foreach (var operands in Profiles(op, arity, read).Concat(Varied(op, arity, read)))
                        if (operands is not null && (arities.IndexOf(arity) < 2 || calls.Count == kept))
                            Keep(() => Made(operands, specials));

                    // Where the checker refuses every profile of an arity, the row's fields give the first call it admits.
                    if (calls.Count == kept && refusals > before && first && arity <= 3)
                        foreach (var ordinals in Tuples(arity))
                            if (Keep(() => Made([.. ordinals.Select(Ref)], [])))
                                break;
                }

            // Operands of one type where the checker states none, a raw value and its keys, and the literals the loader reads apart.
            foreach (var operands in new Func<int, RexNode>[] { Ref, Accessor, CastAccessor, Literal, Parameter, CastParameter }.SelectMany(read => Alike(op, read))
                .Concat(arities.Take(2).SelectMany(arity => Keyed(op, arity).Concat(Classed(op, arity)))))
                Keep(() => Made(operands, []));

            refused = refusals;
            return calls;
        }

        /// <summary>Every tuple of an arity over the first field of each type the row holds, the document's excepted, in ordinal order.</summary>
        static IEnumerable<int[]> Tuples(int arity) =>
            arity == 0 ? [[]] : Tuples(arity - 1).SelectMany(head => Typed.Select(ordinal => (int[])[.. head, ordinal]));

        /// <summary>The first field of each type the row's first fields hold, the document's excepted, which a last resort's tuples are drawn from.</summary>
        static readonly int[] Typed = [.. Enumerable.Range(0, Document).GroupBy(ordinal => Row[ordinal].Type).Select(g => g.First())];

        /// <summary>The first field of each type the row holds, the document's excepted, in the row's order.</summary>
        static readonly int[] Kinds = [.. Enumerable.Range(0, Row.Count).Where(ordinal => ordinal != Document).GroupBy(ordinal => Row[ordinal].Type).Select(g => g.First())];

        /// <summary>
        /// The row's fields a family accepts, the first of each type in the row's order, read off the family's own type names in
        /// Calcite's type system; every type for <c>ANY</c>, <c>IGNORE</c> or a family the checker leaves unstated.
        /// </summary>
        static IReadOnlyList<int> FieldsOf(SqlTypeFamily? family)
        {
            if (family is null || family.name() is "ANY" or "IGNORE")
                return Kinds;

            var names = family.getTypeNames().toArray().Cast<SqlTypeName>().Select(t => t.getName()).ToHashSet(StringComparer.Ordinal);
            return [.. Kinds.Where(ordinal => names.Contains(Row[ordinal].Type.getName()))];
        }

        /// <summary>
        /// A profile for every type each operand's family accepts beyond the one the profile reads: each operand in turn read as
        /// a field of that type, the others as the profile reads them; none where the checker states no families.
        /// </summary>
        IEnumerable<IReadOnlyList<RexNode>?> Varied(SqlOperator op, int arity, Func<int, RexNode> read)
        {
            if (arity == 0 || OnlySpecials(op) || Families(op.getOperandTypeChecker(), arity) is not { } families)
                yield break;

            if (Of(families, fieldsOnly: true, read) is not { } profile)
                yield break;

            for (var i = 0; i < families.Count; i++)
                foreach (var ordinal in FieldsOf(families[i]))
                {
                    var operand = read(ordinal);
                    if (operand.getType().getSqlTypeName() == profile[i].getType().getSqlTypeName())
                        continue;

                    yield return [.. profile.Take(i), operand, .. profile.Skip(i + 1)];
                }
        }

        /// <summary>The literal profiles with one of the loader's literal classes (<see cref="Classes"/>) in each place whose family accepts an approximate number.</summary>
        IEnumerable<IReadOnlyList<RexNode>> Classed(SqlOperator op, int arity)
        {
            if (arity == 0 || OnlySpecials(op))
                yield break;

            var families = Families(op.getOperandTypeChecker(), arity) ?? [.. Enumerable.Repeat<SqlTypeFamily?>(SqlTypeFamily.APPROXIMATE_NUMERIC, arity)];
            if (Of(families, fieldsOnly: true, Literal) is not { } profile)
                yield break;

            for (var i = 0; i < families.Count; i++)
                if (families[i] is null || families[i]!.name() is "ANY" or "IGNORE" || families[i]!.getTypeNames().contains(SqlTypeName.DOUBLE))
                    foreach (var literal in Classes())
                        yield return [.. profile.Take(i), literal, .. profile.Skip(i + 1)];
        }

        /// <summary>
        /// Whether an operator's checker admits operands of these types, asked through Calcite's own call binding as its
        /// validator asks it of a call a statement names, with no coercion, which would wrap a refused operand in a cast:
        /// a literal stands as its own node, a parameter as one, and any other operand as a name typed as it is. An
        /// operator that states no checker and overrides no check is asked nothing, as Calcite builds its calls itself.
        /// </summary>
        internal bool Admits(SqlOperator op, IReadOnlyList<RexNode> operands)
        {
            var check = op.getClass().getMethod("checkOperandTypes", java.lang.Class.forName("org.apache.calcite.sql.SqlCallBinding"), java.lang.Boolean.TYPE);
            if (op.getOperandTypeChecker() is null && check.getDeclaringClass().getName() == "org.apache.calcite.sql.SqlOperator")
                return true;

            _validator ??= (SqlValidatorImpl)SqlValidatorUtil.newValidator(SqlStdOperatorTable.instance(),
                new org.apache.calcite.prepare.CalciteCatalogReader(CalciteSchema.createRootSchema(false, false), java.util.Collections.emptyList(), _types, new org.apache.calcite.config.CalciteConnectionConfigImpl(new java.util.Properties())),
                _types, SqlValidator.Config.DEFAULT.withTypeCoercionEnabled(false));
            var nodes = new SqlNode[operands.Count];
            for (var i = 0; i < operands.Count; i++)
            {
                SqlNode name = new SqlIdentifier("o" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), SqlParserPos.ZERO);
                try
                {
                    nodes[i] = operands[i] switch
                    {
                        RexLiteral literal when literal.isNull() == false => org.apache.calcite.rel.rel2sql.SqlImplementor.toSql(literal),
                        RexDynamicParam parameter => new SqlDynamicParam(parameter.getIndex(), SqlParserPos.ZERO),
                        _ => name,
                    };
                }
                catch (Exception)
                {
                    // A literal the SQL writer cannot spell, a search argument among them, stands as a name of its type.
                    nodes[i] = name;
                }

                _validator.setValidatedNodeType(nodes[i], operands[i].getType());
            }

            try
            {
                return op.checkOperandTypes(new SqlCallBinding(_validator, _validator.getEmptyScope(), op.createCall(SqlParserPos.ZERO, nodes)), false);
            }
            catch (Exception)
            {
                // The check refuses the call by raising, as a statement naming it fails to validate.
                return false;
            }
        }

        /// <summary>The fields a cast is built over, one of each scalar type a text is cast to, text first.</summary>
        static readonly int[] Scalars = [0, Integer, Double, Boolean, Date, Timestamp, .. Enumerable.Range(Document + 1, Row.Count - Document - 1).Where(TextAccessible)];

        /// <summary>
        /// A cast operator's calls over a reading of each scalar field, built as Calcite builds one, with one operand and
        /// the target type: the field's own type, the same not null, and text.
        /// </summary>
        IEnumerable<RexNode> Casts(SqlOperator op, Func<int, RexNode> read)
        {
            foreach (var ordinal in Scalars)
                foreach (var target in new[] { TypeOf(ordinal), _types.createTypeWithNullability(TypeOf(ordinal), false), Nullable(SqlTypeName.VARCHAR) })
                {
                    RexNode? call;
                    try
                    {
                        call = _rex.makeCall(target, op, java.util.Arrays.asList(read(ordinal)));
                    }
                    catch (Exception)
                    {
                        // Calcite builds no cast of this operand to this type.
                        call = null;
                    }

                    if (call is not null)
                        yield return call;
                }
        }

        /// <summary>Whether a field of the row is a document's scalar the accessor reads typed as the field.</summary>
        static bool Accessible(int ordinal) => Row[ordinal].Path.Length > 0 && Returned.Contains(Row[ordinal].Type.getName());

        /// <summary>Whether a field of the row is a document's scalar a cast of the accessor's text reads.</summary>
        static bool TextAccessible(int ordinal) => Row[ordinal].Path.Length > 0 && CastFromText.Contains(Row[ordinal].Type.getName());

        /// <summary>A field of the row read through the document's accessor, <c>JSON_VALUE</c> typed as the field, where one reads it; the field itself otherwise.</summary>
        public RexNode Accessor(int ordinal) => Accessible(ordinal)
            ? _rex.makeCall(TypeOf(ordinal), SqlStdOperatorTable.JSON_VALUE, java.util.Arrays.asList(Ref(Document), Text("$." + Row[ordinal].Path)))
            : Ref(ordinal);

        /// <summary>A field of the row read through the document's accessor as text, as Calcite types <c>JSON_VALUE</c> with no <c>RETURNING</c>; the field itself where no accessor reads it.</summary>
        public RexNode TextAccessor(int ordinal) => TextAccessible(ordinal)
            ? _rex.makeCall(Nullable(SqlTypeName.VARCHAR), SqlStdOperatorTable.JSON_VALUE, java.util.Arrays.asList(Ref(Document), Text("$." + Row[ordinal].Path)))
            : Ref(ordinal);

        /// <summary>A field of the row read as a provider reads it, <c>CAST(JSON_VALUE(doc, path) AS T)</c> to the field's type; the field itself where no accessor reads it.</summary>
        public RexNode CastAccessor(int ordinal) => TextAccessible(ordinal)
            ? _rex.makeAbstractCast(TypeOf(ordinal), TextAccessor(ordinal), false)
            : Ref(ordinal);

        /// <summary>
        /// A literal of a field's type, read with no row: a value of each type a literal spells, the document's an empty
        /// object's, and a typed null where no literal spells one, a geometry's, a variant's, an untyped value's and the
        /// null type's own.
        /// </summary>
        public RexNode Literal(int ordinal) => Literal(ordinal, 1);

        /// <summary>
        /// A literal of a field's type in an operand's place, each place's its own and in order, a boolean's in turn: two
        /// bounds of one value make a range planning folds to an equality.
        /// </summary>
        RexNode Literal(int ordinal, int index) => Row[ordinal].Type.getName() switch
        {
            "INTEGER" => Number(index),
            "TINYINT" or "SMALLINT" or "BIGINT" => _rex.makeExactLiteral(new java.math.BigDecimal(index), TypeOf(ordinal)),
            "DECIMAL" => _rex.makeExactLiteral(new java.math.BigDecimal(index + 1.5), TypeOf(ordinal)),
            "DOUBLE" => _rex.makeApproxLiteral(new java.math.BigDecimal(index + 1.5)),
            "FLOAT" or "REAL" => _rex.makeApproxLiteral(new java.math.BigDecimal(index + 1.5), TypeOf(ordinal)),
            "BOOLEAN" => _rex.makeLiteral(index % 2 == 1),
            "DATE" => _rex.makeDateLiteral(new org.apache.calcite.util.DateString(2020, 1, index + 1)),
            "TIME" => _rex.makeTimeLiteral(new org.apache.calcite.util.TimeString(3, 4, index + 4), 0),
            "TIMESTAMP" => _rex.makeTimestampLiteral(new org.apache.calcite.util.TimestampString(2020, 1, index + 1, 3, 4, 5), 0),
            "TIMESTAMP_TZ" => _rex.makeTimestampTzLiteral(new org.apache.calcite.util.TimestampWithTimeZoneString(2020, 1, index + 1, 3, 4, 5, "GMT+00:00"), 0),
            "BINARY" => _rex.makeBinaryLiteral(new org.apache.calcite.avatica.util.ByteString(new byte[] { (byte)index })),
            "VARBINARY" => _rex.makeLiteral(new org.apache.calcite.avatica.util.ByteString(new byte[] { (byte)index }), _types.createSqlType(SqlTypeName.VARBINARY)),
            "UUID" => _rex.makeUuidLiteral(new java.util.UUID(0, index)),
            "ARRAY" => _rex.makeCall(SqlStdOperatorTable.ARRAY_VALUE_CONSTRUCTOR, Text(Word(index))),
            "GEOMETRY" or "VARIANT" or "ANY" or "OTHER" or "NULL" => _rex.makeNullLiteral(TypeOf(ordinal)),
            _ => Text(ordinal == Document ? "{}" : Word(index)),
        };

        /// <summary>The text an operand's place holds where it holds a literal: <c>x</c> for the second, <c>y</c> and <c>z</c> for the next two, and <c>z4</c> and on, in order.</summary>
        static string Word(int index) => index < 4 ? ((char)('w' + index)).ToString() : "z" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>
        /// The literals the loader reads apart, each a class of its own (<c>DESIGN.md</c>, <i>An operator is known by what it
        /// is</i>): a double fraction no decimal holds, <c>9.99E0</c>; a negative zero; a <c>REAL</c> its float does not hold,
        /// <c>0.1</c>; and an approximate number past 2^96, <c>1E29</c>.
        /// </summary>
        public IReadOnlyList<RexNode> Classes() =>
        [
            _rex.makeApproxLiteral(new java.math.BigDecimal("9.99")),
            _rex.makeApproxLiteral(java.lang.Double.valueOf(-0.0), _types.createSqlType(SqlTypeName.DOUBLE)),
            _rex.makeApproxLiteral(new java.math.BigDecimal("0.1"), _types.createSqlType(SqlTypeName.REAL)),
            _rex.makeApproxLiteral(new java.math.BigDecimal("1E29")),
        ];

        /// <summary>A parameter of a field's type, read with no row.</summary>
        public RexNode Parameter(int ordinal) => _rex.makeDynamicParam(TypeOf(ordinal), ordinal);

        /// <summary>A parameter cast to a field's type, as a provider sends one, <c>CAST(? AS T)</c>.</summary>
        public RexNode CastParameter(int ordinal) => _rex.makeAbstractCast(TypeOf(ordinal), Parameter(ordinal), false);

        RelDataType Nullable(SqlTypeName name) => _types.createTypeWithNullability(_types.createSqlType(name), true);

        /// <summary>The operator's sample call: its smallest arity that builds a call its checker admits; none where no arity builds one.</summary>
        /// <param name="op">The operator.</param>
        public RexNode? Sample(SqlOperator op) => Arities(op).Select(arity => Build(op, arity)).FirstOrDefault(call => call is not null);

        /// <summary>Why an operator has no sample where its other profiles build calls, which no profile over the row's fields does.</summary>
        public const string NoSample = "no profile over the row's fields builds a call its checker admits";

        /// <summary>Why no sample of an operator builds, for the "probe owed" list; none where one does.</summary>
        /// <param name="op">The operator.</param>
        public string? Unbuilt(SqlOperator op)
        {
            if (Collect(op, out var refused).Count > 0)
                return null;
            if (refused > 0)
                return "no profile builds a call its checker admits";
            if (Sample(op) is not null)
                return null;

            var arities = Arities(op).ToList();
            if (arities.Count == 0)
                return "no arity from 0 to 10 its count accepts";

            var families = arities.Select(arity => Families(op.getOperandTypeChecker(), arity)).FirstOrDefault(f => f is not null);
            return families is null
                ? "no profile builds a call and its checker states no families"
                : "an operand of a family the probe holds no value of: " + string.Join(", ", families.Where(f => Operand(f, 0, true, Ref) is null).Select(f => f?.name() ?? "unstated").Distinct());
        }

        /// <summary>
        /// The probe's row with every field typed as the row types it and none nullable, as though each path were present: the
        /// row an aggregate's samples are typed and admitted over, and the crossing's, which says what the adapter writes of an
        /// aggregate whose argument is present. No connection delivers it, since a reading is nullable wherever its expression
        /// is, so the completeness probe asks a delivered call over the row its statement reads (<see cref="OperatorDelivery.Input"/>).
        /// </summary>
        public RelDataType InputRowType()
        {
            var builder = _types.builder();
            for (var ordinal = 0; ordinal < Row.Count; ordinal++)
                builder.add(Row[ordinal].Path.Length == 0 ? "doc" : Row[ordinal].Path, _types.createTypeWithNullability(TypeOf(ordinal), false));

            return builder.build();
        }

        /// <summary>
        /// An aggregate's sample calls over <see cref="InputRowType"/>: at each arity its count accepts, one argument list a
        /// type the row holds, the field of the family its checker states first and then the integers, each the call
        /// Calcite's own inference types where its checker admits the fields' types (<see cref="Admits"/>); an argument
        /// list it does not type or admit has none. <c>COUNT</c> also has the call of no argument, which is how a plan
        /// carries <c>COUNT(*)</c>.
        /// </summary>
        /// <param name="aggregate">The aggregate.</param>
        public IReadOnlyList<AggregateCall> AggregateSamples(SqlAggFunction aggregate)
        {
            var input = InputRowType();
            var samples = new List<AggregateCall>();
            foreach (var arity in (aggregate == SqlStdOperatorTable.COUNT ? Arities(aggregate).Prepend(0) : Arities(aggregate)).Distinct())
                foreach (var ordinal in StatedField(aggregate, arity) is { } stated ? AggregateFields.Where(f => f != stated).Prepend(stated) : AggregateFields)
                {
                    var arguments = Enumerable.Range(0, arity).Select(i => ordinal == Integer ? ordinal + Math.Min(i, 1) : ordinal).ToList();
                    try
                    {
                        var types = java.util.Arrays.asList([.. arguments.Select(i => (object)((RelDataTypeField)input.getFieldList().get(i)).getType())]);
                        if (arity > 0 && Admits(aggregate, [.. arguments.Select(i => _rex.makeInputRef(((RelDataTypeField)input.getFieldList().get(i)).getType(), i))]) == false)
                            continue;

                        var type = aggregate.inferReturnType(new Aggregate.AggCallBinding(_types, aggregate, java.util.Collections.emptyList(), types, false, false));
                        var list = java.util.Arrays.asList([.. arguments.Select(i => (object)java.lang.Integer.valueOf(i))]);
                        samples.Add(AggregateCall.create(aggregate, false, false, false, com.google.common.collect.ImmutableList.of(), list, -1, null, RelCollations.EMPTY, type, "a"));
                    }
                    catch (Exception)
                    {
                        // Calcite's inference does not type the aggregate over these fields; the next are tried.
                    }

                    if (arity == 0)
                        break;
                }

            return samples;
        }

        /// <summary>The fields an aggregate's arguments are drawn from, one of each type the row holds, in the order they are tried.</summary>
        static readonly int[] AggregateFields = [.. new[] { Integer, Double, 0, Boolean, Timestamp, Date, Array, Geometry }.Union(Kinds)];

        /// <summary>The field of the family an operator's checker states for its first operand at an arity; none where it states none, or any type, or one the row holds no field of.</summary>
        int? StatedField(SqlOperator op, int arity) =>
            arity > 0 && Families(op.getOperandTypeChecker(), arity) is [{ } family, ..] && family.name() is not ("ANY" or "IGNORE" or "NULL")
                && Operand(family, 0, true, Ref) is RexInputRef field
                ? field.getIndex()
                : null;

        /// <summary>
        /// The arities from 0 to 10 an operator's count accepts; a datetime subtraction's two, since its count is the
        /// parse tree's, which holds the interval qualifier the Rex call carries as its type.
        /// </summary>
        static IEnumerable<int> Arities(SqlOperator op)
        {
            if (op is SqlDatetimeSubtractionOperator)
            {
                yield return 2;
                yield break;
            }

            SqlOperandCountRange range;
            try
            {
                range = op.getOperandCountRange();
            }
            catch (Exception)
            {
                yield break;
            }

            var least = Math.Max(0, range.getMin());
            var most = range.getMax() < 0 ? MaxArity : Math.Min(range.getMax(), MaxArity);
            for (var arity = least; arity <= Math.Min(most, MaxArity); arity++)
                if (range.isValidCount(arity))
                    yield return arity;
        }

        /// <summary>
        /// The first profile of an arity over the row's fields that <c>makeCall</c> accepts and the operator's checker admits
        /// (<see cref="Admits"/>), a special form as Calcite builds it, each operand varied over its family's types after the
        /// profiles; where the checker refuses every one, the first tuple of the row's fields it admits, as <see cref="Calls"/>
        /// takes it.
        /// </summary>
        RexNode? Build(SqlOperator op, int arity)
        {
            if (op is SqlCastFunction)
                return Casts(op, Ref).FirstOrDefault();

            var specials = Specials(op, arity, Ref).ToList();
            var refused = false;
            RexNode? Admitted(IReadOnlyList<RexNode> operands, bool special)
            {
                try
                {
                    if (Special(op, operands) is RexCall made)
                        return made;

                    var call = _rex.makeCall(op, operands.ToArray());
                    if (call is RexCall && (special || Admits(op, operands)))
                        return call;

                    refused |= call is RexCall;
                }
                catch (Exception)
                {
                    // The profile is not one the operator's return type inference accepts; the next is tried.
                }

                return null;
            }

            foreach (var operands in Profiles(op, arity, Ref).Concat(Keyed(op, arity)).Concat(Varied(op, arity, Ref)))
                if (operands is not null && Admitted(operands, specials.Any(s => s.SequenceEqual(operands))) is { } call)
                    return call;

            if (refused && arity <= 3)
                foreach (var ordinals in Tuples(arity))
                    if (Admitted([.. ordinals.Select(Ref)], false) is { } call)
                        return call;

            return null;
        }

        /// <summary>
        /// A call written by the Rex builder's own form where it has one, its operands as the profile gives them: a search
        /// as <c>makeIn</c> writes it, and a subtraction of two datetimes typed as the interval of days its qualifier names,
        /// as Calcite's convertlet types it.
        /// </summary>
        RexNode? Special(SqlOperator op, IReadOnlyList<RexNode> operands)
        {
            if (op == SqlStdOperatorTable.SEARCH && operands.Count == 2)
                return _rex.makeIn(Ref(0), java.util.Arrays.asList(Text("x"), Text("y"), Text("z")));
            if (op == SqlStdOperatorTable.MINUS_DATE && operands.Count == 2)
                return _rex.makeCall(_types.createTypeWithNullability(_types.createSqlIntervalType(Days), true), op, java.util.Arrays.asList(operands[0], operands[1]));

            return null;
        }

        /// <summary>
        /// The operand lists tried at an arity, in order: the special forms an operator's kind needs, then its families
        /// (a field for each family's first operand and literals after it, then a field for every operand), then one type
        /// each, read the same two ways, then a field of each type the row holds followed by numbers.
        /// </summary>
        IEnumerable<IReadOnlyList<RexNode>?> Profiles(SqlOperator op, int arity, Func<int, RexNode> read)
        {
            if (arity == 0)
            {
                yield return [];
                yield break;
            }

            foreach (var special in Specials(op, arity, read))
                yield return special;
            if (OnlySpecials(op))
                yield break;

            var families = Families(op.getOperandTypeChecker(), arity);
            if (families is not null)
            {
                yield return Of(families, fieldsOnly: false, read);
                yield return Of(families, fieldsOnly: true, read);
            }

            foreach (var family in Fallbacks)
            {
                yield return Of([.. Enumerable.Repeat(family, arity)], fieldsOnly: false, read);
                yield return Of([.. Enumerable.Repeat(family, arity)], fieldsOnly: true, read);
            }

            foreach (var ordinal in Kinds)
                yield return [read(ordinal), .. Enumerable.Range(0, arity - 1).Select(i => Number(i + 1))];
        }

        /// <summary>A <c>RETURNING ANY</c> followed by keys, at an arity of one or more.</summary>
        IEnumerable<IReadOnlyList<RexNode>> Keyed(SqlOperator op, int arity) =>
            arity == 0 || OnlySpecials(op) ? [] : [[Raw("r0"), .. Enumerable.Range(0, arity - 1).Select(i => Text(i == 0 ? "k" : "k" + (i + 1)))]];

        /// <summary>
        /// Operands of one type, for an operator whose checker states no families: at its smallest arity of two or more, a
        /// field of each type the row holds in every place, then the field followed by literals of its type.
        /// </summary>
        IEnumerable<IReadOnlyList<RexNode>> Alike(SqlOperator op, Func<int, RexNode> read) =>
            OnlySpecials(op) ? [] : Arities(op).Where(arity => arity > 1).Take(1).Where(arity => Families(op.getOperandTypeChecker(), arity) is null)
                .SelectMany(arity => Kinds.SelectMany(ordinal => (IReadOnlyList<RexNode>[])
                [
                    [.. Enumerable.Repeat(read(ordinal), arity)],
                    [read(ordinal), .. Enumerable.Range(1, arity - 1).Select(i => Literal(ordinal, i))],
                ]));

        /// <summary>The families tried, one type a profile, where the checker states none.</summary>
        static readonly SqlTypeFamily[] Fallbacks =
        [
            SqlTypeFamily.CHARACTER, SqlTypeFamily.INTEGER, SqlTypeFamily.APPROXIMATE_NUMERIC, SqlTypeFamily.BOOLEAN,
            SqlTypeFamily.DATE, SqlTypeFamily.TIMESTAMP, SqlTypeFamily.ARRAY, SqlTypeFamily.GEO, SqlTypeFamily.ANY,
            SqlTypeFamily.DECIMAL, SqlTypeFamily.TIME, SqlTypeFamily.BINARY, SqlTypeFamily.UUID, SqlTypeFamily.VARIANT,
        ];

        /// <summary>
        /// Whether an operator's calls are its specials alone: a datetime subtraction and an integer quotient, which Calcite
        /// builds over datetimes and integers only, though their checkers admit more; and an item, whose index the
        /// validator types against its base.
        /// </summary>
        static bool OnlySpecials(SqlOperator op) =>
            op is SqlDatetimeSubtractionOperator || op == SqlStdOperatorTable.DIVIDE_INTEGER || op == SqlStdOperatorTable.CHECKED_DIVIDE_INTEGER
            || op.getKind().name() == nameof(SqlKind.__Enum.ITEM);

        /// <summary>The qualifier of an interval of days.</summary>
        static SqlIntervalQualifier Days { get; } = new(org.apache.calcite.avatica.util.TimeUnit.DAY, null, org.apache.calcite.sql.parser.SqlParserPos.ZERO);

        /// <summary>
        /// The operand lists an operator's kind needs, which no family states: a flag, a path, a pattern; two datetimes of a
        /// type, or a datetime and a day, for a datetime subtraction; two integers for an integer quotient; an integer index
        /// into an array or a document value, and for <c>ITEM</c> alone a map's character key, since the library's item
        /// operators take an integer only.
        /// </summary>
        IEnumerable<IReadOnlyList<RexNode>> Specials(SqlOperator op, int arity, Func<int, RexNode> read)
        {
            if (op is SqlDatetimeSubtractionOperator && arity == 2)
                foreach (var datetime in new[] { Timestamp, Date })
                    yield return [read(datetime), op == SqlInternalOperators.MINUS_DATE2 ? _rex.makeIntervalLiteral(new java.math.BigDecimal(86400000), Days) : read(datetime)];
            if ((op == SqlStdOperatorTable.DIVIDE_INTEGER || op == SqlStdOperatorTable.CHECKED_DIVIDE_INTEGER) && arity == 2)
            {
                yield return [read(Integer), Number(2)];
                yield return [read(Integer), read(Integer + 1)];
            }

            if (op.getName() is "JSON_VALUE" or "JSON_EXISTS" && arity >= 2)
                yield return [Ref(Document), Text("$.r0"), .. Enumerable.Range(0, arity - 2).Select(_ => _rex.makeFlag(SqlJsonQueryEmptyOrErrorBehavior.NULL))];
            if (op.getName() == "JSON_QUERY" && arity == 5)
                yield return [Ref(Document), Text("$.q"), _rex.makeFlag(SqlJsonQueryWrapperBehavior.WITHOUT_ARRAY), _rex.makeFlag(SqlJsonQueryEmptyOrErrorBehavior.NULL), _rex.makeFlag(SqlJsonQueryEmptyOrErrorBehavior.NULL)];

            switch (op.getKind().name())
            {
                case nameof(SqlKind.__Enum.TRIM) when arity == 3:
                    yield return [_rex.makeFlag(SqlTrimFunction.Flag.BOTH), Text(" "), read(0)];
                    break;
                case nameof(SqlKind.__Enum.EXTRACT) when arity == 2:
                    yield return [_rex.makeFlag(org.apache.calcite.avatica.util.TimeUnitRange.YEAR), read(Date)];
                    yield return [_rex.makeFlag(org.apache.calcite.avatica.util.TimeUnitRange.YEAR), read(Timestamp)];
                    break;
                case nameof(SqlKind.__Enum.LIKE) or nameof(SqlKind.__Enum.SIMILAR) or nameof(SqlKind.__Enum.RLIKE) when arity >= 2:
                    yield return [read(0), Text("a%"), .. Enumerable.Range(0, arity - 2).Select(_ => Text("\\"))];
                    break;
                case nameof(SqlKind.__Enum.ITEM) when arity == 2:
                    yield return [read(Array), Number(1)];
                    yield return [Raw("r0"), Number(1)];
                    if (op == SqlStdOperatorTable.ITEM)
                        yield return [Raw("r0"), Text("k")];
                    break;
                case nameof(SqlKind.__Enum.CASE) when arity >= 3 && arity % 2 == 1:
                    yield return [.. Enumerable.Range(0, arity / 2).SelectMany(i => new[] { _rex.makeCall(SqlStdOperatorTable.EQUALS, read(0), Text("x" + i)), read(1) }), read(2)];
                    break;
            }
        }

        /// <summary>
        /// The families an operator's checker states for an arity: a family checker's own; a sequence's, one operand a rule,
        /// where each of its rules states the family of its one; or the first rule of any other composite that states them
        /// at that arity; none where it states none.
        /// </summary>
        public static IReadOnlyList<SqlTypeFamily?>? Families(SqlOperandTypeChecker? checker, int arity)
        {
            switch (checker)
            {
                case CompositeOperandTypeChecker sequence when ReferenceEquals(CompositionOf.get(sequence), CompositeOperandTypeChecker.Composition.SEQUENCE):
                    var rules = sequence.getRules().toArray().Cast<SqlOperandTypeChecker>().ToList();
                    if (rules.Count != arity)
                        return null;

                    var stated = rules.Select(rule => Families(rule, 1) is [var family] ? family : null).ToList();
                    return stated.Contains(null) ? null : stated;

                case FamilyOperandTypeChecker family:
                    if (family.getOperandCountRange().isValidCount(arity) == false)
                        return null;

                    return [.. Enumerable.Range(0, arity).Select(i =>
                    {
                        try
                        {
                            return family.getOperandSqlTypeFamily(i);
                        }
                        catch (Exception)
                        {
                            return null;
                        }
                    })];

                case CompositeOperandTypeChecker composite:
                    foreach (var rule in composite.getRules().toArray().Cast<SqlOperandTypeChecker>())
                        if (Families(rule, arity) is { } found)
                            return found;

                    return null;

                default:
                    return null;
            }
        }

        /// <summary>A composite checker's composition, which Calcite keeps in a protected field.</summary>
        static readonly java.lang.reflect.Field CompositionOf = OpenComposition();

        static java.lang.reflect.Field OpenComposition()
        {
            var field = java.lang.Class.forName("org.apache.calcite.sql.type.CompositeOperandTypeChecker").getDeclaredField("composition");
            field.setAccessible(true);
            return field;
        }

        /// <summary>The operands of a profile: a field for each family's first operand and literals after it, or a field for every one; none where a family has no operand here.</summary>
        IReadOnlyList<RexNode>? Of(IReadOnlyList<SqlTypeFamily?> families, bool fieldsOnly, Func<int, RexNode> read)
        {
            var seen = new Dictionary<string, int>(StringComparer.Ordinal);
            var operands = new List<RexNode>();
            foreach (var family in families)
            {
                var name = family?.name() ?? "ANY";
                var index = seen.TryGetValue(name, out var n) ? n : 0;
                seen[name] = index + 1;

                if (Operand(family, index, fieldsOnly || index == 0, read) is not { } operand)
                    return null;

                operands.Add(operand);
            }

            return operands;
        }

        /// <summary>An operand of a family: a field where asked and the row holds one, else a literal; none where the row holds no value of it.</summary>
        RexNode? Operand(SqlTypeFamily? family, int index, bool field, Func<int, RexNode> read) => (family?.name() ?? "ANY") switch
        {
            "CHARACTER" or "STRING" or "ANY" or "IGNORE" => field ? read(Math.Min(index, 2)) : Text(Word(index)),
            "NUMERIC" or "INTEGER" or "EXACT_NUMERIC" => field ? read(Integer + Math.Min(index, 1)) : Number(index + 1),
            "TIMESTAMP" or "DATETIME" => field ? read(Timestamp) : Literal(Timestamp, index),
            "BOOLEAN" => field ? read(index == 0 ? Boolean : SecondBoolean) : Literal(Boolean, index),
            "GEO" => read(Geometry),
            _ => Of(family) is [var first, ..] ? field ? read(first) : Literal(first, index) : null,
        };

        /// <summary>The row's fields a family accepts (<see cref="FieldsOf"/>); none where Calcite gives the family no type names.</summary>
        static IReadOnlyList<int> Of(SqlTypeFamily? family)
        {
            try
            {
                return FieldsOf(family);
            }
            catch (Exception)
            {
                // A family Calcite names no types of, a symbol's or a cursor's among them.
                return [];
            }
        }

        RexNode Text(string value) => _rex.makeLiteral(value);

        RexNode Number(int value) => _rex.makeExactLiteral(new java.math.BigDecimal(value));

        /// <summary>The accessor over the document typed <c>ANY</c> at a path, as a statement's <c>RETURNING ANY</c> writes it.</summary>
        RexNode Raw(string path) => _rex.makeCall(_types.createTypeWithNullability(_types.createSqlType(SqlTypeName.ANY), true), SqlStdOperatorTable.JSON_VALUE, java.util.Arrays.asList(Ref(Document), Text("$." + path)));

    }

}
