# Appendix E. Development, the emulator and the test suite

## E.1 Running the emulator

The Linux Cosmos DB emulator runs in Docker. The test suite and CI run one release of it, EN20261202,
pinned by digest in the test project's `Infrastructure/CosmosEmulator.cs` (`Image`), which CI's workflow
reads:

```sh
docker run -d --name cosmos-emu -p 8081:8081 mcr.microsoft.com/cosmosdb/linux/azure-cosmos-emulator@sha256:84c17aaea89478e4bad9a6136ef3980952c4e19d482d82306c8d756127082c37
```

The tag `vnext-preview` in place of the digest runs Microsoft's newest release, which may answer otherwise
than the tests expect. A new release is taken by a pull request that moves the digest in `Image`, so its
CI runs on the new release while every other branch stays on the old one.

Connect to `http://localhost:8081/` with the emulator's well-known key, `"connectionMode":
"gateway"` (Chapter 5) and `"serviceTarget": "emulator"` (Chapter 4).

An emulator that has run for hours can start answering with a 500 from the Postgres beneath it where it
used to answer otherwise (E.2). One that answered every repeated insert so kept doing it after a restart,
and answered 409 once it was made afresh from its image: `docker rm -f cosmos-emu`, then the command
above. Such an emulator also keeps what it is asked to delete. The test suite seeds an emulator under
names fresh to each run (E.5), so a run there meets no document an earlier one left, but each run leaves
its databases there, as a run killed part-way does on any emulator; remaking the container clears them.

## E.2 How the emulator differs from Azure

The emulator is convenient and **not a substitute for the service**. It has been found both to accept
statements Azure rejects and to reject features Azure implements:

| | emulator | Azure |
| --- | --- | --- |
| `ORDER BY t` over `JOIN t IN c.tags` | accepted | rejected (400) |
| full text functions and `ORDER BY RANK` | rejected | accepted |
| full text policies and indexes | accepted on create, then reported absent | kept |
| multi-key `ORDER BY` without a composite index, a key repeated included | accepted | rejected (400) |
| `ORDER BY` over a path the indexing policy excludes, `_etag` included | accepted | rejected (400) |
| `ORDER BY` over a computed property no included path names | computed properties dropped on create | rejected (400) |
| `ORDER BY RANK … ASC` or `DESC` | rejected | rejected — no direction is taken |
| two string constants compared, `'\uE000' < '\uD83D\uDE00'` | by code point | by UTF-16 code unit |
| an integer written in [2^63, 2^64) | kept as written, and printed projected as its double: 2^63 as `9223372036854775800` on EN20260907, and from EN20261019 as Azure prints it; printed so too inside an array `ARRAY_CONCAT`, `SETUNION` or `ARRAY_SLICE` computes, and compared as its double by `SETUNION`, `SETINTERSECT` and a comparison of two arrays | stored as a double, printed one way: `9.223372036854776E+18` |
| a document holding bytes that are not UTF-8 | rejected (403, or 400) | stored and returned as written |
| a lone surrogate written as a JSON escape | rejected (403, or 400) | stored as U+FFFD |
| `SUBSTRING`, `LEFT`, `RIGHT` and `INDEX_OF` over a character beyond U+FFFF | count code points | count UTF-16 units, as Calcite does, and send half of a split pair as U+FFFD |
| `UPPER('\u017F')`, `LOWER('\u0130')`, `LOWER('\u212A')` | `S`, `i`, `k` before EN20261123; from it, left as they are | left as they are |
| `TRIM`, `LTRIM`, `RTRIM` | remove white space, but before EN20261123 not U+0085, U+00A0, U+180E, U+2007 or U+202F | remove those too |
| a string holding U+0000 or U+FDD0 | stored as U+FDD0 followed by `0` or `1`, a member's name too, and compared with what it is sent unescaped: the adapter sends a compared value — a literal, a parameter, a lookup key — in that spelling, so `=`, `IN`, `<>` and `STARTSWITH` answer exactly, as `=`, `IN` and `<>` of two properties do, and queries an `id` or key holding either rather than reading or routing on it; a constant or parameter anywhere else, a path or a selected column named with either, is computed in process, a raw U+0000 returned being a 500; a `DELETE` or `UPDATE` stops, raising, at a row whose `id` or key holds either, whose point write would answer another document or none (Chapter 13); sorts and compares in that spelling, U+0000 after every character from U+0001 to U+FDCF, so a text sort, `MIN`, `MAX` or ordering over text that may hold U+0000, or against a parameter, runs in process (Chapters 8.7, 9.3, 10); and `LENGTH`, `INDEX_OF`, `REVERSE`, `LIKE` and every other function over it answers over two other characters | stored as written; `REPLACE` and `CONTAINS`, and a `LIKE` answered as one, read it only up to its first U+0000, and the rest read past it |
| `REPLACE` whose replacement, a parameter, holds U+0000 | fails the statement, 500; so does a `CONCAT` of one | replaces with it as written |
| `REPLICATE` past 10,000 code points | repeats on | undefined |
| an `INSERT` of an `id` its partition already holds | refused, the first document untouched, but at times with a 500 from the Postgres beneath it rather than a 409: "cannot drop portal ... while it is being set up", or `SqlState(E24000)`. A fresh emulator did so once; two that had run for hours did on every repeat, across a restart | refused, 409 |
| deleting a database or a container | an emulator that had run for 15 hours answered every delete with a 500, `SqlState(E58P01)`, and kept what it was asked to delete | deleted |
| a container's document count | always zero before EN20261123; from it, the count | the count, lagging recent writes |
| request charges | not representative | real |

So: develop against the emulator, but verify sorting, full text search, and anything cost-related
against a real account. A plan chosen on the emulator is chosen without a row count, or, from EN20261123,
at the count the container holds where that count is above zero (Chapter 6).

## E.3 The sample program

`samples/Apache.Cosmos.Sample` joins a CSV file of suppliers to a Cosmos container of products through
a view, prints each query's plan, the statements sent to Cosmos and what they cost. It needs the
emulator on `localhost:8081`, seeds both sources, and is safe to re-run:

```sh
dotnet run --project samples/Apache.Cosmos.Sample/Apache.Cosmos.Sample.csproj
```

## E.4 Building

```sh
dotnet build Apache.Calcite.Cosmos.slnx
```

The build resolves Calcite through IKVM's Maven support, including an Apache snapshot repository while
the Calcite version the packages use is unreleased (see `Directory.Build.props`). It takes the newest
snapshot there. CI does so on every run; a local build reuses its earlier resolution until
`dotnet clean`, and asks Apache for a newer snapshot at most once a day, so a break CI shows can take
a clean and up to a day to appear locally. The `Apache.Calcite.*` packages were compiled against the
snapshot that was newest when they were built. When a snapshot changes a signature those packages
call, the adapter still builds and then fails at run time, with `MissingMethodException` for a changed
method or constructor; the cure is an `Apache.Calcite.*` build made against that snapshot.

## E.5 The test suite

Most of the suite plans and renders statements with no service at all. The part that executes against
Cosmos **starts an emulator for itself** where Docker is available and nothing is already listening on
port 8081. Nothing is started unless a test needs an account, so a run of the planner tests never waits
on one.

To use an emulator you started — which is what CI does — start it before the run and the suite finds
it.

Most classes that seed an emulator do so in a database named for the target framework and the run,
which they delete as they end, so a run there meets no document an earlier one left, on an emulator that
kept what it was asked to delete (E.1) too. On an account the name is the framework's alone, which a run
killed part-way leaves for the next to reuse. The rest seed a container they are given, or a database of
one name, and upsert what they seed or tag it with their run.

To run the same suite against a **real account**, set:

```sh
COSMOS_TEST_ENDPOINT=https://myaccount.documents.azure.com:443/
COSMOS_TEST_KEY=<key>
```

A real account takes precedence over any emulator. Without Docker and without an account, the
service-backed tests report themselves skipped (inconclusive), so the suite stays runnable — but be
aware of what a skipped run does not check: **a pushdown that plans correctly and returns the wrong
rows is invisible without a service.**

### Differential tests

The heart of the service-backed suite is a differential corpus: each statement is planned twice — once
with the adapter's rules, once with every pushdown disabled so Calcite evaluates everything in process
— and both run against the same container. Equal rows, or a defect. Every new pushdown should bring its
statements to the corpus.

A corpus grown only from the defects already found says little about the ones not yet found: a review
that ran 31 ordinary statements one step from it found 21 that answered wrongly while the corpus had
none. Those statements are kept in it, named `P1` to `P27` after the review, beside what was found while
fixing them. When adding a pushdown, add the statements that put every JSON type at the path it reads —
the `typed` container holds one per document for that — and its negation, its null test, and the same
expression inside a `CASE`. Then read it as a value as well as a truth: selected, grouped by, and
compared with `FALSE`, since a `WHERE` cannot tell false from unknown and a column can. A second
review of the fixes, sweeping exactly those neighbours, found some thirty more; they are in the corpus
under the names it gave them. Where a pushdown reads a declaration, add its statements over the
`declared` container too, whose documents keep what it declares: a conclusion the operator does not
license is wrong only where something is declared. Where it sends a number, ask it past 2^53 as well,
over `declared`'s `v`, which holds integers a double does not: a bound loosened by one, or a literal,
that the service reads as a double comes back as another number.

What counts as agreement where one side fails is decided in one place, `Refines`:

- Where Calcite raises, the pushdown may answer anything.
- Where Calcite answers, the pushdown may not fail. The one exception is the service failing a
  statement that names an out-of-domain function: `ASIN`, `ACOS`, `SQRT` or `LN`.

A statement whose in-process plan raises compares nothing, so it goes in `WithoutAnOracle` with the
reason, not in the corpus.

**`EveryPredicatePartitionsTheRows`** generates predicates from a fixed seed. For each one φ, it
requires that `WHERE φ`, `WHERE NOT φ` and `WHERE φ IS NULL`, pushed, return every document exactly
once between them, and that each returns the documents Calcite puts there. When it fails, it reports
the smallest part of each failing predicate that still fails. Set `COSMOS_MEASUREMENT_LOG` to a file
path to have every failure written there in full, with the Cosmos statement each partition sent.

It runs at two sizes:

- **By default, the first 200 predicates**, which is what every run of the differential class pays:
  three to five minutes of judging on a workstation, and the class about eight.
- **With `COSMOS_PARTITION_GATE=1`, all 1,000.** That is Stage 0's gate, and it takes sixteen to
  twenty-one minutes of judging, and the class about twenty.

The seed does not change with the size, and the predicates are drawn in order, so the default run asks
exactly the first 200 the full run asks. A predicate that fails in one fails in the other, as the same
statement. Where the full run belongs, a nightly job or a gate before merging, is not settled yet
(`TODO.md`, section 10); until it is, run it by hand after changing the translator or the split rule.
The rendering check (below) plans the same predicates' statements, and the same variable takes it from
200 to 1,000.

**`EveryOrderIsOneCalciteAllows`** generates statements whose answers depend on an order — sorts over
every reading, `DISTINCT`, a subquery's page, `UNION ALL`, `MIN`/`MAX`, keysets, comparisons with a
parameter — and judges each by whether Calcite's semantics *allow* its answer, not by whether it equals
the answer Calcite's own run gave: ties are free, and a `FETCH` may take any of a tie's rows. It also
holds every `ORDER BY` a plan sends to what Azure accepts, which the emulator does not: no excluded path
(`_etag` is excluded by default), and a composite index for every order of more than one key. Its three
containers, `orders_plain`, `orders_declared` and `orders_ascii`, are created the first time it runs. On
an account, a document in a container with the yardstick's composite indexes costs about 25 RU to write,
more than a 400 RU/s container takes in the time the seed writes them: the seed writes a throttled
document again after the interval the service asks for, and a statement the service throttles still fails.

It runs with the class, and fails on any answer Calcite does not allow. Two families of wrong answer
that are no order's, both the emulator's — a projected integer printed two ways, and `INDEX_OF` counting code points — are
findings of their own, recorded in `TODO.md`, and are reported apart where the statement sent no order.
How the service prints such an integer projected is asked of it first, and a printing the test cannot read
as that integer fails it.
It also holds a floor for how many statements push each kind of order — sorts, extremes, pages and
comparisons a parameter decides — in every container and in each, so that a change declining more than it
must fails it too, and a change losing what the reader completes shows in the containers that declare no
characters:

```sh
Apache.Calcite.Cosmos.Adapter.Tests.exe \
  -method Apache.Calcite.Cosmos.Adapter.Tests.EndToEnd.CosmosDifferentialTests.EveryOrderIsOneCalciteAllows
```

- **By default it draws 200 items**, about two minutes against the emulator.
- **With `COSMOS_ORDER_GATE=1`, 1,000**, about six; the default is their prefix, as above.
- **`COSMOS_MEASUREMENT_LOG`** receives each container's printing of an integer written in [2^63, 2^64)
  and every smallest failing statement with its family and what it sent, and **`COSMOS_ORDER_TRACE`**
  names a file that receives one line per statement — container, form, what was pushed, the verdict and
  the family — for comparing two commits.

Under the emulator, which stores U+0000 and U+FDD0 in another spelling (the table above), the class
also plants documents holding both, in values, an `id`, a partition key and a member's name:
**`EveryPlantedStatementAnswersAsCalcite`** asks the statements that meet them,
**`EveryPlantedPredicatePartitionsTheRows`** partitions the generated predicates over them, the
yardstick asks its orders over them too, and **`APlantedWriteStopsAtAnIdItCannotAddress`** holds a write
reaching such an `id` to raising. The floors are read per target, an Emulator floor lower by exactly the
pushes the emulator's spelling refuses, each named in `TODO.md`.

**`AnOperatorOfASharedNameOrKindAnswersAsItself`** asks what the corpus cannot, since the corpus plans
through no connection and so reaches no operator that comes only from a function library or a
conformance a connection names. Each of its statements runs through a connection naming one, and its
answer, or its failure, is held to Calcite's for the same statement over the same documents in
process. Add a statement there when a pushdown reads an operator of a library.
**`AStoredGeographyAnswersAsCalcites`** asks the same of geographies stored as GeoJSON, and
**`AReadingThroughAConnectionAnswersAsCalcites`** of orders, accessors, `VARIANT` boxes, a `COALESCE`'s arm
over a rendering, a decimal at its scale and type tests that a connection plans partly in process.
**`EveryAccessorOfAStatementAnswersAsCalcites`** asks it of every SQL/JSON accessor a statement writes,
under each `RETURNING`, form, cast and position, over a container of every class and one container a
class. **`EveryRecordedReadingStillPartsFromCalcite`** holds 40 statements of three readings `TODO.md`
records as open, 12 of a `JSON_QUERY` returning an array or a map, 20 of an element of an `ANY` or
`VARIANT` array and 8 of an item of a `JSON_QUERY` typed `ANY`, to the way each parts from Calcite,
and fails once one stops parting so: move that statement into the differential of the change that
fixed it.

`CosmosServiceOrderModelTests` asks the same question with no service at all: a model of each
partition's order, the SDK's merge and Calcite's, over every value a fact set admits. Its sweep,
`EveryVerdictOfTheQuestionHolds`, runs by default, and holds an order completed as the rows arrive to the
reader's own check: every value it calls an anchor compares alike with every other under all three orders,
and an extreme read again up to the first anchor is Calcite's. `CosmosOrderedCursorTests` runs the reader
itself over canned streams in the service's orders, the merge of two partitions among them.

### Measurements

Tests under `Measurements/` assert what Calcite, IKVM or the service does — not what the adapter does.
A failure there is news about a dependency, and usually means a recorded assumption in `DESIGN.md`
needs revisiting.

Each measured fact a pushdown relies on is also a row in `Sql/CosmosAxioms.cs`, with where and when it
was measured and the test that pins it, and a test checks every named test still exists. A new
measurement a rendering depends on should add its row. A row measured on the emulator alone is owed on
Azure: run the measurement with `COSMOS_TEST_ENDPOINT` naming an account, and add `Azure` to the row.
The rendering check reads the rows, and every proof it makes names those it rests on: before
re-measuring a row, list the checks resting on it with `COSMOS_RENDERING_ROW=<id>` and the explicit
`RenderingCheckTests.TheStatementsRestingOnARow`.

One measurement needs more than an account: `CosmosOrderMergeMeasurementTests` needs a container with two
physical partitions, which only throughput above 10,000 RU/s makes, so it creates none. Name one the
account already has:

```sh
COSMOS_TEST_MULTIPARTITION_DATABASE=<database>
COSMOS_TEST_MULTIPARTITION_CONTAINER=<container>
```

Its partition key must be one top-level path and its indexing policy must index `/s`. The test writes a
few dozen documents tagged with its run and deletes them before it ends; without the variables it skips.
Beside the merge it measures, it runs the adapter's reader over the same documents through the adapter's own
executor — the stream, every window, the `MAX` — and holds each to Calcite's order: the one place the
reader meets a merge the service made rather than a model of one.

### The rendering check

`Facts/Rendering` holds a second e-graph, the rendering graph, which writes the family of `WHERE`
conjuncts it owns (`DESIGN.md`, *The rendering graph in generate mode*), and with every run of the suite it
checks, with no service, that each conjunct a filter sends keeps the rows Calcite keeps (*The rendering
graph in check mode*): the graph's own forms re-proved along a second path, read back from the text the
printer wrote, and the translator's for the rest. It plans the planner corpus, the differential's
statements without parameters, the partition run's first 200 predicates and one definedness probe,
reads back the text each filter sent, and proves it, refutes it with a cell, or leaves it unproven.
`RenderingCheckTests` fails the run on a refutation its triage does not excuse, on a proof that rests on
nothing, and on a bundle that did not complete, and reports the share of what was sent left unproven
(`CoverageIsReported`); the soundness, recall and mutation tests beside it hold the graph to documents, to
the printer's and the gate's planted faults, and to the translator's historical faults replayed. The
translator's own mutation line went with the switch: its faults are planted in the graph now.

- **The sets.** The graph writes each container's filters under the set its `serviceTarget` names, Azure's
  by default, and its own tests assert under Azure's and the emulator's on every leg, with `Portable`
  reported. The check run re-proves what was sent under `Portable`, where a proof must hold on Azure and
  the emulator alike, with the emulator's set beside it, reported: so a form proved under Azure's set
  alone reads unproven there, which is why its coverage is reported rather than held to a line.
- **`COSMOS_PARTITION_GATE=1`** takes it to the partition run's 1,000 predicates, as it does the
  differential's. Run it so, with the explicit check of the planner, before a pull request that
  changes the translator, the split rule or the rows:

  ```sh
  COSMOS_PARTITION_GATE=1 Apache.Calcite.Cosmos.Adapter.Tests.exe -namespace Apache.Calcite.Cosmos.Adapter.Tests.Facts.Rendering
  COSMOS_PARTITION_GATE=1 Apache.Calcite.Cosmos.Adapter.Tests.exe -explicit only     -method Apache.Calcite.Cosmos.Adapter.Tests.Facts.Rendering.RenderingCaptureTests.CaptureChangesNoPlan
  ```

  To see what such a change does to plans, write the gate's digests at its parent and at its tip
  (`PlanDigestTests.WriteDigests`, explicit, to the file `COSMOS_PLAN_DIGESTS` names) and compare the
  two: every line that differs is a plan the change moved. The digests plan what the check plans and,
  after it, what the check leaves out: the differential's statements with parameters, and a calendar
  date read through a cast and compared with a parameter, each planned with no values, as a prepared
  statement is.

- **The reports** land in `TestResults/rendering/` beside the test assembly, which CI archives with each
  leg's results: `verdicts.tsv`, every conjunct checked and its verdict; `refutations.tsv`, each
  refuting cell and its triage; `witnesses.tsv`, what the emulator made of each witness document;
  `vacuous-proofs.tsv`, `proof-lines.tsv` and `skipped.tsv`; and from the graph's own run, `sent.tsv`,
  each conjunct each input sent and how, `generate-summary.txt` and `pairwise.tsv`, its candidates
  judged pair by pair.
- **Against a service**, `RenderingWitnessTests` writes each refuting and agreed cell as a document,
  runs the text sent over it and the statement in Calcite, and `CosmosEvalServiceTests` holds the
  check's evaluator of the service to it. Both skip without one.
- **Explicit:** `RenderingSoundnessTests.NoReportedProofHasAWitnessOverALongRun` and
  `NoGeneratedFormHasAWitnessOverALongRun` (5,000 random declarations each, the check's proofs and the
  graph's own forms); `RenderingCostTests`, the check's cost and `D0`'s; and `RenderingPerQueryCostTests`,
  what the graph costs a plan, first and again, a schema's first plan, and the merged-view hierarchy. The
  timed ones run in Release, a fact a process, with `-showLiveOutput`: read the figures beside the
  machine's load.

### The completeness probe and the census

Two snapshots under `Tests/Coverage` hold what the adapter decides today, and their tests fail, with the diff, when a
change moves a line, so a commit shows every decision it changes; a third, under `Tests/Planning`, holds what planning
costs, and its test fails only past a tenth more:

- `OperatorCompletenessTests.EveryOperatorCalciteHoldsIsDecidedByTheGraph` places what a connection delivers of the
  calls each operator's own checker admits, for every operator Calcite holds, as a filter places a call, and records
  what the loader, the rendering graph and the translator decide, and for an aggregate what its rule decides of each
  call planning chose, over the row the statement reads, beside what the connection's conversion and planning
  wrote: `operator-decisions.tsv` on every run, and `operator-decisions-full.tsv`, every call at every position, where
  `COSMOS_PARTITION_GATE=1`. The full probe takes 15 to 25 minutes in Release on eight processors with
  `DOTNET_gcServer=1` set, and well over 40 without it.
- `OccurrenceCensusTests.EveryOccurrenceIsRecorded` records every call of every expression a chosen plan holds, a ranked
  search's score, a traversal's array and a window's calls among them, over the digests' statements, the partition
  run's first 200, the statements with parameters the digests plan with no values, and the provider corpus, with the
  decision that survived planning and its reason: `occurrence-decisions.tsv`. The provider corpus,
  `Tests/EndToEnd/Corpus/ProviderShaped`, is SQL as a provider that casts its parameters writes it, each shape written
  both ways an entity reaches the container, over a view of its columns and over the document, and a traversal over
  the view alone; it is planned and timed, never run.
- `RegisteredExpressionsTests.NoCorpusStatementRegistersATenthMore` holds each corpus statement's planner to a tenth
  more registered expressions than `Tests/Planning/registered-expressions.tsv`.

A change that moves a decision on purpose regenerates the files and commits them with the change. The writers are
explicit, and each writes to the folder or file its variable names, `TestResults` otherwise:

```sh
Apache.Calcite.Cosmos.Adapter.Tests.exe -explicit only \
  -method Apache.Calcite.Cosmos.Adapter.Tests.Coverage.OperatorCompletenessTests.WriteOperatorDecisions \
  -method Apache.Calcite.Cosmos.Adapter.Tests.Coverage.OccurrenceCensusTests.WriteOccurrenceDecisions \
  -method Apache.Calcite.Cosmos.Adapter.Tests.Planning.RegisteredExpressionsTests.WriteRegisteredExpressions \
  -method Apache.Calcite.Cosmos.Adapter.Tests.Coverage.CosmosOperatorUniverseTests.WriteOperatorUniverse \
  -method Apache.Calcite.Cosmos.Adapter.Tests.Coverage.OperatorCrossingWriter.WriteOperatorCrossing
```

`COSMOS_OPERATOR_DECISIONS` names the probe's folder, `COSMOS_OCCURRENCE_DECISIONS`, `COSMOS_REGISTERED_EXPRESSIONS`,
`COSMOS_OPERATOR_UNIVERSE` and `COSMOS_OPERATOR_CROSSING` the other files. With `COSMOS_PARTITION_GATE=1` the census
writer adds the full sources beside the table, among them the suite's own plans: run the suite once with
`COSMOS_OCCURRENCE_CAPTURE` naming a file, which every planner of the process appends its chosen plans' occurrences to,
and name that file in `COSMOS_OCCURRENCE_SUITE`. `RenderingPerQueryCostTests.TheProvidersStatementsAreRecorded` times
the provider corpus's statements that compare with a cast parameter, as `EachShapeIsWithinItsLine` times the corpus's.

### The decider inventory

`RexDecidersTests.EveryRexDeciderIsClassed` reads the built adapter and finds every member that decides on a Calcite
expression, or on a plan object a push branches on, and holds `Tests/Coverage/rex-deciders.tsv` to what it finds. When a
change adds such a member, or a read to one listed, the test fails and names the member and the read. Add it to the file
by hand, one row for each class its reads fall in and each pull request that moves them, with the reads separated by
commas and a sentence on what they decide:

- `a`: it reads an input into facts;
- `b`: it decides what is legal to send;
- `c`: it writes the statement;
- `d`: it evaluates on concrete cells;
- `defect`: it decides what is true, refuses or chooses in C# what the graph should.

Name in `goes` the pull request that removes or moves a row's reads; a `defect` row always names one.

Mark the member `reader` where another member calls it: its callers are then flagged for the call, and the test names
each one to list. A change that removes a decider takes its row out. The test prints how many rows each class and each
pull request holds.

### Generated soundness checks

Some tests draw their cases at random from a fixed seed, and run a CI-sized number of them with every
run of the suite: `SoundnessTests` for the theory of JSON, `PredicateSoundnessTests` for the predicate
oracle checked on documents drawn from random declarations, `PlantedBugTests` for the faults that
checker must catch, and `IrEvalCalciteTests` for the evaluator it checks against, held to Calcite. Each
has a long run, marked explicit, for a change to the rules they cover or a Calcite or IKVM upgrade:

```sh
Apache.Calcite.Cosmos.Adapter.Tests.exe -explicit only \
  -method Apache.Calcite.Cosmos.Adapter.Tests.Facts.Saturation.PredicateSoundnessTests.NothingTheOracleSaysIsFalseOfADeclaredDocumentOverALongRun \
  -method Apache.Calcite.Cosmos.Adapter.Tests.Facts.Saturation.IrEvalCalciteTests.TheEvaluatorAgreesWithCalciteOverALongRun
```

A failure prints the trial's seed, its declaration and its filter; `PopulationD.Run(seed)` replays one
trial alone.

## E.6 Where the reasoning lives

- [`DESIGN.md`](../src/Apache.Calcite.Cosmos.Adapter/DESIGN.md) — why each decision was made, and what
  the service was measured to do.
- [`TODO.md`](../TODO.md) — what is left, sized and reasoned.
- [`Facts/Saturation/README.md`](../src/Apache.Calcite.Cosmos.Adapter/Facts/Saturation/README.md) — the
  catalogue of the theory a container's declared facts are reasoned in, and of the predicate rules the
  oracle beside it uses. Every fact a plan reads off a filter is the oracle's, through
  `Metadata/CosmosFilterStatement.cs`; `DESIGN.md`, under *The oracle in the planner*, says which rule asks
  which question, and the licence each question is answered under.

Two explicit measurements put a change to what planning reads beside the commit before it. Run each on both
builds and compare:

```sh
COSMOS_PROBE_OUT=probes.txt Apache.Calcite.Cosmos.Adapter.Tests.exe -explicit only -class Apache.Calcite.Cosmos.Adapter.Tests.Planning.CosmosPushdownProbeTests
Apache.Calcite.Cosmos.Adapter.Tests.exe -explicit only -showLiveOutput -class Apache.Calcite.Cosmos.Adapter.Tests.Planning.CosmosPlanningTimeTests
```

The first writes what every corpus statement, and a set of probes over a discriminated container, sends;
the second prints how long the corpus and the self-join hierarchy take to plan, new and again, and the ten
corpus statements slowest to plan new. A clock is the machine's, so interleave the two builds' runs and
compare medians; a Debug build costs between one and three times a Release one.

---

[← Previous: Cosmos SQL in brief](appendix-d-cosmos-sql.md) · [Contents](README.md) · [Appendix F: Glossary →](appendix-f-glossary.md)
