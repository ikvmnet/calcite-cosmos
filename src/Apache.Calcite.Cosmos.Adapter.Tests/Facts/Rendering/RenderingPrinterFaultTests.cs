using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Sql;
using Apache.Calcite.Cosmos.Facts;
using Apache.Calcite.Cosmos.Facts.Rendering;
using Apache.Calcite.Cosmos.Facts.Saturation;

using FluentAssertions;

using Xunit;

using static Apache.Calcite.Cosmos.Adapter.Tests.Facts.Rendering.RenderingRexBuilderTests;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Facts.Rendering
{

    /// <summary>
    /// The printer's faults (spec g13; line 17), each planted in the flow alone (O4): an <c>OR</c> in an <c>AND</c>
    /// unparenthesised (M12), a member dropped (M13), a <c>NOT</c> over a bare comparison (M14), parameters bound out of
    /// order (M15), a property misspelled (M16). Every one is caught by the round trip over the forms S chose in the pull
    /// request's run, and none reaches a flow that did not plant it. A parameter's (3B): M34 to M38 in its slots and
    /// records, caught by the round trip grown to the printer's whole output, and the reader's M40, each offline.
    /// </summary>
    public sealed class RenderingPrinterFaultTests
    {

        static readonly RenderingPrinterFault[] Faults = [RenderingPrinterFault.M12, RenderingPrinterFault.M13, RenderingPrinterFault.M14, RenderingPrinterFault.M15, RenderingPrinterFault.M16];

        /// <summary>Whether a fault can show in a form: the shape its writing site meets, M16 a name that begins with a letter.</summary>
        static bool Meets(RenderingPrinterFault fault, ServiceForm form, IReadOnlyDictionary<string, JsonDocumentPath> paths) => fault switch
        {
            RenderingPrinterFault.M12 => form.Subforms.Any(f => f.Kind == ServiceFormKind.And && f.Members.Any(m => m.Kind == ServiceFormKind.Or)),
            RenderingPrinterFault.M13 => form.Subforms.Any(f => f.Kind is ServiceFormKind.And or ServiceFormKind.Or),
            RenderingPrinterFault.M14 => form.Subforms.Any(f => f.Kind == ServiceFormKind.Not && f.Members[0].Kind == ServiceFormKind.Compare),
            RenderingPrinterFault.M15 => form.Subforms.Any(f => f.Kind == ServiceFormKind.In && f.Literals.Count > 1
                || f.Kind is ServiceFormKind.And or ServiceFormKind.Or && f.Members.Where(m => m.Kind == ServiceFormKind.Compare).Select(m => m.Literal).Distinct().Count() > 1),
            _ => form.Paths.Any(p => paths.TryGetValue(p, out var path) && path.Segments.OfType<string>().Any(n => n.Length > 0 && char.IsLetter(n[0]))),
        };

        /// <summary>
        /// Each fault, planted, makes the round trip part on some form S chose, and on every form whose shape it meets; read
        /// before any plant, so the run's own planning sees none. Unplanted, nothing parts (<c>EveryChosenFormReadsBackAsItself</c>).
        /// </summary>
        [Fact]
        public void EachFaultIsCaughtByTheRoundTrip()
        {
            var chosen = RenderingPrinterTests.Chosen();
            var caught = new Dictionary<RenderingPrinterFault, (int Meets, int Caught, int Missed)>();
            foreach (var fault in Faults)
                using (RenderingPrinterFaults.Plant(fault))
                {
                    var parted = chosen.Select(c => (c, Parts: RenderingPrinterTests.RoundTrip(c.Form, c.Paths, c.Computed, c.Slots) is not null)).ToList();
                    caught[fault] = (chosen.Count(c => Meets(fault, c.Form, c.Paths)), parted.Count(p => p.Parts), parted.Count(p => p.Parts == false && Meets(fault, p.c.Form, p.c.Paths)));
                }

            foreach (var (fault, (meets, found, _)) in caught)
                TestContext.Current.TestOutputHelper?.WriteLine($"{fault}: caught on {found} of the {chosen.Count} forms chosen, {meets} of which hold its shape");

            caught.Where(c => c.Value.Caught == 0).Select(c => c.Key).Should().BeEmpty("every fault is caught (5 of 5)");
            caught.Where(c => c.Value.Missed > 0).Select(c => $"{c.Key}: missed on {c.Value.Missed} of the {c.Value.Meets} forms of its shape").Should().BeEmpty("each is caught wherever it can show");
        }

        static readonly RenderingPrinterFault[] ParameterFaults = [RenderingPrinterFault.M34, RenderingPrinterFault.M35, RenderingPrinterFault.M36, RenderingPrinterFault.M36b, RenderingPrinterFault.M36c, RenderingPrinterFault.M37, RenderingPrinterFault.M38, RenderingPrinterFault.M38b];

        /// <summary>
        /// Whether a parameter fault can show in a form: a value slot of a sized type for M34; a parameter's null test, or a
        /// value slot under the stored spelling, for M35; an anchored ordering that stands for M36 and M37; for M38 a
        /// character value compared outside an anchored ordering in a conjunct S admitted, every such comparison standing; for
        /// M36b and M36c a form either of those records a recheck of, holding a junction that <c>AND</c> and <c>OR</c> alone
        /// lead to with a member the service answers, neither a junction nor a comparison with a character parameter; and for
        /// M38b a form M38 meets, or a weakening comparing a character value outside an anchored ordering, whose fallback
        /// names a slot other than the first value slot written: two such comparisons, or one written after another leaf.
        /// </summary>
        static bool Meets(RenderingPrinterFault fault, RenderingPrinterTests.ParameterForm printed)
        {
            var leaves = printed.Form.Subforms.Where(f => f.Kind == ServiceFormKind.ComparePaths && PlaceSpellings.ParameterOf(f.Right) is not null)
                .Select(f => (Form: f, Ordinal: PlaceSpellings.ParameterOf(f.Right)!.Value.Ordinal, Anchor: PlaceSpellings.ParameterOf(f.Right)!.Value.Anchor)).ToList();
            var negated = printed.Form.Subforms.Where(f => f.Kind is ServiceFormKind.Not or ServiceFormKind.Choose).SelectMany(f => f.Subforms.Skip(1)).ToHashSet();
            bool Answered(ServiceForm f) => f.Kind is not (ServiceFormKind.And or ServiceFormKind.Or)
                && (f.Kind == ServiceFormKind.ComparePaths && PlaceSpellings.ParameterOf(f.Right) is (var ordinal, _) && printed.Slots[ordinal].Strings) == false;
            bool Junction(ServiceForm f) => f.Kind is ServiceFormKind.And or ServiceFormKind.Or && (f.Members.Any(Answered) || f.Members.Any(Junction));
            var dropping = Enumerable.Range(0, leaves.Count).Where(k => leaves[k].Anchor == false && printed.Slots[leaves[k].Ordinal].Strings).ToList();
            return fault switch
            {
                RenderingPrinterFault.M38b => (printed.Weakening ? dropping.Count > 0 : Meets(RenderingPrinterFault.M38, printed)) && dropping.SequenceEqual(new[] { 0 }) == false,
                RenderingPrinterFault.M36b or RenderingPrinterFault.M36c => (Meets(RenderingPrinterFault.M36, printed) || Meets(RenderingPrinterFault.M38, printed)) && Junction(printed.Form),
                RenderingPrinterFault.M34 => leaves.Any(l => printed.Slots[l.Ordinal].Value.Length is not null),
                RenderingPrinterFault.M35 => printed.Form.Subforms.Any(f => f.Kind == ServiceFormKind.Test && PlaceSpellings.ParameterOf(f.Path) is not null) || printed.Stored && leaves.Count > 0,
                RenderingPrinterFault.M36 or RenderingPrinterFault.M37 => printed.Weakening == false && leaves.Any(l => l.Anchor),
                _ => printed.Weakening == false && leaves.Any(l => l.Anchor == false && printed.Slots[l.Ordinal].Strings)
                    && leaves.Where(l => printed.Slots[l.Ordinal].Strings).All(l => negated.Contains(l.Form) == false),
            };
        }

        /// <summary>
        /// The printer's faults over a parameter (3B, spec §10.3): a value slot without its held length (M34), the guard bound
        /// as the value or the value left unspelled under the stored spelling (M35), an anchored leaf answered (M36), an
        /// answered member dropped from its junction's recheck (M36b) or compared there (M36c), the bound on the wrong side
        /// (M37), an admitted conjunct's fallback with no recheck (M38), and a fallback naming another value slot than those
        /// it may drop (M38b). Each, planted, makes the grown round trip part on some form S chose over a parameter, and on
        /// every form whose shape it meets; none of them changes the text the reader reads back, which the round trip read
        /// alone before (line 17). Unplanted, nothing parts.
        /// </summary>
        [Fact]
        public void EachParameterFaultIsCaughtByTheGrownRoundTrip()
        {
            var forms = RenderingPrinterTests.ParameterForms();
            forms.Select(RenderingPrinterTests.Recorded).OfType<string>().Should().BeEmpty("unplanted, the printer writes what the form implies");

            var caught = new Dictionary<RenderingPrinterFault, (int Meets, int Caught, int Missed)>();
            foreach (var fault in ParameterFaults)
                using (RenderingPrinterFaults.Plant(fault))
                {
                    var parted = forms.Select(f => (f, Parts: RenderingPrinterTests.Recorded(f) is not null)).ToList();
                    caught[fault] = (forms.Count(f => Meets(fault, f)), parted.Count(p => p.Parts), parted.Count(p => p.Parts == false && Meets(fault, p.f)));
                }

            foreach (var (fault, (meets, found, _)) in caught)
                TestContext.Current.TestOutputHelper?.WriteLine($"{fault}: caught on {found} of the {forms.Count} forms over a parameter, {meets} of which hold its shape");

            caught.Where(c => c.Value.Caught == 0).Select(c => c.Key).Should().BeEmpty("every parameter fault is caught (8 of 8)");
            caught.Where(c => c.Value.Missed > 0).Select(c => $"{c.Key}: missed on {c.Value.Missed} of the {c.Value.Meets} forms of its shape").Should().BeEmpty("each is caught wherever it can show");
        }

        /// <summary>
        /// Line 35 holds the printer's whole output for each form it prints to what the form implies, so the records its
        /// failure branch reads a promise off are held over its own forms and not only the ones
        /// <see cref="EachParameterFaultIsCaughtByTheGrownRoundTrip"/> reads: each of M34 to M38b, planted, is found among its
        /// witnesses as a form whose records part, over the keyset seek, an anchored ordering, a membership and a guarded
        /// equality. As built, it finds nothing over them.
        /// </summary>
        [Fact]
        public void LineThirtyFiveHoldsTheRecordsOfEachFormItPrints()
        {
            const string S = "JSON_VALUE(c.\"DOC\", '$.s')";
            const string T = "JSON_VALUE(c.\"DOC\", '$.t')";
            string[] sql = [$"SELECT c.\"id\" FROM ordering AS c WHERE {S} > ? OR ({S} = ? AND c.\"id\" > ?)", $"SELECT c.\"id\" FROM ordering AS c WHERE {S} <= ?",
                $"SELECT c.\"id\" FROM ordering AS c WHERE {T} IN (?, 'apple')", $"SELECT c.\"id\" FROM ordering AS c WHERE {T} = ?"];
            var built = RenderingSoundnessTests.Parameterised(sql, targets: [CosmosServiceTarget.Azure]);
            (built.RoundTrips > 0, built.Witnesses.Count).Should().Be((true, 0), "as built, every form line 35 prints is recorded as it implies");
            foreach (var fault in ParameterFaults)
                using (RenderingPrinterFaults.Plant(fault))
                {
                    var planted = RenderingSoundnessTests.Parameterised(sql, targets: [CosmosServiceTarget.Azure]);
                    var records = planted.Witnesses.Where(w => w.Contains(", conjunct ", StringComparison.Ordinal) && w.Contains(" printed ", StringComparison.Ordinal)).ToList();
                    TestContext.Current.TestOutputHelper?.WriteLine($"{fault}: {records.Count} forms whose records part; " + string.Join(" | ", records.Take(2)));
                    records.Should().NotBeEmpty($"{fault}: line 35's round trip finds the form it printed wrongly");
                }
        }

        /// <summary>
        /// M38 and the reader's M40 (3B, spec §10.3) are caught offline by line 35's lone surrogates: an admitted text
        /// equality's or the keyset seek's conjunct sent as <c>true</c> with no recheck keeps every row, and a row compared
        /// with the value as System.Text.Json writes it, a lone surrogate as U+FFFD, is compared with another string than
        /// Calcite's. M40 fails b10's reader tests over P1's rows too, and M37 the reader's test of the seek the printer writes,
        /// whose ordering's bound it puts on the wrong side. As built, line 35 finds nothing over the same statements.
        /// </summary>
        [Fact]
        public async Task M38AndM40AreCaughtByLineThirtyFiveAndTheReadersTests()
        {
            const string S = "JSON_VALUE(c.\"DOC\", '$.s')";
            string[] sql = [$"SELECT c.\"id\" FROM ordering AS c WHERE {S} > ? OR ({S} = ? AND c.\"id\" > ?)", $"SELECT c.\"id\" FROM ordering AS c WHERE {S} = ?",
                $"SELECT c.\"id\" FROM ordering AS c WHERE {S} > ?", $"SELECT c.\"id\" FROM ordering AS c WHERE {S} <= ?"];
            var built = RenderingSoundnessTests.Parameterised(sql, targets: [CosmosServiceTarget.Azure]);
            built.Witnesses.Should().BeEmpty("as built, line 35 finds nothing");
            foreach (var fault in new[] { RenderingPrinterFault.M38, RenderingPrinterFault.M40 })
                using (RenderingPrinterFaults.Plant(fault))
                {
                    var planted = RenderingSoundnessTests.Parameterised(sql, targets: [CosmosServiceTarget.Azure]);
                    TestContext.Current.TestOutputHelper?.WriteLine($"{fault}: {planted}; " + string.Join(" | ", planted.Witnesses.Take(3)));
                    planted.Witnesses.Should().Contain(w => w.Contains("\\uD83D'", StringComparison.Ordinal) || w.Contains("'\\uDE00'", StringComparison.Ordinal), $"{fault}: line 35's lone surrogate finds it");
                }

            using (RenderingPrinterFaults.Plant(RenderingPrinterFault.M40))
                await FluentActions.Awaiting(() => new Client.CosmosOrderedCursorTests().EachComparisonAgainstALoneSurrogateKeepsWhatCalciteKeeps()).Should().ThrowAsync<Exception>("M40: b10's reader test over P1's rows");
            using (RenderingPrinterFaults.Plant(RenderingPrinterFault.M37))
                await FluentActions.Awaiting(() => new Client.CosmosOrderedCursorTests().AComparisonExactForEveryValueBesideAnAnchoredOneIsComparedByItsOperator()).Should().ThrowAsync<Exception>("M37: the reader's test of the printer's seek");
        }

        /// <summary>A plant reaches only its own flow: one started without it prints as unplanted, and the flow prints so again once it is disposed.</summary>
        [Fact]
        public void APlantReachesNoOtherFlow()
        {
            var category = SqlValue.Spell(JsonDocumentPath.Root.Property("category"));
            var paths = new Dictionary<string, JsonDocumentPath> { [category] = JsonDocumentPath.Root.Property("category") };
            var form = ServiceForm.NotOf(ServiceForm.CompareOf(CosmosServiceTest.Equal, category, JsonValues.Of("bikes")));
            string Print() => RenderingPrinter.Print(form, paths, CosmosImplementor.DefaultRootAlias, new CosmosParameterList());

            var unplanted = Print();
            string planted, other = "";
            using (RenderingPrinterFaults.Plant(RenderingPrinterFault.M14 | RenderingPrinterFault.M16))
            {
                planted = Print();

                // A thread started without the flow's context, as another test's flow is: never inlined into this one.
                var elsewhere = new Thread(() => other = Print());
                elsewhere.UnsafeStart();
                elsewhere.Join();
            }

            (unplanted, planted, other, Print()).Should().Be(("(NOT (c.category = @p0))", "(NOT c.Category = @p0)", "(NOT (c.category = @p0))", "(NOT (c.category = @p0))"));
        }

        /// <summary>
        /// M30 (h13, line 17): a window's start sent from the service's base, which neither the round trip, reading the text
        /// it wrote, nor the legacy run's forms, which hold no place, can see; the place form prints shifted and the
        /// translator's window with it. What it keeps is caught on the service, by the differential and by the printed
        /// place run as C6 runs a form (<c>CosmosDifferentialTests.APlantedWindowBaseIsCaught</c>).
        /// </summary>
        [Fact]
        public void M30PrintsTheWindowFromTheServiceBase()
        {
            var window = Rex.makeCall(org.apache.calcite.sql.fun.SqlStdOperatorTable.EQUALS,
                Rex.makeCall(org.apache.calcite.sql.fun.SqlStdOperatorTable.SUBSTRING, JsonValue("name", org.apache.calcite.sql.type.SqlTypeName.VARCHAR),
                    Rex.makeExactLiteral(new java.math.BigDecimal(2)), Rex.makeExactLiteral(new java.math.BigDecimal(3))),
                Rex.makeLiteral("abc"));
            var read = new CosmosPredicateLoader.Loading(Fields, Readings, CosmosImplementor.DefaultRootAlias).Read(window);
            var place = read.Computed.Last();
            string Print() => RenderingPrinter.Print(ServiceForm.CompareOf(CosmosServiceTest.Equal, place.Spelled!, JsonValues.Of("abc")), read.Places.ToDictionary(SqlValue.Spell), "c",
                new CosmosParameterList(), computed: new Dictionary<string, SqlValue.Call> { [place.Spelled!] = place }, spellings: ChosenSpellings.Of(read, RenderingSet.Production));

            var unplanted = Print();
            string planted;
            using (RenderingPrinterFaults.Plant(RenderingPrinterFault.M30))
                planted = Print();

            (unplanted, planted, Print()).Should().Be(("(SUBSTRING(c.name, (@p0 - 1), @p1) = @p2)", "(SUBSTRING(c.name, @p0, @p1) = @p2)", "(SUBSTRING(c.name, (@p0 - 1), @p1) = @p2)"));
        }

    }

}
