using System;
using System.Diagnostics;
using System.IO;
using System.Linq;

using Apache.Calcite.Cosmos.Adapter.Sql;

using FluentAssertions;

using Xunit;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Coverage
{

    /// <summary>
    /// The completeness probe's tests (<see cref="OperatorCompleteness"/>): every operator Calcite holds, its calls placed and
    /// asked as a filter asks them, and as a connection delivers it; what today's path decides, held to a snapshot.
    /// </summary>
    public class OperatorCompletenessTests
    {

        /// <summary>Whether the suite runs at the gate's size, <c>COSMOS_PARTITION_GATE=1</c>.</summary>
        static bool Gate => Environment.GetEnvironmentVariable("COSMOS_PARTITION_GATE") == "1";

        /// <summary>
        /// Every operator's placed calls are decided as the snapshot records, <c>operator-decisions.tsv</c> at the pull
        /// request's size and <c>operator-decisions-full.tsv</c> at the gate's, with nothing declined by the oracle's wait:
        /// a decision a commit changes shows in its diff, and an operator the probe cannot build is listed as owed, a list
        /// the snapshot keeps from growing unseen.
        /// </summary>
        [Fact]
        public void EveryOperatorCalciteHoldsIsDecidedByTheGraph()
        {
            var watch = Stopwatch.StartNew();
            var (lines, declines) = OperatorCompleteness.Run(Gate);
            TestContext.Current.TestOutputHelper?.WriteLine($"{lines.Count} lines at the {(Gate ? "gate's" : "pull request's")} size in {watch.Elapsed.TotalSeconds:F1} s");
            declines.Should().BeEmpty("the graph's generation is built before the probe asks, so no question waits past its bound");
            if (Gate)
                OperatorCompleteness.FullTable(lines).Should().Equal(Snapshot.Read("Coverage/operator-decisions-full.tsv", OperatorCompleteness.FullHeader));
            else
                OperatorCompleteness.Table(lines).Should().Equal(Snapshot.Read("Coverage/operator-decisions.tsv", OperatorCompleteness.Header));
        }

        /// <summary>
        /// What the probe places is what Calcite's own conversion hands the adapter, read off a connection rather than built
        /// by hand: the convertlet table writes <c>COALESCE</c>, <c>NVL</c> and <c>NULLIF</c> as a <c>CASE</c> and <c>INSTR</c>
        /// as <c>POSITION</c>; the aggregate conversion writes <c>COUNTIF</c> as a <c>COUNT</c> filtered by the <c>IS TRUE</c>
        /// of its operand; planning writes <c>AVG</c> as a quotient of <c>$SUM0</c> and <c>COUNT</c>, and
        /// <c>BETWEEN</c>, whose two bounds are each a value of its own, as a search of a range; <c>UPPER</c> reaches it as
        /// itself, which is the call placed; and so do the checked operators, each through a conformance that checks
        /// arithmetic.
        /// </summary>
        [Fact]
        public void AConnectionDeliversWhatCalcitesConversionWrites()
        {
            var deliveries = OperatorConnection.Deliveries.Value;
            foreach (var key in new[] { "COALESCE", "NVL", "NULLIF" })
                deliveries[key][0].Converted.Should().StartWith("CASE(", key);
            deliveries["INSTR"][0].Converted.Should().StartWith("POSITION(");
            deliveries["COUNTIF"].Select(d => d.Converted).Should().AllBe("COUNT() filtered; IS TRUE($)");
            deliveries["AVG"].Should().OnlyContain(d => d.Converted == "AVG($)" && d.Planned.Contains("$SUM0($)", StringComparison.Ordinal) && d.Planned.Contains("COUNT($)", StringComparison.Ordinal));
            foreach (var key in new[] { "BETWEEN ASYMMETRIC", "NOT BETWEEN ASYMMETRIC", "BETWEEN SYMMETRIC#SYMMETRIC_BETWEEN" })
                deliveries[key][0].Planned.Should().Be("SEARCH($, lit)", key);
            deliveries["UPPER"][0].Cell("UPPER").Should().Be(OperatorDelivery.Itself);
            deliveries["UPPER"][0].Delivered!.ToString().Should().Be("UPPER($0)");
            foreach (var key in new[] { "+#CHECKED_PLUS", "-#CHECKED_MINUS", "-#CHECKED_UNARY_MINUS", "*#CHECKED_MULTIPLY", "/#CHECKED_DIVIDE" })
                deliveries[key][0].Cell(key).Should().Be(OperatorDelivery.Itself, key);
        }

        /// <summary>
        /// The probe asks an aggregate call as planning chose it, over the row its statement reads, where every reading is
        /// nullable as its expression is: <c>SUM</c>, <c>$SUM0</c>, <c>AVG</c>, <c>COUNT</c>, <c>MIN</c> and <c>MAX</c>,
        /// grouped and not, read pushed exactly where the connection's planning chose the adapter's aggregate.
        /// </summary>
        [Fact]
        public void AnAggregateIsAskedAsAConnectionPlansIt()
        {
            var deliveries = OperatorConnection.Deliveries.Value;
            var readings = OperatorProbe.Row.Select(f => f.Reading).ToList();
            foreach (var key in new[] { "SUM", "$SUM0", "AVG", "COUNT", "MIN", "MAX" })
                foreach (var (delivery, grouped) in deliveries[key].Select((d, i) => (d, i == 1)))
                {
                    delivery.Planning.Should().NotBeEmpty(key).And.OnlyContain(p => p.Call != null, key);
                    var admitted = delivery.Planning.All(p => Apache.Calcite.Cosmos.Adapter.Rel.CosmosAggregate.RefusalOf(p.Call!, delivery.Input!, OperatorProbe.Paths, readings, OperatorProbe.Facts, grouped, Apache.Calcite.Cosmos.Adapter.Metadata.CosmosServiceTarget.Azure) is null);
                    admitted.Should().Be(delivery.Planning.All(p => p.Pushed), $"{key}, {(grouped ? "grouped" : "ungrouped")}: {delivery.Planned}");
                }
        }

        /// <summary>
        /// A placed call is asked in the planning form the filter rule asks: <c>IS DISTINCT FROM</c> as a connection delivers
        /// it, a conjunction whose disjunction the translator writes and whose <c>IS NOT TRUE</c> is sent, is decided so as a
        /// <c>CASE</c>'s condition and its arm too, which the planning form takes apart, the row's boolean the <c>CASE</c>
        /// placed beside it marked; and PostgreSQL's <c>GREATEST</c> of one operand, a <c>CASE</c> whose else is null,
        /// compared with a literal is lifted to the operand's presence and its comparison, each sent. And each placement is
        /// asked of a statement of its own: a literal is never null, so as a <c>CASE</c>'s condition or its arm a test that
        /// it is not null leaves only the row's boolean the placements share, and each records the graph's answer. A
        /// compared remainder stays in process and is rechecked over the presence test the graph weakens it to.
        /// </summary>
        [Fact]
        public void ACallIsAskedInThePlanningFormTheFilterRuleAsks()
        {
            var probe = new OperatorProbe();
            var container = new Apache.Calcite.Cosmos.Adapter.Metadata.CosmosContainerMetadata("probe").WithFacts(OperatorCompleteness.Rules).WithReasoning(TestReasoning.Own());
            var readings = OperatorProbe.Row.Select(f => f.Reading).ToList();
            var deliveries = OperatorConnection.Deliveries.Value;
            OperatorCompleteness.Placed Asked(string key, string position)
            {
                var (call, mark) = OperatorCompleteness.Placement(deliveries[key][0]);
                mark.Should().BeEmpty(key);
                var (_, condition, beside) = OperatorCompleteness.Positions(probe, call, full: true, nested: false).Single(p => p.Position == position);
                return OperatorCompleteness.Ask(probe, container, readings, key, call.getOperands().size(), call, position, condition, beside, []);
            }

            Asked("IS DISTINCT FROM", "conjunct").Decision.Should().Be("written by the translator | sent");
            var condition = Asked("IS DISTINCT FROM", "CASE condition");
            condition.Decision.Should().Be("written by the translator | sent | sent");
            condition.Term.Should().EndWith(" | read" + OperatorCompleteness.Flag);
            var arm = Asked("IS DISTINCT FROM", "CASE arm, Pos");
            arm.Decision.Should().Be("sent | written by the translator | sent");
            arm.Term.Should().StartWith("read" + OperatorCompleteness.Flag + " | ");
            Asked("GREATEST#GREATEST_PG", "comparand, a literal").Decision.Should().Be("sent | sent");
            var remainder = Asked("MOD", "comparand, a literal");
            remainder.Graph.Should().Be("unproven" + OperatorCompleteness.Weakened + "IS_DEFINED(c.n0)");
            remainder.Decision.Should().Be(OccurrenceCensus.Rechecked);

            var always = (org.apache.calcite.rex.RexCall)probe.Rex.makeCall(org.apache.calcite.sql.fun.SqlStdOperatorTable.IS_NOT_NULL, probe.Rex.makeLiteral("x"));
            OperatorCompleteness.Positions(probe, always, full: true, nested: false).Where(p => p.Position is "CASE condition" or "CASE arm, Pos")
                .Select(p => OperatorCompleteness.Ask(probe, container, readings, "IS NOT NULL", 1, always, p.Position, p.Condition, p.Beside, []))
                .Select(l => (l.Position, l.Term, l.Graph, l.Translator, l.Decision))
                .Should().Equal(("CASE condition", "read" + OperatorCompleteness.Flag, "proved", "not asked", "sent"), ("CASE arm, Pos", "read" + OperatorCompleteness.Flag, "proved", "not asked", "sent"));
        }

        /// <summary>
        /// The measurement list is the one the crossing computes, and every row names what its candidates need rows of: a
        /// candidate whose write names no function, the value itself or a bound value, needs rows of the value as stored.
        /// </summary>
        [Fact]
        public void TheMeasurementListIsTheCrossings()
        {
            var measurements = OperatorCompleteness.Measurements();
            measurements.Where(l => l.Split('\t')[2].EndsWith("rows of ", StringComparison.Ordinal)).Should().BeEmpty();
            measurements.Should().Equal(Snapshot.Read("Coverage/operator-measurements.tsv", OperatorCompleteness.MeasurementsHeader));
        }

        /// <summary>
        /// The types the probe's row reads a field as are the types the adapter reads a document's value as
        /// (<see cref="CosmosReadableTypes"/>), but a map and a multiset, whose profiles a later pull request brings
        /// (<see cref="OperatorProbe.Owed"/>, which <c>TODO.md</c> lists): a type the reader gains fails this until the probe
        /// draws values of it.
        /// </summary>
        [Fact]
        public void TheProbesTypesAreTheReadableTypes()
        {
            var row = OperatorProbe.Row.Select(f => f.Type.getName()).Distinct().Order(StringComparer.Ordinal).ToList();
            row.Should().Equal(CosmosReadableTypes.All.Except(OperatorProbe.Owed).Select(t => t.getName()).Order(StringComparer.Ordinal));
            OperatorProbe.Owed.Select(t => t.getName()).Should().Equal("MAP", "MULTISET");
        }

        /// <summary>
        /// Each type the row holds gives a field, a literal and a parameter of its own type, and the pull request's size draws
        /// one field a family: a type the row holds that no profile reads would be held to no operator.
        /// </summary>
        [Fact]
        public void EachTypeTheRowHoldsIsReadAsAFieldALiteralAndAParameter()
        {
            var probe = new OperatorProbe();
            for (var ordinal = 0; ordinal < OperatorProbe.Row.Count; ordinal++)
            {
                var type = OperatorProbe.Row[ordinal].Type;
                probe.Ref(ordinal).getType().getSqlTypeName().Should().Be(type, OperatorProbe.Row[ordinal].Path);
                probe.Literal(ordinal).getType().getSqlTypeName().getFamily().Should().Be(type.getFamily(), OperatorProbe.Row[ordinal].Path);
                probe.Parameter(ordinal).getType().getSqlTypeName().Should().Be(type, OperatorProbe.Row[ordinal].Path);
            }

            // Each family the operators' checkers name that the row holds a type of draws its first field at the pull request's size.
            probe.Sample(org.apache.calcite.sql.fun.SqlStdOperatorTable.UPPER)!.ToString().Should().Be("UPPER($0)");
            probe.Sample(org.apache.calcite.sql.fun.SqlLibraryOperators.TO_HEX)!.ToString().Should().Be("TO_HEX($21)");
            probe.Calls(org.apache.calcite.sql.fun.SqlStdOperatorTable.UPPER).Select(c => c.ToString()).Should().Contain(["UPPER($0)", "UPPER($12)"]);
        }

        /// <summary>
        /// The gate's calls give an operand every type the row holds that its operator's checker admits and its inference
        /// types, an equality's and a sum's second operand among them, but <c>ANY</c> beside a stated family, which every
        /// family admits; and they ask each type test of the raw value at a path.
        /// </summary>
        [Fact]
        public void TheGatesCallsGiveAnOperandEveryTypeItsCheckerAdmits()
        {
            var probe = new OperatorProbe();
            static string TypeOf(org.apache.calcite.rex.RexNode node) => node.getType().getSqlTypeName().getName();
            static System.Collections.Generic.List<org.apache.calcite.rex.RexNode> Operands(org.apache.calcite.rex.RexNode call) =>
                [.. ((org.apache.calcite.rex.RexCall)call).getOperands().toArray().Cast<org.apache.calcite.rex.RexNode>()];
            bool Typed(org.apache.calcite.sql.SqlOperator op, org.apache.calcite.rex.RexNode[] operands)
            {
                try
                {
                    return probe.Rex.makeCall(op, operands) is not null;
                }
                catch (System.Exception)
                {
                    return false;
                }
            }

            foreach (var op in new org.apache.calcite.sql.SqlOperator[] { org.apache.calcite.sql.fun.SqlStdOperatorTable.EQUALS, org.apache.calcite.sql.fun.SqlStdOperatorTable.PLUS, org.apache.calcite.sql.fun.SqlStdOperatorTable.IS_NULL })
            {
                var arity = op.getOperandCountRange().getMin();
                var calls = probe.Calls(op).Select(Operands).Where(c => c.Count == arity).ToList();
                var admitted = Enumerable.Range(0, OperatorProbe.Row.Count).Where(ordinal => ordinal != OperatorProbe.Document && (op == org.apache.calcite.sql.fun.SqlStdOperatorTable.EQUALS || OperatorProbe.Row[ordinal].Type.getName() != "ANY"))
                    .Select(ordinal => (Ordinal: ordinal, Operands: Enumerable.Repeat(probe.Ref(ordinal), arity).ToArray()))
                    .Where(c => probe.Admits(op, c.Operands) && Typed(op, c.Operands)).Select(c => OperatorProbe.Row[c.Ordinal].Type.getName()).Distinct().ToList();
                admitted.Should().HaveCountGreaterThan(7, op.getName());
                for (var operand = 0; operand < arity; operand++)
                    admitted.Except(calls.Select(c => TypeOf(c[operand]))).Should().BeEmpty($"{op.getName()}'s operand {operand}");
            }

            foreach (var test in new[] { CosmosOperators.IsDefined, CosmosOperators.IsArray, CosmosOperators.IsBool, CosmosOperators.IsNull, CosmosOperators.IsNumber, CosmosOperators.IsObject, CosmosOperators.IsPrimitive, CosmosOperators.IsString })
                probe.Calls(test).Select(c => c.ToString()).Should().Contain($"{test.getName()}(JSON_VALUE($11, '$.r0'))");
        }

        /// <summary>
        /// The gate's profiles reach past what each budget and each modifier cuts: a call nested one level past the place
        /// depth and one past the narrow depth; an aggregate with each modifier SQL writes of one, <c>WITHIN DISTINCT</c>
        /// among them; the four literals the loader reads apart, each an operand of a number's call; and a call no connection
        /// delivers placed as built and marked so, or marked as one the probe wrote no statement of where its own writer failed.
        /// </summary>
        [Fact]
        public void TheGateReachesPastEachBudgetAndEachModifier()
        {
            var probe = new OperatorProbe();
            static int Count(string text, string call) => text.Split(call).Length - 1;
            var nested = OperatorCompleteness.Nested(probe, (org.apache.calcite.rex.RexCall)probe.Sample(org.apache.calcite.sql.fun.SqlStdOperatorTable.UPPER)!).ToList();
            nested.Select(n => n.Position).Should().Equal("nested past the place depth", "nested past the narrow depth");
            Count(nested[0].Condition.ToString(), "UPPER(").Should().Be(Apache.Calcite.Cosmos.Facts.Rendering.RenderingTheory.PlaceDepth + 1);
            Count(nested[1].Condition.ToString(), "CASE(").Should().Be(Apache.Calcite.Cosmos.Facts.Rendering.RenderingBundle.NarrowDepth + 1);

            var sum = probe.AggregateSamples(org.apache.calcite.sql.fun.SqlStdOperatorTable.SUM)[0];
            OperatorCompleteness.Modified(sum).Select(m => m.Modifier).Should().Equal("", ", filtered", ", distinct", ", ordered", OperatorCompleteness.WithinDistinct);

            var operands = probe.Calls(org.apache.calcite.sql.fun.SqlStdOperatorTable.ABS).SelectMany(c => ((org.apache.calcite.rex.RexCall)c).getOperands().toArray()).ToList();
            probe.Classes().Should().OnlyContain(literal => operands.Contains(literal));

            var deliveries = OperatorConnection.Deliveries.Value;
            OperatorCompleteness.Placement(deliveries["CLASSIFIER"][0]).Mark.Should().Be(OperatorCompleteness.Undelivered);
            OperatorCompleteness.Placement(deliveries["POSIX REGEX CASE SENSITIVE"][0]).Mark.Should().Be(OperatorCompleteness.Unwritten);
            OperatorCompleteness.Placement(deliveries["UPPER"][0]).Mark.Should().BeEmpty();
        }

        /// <summary>
        /// Writes the snapshots and the measurement list to the folder <c>COSMOS_OPERATOR_DECISIONS</c> names, or
        /// <c>TestResults/coverage</c>: the probe at the pull request's size, and at the gate's where the suite runs at it
        /// (<c>COSMOS_PARTITION_GATE=1</c>), as <see cref="EveryOperatorCalciteHoldsIsDecidedByTheGraph"/> asserts them.
        /// </summary>
        [Fact(Explicit = true)]
        public void WriteOperatorDecisions()
        {
            var folder = Path.GetFullPath(Environment.GetEnvironmentVariable("COSMOS_OPERATOR_DECISIONS") ?? Path.Combine("TestResults", "coverage"));
            var watch = Stopwatch.StartNew();
            var small = OperatorCompleteness.Run(false);
            var smallTime = watch.Elapsed;
            small.Declines.Should().BeEmpty();
            Snapshot.Write(Path.Combine(folder, "operator-decisions.tsv"), OperatorCompleteness.Header, OperatorCompleteness.Table(small.Lines));
            Snapshot.Write(Path.Combine(folder, "operator-measurements.tsv"), OperatorCompleteness.MeasurementsHeader, OperatorCompleteness.Measurements());
            var report = new System.Collections.Generic.List<string> { $"pull request's size: {small.Lines.Count} lines in {smallTime.TotalSeconds:F1} s, the connection's deliveries among them" };
            if (Gate)
            {
                watch.Restart();
                var full = OperatorCompleteness.Run(true);
                full.Declines.Should().BeEmpty();
                Snapshot.Write(Path.Combine(folder, "operator-decisions-full.tsv"), OperatorCompleteness.FullHeader, OperatorCompleteness.FullTable(full.Lines));
                var probe = new OperatorProbe();
                var calls = Apache.Calcite.Cosmos.Adapter.Metadata.CosmosOperatorUniverse.All.Where(op => op is not org.apache.calcite.sql.SqlAggFunction && op.requiresOver() == false).Sum(op => probe.Calls(op).Count);
                report.Add($"gate's size: {calls} scalar calls, {full.Lines.Count} placed lines in {watch.Elapsed.TotalSeconds:F1} s");
            }

            report.AddRange(small.Lines.Where(l => l.Position == "probe owed").Select(l => $"probe owed: {l.Key}: {l.Decision}"));
            File.WriteAllLines(Path.Combine(folder, Gate ? "operator-decisions.report.txt" : "operator-decisions.pr-report.txt"), report);
        }

    }

}
