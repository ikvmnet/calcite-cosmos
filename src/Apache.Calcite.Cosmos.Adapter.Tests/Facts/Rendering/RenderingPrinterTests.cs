using System;
using System.Collections.Generic;
using System.Linq;

using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Sql;
using Apache.Calcite.Cosmos.Adapter.Tests.EndToEnd;
using Apache.Calcite.Cosmos.Facts;
using Apache.Calcite.Cosmos.Facts.Rendering;
using Apache.Calcite.Cosmos.Facts.Saturation;

using Eggnog;

using FluentAssertions;

using org.apache.calcite.sql.type;

using Xunit;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Facts.Rendering
{

    /// <summary>
    /// The printer (spec g13; line 14): every form S chooses over the pull request's inputs prints a text the reader reads
    /// back as that form, written as the text was; where S chose the translator's form, the translator's text, byte for
    /// byte, with its parameters bound to values of the translator's types; and each kind and literal as the translator
    /// writes and binds it.
    /// </summary>
    public sealed partial class RenderingPrinterTests
    {

        static readonly string Alias = CosmosImplementor.DefaultRootAlias;

        /// <summary>
        /// Every form S chose over the run's inputs, under each set, once a text: each root's best, with the paths its bundle's
        /// roots read, the computed places they read (h10), each by its spelling, and the parameters they compare (3B), each
        /// by its ordinal, as the filter the form is printed for types it.
        /// </summary>
        internal static IReadOnlyList<(ServiceForm Form, IReadOnlyDictionary<string, JsonDocumentPath> Paths, IReadOnlyDictionary<string, SqlValue.Call> Computed,
            IReadOnlyDictionary<long, RenderingPrinter.Slot> Slots)> Chosen() =>
            [.. RenderingCheckRun.PerPullRequest.Value.Generated!.Bundles.SelectMany(b => b.Answers.Values.Select(a => a.Best).OfType<ServiceForm>().Select(f => (f, PathsOf(b.Roots), ComputedOf(b.Roots), SlotsOf(b.Roots))))
                .DistinctBy(c => c.Item1.Text)];

        /// <summary>
        /// Each parameter the predicates compare, by its ordinal: the value slot its type gives it, its values strings where
        /// S's type kinds say so, as <c>CosmosFilterStatement.Print</c> builds one from the conjunct's own parameter.
        /// </summary>
        internal static IReadOnlyDictionary<long, RenderingPrinter.Slot> SlotsOf(IEnumerable<SqlPredicate> predicates) =>
            predicates.SelectMany(p => p.Subterms).OfType<SqlPredicate.Compare>().SelectMany(c => new[] { c.Left, c.Right }).OfType<SqlValue.Parameter>().DistinctBy(p => p.Ordinal)
                .ToDictionary(p => p.Ordinal, p => new RenderingPrinter.Slot(new CosmosDynamicValue(checked((int)p.Ordinal)) { TypeName = SqlTypeName.get(p.Type) }, CosmosRendering.HoldsStrings(p.Type), null));

        /// <summary>Each computed place the predicates read, by its spelling.</summary>
        internal static IReadOnlyDictionary<string, SqlValue.Call> ComputedOf(IEnumerable<SqlPredicate> predicates) =>
            predicates.SelectMany(p => p.Computed).Where(c => c.Spelled is not null).DistinctBy(c => c.Spelled).ToDictionary(c => c.Spelled!, StringComparer.Ordinal);

        /// <summary>Each path the predicates read, a computed place's operands among them (h10), by its spelling: S's imported places, which production prints over.</summary>
        internal static IReadOnlyDictionary<string, JsonDocumentPath> PathsOf(IEnumerable<SqlPredicate> predicates) =>
            predicates.SelectMany(p => p.Places).Distinct().ToDictionary(SqlValue.Spell, StringComparer.Ordinal);

        /// <summary>
        /// What a round trip finds wrong with a form, or <c>null</c>: its print read back as another form or written otherwise,
        /// printed again from what was read as another text or other values, or not printed at all. A computed place is
        /// printed as its call and read back by it (<see cref="CosmosSqlFormReader.PlacesOf"/>), and a parameter's place as
        /// its slot and read back as the place (3B).
        /// </summary>
        internal static string? RoundTrip(ServiceForm form, IReadOnlyDictionary<string, JsonDocumentPath> paths, IReadOnlyDictionary<string, SqlValue.Call>? computed = null,
            IReadOnlyDictionary<long, RenderingPrinter.Slot>? slots = null)
        {
            try
            {
                var parameters = new CosmosParameterList();
                var text = RenderingPrinter.Print(form, paths, Alias, parameters, computed: computed, slots: slots);
                var read = CosmosSqlFormReader.Read(text, parameters.Parameters, places: computed is null ? null : CosmosSqlFormReader.PlacesOf(computed.Values), slots: slots is { Count: > 0 });
                // The reader a member carries stays in process: the text is what is printed.
                if (read.Form.Text != form.Text || read.Written != text)
                    return $"{form} printed {text}, read back as {read.Form} written {read.Written}";

                var again = new CosmosParameterList();
                var reprinted = RenderingPrinter.Print(read.Form, paths, Alias, again, computed: computed, slots: slots);
                return reprinted == text && again.Parameters.SequenceEqual(parameters.Parameters) ? null : $"{form} printed {text}, and again {reprinted}";
            }
            catch (Exception e) when (e is ArgumentException or CosmosTranslationException)
            {
                return $"{form} printed nothing: {e.Message}";
            }
        }

        /// <summary>Each name and the value it is bound to, its type and its spelling as a plan's digest spells it, in order.</summary>
        static string Bound(IEnumerable<CosmosParameter> parameters) =>
            string.Join(", ", parameters.Select(p => p.Name + " " + (p.Value?.GetType().Name ?? "null") + " " + System.Convert.ToString(p.Value, System.Globalization.CultureInfo.InvariantCulture)));

        /// <summary>
        /// Every best of every bundle production opened in the run, under each set, prints and reads back as itself and as
        /// the text it printed; printed again from what was read, the same text and values.
        /// </summary>
        [Fact]
        public void EveryChosenFormReadsBackAsItself()
        {
            var chosen = Chosen();
            var kinds = chosen.SelectMany(c => c.Form.Subforms).GroupBy(f => f.Kind).ToDictionary(g => g.Key, g => g.Count());
            TestContext.Current.TestOutputHelper?.WriteLine($"{chosen.Count} forms chosen; their subforms by kind: {string.Join(", ", kinds.OrderBy(k => k.Key).Select(k => $"{k.Key} {k.Value}"))}");

            chosen.Should().HaveCountGreaterThan(200);
            chosen.Select(c => RoundTrip(c.Form, c.Paths, c.Computed, c.Slots)).OfType<string>().Should().BeEmpty();
        }

        /// <summary>
        /// Where S sends the form the translator writes of a conjunct from the same stratum, read back, the printer writes the
        /// translator's text, its names in the translator's order, each bound to the translator's value, of its type and
        /// scale, and reads back as the form; byte for byte, but where the translator brackets a <c>NOT</c> over a test inside
        /// a junction, which the printer writes bare and the reader reads as one form (a weakening's members, which S's inner
        /// filters send since the switch), that respelling alone; reported. And but for what the form cannot say: a number compared through a reading Calcite types
        /// approximate, whose literal it types so too, which the translator binds as a double and the printer as the decimal
        /// the form holds, the same number to the service; reported.
        /// </summary>
        [Fact]
        public void EverySameFormPrintsTheTranslatorsTextAndTypes()
        {
            var same = new List<(RenderingGenerateRun.Sent Sent, SqlPredicate Ir, string Text, IReadOnlyList<CosmosParameter> Bound)>();
            foreach (var c in RenderingCheckRun.PerPullRequest.Value.Generated!.Sends.Where(c => c.Form is not null))
            {
                var theirs = new CosmosParameterList();
                if (c.Source.TranslatorFor(c.Conjunct, theirs).TryTranslateConjunct(c.Source.Conjuncts[c.Conjunct], out var written)
                    && CosmosSqlFormReader.Read(written!, theirs.Parameters) is var read && read.Written == written && read.Form.Equals(c.Form))
                    same.Add((c, c.Source.Statement.Conjuncts[c.Conjunct], written!, theirs.Parameters));
            }

            same = [.. same.DistinctBy(c => (c.Ir.Digest, c.Text))];
            var (parted, retyped, bracketed) = (new List<string>(), new List<string>(), new List<string>());
            foreach (var (c, ir, written, bound) in same)
            {
                var parameters = new CosmosParameterList();
                var text = RenderingPrinter.Print(c.Form!, PathsOf([ir]), Alias, parameters);
                var (printed, theirs) = (Bound(parameters.Parameters), Bound(bound));
                var shown = $"{c.Input} {c.Name}/{c.Statement}/{c.Conjunct} {ir}: the translator's {written} [{theirs}], printed {text} [{printed}]";
                if (CosmosSqlFormReader.Read(text, parameters.Parameters) is var back && (back.Written != text || back.Form.Equals(c.Form) == false))
                    parted.Add(shown + ", which reads back as " + back.Form);
                else if (text != written || CosmosSqlFormReader.Inline(text, parameters.Parameters) != CosmosSqlFormReader.Inline(written, bound))
                    (text == BareNots(written) && printed == theirs ? bracketed : parted).Add(shown);
                else if (printed != theirs)
                    (parameters.Parameters.Zip(bound).All(p => Bound([p.First]) == Bound([p.Second]) || p.First.Value is decimal && p.Second.Value is double)
                        && ComparesApproximately(ir) ? retyped : parted).Add(shown);
            }

            TestContext.Current.TestOutputHelper?.WriteLine($"{same.Count} conjuncts S sends as the translator writes them, {same.Sum(c => c.Bound.Count)} parameters; {parted.Count} parted; "
                + $"{bracketed.Count} bracketed otherwise alone: {string.Join("; ", bracketed)}; "
                + $"{retyped.Count} compared through an approximate reading, bound a double by the translator: {string.Join("; ", retyped)}");
            same.Should().HaveCountGreaterThan(100);
            parted.Should().BeEmpty();
        }

        /// <summary>
        /// The translator's text with each <c>(NOT test)</c> written bare, as the printer writes a <c>NOT</c> over a test: the one
        /// respelling the two part on, and no other bracket, so a precedence change still parts.
        /// </summary>
        static string BareNots(string text) => System.Text.RegularExpressions.Regex.Replace(text, @"\(NOT ([A-Z_]+\([^()]*\))\)", "NOT $1");

        /// <summary>Whether a conjunct compares a number through a reading Calcite types approximate, as it types the literal.</summary>
        static bool ComparesApproximately(SqlPredicate conjunct) =>
            conjunct.Subterms.Any(t => t is SqlPredicate.Compare { Left: SqlValue.Typed { Type: "DOUBLE" or "REAL" or "FLOAT" }, Right: SqlValue.Literal { IsNumber: true } });

        static readonly string Category = SqlValue.Spell(JsonDocumentPath.Root.Property("category"));

        static readonly string FirstName = SqlValue.Spell(JsonDocumentPath.Root.Property("customer").Property("first name"));

        static readonly IReadOnlyDictionary<string, JsonDocumentPath> Paths = new Dictionary<string, JsonDocumentPath>
        {
            [Category] = JsonDocumentPath.Root.Property("category"),
            [FirstName] = JsonDocumentPath.Root.Property("customer").Property("first name"),
        };

        static (string Text, IReadOnlyList<CosmosParameter> Parameters) Print(ServiceForm form)
        {
            var parameters = new CosmosParameterList();
            return (RenderingPrinter.Print(form, Paths, Alias, parameters), parameters.Parameters);
        }

        /// <summary>
        /// Each kind in the translator's spelling: a test bare, a comparison and a junction parenthesised, a <c>NOT</c> bare
        /// over a test and parenthesised over anything else, an <c>IN</c> its points in order, a path through the property
        /// spelling, brackets where a name needs them; an opaque form, and a path the statement does not name, refused.
        /// </summary>
        [Fact]
        public void EachKindPrintsInTheTranslatorsSpelling()
        {
            var (defined, isNull) = (ServiceForm.TestOf(CosmosServiceTest.IsDefined, Category), ServiceForm.TestOf(CosmosServiceTest.IsNull, Category));
            var (bikes, tools) = (ServiceForm.CompareOf(CosmosServiceTest.NotEqual, Category, JsonValues.Of("bikes")), ServiceForm.CompareOf(CosmosServiceTest.Equal, Category, JsonValues.Of("tools")));

            Print(defined).Text.Should().Be("IS_DEFINED(c.category)");
            Print(ServiceForm.JunctionOf(CosmosServiceTest.And, [defined, ServiceForm.NotOf(isNull), bikes])).Text
                .Should().Be("(IS_DEFINED(c.category) AND NOT IS_NULL(c.category) AND (c.category != @p0))");
            Print(ServiceForm.NotOf(tools)).Text.Should().Be("(NOT (c.category = @p0))");
            Print(ServiceForm.NotOf(ServiceForm.JunctionOf(CosmosServiceTest.Or, [tools, isNull]))).Text.Should().Be("(NOT ((c.category = @p0) OR IS_NULL(c.category)))");
            Print(ServiceForm.JunctionOf(CosmosServiceTest.And, [ServiceForm.JunctionOf(CosmosServiceTest.Or, [tools, bikes]), defined])).Text
                .Should().Be("(((c.category = @p0) OR (c.category != @p1)) AND IS_DEFINED(c.category))");
            Print(ServiceForm.InOf(FirstName, ValueSet.Of(JsonValues.Of("ann"), JsonValues.Of("bo")))).Should().Match<(string Text, IReadOnlyList<CosmosParameter> Parameters)>(p =>
                p.Text == "(c.customer[\"first name\"] IN (@p0, @p1))" && (string)p.Parameters[0].Value! == "ann" && (string)p.Parameters[1].Value! == "bo");
            Print(ServiceForm.BareOf(Category)).Text.Should().Be("c.category");
            Print(ServiceForm.ConstantOf(false)).Text.Should().Be("false");

            FluentActions.Invoking(() => Print(ServiceForm.OpaqueOf("x", ValueSet<string>.Empty))).Should().Throw<ArgumentException>();
            FluentActions.Invoking(() => Print(ServiceForm.TestOf(CosmosServiceTest.IsDefined, SqlValue.Spell(JsonDocumentPath.Root.Property("price"))))).Should().Throw<ArgumentException>();
        }

        /// <summary>
        /// A form reading the element a traversal yields, which only the correlate rule's question binds, is refused as the
        /// defect it is rather than printed as an index.
        /// </summary>
        [Fact]
        public void AFormReadingTheElementATraversalYieldsIsRefused()
        {
            var element = JsonDocumentPath.Root.Property("tags").Yielded("VARCHAR", "ARRAY", 0);
            var paths = new Dictionary<string, JsonDocumentPath> { [SqlValue.Spell(element)] = element };

            FluentActions.Invoking(() => RenderingPrinter.Print(ServiceForm.TestOf(CosmosServiceTest.IsDefined, SqlValue.Spell(element)), paths, Alias, new CosmosParameterList()))
                .Should().Throw<InvalidOperationException>().WithMessage("*the element a traversal yields, which a request cannot address*");
        }

        /// <summary>
        /// Each literal bound as the translator binds Calcite's exact literal of the same number
        /// (<see cref="CosmosRexLiterals.TryGetExactNumberValue"/>), and refused where the translator declines it; text,
        /// a boolean and null as themselves; a number held approximately as its double; and a lone surrogate refused by the
        /// list, as every value the translator binds is.
        /// </summary>
        [Fact]
        public void EachLiteralIsBoundAsTheTranslatorBindsIt()
        {
            object? Bound(string literal) => Print(ServiceForm.CompareOf(CosmosServiceTest.Equal, Category, literal)).Parameters.Single().Value;

            foreach (var number in new[] { "30", "30.0", "-7", "1.5", "0.1", "9007199254740992", "9007199254740993", "1152921504606846977", "-1152921504606846977",
                "2.9999999999999999", "100000000000000000000000000", "79228162514264337593543950335" })
            {
                var theirs = CosmosRexLiterals.TryGetExactNumberValue(new java.math.BigDecimal(number));
                var literal = JsonValues.Of(decimal.Parse(number, System.Globalization.CultureInfo.InvariantCulture));
                if (theirs is null)
                    FluentActions.Invoking(() => Bound(literal)).Should().Throw<CosmosTranslationException>(number);
                else
                    Bound(literal).Should().Match(v => v != null && v.GetType() == theirs.GetType() && v.Equals(theirs), number);
            }

            Bound(JsonValues.Of(1e30)).Should().Be(1e30);
            Bound(JsonValues.Of("30")).Should().Be("30");
            Bound(JsonValues.Of(true)).Should().Be(true);
            Bound(JsonValues.NullValue).Should().BeNull();
            FluentActions.Invoking(() => Bound(JsonValues.Of("a\uD800"))).Should().Throw<CosmosTranslationException>();
        }

        /// <summary>
        /// A member's name is written as it is, whatever spelling the statement's literals are sent in: whether a place may be
        /// written is S's (<c>RenderingTheory.Writable</c>), which proposes no form over a name holding U+0000 or U+FDD0 where
        /// the set respells them (<see cref="RenderingLeafReadsTests.APlaceIsWritableWhereItsSetsSpellingRewritesNoCharacterItsNamesHold"/>).
        /// </summary>
        [Fact]
        public void APathIsWrittenAsItIsUnderEitherSpelling()
        {
            foreach (var name in new[] { "m\0", "m﷐" })
            {
                var path = JsonDocumentPath.Root.Property(name);
                var paths = new Dictionary<string, JsonDocumentPath> { [SqlValue.Spell(path)] = path };
                var form = ServiceForm.CompareOf(CosmosServiceTest.Equal, SqlValue.Spell(path), JsonValues.Of("v"));

                RenderingPrinter.Print(form, paths, Alias, new CosmosParameterList(), stored: true)
                    .Should().Be(RenderingPrinter.Print(form, paths, Alias, new CosmosParameterList()), name).And.Contain(Alias + "[");
            }
        }


        // ── A parameter (3B) ──────────────────────────────────────────────────────────────────────────────────────────

        internal static readonly string T = SqlValue.Spell(JsonDocumentPath.Root.Property("t")), K = SqlValue.Spell(JsonDocumentPath.Root.Property("k"));

        internal static readonly IReadOnlyDictionary<string, JsonDocumentPath> ParameterPaths = new Dictionary<string, JsonDocumentPath>
        {
            [T] = JsonDocumentPath.Root.Property("t"),
            [K] = JsonDocumentPath.Root.Property("k"),
        };

        /// <summary>U+D800's line: the bands S's anchor place leaves out under Production.</summary>
        internal static readonly JsonCharacterBand Line = JsonValues.Closed(JsonCharacterBand.FromD800);

        /// <summary>A parameter of a type as Calcite types it, its slot as <see cref="CosmosParameterSlots"/> builds it.</summary>
        internal static org.apache.calcite.rex.RexDynamicParam Typed(int ordinal, SqlTypeName type, int precision = -1)
        {
            var types = new org.apache.calcite.jdbc.JavaTypeFactoryImpl();
            var made = precision >= 0 ? types.createSqlType(type, precision) : types.createSqlType(type);
            return new org.apache.calcite.rex.RexBuilder(types).makeDynamicParam(types.createTypeWithNullability(made, true), ordinal);
        }

        /// <summary>Each ordinal's slot: a <c>VARCHAR(2000)</c> anchored as Production anchors it, and an <c>INTEGER</c>.</summary>
        internal static readonly IReadOnlyDictionary<long, RenderingPrinter.Slot> Slots = new Dictionary<long, RenderingPrinter.Slot>
        {
            [0] = new(CosmosParameterSlots.Of(Typed(0, SqlTypeName.VARCHAR, 2000)), true, Line),
            [1] = new(CosmosParameterSlots.Of(Typed(1, SqlTypeName.VARCHAR, 2000)), true, Line),
            [2] = new(CosmosParameterSlots.Of(Typed(2, SqlTypeName.VARCHAR, 2000)), true, Line),
            [3] = new(CosmosParameterSlots.Of(Typed(3, SqlTypeName.INTEGER)), false, null),
        };

        internal static ServiceForm Against(CosmosServiceTest op, string path, long ordinal, bool anchor = false) =>
            ServiceForm.ComparePathsOf(op, path, anchor ? PlaceSpellings.Anchor(ordinal) : PlaceSpellings.Parameter(ordinal));

        internal static ServiceForm Guard(long ordinal, bool anchor = false) =>
            ServiceForm.NotOf(ServiceForm.TestOf(CosmosServiceTest.IsNull, anchor ? PlaceSpellings.Anchor(ordinal) : PlaceSpellings.Parameter(ordinal)));

        static (string Text, CosmosParameterList Parameters) PrintParameters(ServiceForm form, bool stored = false, bool weakening = false)
        {
            var parameters = new CosmosParameterList();
            return (RenderingPrinter.Print(form, ParameterPaths, Alias, parameters, stored, slots: Slots, weakening: weakening), parameters);
        }

        /// <summary>
        /// A form S admits for a comparison with a parameter prints the translator's text where the two write one form, the
        /// differential's statements planned with every conjunct S's, under Production and the
        /// emulator's set: the guard, bound after the comparison it guards as the translator binds it; the held length and a
        /// <c>CHAR</c>'s padding; an anchored ordering's bound; and under the emulator's set the stored spelling of each
        /// compared slot. The slots, the spelled names and the comparisons the reader makes are the translator's; and so is
        /// the recheck, but for a guard beside an anchored leaf, which the printer's answers
        /// from the service as every member but a comparison with a character parameter, where the translator's reads a null
        /// value in the comparison, comparing as nothing: the same rows. Where the two write other forms, a guard S drops over a path never null or the path's tests
        /// grouped otherwise, each value slot the printer binds is still the translator's for its ordinal, and each is reported.
        /// Since 3B's switch the translator refuses an anchored verdict, so a form S proved over an anchor place is one it
        /// no longer writes: each is held refused, and its text against the translator's before the switch by the switch's
        /// listing of the plan digests, the anchored forms' slots, bounds and rechecks by the grown round trip.
        /// </summary>
        [Fact]
        public void AParameterFormPrintsTheTranslatorsTextWhereBothWriteIt()
        {
            var (same, parted, slotted, refused) = (new List<string>(), new List<string>(), new List<string>(), new List<string>());
            var sql = CosmosDifferentialTests.ParameterisedStatements;
            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
            {
                var set = CosmosRendering.SetFor(target);
                var planned = RenderingParameterTests.Planned(sql, target);
                for (var n = 0; n < planned.Count; n++)
                {
                    if (planned[n] is not { } statement)
                    {
                        // The differential binds one text to several values: planned again, it is answered from S's memo.
                        sql.Take(n).Should().Contain(sql[n], $"d{n:00} under {set} is a text planned before, or S was asked of it");
                        continue;
                    }

                    var (_, resolution) = RenderingParameterTests.Owned(statement, set);
                    foreach (var (i, form) in resolution.Forms.OrderBy(f => f.Key))
                    {
                        var ours = new CosmosParameterList();
                        var text = statement.Print(i, form, ours, resolution.Spellings, resolution.Anchors);
                        var theirs = new CosmosParameterList();
                        if (statement.TranslatorFor(i, theirs).TryTranslateConjunct(statement.Conjuncts[i], out var written) == false)
                        {
                            form.Subforms.Should().Contain(f => f.Kind == ServiceFormKind.ComparePaths && PlaceSpellings.IsAnchor(f.Right),
                                $"d{n:00}/{i} under {set}: the translator refuses an anchored verdict alone, {form} printed {text}");
                            var anchored = form.Subforms.First(f => f.Kind == ServiceFormKind.ComparePaths && PlaceSpellings.IsAnchor(f.Right));
                            statement.Prints(i, ServiceForm.ComparePathsOf(CosmosServiceTest.Equal, anchored.Path!, anchored.Right!), resolution.Spellings, resolution.Anchors)
                                .Should().BeFalse($"d{n:00}/{i} under {set}: an anchored = has no bound the lemma defines, so Prints declines it");
                            refused.Add($"d{n:00}/{i} under {set}");
                            continue;
                        }

                        var shown = $"d{n:00}/{i} under {set}: {form} printed {text}, the translator's {written}";

                        static IEnumerable<CosmosDynamicValue> Values(CosmosParameterList list) =>
                            list.Parameters.Select(p => p.Value).OfType<CosmosDynamicValue>().Where(v => v is { Presence: false, Bound: CosmosAnchorBound.None });
                        foreach (var value in Values(ours))
                            Values(theirs).Should().Contain(v => v.Ordinal == value.Ordinal).Which.Should().Be(value, "the value slot is the translator's: " + shown);
                        slotted.Add($"d{n:00}/{i} under {set}");

                        if (text != written)
                        {
                            parted.Add(shown);
                            continue;
                        }

                        same.Add($"d{n:00}/{i} under {set}");
                        ours.Parameters.Should().Equal(theirs.Parameters, shown);
                        ours.Stored.Should().Equal(theirs.Stored, shown);
                        ours.Comparisons.Should().Equal(theirs.Comparisons, shown);
                        ours.Rechecks.Count.Should().Be(theirs.Rechecks.Count, shown);
                        var guards = ours.Parameters.Where(p => p.Value is CosmosDynamicValue { Presence: true }).Select(p => $"NOT IS_NULL({p.Name})").ToHashSet();
                        ours.Rechecks.SelectMany(Members).Except(theirs.Rechecks.SelectMany(Members)).Should().OnlyContain(m => guards.Contains(m),
                            "the guard alone is answered where the translator reads it in its comparison: " + shown);
                    }
                }
            }

            TestContext.Current.TestOutputHelper?.WriteLine($"{same.Count} printed as the translator writes them: {string.Join(", ", same)}");
            TestContext.Current.TestOutputHelper?.WriteLine($"{parted.Count} written as another form: {string.Join("; ", parted)}");
            TestContext.Current.TestOutputHelper?.WriteLine($"{refused.Count} anchored, which the translator refuses: {string.Join(", ", refused)}");
            same.Should().Contain([.. new[] { "d11/0", "d21/0", "d22/1", "d25/0", "d26/0" }.Select(d => d + " under Production"),
                .. new[] { "d11/0", "d21/0", "d22/1", "d25/0", "d26/0" }.Select(d => d + " under Emulator")]);
            refused.Should().Contain(new[] { "d00/0", "d04/0", "d13/0", "d14/0", "d15/0", "d16/0", "d16/1" }.Select(d => d + " under Production"))
                .And.NotContain(r => r.EndsWith(" under Emulator", StringComparison.Ordinal), "the emulator's set writes no anchor place");
            slotted.Should().Contain(["d03/0 under Production", "d03/0 under Emulator"], "a CHAR(3)'s held length and padding are the translator's where S drops the guard");
        }

        /// <summary>
        /// An anchored ordering over a computed place, which the translator's anchored writer, needing a path, never wrote:
        /// over the differential's declared string, <c>(s || 'x') &gt; ?</c> under <c>Production</c> is admitted on its anchored
        /// copy, and its record's expression is the call printed with its literal's slot, the expression its exact, weakened
        /// and guarded texts all compare, which the recheck compares in process, as Azure's <c>||</c> answers as Calcite's on
        /// every band (<c>Service.StringFunctionAnswersByBand</c>).
        /// </summary>
        [Fact]
        public void AnAnchoredOrderingOverAComputedPlaceComparesTheCallWithItsLiteralsSlot()
        {
            var statement = RenderingParameterTests.Planned(["SELECT c.\"id\" FROM ordering AS c WHERE (JSON_VALUE(c.\"DOC\", '$.s') || 'x') > ?"]).Single()!;
            var (_, resolution) = RenderingParameterTests.Owned(statement, RenderingSet.Production);
            var (i, form) = resolution.Forms.Should().ContainSingle().Which;
            form.Subforms.Should().Contain(f => f.Kind == ServiceFormKind.ComparePaths && PlaceSpellings.IsAnchor(f.Right), "the ordering stands on its anchored copy");

            var parameters = new CosmosParameterList();
            var text = statement.Print(i, form, parameters, resolution.Spellings, resolution.Anchors);
            var literal = parameters.Parameters.Single(p => p.Value is "x").Name;
            var comparison = parameters.Comparisons.Should().ContainSingle().Which;
            comparison.Expression.Should().Be($"CONCAT(c.s, {literal})", text);
            new[] { comparison.Exact, comparison.Weakened, comparison.Guarded }.Should().OnlyContain(t => t.Contains(comparison.Expression, StringComparison.Ordinal), text);
            comparison.Exact.Should().Be($"({comparison.Expression} > {comparison.Parameter})");
            comparison.Weakened.Should().Be($"({comparison.Expression} >= {comparison.Bound})");
            parameters.Rechecks.Should().ContainSingle().Which.Should().BeEquivalentTo(CosmosRecheck.Compared(0), "the reader compares the call's value in process");
        }

        /// <summary>
        /// The keyset seek's anchored form (spec §3.4, G5) binds each ordering's value and its bound, and its equality's value
        /// alone, each a parameter of its own; the reader makes all three comparisons in process, the equality among them, so
        /// no member of the recheck answers it from the service by naming its value's slot (review S5), only the guard's
        /// presence; and the conjunct, whose equality names a slot no anchor covers, is recorded with what is sent in its place,
        /// rechecked by the one tree.
        /// </summary>
        [Fact]
        public void TheSeeksEqualityIsComparedAndNotAnswered()
        {
            var seek = ServiceForm.JunctionOf(CosmosServiceTest.Or, [Against(CosmosServiceTest.Greater, T, 0, anchor: true),
                ServiceForm.JunctionOf(CosmosServiceTest.And, [Guard(1), Against(CosmosServiceTest.Equal, T, 1), Against(CosmosServiceTest.Greater, K, 2, anchor: true)])]);
            var (text, parameters) = PrintParameters(seek);

            text.Should().Be("((c.t > @p0) OR (NOT IS_NULL(@p5) AND (c.t = @p2) AND (c.k > @p3)))");
            parameters.Parameters.Select(p => ((CosmosDynamicValue)p.Value!) is var v ? (v.Ordinal, v.Bound, v.Presence) : default).Should().Equal(
                (0, CosmosAnchorBound.None, false), (0, CosmosAnchorBound.Lower, false), (1, CosmosAnchorBound.None, false), (2, CosmosAnchorBound.None, false),
                (2, CosmosAnchorBound.Lower, false), (1, CosmosAnchorBound.None, true));
            parameters.Comparisons.Should().Equal(
                new CosmosOrderComparison("@p0", "@p1", ">", Line, "c.t", "(c.t > @p0)", "(c.t >= @p1)", "IS_STRING(c.t)"),
                new CosmosOrderComparison("@p2", "@p2", "=", JsonCharacterBand.None, "c.t", "(c.t = @p2)", "(c.t = @p2)", "(c.t = @p2)"),
                new CosmosOrderComparison("@p3", "@p4", ">", Line, "c.k", "(c.k > @p3)", "(c.k >= @p4)", "IS_STRING(c.k)"));
            var tree = CosmosRecheck.Of(false, [CosmosRecheck.Compared(0), CosmosRecheck.Of(true, [CosmosRecheck.Answered("NOT IS_NULL(@p5)"), CosmosRecheck.Compared(1), CosmosRecheck.Compared(2)])]);
            parameters.Rechecks.Should().ContainSingle().Which.Should().BeEquivalentTo(tree, o => o.WithStrictOrdering());
            Members(parameters.Rechecks[0]).Should().NotContain(m => m.Contains("@p2", StringComparison.Ordinal), "the equality's value slot is compared, never answered");

            var fallback = parameters.Fallbacks.Should().ContainSingle().Which;
            (fallback.Text, fallback.Replacement).Should().Be((text, "true"));
            fallback.Slots.Should().Equal(["@p2"], "an anchored leaf is sent its bound, the equality nothing but its value");
            fallback.Recheck.Should().BeEquivalentTo(tree, o => o.WithStrictOrdering());
            fallback.Comparisons.Should().Equal(parameters.Comparisons);

            // Printed beside another conjunct the program's comparisons already hold, the tree names its own by their place among them.
            var after = new CosmosParameterList();
            after.Recheck(parameters.Comparisons[0]);
            RenderingPrinter.Print(seek, ParameterPaths, Alias, after, slots: Slots);
            after.Rechecks.Single().Operands[0].Comparison.Should().Be(1);
            after.Fallbacks.Single().Recheck!.Operands[0].Comparison.Should().Be(0, "an entry names its comparisons among its own");
        }

        /// <summary>Every predicate a recheck reads back from the service.</summary>
        static IEnumerable<string> Members(CosmosRecheck node) =>
            node.Kind == CosmosRecheckKind.Predicate ? [node.Expression!] : node.Operands.SelectMany(Members);

        /// <summary>
        /// A parameter is printed on a comparison's right side, as a value slot, and in a null test, as its presence; an
        /// anchored one on an ordering's right side that <c>AND</c> and <c>OR</c> alone lead to, and in the guard's null test.
        /// Anywhere else neither is a form the printer writes, which <c>Prints</c> reads as legality (spec §3.5, review S6): an
        /// anchored <c>=</c> or <c>!=</c>, whose bound the lemma never defined; an anchored ordering beneath a <c>NOT</c> or in a
        /// <c>CASE</c>, or in a weakening, where no reader rechecks it; one whose anchor place S wrote none of; a parameter on a
        /// comparison's left, tested by anything but its null test, or the conjunct holds none of.
        /// </summary>
        [Fact]
        public void AnAnchoredSpellingPrintsOnAnOrderingsRightSideAlone()
        {
            PrintParameters(ServiceForm.JunctionOf(CosmosServiceTest.And, [Guard(0, anchor: true), Against(CosmosServiceTest.LessOrEqual, T, 0, anchor: true)])).Should()
                .Match<(string Text, CosmosParameterList Parameters)>(p => p.Text == "(NOT IS_NULL(@p2) AND (c.t <= @p0))" && ((CosmosDynamicValue)p.Parameters.Parameters[2].Value!).Presence
                    && ((CosmosDynamicValue)p.Parameters.Parameters[1].Value!).Bound == CosmosAnchorBound.Upper);

            var unanchored = new Dictionary<long, RenderingPrinter.Slot>(Slots) { [0] = Slots[0] with { Outside = null } };
            foreach (var (form, why) in new (ServiceForm, string)[]
            {
                (Against(CosmosServiceTest.Equal, T, 0, anchor: true), "an anchored equality"),
                (Against(CosmosServiceTest.NotEqual, T, 0, anchor: true), "an anchored inequality"),
                (ServiceForm.NotOf(Against(CosmosServiceTest.Less, T, 0, anchor: true)), "an anchored ordering beneath a NOT"),
                (ServiceForm.ChosenOf(Against(CosmosServiceTest.Less, T, 0, anchor: true), ServiceForm.TestOf(CosmosServiceTest.IsDefined, K), ServiceForm.ConstantOf(false)), "in a CASE"),
                (ServiceForm.ComparePathsOf(CosmosServiceTest.Less, PlaceSpellings.Parameter(0), T), "a parameter on a comparison's left"),
                (ServiceForm.TestOf(CosmosServiceTest.IsString, PlaceSpellings.Parameter(0)), "a parameter's type tested"),
                (ServiceForm.TestOf(CosmosServiceTest.IsDefined, PlaceSpellings.Anchor(0)), "an anchor's presence tested otherwise than for null"),
                (Against(CosmosServiceTest.Less, K, 3, anchor: true), "an anchored number"),
                (Against(CosmosServiceTest.Equal, T, 9), "a parameter the conjunct holds none of"),
            })
                FluentActions.Invoking(() => PrintParameters(form)).Should().Throw<ArgumentException>(why);

            FluentActions.Invoking(() => PrintParameters(Against(CosmosServiceTest.Less, T, 0, anchor: true), weakening: true)).Should().Throw<ArgumentException>("a weakening is rechecked by Calcite's filter, which reads no bound");
            FluentActions.Invoking(() => RenderingPrinter.Print(Against(CosmosServiceTest.Less, T, 0, anchor: true), ParameterPaths, Alias, new CosmosParameterList(), slots: unanchored))
                .Should().Throw<ArgumentException>("S wrote no anchor place under the set");
            FluentActions.Invoking(() => RenderingPrinter.Print(Against(CosmosServiceTest.Equal, T, 0), ParameterPaths, Alias, new CosmosParameterList()))
                .Should().Throw<ArgumentException>("a conjunct printed with no slots holds no parameter");
        }

        /// <summary>
        /// A conjunct naming a character parameter's value slot outside an anchored leaf is recorded beside the comparisons and
        /// never among them, with <c>true</c> to send in its place: one S admitted, whose comparisons with a character parameter
        /// <c>AND</c> and <c>OR</c> alone lead to, with the tree the reader rechecks it by, its comparisons its own, so a text
        /// equality sends nothing but itself and carries no program; a weakening with none, Calcite's filter above rechecking
        /// it. A comparison beneath a <c>NOT</c> or in a <c>CASE</c> is answered whole in the tree, its slot named by no
        /// entry, so its value fails by name (spec §8.3 item 11), and a conjunct holding no other gets none; one whose every
        /// such comparison is anchored needs none, the anchored leaf sending its bound; and a number's slot none. Under the
        /// emulator's set every compared slot is spelled stored, a guard's presence never.
        /// </summary>
        [Fact]
        public void AConjunctAValueCannotBeSentInIsRecordedApartFromTheComparisons()
        {
            var guarded = ServiceForm.JunctionOf(CosmosServiceTest.And, [Guard(0), Against(CosmosServiceTest.Equal, T, 0)]);
            var (text, parameters) = PrintParameters(guarded);
            text.Should().Be("(NOT IS_NULL(@p1) AND (c.t = @p0))");
            (parameters.Comparisons.Count, parameters.Rechecks.Count).Should().Be((0, 0), "an exact text equality carries no program");
            var entry = parameters.Fallbacks.Should().ContainSingle().Which;
            (entry.Text, entry.Replacement).Should().Be((text, Print(ServiceForm.ConstantOf(true)).Text), "true, as the printer writes the constant");
            entry.Slots.Should().Equal(["@p0"]);
            entry.Recheck.Should().BeEquivalentTo(CosmosRecheck.Of(true, [CosmosRecheck.Answered("NOT IS_NULL(@p1)"), CosmosRecheck.Compared(0)]), o => o.WithStrictOrdering());
            entry.Comparisons.Should().Equal(new CosmosOrderComparison("@p0", "@p0", "=", JsonCharacterBand.None, "c.t", "(c.t = @p0)", "(c.t = @p0)", "(c.t = @p0)"));

            var weakened = PrintParameters(ServiceForm.JunctionOf(CosmosServiceTest.Or, [ServiceForm.JunctionOf(CosmosServiceTest.And,
                [ServiceForm.TestOf(CosmosServiceTest.IsString, T), Against(CosmosServiceTest.NotEqual, T, 0)]), ServiceForm.TestOf(CosmosServiceTest.IsNumber, T)]), weakening: true).Parameters;
            weakened.Fallbacks.Should().ContainSingle().Which.Should().Match<CosmosSlotFallback>(f => f.Recheck == null && f.Comparisons.Count == 0 && f.Slots.SequenceEqual(new[] { "@p0" }));
            (weakened.Comparisons.Count, weakened.Rechecks.Count).Should().Be((0, 0));

            PrintParameters(ServiceForm.NotOf(Against(CosmosServiceTest.Equal, T, 0))).Parameters.Fallbacks.Should().BeEmpty("beneath a NOT no recheck reaches it");
            var beside = PrintParameters(ServiceForm.JunctionOf(CosmosServiceTest.Or, [Against(CosmosServiceTest.Equal, T, 0), ServiceForm.NotOf(Against(CosmosServiceTest.Equal, T, 1))]));
            beside.Text.Should().Be("((c.t = @p0) OR (NOT (c.t = @p1)))");
            var besideEntry = beside.Parameters.Fallbacks.Should().ContainSingle("the equality that stands can be sent as true").Which;
            besideEntry.Slots.Should().Equal(["@p0"], "the slot beneath the NOT is named by no entry");
            besideEntry.Recheck.Should().BeEquivalentTo(CosmosRecheck.Of(false, [CosmosRecheck.Compared(0), CosmosRecheck.Answered("(NOT (c.t = @p1))")]),
                o => o.WithStrictOrdering(), "the NOT is answered whole, neither compared nor dropped");
            PrintParameters(Against(CosmosServiceTest.Less, T, 0, anchor: true)).Parameters.Fallbacks.Should().BeEmpty("an anchored leaf is sent its bound");
            PrintParameters(Against(CosmosServiceTest.Equal, K, 3)).Parameters.Fallbacks.Should().BeEmpty("a number's slot holds no string");

            var cased = PrintParameters(ServiceForm.JunctionOf(CosmosServiceTest.Or, [Against(CosmosServiceTest.Greater, T, 0, anchor: true),
                ServiceForm.ChosenOf(Against(CosmosServiceTest.Equal, T, 1), ServiceForm.TestOf(CosmosServiceTest.IsDefined, K), ServiceForm.ConstantOf(false))]));
            cased.Text.Should().Be("((c.t > @p0) OR ((c.t = @p2) ? IS_DEFINED(c.k) : false))");
            cased.Parameters.Fallbacks.Should().BeEmpty("in a CASE no recheck reaches the equality");
            cased.Parameters.Rechecks.Single().Should().BeEquivalentTo(CosmosRecheck.Of(false, [CosmosRecheck.Compared(0), CosmosRecheck.Answered("((c.t = @p2) ? IS_DEFINED(c.k) : false)")]),
                o => o.WithStrictOrdering(), "the CASE is answered whole, neither compared nor dropped");

            var stored = PrintParameters(guarded, stored: true).Parameters;
            stored.Stored.Should().Equal(["@p0"], "the value is spelled stored, the guard's presence never");
            stored.Fallbacks.Should().ContainSingle();
        }

        /// <summary>
        /// Two leaves of one ordinal bind two value slots, each a parameter of its own, built whole for its leaf by
        /// <see cref="CosmosParameterSlots"/> (spec §3.5, 3C's design): the printer shares no slot or name between them; and a
        /// slot built so for a third leaf, with a stored form set after, as a stored writer sets one, is one more parameter of the
        /// same ordinal, the two before it unchanged.
        /// </summary>
        [Fact]
        public void EachLeafOfOneOrdinalBindsASlotOfItsOwn()
        {
            var parameter = Typed(1, SqlTypeName.VARCHAR, 2000);
            var (text, parameters) = PrintParameters(ServiceForm.JunctionOf(CosmosServiceTest.And, [Against(CosmosServiceTest.NotEqual, T, 1), Against(CosmosServiceTest.Equal, K, 1)]));
            text.Should().Be("((c.t != @p0) AND (c.k = @p1))");

            var formed = CosmosParameterSlots.Of(parameter) with { Form = new CosmosRepresentation("iso8601-date", PreservesEquality: true, PreservesOrder: true), Rounding = CosmosTemporalRounding.Up };
            var third = parameters.Add(formed);
            third.Should().Be("@p2");
            parameters.Parameters.Select(p => (CosmosDynamicValue)p.Value!).Should().Equal(CosmosParameterSlots.Of(parameter), CosmosParameterSlots.Of(parameter), formed);
            parameters.Parameters.Select(p => p.Name).Should().OnlyHaveUniqueItems();
            parameters.Fallbacks.Single().Slots.Should().Equal(["@p0", "@p1"], "each slot is decided by its name");
        }

        /// <summary>
        /// Each text the reader swaps by its spelling occurs once in its statement: every comparison's exact form, every
        /// conjunct sent as <c>true</c> in place of a value no target can be sent, and every comparison that conjunct's recheck
        /// names (spec §3.6). The differential's statements with parameters, planned with every conjunct S's as the switch
        /// will own them, under Production and the emulator's set, each statement's forms printed into one list as the
        /// statement prints them: each names a value slot of its own, which nothing else in the statement names, so a swap
        /// replaces that text alone.
        /// </summary>
        [Fact]
        public void EachTextTheReaderSwapsOccursOnceInItsStatement()
        {
            var (wrong, swapped) = (new List<string>(), 0);
            var sql = CosmosDifferentialTests.ParameterisedStatements;
            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
            {
                var set = CosmosRendering.SetFor(target);
                var planned = RenderingParameterTests.Planned(sql, target);
                for (var n = 0; n < planned.Count; n++)
                {
                    if (planned[n] is not { } statement)
                        continue;

                    var (_, resolution) = RenderingParameterTests.Owned(statement, set);
                    var parameters = new CosmosParameterList();
                    var where = string.Join(" AND ", resolution.Forms.OrderBy(f => f.Key).Select(f => statement.Print(f.Key, f.Value, parameters, resolution.Spellings, resolution.Anchors)));

                    foreach (var text in parameters.Comparisons.Select(c => c.Exact).Concat(parameters.Fallbacks.Select(f => f.Text)).Concat(parameters.Fallbacks.SelectMany(f => f.Comparisons.Select(c => c.Exact))))
                    {
                        swapped++;
                        var count = 0;
                        for (var at = where.IndexOf(text, StringComparison.Ordinal); at >= 0; at = where.IndexOf(text, at + 1, StringComparison.Ordinal))
                            count++;

                        if (count != 1)
                            wrong.Add($"d{n:00} under {set}: {text} occurs {count} times in {where}");
                    }
                }
            }

            wrong.Should().BeEmpty();
            swapped.Should().BeGreaterThan(30, "the statements record texts to swap under both sets");
        }

    }

}
