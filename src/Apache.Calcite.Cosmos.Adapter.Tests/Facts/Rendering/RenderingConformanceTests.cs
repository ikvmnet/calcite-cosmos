using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

using Apache.Calcite.Cosmos.Adapter.Client;
using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Sql;
using Apache.Calcite.Cosmos.Adapter.Tests.Facts.Saturation;
using Apache.Calcite.Cosmos.Facts;
using Apache.Calcite.Cosmos.Facts.Rendering;

using FluentAssertions;

using Xunit;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Facts.Rendering
{

    /// <summary>
    /// C6 (spec g15; line 4): every form S chose for a conjunct under the set the endpoint plans under (O1) over the pull
    /// request's run — <c>Emulator</c> on an emulator, <c>Production</c> on an account, which only the probe account's run
    /// asks (O6) — printed as production prints it, run as <c>WHERE</c>, <c>WHERE NOT</c> and projected, over one document
    /// per cell its bundle cut each of its paths into, and kept as <see cref="CosmosEval"/> says of that target.
    /// Service-gated, in a database of its own; <c>conformance.tsv</c> holds each form and what it was run over. A form
    /// over a path the service or the fixture sets itself — <c>id</c>, the partition key, <c>_ts</c> and the other system
    /// properties — cannot be run over the document drawn, and is listed apart; one whose documents the SDK refuses must
    /// hold a lone surrogate, which no service holds, and is listed too. A form reading a parameter (3B) is printed with
    /// the slots the statement that asked its bundle binds, as production prints it, and run once for each binding of its
    /// parameters to the values its bundle's cells set the parameter's place to and null, each read back as the service
    /// is sent it and kept as <see cref="CosmosEval"/> says of that.
    /// </summary>
    public sealed partial class RenderingConformanceTests(RenderingConformanceTests.Fixture service) : IClassFixture<RenderingConformanceTests.Fixture>
    {

        /// <summary>What a document written holds whatever was drawn for it: its id, the fixture's partition key, and the system's properties.</summary>
        static readonly string[] Set = ["$[\"id\"]", "$[\"pk\"]", "$[\"_ts\"]", "$[\"_etag\"]", "$[\"_rid\"]", "$[\"_self\"]", "$[\"_attachments\"]"];

        [Fact]
        public async Task EveryPrintedFormIsKeptAsCosmosEvalSays()
        {
            if (service.Container is null)
                Assert.Skip("This needs a service. " + service.Unavailable);
            var target = CosmosEvalServiceTests.Target;
            var set = target == RenderingTarget.Emulator ? RenderingSet.Emulator : RenderingSet.Production;

            var forms = Forms(set, Subset);
            // Listed in the report, each with why it was not run, so that g16's reader sees every form line 4 leaves out.
            var (wrong, rows, unwritten, documents, unread) = (new List<string>(), new List<object?[]>(), new List<string>(), 0, 0);
            foreach (var (form, _) in forms.Where(f => f.Form.Subforms.Any(s => s.Path is { } p && Set.Contains(p))))
                rows.Add([form.Text, null, null, "not run: a path the service or the fixture sets", null]);
            var apart = rows.Count;
            forms = [.. forms.Where(f => f.Form.Subforms.All(s => s.Path is not { } p || Set.Contains(p) == false))];

            var bindings = 0;
            foreach (var ((form, bundle), n) in forms.Select((f, n) => (f, n)))
            {
                // A computed place (h10), which the one reading gives S since the switch (h15), is printed as its call over
                // its operands, as implementation prints it, the documents drawn for the paths it reads; a parameter's place
                // is no path, and is bound.
                var computed = Computed(bundle);
                var spelled = form.Subforms.SelectMany(f => new[] { f.Path, f.Right }).OfType<string>().ToList();
                var ordinals = spelled.Select(PlaceSpellings.ParameterOf).OfType<(long Ordinal, bool Anchor)>().Select(p => p.Ordinal).Distinct().Order().ToList();
                var paths = spelled.Where(p => PlaceSpellings.ParameterOf(p) is null)
                    .SelectMany(p => computed.TryGetValue(p, out var call) ? call.PathsRead.Select(SqlValue.Spell) : [p]).Distinct().ToList();
                // A form reading a parameter is printed as production prints it under the set, its compared value slots
                // spelled where the set is sent the stored spelling, which the bind spells.
                var parameters = new CosmosParameterList();
                var text = RenderingPrinter.Print(form, paths.ToDictionary(p => p, CosmosEval.PathOf), "c", parameters, stored: ordinals.Count > 0 && CosmosRendering.StoresSpelled(set),
                    computed: computed, slots: ordinals.Count == 0 ? null : Slots(bundle, set));

                // One document per cell of each path, the form's other paths at their first cell's value.
                var cells = paths.ToDictionary(p => p, p => bundle.Cells!.Where(c => c.Path == p).Select(c => c.Witness).Distinct().ToList());
                var drawn = paths.SelectMany(p => cells[p].Select(w => paths.Select(q => q == p ? w : cells[q].FirstOrDefault()).ToList()))
                    .Select(values => RenderingDocumentSampler.Document(paths, [.. values.Select(PathCellTests.Decode)])).DistinctBy(Documents.Json).ToList();

                Dictionary<string, J.Obj> written;
                try
                {
                    written = await service.Write($"c6-{n}", drawn.Select(Documents.Json));
                }
                catch (Exception e) when (e is ArgumentException or InvalidOperationException or Microsoft.Azure.Cosmos.CosmosException)
                {
                    // A lone surrogate the SDK refuses to send is nothing the service could hold; anything else is a fault here.
                    rows.Add([form.Text, text, null, "not written: " + e.GetType().Name, null]);
                    if (drawn.Any(LoneSurrogate) == false)
                        wrong.Add($"{text}: not written, and no document drawn holds a lone surrogate: {e.Message.Split('\n')[0]}");
                    unwritten.Add(text);
                    continue;
                }

                documents += written.Count;
                foreach (var binding in Bindings(bundle, ordinals, parameters))
                {
                    // Each binding as the bind sends it, and the form read back from the text with those values, as the
                    // service reads what it is sent: a presence slot's null test the constant it is.
                    bindings++;
                    var shown = string.Join(", ", binding.OrderBy(b => b.Key).Select(b => $"?{b.Key}={b.Value ?? "null"}"));
                    var sent = ordinals.Count == 0 ? parameters.Parameters
                        : CosmosQueries.Bind(new CosmosQuery(text, parameters.Parameters, Stored: parameters.Stored),
                            new Bound(binding.ToDictionary(b => "?" + b.Key.ToString(CultureInfo.InvariantCulture), b => b.Value))).Parameters;
                    var judged = ordinals.Count == 0 ? form : ReadBack(text, parameters, sent, computed);
                    foreach (var (id, observed) in await service.Observe($"c6-{n}", text, sent))
                    {
                        // A computed place's value is the function rows' (CosmosEval.Place), which leave unread a cell no row
                        // keys: listed, and judged nowhere, as source A leaves it unmeasured.
                        var said = judged is null ? null : CosmosEval.On(judged, written[id], target, computed);
                        rows.Add([form.Text, ordinals.Count == 0 ? text : $"{text} with {shown}", Documents.Json(written[id]), observed, said]);
                        if (said is null && (judged is null || form.Subforms.Any(f => f.Path is { } p && computed.ContainsKey(p) || f.Right is { } r && computed.ContainsKey(r))))
                            unread++;
                        else if (said != observed)
                            wrong.Add($"{text}{(ordinals.Count == 0 ? "" : $" with {shown}")} over {Documents.Json(written[id])}: the service {observed}, CosmosEval {said?.ToString() ?? "nothing"}");
                    }
                }
            }

            RenderingReports.Tsv(RenderingReports.Folder(), "conformance.tsv", ["form", "printed", "document", "service", "cosmos eval"], rows);
            TestContext.Current.TestOutputHelper?.WriteLine($"{forms.Count} forms printed under {set}{(Subset ? " (the switch's subset)" : "")}, over {documents} documents ({unwritten.Count} forms not written, {apart} over a path the service sets listed apart), "
                + $"{forms.Count(f => f.Form.Subforms.Any(s => PlaceSpellings.ParameterOf(s.Path) is not null || PlaceSpellings.ParameterOf(s.Right) is not null))} reading a parameter, run under {bindings} bindings in all, "
                + $"{forms.Count(f => Computed(f.Bundle).Count > 0 && f.Form.Subforms.Any(s => s.Path is { } p && Computed(f.Bundle).ContainsKey(p) || s.Right is { } r && Computed(f.Bundle).ContainsKey(r)))} over a computed place, "
                + $"{unread} answers no function row reads; {service.Charged:F2} RU charged; {wrong.Count} divergences");
            forms.Should().NotBeEmpty();
            wrong.Should().BeEmpty();
        }

        /// <summary>
        /// The slot each parameter a bundle's forms may read is bound into, as production prints a form of the statement that
        /// asked the bundle (<c>CosmosFilterStatement.Print</c>): its conjuncts' own slots, whether its values are strings, and
        /// the bands an anchored one's anchor place leaves out, as that statement's admission read them.
        /// </summary>
        static IReadOnlyDictionary<long, RenderingPrinter.Slot> Slots(RenderingGenerateRun.Bundle bundle, RenderingSet set)
        {
            var statement = RenderingCheckRun.PerPullRequest.Value.Generated!.Asked.First(a => a.Bundle == bundle.Id).Statement;
            var anchors = statement.RenderingFor(set) is var (_, resolution) ? resolution.Anchors : null;
            return statement.Conjuncts.SelectMany(c => CosmosParameterSlots.In(c)).GroupBy(p => p.Key).ToDictionary(g => g.Key, g => new RenderingPrinter.Slot(g.First().Value,
                CosmosRendering.HoldsStrings(g.First().Value.TypeName?.getName() ?? "ANY"),
                anchors is not null && anchors.TryGetValue(g.Key, out var held) ? JsonCharacterBand.Any & ~Apache.Calcite.Cosmos.Facts.Saturation.JsonValues.ClassMask(held) : null));
        }

        /// <summary>
        /// Each binding of a form's parameters: one, binding none, for a form that reads none; otherwise each value the
        /// bundle's cells set a parameter's place or its anchor place to and each of line 35's witnesses of its type, as a
        /// value of the slot's type, null among them, but one no target can be sent, which the reader answers and line 35
        /// judges; every combination where they are few, and each value beside the others' first where they are not.
        /// </summary>
        static IEnumerable<IReadOnlyDictionary<long, object?>> Bindings(RenderingGenerateRun.Bundle bundle, IReadOnlyList<long> ordinals, CosmosParameterList parameters)
        {
            if (ordinals.Count == 0)
            {
                yield return new Dictionary<long, object?>();
                yield break;
            }

            var slots = parameters.Parameters.Select(p => p.Value).OfType<CosmosDynamicValue>().Where(v => v.Presence == false).GroupBy(v => (long)v.Ordinal).ToDictionary(g => g.Key, g => g.First());
            var each = ordinals.ToDictionary(o => o, o => bundle.Cells!.Where(c => c.Path == PlaceSpellings.Parameter(o) || c.Path == PlaceSpellings.Anchor(o))
                .Select(c => PathCellTests.Decode(c.Witness)).Select(w => ValueOf(w, slots[o])).Where(v => v.Kept).Select(v => v.Value)
                .Concat(WitnessesOf(slots[o])).Prepend(null)
                .Where(v => v is not string s || CosmosEncodable.Unencodable(s) is null)
                .DistinctBy(v => v is null ? "null" : v.GetType().Name + ":" + v).ToList());
            if (ordinals.Aggregate(1L, (n, o) => n * each[o].Count) <= MostBindings)
            {
                foreach (var combination in ordinals.Aggregate((IEnumerable<IReadOnlyList<object?>>)[[]], (all, o) => all.SelectMany(c => each[o].Select(v => (IReadOnlyList<object?>)[.. c, v]))))
                    yield return ordinals.Select((o, i) => (o, combination[i])).ToDictionary(p => p.o, p => p.Item2);
                yield break;
            }

            foreach (var o in ordinals)
                foreach (var value in each[o])
                    yield return ordinals.ToDictionary(p => p, p => p == o ? value : each[p][0]);
        }

        /// <summary>Line 35's witnesses of a slot's type, each a value of it as Calcite's own driver hands one through.</summary>
        static IEnumerable<object?> WitnessesOf(CosmosDynamicValue slot) => slot.TypeName?.getName() switch
        {
            "VARCHAR" or "CHAR" => RenderingSoundnessTests.TextWitnesses,
            "TINYINT" or "SMALLINT" or "INTEGER" or "BIGINT" => RenderingSoundnessTests.IntegerWitnesses.Select(v => v is long l ? java.lang.Long.valueOf(l) : null),
            "DOUBLE" or "FLOAT" => RenderingSoundnessTests.DoubleWitnesses.Select(v => v is double d ? java.lang.Double.valueOf(d) : null),
            "BOOLEAN" => RenderingSoundnessTests.BooleanWitnesses.Select(v => v is bool b ? java.lang.Boolean.valueOf(b) : null),
            _ => [],
        };

        /// <summary>The most bindings a form is run under before its parameters are bound one at a time.</summary>
        const long MostBindings = 64;

        /// <summary>A cell's value of a parameter as a value of its slot's type, as Calcite's own driver hands one through; none of another class.</summary>
        static (bool Kept, object? Value) ValueOf(J? witness, CosmosDynamicValue slot) => (witness, slot.TypeName?.getName()) switch
        {
            (J.Null, _) => (true, null),
            (J.Str s, "VARCHAR" or "CHAR") => (true, s.Value),
            (J.Num n, "TINYINT" or "SMALLINT" or "INTEGER" or "BIGINT") when n.Value == decimal.Truncate(n.Value) && n.Value >= long.MinValue && n.Value <= long.MaxValue
                => (true, java.lang.Long.valueOf((long)n.Value)),
            (J.Num n, "DOUBLE" or "FLOAT") => (true, java.lang.Double.valueOf(double.Parse(n.Value.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture))),
            (J.Bool b, "BOOLEAN") => (true, java.lang.Boolean.valueOf(b.Value)),
            _ => (false, null),
        };

        /// <summary>
        /// A printed text read back as the form the service answers with its parameters bound as they are sent, each presence
        /// slot's null test the constant it is; none where any of it is opaque.
        /// </summary>
        static ServiceForm? ReadBack(string text, CosmosParameterList printed, IReadOnlyList<CosmosParameter> sent, IReadOnlyDictionary<string, SqlValue.Call> computed)
        {
            // A value sent in the stored spelling is read as written, which is what the evaluation of the set's comparator
            // spells again (ServiceLeaf.Compare).
            var stored = printed.Stored.ToHashSet(StringComparer.Ordinal);
            var values = sent.Select(p => p.Value is string s && stored.Contains(p.Name) ? p with { Value = Apache.Calcite.Cosmos.Facts.EmulatorStoredText.WrittenOf(s) } : p).ToList();
            var presence = printed.Parameters.Where(p => p.Value is CosmosDynamicValue { Presence: true }).Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
            var substituted = Presence().Replace(text, m => presence.Contains(m.Groups[1].Value)
                ? values.First(p => p.Name == m.Groups[1].Value).Value is null ? "true" : "false"
                : m.Value);
            var read = CosmosSqlFormReader.Read(substituted, values, places: CosmosSqlFormReader.PlacesOf(computed.Values));
            return read.Form.Subforms.Any(f => f.Kind == ServiceFormKind.Opaque) ? null : read.Form;
        }

        [GeneratedRegex(@"IS_NULL\((@[A-Za-z0-9_]+)\)")]
        private static partial Regex Presence();

        /// <summary>A data context holding the values a statement's parameters are bound to, by name, as Calcite's own driver holds them.</summary>
        sealed class Bound(IReadOnlyDictionary<string, object?> values) : org.apache.calcite.DataContext
        {

            public org.apache.calcite.schema.SchemaPlus getRootSchema() => null!;

            public org.apache.calcite.adapter.java.JavaTypeFactory getTypeFactory() => null!;

            public org.apache.calcite.linq4j.QueryProvider getQueryProvider() => null!;

            public object? get(string name) => values.TryGetValue(name, out var value) ? value : null;

        }

        /// <summary>The computed places a bundle's roots read, each call by its spelling, which a form names it by.</summary>
        static Dictionary<string, SqlValue.Call> Computed(RenderingGenerateRun.Bundle bundle) =>
            bundle.Roots.SelectMany(r => r.Computed).Where(c => c.Spelled is not null).DistinctBy(c => c.Spelled).ToDictionary(c => c.Spelled!, StringComparer.Ordinal);

        /// <summary>
        /// Whether C6 runs the subset a probe-account run before a switch asks (spec §4.8), named by
        /// <c>COSMOS_CONFORMANCE_SUBSET=switch</c>, in place of every form of the pull request's run.
        /// </summary>
        internal static bool Subset => Environment.GetEnvironmentVariable("COSMOS_CONFORMANCE_SUBSET") == "switch";

        /// <summary>
        /// The forms a conjunct's best was under a set, each with the bundle that proved it: printed, they are what
        /// implementation sends. Every one of the pull request's run, or, for the subset, those of it that hold a string
        /// ordering, an affix, a type test or an element path, which production asks of S since the switch (h15).
        /// </summary>
        internal static List<(ServiceForm Form, RenderingGenerateRun.Bundle Bundle)> Forms(RenderingSet set, bool subset)
        {
            static bool Asked(ServiceForm f) => f.Kind is ServiceFormKind.Affix or ServiceFormKind.Test
                || f.Kind == ServiceFormKind.Compare && f.Test is not (CosmosServiceTest.Equal or CosmosServiceTest.NotEqual) && f.Literal is { } l && Apache.Calcite.Cosmos.Facts.Saturation.JsonValues.IsString(l)
                || f.Path is { } p && p.Contains("][", StringComparison.Ordinal) && char.IsDigit(p[p.LastIndexOf('[') + 1]);

            var generated = RenderingCheckRun.PerPullRequest.Value.Generated!;
            return [.. generated.Bundles.Where(b => b.Set == set && b.Cells is not null)
                .SelectMany(b => b.Roots.Where(r => r is not SqlPredicate.And && b.Answers[r.Digest] is { Kind: RenderingVerdictKind.Proven, Best: not null })
                    .Select(r => (Form: b.Answers[r.Digest].Best!, Bundle: b)))
                .Where(f => subset == false || f.Form.Subforms.Any(Asked))
                .DistinctBy(f => f.Form.Text).OrderBy(f => f.Form.Text, StringComparer.Ordinal)];
        }

        /// <summary>Whether a document holds a string with a lone surrogate anywhere: what the SDK will not send.</summary>
        static bool LoneSurrogate(J value) => value switch
        {
            J.Str s => s.Value.Where((c, i) => char.IsHighSurrogate(c) && (i + 1 == s.Value.Length || char.IsLowSurrogate(s.Value[i + 1]) == false)
                || char.IsLowSurrogate(c) && (i == 0 || char.IsHighSurrogate(s.Value[i - 1]) == false)).Any(),
            J.Obj o => o.Properties.Keys.Any(k => LoneSurrogate(new J.Str(k))) || o.Properties.Values.Any(LoneSurrogate),
            J.Arr a => a.Elements.Any(LoneSurrogate),
            _ => false,
        };

        /// <summary>A database of C6's own.</summary>
        public sealed class Fixture() : CosmosEvalServiceTests.Fixture("conformance");

    }

}
