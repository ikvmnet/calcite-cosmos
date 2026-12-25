using System.Collections.Generic;
using System.Linq;

using org.apache.calcite.rex;
using org.apache.calcite.sql;
using org.apache.calcite.sql.type;
using org.apache.calcite.sql.util;

namespace Apache.Calcite.Cosmos.Adapter.Sql
{

    /// <summary>
    /// The Cosmos functions that have no counterpart in SQL, and the operator table that makes them
    /// nameable in a query.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Full text search is not SQL. Calcite's standard operator table has nothing to map onto
    /// <c>FULLTEXTCONTAINS</c>, so a query cannot name it unless the operator exists — which is what
    /// these are. Chain <see cref="Instance"/> into the operator table the validator is built with:
    /// </para>
    /// <code>
    /// SqlOperatorTables.chain(SqlStdOperatorTable.instance(), CosmosOperators.Instance)
    /// </code>
    /// <para>
    /// The signatures are the service's, taken from the query language reference. The first argument of
    /// every one of them is a <em>property path</em> rather than an arbitrary expression, and the
    /// translator holds them to that: a call over anything it cannot resolve to a path is declined.
    /// </para>
    /// <para>
    /// The scoring functions are here too, and ordering by any of them becomes <c>ORDER BY RANK</c>,
    /// which is the shape <c>CosmosRankRule</c> recognises. They do not all carry the same restriction:
    /// <c>FULLTEXTSCORE</c> and <c>RRF</c> are legal in that clause alone and may not be projected, so
    /// the translator refuses them anywhere else, while <c>VECTORDISTANCE</c> may be projected and
    /// renders like any other function.
    /// </para>
    /// </remarks>
    public static class CosmosOperators
    {

        /// <summary>
        /// <c>FULLTEXTCONTAINS(&lt;property_path&gt;, &lt;string_expr&gt;)</c> — whether the keyword
        /// occurs in the property.
        /// </summary>
        public static readonly SqlFunction FullTextContains = Predicate("FULLTEXTCONTAINS", 2, 2);

        /// <summary>
        /// <c>FULLTEXTCONTAINSALL(&lt;property_path&gt;, &lt;string_expr1&gt;, …)</c> — whether every
        /// keyword occurs in the property.
        /// </summary>
        public static readonly SqlFunction FullTextContainsAll = Predicate("FULLTEXTCONTAINSALL", 2, -1);

        /// <summary>
        /// <c>FULLTEXTCONTAINSANY(&lt;property_path&gt;, &lt;string_expr1&gt;, …)</c> — whether any
        /// keyword occurs in the property.
        /// </summary>
        public static readonly SqlFunction FullTextContainsAny = Predicate("FULLTEXTCONTAINSANY", 2, -1);

        /// <summary>
        /// <c>FULLTEXTSCORE(&lt;property_path&gt;, &lt;string_expr1&gt;, …)</c> — a BM25 relevance score.
        /// </summary>
        /// <remarks>
        /// Legal only in an <c>ORDER BY RANK</c> clause or as an argument to <see cref="Rrf"/>, and
        /// explicitly not in a projection. It exists as an operator so a query can write
        /// <c>ORDER BY FULLTEXTSCORE(…)</c>; <c>CosmosRankRule</c> is what recognises that shape and
        /// turns it into the clause. The translator refuses it everywhere else, so a plan that reached
        /// a <c>WHERE</c> or a select list with one declines rather than emitting a rejected statement.
        /// </remarks>
        public static readonly SqlFunction FullTextScore = Scoring("FULLTEXTSCORE", 2);

        /// <summary>
        /// <c>RRF(&lt;function1&gt;, &lt;function2&gt;, …, &lt;weights&gt;)</c> — a fused score.
        /// </summary>
        /// <remarks>
        /// Combines two or more scoring functions, optionally weighted by a trailing array. Subject to
        /// the same restriction as <see cref="FullTextScore"/>, and additionally cannot be combined with
        /// ordering on other property paths.
        /// </remarks>
        public static readonly SqlFunction Rrf = Scoring("RRF", 2);

        /// <summary>
        /// <c>VECTORDISTANCE(&lt;vector1&gt;, &lt;vector2&gt;, [&lt;brute_force&gt;], [&lt;options&gt;])</c> —
        /// the similarity between two vectors.
        /// </summary>
        /// <remarks>
        /// Unlike <see cref="FullTextScore"/> this one <em>may</em> be projected — the reference's own
        /// example selects it as <c>SimilarityScore</c> — so it is an ordinary function that also
        /// happens to be rankable. Ordering by it becomes <c>ORDER BY RANK</c>, and <see cref="Rrf"/>
        /// fuses it with a full text score for hybrid search.
        /// <para>
        /// The optional third argument forces brute force over any vector index; the fourth is an
        /// object literal of options — <c>distanceFunction</c>, <c>dataType</c> and the recall knobs.
        /// </para>
        /// </remarks>
        public static readonly SqlFunction VectorDistance = Scoring("VECTORDISTANCE", 2);

        /// <summary>
        /// <c>IS_DEFINED(&lt;expr&gt;)</c> — whether the property exists on the document at all.
        /// </summary>
        /// <remarks>
        /// The one type test with no SQL counterpart even in spirit. SQL has no <c>undefined</c>: a
        /// column is null or it is not, whereas a Cosmos property may be absent, and only this
        /// distinguishes absent from present-and-null. <c>IS NULL</c> already renders as both together,
        /// so this exists for a query that needs to tell them apart.
        /// </remarks>
        public static readonly SqlFunction IsDefined = TypeTest("IS_DEFINED");

        /// <summary><c>IS_ARRAY(&lt;expr&gt;)</c>.</summary>
        public static readonly SqlFunction IsArray = TypeTest("IS_ARRAY");

        /// <summary><c>IS_BOOL(&lt;expr&gt;)</c>.</summary>
        public static readonly SqlFunction IsBool = TypeTest("IS_BOOL");

        /// <summary><c>IS_NULL(&lt;expr&gt;)</c> — present, and holding JSON null.</summary>
        public static readonly SqlFunction IsNull = TypeTest("IS_NULL");

        /// <summary><c>IS_NUMBER(&lt;expr&gt;)</c>.</summary>
        public static readonly SqlFunction IsNumber = TypeTest("IS_NUMBER");

        /// <summary><c>IS_OBJECT(&lt;expr&gt;)</c>.</summary>
        public static readonly SqlFunction IsObject = TypeTest("IS_OBJECT");

        /// <summary><c>IS_PRIMITIVE(&lt;expr&gt;)</c> — a string, number, boolean or null.</summary>
        public static readonly SqlFunction IsPrimitive = TypeTest("IS_PRIMITIVE");

        /// <summary><c>IS_STRING(&lt;expr&gt;)</c>.</summary>
        public static readonly SqlFunction IsString = TypeTest("IS_STRING");

        /// <summary>
        /// <c>REGEXMATCH(&lt;string&gt;, &lt;pattern&gt; [, &lt;modifiers&gt;])</c>.
        /// </summary>
        /// <remarks>
        /// Under its own name rather than mapped from SQL's <c>REGEXP_LIKE</c>, and deliberately:
        /// regular expression dialects differ in ways a query cannot see — Cosmos documents PCRE
        /// with a stated list of unsupported constructs — so a caller writing this is asking for
        /// Cosmos's regular expressions rather than for SQL's. The <c>LIKE</c> measurement is the
        /// argument: two spellings that agree on most patterns and disagree on some are worse than
        /// two names.
        /// </remarks>
        public static readonly SqlFunction RegexMatch = Predicate("REGEXMATCH", 2, 3);

        /// <summary><c>ToString(&lt;expr&gt;)</c> — the JSON value rendered as a string.</summary>
        public static readonly SqlFunction ToStringFunction = Value("ToString", 1, 1);

        /// <summary><c>StringToNumber(&lt;string&gt;)</c>.</summary>
        public static readonly SqlFunction StringToNumber = Value("StringToNumber", 1, 1);

        /// <summary><c>StringToObject(&lt;string&gt;)</c>.</summary>
        public static readonly SqlFunction StringToObject = Value("StringToObject", 1, 1);

        /// <summary>
        /// <c>StringToArray(&lt;string&gt;)</c> — a JSON array parsed out of a string.
        /// </summary>
        /// <remarks>
        /// <b>Not</b> mapped from the library's <c>STRING_TO_ARRAY</c>, which is Postgres's and
        /// splits a string on a delimiter. Same name, unrelated function: this parses JSON text.
        /// </remarks>
        public static readonly SqlFunction StringToArray = Value("StringToArray", 1, 1);

        /// <summary><c>StringToBoolean(&lt;string&gt;)</c>.</summary>
        public static readonly SqlFunction StringToBoolean = Value("StringToBoolean", 1, 1);

        /// <summary><c>ObjectToArray(&lt;object&gt;)</c> — an object as an array of key/value pairs.</summary>
        public static readonly SqlFunction ObjectToArray = Value("ObjectToArray", 1, 1);

        /// <summary>
        /// The value the service holds at a path, as the adapter writes it: <c>JSON_VALUE(&lt;doc&gt;, &lt;path&gt;)</c>
        /// typed <c>ANY</c>, on an instance of <c>JSON_VALUE</c>'s class of its own, which no statement can name.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Only the adapter builds it, where a form the rendering graph chose compares or tests the value at a path rather
        /// than a reading of it (<see cref="RenderingRexBuilder.RawValue"/>, and the loader's accessor over the document
        /// column). A statement's <c>JSON_VALUE … RETURNING ANY</c> is a call of the same shape on Calcite's operator, and
        /// is Calcite's accessor: a scalar the path holds, and null over an array or an object, which the service holds as
        /// they stand (<see cref="CosmosRexShapes.IsAnyReturningJsonValue"/>). Each is read by its operator's identity, so
        /// the two are never one call.
        /// </para>
        /// <para>
        /// It prints as <c>JSON_VALUE</c>, and Calcite takes it to equal its own, as it takes any two operators of one
        /// class, name and kind: wherever Calcite evaluates one, it evaluates it with <c>JSON_VALUE</c>'s implementor. No
        /// operator table lists it, so the validator never resolves it; the universe holds it as Calcite's <c>JSON_VALUE</c>
        /// (<see cref="Metadata.CosmosOperatorUniverse.HeldAs"/>), so it keys as that operator without being listed in
        /// <c>All</c>, and only its identity tells it apart (<see cref="CosmosRexShapes.IsRawAccessor"/>). See
        /// DESIGN.md, <i>An operator is known by what it is, and what Cosmos offers for it</i>.
        /// </para>
        /// </remarks>
        internal static readonly SqlFunction RawAccessor = new org.apache.calcite.sql.fun.SqlJsonValueFunction("JSON_VALUE");

        /// <summary>
        /// Gets an operator table carrying every Cosmos-specific function.
        /// </summary>
        public static SqlOperatorTable Instance { get; } = SqlOperatorTables.of(
            [
                FullTextContains, FullTextContainsAll, FullTextContainsAny,
                FullTextScore, Rrf, VectorDistance,
                IsDefined, IsArray, IsBool, IsNull, IsNumber, IsObject, IsPrimitive, IsString,
                RegexMatch,
                ToStringFunction, StringToNumber, StringToObject, StringToArray, StringToBoolean, ObjectToArray,
            ]);

        /// <summary>
        /// Determines whether a function can be evaluated in process.
        /// </summary>
        /// <remarks>
        /// True of the type tests and nothing else. They ask what kind of thing a document holds at a
        /// path, which is answerable from the document the row already carries, and
        /// <see cref="CosmosFunctionBodies"/> answers it the way the service does — see
        /// <c>CosmosFunctionBodiesTests</c>. Everything else either needs state only the service
        /// has, or has simply not been given a body.
        /// </remarks>
        /// <param name="name">The function's name.</param>
        /// <returns><c>true</c> where a body exists.</returns>
        public static bool HasInProcessBody(string? name)
        {
            return CosmosTypeTestImplementor.Answers(name);
        }

        /// <summary>
        /// Determines whether an expression names any function that only the service can evaluate.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Everything in <see cref="Instance"/> is declared for the validator's benefit and rendered
        /// into Cosmos SQL; none of it has a CLR implementation, because none of it was ever meant to
        /// run anywhere but the service. A plan that leaves one of these above the converter cannot be
        /// generated at all — Calcite raises <c>Unable to implement</c> when it comes to emit the code —
        /// so a rule that moves a predicate out of the Cosmos convention has to ask this first.
        /// </para>
        /// <para>
        /// <c>IS_NULL</c> is worth distinguishing from SQL's own <c>IS NULL</c>, which is an ordinary
        /// operator Calcite evaluates perfectly well. The one here is the Cosmos function that asks what
        /// a document holds at a path, and it is not the same question.
        /// </para>
        /// <para>
        /// The functions are the rendering definition's <c>Bodiless</c> rows, one a key (<see cref="BodilessKeys"/>), and a
        /// call is matched by its operator's key, not its name: a host's function of one of these names is the host's.
        /// </para>
        /// </remarks>
        /// <param name="node">The expression to examine.</param>
        /// <returns><c>true</c> where the expression names a Cosmos-only function anywhere within it.</returns>
        public static bool ReferencesServiceOnlyFunction(RexNode node) => ReferencesBodiless(node, Metadata.CosmosRendering.Definition.Bodiless);

        /// <summary>
        /// Whether an expression holds a call whose operator's key a <c>Bodiless</c> row names. The operator is read as the
        /// universe holds it (<see cref="Metadata.CosmosOperatorUniverse.HeldAs"/>), so a schema's wrapping of one of these
        /// is the operator it wraps, whatever case its name was written in; an operator the universe does not hold is a
        /// host's, whose <c>udf|</c> key no row names, and its key is not computed.
        /// </summary>
        static bool ReferencesBodiless(RexNode node, IReadOnlyList<string> bodiless)
        {
            if (node is not RexCall call)
                return false;

            if (Metadata.CosmosOperatorUniverse.HeldAs(call.getOperator()) is { } held && bodiless.Contains(Metadata.CosmosOperatorKey.Of(held)))
                return true;

            var operands = call.getOperands();
            for (var i = 0; i < operands.size(); i++)
                if (ReferencesBodiless((RexNode)operands.get(i), bodiless))
                    return true;

            return false;
        }

        /// <summary>
        /// Determines whether an expression holds a call on one of the operators <see cref="Instance"/> carries, the very
        /// instance: the service's form, as the adapter writes a weakening or a lowering, which Calcite cannot implement.
        /// </summary>
        /// <remarks>
        /// By reference, not by name. A connection names these through <see cref="CosmosSchemaFunctions"/>, whose
        /// operators are Calcite's wrappings and carry the type tests' in-process bodies; these instances carry none, and a
        /// node Calcite evaluates holding one fails with "cannot translate call".
        /// </remarks>
        /// <param name="node">The expression to examine.</param>
        /// <returns><c>true</c> where a call anywhere within it is on one of these operators.</returns>
        internal static bool HoldsServiceForm(RexNode node)
        {
            if (node is not RexCall call)
                return false;

            if (Own.Contains(call.getOperator()))
                return true;

            var operands = call.getOperands();
            for (var i = 0; i < operands.size(); i++)
                if (HoldsServiceForm((RexNode)operands.get(i)))
                    return true;

            return false;
        }

        /// <summary>The operators <see cref="Instance"/> carries, by reference.</summary>
        static readonly System.Collections.Generic.HashSet<SqlOperator> Own = new(OwnOperators(), System.Collections.Generic.ReferenceEqualityComparer.Instance);

        static System.Collections.Generic.IEnumerable<SqlOperator> OwnOperators()
        {
            var operators = Instance.getOperatorList();
            for (var i = 0; i < operators.size(); i++)
                yield return (SqlOperator)operators.get(i);
        }

        /// <summary>
        /// The keys of the operators <see cref="Instance"/> carries that have no in-process body: the rendering definition's
        /// <c>Bodiless</c> rows (<see cref="Metadata.CosmosRendering"/>), which <see cref="ReferencesServiceOnlyFunction"/>
        /// reads.
        /// </summary>
        /// <remarks>
        /// The type tests are excluded because <see cref="CosmosFunctionBodies"/> answers them, and
        /// answers what the service answers — so a predicate naming one is no longer pinned to the
        /// Cosmos convention. What remains is the full text family, which needs the service's analyzer,
        /// the scoring functions, which read a value the service never returns, and the conversions and
        /// <c>REGEXMATCH</c>, which could each acquire a body and have not been given one.
        /// </remarks>
        internal static IReadOnlyList<string> BodilessKeys() =>
            [.. OwnOperators().Where(op => HasInProcessBody(op.getName()) == false).Select(Metadata.CosmosOperatorKey.Of)];

        /// <summary>
        /// Determines whether an operator can tell an absent property from a present one.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The <c>IS_*</c> family answers <em>about</em> a value, absence included, so each returns a
        /// real boolean where a comparison would return undefined. That distinction is what decides
        /// whether an expression implies the paths it reads are defined: measured against a real
        /// account, neither <c>c.price &gt; 5</c> nor <c>NOT (c.price &gt; 5)</c> matches a document
        /// without a <c>price</c>, while <c>NOT IS_DEFINED(c.price)</c> does.
        /// </para>
        /// <para>
        /// Measured for the whole family now, where it had been for <c>IS_DEFINED</c> alone: each
        /// answers <c>true</c> or <c>false</c> over every JSON type and over an absent path, never
        /// undefined, and <c>NOT</c> over one is a real boolean too —
        /// <c>CosmosJsonTypeMeasurementTests</c>, on the emulator, with Azure owed.
        /// </para>
        /// <para>
        /// By the operator the call presents. A call resolved through a schema rather than through
        /// <see cref="Instance"/> carries an operator Calcite built around the declaration, which is read
        /// as the operator declared. What it guards is soundness, so failing to recognise one is not a
        /// missed optimisation: it is a weakening that keeps rows the predicate excludes.
        /// </para>
        /// </remarks>
        /// <param name="op">The operator to classify.</param>
        /// <returns><c>true</c> where the operator observes absence.</returns>
        public static bool IsAbsenceObserving(SqlOperator? op)
        {
            var presented = CosmosSchemaFunctions.Presented(op);

            return ReferenceEquals(presented, IsDefined) || ReferenceEquals(presented, IsArray) || ReferenceEquals(presented, IsBool) || ReferenceEquals(presented, IsNull)
                || ReferenceEquals(presented, IsNumber) || ReferenceEquals(presented, IsObject) || ReferenceEquals(presented, IsPrimitive) || ReferenceEquals(presented, IsString);
        }

        /// <summary>
        /// Defines a scoring function, whose value ranks a row rather than describing it.
        /// </summary>
        /// <remarks>
        /// Typed as a double so that a query can name it in an <c>ORDER BY</c> and the validator will
        /// accept the sort. Nothing may read the value — Cosmos will not project one — and the
        /// translator enforces that; the type is what makes the clause expressible, not a promise that
        /// a number comes back.
        /// </remarks>
        static SqlFunction Scoring(string name, int min)
        {
            return SqlBasicFunction.create(
                name,
                ReturnTypes.DOUBLE,
                OperandTypes.variadic(SqlOperandCountRanges.from(min)),
                SqlFunctionCategory.SYSTEM);
        }

        /// <summary>
        /// Defines a function returning a value rather than a boolean.
        /// </summary>
        /// <remarks>
        /// Typed <c>ANY</c>, which is what the row model types every document value: these return
        /// arrays, objects, strings and numbers depending on what they were given, and a container
        /// declares none of it. The arity is checked here so a mistyped call fails in the validator
        /// with the message a caller can act on rather than in the translator.
        /// </remarks>
        static SqlFunction Value(string name, int min, int max)
        {
            var range = max < 0
                ? SqlOperandCountRanges.from(min)
                : SqlOperandCountRanges.between(min, max);

            // Nullable, since each is undefined where it cannot convert what it is given, StringToArray('nope') among them,
            // which reads back as null: declared NOT NULL, CARDINALITY over one computed in process read 0 there.
            return SqlBasicFunction.create(
                name,
                ReturnTypes.@explicit(SqlTypeName.ANY).andThen(SqlTypeTransforms.FORCE_NULLABLE),
                OperandTypes.variadic(range),
                SqlFunctionCategory.SYSTEM);
        }

        /// <summary>
        /// Defines a unary type test.
        /// </summary>
        /// <remarks>
        /// A container has no row schema, so what a property holds is a question about the document
        /// rather than about the table, and only the service can answer it. These are the functions that
        /// ask. Unlike the full text predicates the argument is an ordinary expression, not a path —
        /// <c>IS_NUMBER(c.a + c.b)</c> is meaningful — so nothing further is required of it.
        /// </remarks>
        static SqlFunction TypeTest(string name)
        {
            return SqlBasicFunction.create(
                name,
                ReturnTypes.BOOLEAN_NOT_NULL,
                OperandTypes.ANY,
                SqlFunctionCategory.SYSTEM);
        }

        /// <summary>
        /// Defines a boolean full text predicate over a property path and one or more keywords.
        /// </summary>
        /// <remarks>
        /// The operand types are left open. What the first argument has to be is a path, which is a
        /// question about the <em>expression</em> and not about its type, so the validator cannot ask it
        /// and the translator does.
        /// </remarks>
        static SqlFunction Predicate(string name, int min, int max)
        {
            var range = max < 0 ? SqlOperandCountRanges.from(min) : SqlOperandCountRanges.between(min, max);

            return SqlBasicFunction.create(
                name,
                ReturnTypes.BOOLEAN_NULLABLE,
                OperandTypes.variadic(range),
                SqlFunctionCategory.SYSTEM);
        }

    }

}
