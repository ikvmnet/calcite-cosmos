using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

using Apache.Calcite.Cosmos.Facts.Rendering;

using Eggnog;

using static Apache.Calcite.Cosmos.Facts.Saturation.JsonValues;

namespace Apache.Calcite.Cosmos.Facts.Saturation
{

    /// <summary>
    /// A predicate over one path: how a value is read from the path, and what is asked of what is read. The atom is the
    /// meaning of a <see cref="PredicateRules"/> comparison, membership or null test, gathered from its terms into one
    /// value that two questions are asked of: which documents a row with a given truth value can be
    /// (<see cref="Kept(bool, ReadingTable, RawTruths)"/>), and which truth values the documents a context admits can give it (<see cref="Over"/>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Both answers over-approximate, and that is what makes them sound.</b> <see cref="Kept(bool, ReadingTable, RawTruths)"/> may name documents a
    /// row cannot be — it is what an assumed predicate establishes, so a wider answer is a weaker fact.
    /// <see cref="Over"/> may name truth values no row takes — it is what a verdict is read from, so a wider answer is
    /// a verdict not reached. Where a reading's behaviour has not been measured the answer is the widest, and a
    /// literal of a kind the reading is never compared with answers the same: the loader does not build one, and
    /// knowing nothing is the safe way to meet one anyway.
    /// </para>
    /// <para>
    /// <b>A row Calcite raises on is no truth value</b> (<see cref="Truths.Raises"/>). A <c>RETURNING</c> asserts its
    /// type and throws on anything else, and a cast throws on a string it cannot parse. Such a row is not one a
    /// predicate keeps, so it constrains nothing an assumed predicate establishes: that is the asymmetry
    /// <c>DESIGN.md</c> records for <c>RETURNING</c>, the caller's declaration held rather than checked. It supports no
    /// verdict either, because a verdict that deleted the predicate would answer where Calcite fails.
    /// </para>
    /// <para>
    /// <b>The readings</b>, by name: <c>text</c> is <c>JSON_VALUE</c> read as text, whose rendering of a scalar is the
    /// accessor's and which answers SQL null for an absent path, a null, an object and an array. <c>raw</c> is the value
    /// the service holds: a promoted column, the split rule's <c>ANY</c> marker, <c>id</c>. <c>typed:T</c> is a
    /// <c>RETURNING T</c>. <c>cast:T:r</c> is a cast to <c>T</c> over reading <c>r</c>: a numeric cast, the cast to
    /// text over a raw value, which renders an object and an array as well, or the text's parse as a boolean.
    /// </para>
    /// </remarks>
    /// <param name="Reader">How the value is read: <c>text</c>, <c>raw</c>, <c>typed:T</c> or <c>cast:T:r</c>.</param>
    /// <param name="Test">What is asked: a comparison operator, <c>in</c>, <c>is null</c>, <c>is defined</c>, a type test, or <c>LIKE</c>.</param>
    /// <param name="Operand">The literal compared with, in <see cref="JsonValues"/>' spelling, <c>LIKE</c>'s pattern as a string; <c>null</c> for a parameter and a test.</param>
    /// <param name="Points">The literals of an <c>in</c>.</param>
    /// <param name="Parameter">Whether the value is compared with a parameter, whose value is not known.</param>
    internal sealed record PredicateAtom(string Reader, string Test, string? Operand, ValueSet<string>? Points, bool Parameter)
    {

        public const string Equal = "=";
        public const string NotEqual = "<>";
        public const string Less = "<";
        public const string LessOrEqual = "<=";
        public const string Greater = ">";
        public const string GreaterOrEqual = ">=";
        public const string InTest = "in";
        public const string NullTest = "is null";
        public const string DefinedTest = "is defined";

        public const string LikeTest = "LIKE";

        public const string TextReader = "text";
        public const string RawReader = "raw";

        /// <summary>Every <c>RETURNING</c>, whatever its type, as a row names them all (<c>testreads</c>, G8).</summary>
        public const string TypedReaders = "typed";

        /// <summary>Every computed place's call, whatever its function, as a row names them all (<c>testreads</c>).</summary>
        public const string CallReaders = "call";

        /// <summary>
        /// What a one-place test's body reads over a reading it cannot take apart, as a row says (<c>testreads</c>): nothing,
        /// a raise on every value, as over a field of every type and a call, measured in process (rows2).
        /// </summary>
        public const string RaisesReader = "raises";

        /// <summary>
        /// The forms a reading is written as apart from its accessor (<c>SqlValue.Form</c>, h15b), each keyed by its own row of
        /// what a one-place test's body reads over it (<c>testreads</c>): a field of the input, an item chain, a cast to <c>ANY</c>,
        /// and a cast of the text to <c>VARCHAR</c> a test is asked over.
        /// </summary>
        public const string FieldForm = "field", ItemForm = "item", AnyCastForm = "cast:ANY", TextCastForm = "cast:VARCHAR";

        /// <summary>
        /// A reading of a path holding an element that no row measured as of a path holding it: an accessor the readings of an
        /// index do not name (<c>asofapath</c>), and any reading written apart (h15b). It reads its rows alone, which the cells
        /// read (<c>calcitereads</c>), a row no run measured as anything and a raise (<c>Calcite.ItemIsNullWhereNoElementIs</c>).
        /// </summary>
        public const string ElementReader = "element";

        /// <summary>
        /// <c>JSON_QUERY(DOC, path)</c> with no clause (G8): what it answers of each class is its row's alone
        /// (<c>Calcite.JsonQueryAnswersStructureOnly</c>, <c>calcitereads</c>), and no evaluator of its own reads it.
        /// </summary>
        public const string QueryReader = "query";

        /// <summary>Returns the reader of a <c>RETURNING</c> of a SQL type.</summary>
        public static string TypedReader(string type) => TypedReaders + ":" + type;

        /// <summary>Returns the reader of a cast to a SQL type over another reader.</summary>
        public static string CastReader(string target, string inner) => "cast:" + target + ":" + inner;

        /// <summary>
        /// Returns the reading a reader applies last, which its value is compared as: a cast's target over whatever it
        /// converts (<c>cast:DOUBLE</c> of <c>cast:DOUBLE:raw:ANY</c>), and any other reader itself. S keys what a reading
        /// compares a number Calcite wrote cast with by it (<c>RenderingTheory.TakesConstant</c>, G8).
        /// </summary>
        public static string Outermost(string reader) =>
            reader.StartsWith("cast:", StringComparison.Ordinal) && reader.IndexOf(':', "cast:".Length) is var colon and > 0 ? reader.Substring(0, colon) : reader;

        /// <summary>
        /// The columns a raw value is read through, as the rows name them: <c>Calcite.RawNullIsSqlNull</c> a promoted path's
        /// <c>VARIANT</c>, an <c>ANY</c> and a field typed <c>VARCHAR</c>, and <c>Calcite.ACharColumnComparesTheStringItHolds</c>
        /// a field typed <c>CHAR</c>.
        /// </summary>
        public static readonly IReadOnlyList<string> RawColumns = ["VARIANT", "ANY", "VARCHAR", "CHAR"];

        /// <summary>
        /// Returns a reader read through one raw column: <c>raw:VARIANT</c> for <c>raw</c>, <c>cast:VARCHAR:raw:ANY</c> for
        /// <c>cast:VARCHAR:raw</c>. The raw reading is always innermost, so the column is the reader's last segment.
        /// </summary>
        public static string InColumn(string reader, string column) => reader + ":" + column;

        /// <summary>Returns the raw value's reader through one column: <c>raw:VARIANT</c>.</summary>
        public static string RawIn(string column) => InColumn(RawReader, column);

        /// <summary>The raw column a reader is read through, or <c>null</c> for a reader naming none.</summary>
        public static string? ColumnOf(string reader)
        {
            foreach (var column in RawColumns)
                if (reader == RawReader + ":" + column || reader.EndsWith(":" + RawReader + ":" + column, StringComparison.Ordinal))
                    return column;

            return null;
        }

        /// <summary>A reader with its raw column dropped: what the host's tables key a reading by, its column apart.</summary>
        public static string Columnless(string reader) => ColumnOf(reader) is { } column ? reader.Substring(0, reader.Length - column.Length - 1) : reader;

        /// <summary>Whether a reader is the raw value itself, read through the union or through one column.</summary>
        public static bool IsRaw(string reader) => Columnless(reader) == RawReader;

        /// <summary>An integer type's limits, or <c>null</c>: what its readings raise or saturate past, and S's cells are cut at.</summary>
        public static (decimal Least, decimal Most)? IntegerLimits(string type) => type switch
        {
            "TINYINT" => (sbyte.MinValue, sbyte.MaxValue),
            "SMALLINT" => (short.MinValue, short.MaxValue),
            "INTEGER" => (int.MinValue, int.MaxValue),
            "BIGINT" => (long.MinValue, long.MaxValue),
            _ => null,
        };

        /// <summary>A comparison with a literal.</summary>
        public static PredicateAtom Compare(string reader, string op, string literal) => new(reader, op, literal, null, false);

        /// <summary>A comparison with a parameter.</summary>
        public static PredicateAtom CompareParameter(string reader, string op) => new(reader, op, null, null, true);

        /// <summary>
        /// A comparison with SQL's null by an operator its row says answers null over a null operand (<c>strictop</c>), as S's
        /// rule reads it (G8): UNKNOWN wherever the reading is read, raising where reading it raises. F never makes one.
        /// </summary>
        public static PredicateAtom CompareNull(string reader, string op) => new(reader, op, null, null, false) { NullOperand = true };

        /// <summary>Whether the value is compared with SQL's null (<see cref="CompareNull"/>); no other atom is.</summary>
        public bool NullOperand { get; init; }

        /// <summary>
        /// A comparison of two readings, over S's pair of their places (h11): the left read by <see cref="Reader"/>, the right
        /// by <paramref name="against"/>. F never makes one.
        /// </summary>
        public static PredicateAtom CompareReadings(string reader, string op, string against) => new(reader, op, null, null, false) { Against = against };

        /// <summary>
        /// A comparison of two readings with what each reading's order holds in process, as S's rows say and its pair rule
        /// hands them (<c>readerorder</c>, G3): <see cref="Itself"/>, <see cref="Reflexive"/>, or neither.
        /// </summary>
        public static PredicateAtom OrderedBy(PredicateAtom atom, ValueSet<string> left, ValueSet<string> right) => atom with { LeftOrders = left, RightOrders = right };

        /// <summary>The right reading of a comparison of two readings; <c>null</c> for every other atom.</summary>
        public string? Against { get; init; }

        /// <summary>What the left reading's order holds in process, of a comparison of two readings; none for every other atom.</summary>
        public ValueSet<string> LeftOrders { get; init; } = ValueSet<string>.Empty;

        /// <summary>What the right reading's order holds in process, of a comparison of two readings; none for every other atom.</summary>
        public ValueSet<string> RightOrders { get; init; } = ValueSet<string>.Empty;

        /// <summary>A reading's order holds this where the reading of a string is the string, so two read so compare as the strings do.</summary>
        public const string Itself = "itself";

        /// <summary>A reading's order holds this where two equal values read so compare equal.</summary>
        public const string Reflexive = "reflexive";

        /// <summary>
        /// A reading's order holds this where two numbers read so compare as the integers it reads: a whole number as itself,
        /// or written with a point as its whole double, which a cell keeps no spelling of (<c>Calcite.ScalarsCompareByValue</c>).
        /// </summary>
        public const string ExactValue = "exact";

        /// <summary>A reading's order holds this where two numbers read so compare as their doubles.</summary>
        public const string DoubleValue = "double";

        /// <summary>
        /// A reading's order holds this where two booleans read so compare as booleans: equal exactly where they are the same
        /// boolean, and false below true (<c>Calcite.ScalarsCompareByValue</c>).
        /// </summary>
        public const string BooleanValue = "boolean";

        /// <summary>
        /// A reading's order holds this where two numbers read so compare as the unsigned bytes of the integers it reads: by
        /// value where both are below 0 or neither is, and otherwise the one below 0 above, -1 above 0 and -128 above 127
        /// (<c>Calcite.ScalarsCompareByValue</c>'s <c>TINYINT</c>).
        /// </summary>
        public const string UnsignedValue = "unsigned";

        /// <summary>The readers of a parameter, one a SQL type: <c>param:BIGINT</c>, the reading the rendering graph reads a parameter's place by.</summary>
        public const string ParameterReaders = "param";

        /// <summary>Returns the reader of a parameter of a SQL type.</summary>
        public static string ParameterReader(string type) => ParameterReaders + ":" + type;

        /// <summary>The SQL type a parameter's reader reads, or <c>null</c> for any other reader.</summary>
        public static string? ParameterTypeOf(string reader) =>
            reader.StartsWith(ParameterReaders + ":", StringComparison.Ordinal) ? reader.Substring(ParameterReaders.Length + 1) : null;

        /// <summary>A membership in a set of literals.</summary>
        public static PredicateAtom In(string reader, ValueSet<string> points) => new(reader, InTest, null, points, false);

        /// <summary>A null test.</summary>
        public static PredicateAtom IsNull(string reader) => new(reader, NullTest, null, null, false);

        /// <summary>
        /// <c>IS_DEFINED</c> of the path the reader reads: what it asks is the document's, so it means one thing whatever
        /// the reading (<c>Service.IsDefined</c>, and the in-process body reads the document too).
        /// </summary>
        public static PredicateAtom IsDefined(string reader) => new(reader, DefinedTest, null, null, false);

        /// <summary><see cref="IsDefined(string)"/> asked over a reading its body reads as <paramref name="body"/> (<see cref="Body"/>).</summary>
        public static PredicateAtom IsDefined(string reader, string body) => IsDefined(reader) with { Body = body };

        /// <summary>
        /// A type test of the path the reader reads: what it asks is the document's kind, whatever the reading, as
        /// <see cref="IsDefined(string)"/>'s is; TRUE of the kinds its row says (<c>testkinds</c>, G7), absence never.
        /// </summary>
        public static PredicateAtom TypeTest(string reader, string test, ValueSet<string> kinds) => new(reader, test, null, null, false) { Kinds = kinds };

        /// <summary><see cref="TypeTest(string, string, ValueSet{string})"/> asked over a reading its body reads as <paramref name="body"/> (<see cref="Body"/>).</summary>
        public static PredicateAtom TypeTest(string reader, string test, ValueSet<string> kinds, string body) => TypeTest(reader, test, kinds) with { Body = body };

        /// <summary>The JSON kinds a type test is TRUE of, as its row says (<c>Calcite.TypeTestsAreTheirBodies</c>); none for every other atom.</summary>
        public ValueSet<string>? Kinds { get; init; }

        /// <summary>
        /// What a one-place test's in-process body reads in place of <see cref="Reader"/>, the reading it is asked over, as its
        /// row says (<c>testreads</c>): the raw value, or <see cref="RaisesReader"/>; <c>null</c> for a test read as its own
        /// reading, and for every other atom.
        /// </summary>
        public string? Body { get; init; }

        /// <summary>
        /// A match of the text read against a literal pattern: <c>LIKE</c>, TRUE or FALSE where the reading is not null and
        /// UNKNOWN where it is, matched as Calcite's runtime matches.
        /// </summary>
        public static PredicateAtom Affix(string reader, string op, string pattern) => new(reader, op, Of(pattern), null, false);

        /// <summary>Whether a string names a comparison operator.</summary>
        public static bool IsComparison(string op) => op is Equal or NotEqual or Less or LessOrEqual or Greater or GreaterOrEqual;

        /// <summary>
        /// Whether the facts graph reads the atom as Calcite does on TRUE and FALSE, by the rows of the readings it reads so
        /// (<c>readsexactly</c>, <c>Calcite.TheFactsGraphReadsTheseReadingsExactly</c>): a presence test by the presence tests'
        /// row and a type test by the type tests', whatever reads its path, and any other by its reading, a raw value with the
        /// column it is read through, beside the class of what it is compared with, <c>Number</c> where that holds a number and
        /// <c>None</c> otherwise. So a raw value read through a column the row does not name is read coarsely.
        /// </summary>
        /// <param name="exact">The readings the rows say the facts graph reads exactly, beside each class.</param>
        public bool ReadExactly(ValueSet<(string, CosmosValueClass)> exact) =>
            exact.Contains(Test == DefinedTest ? (RenderingFamily.PresenceTest, CosmosValueClass.None) : Kinds is not null ? (RenderingFamily.TypeTest, CosmosValueClass.None)
                : (Reader, Operand is { } operand && IsNumber(operand) || Points is { } points && points.AsEnumerable().Any(IsNumber) ? CosmosValueClass.Number : CosmosValueClass.None));

        /// <summary>The operator whose truth is this one's falsehood, on a row where either is known.</summary>
        public static string Negate(string op) => op switch
        {
            Equal => NotEqual,
            NotEqual => Equal,
            Less => GreaterOrEqual,
            LessOrEqual => Greater,
            Greater => LessOrEqual,
            GreaterOrEqual => Less,
            _ => throw new ArgumentOutOfRangeException(nameof(op), op, null),
        };

        /// <summary>The operator that means the same with its operands the other way round.</summary>
        public static string Mirror(string op) => op switch
        {
            Less => Greater,
            LessOrEqual => GreaterOrEqual,
            Greater => Less,
            GreaterOrEqual => LessOrEqual,
            _ => op,
        };

        /// <summary>The test the rows key an ordering by, and an equality by its own.</summary>
        static CosmosServiceTest ServiceTestOf(string op) => op switch
        {
            Less => CosmosServiceTest.Less,
            LessOrEqual => CosmosServiceTest.LessOrEqual,
            Greater => CosmosServiceTest.Greater,
            GreaterOrEqual => CosmosServiceTest.GreaterOrEqual,
            _ => CosmosServiceTest.Equal,
        };

        /// <summary>
        /// Returns what a path holds in every document on which the atom takes the given truth value: the documents a
        /// row it keeps (<paramref name="truth"/> <c>true</c>), or a row its negation keeps, can be. Each class of value is
        /// read as the readings rules say (<paramref name="readings"/>, G7): by the reading the reader is evaluated as there;
        /// and a cast of a raw value to text by what its column answers (<paramref name="columns"/>), as a cell of it reads.
        /// </summary>
        /// <param name="truth">Whether the atom is TRUE of the row, or FALSE.</param>
        /// <param name="readings">Every reading's rows, the readings vocabulary's table.</param>
        /// <param name="columns">The raw columns' union, the readings vocabulary's <c>rawunion</c>.</param>
        /// <returns>An over-approximation of those documents.</returns>
        public PathValues Kept(bool truth, ReadingTable readings, RawTruths columns) => Kept(truth, readings, columns, AllTypes);

        /// <summary>
        /// What <see cref="Kept(bool, ReadingTable, RawTruths)"/> says of a path that holds one of these types where it is
        /// there: each case it joins met with them first, so a case of another type drops out rather than widening the
        /// rest, as a numbers' window beside a string would lose the string's value.
        /// </summary>
        public PathValues Kept(bool truth, ReadingTable readings, RawTruths columns, ValueSet<string> types)
        {
            var among = PathValues.OfTypes(types);

            // True where the path is there, a null included, and false only where it is not.
            if (Test == DefinedTest)
                return PathValues.Meet(truth ? PathValues.AnythingThere : PathValues.OfKinds(ValueSet.Of(PathValues.AbsentKind)), among);

            if (Kinds is { } kinds)
                return PathValues.Meet(PathValues.OfKinds(truth ? kinds : ValueSet.From(PathValues.AllKinds.Except(kinds))), among);

            if (Against is not null)
                return among;

            // The classes are grouped by the reading the table derives for each (G7), none where it derives none, so one read of
            // a group's first class stands for every class of it: the evaluator a row names, or the rows alone. The reader's own
            // group and the group of no reading first, a group whole where it is the only one; each met with the kinds of its
            // classes otherwise, and joined.
            var groups = CosmosValueClasses.Kinds.AsEnumerable().GroupBy(k => readings[Reader].AliasOf(k)).OrderBy(g => g.Key is null || g.Key == Reader ? 0 : 1).ToList();
            PathValues KeptOver(IGrouping<string?, CosmosValueClass> group) => KeptBy(EvaluatorOf(Reader, readings, group.First()).Reading, truth, columns, types);
            if (groups.Count == 1)
                return KeptOver(groups[0]);

            return groups.Skip(1).Aggregate(PathValues.Meet(KeptOver(groups[0]), PathValues.OfKinds(KindsOf(groups[0]))),
                (kept, group) => PathValues.Join(kept, PathValues.Meet(KeptOver(group), PathValues.OfKinds(KindsOf(group)))));
        }

        /// <summary>The JSON kinds the classes hold.</summary>
        static ValueSet<string> KindsOf(IEnumerable<CosmosValueClass> classes) =>
            ValueSet.From(classes.SelectMany(c => CosmosValueClasses.JsonKinds.Where(k => k.Class == c).Select(k => k.Kind)));

        /// <summary>
        /// What a path of these types holds where the atom, evaluated by the reading, takes the truth value: an equality's
        /// cases, and a membership's, met with them before they are joined.
        /// </summary>
        PathValues KeptBy(Reading reading, bool truth, RawTruths columns, ValueSet<string> types) =>
            PathValues.Meet(KeptBy(reading, truth, columns, literal => reading.KeptEqual(literal, columns, types)), PathValues.OfTypes(types));

        /// <summary>What a path holds where the atom, evaluated by the reading, takes the truth value, an equality TRUE by <paramref name="equal"/>.</summary>
        PathValues KeptBy(Reading reading, bool truth, RawTruths columns, Func<string, PathValues> equal)
        {
            // TRUE or FALSE only where the value matched is not null.
            if (Test == LikeTest)
                return reading.KeptNull(false, columns);

            if (Parameter)
                return reading.KeptParameter(columns);

            // Never TRUE nor FALSE: no document is kept either way.
            if (NullOperand)
                return PathValues.OfKinds(ValueSet<string>.Empty);

            switch (Test)
            {
                case Equal:
                    return truth ? equal(Operand!) : reading.KeptUnequal(Operand!, columns);
                case NotEqual:
                    return truth ? reading.KeptUnequal(Operand!, columns) : equal(Operand!);
                case Less or LessOrEqual or Greater or GreaterOrEqual:
                    return reading.KeptOrder(truth ? Test : Negate(Test), Operand!, columns);
                case InTest when Points is { Count: > 0 }:
                    return truth
                        ? Points.Select(equal).Aggregate(Reading.Either)
                        : Points.Select(point => reading.KeptUnequal(point, columns)).Aggregate(PathValues.Meet);
                case NullTest:
                    return reading.KeptNull(truth, columns);
                default:
                    return PathValues.Anything;
            }
        }

        /// <summary>
        /// Returns the truth values the atom may take over the documents a path's knowledge admits.
        /// </summary>
        /// <param name="possible">What the path may hold.</param>
        /// <param name="readings">Every reading's rows, the readings vocabulary's table.</param>
        /// <returns>An over-approximation of those truth values; <see cref="Truths.None"/> where no document is admitted.</returns>
        public Truths Over(PathValues possible, ReadingTable readings)
        {
            var truths = Truths.None;
            foreach (var state in State.Enumerate(possible))
            {
                truths |= On(state, readings);
                if ((truths & Truths.Any) == Truths.Any)
                    break;
            }

            return truths;
        }

        /// <summary>Whether the atom is TRUE of every document the knowledge admits.</summary>
        public bool AlwaysTrue(PathValues possible, ReadingTable readings) => (Over(possible, readings) & ~Truths.True) == Truths.None;

        /// <summary>Whether the atom is FALSE, never UNKNOWN, of every document the knowledge admits.</summary>
        public bool AlwaysFalse(PathValues possible, ReadingTable readings) => (Over(possible, readings) & ~Truths.False) == Truths.None;

        /// <summary>Whether the atom is TRUE of no document the knowledge admits, and raises on none.</summary>
        public bool NeverTrue(PathValues possible, ReadingTable readings) => (Over(possible, readings) & (Truths.True | Truths.Raises)) == Truths.None;

        /// <summary>
        /// Determines whether Calcite may raise on some document holding a value the path's knowledge admits: the raise
        /// evaluator, which reads every state the path may hold through its cell (<see cref="PathCell.Of"/>,
        /// <see cref="OnCell"/>), whose answers carry the raises the coarse readings leave out, and never stops while a state
        /// is left. A pattern the units' rows leave unread, U+0000 among them, may raise; an answer that decides nothing,
        /// exactly <see cref="Truths.Any"/>, counts as one; and a comparison with a parameter raises where its reading's
        /// answer to one raises (<see cref="ParameterOn"/>), and nowhere else, since its undecided truth value is no raise.
        /// </summary>
        /// <param name="possible">What the path may hold.</param>
        /// <param name="columns">The raw columns' union, the readings vocabulary's <c>rawunion</c>.</param>
        /// <param name="readings">Every reading's rows, the readings vocabulary's table.</param>
        public bool RaisesOver(PathValues possible, RawTruths columns, ReadingTable readings)
        {
            // LIKE answers TRUE and FALSE for a pattern it leaves unread, neither a raise nor undecided, so it is asked here.
            if (Test == LikeTest && LikePattern.Read(StringOf(Operand!), readings.Units) is null)
                return true;

            foreach (var state in State.Enumerate(possible))
            {
                var cell = PathCell.Of(state);
                var truths = Parameter ? ParameterOn(cell, columns, readings) : OnCell(cell, columns, readings);
                if ((truths & Truths.Raises) != 0 || Parameter == false && truths == Truths.Any)
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Determines whether Calcite may answer UNKNOWN on some document holding a value the path's knowledge admits: read as
        /// <see cref="RaisesOver"/> reads a raise, every state through its cell, an answer that decides nothing among them.
        /// A comparison with a parameter may, the parameter bound to a null.
        /// </summary>
        /// <param name="possible">What the path may hold.</param>
        /// <param name="columns">The raw columns' union, the readings vocabulary's <c>rawunion</c>.</param>
        /// <param name="readings">Every reading's rows, the readings vocabulary's table.</param>
        public bool UnknownOver(PathValues possible, RawTruths columns, ReadingTable readings)
        {
            if (Parameter)
                return true;

            foreach (var state in State.Enumerate(possible))
                if ((OnCell(PathCell.Of(state), columns, readings) & Truths.Unknown) != 0)
                    return true;

            return false;
        }

        /// <summary>
        /// The truth values a comparison with a parameter may take on a cell, beside a raise wherever Calcite may raise
        /// whatever the parameter is bound to (<c>Calcite.AParameterComparesAsItsComparand</c>): the reading evaluated as the
        /// readings rules say over the cell's class, as <see cref="OnCell"/> evaluates it, its own answer beside its null
        /// test's and, for a raw value or its cast to text, its column's answer beside a parameter.
        /// </summary>
        internal Truths ParameterOn(PathCell cell, RawTruths columns, ReadingTable readings) =>
            EvaluatorOf(Reader, readings, CosmosValueClasses.Of(cell)).Reading.ParameterOn(cell, Test, columns);

        /// <summary>The truth values the atom may take on one kind of document, its class read as the readings rules say.</summary>
        internal Truths On(State state, ReadingTable readings)
        {
            // A one-place test answers the document's kind through what reads it (Calcite.TypeTestsAreTheirBodies, rows2):
            // the reading it is asked over, then its body's, raising where either raises, a body that raises everywhere among them.
            if (Test == DefinedTest || Kinds is not null)
                return WhereRead(EvaluatorOf(Reader, readings, State.ClassOf(state)).Reading.Null(state), WhereRead(EvaluatorOf(Body ?? Reader, readings, State.ClassOf(state)).Reading.Null(state), ByKind(state)));

            if (Against is not null || state is State.Unknown)
                return Truths.Any;

            var (by, reading) = EvaluatorOf(Reader, readings, State.ClassOf(state));
            if (Test == LikeTest)
                return Matched(reading.Null(state), state is State.Scalar { Value: var v } && IsString(v) && readings[by].ReadsAs(CosmosValueClass.String, CalciteRead.Itself) ? v : null, readings.Units);

            if (Parameter)
                return reading.Parameter(state);

            if (NullOperand)
                return ComparedWithNull(reading.Null(state));

            switch (Test)
            {
                case Equal:
                    return reading.Equal(state, Operand!);
                case NotEqual:
                    return Swap(reading.Equal(state, Operand!));
                case Less or LessOrEqual or Greater or GreaterOrEqual:
                    return reading.Order(state, Test, Operand!);
                case InTest when Points is { Count: > 0 }:
                    return Points.Select(point => reading.Equal(state, point)).Aggregate(Or);
                case NullTest:
                    return reading.Null(state);
                default:
                    return Truths.Any;
            }
        }

        /// <summary>What a one-place test asks of a kind of document: presence, or a kind its row says it is TRUE of.</summary>
        Truths ByKind(State state) => Kinds is not { } kinds
            ? state is State.Absent ? Truths.False : state is State.Unknown ? Truths.True | Truths.False : Truths.True
            : state switch
            {
                State.Absent => Truths.False,
                State.Null => kinds.Contains(NullType) ? Truths.True : Truths.False,
                State.Scalar s => kinds.Contains(TypeOf(s.Value)) ? Truths.True : Truths.False,
                State.AnyString => kinds.Contains(StringType) ? Truths.True : Truths.False,
                State.AnyNumber n => kinds.Contains(n.Integral ? IntegerType : FractionType) ? Truths.True : Truths.False,
                State.Structure s => kinds.Contains(s.Type) ? Truths.True : Truths.False,
                _ => Truths.True | Truths.False,
            };

        /// <summary>An answer through a reading, by its null test's truths: the answer where it reads a value or null, a raise where it raises.</summary>
        static Truths WhereRead(Truths isNull, Truths answer) => (isNull & Truths.Raises) | ((isNull & (Truths.True | Truths.False)) != 0 ? answer : Truths.None);

        /// <summary>
        /// The truth values the atom may take on one cell of a path's import: <see cref="On"/>'s, through the reading's cell
        /// methods. The rendering check's Calcite side. The reading is evaluated as the readings rules say over the cell's
        /// class (<paramref name="readings"/>, G7), the table the facts graph reads, and by its rows alone over a class they
        /// derive none for; <c>LIKE</c> where the rows it is evaluated by read a string as itself. Never asked of a
        /// comparison with a parameter, which the rendering graph reads no atom of and the facts graph reads on a cell
        /// through <see cref="ParameterOn"/>.
        /// </summary>
        internal Truths OnCell(PathCell cell, RawTruths columns, ReadingTable readings)
        {
            if (Against is not null)
                return cell is PathCell.Pair pair ? OnPair(pair, columns, readings) : Truths.Any;

            if (Test == DefinedTest || Kinds is not null || cell is PathCell.Unknown)
                return On(cell.Coarse, readings);

            var (by, reading) = EvaluatorOf(Reader, readings, CosmosValueClasses.Of(cell));
            var rows = readings[by];
            if (Test == LikeTest)
                return rows.ReadsAs(CosmosValueClass.String, CalciteRead.Itself) ? LikeOn(cell, reading.NullOn(cell, columns), rows, readings.Units) : Truths.Any;

            if (NullOperand)
                return ComparedWithNull(reading.NullOn(cell, columns));

            switch (Test)
            {
                case Equal:
                    return reading.EqualOn(cell, Operand!, columns);
                case NotEqual:
                    return Swap(reading.EqualOn(cell, Operand!, columns));
                case Less or LessOrEqual or Greater or GreaterOrEqual:
                    return reading.OrderOn(cell, Test, Operand!, columns);
                case InTest when Points is { Count: > 0 }:
                    return Points.Select(point => reading.EqualOn(cell, point, columns)).Aggregate(Or);
                case NullTest:
                    return reading.NullOn(cell, columns);
                default:
                    return On(cell.Coarse, readings);
            }
        }

        /// <summary>
        /// A comparison of two readings on a cell of their pair: raising alone where a side's column fails the test over the
        /// side whatever it is compared with (<see cref="FailsBesideAny"/>), or where a side's reading reads no number of its
        /// cell (<see cref="ReadsNone"/>) off one reading's diagonal; otherwise raising where either read raises, UNKNOWN
        /// where either reads null, and where both read a value, the order the cell parts them by where both readings'
        /// orders hold that each reads a string as itself and the cell holds strings on both sides, or where one reading reads
        /// one value the cell holds on both sides and its order holds that equal values read so compare equal, or where both
        /// orders hold one claim of how two scalars compare and the cell lies one way so (<see cref="Scalar"/>, 3B)
        /// (<see cref="LeftOrders"/>, <see cref="RightOrders"/>, which S's rows say, G3); TRUE or FALSE otherwise.
        /// </summary>
        Truths OnPair(PathCell.Pair pair, RawTruths columns, ReadingTable readings)
        {
            if (pair.Left is PathCell.Unknown || pair.Right is PathCell.Unknown)
                return Truths.Any;

            // A test a column does not compile fails the statement whatever either side holds, as against a literal, so the
            // pair answers nothing on any cell but the failure, a null's among them. A column ordered against itself Calcite
            // simplifies before it compiles, and it answers; read so it is harmless, no agreement over a raise alone lifted.
            if (FailsBesideAny(Reader, Test, pair.Left, columns) || FailsBesideAny(Against!, Mirror(Test), pair.Right, columns))
                return Truths.Raises;

            // A side its reading reads no number of raises on every inhabitant, as against a literal, and Calcite reads both
            // sides of a comparison whatever either holds, a null's among them, so the pair answers that raise alone. One
            // reading's diagonal is not asked so: Calcite keeps a text cast compared with itself where the cast reads no
            // number, so the reflexive order places it as before; a RETURNING so compared, which Calcite fails there, is
            // TODO.md's.
            var (left, right) = (EvaluatorOf(Reader, readings, CosmosValueClasses.Of(pair.Left)).Reading, EvaluatorOf(Against!, readings, CosmosValueClasses.Of(pair.Right)).Reading);
            var reflexive = Reader == Against && pair.OneValue && LeftOrders.Contains(Reflexive);
            if (reflexive == false && (ReadsNone(left, pair.Left) || ReadsNone(right, pair.Right)))
                return Truths.Raises;

            var (l, r) = (left.NullOn(pair.Left, columns), right.NullOn(pair.Right, columns));
            var truths = ((l | r) & Truths.Raises) | (((l | r) & Truths.True) != 0 ? Truths.Unknown : 0);
            if ((l & Truths.False) == 0 || (r & Truths.False) == 0)
                return truths;

            var placed = pair.Order is int && (reflexive || LeftOrders.Contains(Itself) && RightOrders.Contains(Itself) && HoldsStrings(pair.Left) && HoldsStrings(pair.Right));
            return truths | ((placed ? pair.Order : Scalar(pair, left, right)) is int order ? Ordered(Test, order) : Truths.True | Truths.False);
        }

        /// <summary>
        /// Whether a reading reads no number of a cell of them: an integer type's past its range, or of numbers no whole
        /// double of which lies within it (<see cref="Reading.ReadsNoNumberOf"/>), every one of which it raises on.
        /// </summary>
        static bool ReadsNone(Reading reading, PathCell cell) => IsNumeric(cell) && reading.ReadsNoNumberOf(cell);

        /// <summary>
        /// How two scalars of a pair cell lie as both readings compare them, where both readings' orders hold one claim of
        /// how (<c>Calcite.ScalarsCompareByValue</c>, 3B), and that is one way on every inhabitant: two numbers read as the
        /// integers an integer type reads, each by the ways its reading reads it (<see cref="Reading.NumbersOn"/>), the cell
        /// keeping no spelling; or read as their doubles; or read as the unsigned bytes of the integers they read, by value
        /// where both sides lie below 0 or neither does, and the side below 0 above where one does; one value on both sides
        /// read alike so, level; and two booleans as false below true. <c>null</c> anywhere else.
        /// </summary>
        int? Scalar(PathCell.Pair pair, Reading left, Reading right)
        {
            if (Claims(BooleanValue))
                return IsBoolean(pair.Left) && IsBoolean(pair.Right) ? pair.Order : null;

            if ((Claims(ExactValue) || Claims(DoubleValue) || Claims(UnsignedValue)) == false || IsNumeric(pair.Left) == false || IsNumeric(pair.Right) == false)
                return null;

            if (pair.OneValue)
                return Reader == Against ? 0 : null;

            var (l, r) = (left.NumbersOn(pair.Left), right.NumbersOn(pair.Right));
            if (Claims(UnsignedValue))
                return pair.Compared(l, r) is int order && Below(pair.Left, l) is bool leftBelow && Below(pair.Right, r) is bool rightBelow
                    ? leftBelow == rightBelow ? order : leftBelow ? 1 : -1
                    : null;

            return Claims(ExactValue) ? pair.Compared(l, r) : pair.Compared((false, true), (false, true));

            static bool IsBoolean(PathCell cell) => cell is PathCell.Point { Value: var v } && TypeOf(v) == BooleanType;
        }

        /// <summary>
        /// Whether every integer a reading reads of a side lies below 0, by each way it reads one (<see cref="Reading.NumbersOn"/>):
        /// by its value, or by its double, which a reading reads where it is whole, -0.0 as 0; <c>null</c> where some lies
        /// below 0 and some does not, or the side is no number. The side of 0 an unsigned byte's order turns at
        /// (<see cref="UnsignedValue"/>).
        /// </summary>
        static bool? Below(PathCell cell, (bool Value, bool Double) ways)
        {
            var sides = new HashSet<int?>();
            if (ways.Value)
                sides.Add(cell switch
                {
                    PathCell.Point { Value: var v } when TryNumberOf(v, out var x) => x < 0 ? -1 : 1,
                    PathCell.Numbers n => n.Side(-0.5m),
                    _ => null,
                });
            if (ways.Double)
                sides.Add(cell switch
                {
                    PathCell.Point { Value: var v } => DoubleBound.Of(v) < -0.5 ? -1 : 1,
                    PathCell.Numbers n => n.DoubleSide(-0.5),
                    _ => null,
                });

            return sides.Count == 1 && sides.Single() is int side ? side < 0 : null;
        }

        /// <summary>Whether both readings' orders hold a claim of how two scalars read so compare (<c>Calcite.ScalarsCompareByValue</c>).</summary>
        bool Claims(string claim) => LeftOrders.Contains(claim) && RightOrders.Contains(claim);

        /// <summary>A cell of numbers, or a point holding one.</summary>
        static bool IsNumeric(PathCell cell) => cell is PathCell.Numbers || cell is PathCell.Point { Value: var v } && IsNumber(v);

        /// <summary>
        /// Whether a side read through a raw column fails the comparison over the class its cell holds whatever it is compared
        /// with: its column's answer to the test as that side meets it, the comparison's own on the left and its mirror on the
        /// right, where <c>l &lt; r</c> is <c>r &gt; l</c>, beside any class, the key <see cref="ParameterOn"/> reads
        /// (<see cref="RawKey.Parameter"/>), is a raise and nothing else, as where the column does not compile the test
        /// (<c>Calcite.RawNullIsSqlNull</c>'s <c>VARIANT</c> ordering), reads the class as no value of it (a <c>VARCHAR</c>
        /// or a <c>CHAR</c> column over a number, and its cast to text) or casts it to none (a <c>VARIANT</c> over a structure,
        /// <c>Calcite.CastOfARawValueToText</c>). A side through no column, or a cell of no one class, reads no such key.
        /// </summary>
        static bool FailsBesideAny(string reader, string test, PathCell cell, RawTruths columns) =>
            ColumnOf(reader) is not null && RawKey.On(reader, cell, KeyedBy(test), null) is { } key && columns[key] is { Whole: Truths.Raises, Compared: Truths.None };

        /// <summary>
        /// The test a comparison reads a raw column's key by beside no literal, a parameter's or another reading's: an
        /// ordering's own, and <c>=</c>'s for <c>&lt;&gt;</c>, which no key holds, as a comparison with a literal swaps
        /// <c>=</c>'s answer for it.
        /// </summary>
        static string KeyedBy(string op) => op == NotEqual ? Equal : op;

        /// <summary>A cell of strings, or a point holding one.</summary>
        static bool HoldsStrings(PathCell cell) => cell is PathCell.Strings || cell is PathCell.Point { Value: var v } && IsString(v);

        static Truths Ordered(string op, int order) => (op switch
        {
            Equal => order == 0,
            NotEqual => order != 0,
            Less => order < 0,
            LessOrEqual => order <= 0,
            Greater => order > 0,
            _ => order >= 0,
        }) ? Truths.True : Truths.False;

        /// <summary>
        /// The <c>Calcite.*</c> rows the reading's answers on a cell rest on: the rows naming the reading and each it is
        /// evaluated as, the rows naming each one's evaluator among them; a match, <c>LIKE</c>'s units' too; a comparison of
        /// two readings, both's.
        /// </summary>
        internal ValueSet<string> RestsOn(ReadingTable readings) => Kinds is not null ? readings.TestRows(Test)
            : Against is not null ? RestsOf(Reader, readings).Union(RestsOf(Against, readings))
            : Test == DefinedTest ? ValueSet<string>.Empty
            : Test == LikeTest ? RestsOf(Reader, readings).Union(readings.UnitRows) : RestsOf(Reader, readings);

        /// <summary>
        /// What a reader's answers rest on: its rows', and each reading's it is evaluated as, the rows naming the evaluator
        /// that reads each among them (G7).
        /// </summary>
        static ValueSet<string> RestsOf(string reader, ReadingTable readings) =>
            readings[reader].As.AsEnumerable().Select(a => a.Reader).Prepend(reader).Distinct()
                .Aggregate(ValueSet<string>.Empty, (rests, by) => rests.Union(readings[by].Cites));

        /// <summary>
        /// The reading a reader is evaluated as over a class, and that reading's name: the one the readings rules derive for
        /// the class (G7), itself over every class and over a cell of no one class where a row names its evaluator, another a
        /// row reads it as over a class both read alike, evaluated as that reading's rows say; over a class no rule derives one
        /// for, the reader's rows alone, anything and a raise where they say nothing.
        /// </summary>
        static (string By, Reading Reading) EvaluatorOf(string reader, ReadingTable readings, CosmosValueClass? kind) =>
            readings[reader].AliasOf(kind ?? CosmosValueClass.None) is { } by ? (by, Reading.Named(by, readings[by])) : (reader, Reading.Alone(readings[reader]));

        /// <summary>
        /// Builds the evaluator a reading's rows name as an atom over the reading builds it (<see cref="Reading.Named"/>), so
        /// that rows it cannot be built from fail where they are read rather than at a statement's first evaluation: a mode
        /// read within the range of a type no range is given for.
        /// </summary>
        public static void BuildEvaluator(string reader, ReadingRows rows) => Reading.Named(reader, rows);

        /// <summary>
        /// <c>LIKE</c>'s truths from the null test's of the same value: UNKNOWN where the value is null, raising where reading
        /// it raises, and where it is not, the match, decided of a known string the rows read as itself.
        /// </summary>
        Truths Matched(Truths isNull, string? literal, ValueSet<LikeUnit> units) =>
            (isNull & Truths.Raises) | ((isNull & Truths.True) != 0 ? Truths.Unknown : 0)
            | ((isNull & Truths.False) == 0 ? 0
                : literal is not null && Like(StringOf(literal), StringOf(Operand!), units) is bool match ? match ? Truths.True : Truths.False
                : Truths.True | Truths.False);

        /// <summary>
        /// <c>LIKE</c> on a cell, S's (h07): UNKNOWN where the null test finds null, raising where it raises, and where it
        /// finds a value, the match, its pattern read by Calcite's rows of its units (G7), so one they leave unread is either.
        /// A string the reading's rows read as itself is matched; a cell an affix cut by the pattern's spelling matches as
        /// cut where each unit read as a run or one reads the cell's classes as the spelling does (<see cref="LikePattern.OnLike"/>,
        /// <see cref="LikePattern.OnNotLike"/>), and by <c>%</c>, which no cut parts, as the half every string is in, a number's
        /// rendering of ASCII and a structure's of any class alike. A class the rows read as rendered is matched as its
        /// rendering: a boolean as <c>true</c> or <c>false</c>, a number in its grammar's units (<see cref="Renderings.MayBeNumberUnit"/>),
        /// so a pattern holding another unit as itself misses every number, and a structure between its brackets
        /// (<see cref="Renderings.MayRenderStructureLike"/>). A value of another class the rows read as itself Calcite casts
        /// to a string and raises over, but where the pattern is <c>%</c> alone, which it reads as a null test
        /// (<c>Calcite.LikeReadsItsPatternsUnits</c>). Anything else is either.
        /// </summary>
        Truths LikeOn(PathCell cell, Truths isNull, ReadingRows rows, ValueSet<LikeUnit> units)
        {
            var truths = (isNull & Truths.Raises) | ((isNull & Truths.True) != 0 ? Truths.Unknown : 0);
            if ((isNull & Truths.False) == 0)
                return truths;

            var pattern = LikePattern.Read(StringOf(Operand!), units);
            var universal = pattern is not null && AffixPattern.Universal(pattern.Spelled);
            var kind = CosmosValueClasses.Of(cell);
            var renders = kind is { } read && rows.ReadsAs(read, CalciteRead.Renders);
            if (kind is { } held && held != CosmosValueClass.String && renders == false && rows.ReadsAs(held, CalciteRead.Itself))
                return truths | (universal ? Truths.True : Truths.Raises);

            static Truths Of(bool? match) => match is bool m ? m ? Truths.True : Truths.False : Truths.True | Truths.False;
            return truths | (pattern is null ? Truths.True | Truths.False : cell switch
            {
                PathCell.Point { Value: var v } when IsString(v) => Of(pattern.Matches(StringOf(v))),
                PathCell.Strings s when universal => Of(pattern.OnLike(s.Classes)),
                PathCell.Strings s when s.Like?.Contains(pattern.Spelled) == true => Of(pattern.OnLike(s.Classes)),
                PathCell.Strings s when s.NotLike?.Contains(pattern.Spelled) == true => Of(pattern.OnNotLike(s.Classes)),
                PathCell.Strings => Truths.True | Truths.False,
                PathCell.Point { Value: var v } when renders && TypeOf(v) == BooleanType => Of(pattern.Matches(Renderings.BooleanText(v))),
                PathCell.Point { Value: var v } when renders && IsNumber(v) => Of(universal ? pattern.OnLike(NoBand) : MayBeNumber(pattern) ? null : false),
                PathCell.Numbers when renders => Of(universal ? pattern.OnLike(NoBand) : MayBeNumber(pattern) ? null : false),
                PathCell.Structure { Type: var type } when renders => Of(universal ? pattern.OnLike(AllBands) : Renderings.MayRenderStructureLike(type, pattern) ? null : false),
                _ => Truths.True | Truths.False,
            });
        }

        /// <summary>Whether a pattern may match a number's rendering: each unit it reads as itself is one of the grammar's.</summary>
        static bool MayBeNumber(LikePattern pattern) =>
            pattern.Units.All(u => u.Row.Reads != LikeUnit.Itself || u.Unit.Length == 1 && Renderings.MayBeNumberUnit(u.Unit[0]));

        /// <summary>
        /// Whether a pattern matches text as <c>LIKE</c> reads each unit of it (<paramref name="units"/>, G7, <see cref="LikePattern"/>):
        /// a run of any characters, one code point in no class its row names, or the character itself; a surrogate pair is
        /// one unit of either. <c>null</c> for a pattern holding a unit no row reads, or read where its row was not measured.
        /// </summary>
        internal static bool? Like(string text, string pattern, ValueSet<LikeUnit> units) => LikePattern.Read(pattern, units)?.Matches(text);

        /// <summary>A comparison with SQL's null by an operator null over a null operand: UNKNOWN, beside a raise where reading the value raises.</summary>
        static Truths ComparedWithNull(Truths isNull) => (isNull & Truths.Raises) | Truths.Unknown;

        /// <summary>
        /// What a comparison with a parameter answers where a null test answers so: it reads the value as the null test
        /// does, so raises where that read does, and is anything where that read finds a value.
        /// </summary>
        static Truths ComparedWhereNotNull(Truths isNull) =>
            (isNull & Truths.Raises) | ((isNull & Truths.False) != 0 ? Truths.True | Truths.False | Truths.Unknown : 0);

        /// <summary>The truth values of <c>NOT</c> over these.</summary>
        public static Truths Swap(Truths truths) =>
            (truths & (Truths.Unknown | Truths.Raises)) | ((truths & Truths.True) != 0 ? Truths.False : 0) | ((truths & Truths.False) != 0 ? Truths.True : 0);

        /// <summary>The truth values of an <c>OR</c> of two predicates of one row, taking these; it may raise where either may.</summary>
        public static Truths Or(Truths a, Truths b)
        {
            var result = (a | b) & Truths.Raises;
            foreach (var x in Members(a))
                foreach (var y in Members(b))
                    result |= x == Truths.True || y == Truths.True ? Truths.True
                        : x == Truths.False && y == Truths.False ? Truths.False
                        : Truths.Unknown;

            return result;
        }

        static IEnumerable<Truths> Members(Truths truths)
        {
            if ((truths & Truths.True) != 0)
                yield return Truths.True;
            if ((truths & Truths.False) != 0)
                yield return Truths.False;
            if ((truths & Truths.Unknown) != 0)
                yield return Truths.Unknown;
        }

        /// <summary>
        /// One kind of document, as far as a path is concerned: what the documents a path's knowledge admits are
        /// enumerated as. A scalar a domain names is itself; otherwise a kind stands for every value of it the knowledge
        /// allows.
        /// </summary>
        internal abstract record State
        {

            public sealed record Absent : State;

            public sealed record Null : State;

            /// <summary>A scalar other than null, in <see cref="JsonValues"/>' spelling.</summary>
            public sealed record Scalar(string Value) : State;

            /// <summary>Any string but these.</summary>
            public sealed record AnyString(ValueSet<string> Except) : State;

            /// <summary>Any number of the kind within the bounds, which bind its value whether a decimal holds it or not.</summary>
            public sealed record AnyNumber(bool Integral, Bound? Lower, Bound? Upper) : State;

            /// <summary>An object or an array.</summary>
            public sealed record Structure(string Type) : State;

            /// <summary>A kind this does not know, of which nothing is said.</summary>
            public sealed record Unknown : State;

            public static readonly State AbsentState = new Absent();

            public static readonly State NullState = new Null();

            /// <summary>The class a state is of, which the rows key a reading by; <c>null</c> for one of no one class.</summary>
            public static CosmosValueClass? ClassOf(State state) => state switch
            {
                Absent => CosmosValueClass.Absent,
                Null => CosmosValueClass.Null,
                Structure { Type: var type } => CosmosValueClasses.OfKind(type),
                Scalar { Value: var v } => CosmosValueClasses.Of(v),
                AnyString => CosmosValueClass.String,
                AnyNumber => CosmosValueClass.Number,
                _ => null,
            };

            public static IEnumerable<State> Enumerate(PathValues x)
            {
                foreach (var kind in x.Kinds)
                {
                    switch (kind)
                    {
                        case PathValues.AbsentKind:
                            yield return AbsentState;
                            break;

                        case NullType:
                            if (x.Admits(NullValue))
                                yield return NullState;
                            break;

                        case ObjectType or ArrayType:
                            // A domain is a set of scalars, so a path with one holds no structure.
                            if (x.Values is null)
                                yield return new Structure(kind);
                            break;

                        case BooleanType:
                            foreach (var value in new[] { Of(true), Of(false) })
                                if (x.Admits(value))
                                    yield return new Scalar(value);
                            break;

                        case StringType or IntegerType or FractionType when x.Values is not null:
                            foreach (var value in x.Values)
                                if (TypeOf(value) == kind)
                                    yield return new Scalar(value);
                            break;

                        case StringType:
                            yield return new AnyString(ValueSet.From(x.Excluded.Where(IsString)));
                            break;

                        case IntegerType or FractionType:
                            yield return new AnyNumber(kind == IntegerType, x.Lower, x.Upper);
                            break;

                        default:
                            yield return new Unknown();
                            break;
                    }
                }
            }

        }

        /// <summary>
        /// How one reading of a path answers each test, on each kind of document, and what a row on which it answers says
        /// of the document.
        /// </summary>
        abstract class Reading
        {

            const Truths T = Truths.True;
            const Truths F = Truths.False;
            const Truths U = Truths.Unknown;
            const Truths R = Truths.Raises;

            /// <summary>
            /// The reading a reading's rows define where a rule derives that it reads a class (G7): the evaluator they name,
            /// with the modes the rows state of it and of the SQL type it evaluates a value of, keyed by the reading's own
            /// name where its columns' answers are, and reading its rows where it reads any. A typed or parse evaluator is
            /// given its type's limits here, where the row is read, which a mode reading a number within the type applies;
            /// the evaluator never reads the type itself. Every reading a rule derives names one.
            /// </summary>
            /// <param name="by">The reading's name, which keys its raw columns' answers.</param>
            /// <param name="rows">The reading's rows.</param>
            public static Reading Named(string by, ReadingRows rows) => rows.Evaluator is { } evaluator ? evaluator.Evaluator switch
            {
                CalciteEvaluator.Text => new Text(structures: false, evaluator.Modes),
                CalciteEvaluator.RawText => new RawText(by, evaluator.Modes),
                CalciteEvaluator.Raw => new Raw(by),
                CalciteEvaluator.Typed => new Typed(evaluator.Kinds, evaluator.Modes, IntegerLimits(evaluator.Type)),
                CalciteEvaluator.NumberCast => new NumberCast(evaluator.Modes, IntegerLimits(evaluator.Type)),
                CalciteEvaluator.BooleanCast => new BooleanCast(rows),
                CalciteEvaluator.Raising => new Raising(),
                _ => throw new InvalidOperationException($"The reading {by} names an evaluator no evaluator is: {evaluator}."),
            } : throw new InvalidOperationException($"The reading {by} names no evaluator.");

            /// <summary>The mode of the kind the rows state of an evaluator, one at most (<see cref="ReadingEvaluator.Unreadable"/>), or <c>null</c> where they state none.</summary>
            static ReadingMode? ModeOf(ValueSet<ReadingMode> modes, ReadingModeKind kind) => modes.AsEnumerable().SingleOrDefault(mode => mode.Kind == kind);

            /// <summary>
            /// The type's range where a mode the rows state reads or parses a number within it: the limits
            /// <see cref="Named"/> gives; <c>null</c> where the mode is not stated. A mode stated of a type given no range
            /// fails the reading, rather than read within none.
            /// </summary>
            static (decimal Least, decimal Most)? WithinType(bool stated, (decimal Least, decimal Most)? limits) =>
                stated ? limits ?? throw new InvalidOperationException("A row reads a number within the range of a type no range is given for.") : null;

            /// <summary>
            /// A reading's rows alone: what a test answers over a class whatever the value, where they say (<see cref="Answered"/>);
            /// anything and a raise of every test where they say nothing (<see cref="Unread"/>).
            /// </summary>
            public static Reading Alone(ReadingRows rows) => rows.Whole.Count == 0 && rows.Compared.Count == 0 ? Unread : new Answered(rows);

            /// <summary>A reading nothing defines: anything and a raise of every test, and nothing said of a row it keeps.</summary>
            public static readonly Reading Unread = new Unknown();

            /// <summary>The truth values of an equality between the value read and a literal.</summary>
            public abstract Truths Equal(State state, string literal);

            /// <summary>The truth values of an ordering between the value read and a literal.</summary>
            public abstract Truths Order(State state, string op, string literal);

            /// <summary>The truth values of <c>IS NULL</c> of the value read.</summary>
            public abstract Truths Null(State state);

            /// <summary>The truth values of any comparison of the value read with a parameter, which may itself be null.</summary>
            public abstract Truths Parameter(State state);

            /// <summary>What a path holds where an equality with the literal is TRUE.</summary>
            public abstract PathValues KeptEqual(string literal);

            /// <summary>What a path holds where an equality with the literal is FALSE.</summary>
            public abstract PathValues KeptUnequal(string literal);

            /// <summary>What a path holds where an ordering with the literal is TRUE.</summary>
            public abstract PathValues KeptOrder(string op, string literal);

            /// <summary>What a path holds where <c>IS NULL</c> takes the truth value.</summary>
            public abstract PathValues KeptNull(bool truth);

            /// <summary>What a path holds where a comparison with a parameter is TRUE or FALSE.</summary>
            public abstract PathValues KeptParameter();

            // Beside the raw columns' truths, which a cast of a raw value to text alone reads: by default, what it keeps without.
            public virtual PathValues KeptEqual(string literal, RawTruths columns) => KeptEqual(literal);

            /// <summary>
            /// What a path of these types holds where an equality with the literal is TRUE: by default what it holds met with
            /// them; by a reading that joins cases of different types, each case met first.
            /// </summary>
            public virtual PathValues KeptEqual(string literal, RawTruths columns, ValueSet<string> types) =>
                PathValues.Meet(KeptEqual(literal, columns), PathValues.OfTypes(types));

            public virtual PathValues KeptUnequal(string literal, RawTruths columns) => KeptUnequal(literal);

            public virtual PathValues KeptOrder(string op, string literal, RawTruths columns) => KeptOrder(op, literal);

            public virtual PathValues KeptNull(bool truth, RawTruths columns) => KeptNull(truth);

            public virtual PathValues KeptParameter(RawTruths columns) => KeptParameter();

            /// <summary>
            /// The numbers whose double is a number's, of either kind: its rounding interval (<see cref="DoubleBound.Rounding"/>),
            /// what a reading that compares by a double keeps beside it; every number where no decimal bounds it.
            /// </summary>
            protected static PathValues RoundingTo(double d)
            {
                var kept = PathValues.OfKinds(ValueSet.Of(IntegerType, FractionType));
                var (low, high) = DoubleBound.Rounding(d);
                if (low is decimal l)
                    kept = PathValues.Meet(kept, PathValues.Above(Bound.AtLeast(l)));
                if (high is decimal h)
                    kept = PathValues.Meet(kept, PathValues.Below(Bound.AtMost(h)));

                return kept;
            }

            /// <summary>
            /// The join of two states, a side that holds no number read as bounding none: a bound binds numbers alone, so a
            /// side of strings or booleans takes the other's, and the numbers' bounds survive the join. A side of no kind
            /// holds nothing, and is no side: <see cref="PathValues.Join"/> reads its domain, which none names, as any value.
            /// </summary>
            internal static PathValues Either(PathValues a, PathValues b)
            {
                static bool Numbers(PathValues x) => x.Kinds.Contains(IntegerType) || x.Kinds.Contains(FractionType);

                if (a.Kinds.Count == 0)
                    return b;
                if (b.Kinds.Count == 0)
                    return a;

                if (Numbers(a) == false)
                    a = a with { Lower = b.Lower, Upper = b.Upper };
                if (Numbers(b) == false)
                    b = b with { Lower = a.Lower, Upper = a.Upper };

                return PathValues.Join(a, b);
            }

            /// <summary>
            /// The numbers that may render as a text: an integer as its digits, which hold no point, and any other number as
            /// Java spells its double, which always holds one and parses back to it, so every number whose double the
            /// text's is; none where the text is no number's rendering. Digits are every number whose double is theirs too,
            /// since the service returns a whole double as its digits (6.0000000000000001 as <c>6</c>).
            /// <paramref name="digits"/> is the integers digits render: any, or those within a long, past which a reader
            /// boxes a double.
            /// </summary>
            protected static PathValues RenderedAs(string text, bool digits)
            {
                if (Renderings.MayBeNumberText(text) == false)
                    return PathValues.OfKinds(ValueSet<string>.Empty);

                if (text.Contains('.'))
                    return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? RoundingTo(d) : PathValues.OfKinds(ValueSet.Of(IntegerType, FractionType));

                if (text.IndexOfAny(['e', 'E']) >= 0)
                    return PathValues.OfKinds(ValueSet<string>.Empty);

                if (Renderings.TryExactNumber(text, out var x) == false)
                    return digits ? PathValues.OfKinds(ValueSet.Of(IntegerType, FractionType)) : PathValues.OfKinds(ValueSet<string>.Empty);

                return digits || x >= long.MinValue && x <= long.MaxValue ? RoundingTo(DoubleBound.Of(x)) : PathValues.OfKinds(ValueSet<string>.Empty);
            }

            // A reading's answers on a cell: by default, its answers on the state the cell lies in.
            public virtual Truths EqualOn(PathCell cell, string literal) => Equal(cell.Coarse, literal);

            public virtual Truths OrderOn(PathCell cell, string op, string literal) => Order(cell.Coarse, op, literal);

            public virtual Truths NullOn(PathCell cell) => Null(cell.Coarse);

            // Beside the raw columns' truths, S's union (h12), which a raw reading alone reads.
            public virtual Truths EqualOn(PathCell cell, string literal, RawTruths columns) => EqualOn(cell, literal);

            public virtual Truths OrderOn(PathCell cell, string op, string literal, RawTruths columns) => OrderOn(cell, op, literal);

            public virtual Truths NullOn(PathCell cell, RawTruths columns) => NullOn(cell);

            /// <summary>
            /// The truth values of a comparison by the operator with a parameter on a cell, beside a raise wherever Calcite
            /// may raise whatever the parameter is bound to (<c>Calcite.AParameterComparesAsItsComparand</c>): by default the
            /// reading's own answer to a parameter, beside its null test's, whose read of the value the comparison makes.
            /// </summary>
            public virtual Truths ParameterOn(PathCell cell, string op, RawTruths columns) => Parameter(cell.Coarse) | ComparedWhereNotNull(NullOn(cell, columns));

            /// <summary>
            /// The ways the reading may read a number of a cell of them, where two it reads are compared as the integers it
            /// reads (<c>Calcite.ScalarsCompareByValue</c>'s <c>exact</c>): by its value, by its double, or both. By default
            /// an integer either way and any other number by its double, every one read.
            /// </summary>
            public virtual (bool Value, bool Double) NumbersOn(PathCell cell) =>
                (cell is PathCell.Numbers { Integral: true } || cell is PathCell.Point { Value: var v } && TypeOf(v) == IntegerType, true);

            /// <summary>
            /// The ways an integer type's reading may read a number of a cell (<c>Calcite.ColumnReadsWholeNumbersAsItsType</c>,
            /// <c>Calcite.CastOfTheAccessorParsesTheRendering</c>), as it reads one against a literal: an integer by its value
            /// where one may lie within the type's range, and any number by its double where that may be whole within it;
            /// neither way over a cell holding no number it reads, each of which it raises on.
            /// </summary>
            protected static (bool Value, bool Double) WithinLimits(PathCell cell, decimal least, decimal most) => cell switch
            {
                PathCell.Point { Value: var v } => (TypeOf(v) == IntegerType && TryNumberOf(v, out var x) && x >= least && x <= most,
                    DoubleBound.Of(v) is var r && Math.Floor(r) == r && r >= (double)least && r < (double)most + 1),
                PathCell.Numbers n => (n.Integral && n.Side(most) != 1 && n.Side(least) != -1, n.WholeDoubles((double)least, Math.BitDecrement((double)most + 1)) is not null),
                _ => (false, false),
            };

            /// <summary>
            /// Whether the reading reads no number of a cell of them, every one of which it raises on, which keeps a pair
            /// a side of which it is in Calcite (<see cref="ReadsNone"/>): by default where it reads a number no way
            /// (<see cref="NumbersOn"/>).
            /// </summary>
            public virtual bool ReadsNoNumberOf(PathCell cell) => NumbersOn(cell) is (false, false);

            /// <summary>
            /// Whether an integer type's reading reads no number of a cell: as <see cref="WithinLimits"/> reads it, but where
            /// that reads a cell's numbers by their doubles alone, a value of the cell whose double is whole within the type
            /// is asked for (<see cref="PathCell.Numbers.HoldsWholeDouble"/>), so that a cell of fractions an open bound at 0
            /// holds, whose doubles reach no whole one, reads none.
            /// </summary>
            protected static bool NoneWithinLimits(PathCell cell, decimal least, decimal most) => WithinLimits(cell, least, most) switch
            {
                (false, false) => true,
                (false, true) => cell is PathCell.Numbers n && n.HoldsWholeDouble((double)least, Math.BitDecrement((double)most + 1)) == false,
                _ => false,
            };

            /// <summary>Whether a comparison holds of a value that compares with the literal as the sign says.</summary>
            static bool Ordered(string op, int sign) => op switch
            {
                PredicateAtom.Equal => sign == 0,
                Less => sign < 0,
                LessOrEqual => sign <= 0,
                Greater => sign > 0,
                _ => sign >= 0,
            };

            /// <summary>Whether a cell holds numbers alone.</summary>
            static bool Numeric(PathCell cell) => cell is PathCell.Numbers || cell is PathCell.Point { Value: var v } && IsNumber(v);

            /// <summary>What a comparison answers of values on these sides of the literal, beside what else it may; either where a side is not told.</summary>
            static Truths Placed(string op, IEnumerable<int?> sides, Truths beside) => sides.Aggregate(beside, (truths, side) => truths | (side is int sign ? Ordered(op, sign) ? T : F : T | F));

            /// <summary>A reading nothing defines (<see cref="Unread"/>): anything and a raise of every test.</summary>
            sealed class Unknown : Reading
            {

                public override Truths Equal(State state, string literal) => Truths.Any | R;

                public override Truths Order(State state, string op, string literal) => Truths.Any | R;

                public override Truths Null(State state) => Truths.Any | R;

                public override Truths Parameter(State state) => Truths.Any | R;

                public override PathValues KeptEqual(string literal) => PathValues.Anything;

                public override PathValues KeptUnequal(string literal) => PathValues.Anything;

                public override PathValues KeptOrder(string op, string literal) => PathValues.Anything;

                public override PathValues KeptNull(bool truth) => PathValues.Anything;

                public override PathValues KeptParameter() => PathValues.Anything;

            }

            /// <summary>
            /// A reading no evaluator reads but its rows (G8), as <c>Calcite.JsonQueryAnswersStructureOnly</c>'s reading of a
            /// <c>JSON_QUERY</c>: what a test answers over a class is what its rows say it answers whatever the value, and
            /// anything and a raise over a class they leave to the value or say nothing of. Of a row it keeps, only where its
            /// null test answers is said; a comparison keeps anything.
            /// </summary>
            sealed class Answered(ReadingRows rows) : Reading
            {

                /// <summary>What the test answers over the class, whatever the value, where the rows say; anything and a raise otherwise.</summary>
                Truths Answer(CosmosValueClass? kind, CosmosServiceTest test) =>
                    kind is { } k && rows.ComparedOf(k, test).Count == 0 && rows.WholeOf(k, test) is var whole && whole != Truths.None ? whole : Truths.Any | R;

                public override Truths Equal(State state, string literal) => Answer(State.ClassOf(state), CosmosServiceTest.Equal);

                public override Truths Order(State state, string op, string literal) => Answer(State.ClassOf(state), ServiceTestOf(op));

                public override Truths Null(State state) => Answer(State.ClassOf(state), CosmosServiceTest.IsNull);

                public override Truths Parameter(State state) => Answer(State.ClassOf(state), CosmosServiceTest.Equal) | ComparedWhereNotNull(Null(state));

                /// <summary>
                /// An integer its rows read as itself, as a parameter's reading reads the value bound to its type
                /// (<c>Calcite.AParameterComparesAsItsComparand</c>, 3B), by its value alone; any other number as any reading
                /// reads one.
                /// </summary>
                public override (bool Value, bool Double) NumbersOn(PathCell cell) =>
                    rows.ReadsAs(CosmosValueClass.Number, CalciteRead.Itself) && (cell is PathCell.Numbers { Integral: true } || cell is PathCell.Point { Value: var v } && TypeOf(v) == IntegerType)
                        ? (true, false)
                        : base.NumbersOn(cell);

                public override PathValues KeptEqual(string literal) => PathValues.Anything;

                public override PathValues KeptUnequal(string literal) => PathValues.Anything;

                public override PathValues KeptOrder(string op, string literal) => PathValues.Anything;

                public override PathValues KeptNull(bool truth) =>
                    CosmosValueClasses.Kinds.AsEnumerable().Where(kind => (Answer(kind, CosmosServiceTest.IsNull) & (truth ? T : F)) != 0)
                        .Aggregate(PathValues.OfKinds(ValueSet<string>.Empty), (kept, kind) => PathValues.Join(kept, PathValues.OfKinds(KindsOf([kind]))));

                public override PathValues KeptParameter() => PathValues.Anything;

            }

            /// <summary>What a body that raises over every value reads (<see cref="RaisesReader"/>): nothing, so it keeps no row either way.</summary>
            sealed class Raising : Reading
            {

                public override Truths Equal(State state, string literal) => R;

                public override Truths Order(State state, string op, string literal) => R;

                public override Truths Null(State state) => R;

                public override Truths Parameter(State state) => R;

                public override PathValues KeptEqual(string literal) => PathValues.OfKinds(ValueSet<string>.Empty);

                public override PathValues KeptUnequal(string literal) => PathValues.OfKinds(ValueSet<string>.Empty);

                public override PathValues KeptOrder(string op, string literal) => PathValues.OfKinds(ValueSet<string>.Empty);

                public override PathValues KeptNull(bool truth) => PathValues.OfKinds(ValueSet<string>.Empty);

                public override PathValues KeptParameter() => PathValues.OfKinds(ValueSet<string>.Empty);

            }

            /// <summary>
            /// <c>JSON_VALUE</c> read as text, and the cast to text over a raw value as the facts graph reads it, an
            /// <c>ANY</c>'s rendering, which renders an object and an array as well and whose null it leaves open.
            /// </summary>
            /// <remarks>
            /// A string renders as itself and a boolean as Calcite's lowercase <c>true</c> or <c>false</c>. A number
            /// renders as Java spells what the service returns, a whole number within a long as its digits however it was
            /// written, <c>30.0</c> as <c>30</c> (<c>Service.IntegralNumbersReadBackAsHeld</c>), and the theory spells both
            /// <c>integer|30</c>. The reading reads no spelling, only the number's double
            /// (<see cref="Renderings.MayRenderAs"/>): a number whose double is the text's may render as the text or not,
            /// and one whose double is not never does, which is sound and loose, <c>'30.0'</c> admitting a stored 30
            /// (<c>TODO.md</c>). That is the rendering preimage: <c>'30'</c> admits the string <c>"30"</c> and every number
            /// whose double is 30, and a declared string leaves only the first. The service holds a number not written as
            /// an int64 as its double, so <c>'0.1'</c> admits a stored <c>0.10000000000000001</c> and <c>'6'</c> a stored
            /// 6.0000000000000001, each beside every number of its rounding interval.
            /// </remarks>
            class Text : Reading
            {

                readonly bool _structures;

                /// <summary>The units a number's rendering starts with, from the first to the last (<see cref="ReadingModeKind.FirstUnits"/>); <c>null</c> where no row states them.</summary>
                readonly (char First, char Last)? _firstUnits;

                public Text(bool structures, ValueSet<ReadingMode> modes)
                {
                    _structures = structures;
                    _firstUnits = ModeOf(modes, ReadingModeKind.FirstUnits)?.Units;
                }

                ValueSet<string> Renders => _structures ? PathValues.Rendered.Add(ObjectType).Add(ArrayType).Add(NullType) : PathValues.Rendered;

                public override Truths Equal(State state, string literal)
                {
                    if (IsString(literal) == false)
                        return Truths.Any;

                    var text = StringOf(literal);
                    return state switch
                    {
                        State.Absent => U,
                        State.Null => _structures ? (text == "null" ? Truths.Any : F | U) : U,
                        State.Structure s => _structures ? (Renderings.MayRenderStructure(s.Type, text) ? T | F : F) : U,
                        State.Scalar { Value: var v } when IsString(v) => StringOf(v) == text ? T : F,
                        State.Scalar { Value: var v } when TypeOf(v) == BooleanType => Renderings.BooleanText(v) == text ? T : F,
                        State.Scalar { Value: var v } when IsNumber(v) => Renderings.MayRenderAs(v, text) ? T | F : F,
                        State.AnyString s => s.Except.Contains(Of(text)) ? F : T | F,
                        State.AnyNumber n => Renderings.MayRenderWithin(text, n.Integral, n.Lower, n.Upper) ? T | F : F,
                        _ => Truths.Any,
                    };
                }

                public override Truths Order(State state, string op, string literal)
                {
                    if (IsString(literal) == false)
                        return Truths.Any;

                    // The renderings compare as text, by Calcite's string order, which has not been measured against
                    // anything here: a row that renders is TRUE or FALSE, and nothing finer is said.
                    return state switch
                    {
                        State.Absent => U,
                        State.Null => _structures ? Truths.Any : U,
                        State.Structure => _structures ? T | F : U,
                        _ => T | F,
                    };
                }

                public override Truths Null(State state) => state switch
                {
                    State.Absent => T,
                    State.Null => _structures ? T | F : T,
                    State.Structure => _structures ? F : T,
                    _ => F,
                };

                public override Truths Parameter(State state) => state switch
                {
                    State.Absent => U,
                    State.Null or State.Structure => _structures ? Truths.Any : U,
                    _ => Truths.Any,
                };

                public override PathValues KeptEqual(string literal) => KeptEqualAmong(literal, AllTypes);

                public override PathValues KeptEqual(string literal, RawTruths columns, ValueSet<string> types) => KeptEqualAmong(literal, types);

                /// <summary>
                /// What a path of these types holds where an equality with the literal is TRUE: the scalars the text is, the
                /// structures that may render as it and the numbers that may, each case met with the types before they are
                /// joined, so a declared string keeps the text's value beside the numbers' window.
                /// </summary>
                PathValues KeptEqualAmong(string literal, ValueSet<string> types)
                {
                    var among = PathValues.OfTypes(types);
                    if (IsString(literal) == false)
                        return among;

                    var text = StringOf(literal);
                    var kinds = new List<string> { StringType };
                    var values = new List<string> { Of(text) };

                    if (text is "true" or "false")
                    {
                        kinds.Add(BooleanType);
                        values.Add(Of(text == "true"));
                    }

                    if (_structures && text == "null")
                    {
                        kinds.Add(NullType);
                        values.Add(NullValue);
                    }

                    var kept = PathValues.Meet(PathValues.Meet(PathValues.OfKinds(ValueSet.From(kinds)), PathValues.OneOf(ValueSet.From(values))), among);
                    if (_structures && text.StartsWith('['))
                        kept = Either(kept, PathValues.Meet(PathValues.OfKinds(ValueSet.Of(ArrayType)), among));
                    if (_structures && text.StartsWith('{'))
                        kept = Either(kept, PathValues.Meet(PathValues.OfKinds(ValueSet.Of(ObjectType)), among));

                    return Renderings.MayBeNumberText(text) ? Either(kept, PathValues.Meet(RenderedAs(text, digits: true), among)) : kept;
                }

                public override PathValues KeptUnequal(string literal)
                {
                    if (IsString(literal) == false)
                        return PathValues.Anything;

                    // The string the text spells always renders as it, so never makes the equality false.
                    return PathValues.Meet(PathValues.OfKinds(Renders), PathValues.Not(literal));
                }

                public override PathValues KeptOrder(string op, string literal) =>
                    IsString(literal) ? PathValues.OfKinds(Renders) : PathValues.Anything;

                public override PathValues KeptNull(bool truth) => truth
                    ? PathValues.OfKinds(_structures ? ValueSet.Of(PathValues.AbsentKind, NullType) : ValueSet.Of(PathValues.AbsentKind, NullType, ObjectType, ArrayType))
                    : PathValues.OfKinds(Renders);

                public override PathValues KeptParameter() => PathValues.OfKinds(Renders);

                /// <summary>
                /// An interval of strings holds the literal or not; a cell of numbers whose doubles all lie to one side of the
                /// text's renders none as it, a number rendering as its double (<see cref="Renderings.MayRenderAs"/>); anything
                /// else answers as its state.
                /// </summary>
                public override Truths EqualOn(PathCell cell, string literal) => cell switch
                {
                    PathCell.Strings when IsString(literal) => cell.Contains(literal) ? T | F : F,
                    PathCell.Numbers n when IsString(literal) && Renderings.MayBeNumberText(StringOf(literal))
                        && double.TryParse(StringOf(literal), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && n.DoubleSide(d) is -1 or 1 => F,
                    _ => Equal(cell.Coarse, literal),
                };

                /// <summary>
                /// Text orders by UTF-16 unit (<c>Calcite.TextOrderIsByCodeUnit</c>): a string or a boolean is placed exactly, an
                /// interval wholly to one side of the literal is placed there, and a number by the first unit of its rendering,
                /// which lies among the units the rows state whatever its spelling (<c>Calcite.JsonValueRendersScalarsAsText</c>).
                /// </summary>
                public override Truths OrderOn(PathCell cell, string op, string literal)
                {
                    if (IsString(literal) == false)
                        return Order(cell.Coarse, op, literal);

                    var text = StringOf(literal);
                    int? side = cell switch
                    {
                        PathCell.Point { Value: var v } when IsString(v) => Math.Sign(string.CompareOrdinal(StringOf(v), text)),
                        PathCell.Point { Value: var v } when TypeOf(v) == BooleanType => Math.Sign(string.CompareOrdinal(Renderings.BooleanText(v), text)),
                        PathCell.Point { Value: var v } when IsNumber(v) => FirstUnit(text),
                        PathCell.Numbers => FirstUnit(text),
                        PathCell.Strings { High: string high } when string.CompareOrdinal(StringOf(high), text) <= 0 => -1,
                        PathCell.Strings { Low: string low } when string.CompareOrdinal(StringOf(low), text) >= 0 => 1,
                        _ => null,
                    };

                    return side is int sign ? (Ordered(op, sign) ? T : F) : Order(cell.Coarse, op, literal);
                }

                /// <summary>
                /// Which side of text every rendering of a number lies: above where the text is empty or starts below the
                /// first unit a rendering may start with, below where it starts above the last, and either otherwise or where
                /// no row states them.
                /// </summary>
                int? FirstUnit(string text) => text.Length == 0 ? 1 : _firstUnits is var (first, last) ? text[0] < first ? 1 : text[0] > last ? -1 : null : null;

            }

            /// <summary>
            /// The cast to text of a raw value on a cell: its columns' union (<c>Calcite.CastOfARawValueToText</c>), or the one
            /// column its reader names, S's. The facts graph's coarse verdicts read the rendering alone (<c>TODO.md</c>); what a
            /// row it keeps holds is its column's answer, as a cell reads it.
            /// </summary>
            /// <param name="castOfRaw">The reading's spelling, which keys its columns' truths.</param>
            /// <param name="modes">The modes its rows state, which it reads as the text does.</param>
            sealed class RawText(string castOfRaw, ValueSet<ReadingMode> modes) : Text(structures: true, modes)
            {

                /// <summary>
                /// A comparison on a cell through the union, as S's answer on the cell's key says (G5): what it states whole, and
                /// where a column compares what it casts the value to, the rendering compared on the cell. The lattice's top for
                /// a cell of no one class.
                /// </summary>
                Truths AsText(PathCell cell, string op, string? literal, RawTruths columns, Func<Truths> rendered) =>
                    RawKey.On(castOfRaw, cell, op, literal) is { } key ? columns[key].On(rendered) : RawAnswer.Unanswered.Whole;

                /// <summary>
                /// Whether a number of the cell may render as the text through an <c>ANY</c>: a long as its digits, which hold no
                /// point, and any other number as Java spells its double, which always holds one and parses back to the double;
                /// and a number whose double is whole and within a long as that double's digits, as the service returns it.
                /// </summary>
                static bool MayRender(PathCell cell, string text)
                {
                    if (Renderings.MayBeNumberText(text) == false)
                        return false;

                    if (text.Contains('.'))
                        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) == false || cell switch
                        {
                            PathCell.Point { Value: var v } => DoubleBound.Of(v) == d,
                            PathCell.Numbers n => n.DoubleSide(d) is not (-1 or 1),
                            _ => true,
                        };

                    return text.IndexOfAny(['e', 'E']) < 0 && Renderings.TryExactNumber(text, out var x) && x >= long.MinValue && x <= long.MaxValue && cell switch
                    {
                        PathCell.Point { Value: var v } => TryNumberOf(v, out var y) && y == x || DoubleBound.Of(v) == DoubleBound.Of(x),
                        PathCell.Numbers n => n.Integral && n.Contains(Of(x)) || n.DoubleSide(DoubleBound.Of(x)) is not (-1 or 1),
                        _ => true,
                    };
                }

                /// <summary>
                /// A comparison on a cell as its column answers on the cell's key (G5), beside a literal of any class: beside one
                /// no row says the cast is compared with, no column answers, so anything and a raise.
                /// </summary>
                public override Truths EqualOn(PathCell cell, string literal, RawTruths columns) =>
                    AsText(cell, PredicateAtom.Equal, literal, columns, () => IsString(literal) && Numeric(cell) ? MayRender(cell, StringOf(literal)) ? T | F : F : base.EqualOn(cell, literal));

                public override Truths OrderOn(PathCell cell, string op, string literal, RawTruths columns) => AsText(cell, op, literal, columns, () => base.OrderOn(cell, op, literal));

                public override Truths NullOn(PathCell cell, RawTruths columns) => AsText(cell, NullTest, null, columns, () => T | F);

                /// <summary>
                /// What a row the cast takes a truth value on holds, class by class, as its column's answer on the class's key
                /// says (G5), as <see cref="AsText"/> reads a cell's: the class where the truths stated whole hold the truth,
                /// those of the class the rendering keeps where the column compares the rendering on the cell, and nothing where
                /// it fails or raises alone. A key no column answers holds anything, so keeps the class.
                /// </summary>
                PathValues ByColumn(CosmosServiceTest test, string? literal, Truths truth, RawTruths columns, Func<CosmosValueClass, PathValues> rendered) =>
                    ByColumn(test, literal, truth, columns, rendered, AllTypes);

                /// <summary>What a row of these types holds, as <see cref="ByColumn(CosmosServiceTest, string?, Truths, RawTruths, Func{CosmosValueClass, PathValues})"/> says, each class met with them before the classes are joined.</summary>
                PathValues ByColumn(CosmosServiceTest test, string? literal, Truths truth, RawTruths columns, Func<CosmosValueClass, PathValues> rendered, ValueSet<string> types)
                {
                    var among = PathValues.OfTypes(types);
                    var kept = PathValues.OfKinds(ValueSet<string>.Empty);
                    foreach (var kind in CosmosValueClasses.Kinds)
                    {
                        var answer = columns[RawKey.Of(castOfRaw, kind, test, literal is null ? CosmosValueClass.None : CosmosValueClasses.Of(literal))];
                        if ((answer.Whole & truth) != 0)
                            kept = Either(kept, PathValues.Meet(Holding(kind), among));
                        else if ((answer.Compared & truth) != 0)
                            kept = Either(kept, PathValues.Meet(PathValues.Meet(Holding(kind), rendered(kind)), among));
                    }

                    return kept;
                }

                /// <summary>The values of a class: its kinds, and of a boolean its one value.</summary>
                static PathValues Holding(CosmosValueClass kind) => kind switch
                {
                    CosmosValueClass.True or CosmosValueClass.False => PathValues.Meet(PathValues.OfKinds(ValueSet.Of(BooleanType)), PathValues.OneOf(ValueSet.Of(Of(kind == CosmosValueClass.True)))),
                    _ => PathValues.OfKinds(KindsOf([kind])),
                };

                /// <summary>
                /// Equal where the column's answer is, a number through an <c>ANY</c> where its rendering may be the text
                /// (<see cref="MayRender"/>): a long or a whole double as its digits, any other number as its double's spelling;
                /// and a string where it is the text, which a class's own keeps apart from the numbers' window.
                /// </summary>
                public override PathValues KeptEqual(string literal, RawTruths columns) => KeptEqual(literal, columns, AllTypes);

                public override PathValues KeptEqual(string literal, RawTruths columns, ValueSet<string> types) => IsString(literal) == false ? PathValues.Meet(KeptEqual(literal), PathValues.OfTypes(types))
                    : ByColumn(CosmosServiceTest.Equal, literal, T, columns, kind => kind switch
                    {
                        CosmosValueClass.Number => RenderedAs(StringOf(literal), digits: false),
                        CosmosValueClass.String => PathValues.OneOf(ValueSet.Of(literal)),
                        _ => KeptEqual(literal),
                    }, types);

                public override PathValues KeptUnequal(string literal, RawTruths columns) => IsString(literal) == false ? KeptUnequal(literal)
                    : ByColumn(CosmosServiceTest.Equal, literal, F, columns, _ => KeptUnequal(literal));

                public override PathValues KeptOrder(string op, string literal, RawTruths columns) => IsString(literal) == false ? KeptOrder(op, literal)
                    : ByColumn(ServiceTestOf(op), literal, T, columns, _ => KeptOrder(op, literal));

                public override PathValues KeptNull(bool truth, RawTruths columns) => ByColumn(CosmosServiceTest.IsNull, null, truth ? T : F, columns, _ => PathValues.Anything);

                /// <summary>TRUE or FALSE only where the cast is not null, as the null test's FALSE keeps.</summary>
                public override PathValues KeptParameter(RawTruths columns) => KeptNull(false, columns);

                /// <summary>
                /// Beside the reading's own answer, what its column answers beside a parameter, whichever class it is bound to:
                /// the key with no literal's class, which the readings rules fill as the join over every class.
                /// </summary>
                public override Truths ParameterOn(PathCell cell, string op, RawTruths columns) =>
                    base.ParameterOn(cell, op, columns) | AsText(cell, KeyedBy(op), null, columns, () => T | F);

            }

            /// <summary>
            /// The value the service holds, compared as a value of its own type.
            /// </summary>
            /// <remarks>
            /// Strings and booleans compare as themselves. Numbers compare as Calcite compares two <c>VARIANT</c>s of
            /// possibly different numeric types, which has not been measured: an equal number may or may not be equal,
            /// and an unequal one is not, or the comparison is unknown. A value of another type is not equal, or the
            /// comparison is unknown, for the same reason.
            /// </remarks>
            /// <param name="raw">The reading's spelling, which keys its columns' truths: <c>raw</c>, or <c>raw</c> in one column.</param>
            sealed class Raw(string raw) : Reading
            {

                public override Truths Equal(State state, string literal) => state switch
                {
                    State.Absent => U,
                    State.Null or State.Structure => F | U,
                    State.Scalar { Value: var v } when IsNumber(literal) => IsNumber(v) && Renderings.SameNumber(v, literal) ? Truths.Any : F | U,
                    State.Scalar { Value: var v } => v == literal ? T : TypeOf(v) == TypeOf(literal) ? F : F | U,
                    State.AnyString s when IsString(literal) => s.Except.Contains(literal) ? F : T | F,
                    State.AnyNumber n when IsNumber(literal) => Renderings.NumberWithin(literal, n.Integral, n.Lower, n.Upper) ? Truths.Any : F | U,
                    State.AnyString or State.AnyNumber => F | U,
                    _ => Truths.Any,
                };

                public override Truths Order(State state, string op, string literal) => state is State.Absent ? U : Truths.Any;

                public override Truths Null(State state) => state switch
                {
                    State.Absent => T,
                    State.Null => T | F,
                    _ => F,
                };

                public override Truths Parameter(State state) => state is State.Absent ? U : Truths.Any;

                /// <summary>
                /// The literal; beside a number, every number whose double is the literal's, since an <c>ANY</c> compares a
                /// number not written as a long by its double (<c>Calcite.RawNullIsSqlNull</c>).
                /// </summary>
                public override PathValues KeptEqual(string literal) =>
                    TypeOf(literal) == NullType ? PathValues.Anything
                    : IsNumber(literal) ? RoundingTo(DoubleBound.Of(literal))
                    : PathValues.Meet(PathValues.OfKinds(ValueSet.Of(TypeOf(literal))), PathValues.OneOf(ValueSet.Of(literal)));

                public override PathValues KeptUnequal(string literal) =>
                    IsNumber(literal) || TypeOf(literal) == NullType ? PathValues.AnythingThere : PathValues.Meet(PathValues.AnythingThere, PathValues.Not(literal));

                public override PathValues KeptOrder(string op, string literal) => PathValues.AnythingThere;

                public override PathValues KeptNull(bool truth) =>
                    truth ? PathValues.OfKinds(ValueSet.Of(PathValues.AbsentKind, NullType)) : PathValues.AnythingThere;

                public override PathValues KeptParameter() => PathValues.AnythingThere;

                /// <summary>
                /// A comparison on a cell through the raw columns' union, as S's answer on the cell's key says (G5): what it states
                /// whole, a null's, a raise's and an answer across types among it, and where a column compares the value as one
                /// type with the literal, the comparison on the cell, <paramref name="alike"/>. The lattice's top for a cell of no
                /// one class.
                /// </summary>
                Truths Through(PathCell cell, string op, string? literal, RawTruths columns, Func<Truths> alike) =>
                    RawKey.On(raw, cell, op, literal) is { } key ? columns[key].On(alike) : RawAnswer.Unanswered.Whole;

                /// <summary>
                /// A string is equal to the one with its units alone (<c>Calcite.RawStringEqualityIsOrdinal</c>), and a number
                /// to a number literal through its box: an <c>ANY</c>'s, a long by its value and any other number by its double,
                /// which the theory spells alike written with a point, so both; and a <c>VARIANT</c>'s only where the literal's
                /// box, which the IR does not keep, is its own. So TRUE or FALSE where any reading of the box is equal. A literal
                /// of any class is keyed alike, a null's among them, and reads its key's row or none.
                /// </summary>
                public override Truths EqualOn(PathCell cell, string literal, RawTruths columns) => Through(cell, PredicateAtom.Equal, literal, columns, () => cell switch
                {
                    _ when IsNumber(literal) => TryNumberOf(literal, out var c) && cell.SidesOf(c, byValue: true, byDouble: true) is { } sides && sides.All(s => s is int side && side != 0) ? F : T | F,
                    PathCell.Point { Value: var v } => v == literal ? T : F,
                    _ => cell.Contains(literal) ? T | F : F,
                });

                /// <summary>
                /// Ordered as the type: a string by its UTF-16 units, a boolean false first, a number through its box, where two
                /// doubles compare by <c>Double.compareTo</c>, which puts a stored -0.0 below a double 0 the IR spells as 0
                /// (<c>Calcite.RawNullIsSqlNull</c>).
                /// </summary>
                public override Truths OrderOn(PathCell cell, string op, string literal, RawTruths columns) => Through(cell, op, literal, columns, () => cell switch
                {
                    _ when IsNumber(literal) => TryNumberOf(literal, out var c) && cell.SidesOf(c, byValue: true, byDouble: true) is { } sides
                        ? Placed(op, c == 0 && sides.Contains(0) ? [.. sides, null] : sides, Truths.None) : T | F,
                    PathCell.Point { Value: var v } => Ordered(op, Math.Sign(string.CompareOrdinal(v, literal))) ? T : F,
                    PathCell.Strings { High: string high } when string.CompareOrdinal(high, literal) <= 0 => Ordered(op, -1) ? T : F,
                    PathCell.Strings { Low: string low } when string.CompareOrdinal(low, literal) >= 0 => Ordered(op, 1) ? T : F,
                    _ => T | F,
                });

                /// <summary>As the union says: true of a null alone, and a raise where a column reads no value of the kind.</summary>
                public override Truths NullOn(PathCell cell, RawTruths columns) => Through(cell, NullTest, null, columns, () => T | F);

                /// <summary>
                /// Beside the reading's own answer, what its column answers beside a parameter, whichever class it is bound to:
                /// the key with no literal's class, which the readings rules fill as the join over every class, a
                /// <c>VARIANT</c> ordering's failure to compile, an <c>ANY</c> ordering's raise across types and a
                /// <c>VARCHAR</c> column's over any other value among it.
                /// </summary>
                public override Truths ParameterOn(PathCell cell, string op, RawTruths columns) =>
                    base.ParameterOn(cell, op, columns) | Through(cell, KeyedBy(op), null, columns, () => T | F);

            }

            /// <summary>
            /// <c>JSON_VALUE … RETURNING T</c>, which asserts the stored scalar is of <c>T</c>'s class and raises on anything
            /// else: a stored <c>30</c> under <c>RETURNING INTEGER</c>, which the service returns as <c>30</c> however it was
            /// written, never <c>30.5</c>, <c>"30"</c> or <c>true</c>.
            /// </summary>
            /// <remarks>
            /// So a row it keeps holds a value of the type, and is the literal where it is equal to it. A state is read with no
            /// spelling, so a row that is not absent or null may be any truth value, the one Calcite raises on included; a cell
            /// reads a number as the service returns it (<c>Raises</c>). How it reads and compares a number and a boolean, and
            /// what <c>RETURNING</c> raises over, is what the modes its rows state of it and its type say, never the type's name.
            /// </remarks>
            sealed class Typed : Reading
            {

                readonly ValueSet<string> _kinds;

                /// <summary>How a number is read and compared (<see cref="ReadingModeKind.NumberReads"/>): by its value within the type, by its double or by its float; <c>null</c> where no row states a way.</summary>
                readonly ReadingMode? _reads;

                /// <summary>The box <c>RETURNING</c> reads a number in (<see cref="ReadingModeKind.NumberBox"/>); <c>null</c> where no row states one.</summary>
                readonly ReadingMode? _box;

                /// <summary>Whether a boolean is compared as itself (<see cref="ReadingModeKind.BooleanPoint"/>).</summary>
                readonly bool _booleanPoint;

                /// <summary>Whether <c>RETURNING</c> raises over a number the service returns as digits alone (<see cref="ReadingModeKind.RaisesOverDigits"/>).</summary>
                readonly bool _raisesOverDigits;

                /// <summary>The magnitude up to which a double holds every integer (<see cref="ReadingModeKind.ExactTo"/>); <c>null</c> where no row states it.</summary>
                readonly decimal? _exactTo;

                public Typed(ValueSet<string> kinds, ValueSet<ReadingMode> modes, (decimal Least, decimal Most)? limits)
                {
                    _kinds = kinds;
                    _reads = ModeOf(modes, ReadingModeKind.NumberReads);
                    _box = ModeOf(modes, ReadingModeKind.NumberBox);
                    _booleanPoint = modes.Contains(ReadingMode.BooleanPoint);
                    _raisesOverDigits = modes.Contains(ReadingMode.RaisesOverDigits);
                    _exactTo = ModeOf(modes, ReadingModeKind.ExactTo)?.Magnitude;
                    Limits = WithinType(_reads == ReadingMode.ByValue, limits);
                }

                /// <summary>
                /// A number equal as its cell is (<see cref="Number"/>), as the type and its column read one, beside the raise
                /// of a spelling of another class; anything else of the type as itself.
                /// </summary>
                public override Truths Equal(State state, string literal) => state switch
                {
                    State.Absent or State.Null or State.Structure => U,
                    State.Scalar { Value: var v } when IsNumber(v) && TryNumberOf(literal, out var c) && Number(PathCell.Of(state), PredicateAtom.Equal, c) is Truths truths => truths | R,
                    State.Scalar { Value: var v } when _kinds.Contains(TypeOf(v)) => (Renderings.SameValue(v, literal) ? T : F) | R,
                    _ => Answers(state, T | F),
                };

                public override Truths Order(State state, string op, string literal) => Answers(state, T | F);

                public override Truths Null(State state) => state is State.Absent or State.Null or State.Structure ? T : Answers(state, F);

                public override Truths Parameter(State state) => Answers(state, T | F | U);

                /// <summary>
                /// What a value of the type answers, beside raising where its spelling is of another class, a fraction a
                /// column reading by its value within the type reads as its whole double among it (<see cref="Whole"/>); and a value of another
                /// type only raises. Absent, null and a structure read as SQL null.
                /// </summary>
                Truths Answers(State state, Truths ofType) => state switch
                {
                    State.Absent or State.Null or State.Structure => ofType == F ? T : U,
                    State.Scalar { Value: var v } => _kinds.Contains(TypeOf(v)) || Whole(PathCell.Of(state)) != Truths.None ? ofType | R : R,
                    State.AnyString => _kinds.Contains(StringType) ? ofType | R : R,
                    State.AnyNumber n => _kinds.Contains(n.Integral ? IntegerType : FractionType) || Limits is not null ? ofType | R : R,
                    _ => Truths.Any | R,
                };

                /// <summary>
                /// Where the reading is equal to a literal (<c>Calcite.ColumnReadsWholeNumbersAsItsType</c>): read by its double,
                /// every number whose double is the literal's; by its float, every number whose float is; by its value within
                /// the type, whose column reads a fraction whose double is whole as that double, every number whose double is
                /// a whole literal within the type, and none beside any other; a boolean the literal.
                /// </summary>
                public override PathValues KeptEqual(string literal)
                {
                    if (IsNumber(literal) && Limits is var (least, most))
                        return TryNumberOf(literal, out var c) == false ? Read
                            : c == decimal.Truncate(c) && c >= least && c <= most ? PathValues.Meet(Read, RoundingTo(DoubleBound.Of(c))) : PathValues.OfKinds(ValueSet<string>.Empty);

                    if (IsNumber(literal) && _reads == ReadingMode.ByDouble)
                        return RoundingTo(DoubleBound.Of(literal));

                    if (IsNumber(literal) && _reads == ReadingMode.ByFloat)
                        return FloatRoundingTo(literal);

                    return PathValues.Meet(PathValues.OfKinds(_kinds.Intersect(ValueSet.Of(TypeOf(literal)))), PathValues.OneOf(ValueSet.Of(literal)));
                }

                /// <summary>
                /// Where the reading is unequal to a literal: every value it reads, but the literal where every spelling of it
                /// reads as what it is compared with. A column reading a number by its value within the type reads one
                /// written with a point as its double, which holds every integer up to the magnitude its rows state alone, so
                /// 9007199254740993.0 as 9007199254740992 and 6.0000000000000001 as 6, each unequal to itself; and one read by
                /// its float casts the literal to a float from its decimal or through its double, which may part at a tie.
                /// </summary>
                public override PathValues KeptUnequal(string literal) => ReadsAsItself(literal) ? PathValues.Meet(Read, PathValues.Not(literal)) : Read;

                bool ReadsAsItself(string literal)
                {
                    if (IsNumber(literal) == false)
                        return true;

                    if (Limits is not null)
                        return TryNumberOf(literal, out var c) && c == decimal.Truncate(c) && _exactTo is decimal exact && Math.Abs(c) <= exact;

                    if (_reads == ReadingMode.ByFloat)
                        return TryNumberOf(literal, out var c) && (float)DoubleBound.Of(c) == float.Parse(c.ToString(CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture);

                    return true;
                }

                public override PathValues KeptOrder(string op, string literal) => Read;

                public override PathValues KeptNull(bool truth) =>
                    truth ? PathValues.OfKinds(ValueSet.Of(PathValues.AbsentKind, NullType, ObjectType, ArrayType)) : Read;

                public override PathValues KeptParameter() => Read;

                /// <summary>
                /// What the reading reads a value of: its kinds; read by its value within the type, whose column reads a
                /// fraction whose double is whole and within the type, either number within the type's range, a double's
                /// rounding beyond it.
                /// </summary>
                PathValues Read => Limits is var (least, most)
                    ? PathValues.Meet(PathValues.Meet(PathValues.OfKinds(ValueSet.Of(IntegerType, FractionType)), Below(RoundingTo(DoubleBound.Of(most)))), Above(RoundingTo(DoubleBound.Of(least))))
                    : PathValues.OfKinds(_kinds);

                static PathValues Below(PathValues window) => window.Upper is Bound upper ? PathValues.Below(upper) : PathValues.Anything;

                static PathValues Above(PathValues window) => window.Lower is Bound lower ? PathValues.Above(lower) : PathValues.Anything;

                /// <summary>
                /// The numbers a reading by its float reads as the float the literal is cast to: the float nearest each number's double,
                /// so every number whose double lies within the float's rounding interval. The literal is cast once from its
                /// decimal or through its double, which may part at a tie, so both floats are kept.
                /// </summary>
                static PathValues FloatRoundingTo(string literal)
                {
                    var d = DoubleBound.Of(literal);
                    var floats = TryNumberOf(literal, out var c) ? new[] { (float)d, float.Parse(c.ToString(CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture) } : [(float)d];
                    var kept = PathValues.OfKinds(ValueSet<string>.Empty);
                    foreach (var f in floats)
                    {
                        if (float.IsFinite(f) == false)
                            return PathValues.OfKinds(ValueSet.Of(IntegerType, FractionType));

                        // A float's neighbours' midpoints with it are doubles exactly; a number rounds to a double within them.
                        var low = RoundingTo(((double)MathF.BitDecrement(f) + f) / 2);
                        var high = RoundingTo(((double)f + MathF.BitIncrement(f)) / 2);
                        kept = Either(kept, PathValues.Meet(PathValues.Meet(PathValues.OfKinds(ValueSet.Of(IntegerType, FractionType)), Above(low)), Below(high)));
                    }

                    return kept;
                }

                /// <summary>
                /// The union of <c>RETURNING</c> and the column the reader fills (<c>Calcite.ColumnReadsWholeNumbersAsItsType</c>):
                /// a number of the type or a cell of them compared as either reads it, beside the raise where either may raise; a
                /// boolean as itself; and over a structure the column fails the statement, where <c>RETURNING</c> answers null.
                /// </summary>
                public override Truths EqualOn(PathCell cell, string literal) => OrderOn(cell, PredicateAtom.Equal, literal);

                public override Truths OrderOn(PathCell cell, string op, string literal) => cell switch
                {
                    PathCell.Point { Value: var v } when _booleanPoint && op == PredicateAtom.Equal && TypeOf(v) == BooleanType => v == literal ? T : F,
                    _ when TryNumberOf(literal, out var c) && Number(cell, op, c) is Truths truths => truths,
                    _ => (op == PredicateAtom.Equal ? Equal(cell.Coarse, literal) : Order(cell.Coarse, op, literal)) | Unread(cell) | Whole(cell),
                };

                /// <summary>A number <see cref="Reads"/> reads is not null, and raises nowhere; anything else as its state.</summary>
                public override Truths NullOn(PathCell cell) => Reads(cell) ? F : Null(cell.Coarse) | Unread(cell) | (Whole(cell) & F);

                static Truths Unread(PathCell cell) => cell is PathCell.Structure ? R : Truths.None;

                /// <summary>What a column reading a number by its value within the type may answer of a fraction whose double is whole, which it reads.</summary>
                Truths Whole(PathCell cell) => Limits is var (least, most) && (cell is PathCell.Numbers { Integral: false }
                    || cell is PathCell.Point { Value: var v } && TypeOf(v) == FractionType && DoubleBound.Of(v) is var r && Math.Floor(r) == r && r >= (double)least && r < (double)most + 1) ? T | F : Truths.None;

                /// <summary>The type's range, where the rows read a number by its value within it; <c>null</c> otherwise.</summary>
                (decimal Least, decimal Most)? Limits { get; }

                /// <summary>Read by its value within the type, a number within its range alone, as <see cref="Number"/> does (<see cref="WithinLimits"/>).</summary>
                public override (bool Value, bool Double) NumbersOn(PathCell cell) => Limits is var (least, most) ? WithinLimits(cell, least, most) : base.NumbersOn(cell);

                /// <summary>Read by its value within the type, no number of a cell holding none within its range (<see cref="NoneWithinLimits"/>).</summary>
                public override bool ReadsNoNumberOf(PathCell cell) => Limits is var (least, most) ? NoneWithinLimits(cell, least, most) : base.ReadsNoNumberOf(cell);

                /// <summary>What a comparison answers on a number, or a cell of them; <c>null</c> for a reading this does not place.</summary>
                /// <remarks>
                /// Read by its value within the type, <c>RETURNING</c> reads an integer returned as digits within its range in
                /// its box, and raises over anything else (<see cref="Reads"/>). Its column reads that too, and any other number
                /// as its double where that is whole and within the type: a fraction that rounds to a whole double, and past 2^53
                /// one the emulator holds as its double (<c>CosmosJson.GetInteger</c>). Read by its double, doubles compare,
                /// correctly rounded, and <c>RETURNING</c> may raise over digits (<see cref="Raises"/>); by its float, the float
                /// nearest a number's double with the literal cast to one, from its decimal or through its double, which may part
                /// at a tie, so a number is placed against both, and a cell of them not at all. A <c>RETURNING</c> whose rows state
                /// no narrower raise may raise over any number.
                /// </remarks>
                Truths? Number(PathCell cell, string op, decimal c)
                {
                    if (_reads is null || cell is not (PathCell.Point or PathCell.Numbers)
                        || cell is PathCell.Point { Value: var v } && IsNumber(v) == false || _reads == ReadingMode.ByFloat && cell is PathCell.Numbers)
                        return null;

                    var (least, most) = Limits ?? (0m, 0m);

                    var d = DoubleBound.Of(c);
                    var sides = new List<int?>();
                    if (_reads == ReadingMode.ByDouble)
                        sides.Add(cell is PathCell.Numbers n0 ? n0.DoubleSide(d) : Math.Sign(DoubleBound.Of(((PathCell.Point)cell).Value).CompareTo(d)));
                    else if (_reads == ReadingMode.ByFloat)
                    {
                        var r = (float)DoubleBound.Of(((PathCell.Point)cell).Value);
                        foreach (var f in new[] { (float)d, float.Parse(c.ToString(CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture) })
                            sides.Add(Math.Sign(r.CompareTo(f)));
                    }
                    else if (cell is PathCell.Numbers n)
                    {
                        // Written so and within the type, read exactly; straddling a limit, not placed.
                        if (n.Integral && n.Side(least - 1) == 1 && n.Side(most + 1) == -1)
                            sides.Add(n.Side(c));
                        else if (n.Integral && n.Side(most) != 1 && n.Side(least) != -1)
                            sides.Add(null);

                        if (n.DoubleSide(DoubleBound.Of(least)) != -1 && n.DoubleSide(DoubleBound.Of(most + 1)) is not (0 or 1))
                            sides.Add(n.RoundedSide(c));
                    }
                    else
                    {
                        var value = ((PathCell.Point)cell).Value;
                        if (TryNumberOf(value, out var x) && x == decimal.Truncate(x) && x >= least && x <= most)
                            sides.Add(x.CompareTo(c));

                        var r = DoubleBound.Of(value);
                        if (Math.Floor(r) == r && r >= (double)least && r < (double)most + 1)
                            sides.Add(DoubleBound.Compare(r, c));
                    }

                    return Placed(op, sides, Raises(cell));
                }

                /// <summary>
                /// Where a number of the cell raises, read as the service returns it, whatever was written
                /// (<c>Service.IntegralNumbersReadBackAsHeld</c>): where the rows say <c>RETURNING</c> raises over digits, over
                /// those, which an integer comes back as and a fraction whose double is whole may
                /// (<see cref="Renderings.MayServeAsDigits"/>); where they name its box, but where it reads every number as its
                /// column does (<see cref="Reads"/>); and anywhere where they say neither, as no row states a narrower raise.
                /// </summary>
                Truths Raises(PathCell cell) => _raisesOverDigits
                    ? cell switch
                    {
                        PathCell.Point { Value: var v } => Renderings.MayServeAsDigits(v) ? R : Truths.None,
                        PathCell.Numbers n => n.Integral || n.MayRoundToWhole(-Math.BitDecrement(Renderings.DigitsBelow), Math.BitDecrement(Renderings.DigitsBelow)) ? R : Truths.None,
                        _ => R,
                    }
                    : Reads(cell) ? Truths.None : R;

                /// <summary>
                /// Whether <c>RETURNING</c> reads every number of the cell in the box its rows name: an integer both targets
                /// return as digits (<see cref="Renderings.ServedAsDigits"/>), which Jackson boxes as an int within an int's range
                /// and as a long beyond it, and each box reads its own alone, within its type, where its column reads it too.
                /// </summary>
                bool Reads(PathCell cell)
                {
                    var (least, most) = ((decimal)int.MinValue, (decimal)int.MaxValue);
                    return cell switch
                    {
                        PathCell.Point { Value: var v } => _box is not null && Renderings.ServedAsDigits(v) && TryNumberOf(v, out var x)
                            && (_box == ReadingMode.IntBox ? x >= least && x <= most : x < least || x > most),
                        PathCell.Numbers { Integral: true } n when _box == ReadingMode.IntBox => n.Side(least - 1) == 1 && n.Side(most + 1) == -1,
                        PathCell.Numbers { Integral: true } n when _box == ReadingMode.LongBox => (n.Side(most) == 1 || n.Side(least) == -1)
                            && n.Side((decimal)long.MinValue - 1) == 1 && n.DoubleSide(Renderings.LongCeiling) == -1,
                        _ => false,
                    };
                }

            }

            /// <summary>
            /// A cast of the text accessor to <c>BOOLEAN</c>, which parses the rendering (<c>Calcite.CastToBooleanParses</c>),
            /// as the readings rules say of it (G7), class by class: what a test answers over a class whatever the value
            /// (<see cref="ReadingRows.WholeOf"/>), its own read's and, for the null test, its operand's, beside what the value
            /// decides where the class is read as itself or parsed (<see cref="ReadingRows.ComparedOf"/>); anything and a raise
            /// over a class nothing says. What a value read as itself or parsed answers is the one evaluation: a boolean
            /// compared, a string parsed by Java's trim and an ASCII-case compare with <c>true</c> and <c>false</c>, decided only
            /// over the character classes its witnesses held.
            /// </summary>
            /// <remarks>
            /// A string is decided only within the classes measured: trimmed of every character up to U+0020, as Java's
            /// <c>String.trim</c> trims, and read in any ASCII case (<c>IrEvalCalciteTests.TheCastOfTheTextToBooleanAgreesWithCalcite</c>);
            /// any other string may read as either boolean or raise, no case folding beyond ASCII having been measured but
            /// <c>"falſe"</c>'s, which raises. A declaration that the path holds a boolean is what leaves the cast the stored value.
            /// </remarks>
            /// <param name="rows">The readings rules' rows of the reading.</param>
            sealed class BooleanCast(ReadingRows rows) : Reading
            {

                /// <summary>The classes the parse of a string was measured over, each with its refinements (<see cref="JsonValues.Closed"/>).</summary>
                readonly ValueSet<string> _measured = ClassSet(Closed(ClassMask(rows.BandsOf(CosmosValueClass.String))));

                /// <summary>The boolean a stored string parses as; <c>null</c> where it spells none, or is not decided here.</summary>
                bool? Parsed(string text)
                {
                    if (Decided(text) == false)
                        return null;

                    var trimmed = text.Trim(Renderings.JavaTrims);
                    return string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase) ? true : string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase) ? false : null;
                }

                /// <summary>Whether a stored string is decided to raise: within the classes measured, and spelling no boolean however trimmed and cased.</summary>
                bool Raises(string text) => Decided(text) && Parsed(text) is null;

                /// <summary>Whether a string's parse was measured over every class its characters are in.</summary>
                bool Decided(string text) => BandsOfText(text).AsEnumerable().All(_measured.Contains);

                /// <summary>
                /// What a test answers on a state, as the rows say of its class: what it answers whatever the value, beside what
                /// the value decides by each read the cell decides (<paramref name="boolean"/> of a boolean read, the parse of
                /// a string); anything and a raise of a class nothing says.
                /// </summary>
                Truths Answer(State state, CosmosServiceTest test, Func<bool, Truths> boolean)
                {
                    if (State.ClassOf(state) is not { } kind)
                        return Truths.Any | R;

                    var (whole, compared) = (rows.WholeOf(kind, test), rows.ComparedOf(kind, test));
                    if (whole == Truths.None && compared.Count == 0)
                        return Truths.Any | R;

                    foreach (var answer in compared.AsEnumerable())
                        whole |= answer switch
                        {
                            CalciteRead.Itself when state is State.Scalar { Value: var v } && TypeOf(v) == BooleanType => boolean(v == Of(true)),
                            CalciteRead.Parses when state is State.Scalar { Value: var v } && IsString(v) =>
                                Parsed(StringOf(v)) is bool b ? boolean(b) : Raises(StringOf(v)) ? R : boolean(true) | boolean(false) | R,
                            CalciteRead.Parses when state is State.AnyString => boolean(true) | boolean(false) | R,
                            _ => Truths.Any | R,
                        };

                    return whole;
                }

                public override Truths Equal(State state, string literal) =>
                    TypeOf(literal) == BooleanType ? Answer(state, CosmosServiceTest.Equal, b => b == (literal == Of(true)) ? T : F) : Truths.Any | R;

                // Calcite orders FALSE before TRUE; nothing finer is said of an ordering than that a boolean read gives one.
                public override Truths Order(State state, string op, string literal) =>
                    TypeOf(literal) == BooleanType ? Answer(state, ServiceTestOf(op), _ => T | F) : Truths.Any | R;

                public override Truths Null(State state) => Answer(state, CosmosServiceTest.IsNull, _ => Truths.Any | R);

                // A parameter may itself be null: an equality with it, whatever a boolean read is; and as a cell reads it,
                // anything where the null test, its operand's, finds a value.
                public override Truths Parameter(State state) => Answer(state, CosmosServiceTest.Equal, _ => T | F | U) | ComparedWhereNotNull(Null(state));

                /// <summary>The kinds of the classes over which a test may answer as given, the value read deciding where the cell decides.</summary>
                PathValues KeptWhere(CosmosServiceTest test, Truths truth, Func<CosmosValueClass, string, PathValues> decided) =>
                    CosmosValueClasses.Kinds.AsEnumerable().Aggregate(PathValues.OfKinds(ValueSet<string>.Empty), (kept, kind) =>
                    {
                        var of = PathValues.OfKinds(KindsOf([kind]));
                        if (rows.WholeOf(kind, test) == Truths.None && rows.ComparedOf(kind, test).Count == 0 || (rows.WholeOf(kind, test) & truth) != 0)
                            return PathValues.Join(kept, of);

                        return rows.ComparedOf(kind, test).AsEnumerable().Aggregate(kept, (k, answer) => PathValues.Join(k, PathValues.Meet(of, decided(kind, answer))));
                    });

                public override PathValues KeptEqual(string literal) => TypeOf(literal) == BooleanType
                    ? KeptWhere(CosmosServiceTest.Equal, T, (_, answer) => answer == CalciteRead.Itself ? PathValues.OneOf(ValueSet.Of(literal)) : PathValues.Anything)
                    : PathValues.Anything;

                public override PathValues KeptUnequal(string literal) => TypeOf(literal) == BooleanType
                    ? KeptWhere(CosmosServiceTest.Equal, F, (_, answer) => answer == CalciteRead.Itself ? PathValues.Not(literal) : PathValues.Anything)
                    : PathValues.Anything;

                public override PathValues KeptOrder(string op, string literal) =>
                    TypeOf(literal) == BooleanType ? KeptWhere(ServiceTestOf(op), T, (_, _) => PathValues.Anything) : PathValues.Anything;

                public override PathValues KeptNull(bool truth) => KeptWhere(CosmosServiceTest.IsNull, truth ? T : F, (_, _) => PathValues.Anything);

                // TRUE or FALSE only where the value read is not null.
                public override PathValues KeptParameter() => KeptNull(false);

            }

            /// <summary>
            /// A cast of the text accessor to <c>INTEGER</c>, <c>BIGINT</c> or <c>DOUBLE</c>, the casts a row measured
            /// (<c>measuredcast</c>), which parse a stored number's rendering and a stored string alike; and
            /// <c>RETURNING DECIMAL</c>, which is a parse of the rendering too. How it parses is what the modes its rows
            /// state of it and its target say, never the target's name.
            /// </summary>
            /// <remarks>
            /// <para>
            /// <b>No cast of a raw value is one</b> (h15b): no row measured one, and what it does to a number is no window's,
            /// over an <c>ANY</c> column a long beyond an int wrapping and over a <c>VARIANT</c> a raise.
            /// </para>
            /// <para>
            /// <b>It is a parse of the rendering</b>, which is a measurement
            /// (<c>CalciteJsonValueMeasurementTests.ACastOfTheAccessorToANumberParsesTheRendering</c>): Java's integer parse
            /// for <c>INTEGER</c> and <c>BIGINT</c>, which raises on the rendering <c>30.0</c>, <c>2.5</c>, <c>1.0E30</c> and
            /// anything beyond the type, where a cast of the number would have truncated or saturated. The service returns a
            /// whole number within a long as its digits however it was written, <c>30.0</c> as <c>30</c>
            /// (<c>Service.IntegralNumbersReadBackAsHeld</c>), and the cells read that spelling (<see cref="ParsesWhole"/>,
            /// <see cref="Whole"/>); the coarse answers, which the verdicts read, read none and put the parse's raise beside
            /// every number (<see cref="_parse"/>), so nothing is decided of one there (<c>TODO.md</c>). A double's parse
            /// reads every rendering of a number, and raises on none.
            /// </para>
            /// <para>
            /// <b>What it does to anything else is not</b>, and a string, a boolean, and over a raw value a null or a
            /// structure, may convert to anything or raise. A row that keeps a comparison holds a number within the
            /// window <see cref="Window"/> gives, or something that is not a number at all: the window binds numbers
            /// only, as a bound does. It is loose by a whole unit on purpose: converting a number to a number moves it by
            /// less than one whichever way the conversion rounds, and which way, and the sign, need not be decided to make
            /// it sound.
            /// </para>
            /// </remarks>
            sealed class NumberCast : Reading
            {

                static readonly ValueSet<string> Converts = ValueSet.Of(StringType, IntegerType, FractionType, BooleanType);

                /// <summary>
                /// The type's range, where the rendering is parsed as an integer within it (<see cref="ReadingModeKind.Saturates"/>),
                /// raising past it; <c>null</c> where no row says so.
                /// </summary>
                readonly (decimal Min, decimal Max)? _saturates;

                /// <summary>The type's range, where a number is read by its value within it (<see cref="ReadingModeKind.NumberReads"/>); <c>null</c> otherwise.</summary>
                readonly (decimal Least, decimal Most)? _byValue;

                /// <summary>Whether a number is read by its double (<see cref="ReadingModeKind.NumberReads"/>): a double's parse, compared as one.</summary>
                readonly bool _byDouble;

                /// <summary>
                /// Whether the conversion is the parse of a decimal (<see cref="ReadingModeKind.ParsesDecimal"/>):
                /// <c>RETURNING DECIMAL</c>, which compares the number the rendering spells exactly, and types the value
                /// <c>DECIMAL(19, 0)</c>, so that Calcite casts a literal compared with it to that scale.
                /// </summary>
                readonly bool _parsesDecimal;

                /// <summary>Whether a <c>DECIMAL</c> column's answer is read beside the parse's (<see cref="ReadingModeKind.DecimalColumn"/>).</summary>
                readonly bool _decimalColumn;

                /// <summary>Whether text shaped as a timestamp is read as one rather than parsed (<see cref="ReadingModeKind.ReadsTimestamp"/>).</summary>
                readonly bool _readsTimestamp;

                /// <summary>
                /// Where the conversion may move a stored number by a whole unit, beyond which no window holds, and from which a
                /// stored integer is read as the emulator may return one written with a point, as its double: where a double's
                /// unit is whole (<see cref="ReadingModeKind.RoundsFrom"/>), which the rows of every number cast state.
                /// </summary>
                readonly decimal _roundsFrom;

                /// <summary>The magnitude up to which a double holds every integer (<see cref="ReadingModeKind.ExactTo"/>); <c>null</c> where no row states it.</summary>
                readonly decimal? _exactTo;

                /// <summary>
                /// What a stored number may do beside converting: raise, where the rendering is parsed as an integer.
                /// </summary>
                readonly Truths _parse;

                public override Truths EqualOn(PathCell cell, string literal) => On(cell, PredicateAtom.Equal, literal);

                public override Truths OrderOn(PathCell cell, string op, string literal) => On(cell, op, literal);

                /// <summary>
                /// A number a parse within the type reads is not null, and raises nowhere (<see cref="ParsesWhole"/>); anything
                /// else as its state, a structure raising where the <c>DECIMAL</c> column is read beside it.
                /// </summary>
                public override Truths NullOn(PathCell cell) => ParsesWhole(cell) ? F : Null(cell.Coarse) | (_decimalColumn && cell is PathCell.Structure ? R : Truths.None);

                /// <summary>
                /// Whether a parse within the type reads every number of the cell's rendering: an integer within the type both
                /// targets return as digits (<see cref="Renderings.ServedAsDigits"/>), its rendering, however it was written.
                /// </summary>
                bool ParsesWhole(PathCell cell) => _saturates is var (least, most) && cell switch
                {
                    PathCell.Point { Value: var v } => Renderings.ServedAsDigits(v) && TryNumberOf(v, out var x) && x >= least && x <= most,
                    PathCell.Numbers { Integral: true } n => n.Side(least - 1) == 1 && n.Side(most + 1) == -1 && n.DoubleSide(Renderings.LongCeiling) == -1,
                    _ => false,
                };

                /// <summary>Read by its value within the type, a number within its range alone, as <see cref="Converted"/> does (<see cref="WithinLimits"/>).</summary>
                public override (bool Value, bool Double) NumbersOn(PathCell cell) => _byValue is var (least, most) ? WithinLimits(cell, least, most) : base.NumbersOn(cell);

                /// <summary>Read by its value within the type, no number of a cell holding none within its range (<see cref="NoneWithinLimits"/>).</summary>
                public override bool ReadsNoNumberOf(PathCell cell) => _byValue is var (least, most) ? NoneWithinLimits(cell, least, most) : base.ReadsNoNumberOf(cell);

                /// <summary>
                /// The conversion's answer, and where the rows read the <c>DECIMAL</c> column beside it, the column's: the loader
                /// writes <c>typed:DECIMAL</c> for both, so a cell reads their union (decision D12).
                /// </summary>
                Truths On(PathCell cell, string op, string literal) => Converted(cell, op, literal) | (_decimalColumn ? Column(cell, op, literal) : Truths.None);

                /// <summary>
                /// What a <c>DECIMAL</c> column answers (<c>Calcite.ColumnReadsWholeNumbersAsItsType</c>): a number's text
                /// compared exactly, where the clause reads a fraction through its double's rendering, the text as written
                /// and as each target returns it (<see cref="Renderings.AsServed"/>, <see cref="Renderings.PointedSide"/>, from
                /// where the rows say a double's unit is whole); null as null; and a raise over anything else, which the reader
                /// refuses.
                /// </summary>
                Truths Column(PathCell cell, string op, string literal) => cell switch
                {
                    PathCell.Absent or PathCell.Null => U,
                    PathCell.Point { Value: var v } when IsNumber(v) => TryNumberOf(literal, out var c)
                        ? Placed(op, [TryNumberOf(v, out var x) ? x.CompareTo(c) : DoubleBound.Compare(ApproximateOf(v)!.Value, c), Renderings.AsServed(v)?.CompareTo(c), .. Renderings.PointedSide(v, c, _roundsFrom)], Truths.None) : T | F,
                    PathCell.Numbers n => TryNumberOf(literal, out var c)
                        ? Placed(op, [n.Side(c), Renderings.IsShortestDouble(c) ? n.DoubleSide(DoubleBound.Of(c)) : null], Truths.None) : T | F,
                    _ => R,
                };

                /// <summary>
                /// A cell's answer where the conversion places it one way: a string or a boolean over text by the reading's own
                /// parse; a number by its double where the rows read one so, by its rendering under a decimal's parse, and as
                /// written under a parse within the type; elsewhere the state's.
                /// </summary>
                Truths Converted(PathCell cell, string op, string literal)
                {
                    // A double compares doubles, the literal's whether a decimal holds it or not.
                    if (_byDouble && IsNumber(literal) && Doubled(cell, op, DoubleBound.Of(literal)) is Truths doubled)
                        return doubled;

                    if (TryNumberOf(literal, out var c) == false || _parsesDecimal && c != decimal.Truncate(c))
                        return Compare(cell.Coarse, op, literal);

                    Truths By(int? side, Truths beside) => Placed(op, [side], beside);
                    var (least, most) = _saturates ?? (0m, 0m);
                    switch (cell)
                    {
                        // A boolean renders as text that spells no number, and where the rows say so text shaped as a timestamp
                        // is read as one, as BIGINT's parse reads it.
                        case PathCell.Point { Value: var v } when IsString(v) || TypeOf(v) == BooleanType:
                        {
                            var text = IsString(v) ? StringOf(v) : Renderings.BooleanText(v);
                            if (_readsTimestamp && Renderings.ReadsAsTimestamp(text))
                                return T | F | R;

                            return _parsesDecimal ? (Renderings.DecimalSide(text, c) is int side ? By(side, 0) : R)
                                : Renderings.ParseInteger(text, least, most) is decimal w ? By(w.CompareTo(c), 0) : R;
                        }

                        // A number written as an integer renders as its digits, and any other as its double does
                        // (Calcite.JsonValueRendersScalarsAsText), which parses as the literal where both are a whole double.
                        case PathCell.Point { Value: var v } when _parsesDecimal && IsNumber(v):
                            return Rendered(op, c, Math.Sign(DoubleBound.Of(v).CompareTo(DoubleBound.Of(c))), TypeOf(v) == IntegerType && TryNumberOf(v, out var digits) ? [digits.CompareTo(c)] : []);
                        case PathCell.Numbers n when _parsesDecimal:
                            return Rendered(op, c, n.DoubleSide(DoubleBound.Of(c)), n.Integral ? [n.Side(c)] : []);

                        // Java's integer parse of a rendering reads digits, which both targets return an integer as however it
                        // was written, and raises on any other text; and a number whose double is whole as that double, which
                        // the emulator returns as its digits, and Azure was not measured returning, so it may raise.
                        case PathCell.Point { Value: var v } when _saturates is not null && IsNumber(v):
                        {
                            var r = DoubleBound.Of(v);
                            return Placed(op, [
                                .. TryNumberOf(v, out var x) && x == decimal.Truncate(x) && x >= least && x <= most ? [x.CompareTo(c)] : Array.Empty<int?>(),
                                .. Math.Floor(r) == r && r >= (double)least && r < (double)most + 1 ? [DoubleBound.Compare(r, c)] : Array.Empty<int?>()], ParsesWhole(cell) ? Truths.None : R);
                        }
                        // A fraction raises, though one whose double is whole within the type reads as that double, as the
                        // emulator returns it, and so does an integer past the type whose double rounds back onto its limit,
                        // -2^63 under BIGINT: beside the raise, the doubles placed where one may be whole within the type.
                        case PathCell.Numbers { Integral: false } n:
                            return Whole(n, op, c);
                        case PathCell.Numbers n:
                            return n.Side(most) == 1 || n.Side(least) == -1 ? Whole(n, op, c)
                                : n.Side(least - 1) == 1 && n.Side(most + 1) == -1 ? Placed(op, [n.Side(c), .. n.PointedSide(c, _roundsFrom)], ParsesWhole(cell) ? Truths.None : R)
                                : Compare(cell.Coarse, op, literal);

                        default:
                            return Compare(cell.Coarse, op, literal);
                    }
                }

                /// <summary>
                /// A parse within the type over a cell whose numbers it reads only where the double is whole within the type:
                /// the raise, beside each side of the literal the whole doubles there may lie on, compared exactly, as a point's
                /// whole double is.
                /// </summary>
                Truths Whole(PathCell.Numbers n, string op, decimal c)
                {
                    if (_saturates is not var (least, most) || n.WholeDoubles((double)least, Math.Min((double)most, Math.BitDecrement(Renderings.LongCeiling))) is not { } whole)
                        return R;

                    var (low, high) = ((decimal)(long)whole.Low, (decimal)(long)whole.High);
                    return Placed(op, [.. low < c ? [-1] : Array.Empty<int?>(), .. low <= c && c <= high && c == decimal.Truncate(c) ? [0] : Array.Empty<int?>(), .. high > c ? [1] : Array.Empty<int?>()], R);
                }

                /// <summary>
                /// The cast to a double's answer on a cell, against the literal's double: a string or a boolean by its rendering's
                /// parse, a NaN comparing as nothing Java says alike, and a raise where it parses as no double; a number by its
                /// double. <c>null</c> for a cell it does not place.
                /// </summary>
                static Truths? Doubled(PathCell cell, string op, double literal)
                {
                    Truths By(int? side) => Placed(op, [side], Truths.None);
                    return cell switch
                    {
                        PathCell.Point { Value: var v } when IsString(v) || TypeOf(v) == BooleanType =>
                            Renderings.ParseDouble(IsString(v) ? StringOf(v) : Renderings.BooleanText(v)) is double d ? double.IsNaN(d) ? T | F : By(d.CompareTo(literal)) : R,
                        PathCell.Point { Value: var v } when IsNumber(v) => By(Math.Sign(DoubleBound.Of(v).CompareTo(literal))),
                        PathCell.Numbers n => By(n.DoubleSide(literal)),
                        _ => null,
                    };
                }

                /// <summary>
                /// What a decimal's parse answers of numbers read as their double's rendering on the double's side of the
                /// literal's, and as their digits on the sides given; where either is not one way, TRUE or FALSE. Equal doubles
                /// settle the digits only below the magnitude the rows say a double holds every integer up to, past which one
                /// double is two integers'.
                /// </summary>
                Truths Rendered(string op, decimal c, int? doubled, int?[] digits) =>
                    Placed(op, [doubled == 0 ? (_exactTo is decimal exact && Math.Abs(c) < exact ? 0 : null) : doubled, .. digits], Truths.None);

                public NumberCast(ValueSet<ReadingMode> modes, (decimal Least, decimal Most)? limits)
                {
                    var reads = ModeOf(modes, ReadingModeKind.NumberReads);
                    _saturates = WithinType(modes.Contains(ReadingMode.Saturates), limits);
                    _byValue = WithinType(reads == ReadingMode.ByValue, limits);
                    _byDouble = reads == ReadingMode.ByDouble;
                    _parsesDecimal = modes.Contains(ReadingMode.ParsesDecimal);
                    _decimalColumn = modes.Contains(ReadingMode.DecimalColumn);
                    _readsTimestamp = modes.Contains(ReadingMode.ReadsTimestamp);
                    _roundsFrom = ModeOf(modes, ReadingModeKind.RoundsFrom)!.Magnitude!.Value;
                    _exactTo = ModeOf(modes, ReadingModeKind.ExactTo)?.Magnitude;
                    _parse = _saturates is not null ? R : Truths.None;
                }

                public override Truths Equal(State state, string literal) => Compare(state, PredicateAtom.Equal, literal);

                public override Truths Order(State state, string op, string literal) => Compare(state, op, literal);

                Truths Compare(State state, string op, string literal)
                {
                    if (IsNumber(literal) == false)
                        return Truths.Any;

                    // The parse of a decimal casts a literal compared with it to its scale of zero: `= 2.5` is FALSE of a
                    // stored 2.5. What a literal with a fraction is compared as is not decided here; the window around it
                    // holds either way.
                    var rescaled = _parsesDecimal && (TryNumberOf(literal, out var exact) == false || exact != decimal.Truncate(exact));

                    return state switch
                    {
                        State.Absent => U,
                        State.Null or State.Structure => U,
                        State.Scalar { Value: var v } when IsNumber(v) && rescaled => T | F,
                        State.Scalar { Value: var v } when IsNumber(v) => (Holds(op, v, literal) is bool holds ? (holds ? T : F) : T | F) | _parse,
                        State.AnyNumber when rescaled => T | F,
                        State.AnyNumber n => Range(op, n, literal) | _parse,
                        State.Scalar or State.AnyString => T | F | R,
                        _ => Truths.Any | R,
                    };
                }

                public override Truths Null(State state) => state switch
                {
                    State.Absent => T,
                    State.Null or State.Structure => T,
                    State.Scalar { Value: var v } when IsNumber(v) => F | _parse,
                    State.AnyNumber => F | _parse,
                    State.Scalar or State.AnyString => F | R,
                    _ => Truths.Any | R,
                };

                public override Truths Parameter(State state) => state switch
                {
                    State.Absent => U,
                    State.Null or State.Structure => U,
                    State.Scalar { Value: var v } when IsNumber(v) => T | F | U | _parse,
                    State.AnyNumber => T | F | U | _parse,
                    _ => Truths.Any | R,
                };

                public override PathValues KeptEqual(string literal) => KeptOrder(PredicateAtom.Equal, literal);

                public override PathValues KeptUnequal(string literal) => IsNumber(literal) ? PathValues.OfKinds(Converts) : PathValues.Anything;

                public override PathValues KeptOrder(string op, string literal)
                {
                    if (IsNumber(literal) == false)
                        return PathValues.Anything;

                    var kept = PathValues.OfKinds(Converts);
                    if (TryNumberOf(literal, out var bound) == false)
                        return kept;

                    var (above, below) = Window(op, bound);
                    if (above is decimal lower)
                        kept = PathValues.Meet(kept, PathValues.Above(Bound.Above(lower)));
                    if (below is decimal upper)
                        kept = PathValues.Meet(kept, PathValues.Below(Bound.Below(upper)));

                    return kept;
                }

                public override PathValues KeptNull(bool truth) =>
                    truth ? PathValues.OfKinds(ValueSet.Of(PathValues.AbsentKind, NullType, ObjectType, ArrayType)) : PathValues.OfKinds(Converts);

                public override PathValues KeptParameter() => PathValues.OfKinds(Converts);

                /// <summary>
                /// The window a TRUE comparison puts a stored number in: above one less than the bound, and below one more.
                /// A side holds only where the cast's saturation limit fails the comparison, every stored number beyond a
                /// limit converting to it; and neither holds around a bound from where the rows say a double's unit in the last
                /// place is whole, where a double's parse rounds the stored value and the literal by up to half of it each,
                /// and under every parse the emulator returns an integer written with a point as its double's digits
                /// (<see cref="Renderings.PointedSide"/>).
                /// </summary>
                (decimal? Above, decimal? Below) Window(string op, decimal bound)
                {
                    decimal? above = null;
                    decimal? below = null;

                    if (Math.Abs(bound) >= _roundsFrom)
                        return (null, null);

                    if (op is PredicateAtom.Equal or Greater or GreaterOrEqual && bound > decimal.MinValue + 1)
                        if (_saturates is not { } s || Satisfies(op, s.Min, bound) == false)
                            above = bound - 1;

                    if (op is PredicateAtom.Equal or Less or LessOrEqual && bound < decimal.MaxValue - 1)
                        if (_saturates is not { } s || Satisfies(op, s.Max, bound) == false)
                            below = bound + 1;

                    return (above, below);
                }

                /// <summary>Whether a stored number, converted, satisfies the comparison; <c>null</c> where it cannot be told.</summary>
                /// <remarks>
                /// A cast to <c>DOUBLE</c> compares two doubles, the stored number's and the literal's, which past 2^53 may be
                /// one double for two numbers. <c>RETURNING DECIMAL</c> and its column compare the number as written, and the
                /// clause a number not written as an int64 as its double's rendering, which the service returns too, so against
                /// a whole literal both are told only where they agree (<see cref="Rendered"/>); one past a decimal is not told.
                /// </remarks>
                bool? Holds(string op, string value, string literal)
                {
                    if (TryNumberOf(value, out var exact))
                    {
                        if (_saturates is { } s)
                        {
                            if (TryNumberOf(literal, out var bound) == false)
                                return null;

                            // As written, and as the service returns one not written as an int64: its double, whose digits
                            // the parse reads where that is whole within the type.
                            var converted = Satisfies(op, Math.Clamp(decimal.Truncate(exact), s.Min, s.Max), bound);
                            var r = DoubleBound.Of(exact);
                            return Math.Floor(r) == r && r >= (double)s.Min && r < (double)s.Max + 1 && Satisfies(op, (decimal)r, bound) != converted ? null : converted;
                        }

                        if (_parsesDecimal)
                        {
                            if (TryNumberOf(literal, out var parsed) == false)
                                return null;

                            // As written and as each target returns it: Azure an int64 as itself and any other number as its
                            // double, the emulator an integer written with a point as its double too.
                            var written = Satisfies(op, exact, parsed);
                            return Renderings.AsServed(value) is decimal served && Satisfies(op, served, parsed) == written
                                && Renderings.PointedSide(value, parsed, _roundsFrom).All(side => side is int sign && Satisfies(op, sign, 0m) == written) ? written : null;
                        }

                        return Satisfies(op, DoubleBound.Of(exact), DoubleBound.Of(literal));
                    }

                    if (_parsesDecimal)
                        return null;

                    if (ApproximateOf(value) is double approximate)
                    {
                        if (_saturates is { } s)
                        {
                            var converted = approximate >= (double)s.Max ? s.Max : approximate <= (double)s.Min ? s.Min : Math.Abs(approximate) < 1 ? 0m : (decimal?)null;
                            return converted is decimal c && TryNumberOf(literal, out var bound) ? Satisfies(op, c, bound) : (bool?)null;
                        }

                        return Satisfies(op, approximate, Renderings.DoubleOf(literal));
                    }

                    return null;
                }

                /// <summary>
                /// The truth values over a range of numbers: what the converted range can be compared with the literal.
                /// </summary>
                /// <remarks>
                /// A conversion that truncates is monotone, so a range converts to the range between its converted ends,
                /// read as closed. A conversion to a double is monotone too, and rounds: the range converts to the doubles
                /// of its ends, compared with the literal's double, every one read as closed, because past 2^53 two numbers
                /// a unit apart may be one double. Both read more than the conversion yields, which is the safe side: a
                /// verdict is never reached that a narrower reading would refuse.
                /// </remarks>
                Truths Range(string op, State.AnyNumber numbers, string literal)
                {
                    if (TryNumberOf(literal, out var c) == false)
                        return Truths.Any;

                    if (_byDouble)
                        return Doubles(op, numbers.Lower is Bound lo ? DoubleBound.Of(lo.Value) : null, numbers.Upper is Bound hi ? DoubleBound.Of(hi.Value) : null, DoubleBound.Of(c));

                    // The range as written, or as the service returns a number not written as an int64: its double's digits.
                    var lower = numbers.Lower is Bound l ? Renderings.ServedFloor(l.Value) : null;
                    var upper = numbers.Upper is Bound h ? Renderings.ServedCeiling(h.Value) : null;
                    decimal? low, high;
                    if (_saturates is { } s)
                    {
                        low = lower is decimal a ? Math.Clamp(decimal.Truncate(a), s.Min, s.Max) : s.Min;
                        high = upper is decimal b ? Math.Clamp(decimal.Truncate(b), s.Min, s.Max) : s.Max;
                    }
                    else
                    {
                        low = lower;
                        high = upper;
                    }

                    return Between(op, low, high, c, _saturates is null || c == decimal.Truncate(c));
                }

                /// <summary>What a comparison answers of the numbers between two ends, read as closed; an end not given is open.</summary>
                static Truths Between(string op, decimal? low, decimal? high, decimal c, bool whole)
                {
                    bool SomeBelow(bool strict) => low is not decimal a || (strict ? a < c : a <= c);
                    bool SomeAbove(bool strict) => high is not decimal b || (strict ? b > c : b >= c);
                    return op switch
                    {
                        PredicateAtom.Equal => (whole && SomeBelow(false) && SomeAbove(false) ? T : 0) | (low == c && high == c ? 0 : F),
                        NotEqual => (whole && SomeBelow(false) && SomeAbove(false) ? F : 0) | (low == c && high == c ? 0 : T),
                        Less => (SomeBelow(true) ? T : 0) | (SomeAbove(false) ? F : 0),
                        LessOrEqual => (SomeBelow(false) ? T : 0) | (SomeAbove(true) ? F : 0),
                        Greater => (SomeAbove(true) ? T : 0) | (SomeBelow(false) ? F : 0),
                        GreaterOrEqual => (SomeAbove(false) ? T : 0) | (SomeBelow(true) ? F : 0),
                        _ => Truths.Any,
                    };
                }

                /// <summary>
                /// The truth values of a comparison between the doubles of a range, read as closed, and a literal's double.
                /// </summary>
                static Truths Doubles(string op, double? low, double? high, double c)
                {
                    bool SomeBelow(bool strict) => low is not double a || (strict ? a < c : a <= c);
                    bool SomeAbove(bool strict) => high is not double b || (strict ? b > c : b >= c);

                    return op switch
                    {
                        PredicateAtom.Equal => (SomeBelow(false) && SomeAbove(false) ? T : 0) | (low == c && high == c ? 0 : F),
                        NotEqual => (SomeBelow(false) && SomeAbove(false) ? F : 0) | (low == c && high == c ? 0 : T),
                        Less => (SomeBelow(true) ? T : 0) | (SomeAbove(false) ? F : 0),
                        LessOrEqual => (SomeBelow(false) ? T : 0) | (SomeAbove(true) ? F : 0),
                        Greater => (SomeAbove(true) ? T : 0) | (SomeBelow(false) ? F : 0),
                        GreaterOrEqual => (SomeAbove(false) ? T : 0) | (SomeBelow(true) ? F : 0),
                        _ => Truths.Any,
                    };
                }

                static bool Satisfies(string op, decimal x, decimal c) => op switch
                {
                    PredicateAtom.Equal => x == c,
                    NotEqual => x != c,
                    Less => x < c,
                    LessOrEqual => x <= c,
                    Greater => x > c,
                    GreaterOrEqual => x >= c,
                    _ => false,
                };

                static bool? Satisfies(string op, double x, double c) => double.IsNaN(x) || double.IsNaN(c) ? null : op switch
                {
                    PredicateAtom.Equal => x == c,
                    NotEqual => x != c,
                    Less => x < c,
                    LessOrEqual => x <= c,
                    Greater => x > c,
                    GreaterOrEqual => x >= c,
                    _ => null,
                };

            }

        }

    }

}
