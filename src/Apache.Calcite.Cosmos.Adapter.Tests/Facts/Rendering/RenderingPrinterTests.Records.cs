using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Sql;
using Apache.Calcite.Cosmos.Adapter.Tests.EndToEnd;
using Apache.Calcite.Cosmos.Facts;
using Apache.Calcite.Cosmos.Facts.Rendering;
using Apache.Calcite.Cosmos.Facts.Saturation;

using Eggnog;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Facts.Rendering
{

    public sealed partial class RenderingPrinterTests
    {

        /// <summary>
        /// A form over a parameter's place as the printer is handed it (3B): the form, the paths and computed places its conjunct
        /// reads, the spelling S chose of each call, each parameter's slot as the conjunct's <c>RexDynamicParam</c> types it,
        /// whether the set is sent the stored spelling, and whether it is a residual's weakening; and where it came from.
        /// </summary>
        internal sealed record ParameterForm(string Name, ServiceForm Form, IReadOnlyDictionary<string, JsonDocumentPath> Paths, IReadOnlyDictionary<string, SqlValue.Call> Computed,
            Func<SqlValue.Call, long?>? Spellings, IReadOnlyDictionary<long, RenderingPrinter.Slot> Slots, bool Stored, bool Weakening);

        /// <summary>
        /// The forms over a parameter's place the printer is handed: each the differential's statements with parameters admit,
        /// planned with every conjunct S's as the switch will own them, under Production and the emulator's set, and each
        /// residual's weakening the printer writes; and the keyset seek, a guarded equality and a weakening written here, the
        /// guarded equality under the stored spelling too.
        /// </summary>
        internal static IReadOnlyList<ParameterForm> ParameterForms()
        {
            var forms = new List<ParameterForm>();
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
                    for (var i = 0; i < statement.Conjuncts.Count; i++)
                    {
                        var weakening = resolution.Forms.TryGetValue(i, out var form) == false;
                        if (weakening && (resolution.Weakenings.TryGetValue(i, out form) == false || statement.Prints(i, form!, resolution.Spellings, weakening: true) == false))
                            continue;

                        forms.Add(FormOf($"d{n:00}/{i} under {set}", statement, i, form!, resolution.Spellings, weakening ? null : resolution.Anchors, CosmosRendering.StoresSpelled(target), weakening));
                    }
                }
            }

            var seek = ServiceForm.JunctionOf(CosmosServiceTest.Or, [Against(CosmosServiceTest.Greater, T, 0, anchor: true),
                ServiceForm.JunctionOf(CosmosServiceTest.And, [Guard(1), Against(CosmosServiceTest.Equal, T, 1), Against(CosmosServiceTest.Greater, K, 2, anchor: true)])]);
            var guarded = ServiceForm.JunctionOf(CosmosServiceTest.And, [Guard(0), Against(CosmosServiceTest.Equal, T, 0)]);
            var weakened = ServiceForm.JunctionOf(CosmosServiceTest.Or, [ServiceForm.JunctionOf(CosmosServiceTest.And, [ServiceForm.TestOf(CosmosServiceTest.IsString, T),
                Against(CosmosServiceTest.NotEqual, T, 0)]), ServiceForm.TestOf(CosmosServiceTest.IsNumber, T)]);
            var number = ServiceForm.JunctionOf(CosmosServiceTest.And, [Guard(3), Against(CosmosServiceTest.Less, K, 3)]);
            var empty = new Dictionary<string, SqlValue.Call>();
            forms.Add(new("the seek", seek, ParameterPaths, empty, null, Slots, false, false));
            forms.Add(new("a guarded equality", guarded, ParameterPaths, empty, null, Slots, false, false));
            forms.Add(new("a guarded equality, stored", guarded, ParameterPaths, empty, null, Slots, true, false));
            forms.Add(new("a weakening", weakened, ParameterPaths, empty, null, Slots, false, true));
            forms.Add(new("a guarded number", number, ParameterPaths, empty, null, Slots, false, false));
            return forms;
        }

        /// <summary>
        /// A form S chose for a statement's conjunct, or its weakening, as <see cref="CosmosFilterStatement.Print"/> hands it
        /// to the printer: the paths the conjunct reads, an opaque term's among them, its computed places, the spelling S chose
        /// of each call, and each parameter's slot as the conjunct's own <c>RexDynamicParam</c> types it, an anchored one's
        /// left-out bands every class its anchor place holds none of.
        /// </summary>
        internal static ParameterForm FormOf(string name, CosmosFilterStatement statement, int conjunct, ServiceForm form, IReadOnlyDictionary<SqlValue.Call, long>? spellings,
            IReadOnlyDictionary<long, ValueSet<string>>? anchors, bool stored, bool weakening)
        {
            var read = statement.Statement.Conjuncts[conjunct];
            var opaque = read.Subterms.OfType<SqlPredicate.Opaque>().SelectMany(o => statement.Statement.Opaques.TryGetValue(o.Id, out var value) ? value.PathsRead : []);
            var slots = CosmosParameterSlots.In(statement.Conjuncts[conjunct]).ToDictionary(p => p.Key, p => new RenderingPrinter.Slot(p.Value, CosmosRendering.HoldsStrings(p.Value.TypeName?.getName() ?? "ANY"),
                anchors is not null && anchors.TryGetValue(p.Key, out var held) ? JsonCharacterBand.Any & ~JsonValues.ClassMask(held) : null));
            return new(name, form, read.Places.Concat(opaque).Distinct().ToDictionary(SqlValue.Spell), ComputedOf([read]),
                spellings is null ? null : call => spellings.TryGetValue(call, out var spelling) ? spelling : null, slots, stored, weakening);
        }

        /// <summary>
        /// What the printer's whole output for a form over a parameter's place gets wrong, against what the IR and S's form
        /// imply, or <c>null</c> (3B, line 17, spec §10.3): each value slot its conjunct's <c>RexDynamicParam</c> builds, with
        /// its held length, padding and type; each null test of a parameter its presence; each anchored ordering its bound, the
        /// lower for a greater-than and the upper for a less-than; under the stored spelling every value and bound named
        /// stored and no presence; where an anchored ordering stands, each comparison with a character parameter that
        /// <c>AND</c> and <c>OR</c> alone lead to recorded by its operator, its anchored leaf's left-out bands and weakened
        /// text, and the conjunct's recheck, each such comparison compared and everything else answered; and where a
        /// character parameter's value is compared outside an anchored ordering where <c>AND</c> and <c>OR</c> alone lead to
        /// it, or anywhere in a weakening, the conjunct recorded with <c>true</c> to send in its place, naming the value slot
        /// of each such comparison once and no other, and that recheck, one beneath a <c>NOT</c> or in a <c>CASE</c> answered
        /// in it, or none for a weakening. Written from the form alone, sharing nothing with the printer but its texts, which
        /// name what it bound.
        /// </summary>
        internal static string? Recorded(ParameterForm printed)
        {
            var parameters = new CosmosParameterList();
            string text;
            try
            {
                text = RenderingPrinter.Print(printed.Form, printed.Paths, Alias, parameters, printed.Stored, printed.Computed, printed.Spellings, printed.Slots, printed.Weakening);
            }
            catch (Exception e) when (e is ArgumentException or CosmosTranslationException)
            {
                return $"{printed.Name}: {printed.Form} printed nothing: {e.Message}";
            }

            var problems = new List<string>();
            var (leaves, presences) = (new List<(ServiceForm Form, long Ordinal, bool Anchor, bool Standing)>(), new List<long>());
            void Walk(ServiceForm f, bool standing)
            {
                switch (f.Kind)
                {
                    case ServiceFormKind.Test when PlaceSpellings.ParameterOf(f.Path) is (var ordinal, _):
                        presences.Add(ordinal);
                        break;
                    case ServiceFormKind.ComparePaths when PlaceSpellings.ParameterOf(f.Right) is (var ordinal, var anchor):
                        leaves.Add((f, ordinal, anchor, standing));
                        break;
                    case ServiceFormKind.And or ServiceFormKind.Or:
                        foreach (var member in f.Members)
                            Walk(member, standing);
                        break;
                    default:
                        foreach (var member in f.Members)
                            Walk(member, false);
                        break;
                }
            }

            Walk(printed.Form, true);
            static bool Lower(ServiceForm f) => f.Test is CosmosServiceTest.Greater or CosmosServiceTest.GreaterOrEqual;
            bool Strings(long ordinal) => printed.Slots[ordinal].Strings;

            // The slots: one value slot a leaf, as the conjunct's RexDynamicParam builds it whole; a bound beside each anchored
            // leaf; a presence each null test.
            var expected = leaves.Select(l => printed.Slots[l.Ordinal].Value)
                .Concat(leaves.Where(l => l.Anchor).Select(l => printed.Slots[l.Ordinal].Value with { Bound = Lower(l.Form) ? CosmosAnchorBound.Lower : CosmosAnchorBound.Upper }))
                .Concat(presences.Select(p => CosmosParameterSlots.Presence(checked((int)p)))).Select(v => v.ToString()).OrderBy(v => v, StringComparer.Ordinal).ToList();
            var bound = parameters.Parameters.Where(p => p.Value is CosmosDynamicValue).ToDictionary(p => p.Name, p => (CosmosDynamicValue)p.Value!);
            CosmosDynamicValue? At(string name) => bound.TryGetValue(name, out var value) ? value : null;
            if (bound.Values.Select(v => v.ToString()).OrderBy(v => v, StringComparer.Ordinal).SequenceEqual(expected) == false)
                problems.Add($"slots {string.Join(", ", bound.Values)} where the form implies {string.Join(", ", expected)}");

            // The stored spelling: every value and bound named, never a presence.
            var stored = printed.Stored ? bound.Where(b => b.Value.Presence == false).Select(b => b.Key).OrderBy(n => n, StringComparer.Ordinal).ToList() : [];
            if (parameters.Stored.OrderBy(n => n, StringComparer.Ordinal).SequenceEqual(stored) == false)
                problems.Add($"stored {string.Join(", ", parameters.Stored)} where the set implies {string.Join(", ", stored)}");

            // The recheck: each standing comparison with a character parameter compared, in the order written, and anything
            // else answered, its text the conjunct's.
            var compared = leaves.Where(l => l.Standing && Strings(l.Ordinal)).ToList();
            string? Tree(ServiceForm f, CosmosRecheck node, ref int next)
            {
                if (f.Kind is ServiceFormKind.And or ServiceFormKind.Or)
                {
                    if (node.Kind != (f.Kind == ServiceFormKind.And ? CosmosRecheckKind.All : CosmosRecheckKind.Any) || node.Operands.Count != f.Members.Count)
                        return $"{f} rechecked as {node.Kind} of {node.Operands.Count}";

                    for (var i = 0; i < f.Members.Count; i++)
                        if (Tree(f.Members[i], node.Operands[i], ref next) is { } wrong)
                            return wrong;

                    return null;
                }

                if (f.Kind == ServiceFormKind.ComparePaths && PlaceSpellings.ParameterOf(f.Right) is (var ordinal, _) && Strings(ordinal))
                    return node.Kind == CosmosRecheckKind.Comparison && node.Comparison == next++ ? null : $"{f} rechecked as {node.Kind} {node.Comparison}, where it is compared";

                return node.Kind == CosmosRecheckKind.Predicate && node.Expression is { Length: > 0 } answered && text.Contains(answered, StringComparison.Ordinal)
                    ? null : $"{f} rechecked as {node.Kind}, where the service's answer is read";
            }

            string? Comparisons(IReadOnlyList<CosmosOrderComparison> records, string whose)
            {
                if (records.Count != compared.Count)
                    return $"{whose} records {records.Count} comparisons where {compared.Count} stand";

                for (var k = 0; k < records.Count; k++)
                {
                    var (record, leaf) = (records[k], compared[k]);
                    var lower = Lower(leaf.Form);
                    var right = record.Operator == ServiceForm.OperatorOf(leaf.Form.Test) && record.Exact == $"({record.Expression} {record.Operator} {record.Parameter})"
                        && At(record.Parameter) is { Presence: false, Bound: CosmosAnchorBound.None } value && value == printed.Slots[leaf.Ordinal].Value
                        && (leaf.Anchor
                            ? record.Outside == printed.Slots[leaf.Ordinal].Outside && At(record.Bound)?.Bound == (lower ? CosmosAnchorBound.Lower : CosmosAnchorBound.Upper)
                                && record.Weakened == (lower ? $"({record.Expression} >= {record.Bound})" : $"({record.Expression} < {record.Bound})") && record.Guarded == $"IS_STRING({record.Expression})"
                            : record.Outside == JsonCharacterBand.None && record.Bound == record.Parameter && record.Weakened == record.Exact);
                    if (right == false)
                        return $"{whose} records {record} for {leaf.Form}";
                }

                return null;
            }

            var anchored = printed.Weakening == false && leaves.Any(l => l.Anchor && l.Standing && Strings(l.Ordinal));
            if (anchored)
            {
                var next = 0;
                if (Comparisons(parameters.Comparisons, "the program") is { } wrong)
                    problems.Add(wrong);
                else if (parameters.Rechecks.Count != 1)
                    problems.Add($"{parameters.Rechecks.Count} rechecks where one conjunct stands anchored");
                else if (Tree(printed.Form, parameters.Rechecks[0], ref next) is { } tree)
                    problems.Add("the program's " + tree);
            }
            else if (parameters.Comparisons.Count > 0 || parameters.Rechecks.Count > 0)
                problems.Add($"{parameters.Comparisons.Count} comparisons and {parameters.Rechecks.Count} rechecks where no anchored ordering stands");

            // The conjunct sent as true in place of a value no target can be sent: where a character value is compared outside
            // an anchored ordering where AND and OR alone lead to it, or anywhere in a weakening, naming each such comparison's
            // value slot once and no other, one beneath a NOT or in a CASE answered in the recheck where it was admitted, none
            // for a weakening. Each leaf's value slot is the one its text names: the value slots the text names, in written
            // order, are the leaves'.
            bool Drops((ServiceForm Form, long Ordinal, bool Anchor, bool Standing) l) => l.Anchor == false && Strings(l.Ordinal) && (l.Standing || printed.Weakening);
            var unsendable = leaves.Where(Drops).ToList();
            var written = Regex.Matches(text, @"@p\d+").Select(m => m.Value).Where(n => At(n) is { Presence: false, Bound: CosmosAnchorBound.None }).ToList();
            var dropped = written.Count == leaves.Count
                ? leaves.Zip(written, (l, name) => (Drops: Drops(l), Name: name)).Where(p => p.Drops).Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToList()
                : null;
            var entries = parameters.Fallbacks;
            if (unsendable.Count == 0)
            {
                if (entries.Count > 0)
                    problems.Add($"{entries.Count} fallbacks where the form implies none");
            }
            else if (entries.Count != 1)
                problems.Add($"{entries.Count} fallbacks where the form implies one");
            else
            {
                var entry = entries[0];
                if (entry.Text != text || entry.Replacement != RenderingPrinter.Replacement || dropped is null || entry.Slots.Distinct().Count() != entry.Slots.Count
                    || entry.Slots.OrderBy(s => s, StringComparer.Ordinal).SequenceEqual(dropped) == false)
                    problems.Add($"a fallback for {string.Join(", ", entry.Slots)} sending {entry.Replacement} in place of {entry.Text}, where its comparisons bound {string.Join(", ", dropped ?? [])}");
                else if (printed.Weakening)
                {
                    if (entry.Recheck is not null || entry.Comparisons.Count > 0)
                        problems.Add("a weakening's fallback carries a recheck, which Calcite's filter above makes");
                }
                else if (entry.Recheck is null)
                    problems.Add("an admitted conjunct's fallback carries no recheck");
                else
                {
                    var next = 0;
                    if ((Comparisons(entry.Comparisons, "the fallback") ?? Tree(printed.Form, entry.Recheck, ref next)) is { } wrong)
                        problems.Add("the fallback's " + wrong);
                }
            }

            return problems.Count == 0 ? null : $"{printed.Name}: {printed.Form} printed {text}: {string.Join("; ", problems)}";
        }

    }

}
