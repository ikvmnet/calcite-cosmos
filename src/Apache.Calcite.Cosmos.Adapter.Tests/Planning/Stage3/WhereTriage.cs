using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Sql;
using Apache.Calcite.Cosmos.Adapter.Tests.Facts.Rendering;
using Apache.Calcite.Cosmos.Facts;
using Apache.Calcite.Cosmos.Facts.Rendering;
using Apache.Calcite.Cosmos.Facts.Saturation;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Planning.Stage3
{

    /// <summary>
    /// Branch-only, deleted at b16: 3B's triage of row C2 (the build brief's §6, the spec's §10.5), restored from 3A's
    /// (<c>504d52bb^</c>). Each push the translator wrote for a conjunct holding a parameter is asked of S as S reads it: in
    /// check mode, the translator's text, read by <see cref="CosmosSqlFormReader"/> with each run-time slot read as its
    /// parameter's place, claimed for the conjunct at <c>Pos</c> and, beneath a <c>NOT</c>, at <c>Neg</c>, under the push's
    /// own set and run to <see cref="RenderingCheckRun.CheckLimit"/>; an anchored push (one that recorded an anchored
    /// comparison) claimed against the anchored root as well, each anchored comparison's slot read over its parameter's
    /// anchor place; and in generate mode, whether S finds a form of its own for the conjunct or its anchored root, both
    /// written in one bundle as the statement's rendering writes them. Imported from the statement's root, as the check run
    /// imports a sent <c>WHERE</c>. It runs after b11, with <c>COSMOS_CENSUS_TRIAGE=1</c>.
    /// </summary>
    internal static class WhereTriage
    {

        /// <summary>One S a process, production's.</summary>
        static readonly RenderingGraph Graph = new(() => ProbeRows.Measured);

        static readonly ConcurrentDictionary<string, Verdicts> Memo = new();

        /// <summary>
        /// What S says of one push under a set: the IR it reads, the claim's verdict at <c>Pos</c> and <c>Neg</c>, the claim's
        /// verdict at <c>Pos</c> over the anchored root (or why none was asked), the least refutation at <c>Pos</c>, generate
        /// mode's answer and form, the form the text was read as, the reason S gave, whether the claim's agreement at
        /// <c>Pos</c> is vacuous, and whether S read a test in the IR whose body raises over its reading; beside them the text
        /// as the anchored root reads it and the refutation there, generate mode's answer and form over the anchored root,
        /// whether each of generate mode's forms is one the statement sends (proven and printed, and over the anchored root
        /// its anchored comparisons standing where the reader rechecks them), and the least refutation at <c>Neg</c>.
        /// </summary>
        internal sealed record Verdicts(string Ir, string Pos, string Neg, string AnchoredPos, string Refutation, string Best, string BestForm, string Claimed, string Reason,
            bool Vacuous = false, bool Raises = false, string AnchoredClaimed = "", string AnchoredRefutation = "", string AnchoredBest = "", string AnchoredBestForm = "",
            bool BestSent = false, bool AnchoredSent = false, string NegRefutation = "");

        const string Proven = nameof(RenderingVerdictKind.Proven), Refuted = nameof(RenderingVerdictKind.Refuted);

        /// <summary>
        /// A push's triage class and its reason (the build brief's §6): <i>Proven</i>, where S's own form is one the statement
        /// sends, exact over the conjunct or anchored over its anchored root, as the switch will read it; a decline the
        /// spec's §8.3 names, by item, its kind read off <see cref="OwnerDecisions"/> (a correctness fix, the emulator's
        /// smallest sound rule, or request units alone), a correctness fix's text refuted naming the cause; a group the brief
        /// lists apart, the translator's through 3B; <i>refuted</i> where S refutes the text and no correctness fix names
        /// it, until reproduced, when it is <i>shown wrong</i> or a <i>false refutation</i>; and otherwise <i>Unproven
        /// closable</i>, a text S proves in check mode though generate mode finds no form among them.
        /// </summary>
        internal static (string Class, string Reason) Class(TranslatorCensus.Push push)
        {
            if (push.Position != "where" || push.Row != TranslatorCensus.Row.Id)
                return ("", "");

            if (TranslatorCensus.Apart.All.Contains(push.Class))
                return (ListedApart, push.Class);

            if (push.Own is not { } own)
                return ("not triaged", push.Source == "u" ? "a translator test's push: no plan, no statement" : "the triage has not run");

            if (own.Best == "Failed" || own.Pos == "Failed")
                return ("failure", own.Reason);

            var text = own.Pos == Proven ? "the text proven" : "the text " + own.Pos;
            if (own.BestSent)
                return ("Proven", "exact: S's own form; " + text);

            if (own.AnchoredSent)
                return ("Proven", "anchored: S's own form over the anchored root; " + text + (own.AnchoredPos is Proven ? ", and proven over the anchored root" : ", over the anchored root " + own.AnchoredPos));

            var item = OwnerDecisions.Of(push);
            if (own.Pos == Refuted || own.AnchoredPos == Refuted)
            {
                var refutation = own.Pos == Refuted ? own.Refutation : "over the anchored root " + own.AnchoredRefutation;
                return item is { Kind: OwnerDecisions.CorrectnessFix }
                    ? (item.Kind, $"{item.Cited}: {item.Name}; {item.Cause}; the text refuted at {refutation}")
                    : ("refuted", refutation);
            }

            if (own.Pos == Proven && own.Vacuous == false && own.Raises == false || own.AnchoredPos == Proven)
                return (Closable, (own.Pos == Proven ? "the text proven" : "the text proven over the anchored root") + ", but generate mode finds no form the statement sends: "
                    + $"plain {own.Best}{(own.Best == Proven ? " (not printed)" : "")}, anchored {(own.AnchoredBest is "" ? "none" : own.AnchoredBest)}");

            if (item is not null)
                return (item.Kind, $"{item.Cited}: {item.Name}; {item.Cause}");

            return (Closable, "Unproven, and no §8.3 item names it");
        }

        internal const string Closable = "Unproven closable", ListedApart = "listed apart";

        /// <summary>
        /// The classes line 6 reads, worst first: a unit is classed by its occurrence that ranks first here, and an untriaged
        /// occurrence (a translator test's, which has no statement) ranks after every triaged one.
        /// </summary>
        static readonly string[] Ranks =
            ["failure", "shown wrong", "false refutation", "refuted", Closable, OwnerDecisions.CorrectnessFix, OwnerDecisions.EmulatorRule, OwnerDecisions.RequestUnits,
                OwnerDecisions.Kept, ListedApart, "Proven", "not triaged", ""];

        static int Rank(string cls) => Array.IndexOf(Ranks, cls) is var i and >= 0 ? i : Ranks.Length;

        /// <summary>Whether line 6 passes a push of a class: Proven, or one of the three declines the spec names.</summary>
        static bool Passes(string cls) => cls is "Proven" or OwnerDecisions.CorrectnessFix or OwnerDecisions.EmulatorRule or OwnerDecisions.RequestUnits;

        /// <summary>
        /// The occurrence a unit is classed by. The census's unit is a written text, and two statements may write one text
        /// over two readings S judges apart (a <c>TINYINT</c> and an <c>INTEGER</c> reading of one path, say), so a unit is
        /// classed by its occurrence that ranks worst for line 6, never by whichever was walked first.
        /// </summary>
        internal static TranslatorCensus.Push Judged(IEnumerable<TranslatorCensus.Push> occurrences) => occurrences.OrderBy(p => Rank(Class(p).Class)).First();

        /// <summary>Each class a unit's occurrences take, with the IR S read for it and how many occurrences took it.</summary>
        internal static string Occurrences(IEnumerable<TranslatorCensus.Push> occurrences) =>
            string.Join(" | ", occurrences.GroupBy(p => (Class(p).Class, p.Ir)).OrderBy(g => Rank(g.Key.Class)).ThenBy(g => g.Key.Ir, StringComparer.Ordinal)
                .Select(g => $"{g.Key.Class}: {g.Key.Ir} x{g.Count()}"));

        /// <summary>
        /// The triage's report: per set, real distinct pushes (without the translator tests' (u), which have no statement),
        /// each class's count, the reasons, Q14's floor, and line 6.
        /// </summary>
        internal static string Report(IReadOnlyList<TranslatorCensus.Push> pushes)
        {
            var text = new System.Text.StringBuilder("## The triage (row C2)\n\n");
            string[] real = ["a", "b", "d", "p", "s"];
            foreach (var set in new[] { nameof(RenderingSet.Production), nameof(RenderingSet.Emulator) })
            {
                var row = pushes.Where(p => p.Row == TranslatorCensus.Row.Id && p.Position == "where" && p.Set == set && p.Binds).ToList();
                var byUnit = row.Where(p => real.Contains(p.Source)).GroupBy(p => p.Key).ToList();
                var distinct = byUnit.Select(Judged).ToList();
                var units = row.Where(p => p.Source == "u").Select(p => p.Key).Distinct().Count();
                var classed = distinct.Select(p => (Push: p, Class: Class(p))).ToList();
                // A group listed apart and a push kept on the translator (item 13) stay the translator's through 3B: line 6
                // judges the rest.
                var judged = classed.Where(c => c.Class.Class != ListedApart && c.Class.Class != OwnerDecisions.Kept).ToList();
                int Of(string cls) => judged.Count(c => c.Class.Class == cls);
                var passing = Of("Proven") + Of(OwnerDecisions.CorrectnessFix) + Of(OwnerDecisions.EmulatorRule) + Of(OwnerDecisions.RequestUnits);
                var open = judged.Count - passing;
                var floor = distinct.Count >= 30 ? $"{distinct.Count} real: judged on them" : $"**under 30**: judged on all {distinct.Count} real";
                text.Append($"**{set}**: real distinct {distinct.Count:N0}, of which listed apart or kept on the translator {classed.Count - judged.Count:N0}; the translator's tests apart, untriaged: {units:N0}.\n\n");
                text.Append("| Proven | correctness fix | emulator rule | request units | Unproven closable | refuted | shown wrong | false refutation | failure | not triaged |\n|---|---|---|---|---|---|---|---|---|---|\n");
                text.Append($"| {Of("Proven"):N0} | {Of(OwnerDecisions.CorrectnessFix):N0} | {Of(OwnerDecisions.EmulatorRule):N0} | {Of(OwnerDecisions.RequestUnits):N0} | {Of(Closable):N0} | "
                    + $"{Of("refuted"):N0} | {Of("shown wrong"):N0} | {Of("false refutation"):N0} | {Of("failure"):N0} | {Of("not triaged"):N0} |\n\n");
                var exact = judged.Count(c => c.Class.Class == "Proven" && c.Class.Reason.StartsWith("exact", StringComparison.Ordinal));
                text.Append($"- Proven: {exact:N0} exact, {Of("Proven") - exact:N0} anchored.\n");
                text.Append($"- Floor (Q14): {floor}.\n- Line 6: {(open == 0 ? "passes" : $"**fails**: {open:N0} real pushes neither Proven nor a decline the spec names")}.\n");
                foreach (var reason in classed.Where(c => c.Class.Class is not "Proven").GroupBy(c => c.Class).OrderBy(g => g.Key.Class, StringComparer.Ordinal).ThenByDescending(g => g.Count()))
                    text.Append($"- {reason.Key.Class}: {reason.Count():N0}, {reason.Key.Reason}; e.g. `{reason.First().Push.Written.Replace("`", "'")}` ({reason.First().Push.Origin})\n");
                foreach (var proven in classed.Where(c => c.Class.Class is "Proven").GroupBy(c => c.Class.Reason).OrderBy(g => g.Key, StringComparer.Ordinal))
                    text.Append($"- Proven: {proven.Count():N0}, {proven.Key}\n");
                text.Append($"- Units whose occurrences S classes apart, each classed by its worst: {byUnit.Count(g => g.Select(p => Class(p).Class).Distinct().Count() > 1):N0}.\n");

                // Each occurrence a decision read off its type alone names, by unit, with its IR: the path it compares, whose
                // declaration the decision's cause is (OwnerDecisions.Decision.Listed), and the class its unit takes, which a
                // worse occurrence of the same text may give.
                var named = byUnit.SelectMany(g => g.Select(p => (Unit: g, Push: p, Item: OwnerDecisions.Of(p))))
                    .Where(u => u.Item is { Listed: true } && Class(u.Push).Class == u.Item.Kind).GroupBy(u => u.Item!.Name, StringComparer.Ordinal);
                foreach (var decision in named.OrderBy(d => d.Key, StringComparer.Ordinal))
                {
                    var texts = decision.GroupBy(u => u.Unit.Key, StringComparer.Ordinal).OrderBy(u => u.Key, StringComparer.Ordinal).ToList();
                    text.Append($"\nEach push under {set} declined as {decision.Key} ({texts.Count:N0} units), with the IR of every occurrence it names and its unit's class:\n\n");
                    foreach (var unit in texts)
                        text.Append($"- `{unit.First().Push.Written.Replace("`", "'")}` ({Class(Judged(unit.First().Unit)).Class}): "
                            + $"{string.Join("; ", unit.Select(u => u.Push.Ir).Distinct().Order(StringComparer.Ordinal).Select(ir => $"`{ir}`"))} ({unit.First().Push.Origin})\n");
                }

                // Each unit line 6 leaves open, with the IR of every occurrence that leaves it open: what a closing row or rule reads.
                var left = byUnit.Select(g => (Group: g, Judged: Judged(g))).Where(u => Class(u.Judged).Class is var c && Passes(c) == false && c is not (ListedApart or OwnerDecisions.Kept)).ToList();
                if (left.Count > 0)
                {
                    text.Append($"\nLine 6's open pushes under {set} ({left.Count:N0}), each with the IR of every occurrence that leaves it open:\n\n");
                    foreach (var (group, unit) in left.OrderBy(u => u.Judged.Ir, StringComparer.Ordinal))
                    {
                        var cls = Class(unit).Class;
                        var irs = group.Where(p => Class(p).Class == cls).Select(p => p.Ir).Distinct().Order(StringComparer.Ordinal).Select(ir => $"`{ir}`");
                        text.Append($"- `{unit.Written.Replace("`", "'")}` ({cls}): {string.Join("; ", irs)} ({unit.Origin})\n");
                    }
                }

                text.Append('\n');
            }

            return text.ToString();
        }

        /// <summary>
        /// Asks S of conjunct <paramref name="conjunct"/> of a statement, its text as the translator wrote it, under a set;
        /// an anchored push, whose anchored comparisons bound the value slots <paramref name="anchored"/> names, is asked of
        /// the anchored root as well.
        /// </summary>
        public static Verdicts Of(CosmosFilterStatement statement, int conjunct, string rootAlias, string written, CosmosParameterList parameters, RenderingSet set,
            IReadOnlySet<string> anchored)
        {
            try
            {
                var (fields, readings) = statement.BindingForCheck;
                var ir = new CosmosPredicateLoader.Loading(fields, readings, rootAlias).Statement(statement.Conjuncts).Conjuncts[conjunct];
                ServiceForm Claimed(IReadOnlySet<string>? anchors) =>
                    CosmosSqlFormReader.Read(written, [.. parameters.Parameters], slots: true, anchors: anchors) is var read && read.Written == written
                        ? read.Form : ServiceForm.OpaqueOf(written, Eggnog.ValueSet<string>.Empty);
                var claim = Claimed(null);
                if (RenderingCheckRun.RootOf([statement.ScopeForCheck]) is not { } root)
                    return new(ir.ToString(), "", "", "", "", "", "", claim.Text, "rooted apart");

                // The anchored root the statement's rendering writes beside the conjunct, where it writes one (3B, b08).
                var copy = CosmosFilterRendering.AnchoredRootOf(ir, CosmosRendering.HoldsStrings);
                var anchoredClaim = anchored.Count > 0 ? Claimed(anchored) : null;
                SqlPredicate[] roots = copy is null ? [ir] : [ir, copy];

                var source = new ImportSource(statement.Statement.Digest, "triage", 1);
                ImportReport Import(RenderingBundle? bundle) =>
                    RenderingImporter.Import(bundle, source, root.Context, root.Rules, statement.DeclarationForCheck, roots.SelectMany(p => p.Paths.Concat(p.Places)).Distinct(),
                        computed: roots.SelectMany(r => r.Computed).Distinct());

                var key = string.Join("\u0001", set, ir, Import(null).Digest, claim.Text, anchoredClaim?.Text ?? "-", copy?.Digest ?? "-");
                return Memo.GetOrAdd(key, _ =>
                {
                    // Beside the verdict, whether S read a test of the IR whose body raises over its reading (testreads).
                    (RenderingVerdict Verdict, bool Raises) Check(SqlPredicate p, ServiceForm f, (SqlPredicate Root, ServiceForm Form)? beside = null)
                    {
                        using var bundle = Graph.Open(set);
                        var other = beside is { } b ? bundle.Write(b.Root) : default;
                        var node = bundle.Write(p);
                        Import(bundle);
                        bundle.Claim(node, f);
                        if (beside is { } claimed)
                            bundle.Claim(other, claimed.Form);
                        bundle.Run(RenderingCheckRun.CheckLimit(beside is { } both ? [f, both.Form] : [f]));
                        return (bundle.Read(node, f, Verdict.Equal), bundle.Scope.Rows(bundle.Theory.Ir.Atom).Any(row => row.Keys[2] is PredicateAtom { Body: PredicateAtom.RaisesReader }));
                    }

                    var (pos, raises) = Check(ir, claim);
                    var neg = Check(new SqlPredicate.Not(ir), ServiceForm.NotOf(claim)).Verdict;
                    var negRefutation = neg.Refutation is { } nr ? RenderingGenerateMutationTests.Show(nr) : "";

                    // An anchored push claimed against the anchored root, its own root beside it in the bundle, as the rendering
                    // asks both in one, and the text as written claimed for its own root there too: the twin rule copies a plain
                    // leaf's agreement with a form to its anchored copy, and in check mode a plain leaf meets a form only
                    // through a claim of its root.
                    var anchoredPos = "";
                    var anchoredRefutation = "";
                    if (anchoredClaim is not null)
                        if (copy is null)
                            anchoredPos = "not asked: no anchored root, the conjunct holding no ordering against a character parameter that stands where the reader rechecks it";
                        else
                        {
                            var verdict = Check(copy, anchoredClaim, beside: (ir, claim)).Verdict;
                            anchoredPos = verdict.Kind.ToString();
                            anchoredRefutation = verdict.Refutation is { } ar ? RenderingGenerateMutationTests.Show(ar) : "";
                        }

                    using var generate = Graph.Open(set);
                    var terms = roots.Select(generate.Write).ToList();
                    Import(generate);
                    foreach (var term in terms)
                        generate.Generate(term);
                    generate.RunGenerate(RenderingBundle.WidthOf(roots));
                    var best = generate.ReadBest(terms[0]);
                    var anchoredBest = copy is null ? null : generate.ReadBest(terms[1]);
                    var spellings = roots.SelectMany(r => r.Computed).Distinct().Select(c => (Call: c, Spelling: generate.SpellingOf(c))).Where(s => s.Spelling is not null)
                        .ToDictionary(s => s.Call, s => s.Spelling!.Value);
                    var anchors = copy is null ? new Dictionary<long, Eggnog.ValueSet<string>>()
                        : copy.Subterms.OfType<SqlPredicate.Compare>().Select(c => c.Right).OfType<SqlValue.Anchored>().Select(a => a.Plain).Distinct()
                            .Select(p => (p.Ordinal, Chars: generate.AnchorCharsOf(p))).Where(a => a.Chars is not null).ToDictionary(a => a.Ordinal, a => a.Chars!);

                    // What the rendering would send: the three-way read of CosmosFilterRendering.Read.
                    var bestSent = best is { Kind: RenderingVerdictKind.Proven, Best: { } exact } && statement.Prints(conjunct, exact, spellings);
                    var anchoredSent = anchoredBest is { Kind: RenderingVerdictKind.Proven, Best: { } over } && CosmosFilterRendering.AnchorsStand(over)
                        && statement.Prints(conjunct, over, spellings, anchors);

                    return new(ir.ToString(), pos.Kind.ToString(), neg.Kind.ToString(), anchoredPos, pos.Refutation is { } r ? RenderingGenerateMutationTests.Show(r) : "",
                        best.Kind.ToString(), best.Best?.Text ?? "", claim.Text, pos.Reason ?? best.Reason ?? "", pos.Vacuous, raises,
                        anchoredClaim?.Text ?? "", anchoredRefutation, anchoredBest?.Kind.ToString() ?? "", anchoredBest?.Best?.Text ?? "", bestSent, anchoredSent, negRefutation);
                });
            }
            catch (Exception e)
            {
                return new("", "Failed", "Failed", "", "", "Failed", "", "", e.GetType().Name + ": " + e.Message.Split('\n')[0]);
            }
            finally
            {
                GC.KeepAlive(statement);
            }
        }

    }

}
