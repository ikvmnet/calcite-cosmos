using System;
using System.Diagnostics.CodeAnalysis;

using org.apache.calcite.rex;
using org.apache.calcite.sql;
using org.apache.calcite.sql.fun;
using org.apache.calcite.sql.type;

namespace Apache.Calcite.Cosmos.Adapter.Sql
{

    /// <summary>
    /// Tests of a Rex expression's shape that read no binding: which SQL/JSON accessors address a path, which casts
    /// render a document value and which convert it, and the coercions Calcite's validator adds.
    /// </summary>
    /// <remarks>
    /// The translator's accessor-shape tests, moved so that the loader, the fact rewrite, the joins and the implementor
    /// ask them without building one. Each reads a Rex's shape and nothing about the documents. What reads the binding
    /// is <see cref="CosmosRexPaths"/>'s. See DESIGN.md, <i>Casts over document values</i> and <i>The Rex readers, apart
    /// from the translator</i>.
    /// </remarks>
    internal static class CosmosRexShapes
    {

        /// <summary>
        /// Determines whether an expression is a call of an operator: its own, or a schema's wrapping of the function the
        /// operator is. A host's function of the operator's name is the host's, and is no call of it. See DESIGN.md, <i>An
        /// operator is known by what it is, and what Cosmos offers for it</i>.
        /// </summary>
        internal static bool IsCallOf(RexNode? node, SqlOperator op) =>
            node is RexCall call && (ReferenceEquals(call.getOperator(), op) || ReferenceEquals(CosmosSchemaFunctions.Presented(call.getOperator()), op));

        /// <summary>
        /// Determines whether an expression is a call of <c>JSON_VALUE</c>, whatever its clauses: Calcite's, or the adapter's
        /// raw accessor (<see cref="IsRawAccessor"/>), which is the same function.
        /// </summary>
        internal static bool IsJsonValue([NotNullWhen(true)] RexNode? node) =>
            node is RexCall call && (ReferenceEquals(call.getOperator(), SqlStdOperatorTable.JSON_VALUE) || ReferenceEquals(call.getOperator(), CosmosOperators.RawAccessor));

        /// <summary>
        /// Determines whether an expression is the adapter's raw accessor: the value the service holds at a path, which the
        /// adapter alone writes (<see cref="CosmosOperators.RawAccessor"/>).
        /// </summary>
        internal static bool IsRawAccessor([NotNullWhen(true)] RexNode? node) =>
            node is RexCall call && ReferenceEquals(call.getOperator(), CosmosOperators.RawAccessor);

        /// <summary>
        /// Determines whether an expression is a statement's <c>JSON_VALUE … RETURNING ANY</c>: Calcite's accessor typed
        /// <c>ANY</c>, which is a reading of the path and no raw value.
        /// </summary>
        /// <remarks>
        /// Calcite answers the scalar the path holds and null over an array or an object, as it does with no
        /// <c>RETURNING</c>, where the service holds the array or the object as it stands; and an ordering of what it
        /// answers raises across types. So it is refused as a path (<see cref="IsJsonAccessor"/>), as <c>RETURNING
        /// VARIANT</c> is, and Calcite computes it and whatever reads through it. The adapter's raw accessor, of the same
        /// shape, is the value at the path (<see cref="IsRawAccessor"/>). See DESIGN.md, <i>Casts over document values</i>.
        /// </remarks>
        internal static bool IsAnyReturningJsonValue(RexNode node) =>
            IsJsonValue(node) && IsRawAccessor(node) == false && node.getType()?.getSqlTypeName() == SqlTypeName.ANY;

        /// <summary>
        /// Determines whether an expression is a call of Calcite's <c>JSON_QUERY</c>, whatever its clauses.
        /// </summary>
        internal static bool IsJsonQuery([NotNullWhen(true)] RexNode? node) =>
            node is RexCall call && ReferenceEquals(call.getOperator(), SqlStdOperatorTable.JSON_QUERY);

        /// <summary>
        /// Determines whether a call is one of the SQL/JSON accessors this can render as a path.
        /// </summary>
        /// <remarks>
        /// A plain <c>JSON_VALUE</c> that neither parses nor returns an array, a <c>VARIANT</c> or, unless it is the adapter's
        /// raw accessor, <c>ANY</c>; or a plain <c>JSON_QUERY</c> that converts nothing (<see cref="IsConvertingJsonQuery"/>).
        /// The single gate every consumer of a path goes through, so refusing a spelling here refuses it everywhere. See
        /// DESIGN.md, <i>Casts over document values</i> and <i>The document column</i>.
        /// </remarks>
        internal static bool IsJsonAccessor(RexCall call)
        {
            if (IsJsonValue(call))
            {
                if (IsPlainJsonValue(call) == false)
                    return false;
                if (IsParsingJsonValue(call) || IsVariantReturningJsonValue(call) || IsAnyReturningJsonValue(call))
                    return false;
                return IsArrayReturningJsonValue(call) == false;
            }

            // A wrapper or a behaviour clause substitutes something the path does not hold -- measured,
            // WITH UNCONDITIONAL ARRAY WRAPPER over the string `bikes` answers ["bikes"] and
            // EMPTY OBJECT ON ERROR answers {} -- so only the plain form is the path it addresses.
            return IsPlainJsonQuery(call) && IsConvertingJsonQuery(call) == false;
        }

        /// <summary>
        /// Determines whether a <c>JSON_QUERY</c>'s <c>RETURNING</c> converts the structure it answers: one of a type that
        /// is neither a character type, <c>ANY</c>, <c>VARIANT</c> nor an array or a map.
        /// </summary>
        /// <remarks>
        /// Calcite hands such a <c>RETURNING</c> the object or the array at the path as Java's reader built it, and casts it
        /// to the type, which raises over every one: <c>JSON_QUERY(… RETURNING INTEGER)</c> is null over a scalar and raises
        /// over a structure. So it addresses no path, and Calcite computes it and whatever reads it, its null test among
        /// them, which was sent as the path's kind and kept the documents Calcite raises over
        /// (<c>CosmosPlannerTests.AJsonQueryReturningAScalarTypeIsCalcites</c>). An array or a map is cast too, raising
        /// over the other structure, and is read as the path still, which <c>TODO.md</c> records.
        /// </remarks>
        internal static bool IsConvertingJsonQuery(RexNode node) =>
            IsJsonQuery(node) && node.getType() is org.apache.calcite.rel.type.RelDataType type
                && (SqlTypeUtil.inCharFamily(type) || IsDocumentValueType(type.getSqlTypeName()) || SqlTypeUtil.isCollection(type) || SqlTypeUtil.isMap(type)) == false;

        /// <summary>
        /// Determines whether an expression is a statement's <c>JSON_QUERY … RETURNING VARIANT</c>, or an item of one, however
        /// deep.
        /// </summary>
        /// <remarks>
        /// Calcite's <c>VARIANT</c> here is no box: it holds the structure as Java's reader built it, and an item of it the
        /// member so held, which is unequal to every boxed value, and which a cast raises over, to text too
        /// (<c>Calcite.ItemIsNullWhereNoElementIs</c>). So neither it nor an item of it is a stored value a conversion reads
        /// (<see cref="IsStoredDocumentValue"/>), nor a cast over it an identity (<see cref="StripTextCast"/>); its null test
        /// and an item's, and an item compared as it stands, read the path still.
        /// </remarks>
        internal static bool IsVariantJsonQueryOrItem(RexNode node)
        {
            while (node is RexCall item && KindOf(item) == nameof(SqlKind.__Enum.ITEM) && item.getOperands().size() == 2)
                node = Operand(item, 0);

            return IsJsonQuery(node) && node.getType()?.getSqlTypeName() == SqlTypeName.VARIANT;
        }

        /// <summary>
        /// Determines whether an expression is a plain <c>JSON_VALUE</c> — one whose behaviour clauses, if it carries any, say
        /// what saying nothing says.
        /// </summary>
        /// <remarks>
        /// A behaviour clause answers something the path does not hold, and rendering one would have to reproduce Calcite's
        /// measured table of them, so it is refused. <c>NULL ON EMPTY</c> and <c>NULL ON ERROR</c> are the defaults written
        /// down, read by name. See DESIGN.md, <i>Casts over document values</i>.
        /// </remarks>
        internal static bool IsPlainJsonValue(RexNode node)
        {
            if (IsJsonValue(node) == false)
                return false;

            var call = (RexCall)node;
            var count = call.getOperands().size();
            if (count < 2 || count % 2 != 0)
                return false;

            for (var i = 2; i < count; i += 2)
                if (IsFlag(call, i, "NULL") == false || (IsFlag(call, i + 1, "EMPTY") || IsFlag(call, i + 1, "ERROR")) == false)
                    return false;

            return true;
        }

        /// <summary>
        /// Determines whether an expression is a plain <c>JSON_QUERY</c> — the accessor that answers a JSON fragment rather
        /// than a scalar.
        /// </summary>
        /// <remarks>
        /// The two-operand call built by hand, or the validated five-operand call whose wrapper and behaviours say nothing;
        /// read by name, a Java enum's ordinals not being stable. See DESIGN.md, <i>Casts over document values</i>.
        /// </remarks>
        internal static bool IsPlainJsonQuery(RexNode node)
        {
            if (IsJsonQuery(node) == false)
                return false;

            var call = (RexCall)node;

            if (call.getOperands().size() == 2)
                return true;

            return call.getOperands().size() == 5
                && IsFlag(call, 2, "WITHOUT_ARRAY")
                && IsFlag(call, 3, "NULL")
                && IsFlag(call, 4, "NULL");
        }

        /// <summary>
        /// Determines whether an operand is a symbol literal naming the given enum constant.
        /// </summary>
        internal static bool IsFlag(RexCall call, int ordinal, string name)
        {
            if ((RexNode)call.getOperands().get(ordinal) is not RexLiteral literal)
                return false;

            var value = literal.getValue();
            var text = value is java.lang.Enum symbol ? symbol.name() : value?.ToString();

            return string.Equals(text, name, StringComparison.Ordinal);
        }

        /// <summary>
        /// Determines whether an expression is a <c>JSON_VALUE</c> whose <c>RETURNING</c> names an array type — a spelling
        /// that is refused rather than rendered.
        /// </summary>
        /// <remarks>
        /// SQL restricts <c>JSON_VALUE</c>'s <c>RETURNING</c> to a scalar type, and Calcite answers the spelling by its own
        /// lights; it is refused in every clause so that one expression never means two things (#119). A caller wanting the
        /// array writes <c>JSON_QUERY</c>. See DESIGN.md, <i>The document column</i>.
        /// </remarks>
        internal static bool IsArrayReturningJsonValue(RexNode node)
        {
            if (IsJsonValue(node) == false)
                return false;

            var name = node.getType()?.getSqlTypeName();
            return name == SqlTypeName.ARRAY || name == SqlTypeName.MULTISET;
        }

        /// <summary>
        /// Determines whether an expression is a <c>JSON_VALUE</c> whose <c>RETURNING</c> parses the value it reads rather
        /// than asserting its type — <c>DECIMAL</c>, of any precision and scale.
        /// </summary>
        /// <remarks>
        /// Measured (<c>CalciteJsonValueMeasurementTests</c>), every other numeric or boolean <c>RETURNING</c> asserts one
        /// class and <c>DECIMAL</c> parses a stored string, so it is not the value at the path. It is refused as a path
        /// (<see cref="IsJsonAccessor"/>), and the oracle's loader reads it as the reading it is, its parse of the rendering
        /// its row's (<c>Calcite.ReturningDecimalParsesTheRendering</c>). See DESIGN.md, <i>The document column</i>.
        /// </remarks>
        internal static bool IsParsingJsonValue(RexNode node)
        {
            return IsJsonValue(node) && node.getType()?.getSqlTypeName() == SqlTypeName.DECIMAL;
        }

        /// <summary>
        /// Determines whether an expression is a <c>JSON_VALUE</c> whose <c>RETURNING</c> is <c>VARIANT</c>: typed as a document
        /// value, and no raw value.
        /// </summary>
        /// <remarks>
        /// Calcite holds what it reads in no box, so it equals no value cast to <c>VARIANT</c>, and it is null where the path
        /// holds an array or an object (<c>Calcite.VariantEqualsOnlyItsOwnBox</c>), where a promoted column holding the same
        /// value is the value. So it is refused as a path (<see cref="IsJsonAccessor"/>), as <c>RETURNING DECIMAL</c> is, and
        /// so is what reads through it; the oracle's loader reads it as the reading it is, <c>typed:VARIANT</c>. See
        /// DESIGN.md, <i><c>RETURNING VARIANT</c> is a reading of its own</i>.
        /// </remarks>
        internal static bool IsVariantReturningJsonValue(RexNode node)
        {
            return IsJsonValue(node) && node.getType()?.getSqlTypeName() == SqlTypeName.VARIANT;
        }

        /// <summary>
        /// Determines whether a call is an item of an array or a map typed by its elements, which Calcite reads as the member
        /// stored converted to the element type, and so addresses no path.
        /// </summary>
        /// <remarks>
        /// A <c>JSON_QUERY</c> returning a typed array or map, or a view's column holding one, is read by Calcite to its
        /// element type, and an item of it is the member so converted: an <c>INTEGER</c> raises over another kind, and a
        /// <c>VARCHAR</c> reads a stored 5 as '5', where the path the item would address holds the member as stored. So it is
        /// refused as a path (<see cref="CosmosRexPaths.TryResolvePath"/>) and as an item the translator writes, as
        /// <c>RETURNING VARIANT</c> is refused, and so is what reads through it. An item of a promoted column or of a
        /// document value, typed <c>VARIANT</c> or <c>ANY</c>, is the member as stored, and is a path.
        /// </remarks>
        internal static bool IsConvertingItem(RexCall call)
        {
            return KindOf(call) == nameof(SqlKind.__Enum.ITEM)
                && call.getOperands().size() == 2
                && ((RexNode)call.getOperands().get(0)).getType() is org.apache.calcite.rel.type.RelDataType container
                && (SqlTypeUtil.isCollection(container) || SqlTypeUtil.isMap(container));
        }

        /// <summary>
        /// Determines whether an item call addresses an element or a member as a path does: where its operator is
        /// <c>ITEM</c> itself.
        /// </summary>
        /// <remarks>
        /// By the operator's identity, not its kind. BigQuery's <c>OFFSET</c>, <c>ORDINAL</c>, <c>SAFE_OFFSET</c> and
        /// <c>SAFE_ORDINAL</c> share <c>ITEM</c>'s kind and class, each at a base of its own, and each raises where a path
        /// reads undefined: over a value that is not an array, <c>OFFSET</c> and <c>ORDINAL</c> past either end, and
        /// <c>SAFE_OFFSET</c> at the array's length and one past it, whatever its flag says
        /// (<c>CosmosOperatorUniverseTests.AnItemOperatorsBaseAndSafetyAreItsOwn</c>). So none of them addresses a path,
        /// and Calcite computes each. <c>ITEM</c> reads at its own base, the index less its offset
        /// (<see cref="TryGetArrayIndex"/>). See DESIGN.md, <i>An operator is known by what it is, and what Cosmos offers for
        /// it</i>.
        /// </remarks>
        internal static bool IsPathItem(RexCall call) =>
            ReferenceEquals(call.getOperator(), SqlStdOperatorTable.ITEM) && call.getOperands().size() == 2;

        /// <summary>
        /// Determines whether a call is the adapter's <c>StringToArray</c> over a plain <c>JSON_QUERY</c> read as text, which
        /// addresses an array in the document rather than parsing one out of a string.
        /// </summary>
        /// <remarks>
        /// Where the path holds an array the composition is that array, and the service's <c>StringToArray</c> is
        /// <c>undefined</c> over one, so the composition is elided. Over a scalar or an object it is null and the path is
        /// not, so its <c>IS NOT NULL</c>, read as the path's presence, keeps those documents and its <c>IS NULL</c> drops
        /// them (TODO.md, <i><c>StringToArray</c> over <c>JSON_QUERY</c> is read as the path wherever a path is read</i>).
        /// Only over a <c>JSON_QUERY</c> read as text, whose text is the fragment's, as <c>TryJsonQueryProjection</c> tells
        /// it apart. One whose <c>RETURNING</c> names an array type is the array itself, over which the function is
        /// <c>undefined</c>, and a <c>JSON_VALUE</c>'s text is a scalar's and null over an array: over either the caller
        /// means the function, which parses a string, and a path holding an array is <c>undefined</c> to it. By both
        /// operators' identities, wherever <c>StringToArray</c> was declared: a host's function of either name is the
        /// host's. See DESIGN.md, <i>An operator is known by what it is, and what Cosmos offers for it</i>.
        /// </remarks>
        internal static bool IsArrayFromJson(RexCall call)
        {
            return call.getOperands().size() == 1
                && IsCallOf(call, CosmosOperators.StringToArray)
                && IsPlainJsonQuery(Operand(call, 0))
                && IsCharacter(Operand(call, 0));
        }

        /// <summary>
        /// Determines whether an expression is a <c>JSON_VALUE</c> read as text, which is what the accessor is without a
        /// <c>RETURNING</c> clause.
        /// </summary>
        /// <remarks>
        /// A rendering of the value at the path, not the value: a stored number 30 arrives as the text <c>30</c>. See
        /// DESIGN.md, <i>Casts over document values</i>.
        /// </remarks>
        internal static bool IsTextJsonValue(RexNode node)
        {
            return IsJsonValue(node) && IsCharacter(node);
        }

        /// <summary>
        /// Drops a cast to <c>VARCHAR</c> that converts nothing.
        /// </summary>
        /// <remarks>
        /// An accessor read as text is already <c>VARCHAR</c>, so an undecorated cast over one is an identity, and dropping it
        /// lets the accessor underneath be rendered as itself. Over a <c>RETURNING</c> of another type the cast converts.
        /// </remarks>
        /// <param name="node">The expression.</param>
        /// <returns>The expression, or the value underneath a redundant cast.</returns>
        internal static RexNode StripRedundantTextCast(RexNode node) => StripTextCast(node) is var read && IsCharacter(read) ? read : node;

        /// <summary>
        /// Reads through an undecorated cast to <c>VARCHAR</c> over an accessor of any type a cast reads: what the cast reads,
        /// for a reader that reads a number beside text as the text the cast writes.
        /// </summary>
        /// <remarks>
        /// Not over a <c>JSON_QUERY … RETURNING VARIANT</c>, whose structure a cast raises over (<see
        /// cref="IsVariantJsonQueryOrItem"/>): read through, the cast's null test was the path's kind, and kept the documents
        /// Calcite raises over.
        /// </remarks>
        /// <param name="node">The expression.</param>
        /// <returns>The expression, or the accessor underneath the cast.</returns>
        internal static RexNode StripTextCast(RexNode node)
        {
            if (node is not RexCall call || call.getOperands().size() != 1)
                return node;

            var kind = KindOf(call);
            if (kind != nameof(SqlKind.__Enum.CAST) && kind != nameof(SqlKind.__Enum.SAFE_CAST))
                return node;

            var type = call.getType();
            if (type?.getSqlTypeName() != SqlTypeName.VARCHAR || type.getPrecision() != org.apache.calcite.rel.type.RelDataType.PRECISION_NOT_SPECIFIED)
                return node;

            var operand = (RexNode)call.getOperands().get(0);
            return operand is RexCall inner && IsJsonAccessor(inner) && IsVariantJsonQueryOrItem(inner) == false ? operand : node;
        }

        /// <summary>
        /// Recognises <c>CAST(&lt;document value&gt; AS VARCHAR)</c> over a value the cast renders rather than converts, and
        /// returns the value underneath.
        /// </summary>
        /// <remarks>
        /// Only an undecorated <c>VARCHAR</c>: a width truncates or pads, a second conversion on top of the rendering. What the
        /// oracle's loader reads a value through. See DESIGN.md, <i>Casts over document values</i>.
        /// </remarks>
        internal static RexNode? TryTextCastValue(RexNode node)
        {
            if (node is not RexCall call)
                return null;

            var kind = KindOf(call);
            if (kind != nameof(SqlKind.__Enum.CAST) && kind != nameof(SqlKind.__Enum.SAFE_CAST))
                return null;

            if (call.getOperands().size() != 1)
                return null;

            var type = call.getType();
            if (type?.getSqlTypeName() != SqlTypeName.VARCHAR || type.getPrecision() != org.apache.calcite.rel.type.RelDataType.PRECISION_NOT_SPECIFIED)
                return null;

            var operand = Operand(call, 0);
            return IsRenderedDocumentValue(operand) ? operand : null;
        }

        /// <summary>
        /// Determines whether an expression is a document value that a cast to text renders rather than converts.
        /// </summary>
        /// <remarks>
        /// A stored value (<see cref="IsStoredDocumentValue"/>), or a plain <c>JSON_VALUE</c> of a character type, whose width
        /// no run time applies. A converting <c>RETURNING</c> and <c>JSON_QUERY</c> are refused. See DESIGN.md, <i>Casts over
        /// document values</i>.
        /// </remarks>
        internal static bool IsRenderedDocumentValue(RexNode operand)
        {
            if (IsStoredDocumentValue(operand))
                return true;

            return IsTextJsonValue(operand) && IsPlainJsonValue(operand);
        }

        /// <summary>
        /// Determines whether an expression typed as a document value is not one of the statement's own SQL/JSON accessors,
        /// nor an item of a <c>JSON_QUERY … RETURNING VARIANT</c>: what a conversion reads as the value the service holds,
        /// where a path is resolved beneath it.
        /// </summary>
        /// <remarks>
        /// Any expression typed <c>ANY</c> or <c>VARIANT</c> but those: a column, the adapter's raw accessor, an item over
        /// either or over a <c>JSON_QUERY</c> typed <c>ANY</c>, and a call or a cast of either type, which a reader reads as
        /// the stored value only where it resolves a path beneath it. A statement's own SQL/JSON accessor typed <c>ANY</c>
        /// or <c>VARIANT</c> is not, whatever its <c>RETURNING</c>: it is Calcite's accessor, which answers null over an
        /// object or an array as <c>JSON_VALUE</c> and over every scalar as <c>JSON_QUERY</c>
        /// (<c>CosmosPlannerTests.AFilterOverAReturningAnyIsCalcites</c>). Only its type is the stored value's, so a reader
        /// that took the type for the value sent the path where Calcite reads null. An item over a <c>JSON_QUERY</c> typed
        /// <c>ANY</c> is a member of the structure it answers, which is the member stored; over one typed <c>VARIANT</c> it
        /// is that member held in no box, which a cast raises over (<see cref="IsVariantJsonQueryOrItem"/>). See DESIGN.md,
        /// <i>Casts over document values</i>.
        /// </remarks>
        internal static bool IsStoredDocumentValue(RexNode node)
        {
            return IsDocumentValueType(node.getType()?.getSqlTypeName()) && IsJsonQuery(node) == false && (IsJsonValue(node) == false || IsRawAccessor(node))
                && IsVariantJsonQueryOrItem(node) == false;
        }

        /// <summary>
        /// Determines whether a type is one a document value carries: the raw value at a path.
        /// </summary>
        /// <remarks>
        /// A promoted declared-path column is typed <c>VARIANT</c>, and the adapter's raw accessor <c>ANY</c>
        /// (<see cref="IsRawAccessor"/>); both say "the value the service holds". A statement's own accessor is typed so too,
        /// and is not that value (<see cref="IsStoredDocumentValue"/>). See DESIGN.md, <i>Promoted columns</i>.
        /// </remarks>
        internal static bool IsDocumentValueType(SqlTypeName? name)
        {
            return name == SqlTypeName.ANY || name == SqlTypeName.VARIANT;
        }

        /// <summary>
        /// Sees through the cast Calcite's type coercion adds to the other side of a comparison with a <c>VARIANT</c> column,
        /// returning the value underneath.
        /// </summary>
        /// <remarks>
        /// The box carries the value unchanged, so the point-read and fact extractors read the literal under it, and the
        /// comparison, <c>LIKE</c> and the null test ask their questions beneath it. Only the single-operand cast whose sole
        /// effect is the retyping, but every such cast, the box Calcite alone builds among them, of an array, a multiset or
        /// a map, or of an <c>ANY</c> it computes. The callers decide what to do with that box: the null test keeps it
        /// (<c>CosmosRexTranslator.IsCalcitesBox</c>), and <c>CosmosRexTranslator.WriteCast</c> refuses it wherever an
        /// operand is written, so a comparison tested beneath it is never sent. See DESIGN.md, <i>Promoted columns</i>.
        /// </remarks>
        internal static RexNode StripVariantCoercion(RexNode node)
        {
            if (node is RexCall call
                && (KindOf(call) == nameof(SqlKind.__Enum.CAST) || KindOf(call) == nameof(SqlKind.__Enum.SAFE_CAST))
                && call.getOperands().size() == 1
                && call.getType()?.getSqlTypeName() == SqlTypeName.VARIANT)
                return Operand(call, 0);

            return node;
        }

        /// <summary>
        /// Determines whether an expression is of a character type.
        /// </summary>
        /// <remarks>
        /// What decides that a comparison is against a rendering: <c>JSON_VALUE</c> read as text is <c>VARCHAR</c>.
        /// </remarks>
        internal static bool IsCharacter(RexNode node)
        {
            var name = node.getType()?.getSqlTypeName();
            return name == SqlTypeName.VARCHAR || name == SqlTypeName.CHAR;
        }

        /// <summary>
        /// Determines whether a cast differs from its operand only in nullability: a nullable operand cast to the same type
        /// not null, which is Calcite asserting what a null test has proved.
        /// </summary>
        internal static bool IsNullabilityAssertion(RexCall call)
        {
            var kind = KindOf(call);

            return (kind == nameof(SqlKind.__Enum.CAST) || kind == nameof(SqlKind.__Enum.SAFE_CAST))
                && call.getOperands().size() == 1
                && call.getType()?.isNullable() == false
                && Operand(call, 0).getType()?.isNullable() == true
                && org.apache.calcite.sql.type.SqlTypeUtil.equalSansNullability(call.getType(), Operand(call, 0).getType());
        }

        /// <summary>
        /// Sees through every cast that converts nothing, returning the value underneath: the box Calcite's coercion puts
        /// around a value compared with a <c>VARIANT</c> (<see cref="StripVariantCoercion"/>), and a cast that differs from
        /// its operand only in nullability (<see cref="IsNullabilityAssertion"/>).
        /// </summary>
        /// <remarks>
        /// Calcite expands <c>COALESCE(x, y)</c> into <c>CASE(IS NOT NULL(x), CAST(x):T NOT NULL, y)</c> and pushes a
        /// comparison into the arm, so what the comparison reads in the arm is <c>x</c> beneath that assertion, a box
        /// beneath it where <c>x</c> was one. Each question a comparison asks of what it compares is asked of the value.
        /// </remarks>
        internal static RexNode StripCoercions(RexNode node)
        {
            while (true)
            {
                var stripped = StripVariantCoercion(node);
                if (ReferenceEquals(stripped, node) && node is RexCall call && IsNullabilityAssertion(call))
                    stripped = Operand(call, 0);

                if (ReferenceEquals(stripped, node))
                    return node;

                node = stripped;
            }
        }

        /// <summary>
        /// Recognizes an array subscript and converts it to the service's origin, from the item operator's own.
        /// </summary>
        /// <remarks>
        /// Cosmos subscripts from zero, so the subscript is the index less the operator's offset, <c>ITEM</c>'s 1; one below
        /// the offset names no element and is refused. See DESIGN.md, <i>Differential testing</i>.
        /// </remarks>
        /// <param name="value">The index's literal value.</param>
        /// <param name="offset">The index of the first element to the item operator, its <c>SqlItemOperator.offset</c>.</param>
        /// <param name="index">On success, the subscript counted from zero.</param>
        internal static bool TryGetArrayIndex(object? value, int offset, out int index)
        {
            switch (value)
            {
                case long l when l >= offset && l <= int.MaxValue:
                    index = (int)l - offset;
                    return true;
                case int i when i >= offset:
                    index = i - offset;
                    return true;
                case decimal m when m >= offset && m <= int.MaxValue && decimal.Truncate(m) == m:
                    index = (int)m - offset;
                    return true;
                default:
                    index = 0;
                    return false;
            }
        }

        /// <summary>
        /// Returns a call's <see cref="SqlKind"/> by name, to compare with <c>nameof(SqlKind.__Enum.X)</c>. IKVM compiles that
        /// enumeration's values from the ordinals of the Calcite this was built against, which a newer Calcite may have moved.
        /// </summary>
        internal static string KindOf(RexCall call) => call.getKind().name();

        /// <summary>
        /// Returns an operand as a <see cref="RexNode"/>. Calcite's operand lists are raw Java collections, which surface as
        /// <see cref="object"/>.
        /// </summary>
        internal static RexNode Operand(RexCall call, int index) => (RexNode)call.getOperands().get(index);

    }

}
