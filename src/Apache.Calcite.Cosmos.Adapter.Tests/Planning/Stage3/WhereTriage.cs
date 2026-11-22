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
    /// check mode, the translator's text, read by <see cref="CosmosSqlFormReader"/>, claimed for the conjunct at
    /// <c>Pos</c> and, beneath a <c>NOT</c>, at <c>Neg</c>, under the push's own set and run to
    /// <see cref="RenderingCheckRun.CheckLimit"/>; an anchored push (one that recorded an anchored comparison) claimed
    /// against the anchored root as well; and in generate mode, whether S finds a form of its own. Imported from the
    /// statement's root, as the check run imports a sent <c>WHERE</c>. It runs after b11, with
    /// <c>COSMOS_CENSUS_TRIAGE=1</c>.
    /// </summary>
    /// <remarks>
    /// Two pieces it rests on land with the steps that give S what they read: the form reader's reading of a run-time slot
    /// as its parameter place's spelling (a value slot as <c>?n</c>, the guard's presence slot as the null test of it),
    /// which b07's places spell and b13 makes permanent test code for line 12; and the anchored root, which b08 writes
    /// (<c>SqlValue.Anchored</c>). Until each is in the tree the claim of a slot is opaque and no anchored root is asked,
    /// which <see cref="Verdicts.AnchoredPos"/> records.
    /// </remarks>
    internal static class WhereTriage
    {

        /// <summary>One S a process, production's.</summary>
        static readonly RenderingGraph Graph = new(() => ProbeRows.Measured);

        static readonly ConcurrentDictionary<string, Verdicts> Memo = new();

        /// <summary>
        /// What S says of one push under a set: the IR it reads, the claim's verdict at <c>Pos</c> and <c>Neg</c>, the claim's
        /// verdict at <c>Pos</c> over the anchored root (or why none was asked), the least refutation at <c>Pos</c>, generate
        /// mode's answer and form, the form the text was read as, the reason S gave, whether the claim's agreement at
        /// <c>Pos</c> is vacuous, and whether S read a test in the IR whose body raises over its reading.
        /// </summary>
        internal sealed record Verdicts(string Ir, string Pos, string Neg, string AnchoredPos, string Refutation, string Best, string BestForm, string Claimed, string Reason,
            bool Vacuous = false, bool Raises = false);

        const string NoAnchoredRoot = "not asked: no anchored root before b08";

        /// <summary>
        /// A push's triage class and its reason (the build brief's §6): <i>Proven</i>, exact or anchored; a decline the spec's
        /// §8.3 names, by item, its kind read off <see cref="OwnerDecisions"/> (a correctness fix, the emulator's smallest
        /// sound rule, or request units alone); a group the brief lists apart, the translator's through 3B; <i>refuted</i>
        /// until reproduced on the emulators, when it is <i>shown wrong</i> or a <i>false refutation</i>; and otherwise
        /// <i>Unproven closable</i>.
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

            if (own.Pos == nameof(RenderingVerdictKind.Refuted))
                return ("refuted", own.Refutation);

            if (own.Best == nameof(RenderingVerdictKind.Proven) || own.Pos == nameof(RenderingVerdictKind.Proven) && own.Vacuous == false && own.Raises == false)
                return ("Proven", own.Pos == nameof(RenderingVerdictKind.Proven) ? "exact: the text and S's own form" : "exact: S's own form; the text " + own.Pos);

            if (own.AnchoredPos == nameof(RenderingVerdictKind.Proven))
                return ("Proven", "anchored: the text over the anchored root");

            if (OwnerDecisions.Of(push) is { } item)
                return (item.Kind, $"§8.3 item {item.Item}: {item.Name}; {item.Cause}");

            return (Closable, "Unproven, and no §8.3 item names it");
        }

        internal const string Closable = "Unproven closable", ListedApart = "listed apart";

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
                var distinct = row.Where(p => real.Contains(p.Source)).GroupBy(p => p.Key).Select(g => g.FirstOrDefault(p => p.Own is not null) ?? g.First()).ToList();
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
                text.Append($"- Floor (Q14): {floor}.\n- Line 6: {(open == 0 ? "passes" : $"**fails**: {open:N0} real pushes neither Proven nor a decline the spec names")}.\n");
                foreach (var reason in classed.Where(c => c.Class.Class is not "Proven").GroupBy(c => c.Class).OrderBy(g => g.Key.Class, StringComparer.Ordinal).ThenByDescending(g => g.Count()))
                    text.Append($"- {reason.Key.Class}: {reason.Count():N0}, {reason.Key.Reason}; e.g. `{reason.First().Push.Written.Replace("`", "'")}` ({reason.First().Push.Origin})\n");
                text.Append('\n');
            }

            return text.ToString();
        }

        /// <summary>
        /// Asks S of conjunct <paramref name="conjunct"/> of a statement, its text as the translator wrote it, under a set;
        /// an anchored push is asked of the anchored root as well, once one exists.
        /// </summary>
        public static Verdicts Of(CosmosFilterStatement statement, int conjunct, string rootAlias, string written, CosmosParameterList parameters, RenderingSet set, bool anchored)
        {
            try
            {
                var (fields, readings) = statement.BindingForCheck;
                var ir = new CosmosPredicateLoader.Loading(fields, readings, rootAlias).Statement(statement.Conjuncts).Conjuncts[conjunct];
                var read = CosmosSqlFormReader.Read(written, [.. parameters.Parameters]);
                var claim = read.Written == written ? read.Form : ServiceForm.OpaqueOf(written, Eggnog.ValueSet<string>.Empty);
                if (RenderingCheckRun.RootOf([statement.ScopeForCheck]) is not { } root)
                    return new(ir.ToString(), "", "", "", "", "", "", claim.Text, "rooted apart");

                var source = new ImportSource(statement.Statement.Digest, "triage", 1);
                ImportReport Import(RenderingBundle? bundle, SqlPredicate p) =>
                    RenderingImporter.Import(bundle, source, root.Context, root.Rules, statement.DeclarationForCheck, p.Paths.Concat(p.Places));

                var key = string.Join("\u0001", set, ir, Import(null, ir).Digest, claim.Text, anchored);
                return Memo.GetOrAdd(key, _ =>
                {
                    // Beside the verdict, whether S read a test of the IR whose body raises over its reading (testreads).
                    (RenderingVerdict Verdict, bool Raises) Check(SqlPredicate p, ServiceForm f)
                    {
                        using var bundle = Graph.Open(set);
                        var node = bundle.Write(p);
                        Import(bundle, p);
                        bundle.Claim(node, f);
                        bundle.Run(RenderingCheckRun.CheckLimit([f]));
                        return (bundle.Read(node, f, Verdict.Equal), bundle.Scope.Rows(bundle.Theory.Ir.Atom).Any(row => row.Keys[2] is PredicateAtom { Body: PredicateAtom.RaisesReader }));
                    }

                    var (pos, raises) = Check(ir, claim);
                    var neg = Check(new SqlPredicate.Not(ir), ServiceForm.NotOf(claim)).Verdict;

                    // The anchored root is b08's: until it is in the tree an anchored push is asked of the plain root alone.
                    var anchoredPos = anchored ? NoAnchoredRoot : "";

                    using var generate = Graph.Open(set);
                    var term = generate.Write(ir);
                    Import(generate, ir);
                    generate.Generate(term);
                    generate.RunGenerate(RenderingBundle.WidthOf([ir]));
                    var best = generate.ReadBest(term);

                    return new(ir.ToString(), pos.Kind.ToString(), neg.Kind.ToString(), anchoredPos, pos.Refutation is { } r ? RenderingGenerateMutationTests.Show(r) : "",
                        best.Kind.ToString(), best.Best?.Text ?? "", claim.Text, pos.Reason ?? best.Reason ?? "", pos.Vacuous, raises);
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
