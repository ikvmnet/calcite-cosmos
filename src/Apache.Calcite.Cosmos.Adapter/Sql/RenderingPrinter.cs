using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

using Apache.Calcite.Cosmos.Facts;
using Apache.Calcite.Cosmos.Facts.Rendering;
using Apache.Calcite.Cosmos.Facts.Saturation;

namespace Apache.Calcite.Cosmos.Adapter.Sql
{

    /// <summary>
    /// Writes a form S chose as the Cosmos SQL text sent (spec g13): writing code, which decides nothing about a document,
    /// held by the round trip with the reader, the parameter types against the translator's and M12–M16.
    /// </summary>
    /// <remarks>
    /// <para>
    /// In the translator's spelling, so a form S chose as the translator wrote it prints the translator's text: a
    /// <c>NOT</c> over a test bare, as its guards write <c>NOT IS_NULL(p)</c>, and over anything else in parentheses, as
    /// <c>WriteNot</c> does; every literal bound through <see cref="CosmosParameterList.Add"/> as the translator binds
    /// Calcite's exact literals (<see cref="CosmosRexLiterals.TryGetExactNumberValue"/>). What the form cannot say, the
    /// type Calcite gave a literal: <c>DESIGN.md</c>, <i>The printer</i>.
    /// </para>
    /// <para>
    /// <b>A parameter</b> (3B, <c>DESIGN.md</c>, <i>The printer writes a parameter</i>) is read on a comparison's right side,
    /// bound as a value slot of its own built whole for its leaf, and by a null test, bound as its presence; an anchored
    /// ordering binds its bound beside it and is recorded for the reader with the bands S's anchor place left out, and a
    /// conjunct holding one is recorded as the reader rechecks it; and a conjunct a value no target is sent would otherwise
    /// fail is recorded with what is sent in its place (<see cref="CosmosSlotFallback"/>). A parameter read anywhere else,
    /// and an anchored spelling anywhere but an ordering's right side that <c>AND</c> and <c>OR</c> alone lead to, are no form
    /// the printer writes: refused, which <c>CosmosFilterStatement.Prints</c> reads as legality.
    /// </para>
    /// </remarks>
    internal static class RenderingPrinter
    {

        /// <summary>
        /// A parameter a form may read (3B): the value slot a leaf comparing it binds, as <see cref="CosmosParameterSlots"/>
        /// builds it from the conjunct's own <c>RexDynamicParam</c>; whether its values are strings, as S's type kinds say,
        /// a comparison with one being the reader's to make in process where its value cannot be sent; and the bands its
        /// anchor place leaves out, read from S's answer, where S wrote one.
        /// </summary>
        internal readonly record struct Slot(CosmosDynamicValue Value, bool Strings, JsonCharacterBand? Outside);

        /// <summary>
        /// The text sent in place of a conjunct whose value no target can be sent: <c>true</c>, as the printer writes the
        /// constant, which keeps every document.
        /// </summary>
        internal const string Replacement = "true";

        /// <summary>Prints a form S chose, binding its literals into the list in the order the text names them.</summary>
        /// <param name="form">The form; never an opaque one, which only the check reader and the sentinels make.</param>
        /// <param name="paths">Each path the form reads, by its spelling, as the conjunct's IR reads it.</param>
        /// <param name="rootAlias">The alias the statement reads the document under.</param>
        /// <param name="parameters">The list the literals are bound into.</param>
        /// <param name="stored">Whether S derived that the statement's set is sent the spelling its target stores
        /// (<see cref="Metadata.CosmosRendering.StoresSpelled(RenderingSet)"/>, <c>RenderingTheory.Sends</c>): then each
        /// literal, every one a compared value, is bound in that spelling, the writer's (<see cref="EmulatorStoredText.Of"/>),
        /// which is what S's leaf compares there (<c>ServiceLeaf.Compare</c>), and each compared parameter's slot is spelled
        /// so when it is bound (<see cref="CosmosParameterList.Stored"/>). A member's name is written as it is: whether a
        /// place may be written is S's, which proposes no form over one naming a band the set respells
        /// (<c>RenderingTheory.Writable</c>).</param>
        /// <param name="computed">Each computed place the form reads (h10), its call by its spelling.</param>
        /// <param name="spellings">
        /// The spelling S chose of each such call (<see cref="RenderingBundle.SpellingOf"/>), which it is printed in; a call S
        /// chose none of is printed in the one every call of its function takes.
        /// </param>
        /// <param name="slots">Each parameter the form may read, by its ordinal (3B); none where the conjunct holds none.</param>
        /// <param name="weakening">Whether the form is a residual conjunct's weakening, which Calcite's own filter above
        /// rechecks, rather than one S admitted.</param>
        /// <exception cref="ArgumentException">The form is opaque, reads a path <paramref name="paths"/> does not name, or reads
        /// a parameter where the printer writes none.</exception>
        /// <exception cref="CosmosTranslationException">A literal no value the service can be sent compares as, or holding a lone surrogate.</exception>
        public static string Print(ServiceForm form, IReadOnlyDictionary<string, JsonDocumentPath> paths, string rootAlias, CosmosParameterList parameters, bool stored = false,
            IReadOnlyDictionary<string, SqlValue.Call>? computed = null, Func<SqlValue.Call, long?>? spellings = null, IReadOnlyDictionary<long, Slot>? slots = null,
            bool weakening = false)
        {
            object? Bound(string literal) => stored && ValueOf(literal) is string text ? EmulatorStoredText.Of(text) : ValueOf(literal);

            var builder = new StringBuilder();

            void Path(string spelled)
            {
                if (PlaceSpellings.ParameterOf(spelled) is not null)
                    throw new ArgumentException($"The form reads {spelled}, a parameter's value, elsewhere than on a comparison's right side or in a null test.", nameof(form));

                // A computed place (h10) is its service call over its operands, each literal bound by the slot rule.
                if (computed is not null && computed.TryGetValue(spelled, out var call))
                {
                    builder.Append(Place(call) ?? throw new ArgumentException($"The form reads {spelled}, which has no service spelling.", nameof(computed)));
                    return;
                }

                if (paths.TryGetValue(spelled, out var path) == false)
                    throw new ArgumentException($"The form reads {spelled}, which the statement does not name.", nameof(paths));

                builder.Append(rootAlias);
                foreach (var segment in path.Segments)
                    switch (segment)
                    {
                        case string name:
                            CosmosSql.WritePropertyAccess(builder, RenderingPrinterFaults.Has(RenderingPrinterFault.M16) ? Misspelled(name) : name);
                            break;
                        case long index:
                            builder.Append('[').Append(index.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(']');
                            break;
                        default:
                            // The element a traversal yields, which only the correlate rule's question reads: a defect here.
                            throw new InvalidOperationException($"The form reads {spelled}, the element a traversal yields, which a request cannot address: only the correlate rule's question binds one.");
                    }
            }

            string? Place(SqlValue.Call call) => CosmosFunctionSpellings.Spell(call, operand =>
            {
                switch (operand)
                {
                    case SqlValue.Call { Spelled: { } inner } nested when computed!.ContainsKey(inner):
                        return Place(nested);
                    case SqlValue.Literal literal:
                        return parameters.Add(Bound(literal.Value));
                    case var _ when operand.PathRead is JsonDocumentPath read && paths.ContainsKey(SqlValue.Spell(read)):
                        var at = builder.Length;
                        Path(SqlValue.Spell(read));
                        var text = builder.ToString(at, builder.Length - at);
                        builder.Length = at;
                        return text;
                    default:
                        return null;
                }
            }, spellings?.Invoke(call));

            void Compare(ServiceForm compare, bool parenthesised)
            {
                builder.Append(parenthesised ? "(" : "");
                Path(compare.Path!);
                builder.Append(' ').Append(ServiceForm.OperatorOf(compare.Test)).Append(' ').Append(parameters.Add(Bound(compare.Literal!)));
                builder.Append(parenthesised ? ")" : "");
            }

            // The comparisons of the form the reader makes in process, in the order written; the value slots a value no target
            // is sent fails the conjunct by, but an anchored leaf's; the first value slot written, which M38b names in their
            // place; whether an anchored leaf was written; and whether a comparison with a character parameter stands where no
            // recheck reaches.
            var compared = new List<CosmosOrderComparison>();
            var unsendable = new List<string>();
            string? firstValue = null;
            var (anchored, unreached) = (false, false);

            Slot SlotFor(long ordinal, string spelled) => slots is not null && slots.TryGetValue(ordinal, out var slot) ? slot
                : throw new ArgumentException($"The form reads {spelled}, a parameter the conjunct holds none of.", nameof(slots));

            // A comparison with a parameter: its value slot, and an anchored ordering's bound beside it, each a parameter of
            // its own; the reader's to make where its values are strings and AND and OR alone lead to it.
            CosmosRecheck? CompareParameter(ServiceForm compare, long ordinal, bool anchor, bool standing)
            {
                var slot = SlotFor(ordinal, compare.Right!);
                var op = ServiceForm.OperatorOf(compare.Test);
                var start = builder.Length;
                builder.Append('(');
                var at = builder.Length;
                Path(compare.Path!);
                var expression = builder.ToString(at, builder.Length - at);
                builder.Append(' ').Append(op).Append(' ');

                var value = parameters.Add(RenderingPrinterFaults.Has(RenderingPrinterFault.M34) ? slot.Value with { Length = null, Padded = false } : slot.Value);
                firstValue ??= value;
                if (stored && RenderingPrinterFaults.Has(RenderingPrinterFault.M35) == false)
                    parameters.Spell(value);

                var (bound, lower) = (value, (compare.Test is CosmosServiceTest.Greater or CosmosServiceTest.GreaterOrEqual) ^ RenderingPrinterFaults.Has(RenderingPrinterFault.M37));
                if (anchor)
                {
                    // The lemma bounds an ordering of a string alone, which the reader rechecks only where AND and OR alone
                    // lead to it, and the bands it leaves out are S's anchor place's.
                    if (compare.Test is not (CosmosServiceTest.Less or CosmosServiceTest.LessOrEqual or CosmosServiceTest.Greater or CosmosServiceTest.GreaterOrEqual) || slot.Strings == false)
                        throw new ArgumentException($"{compare} reads an anchor where only an ordering of a string has a bound.", nameof(form));
                    if (standing == false || weakening)
                        throw new ArgumentException($"{compare} reads an anchor where the reader rechecks no row.", nameof(form));
                    if (slot.Outside is null)
                        throw new ArgumentException($"{compare} reads an anchor S wrote no anchor place of.", nameof(slots));

                    bound = parameters.Add(slot.Value with { Bound = lower ? CosmosAnchorBound.Lower : CosmosAnchorBound.Upper });
                    if (stored)
                        parameters.Spell(bound);
                }

                builder.Append(value).Append(')');
                if (slot.Strings == false)
                    return null;

                if (anchor == false)
                    unsendable.Add(value);
                if (standing == false)
                {
                    unreached = true;
                    return null;
                }

                var exact = builder.ToString(start, builder.Length - start);
                compared.Add(anchor
                    ? new(value, bound, op, Metadata.CosmosOrderAnchor.None, slot.Outside!.Value, expression, exact,
                        lower ? $"({expression} >= {bound})" : $"({expression} < {bound})", $"IS_STRING({expression})")
                    : new(value, value, op, Metadata.CosmosOrderAnchor.None, JsonCharacterBand.None, expression, exact, exact, exact));
                anchored |= anchor;
                return anchor && RenderingPrinterFaults.Has(RenderingPrinterFault.M36) ? null : CosmosRecheck.Compared(compared.Count - 1);
            }

            // Writes a form, and returns it as the reader rechecks it where AND and OR alone lead to it: a junction its
            // members, a comparison the reader makes itself, and anything else the service's answer as written.
            CosmosRecheck Write(ServiceForm f, bool bare = false, bool standing = true)
            {
                var start = builder.Length;
                CosmosRecheck? node = null;
                switch (f.Kind)
                {
                    case ServiceFormKind.Test when PlaceSpellings.ParameterOf(f.Path) is (var ordinal, _):
                        // A parameter's null test reads whether it holds a value, the presence slot, never the value.
                        if (f.Test != CosmosServiceTest.IsNull)
                            throw new ArgumentException($"{f} tests a parameter's value, which no form sends.", nameof(form));

                        var guarded = SlotFor(ordinal, f.Path!);
                        builder.Append(ServiceForm.NameOf(f.Test)).Append('(')
                            .Append(parameters.Add(RenderingPrinterFaults.Has(RenderingPrinterFault.M35) ? guarded.Value : CosmosParameterSlots.Presence(checked((int)ordinal)))).Append(')');
                        break;
                    case ServiceFormKind.Test:
                        builder.Append(ServiceForm.NameOf(f.Test)).Append('(');
                        Path(f.Path!);
                        builder.Append(')');
                        break;
                    case ServiceFormKind.Compare:
                        Compare(f, parenthesised: true);
                        break;
                    case ServiceFormKind.ComparePaths when PlaceSpellings.ParameterOf(f.Right) is (var ordinal, var anchor):
                        node = CompareParameter(f, ordinal, anchor, standing);
                        break;
                    case ServiceFormKind.ComparePaths:
                        // Two readings (h11): the right side a path as the left is, no literal bound.
                        builder.Append('(');
                        Path(f.Path!);
                        builder.Append(' ').Append(ServiceForm.OperatorOf(f.Test)).Append(' ');
                        Path(f.Right!);
                        builder.Append(')');
                        break;
                    case ServiceFormKind.In:
                        builder.Append('(');
                        Path(f.Path!);
                        builder.Append(" IN (").Append(string.Join(", ", Rotated([.. f.Literals]).Select(l => parameters.Add(Bound(l))))).Append("))");
                        break;
                    case ServiceFormKind.Affix when f.Test == CosmosServiceTest.Like:
                        // LIKE as the translator writes it, the pattern a parameter.
                        builder.Append('(');
                        Path(f.Path!);
                        builder.Append(" LIKE ").Append(parameters.Add(Bound(f.Literal!))).Append(')');
                        break;
                    case ServiceFormKind.Affix:
                        // An affix, case sensitive, with no third operand, as the translator writes one (h07).
                        builder.Append(ServiceForm.NameOf(f.Test)).Append('(');
                        Path(f.Path!);
                        builder.Append(", ").Append(parameters.Add(Bound(f.Literal!))).Append(')');
                        break;
                    case ServiceFormKind.Bare:
                        Path(f.Path!);
                        break;
                    case ServiceFormKind.Constant:
                        builder.Append(f.Literal == JsonValues.Of(true) ? "true" : "false");
                        break;
                    case ServiceFormKind.Not when f.Members[0].Kind == ServiceFormKind.Test:
                        builder.Append("NOT ");
                        Write(f.Members[0], standing: false);
                        break;
                    case ServiceFormKind.Not:
                        builder.Append("(NOT ");
                        if (f.Members[0].Kind == ServiceFormKind.Compare && RenderingPrinterFaults.Has(RenderingPrinterFault.M14))
                            Compare(f.Members[0], parenthesised: false);
                        else
                            Write(f.Members[0], standing: false);
                        builder.Append(')');
                        break;
                    case ServiceFormKind.Choose:
                        builder.Append('(');
                        Write(f.Members[0], standing: false);
                        builder.Append(" ? ");
                        Write(f.Members[1], standing: false);
                        builder.Append(" : ");
                        Write(f.Members[2], standing: false);
                        builder.Append(')');
                        break;
                    case ServiceFormKind.And or ServiceFormKind.Or:
                        // Each member in the form's order, but a parameter's null test bound after the members it stands
                        // beside, as the translator binds its guard after the comparison it guards.
                        var members = MembersOf(f);
                        var (texts, nodes) = (new string[members.Count], new CosmosRecheck[members.Count]);
                        foreach (var i in Enumerable.Range(0, members.Count).OrderBy(i => TestsAParameter(members[i]) ? 1 : 0))
                        {
                            var at = builder.Length;
                            nodes[i] = Write(members[i], f.Kind == ServiceFormKind.And && members[i].Kind == ServiceFormKind.Or && RenderingPrinterFaults.Has(RenderingPrinterFault.M12), standing);
                            texts[i] = builder.ToString(at, builder.Length - at);
                            builder.Length = at;
                        }

                        builder.Append(bare ? "" : "(");
                        for (var i = 0; i < members.Count; i++)
                            builder.Append(i == 0 ? "" : f.Kind == ServiceFormKind.And ? " AND " : " OR ").Append(texts[i]);
                        builder.Append(bare ? "" : ")");
                        node = CosmosRecheck.Of(f.Kind == ServiceFormKind.And, RenderingPrinterFaults.Has(RenderingPrinterFault.M36b) ? [.. nodes.Where(n => n.Kind != CosmosRecheckKind.Predicate)]
                            : RenderingPrinterFaults.Has(RenderingPrinterFault.M36c) ? [.. nodes.Select(n => n.Kind == CosmosRecheckKind.Predicate ? CosmosRecheck.Compared(Math.Max(0, compared.Count - 1)) : n)] : nodes);
                        break;
                    default:
                        throw new ArgumentException("An opaque form is the check reader's, or a sentinel no rule lifts: never one S sends.", nameof(form));
                }

                return node ?? CosmosRecheck.Answered(builder.ToString(start, builder.Length - start));
            }

            var tree = Write(form);
            var text = builder.ToString();

            // A conjunct holding an anchored leaf is rechecked whole by the reader where a value is no anchor, its comparisons
            // among the statement's (CosmosOrderComparison); one naming a character parameter's value slot otherwise is sent
            // as true where that value cannot be, rechecked by the reader where S admitted it and AND and OR alone lead to
            // each such comparison, and by Calcite's filter above where it is a weakening (CosmosSlotFallback).
            if (anchored)
            {
                var first = parameters.Comparisons.Count;
                foreach (var comparison in compared)
                    parameters.Recheck(comparison);

                parameters.Recheck(Shifted(tree, first));
            }

            if (unsendable.Count > 0 && (weakening || unreached == false))
            {
                var dropped = RenderingPrinterFaults.Has(RenderingPrinterFault.M38b) ? [.. unsendable.Select(_ => firstValue!)] : unsendable;
                parameters.Fallback(weakening || RenderingPrinterFaults.Has(RenderingPrinterFault.M38) ? new(text, dropped, Replacement, null, []) : new(text, dropped, Replacement, tree, compared));
            }

            return text;
        }

        /// <summary>Whether a form is a parameter's null test, or its negation: a guard, which reads the presence slot alone.</summary>
        static bool TestsAParameter(ServiceForm form) => form.Kind switch
        {
            ServiceFormKind.Test => PlaceSpellings.ParameterOf(form.Path) is not null,
            ServiceFormKind.Not => TestsAParameter(form.Members[0]),
            _ => false,
        };

        /// <summary>A recheck naming its comparisons by their place among the statement's, from their place among the conjunct's.</summary>
        static CosmosRecheck Shifted(CosmosRecheck node, int first) => node.Kind switch
        {
            CosmosRecheckKind.Comparison => CosmosRecheck.Compared(node.Comparison + first),
            CosmosRecheckKind.All or CosmosRecheckKind.Any => CosmosRecheck.Of(node.Kind == CosmosRecheckKind.All, [.. node.Operands.Select(o => Shifted(o, first))]),
            _ => node,
        };

        /// <summary>
        /// The value a literal is bound as: text, a boolean, null; one held approximately as its double; and an exact number
        /// as the translator binds Calcite's exact literal of it, by its own rule (<see cref="CosmosRexLiterals.TryGetExactNumberValue"/>).
        /// </summary>
        static object? ValueOf(string literal)
        {
            switch (JsonValues.TypeOf(literal))
            {
                case JsonValues.StringType:
                    return JsonValues.StringOf(literal);
                case JsonValues.BooleanType:
                    return literal == JsonValues.Of(true);
                case JsonValues.NullType:
                    return null;
            }

            if (JsonValues.ApproximateOf(literal) is { } approximate)
                return approximate;

            return JsonValues.TryNumberOf(literal, out var number) && CosmosRexLiterals.TryGetExactNumberValue(new java.math.BigDecimal(number.ToString(CultureInfo.InvariantCulture))) is { } exact
                ? exact : throw new CosmosTranslationException($"No value the service can be sent compares there as the number {literal}.");
        }

        /// <summary>A junction's members as written: its last left out under M13, and its comparisons' literals rotated under M15.</summary>
        static IReadOnlyList<ServiceForm> MembersOf(ServiceForm junction)
        {
            if (RenderingPrinterFaults.Armed == false)
                return junction.Members;

            var members = junction.Members.ToList();
            if (RenderingPrinterFaults.Has(RenderingPrinterFault.M13))
                members.RemoveAt(members.Count - 1);

            var compared = Enumerable.Range(0, members.Count).Where(i => members[i].Kind == ServiceFormKind.Compare).ToList();
            var literals = Rotated([.. compared.Select(i => members[i].Literal!)]);
            for (var k = 0; k < compared.Count; k++)
                members[compared[k]] = ServiceForm.CompareOf(members[compared[k]].Test, members[compared[k]].Path!, literals[k]);

            return members;
        }

        /// <summary>Literals in written order, or under M15 each its neighbour's.</summary>
        static IReadOnlyList<string> Rotated(IReadOnlyList<string> literals) =>
            RenderingPrinterFaults.Has(RenderingPrinterFault.M15) && literals.Count > 1 ? [.. literals.Skip(1), literals[0]] : literals;

        /// <summary>M16's name: its first letter's case flipped.</summary>
        static string Misspelled(string name) => name.Length == 0 || char.IsLetter(name[0]) == false ? name
            : (char.IsUpper(name[0]) ? char.ToLowerInvariant(name[0]) : char.ToUpperInvariant(name[0])) + name[1..];

    }

}
