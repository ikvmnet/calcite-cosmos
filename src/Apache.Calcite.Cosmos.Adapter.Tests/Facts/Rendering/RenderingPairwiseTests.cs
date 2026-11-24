using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

using Apache.Calcite.Cosmos.Adapter.Client;
using Apache.Calcite.Cosmos.Adapter.Tests.Facts.Saturation;
using Apache.Calcite.Cosmos.Facts;
using Apache.Calcite.Cosmos.Facts.Rendering;
using Apache.Calcite.Cosmos.Facts.Saturation;

using FluentAssertions;

using Xunit;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Facts.Rendering
{

    /// <summary>
    /// The pairwise check (spec g05; line 3; gates map §3.2): two forms the gate agreed exact for one node at one position
    /// keep alike on every document, so two rows that contradict each other across keys show as two forms parting on a
    /// cell both agree. Judged by <see cref="CosmosEval"/> alone, which needs no <see cref="IrEval"/> and so judges where
    /// it tosses a coin too.
    /// </summary>
    public sealed class RenderingPairwiseTests
    {

        /// <summary>
        /// Every two <c>Equal</c> agreements of a node at a position in each generate bundle of the pull request's run keep
        /// alike on every target the bundle's set serves, over source A's documents where the conjuncts its stratum assumes
        /// hold. A document Calcite raises on, where the Equal box tolerates any answer but a failure, is reported apart.
        /// </summary>
        [Fact]
        public void EveryTwoExactCandidatesAgree()
        {
            var compared = Compare(RenderingCheckRun.PerPullRequest.Value.Generated!);
            RenderingReports.WritePairwise(compared);
            TestContext.Current.TestOutputHelper?.WriteLine($"{compared.Pairs} pairs, {compared.Seen} documents and targets compared, "
                + $"{compared.Raised} where Calcite raises reported apart; {compared.Disagreements.Count} disagreements");
            compared.Pairs.Should().BePositive();
            compared.Disagreements.Should().BeEmpty();
        }

        /// <summary>
        /// The pairs of a run's generate bundles compared on source A's documents: each pair, documents and targets compared
        /// and those where Calcite raises, and each disagreement.
        /// </summary>
        internal static Compared Compare(RenderingGenerateRun generated)
        {
            var (rows, disagreements) = (new List<object?[]>(), new List<string>());
            var (pairs, compared, raised, parameterised) = (0, 0, 0, 0);
            foreach (var bundle in generated.Bundles.Where(b => b.Claim is not null))
            {
                var groups = bundle.Forms.Where(f => f.What == RenderingGenerateRun.Judged.Agreement && f.Claim == Verdict.Equal)
                    .GroupBy(f => (f.Node.Digest, f.Position)).Where(g => g.Count() > 1)
                    .SelectMany(g => g.SelectMany((a, i) => g.Skip(i + 1).Select(b => (a.Node, a.Position, A: a.Form, B: b.Form, Of: "candidates"))))
                    .ToList();
                if (groups.Count == 0)
                    continue;

                // Line 1's documents and stratum, read by the one definition both lines judge by.
                var (claim, world, targets) = (bundle.Claim!, new World(bundle.Id), ProbeRows.Measured.Serves[bundle.Set]);
                var documents = RenderingSoundnessTests.Draw(claim).Where(d => RenderingSoundnessTests.RuledOut(claim, d) == false).ToList();
                foreach (var (node, pos, a, b, of) in groups)
                {
                    pairs++;
                    parameterised += ParametersOf(node).Any() ? 1 : 0;
                    var assumes = RenderingSoundnessTests.Assumes(claim, node);
                    var keeps = pos == RenderPosition.Pos ? ServiceOutcomes.True : ServiceOutcomes.False;
                    var (seen, apart, parted) = (0, 0, 0);
                    foreach (var binding in Bindings(node))
                    {
                        // Each parameter bound to a witness of its type (3B): the forms read it as the value sent, and Calcite's
                        // raise is read with it bound.
                        var bound = new World(bundle.Id, binding.ToDictionary(p => p.Key, p => p.Value.Datum));
                        if (Bound(a, binding) is not { } x0 || Bound(b, binding) is not { } y0)
                            continue;

                        foreach (var document in documents.Where(d => RenderingSoundnessTests.Holds(claim, d, world, assumes)))
                        {
                            var raises = RenderingSoundnessTests.Tally.Calcite(node, document, binding.Count == 0 ? world : bound) is { Count: 0 };
                            foreach (var target in targets)
                            {
                                if (CosmosEval.On(x0, document, target) is not { } x || CosmosEval.On(y0, document, target) is not { } y)
                                    continue;

                                if (raises)
                                    apart++;
                                else
                                    seen++;

                                if ((x == keeps) != (y == keeps) && raises == false)
                                {
                                    parted++;
                                    disagreements.Add($"{bundle.Set} bundle {bundle.Id}, {node} at {pos} ({of}): {a.Text} {x} and {b.Text} {y} on {target}, {Documents.Json(document)}"
                                        + (binding.Count == 0 ? "" : ", bound " + string.Join(", ", binding.Select(p => $"?{p.Key}={p.Value.Literal}"))));
                                }
                            }
                        }
                    }

                    (compared, raised) = (compared + seen, raised + apart);
                    rows.Add([bundle.Set, bundle.Id, node.Digest, pos, of, a.Text, b.Text, seen, apart, parted]);
                }
            }

            return new(pairs, compared, raised, disagreements, rows, parameterised);
        }

        /// <summary>
        /// Line 3 over a parameter's place (3B): every two <c>Equal</c> agreements of a node holding a comparison with a
        /// parameter, in each generate bundle of line 35's population planned as the differential plans it, keep alike on
        /// every target, over source A's documents, with each parameter bound to every witness of its type that its place
        /// holds (spec §10.1), the others to null, and every parameter of one type bound to each witness together: a
        /// comparison read as the comparison with the value sent, and a null test as whether it is null.
        /// </summary>
        [Fact]
        public void EveryTwoExactCandidatesOverAParameterAgree()
        {
            var compared = Compare(Parameterised.Value.Generated!);
            TestContext.Current.TestOutputHelper?.WriteLine($"{compared.Pairs} pairs, {compared.Parameterised} over a parameter; {compared.Seen} documents, bindings and targets compared, "
                + $"{compared.Raised} where Calcite raises reported apart; {compared.Disagreements.Count} disagreements");
            compared.Parameterised.Should().BePositive();
            compared.Disagreements.Should().BeEmpty();
        }

        /// <summary>Line 35's population planned in generate mode over its containers, once a process, under the sets the legs plan under.</summary>
        static readonly Lazy<RenderingCheckRun> Parameterised = new(() =>
            RenderingGenerateMutationTests.Generated(RenderingCheckRun.Measured, "parameter pairs", RenderingSoundnessTests.ParameterPopulation, RenderingSoundnessTests.ParameterContainers));

        /// <summary>Each parameter a node compares, by its ordinal, its type and whether an anchor reads it.</summary>
        static IEnumerable<(long Ordinal, string Type, bool Anchored)> ParametersOf(SqlPredicate node) => node.Subterms.OfType<SqlPredicate.Compare>()
            .SelectMany(c => new[] { c.Left, c.Right }).Select(v => v switch
            {
                SqlValue.Parameter p => ((long, string, bool)?)(p.Ordinal, p.Type, false),
                SqlValue.Anchored { Plain: var p } => (p.Ordinal, p.Type, true),
                _ => null,
            }).OfType<(long, string, bool)>().Distinct();

        /// <summary>A witness a parameter's place holds, as the value sent and as Calcite holds it.</summary>
        internal readonly record struct Witness(string Literal, SqlDatum Datum);

        /// <summary>
        /// The bindings a node is compared under: none for a node holding no parameter; otherwise each parameter through every
        /// witness of its type that its place holds (no lone surrogate, which no target is sent, and for an anchor no unit
        /// from U+D800), the others bound to null; and every parameter of one type bound to each witness all their places
        /// hold, together, as line 35 binds them past its limit and a keyset seek binds its last row's value twice, so that
        /// two comparisons of a node decide at once.
        /// </summary>
        static IEnumerable<IReadOnlyDictionary<long, Witness>> Bindings(SqlPredicate node)
        {
            var parameters = ParametersOf(node).GroupBy(p => p.Ordinal).Select(g => (Ordinal: g.Key, g.First().Type, Anchored: g.Any(p => p.Anchored))).ToList();
            if (parameters.Count == 0)
            {
                yield return new Dictionary<long, Witness>();
                yield break;
            }

            var each = parameters.ToDictionary(p => p.Ordinal, p => WitnessesOf(p.Type).Where(w => p.Anchored == false || w.Datum is not SqlDatum.Text t || t.Value.All(u => u < '\uD800')).ToList());
            foreach (var (ordinal, _, _) in parameters)
                foreach (var witness in each[ordinal])
                    yield return parameters.ToDictionary(p => p.Ordinal, p => p.Ordinal == ordinal ? witness : each[p.Ordinal][0]);

            foreach (var type in parameters.GroupBy(p => p.Type).Where(g => g.Count() > 1))
                foreach (var witness in each[type.First().Ordinal].Where(w => w.Datum != SqlDatum.Null && type.All(p => each[p.Ordinal].Contains(w))))
                    yield return parameters.ToDictionary(p => p.Ordinal, p => p.Type == type.Key ? witness : each[p.Ordinal][0]);
        }

        /// <summary>
        /// The witnesses of a parameter's type its place holds: line 35's, but a string holding a lone surrogate, which no
        /// target is sent, and an integer outside its type's range; none for a type S places no comparison of. A double is
        /// sent as the number it compares, −0.0 as 0, which the service holds equal (IEEE), and held by Calcite as itself.
        /// </summary>
        static IEnumerable<Witness> WitnessesOf(string type) => type switch
        {
            "VARCHAR" or "CHAR" => RenderingSoundnessTests.TextWitnesses.Where(s => s is null || CosmosEncodable.Unencodable(s) is null)
                .Select(s => s is null ? new Witness(JsonValues.NullValue, SqlDatum.Null) : new Witness(JsonValues.Of(s), new SqlDatum.Text(s))),
            "TINYINT" or "SMALLINT" or "INTEGER" or "BIGINT" => RenderingSoundnessTests.IntegerWitnesses
                .Where(l => l is null || PredicateAtom.IntegerLimits(type) is not var (least, most) || l >= least && l <= most)
                .Select(l => l is long v ? new Witness(JsonValues.Of((decimal)v), new SqlDatum.Exact(v)) : new Witness(JsonValues.NullValue, SqlDatum.Null)),
            "DOUBLE" or "FLOAT" => RenderingSoundnessTests.DoubleWitnesses
                .Select(d => d is double v ? new Witness(JsonValues.Of(v == 0 ? 0m : decimal.Parse(v.ToString("R", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture)), new SqlDatum.Double(v))
                    : new Witness(JsonValues.NullValue, SqlDatum.Null)),
            "BOOLEAN" => RenderingSoundnessTests.BooleanWitnesses.Select(b => b is bool v ? new Witness(JsonValues.Of(v), new SqlDatum.Boolean(v)) : new Witness(JsonValues.NullValue, SqlDatum.Null)),
            _ => [],
        };

        /// <summary>
        /// A form with each parameter it reads bound: a comparison with one the comparison with the value sent, and its null
        /// test whether the value is null; none where it reads one elsewhere, or one the binding lacks.
        /// </summary>
        static ServiceForm? Bound(ServiceForm form, IReadOnlyDictionary<long, Witness> binding)
        {
            if (binding.Count == 0)
                return form;

            switch (form.Kind)
            {
                case ServiceFormKind.ComparePaths when PlaceSpellings.ParameterOf(form.Right) is (var ordinal, _):
                    return binding.TryGetValue(ordinal, out var compared) && PlaceSpellings.ParameterOf(form.Path) is null ? ServiceForm.CompareOf(form.Test, form.Path!, compared.Literal) : null;
                case ServiceFormKind.Test when PlaceSpellings.ParameterOf(form.Path) is (var ordinal, _):
                    return form.Test == CosmosServiceTest.IsNull && binding.TryGetValue(ordinal, out var tested) ? ServiceForm.ConstantOf(tested.Datum == SqlDatum.Null) : null;
                case ServiceFormKind.Not:
                    return Bound(form.Members[0], binding) is { } operand ? ServiceForm.NotOf(operand) : null;
                case ServiceFormKind.And or ServiceFormKind.Or:
                    var members = form.Members.Select(m => Bound(m, binding)).ToList();
                    return members.All(m => m is not null) ? ServiceForm.JunctionOf(form.Test, members!) : null;
                case ServiceFormKind.Choose:
                    var arms = form.Members.Select(m => Bound(m, binding)).ToList();
                    return arms.All(m => m is not null) ? ServiceForm.ChosenOf(arms[0]!, arms[1]!, arms[2]!) : null;
                default:
                    return form.Paths.Any(p => PlaceSpellings.ParameterOf(p) is not null) ? null : form;
            }
        }

        /// <summary>What <see cref="Compare"/> found: pairs, documents and targets compared, those where Calcite raises, each disagreement, a row a pair, and the pairs over a parameter.</summary>
        internal sealed record Compared(int Pairs, int Seen, int Raised, List<string> Disagreements, List<object?[]> Rows, int Parameterised = 0);

    }

}
